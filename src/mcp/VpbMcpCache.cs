using System;
using System.Collections.Generic;
using System.IO;
using SimpleJSON;
using UnityEngine;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>
    /// VPB's texture cache (wave 2 part 2): check_cache reads it, cache_textures builds it (VPB's own
    /// batch, the toolbox's Cache Textures), purge_cache deletes from it (stale files, a package's or a
    /// scene's textures, and bulk compression, which by default deletes VaM's originals). A purge is
    /// for good, unlike a package delete: both caches are rebuilt from the packages when next needed.
    /// </summary>
    internal static class VpbMcpCache
    {
        internal const string CheckTool = "check_cache";
        internal const string TexturesTool = "cache_textures";
        internal const string PurgeTool = "purge_cache";
        private const int MaxItems = 50;
        private static readonly string[] None = VpbMcpModeTool.None;

        internal sealed class Sizes
        {
            public long NativeBytes;
            public long ZstdBytes;
            public int Compressible;
        }

        internal sealed class StaleFile
        {
            public string Path;
            public long Bytes;
            public long LastAccessedBinary = long.MinValue;
            public List<string> Packages;
        }

        internal sealed class Reading
        {
            public Sizes Sizes;
            public List<StaleFile> Stale;
            /// <summary>VPB's cache work started or ended while the worker walked the cache.</summary>
            public bool WorkChanged;
        }

        // ---- Seams: VPB's own calls (tests replace them) ----

        /// <summary>VaM's texture cache folder (main thread; VPB's zstd cache is inside it).</summary>
        internal static Func<string> CacheRoot;
        /// <summary>Worker thread: the cache's sizes as VPB's footer counts them.</summary>
        internal static Func<Sizes> ReadSizes;
        /// <summary>Worker thread: the cache files VPB's usage log last touched over StaleCacheDays ago that still exist.</summary>
        internal static Func<List<StaleFile>> ReadStale;
        /// <summary>Main thread: VPB keeps a stale file serving an auto-install or 4-5 star package.</summary>
        internal static Func<List<string>, bool> Exempt;
        /// <summary>Main thread, at purge time: the cache paths VPB's usage log calls stale now, with their packages
        /// (one database query, no file walk).</summary>
        internal static Func<Dictionary<string, List<string>>> StaleNow;
        internal static Func<bool> TexturesBusy;
        internal static Func<ImageLoadingMgr.ZstdStats> Compression;
        internal static Func<bool> DeletesOriginals;
        /// <summary>An installed package's .var path as VPB's batch takes it, or null.</summary>
        internal static Func<string, string> PackageFile;
        /// <summary>Starts VPB's cache (or purge) batch for these scenes and packages; returns an error or null.</summary>
        internal static Func<List<string>, List<string>, bool, string> StartTextureBatch;
        internal static Action StartCompression;
        internal static Action CancelWork;

        static VpbMcpCache() { ResetSeams(); }

        internal static void ResetSeams()
        {
            CacheRoot = TextureUtil.ResolveTextureCacheDirFullPath;
            ReadSizes = () =>
            {
                var plugin = VamHookPlugin.singleton;
                if (plugin == null) return new Sizes();
                return new Sizes
                {
                    NativeBytes = plugin.GetNativeTextureCacheBytes(),
                    ZstdBytes = plugin.GetVpbZstdCacheBytes(),
                    Compressible = plugin.GetVamCacheCompressibleCount(),
                };
            };
            ReadStale = ReadStaleFromUsageLog;
            Exempt = GalleryPanel.IsStaleCacheExempt;
            StaleNow = () =>
            {
                var rows = new List<VpbLocalDatabase.CacheUsageRow>();
                var pkgs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                VpbLocalDatabase.TryGetStaleCacheItemsWithPackages(
                    DateTime.UtcNow.AddDays(-GalleryPanel.StaleCacheDays).ToBinary(), rows, pkgs);
                var now = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in rows)
                {
                    if (string.IsNullOrEmpty(row.CachePath)) continue;
                    List<string> uids;
                    pkgs.TryGetValue(row.CachePath, out uids);
                    now[row.CachePath] = uids ?? new List<string>();
                }
                return now;
            };
            TexturesBusy = () => NativeTextureOnDemandCache.IsOnDemandBusy || NativeTextureOnDemandCache.IsBatchJobActive;
            Compression = () => ImageLoadingMgr.singleton != null ? ImageLoadingMgr.singleton.CurrentZstdStats : null;
            DeletesOriginals = () => Settings.Instance != null && Settings.Instance.DeleteOriginalCacheAfterCompression.Value;
            PackageFile = id =>
            {
                VarPackage p = FileManager.GetPackage(id, false);
                return p != null && !string.IsNullOrEmpty(p.Path) && p.Path.EndsWith(".var", StringComparison.OrdinalIgnoreCase)
                    ? p.Path.Replace('\\', '/') : null;
            };
            StartTextureBatch = StartVpbBatch;
            StartCompression = GalleryPanel.GalleryTriggerBulkZstdCompression;
            // VPB's own cancel (its progress overlay's button): the bulk compression when that runs,
            // otherwise the texture caching or purge.
            CancelWork = VpbProgressService.RequestCancelActiveJob;
        }

        private static List<StaleFile> ReadStaleFromUsageLog()
        {
            var rows = new List<VpbLocalDatabase.CacheUsageRow>();
            var pkgs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            long olderThan = DateTime.UtcNow.AddDays(-GalleryPanel.StaleCacheDays).ToBinary();
            VpbLocalDatabase.TryGetStaleCacheItemsWithPackages(olderThan, rows, pkgs);
            var files = new List<StaleFile>();
            foreach (var row in rows)
            {
                if (string.IsNullOrEmpty(row.CachePath)) continue;
                long bytes;
                try
                {
                    var fi = new FileInfo(row.CachePath);
                    if (!fi.Exists) continue;
                    bytes = fi.Length;
                }
                catch { continue; }
                List<string> uids;
                pkgs.TryGetValue(row.CachePath, out uids);
                files.Add(new StaleFile { Path = row.CachePath, Bytes = bytes, LastAccessedBinary = row.LastAccessedBinary, Packages = uids ?? new List<string>() });
            }
            return files;
        }

        private static string StartVpbBatch(List<string> scenes, List<string> packages, bool purge)
        {
            MonoBehaviour host = NativeTextureOnDemandCache.ResolveCacheBuildHost();
            if (host == null) return "VPB has no active host to run its cache batch on";
            try { NativeTextureCacheBuildOverlay.EnsureCreated(); } catch { }
            try { NativeTextureOnDemandCache.DismissSummary(); } catch { }
            if (purge)
            {
                host.StartCoroutine(GalleryPanel.TboxPurgeTexturesMultiBatchCoroutine(host, scenes, packages));
                return null;
            }
            // As the toolbox's Cache Textures button: write VPB's compressed cache, keep existing files.
            NativeTextureOnDemandCache.SetNextJobWriteModeOverride(NativeTextureOnDemandCache.CacheWriteMode.ZstdOnly);
            NativeTextureOnDemandCache.SetNextJobRewriteExistingZstd(false);
            host.StartCoroutine(GalleryPanel.TboxCacheTexturesMultiBatchCoroutine(host, scenes, packages));
            return null;
        }

        // ---- The reading, in the background ----
        // Sizing the cache walks every file (and reads each .vamcachemeta): seconds on a big cache. The
        // reading is kept for 10 minutes (live: about 4 minutes to read a large cache), and dropped at
        // once when one of these tools changes the cache; status says how old it is.

        internal static int WaitMs = 4000;
        internal const int MaxPurge = 500;
        private static long s_Generation;
        private static string s_Root;

        private static readonly VpbMcpBackground<Reading, Reading> s_Read = new VpbMcpBackground<Reading, Reading>(
            "cache reading", Read, Finish, () => s_Generation, 600000);

        internal static void Reset()
        {
            s_Read.Reset();
            s_WasBusy = false;
            WaitMs = 4000;
        }

        private static void Changed() { s_Generation++; }

        private static Reading Read()
        {
            bool before = WorkRunning();
            var r = new Reading { Sizes = ReadSizes(), Stale = ReadStale() };
            r.WorkChanged = WorkRunning() != before;
            return r;
        }

        /// <summary>Main thread: VPB's exemptions, applied to the worker's stale files.</summary>
        private static Reading Finish(Reading r)
        {
            var kept = new List<StaleFile>();
            foreach (StaleFile f in r.Stale ?? new List<StaleFile>()) if (!Exempt(f.Packages)) kept.Add(f);
            kept.Sort((x, y) => string.Compare(x.Path, y.Path, StringComparison.OrdinalIgnoreCase));
            r.Stale = kept;
            return r;
        }

        private static Reading Poll(out string error)
        {
            s_Root = CacheRoot();
            // VPB's batch, purge and compression change the cache as they run (compression deletes
            // originals continuously): a reading from before or during the work is dropped when it starts
            // or ends, whoever started it.
            bool busy = WorkRunning();
            if (busy != s_WasBusy)
            {
                s_WasBusy = busy;
                Changed();
            }
            Reading r = s_Read.Poll(out error);
            // Work that began or ended mid-walk may be over by the next poll, so the check above never sees it.
            if (r != null && r.WorkChanged)
            {
                Changed();
                return null;
            }
            return r;
        }

        private static bool s_WasBusy;

        private static bool WorkRunning()
        {
            try
            {
                var z = Compression();
                return TexturesBusy() || (z != null && z.IsRunning);
            }
            catch { return false; }
        }

        internal const string PendingNote = "VPB is reading the texture cache (it walks every file); nothing was "
            + "changed; call again in a few seconds.";

        private static string FileOf(string path)
        {
            return VpbMcpPackageCleanup.FileOf(Directory.GetCurrentDirectory(), path);
        }

        // ---- check_cache ----

        internal static VamMcpTools.Job StartStatus(VamMcpTools.Args a)
        {
            return new VpbMcpPollJob<Reading>(Poll, Status, "VPB's cache reading", PendingNote, WaitMs,
                c => c["work"] = Work());
        }

        internal static VamMcpTools.Job StartStale(VamMcpTools.Args a)
        {
            return new VpbMcpPollJob<Reading>(Poll, r => StaleList(a, r), "VPB's cache reading", PendingNote, WaitMs);
        }

        private static VamMcpTools.Result Status(Reading r)
        {
            var c = new JSONClass();
            c["nativeBytes"].AsDouble = r.Sizes.NativeBytes;
            c["zstdBytes"].AsDouble = r.Sizes.ZstdBytes;
            c["compressibleCount"].AsInt = r.Sizes.Compressible;
            long bytes = 0;
            foreach (StaleFile f in r.Stale) bytes += f.Bytes;
            var stale = new JSONClass();
            stale["count"].AsInt = r.Stale.Count;
            stale["bytes"].AsDouble = bytes;
            stale["olderThanDays"].AsInt = GalleryPanel.StaleCacheDays;
            c["stale"] = stale;
            c["work"] = Work();
            c["compressDeletesOriginals"].AsBool = DeletesOriginals();
            c["readAgoSec"].AsInt = s_Read.AgeSec;
            return VamMcpTools.Ok(c);
        }

        /// <summary>What VPB is doing to the cache now (read live, never kept).</summary>
        private static JSONClass Work()
        {
            var w = new JSONClass();
            w["textures"].AsBool = TexturesBusy();
            var z = Compression();
            var zc = new JSONClass();
            zc["running"].AsBool = z != null && z.IsRunning;
            if (z != null)
            {
                zc["processed"].AsDouble = z.ProcessedFiles;
                zc["total"].AsDouble = z.TotalFiles;
                zc["skipped"].AsDouble = z.SkippedCount;
                zc["failed"].AsInt = z.FailedCount;
                zc["originalBytes"].AsDouble = z.TotalOriginalSize;
                zc["compressedBytes"].AsDouble = z.TotalCompressedSize;
            }
            w["compression"] = zc;
            return w;
        }

        private static VamMcpTools.Result StaleList(VamMcpTools.Args a, Reading r)
        {
            int offset = VpbMcpPackages.Offset(a), limit = VpbMcpPackages.Limit(a);
            var rows = new JSONArray();
            for (int i = offset; i < r.Stale.Count && i < offset + limit; i++)
            {
                StaleFile f = r.Stale[i];
                var o = new JSONClass();
                o["file"] = FileOf(f.Path);
                o["bytes"].AsDouble = f.Bytes;
                if (f.LastAccessedBinary != long.MinValue)
                    o["lastUsed"] = DateTime.FromBinary(f.LastAccessedBinary).ToString("yyyy-MM-dd");
                var p = new JSONArray();
                foreach (string uid in f.Packages ?? new List<string>()) p.Add(uid);
                o["packages"] = p;
                rows.Add(o);
            }
            var c = new JSONClass();
            c["files"] = rows;
            VpbMcpPackages.Paging(c, r.Stale.Count, offset, limit);
            return VamMcpTools.Ok(c);
        }

        // ---- cache_textures / purge_cache textures ----

        private static string BusyProblem()
        {
            if (TexturesBusy()) return "VPB's texture caching or purge is running; call again once it ends (cache_textures cancel stops it)";
            var z = Compression();
            if (z != null && z.IsRunning) return "VPB's bulk compression is running; call again once it ends (cache_textures cancel stops it)";
            return null;
        }

        private static VamMcpTools.Result Batch(VamMcpTools.Args a, bool purge)
        {
            string busy = BusyProblem();
            if (busy != null) return VamMcpTools.Error(busy);
            var scenes = new List<string>();
            var packages = new List<string>();
            var skipped = new JSONArray();
            if (a.Has("packages"))
                foreach (string id in VpbMcpPackageDelete.Unique((JSONArray)a.Node("packages")))
                {
                    string path = PackageFile(id);
                    if (path == null) skipped.Add(Skip(id, "not installed"));
                    else if (!packages.Contains(path)) packages.Add(path);
                }
            if (a.Has("scenes"))
                foreach (string s in VpbMcpPackageDelete.Unique((JSONArray)a.Node("scenes")))
                {
                    string problem = SceneProblem(s);
                    if (problem != null) skipped.Add(Skip(s, problem));
                    else scenes.Add(s.Replace('\\', '/'));
                }
            var c = new JSONClass();
            c["skipped"] = skipped;
            if (scenes.Count + packages.Count == 0)
            {
                c["started"].AsBool = false;
                c["note"] = "Nothing to " + (purge ? "purge" : "cache") + ".";
                return VamMcpTools.Ok(c);
            }
            string error = StartTextureBatch(scenes, packages, purge);
            if (error != null) return VamMcpTools.Error(error);
            Changed();
            c["started"].AsBool = true;
            c["scenes"] = Strings(scenes);
            c["packages"] = Strings(packages);
            c["note"] = "VPB " + (purge ? "purges" : "caches") + " them one at a time, scenes first; check_cache "
                + "status shows work.textures until it ends; cache_textures cancel stops it.";
            return VamMcpTools.Ok(c);
        }

        /// <summary>A local scene the batch can read: 'Saves/...json' under the VaM folder, on disk.</summary>
        internal static string SceneProblem(string scene)
        {
            string s = (scene ?? "").Replace('\\', '/').Trim();
            if (Path.IsPathRooted(s) || s.Contains("..") || !s.StartsWith("Saves/", StringComparison.OrdinalIgnoreCase)
                || !s.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return "must be a local scene 'Saves/.../<name>.json' under the VaM folder";
            if (!File.Exists(Path.Combine(Directory.GetCurrentDirectory(), s))) return "scene not found";
            return null;
        }

        private static JSONClass Skip(string item, string reason)
        {
            var o = new JSONClass();
            o["item"] = item;
            o["reason"] = reason;
            return o;
        }

        private static JSONArray Strings(List<string> items)
        {
            var arr = new JSONArray();
            foreach (string s in items) arr.Add(s);
            return arr;
        }

        private static VamMcpTools.Result Cancel(VamMcpTools.Args a)
        {
            var z = Compression();
            bool was = TexturesBusy() || (z != null && z.IsRunning);
            var c = new JSONClass();
            c["wasRunning"].AsBool = was;
            if (!was)
            {
                c["note"] = "VPB has nothing running to cancel; nothing was changed.";
                return VamMcpTools.Ok(c);
            }
            CancelWork();
            Changed();
            c["note"] = "VPB stops after the file it is on; check_cache status shows when work ends.";
            return VamMcpTools.Ok(c);
        }

        // ---- purge_cache ----

        private static bool Under(string root, string path)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(path)) return false;
            try
            {
                string r = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                return Path.GetFullPath(path).StartsWith(r, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static VamMcpTools.Result PurgeStale(VamMcpTools.Args a)
        {
            string error;
            Reading r = Poll(out error);
            if (error != null) return VamMcpTools.Error("VPB's cache reading failed: " + error);
            var c = new JSONClass();
            var deleted = new JSONArray();
            var skipped = new JSONArray();
            c["deleted"] = deleted;
            c["skipped"] = skipped;
            if (r == null)
            {
                c["freedBytes"].AsDouble = 0;
                c["pending"].AsBool = true;
                c["note"] = "Nothing was deleted: it deletes from a finished reading. " + PendingNote;
                return VamMcpTools.Ok(c);
            }
            var byFile = new Dictionary<string, StaleFile>(StringComparer.OrdinalIgnoreCase);
            foreach (StaleFile f in r.Stale) byFile[FileOf(f.Path)] = f;
            var targets = new List<KeyValuePair<string, StaleFile>>();
            if (a.Has("files"))
                foreach (string file in VpbMcpPackageDelete.Unique((JSONArray)a.Node("files")))
                {
                    StaleFile f;
                    byFile.TryGetValue(file.Replace('\\', '/'), out f);
                    targets.Add(new KeyValuePair<string, StaleFile>(file, f));
                }
            else
                foreach (var kv in byFile) targets.Add(new KeyValuePair<string, StaleFile>(kv.Key, kv.Value));

            long freed = 0;
            int remaining = 0;
            // The reading can be minutes old: a file VPB used since, or a package rated or set to auto-install
            // since, is kept. One query, then a file, its meta and a row per delete on the main thread, so
            // each call deletes at most MaxPurge files.
            Dictionary<string, List<string>> now = null;
            using (var usage = new VpbLocalDatabase.CacheUsageDeleteSession())
                foreach (var t in targets)
                {
                    StaleFile f = t.Value;
                    if (f == null) { skipped.Add(FileSkip(t.Key, "not a stale cache file now (check_cache stale lists them)")); continue; }
                    string file = FileOf(f.Path);
                    // The usage log is VPB's database: never trust it to point inside the cache.
                    if (!Under(s_Root, f.Path)) { skipped.Add(FileSkip(file, "outside VaM's texture cache folder")); continue; }
                    if (deleted.Count >= MaxPurge) { remaining++; continue; }
                    if (now == null) now = StaleNow();
                    List<string> uidsNow;
                    if (!now.TryGetValue(f.Path, out uidsNow))
                    { skipped.Add(FileSkip(file, "used since the reading (VPB's usage log), so not stale any more")); r.Stale.Remove(f); continue; }
                    if (Exempt(uidsNow))
                    { skipped.Add(FileSkip(file, "VPB keeps it now: a package it serves is rated 4-5 stars or set to auto-install")); r.Stale.Remove(f); continue; }
                    if (!File.Exists(f.Path))
                    { skipped.Add(FileSkip(file, "already gone")); r.Stale.Remove(f); continue; }
                    string fail;
                    if (!GalleryPanel.DeleteStaleCacheFile(f.Path, usage, out fail)) { skipped.Add(FileSkip(file, fail)); continue; }
                    var o = new JSONClass();
                    o["file"] = file;
                    o["bytes"].AsDouble = f.Bytes;
                    deleted.Add(o);
                    freed += f.Bytes;
                    r.Stale.Remove(f);
                }
            if (deleted.Count > 0) Changed();
            c["freedBytes"].AsDouble = freed;
            if (remaining > 0)
            {
                c["remaining"].AsInt = remaining;
                c["more"] = remaining + " more stale files were left for the next call (at most " + MaxPurge + " a call).";
            }
            if (deleted.Count > 0)
                c["note"] = "Deleted for good; VaM and VPB rebuild a texture's cache when a scene next needs it.";
            return VamMcpTools.Ok(c);
        }

        private static JSONClass FileSkip(string file, string reason)
        {
            var o = new JSONClass();
            o["file"] = file;
            o["reason"] = reason;
            return o;
        }

        private static VamMcpTools.Result Compress(VamMcpTools.Args a)
        {
            string busy = BusyProblem();
            if (busy != null) return VamMcpTools.Error(busy);
            // VPB returns without a word when its image manager is not up or VaM's cache folder is
            // missing; a start replaces its stats object, so that is the evidence it started.
            ImageLoadingMgr.ZstdStats before = Compression();
            StartCompression();
            ImageLoadingMgr.ZstdStats after = Compression();
            if (after == null || ReferenceEquals(after, before))
                return VamMcpTools.Error("VPB did not start compressing (its image loader is not ready, or VaM's "
                    + "texture cache folder is missing; VaM's log says which); nothing was changed");
            Changed();
            var c = new JSONClass();
            bool deletes = DeletesOriginals();
            c["started"].AsBool = true;
            c["deletesOriginals"].AsBool = deletes;
            c["note"] = "VPB compresses VaM's texture cache into its own on a background thread"
                + (deletes ? ", deleting each original once its copy is written (VPB's setting)" : "")
                + "; check_cache status shows work.compression; cache_textures cancel stops it.";
            return VamMcpTools.Ok(c);
        }

        // ---- Declarations ----

        private static VpbMcpModeTool.Mode M(string name, string[] required, string[] optional, Func<VamMcpTools.Args, VamMcpTools.Result> run)
        {
            return new VpbMcpModeTool.Mode(name, required, optional, run);
        }

        private static VpbMcpModeTool.Mode J(string name, string[] required, string[] optional, Func<VamMcpTools.Args, VamMcpTools.Job> start)
        {
            return new VpbMcpModeTool.Mode(name, required, optional, start);
        }

        private static readonly string[] Targets = { "packages", "scenes" };

        private static readonly VpbMcpModeTool Check = new VpbMcpModeTool(CheckTool, new[]
        {
            J("status", None, None, StartStatus),
            J("stale", None, new[] { "offset", "limit" }, StartStale),
        }, new[] { "offset", "limit" }, ValueProblem);

        private static readonly VpbMcpModeTool Textures = new VpbMcpModeTool(TexturesTool, new[]
        {
            M("build", None, Targets, a => Batch(a, false)),
            M("cancel", None, None, Cancel),
        }, Targets, ValueProblem);

        private static readonly VpbMcpModeTool Purge = new VpbMcpModeTool(PurgeTool, new[]
        {
            M("stale", None, new[] { "files" }, PurgeStale),
            M("textures", None, Targets, a => Batch(a, true)),
            M("compress", None, None, Compress),
        }, new[] { "files", "packages", "scenes" }, ValueProblem);

        internal static VamMcpTools.Result RunCheckToEnd(VamMcpTools.Args a) { return Check.RunToEnd(a); }
        internal static VamMcpTools.Result RunTextures(VamMcpTools.Args a) { return Textures.Run(a); }
        internal static VamMcpTools.Result RunPurge(VamMcpTools.Args a) { return Purge.Run(a); }

        private static string ValueProblem(string arg, VamMcpTools.Args a)
        {
            if (arg == "offset" || arg == "limit")
            {
                int n;
                bool ok = int.TryParse(a.Node(arg).Value, out n) && (arg == "offset" ? n >= 0 : n >= 1 && n <= 200);
                return ok ? null : arg == "offset" ? "'offset' must be 0 or more" : "'limit' must be 1 to 200";
            }
            JSONArray list = a.Node(arg) as JSONArray;
            if (list == null || list.Count < 1 || list.Count > MaxItems) return "'" + arg + "' must hold 1 to " + MaxItems + " items";
            foreach (JSONNode n in list)
                if (n == null || n is JSONClass || n is JSONArray || string.IsNullOrEmpty(n.Value))
                    return "'" + arg + "' must hold only non-empty strings";
            return null;
        }

        private static int ArgType(string arg)
        {
            return arg == "offset" || arg == "limit" ? VamMcpTools.ArgType.Integer : VamMcpTools.ArgType.Array;
        }

        private static string ArgDescription(string arg)
        {
            switch (arg)
            {
                case "packages": return "1 to 50 installed package ids ('Creator.Package.N').";
                case "scenes": return "1 to 50 local scenes as 'Saves/scene/<name>.json' under the VaM folder.";
                case "files": return "1 to 50 files as check_cache stale lists them; omitted: every stale file.";
                case "offset": return "stale: skip this many files (default 0).";
                case "limit": return "stale: list at most this many files (default " + VpbMcpPackages.DefaultLimit + ", 1 to 200).";
                default: return "";
            }
        }

        internal static void Declare(Func<string, VamMcpTools.ToolBuilder> tool)
        {
            Check.Declare(tool(CheckTool)
                .Title("Check VPB's texture cache")
                .Description(
                    "Read VaM's texture cache as VPB sees it; nothing is changed. status: the cache's size (VaM's "
                    + "files and VPB's compressed copies), how many VaM files VPB could compress, the stale files "
                    + "(unused " + GalleryPanel.StaleCacheDays + " days or more by VPB's usage log; a file serving an "
                    + "auto-install or 4-5 star package is never stale) and their size, and what VPB is doing to the "
                    + "cache now (caching, purging, compressing). stale: the stale files, paged, with the packages "
                    + "each serves. Sizing walks every file (minutes on a big cache), so a call can answer "
                    + "pending:true with the work alone; the reading is kept up to 10 minutes (readAgoSec), and "
                    + "read again when VPB's work on the cache starts or ends.")
                .Read(), ArgType, ArgDescription, OutputSchemaOf(CheckTool));
            Textures.Declare(tool(TexturesTool)
                .Title("Build VPB's texture cache for packages or scenes")
                .Description(
                    "Run VPB's own Cache Textures: build: for installed packages and local scenes, VPB loads each "
                    + "texture once and writes its compressed cache, so a scene using them loads faster later. It "
                    + "runs in VaM one item at a time (scenes first) with VPB's progress overlay and answers at once "
                    + "with what it queued and skipped; check_cache status shows when it ends. cancel: stop VPB's "
                    + "texture caching, purge or bulk compression after the current file. Refused while one of "
                    + "them runs.")
                .Mutate(), ArgType, ArgDescription, OutputSchemaOf(TexturesTool));
            Purge.Declare(tool(PurgeTool)
                .Title("Delete texture cache files")
                .Description(
                    "Delete from VaM's texture cache, for good; VaM and VPB rebuild a texture's cache when a scene "
                    + "next needs it, so the cost is a slower next load. stale: delete the files check_cache stale "
                    + "lists (all, or the given files) and their meta; returns each file and the bytes freed. "
                    + "textures: VPB's purge of the cache for installed packages or local scenes (the toolbox's "
                    + "Ctrl+Shift Cache Textures). compress: VPB's bulk compression of VaM's cache into its own, "
                    + "which by default deletes each VaM original once compressed (compressDeletesOriginals in "
                    + "check_cache status). Refused while VPB's cache work runs."),
                ArgType, ArgDescription, OutputSchemaOf(PurgeTool));
        }

        internal static string OutputSchemaOf(string tool)
        {
            const string S = VpbMcpTagTools.SchemaString, I = VpbMcpTagTools.SchemaInteger, B = VpbMcpTagTools.SchemaBoolean;
            string skip = VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("item", S, "reason", S));
            switch (tool)
            {
                case CheckTool:
                    return VpbMcpTagTools.Obj(
                        "nativeBytes", I, "zstdBytes", I, "compressibleCount", I,
                        "stale", VpbMcpTagTools.Obj("count", I, "bytes", I, "olderThanDays", I),
                        "work", VpbMcpTagTools.Obj("textures", B, "compression", VpbMcpTagTools.Obj("running", B,
                            "processed", I, "total", I, "skipped", I, "failed", I, "originalBytes", I, "compressedBytes", I)),
                        "compressDeletesOriginals", B, "readAgoSec", I,
                        "files", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("file", S, "bytes", I, "lastUsed", S,
                            "packages", VpbMcpTagTools.StringList)),
                        "total", I, "offset", I, "limit", I, "nextOffset", I, "pending", B, "note", S);
                case TexturesTool:
                    return VpbMcpTagTools.Obj("started", B, "scenes", VpbMcpTagTools.StringList,
                        "packages", VpbMcpTagTools.StringList, "skipped", skip, "note", S, "wasRunning", B);
                case PurgeTool:
                    return VpbMcpTagTools.Obj(
                        "deleted", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("file", S, "bytes", I)),
                        "skipped", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("file", S, "item", S, "reason", S)),
                        "freedBytes", I, "remaining", I, "more", S, "pending", B, "note", S,
                        "started", B, "scenes", VpbMcpTagTools.StringList, "packages", VpbMcpTagTools.StringList,
                        "deletesOriginals", B);
                default:
                    return null;
            }
        }
    }
}
