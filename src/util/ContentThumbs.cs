using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using ICSharpCode.SharpZipLib.Zip;
using UnityEngine;

namespace VPB.src.util
{
    // Small previews of images inside VARs for the contents window: decoded and downscaled on one low-priority worker, cached on disk as PNG.
    internal static class ContentThumbs
    {
        internal const int Size = 160;
        private const string CacheDir = "Cache/VPB/ContentThumbs";
        private const int MaxTexturesInMemory = 400;
        private const long MaxCacheBytes = 256L * 1024 * 1024;
        private const long MaxSourceBytes = 96L * 1024 * 1024;
        // GDI+ needs width x height x 4 bytes while decoding: 64 MB at 4K, 256 MB at 8K.
        private const int MaxLosslessSide = 4096;
        private const int MaxJpegSide = 8192;
        private const int MaxFailStreak = 8;
        private const int MaxKeptBufferBytes = 32 * 1024 * 1024;

        private sealed class Job
        {
            public string Key;
            public string VarPath;
            public int CodePage;
            public string InternalPath;
        }

        private sealed class Result
        {
            public string Key;
            public byte[] Bgra;
            public int Width;
            public int Height;
        }

        private static readonly object s_lock = new object();
        private static readonly List<Job> s_pending = new List<Job>();
        private static readonly HashSet<string> s_known = new HashSet<string>(StringComparer.Ordinal);
        private static readonly List<Result> s_ready = new List<Result>();
        private static Thread s_worker;
        private static int s_failStreak;
        private static volatile bool s_disabled;
        // Worker only: reused between images so previews do not put a fresh large array on the heap each time.
        private static byte[] s_buffer = new byte[0];

        private static readonly Dictionary<string, Texture2D> s_textures = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        private static readonly List<string> s_order = new List<string>();

        // Main thread: null until the preview is ready, and a failed preview stays null for the session.
        internal static Texture2D TryGet(string key)
        {
            Texture2D tex;
            return key != null && s_textures.TryGetValue(key, out tex) ? tex : null;
        }

        // Main thread: the newest request is served first, so what is on screen now wins over what scrolled past.
        internal static void Request(string key, string varPath, int codePage, string internalPath)
        {
            if (s_disabled || string.IsNullOrEmpty(key) || string.IsNullOrEmpty(varPath)) return;
            lock (s_lock)
            {
                if (!s_known.Add(key)) return;
                s_pending.Add(new Job { Key = key, VarPath = varPath, CodePage = codePage, InternalPath = internalPath });
                if (s_worker == null)
                {
                    s_worker = new Thread(WorkerLoop);
                    s_worker.IsBackground = true;
                    s_worker.Name = "VPB.ContentThumbs";
                    try { s_worker.Priority = System.Threading.ThreadPriority.Lowest; } catch { }
                    s_worker.Start();
                }
                Monitor.Pulse(s_lock);
            }
        }

        // Main thread: drops requests nobody is looking at any more, which can be asked for again.
        internal static void CancelPending()
        {
            lock (s_lock)
            {
                for (int i = 0; i < s_pending.Count; i++) s_known.Remove(s_pending[i].Key);
                s_pending.Clear();
            }
        }

        // Main thread: uploads finished previews and returns how many arrived.
        internal static int Pump(int maxUploads)
        {
            int uploaded = 0;
            while (uploaded < maxUploads)
            {
                Result r;
                lock (s_lock)
                {
                    if (s_ready.Count == 0) break;
                    r = s_ready[0];
                    s_ready.RemoveAt(0);
                }
                if (r.Bgra == null) continue;
                var tex = new Texture2D(r.Width, r.Height, TextureFormat.BGRA32, false);
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.LoadRawTextureData(r.Bgra);
                tex.Apply(false, true);
                s_textures[r.Key] = tex;
                s_order.Add(r.Key);
                uploaded++;
            }
            while (s_order.Count > MaxTexturesInMemory)
            {
                string oldest = s_order[0];
                s_order.RemoveAt(0);
                Texture2D old;
                if (s_textures.TryGetValue(oldest, out old))
                {
                    s_textures.Remove(oldest);
                    UnityEngine.Object.Destroy(old);
                    lock (s_lock) { s_known.Remove(oldest); }
                }
            }
            return uploaded;
        }

        private static void WorkerLoop()
        {
            try { PruneCache(); }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] thumbnail cache prune failed: " + ex.Message); }
            while (true)
            {
                Job req;
                lock (s_lock)
                {
                    while (s_pending.Count == 0) Monitor.Wait(s_lock);
                    req = s_pending[s_pending.Count - 1];
                    s_pending.RemoveAt(s_pending.Count - 1);
                }
                var result = new Result { Key = req.Key };
                try
                {
                    Produce(req, result);
                    s_failStreak = 0;
                }
                catch (Exception ex)
                {
                    result.Bgra = null;
                    LogUtil.LogWarning("[VPB.Contents] thumbnail failed for " + req.Key + ": " + ex.Message);
                    // A decoder that fails every time would otherwise log one warning per file in the package.
                    if (++s_failStreak >= MaxFailStreak)
                    {
                        s_disabled = true;
                        lock (s_lock) { s_pending.Clear(); }
                        LogUtil.LogWarning("[VPB.Contents] " + MaxFailStreak + " thumbnails failed in a row; previews are off until VaM restarts.");
                    }
                }
                lock (s_lock) { s_ready.Add(result); }
                Thread.Sleep(2);
            }
        }

        private static void Produce(Job req, Result result)
        {
            var fi = new FileInfo(req.VarPath);
            if (!fi.Exists) return;
            string cachePath = CacheDir + "/" + PresetFingerprint.HashText(req.Key + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks) + ".png";
            if (File.Exists(cachePath))
            {
                using (var cached = new Bitmap(cachePath))
                {
                    CopyPixels(cached, result);
                    return;
                }
            }

            int total = 0;
            using (ZipFile zip = VarPackage.OpenZipFileForRead(req.VarPath, req.CodePage))
            {
                ZipEntry entry = zip.GetEntry(req.InternalPath);
                if (entry == null || entry.Size <= 0 || entry.Size > MaxSourceBytes) return;
                if (s_buffer.Length < entry.Size) s_buffer = new byte[entry.Size];
                int n;
                using (Stream s = zip.GetInputStream(entry))
                    while (total < entry.Size && (n = s.Read(s_buffer, total, (int)entry.Size - total)) > 0) total += n;
            }
            byte[] bytes = s_buffer;
            if (s_buffer.Length > MaxKeptBufferBytes) s_buffer = new byte[0];

            // An image whose size cannot be read from its header (TIFF) gets no preview, because decoding it blind could need hundreds of megabytes.
            int srcW, srcH;
            bool jpeg;
            if (!TryReadDimensions(bytes, total, out srcW, out srcH, out jpeg) || Math.Max(srcW, srcH) > (jpeg ? MaxJpegSide : MaxLosslessSide)) return;

            using (var ms = new MemoryStream(bytes, 0, total, false))
            using (var source = new Bitmap(ms))
            {
                float scale = Math.Min(1f, (float)Size / Math.Max(source.Width, source.Height));
                int w = Math.Max(1, (int)Math.Round(source.Width * scale)), h = Math.Max(1, (int)Math.Round(source.Height * scale));
                using (var small = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                {
                    using (var g = System.Drawing.Graphics.FromImage(small))
                    {
                        g.InterpolationMode = InterpolationMode.Bilinear;
                        g.DrawImage(source, 0, 0, w, h);
                    }
                    CopyPixels(small, result);
                    try
                    {
                        Directory.CreateDirectory(CacheDir);
                        small.Save(cachePath, ImageFormat.Png);
                    }
                    catch (Exception ex) { LogUtil.LogWarning("[VPB.Contents] thumbnail cache write failed: " + ex.Message); }
                }
            }
        }

        // GDI+ rows run top to bottom and Unity textures bottom to top, so rows are copied in reverse.
        private static void CopyPixels(Bitmap bmp, Result result)
        {
            int w = bmp.Width, h = bmp.Height;
            using (var argb = bmp.PixelFormat == PixelFormat.Format32bppArgb ? null : bmp.Clone(new Rectangle(0, 0, w, h), PixelFormat.Format32bppArgb))
            {
                Bitmap src = argb ?? bmp;
                BitmapData data = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var bgra = new byte[w * h * 4];
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)(h - 1 - y) * data.Stride), bgra, y * w * 4, w * 4);
                    result.Bgra = bgra;
                    result.Width = w;
                    result.Height = h;
                }
                finally { src.UnlockBits(data); }
            }
        }

        internal static bool TryReadDimensions(byte[] b, int length, out int width, out int height, out bool jpeg)
        {
            width = height = 0;
            jpeg = false;
            if (b == null || length < 26 || length > b.Length) return false;
            if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
            {
                width = (b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19];
                height = (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23];
                return width > 0 && height > 0;
            }
            if (b[0] != 0xFF || b[1] != 0xD8) return false;
            jpeg = true;
            int i = 2;
            while (i + 9 < length)
            {
                if (b[i] != 0xFF) return false;
                int marker = b[i + 1];
                int len = (b[i + 2] << 8) | b[i + 3];
                if (marker >= 0xC0 && marker <= 0xC2)
                {
                    height = (b[i + 5] << 8) | b[i + 6];
                    width = (b[i + 7] << 8) | b[i + 8];
                    return width > 0 && height > 0;
                }
                if (len < 2) return false;
                i += 2 + len;
            }
            return false;
        }

        private static void PruneCache()
        {
            if (!Directory.Exists(CacheDir)) return;
            var files = new List<FileInfo>(new DirectoryInfo(CacheDir).GetFiles("*.png"));
            long total = 0;
            for (int i = 0; i < files.Count; i++) total += files[i].Length;
            if (total <= MaxCacheBytes) return;
            files.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
            for (int i = 0; i < files.Count && total > MaxCacheBytes * 3 / 4; i++)
            {
                total -= files[i].Length;
                files[i].Delete();
            }
        }
    }
}
