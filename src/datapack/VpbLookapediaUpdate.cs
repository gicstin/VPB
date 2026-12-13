using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;
using UnityEngine.Networking;
using VPB.src.util;

namespace VPB
{
    internal static class VpbLookapediaUpdate
    {
        internal const string Site = "https://look-a-pedia.netlify.app";
        private const string Database = "https://jfhgggxuotuubwelcwvw.supabase.co";
        private const int ResponseLimit = 4 * 1024 * 1024;
        private static Gallery s_Host;
        internal static string Status { get; private set; }
        internal static bool Running { get { return s_Host != null; } }

        private static void SetStatus(string text)
        {
            Status = text;
            VpbDataPackService.BumpStatusRevision();
        }

        internal static void Start(Gallery host, bool manual, bool rebuild = false, GalleryPanel notifyPanel = null)
        {
            if (host == null || Running || !VPBConfig.Instance.DataPackLookapediaEnabled) return;
            s_Host = host;
            try { host.StartCoroutine(Run(manual, rebuild, notifyPanel)); }
            catch (Exception ex)
            {
                s_Host = null;
                Fail(ex.Message);
            }
        }

        private static void Fail(string reason)
        {
            SetStatus("Update failed. " + reason);
            LogUtil.LogWarning("[VPB] Look-A-Pedia update failed: " + reason);
        }

        private static IEnumerator Run(bool manual, bool rebuild, GalleryPanel notifyPanel)
        {
            IEnumerator update = Fetch(manual, rebuild, notifyPanel);
            try
            {
                while (true)
                {
                    try { if (!update.MoveNext()) break; }
                    catch (Exception ex)
                    {
                        Fail(ex.Message);
                        if (notifyPanel != null) notifyPanel.ShowTemporaryStatus(Status, 6f);
                        break;
                    }
                    yield return update.Current;
                }
            }
            finally
            {
                var disposable = update as IDisposable;
                if (disposable != null) disposable.Dispose();
                s_Host = null;
                VpbDataPackService.BumpStatusRevision();
            }
        }

        private sealed class Worker
        {
            internal volatile bool Done;
            internal Exception Error;

            internal Worker(Action action)
            {
                if (!ThreadPool.QueueUserWorkItem(delegate {
                    try { action(); }
                    catch (Exception ex) { Error = ex; }
                    finally { Done = true; }
                })) throw new InvalidOperationException("Could not start the database worker");
            }

            internal void Check()
            {
                if (Error != null) throw new InvalidOperationException(Error.Message, Error);
            }
        }

        private static IEnumerator Fetch(bool manual, bool rebuild, GalleryPanel notifyPanel)
        {
            bool claimed = false;
            var claim = new Worker(() => claimed = VpbDataPackService.ClaimLookapediaFetch(manual));
            while (!claim.Done) yield return null;
            claim.Check();
            if (!claimed) yield break;

            SetStatus(VPBTranslation.T("settings.datapack_lookapedia_updating", "Updating from Look-A-Pedia. This may take a minute."));
            var catalog = new Download();
            foreach (string url in catalog.Requests())
            {
                bool isPage = url.StartsWith(Database + "/", StringComparison.Ordinal);
                for (int attempt = 0; ; attempt++)
                {
                    if (!VPBConfig.Instance.DataPackLookapediaEnabled) { SetStatus(null); yield break; }
                    var response = new CatalogResponse();
                    using (var request = new UnityWebRequest(url, "GET", response, null))
                    {
                        request.timeout = 25;
                        request.redirectLimit = 0;
                        if (isPage)
                        {
                            request.SetRequestHeader("apikey", catalog.PublicKey);
                            request.SetRequestHeader("Prefer", "count=exact");
                        }
                        string phase = isPage ? "catalog page " + (catalog.Pages.Count + 1) : "site discovery";
                        var elapsed = System.Diagnostics.Stopwatch.StartNew();
                        yield return request.SendWebRequest();
                        if (VPBLogger.Verbose)
                            LogUtil.Log("[VPB] Look-A-Pedia " + phase + " | attempt=" + (attempt + 1) +
                                " | HTTP=" + request.responseCode + " | ms=" + elapsed.ElapsedMilliseconds);
                        if (response.TooLarge) throw new InvalidDataException("Look-A-Pedia response too large");
                        if (!request.isNetworkError && !request.isHttpError && request.responseCode >= 200 && request.responseCode < 300)
                        {
                            catalog.Body = response.ReadText();
                            catalog.Range = request.GetResponseHeader("Content-Range");
                            break;
                        }
                        if (attempt > 0 || (!request.isNetworkError && request.responseCode != 429 && request.responseCode < 500))
                            throw new IOException("Look-A-Pedia " + phase + " failed (HTTP " + request.responseCode +
                                ", attempt " + (attempt + 1) + ", " + request.error + ")");
                        int retrySeconds;
                        if (!int.TryParse(request.GetResponseHeader("Retry-After"), out retrySeconds)) retrySeconds = 2;
                        if (retrySeconds > 30) throw new IOException("Look-A-Pedia asked to retry later");
                        yield return new WaitForSecondsRealtime(Math.Max(1, retrySeconds));
                    }
                }
            }

            SetStatus(string.Format(VPBTranslation.T("settings.datapack_lookapedia_saving", "Saving {0} Look-A-Pedia entries..."), catalog.Total));
            string seed = VpbDataPackService.ResolvePackPath(VpbDataPackService.PackIndexLookapedia);
            var apply = new Worker(() => {
                string path = Path.GetTempFileName();
                try
                {
                    VpbLookapediaCatalog.WriteSnapshot(catalog.Pages, catalog.Total, seed, path);
                    VpbDataPackService.ApplyLookapediaDownload(path, rebuild);
                }
                finally { File.Delete(path); }
            });
            while (!apply.Done) yield return null;
            apply.Check();
            SetStatus(null);
            if (notifyPanel != null)
                notifyPanel.ShowTemporaryStatus(VPBTranslation.T("settings.datapack_lookapedia_updated", "Look-A-Pedia filters updated."), 4f);
        }

        internal static bool TryAppendResponse(MemoryStream body, byte[] chunk, int count)
        {
            if (count == 0) return true;
            if (chunk == null || count < 0 || count > chunk.Length || count > ResponseLimit - body.Length) return false;
            body.Write(chunk, 0, count);
            return true;
        }

        private sealed class CatalogResponse : DownloadHandlerScript
        {
            private const int BufferSize = 32768;
            private readonly MemoryStream body = new MemoryStream(BufferSize);
            internal bool TooLarge { get; private set; }

            internal CatalogResponse() : base(new byte[BufferSize]) { }

            protected override void ReceiveContentLength(int length)
            {
                if (length > ResponseLimit) TooLarge = true;
            }

            protected override bool ReceiveData(byte[] data, int length)
            {
                if (!TooLarge && TryAppendResponse(body, data, length)) return true;
                TooLarge = true;
                return false;
            }

            internal string ReadText()
            {
                return Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length);
            }
        }

        private sealed class Download
        {
            internal string PublicKey;
            internal string Body;
            internal string Range;
            internal int Total;
            internal readonly List<string> Pages = new List<string>();

            internal IEnumerable<string> Requests()
            {
                yield return Site + "/?tab=database";
                var scripts = Regex.Matches(Body, "<script[^>]* src=\"(/_next/static/chunks/[A-Za-z0-9_.~-]+\\.js)\"");
                var visited = new HashSet<string>(StringComparer.Ordinal);
                var publicClient = new Regex("\"" + Regex.Escape(Database) + "\"\\s*,\\s*\"(sb_publishable_[A-Za-z0-9_-]{12,160})\"");
                int discoverySize = Body.Length;
                for (int i = scripts.Count - 1; i >= 0 && visited.Count < 32; i--)
                {
                    string script = scripts[i].Groups[1].Value;
                    if (!visited.Add(script)) continue;
                    yield return Site + script;
                    discoverySize += Body.Length;
                    if (discoverySize > 12 * 1024 * 1024) throw new InvalidDataException("Look-A-Pedia site layout changed");
                    var client = publicClient.Match(Body);
                    if (!client.Success) continue;
                    PublicKey = client.Groups[1].Value;
                    break;
                }
                if (PublicKey == null) throw new InvalidDataException("Look-A-Pedia's public database configuration changed");
                int size = 0;
                int offset = 0;
                do
                {
                    yield return Database + "/rest/v1/looks?select=" + VpbLookapediaCatalog.Fields +
                        "&order=id.asc&limit=" + VpbLookapediaCatalog.PageSize + "&offset=" + offset.ToString(CultureInfo.InvariantCulture);
                    Total = VpbLookapediaCatalog.CheckRange(Range, offset, Total);
                    size += Body.Length;
                    if (size > 32 * 1024 * 1024) throw new InvalidDataException("Look-A-Pedia catalog exceeds the size limit");
                    Pages.Add(Body);
                    offset += VpbLookapediaCatalog.PageSize;
                } while (offset < Total);
                PublicKey = null;
                Body = null;
            }
        }
    }
}
