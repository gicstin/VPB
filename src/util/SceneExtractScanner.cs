using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using ICSharpCode.SharpZipLib.Zip;

namespace VPB.src.util
{
    // Quiet background pass that fingerprints every Person atom in packaged scenes and every packaged Person preset; unchanged packages are skipped by size/mtime stamp.
    internal static class SceneExtractScanner
    {
        internal const int ScanVersion = 2;
        private const int MaxPresetBytes = 4 * 1024 * 1024;
        private const string PersonPresetPrefix = "Custom/Atom/Person/";
        private const long MaxSceneBytes = 256L * 1024 * 1024;
        // Most scenes are far below this; the few mocap/Timeline giants hold most of the bytes and are deferred to a second pass.
        private const long LargeSceneBytes = 8L * 1024 * 1024;
        private const int ReadChunkBytes = 256 * 1024;
        // Duty cycle: after BurstMs of work the worker rests for as long as it worked, capping it near half of one core.
        private const int BurstMs = 15;
        private const int MaxRestMs = 250;

        private sealed class Item
        {
            public string Uid;
            public string VarPath;
            public long[] Stamp;
            public int PendingLarge;
        }

        private struct LargeJob
        {
            public Item Owner;
            public string EntryName;
            public long Size;
        }

        private static readonly object StateLock = new object();
        private static volatile bool _running;
        private static volatile bool _cancelRequested;
        private static volatile int _processed;
        private static volatile int _total;
        private static volatile int _generation;
        private static byte[] _buf;
        private static readonly Stopwatch _burst = new Stopwatch();

        internal static bool IsRunning { get { return _running; } }
        internal static int Processed { get { return _processed; } }
        internal static int Total { get { return _total; } }

        // Bumped whenever skins are written, so the gallery can re-list cards without polling the DB.
        internal static int Generation { get { return _generation; } }

        private static volatile bool _scanRequested;
        private static volatile bool _paused;

        internal static void Cancel()
        {
            _cancelRequested = true;
        }

        // Only raises a flag, so any number of requests in one frame start a single scan on the main thread.
        internal static void RequestScan()
        {
            _scanRequested = true;
        }

        // Main thread, every frame: starts a requested scan and pauses the worker while VaM is loading a scene.
        internal static void Tick()
        {
            SuperController sc = SuperController.singleton;
            _paused = sc != null && sc.isLoading;
            if (!_scanRequested || _running || _paused) return;
            bool packageScanBusy = false;
            try { packageScanBusy = FileManager.IsScanning; } catch { }
            if (packageScanBusy) return;
            _scanRequested = false;
            try { StartScan(); }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.SceneExtract] scan start failed: " + ex.Message); }
        }

        internal static bool StartScan()
        {
            lock (StateLock)
            {
                if (_running) return false;
                List<Item> items = SnapshotPackagesOnMainThread();
                if (items.Count == 0) return false;
                _cancelRequested = false;
                _running = true;
                _processed = 0;
                _total = items.Count;
                var worker = new Thread(() => Run(items));
                worker.IsBackground = true;
                try { worker.Priority = System.Threading.ThreadPriority.Lowest; } catch { }
                worker.Name = "VPB.SceneExtractScan";
                worker.Start();
                return true;
            }
        }

        private static List<Item> SnapshotPackagesOnMainThread()
        {
            var list = new List<Item>();
            var withScenes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            VpbLocalDatabase.TryReadPackagesToScan(withScenes);
            Dictionary<string, VarPackage> byUid = null;
            try { byUid = FileManager.PackagesByUid; } catch { }
            if (byUid == null) return list;
            foreach (KeyValuePair<string, VarPackage> kv in byUid)
            {
                VarPackage pkg = kv.Value;
                if (pkg == null) continue;
                string path = null;
                try { path = pkg.Path; } catch { }
                if (string.IsNullOrEmpty(path)) continue;
                string uid = pkg.Uid ?? kv.Key;
                if (withScenes.Count > 0 && !withScenes.Contains(uid)) continue;
                list.Add(new Item { Uid = uid, VarPath = path });
            }
            return list;
        }

        private static void Breathe()
        {
            while (_paused && !_cancelRequested) Thread.Sleep(200);
            long worked = _burst.ElapsedMilliseconds;
            if (worked < BurstMs) return;
            _burst.Reset();
            Thread.Sleep((int)Math.Min(worked, MaxRestMs));
            _burst.Start();
        }

        private static void Run(List<Item> items)
        {
            var wall = Stopwatch.StartNew();
            int gcStart = GC.CollectionCount(0);
            _burst.Reset();
            _burst.Start();
            int pruned = 0;
            int rescanned = 0, scenes = 0, atomsFound = 0, presetsFound = 0, oversized = 0, failed = 0, fallbacks = 0;
            long inflatedBytes = 0;
            var stamps = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
            var rows = new List<SceneAtomRow>();
            var presets = new List<PresetFpRow>();
            var found = new List<SceneAtomExtractor.AtomRecord>();
            var large = new List<LargeJob>();
            try
            {
                VpbLocalDatabase.TryLoadSceneScanStamps(stamps);
                for (int i = 0; i < items.Count && !_cancelRequested; i++)
                {
                    _processed = i + 1;
                    Item item = items[i];
                    try
                    {
                        var fi = new FileInfo(item.VarPath);
                        if (!fi.Exists) continue;
                        item.Stamp = new[] { fi.Length, fi.LastWriteTimeUtc.Ticks, (long)ScanVersion };
                    }
                    catch { continue; }

                    long[] prev;
                    if (stamps.TryGetValue(item.Uid, out prev) && prev[0] == item.Stamp[0] && prev[1] == item.Stamp[1] && prev[2] == item.Stamp[2]) continue;

                    rows.Clear();
                    presets.Clear();
                    try
                    {
                        using (ZipFile zip = OpenZip(item.VarPath))
                        {
                            foreach (ZipEntry entry in zip)
                            {
                                if (_cancelRequested) break;
                                if (TryFingerprintPreset(zip, entry, item.Uid, presets)) continue;
                                if (!IsSceneEntry(entry)) continue;
                                if (entry.Size > MaxSceneBytes) { oversized++; continue; }
                                if (entry.Size > LargeSceneBytes)
                                {
                                    large.Add(new LargeJob { Owner = item, EntryName = entry.Name, Size = entry.Size });
                                    item.PendingLarge++;
                                    continue;
                                }
                                if (ScanEntry(zip, entry, item.Uid, found, rows, ref fallbacks, ref inflatedBytes)) scenes++;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        LogUtil.LogWarning("[VPB.SceneExtract] package scan failed " + item.Uid + ": " + ex.Message);
                        continue;
                    }
                    if (_cancelRequested) break;
                    VpbLocalDatabase.TryWriteSceneScan(item.Uid, true, rows, presets, item.PendingLarge == 0 ? item.Stamp : null);
                    rescanned++;
                    atomsFound += rows.Count;
                    presetsFound += presets.Count;
                }
                // Published per pass, not per package, so the gallery re-lists cards a handful of times instead of thousands.
                if (rescanned > 0) _generation++;

                large.Sort((a, b) => a.Size.CompareTo(b.Size));
                _total = items.Count + large.Count;
                for (int j = 0; j < large.Count && !_cancelRequested; j++)
                {
                    _processed = items.Count + j + 1;
                    LargeJob job = large[j];
                    rows.Clear();
                    presets.Clear();
                    try
                    {
                        using (ZipFile zip = OpenZip(job.Owner.VarPath))
                        {
                            ZipEntry entry = zip.GetEntry(job.EntryName);
                            if (entry != null && ScanEntry(zip, entry, job.Owner.Uid, found, rows, ref fallbacks, ref inflatedBytes)) scenes++;
                        }
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        LogUtil.LogWarning("[VPB.SceneExtract] large scene scan failed " + job.Owner.Uid + ":/" + job.EntryName + ": " + ex.Message);
                    }
                    if (_cancelRequested) break;
                    job.Owner.PendingLarge--;
                    VpbLocalDatabase.TryWriteSceneScan(job.Owner.Uid, false, rows, null, job.Owner.PendingLarge == 0 ? job.Owner.Stamp : null);
                    atomsFound += rows.Count;
                }
                if (!_cancelRequested)
                {
                    var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < items.Count; i++) live.Add(items[i].Uid);
                    pruned = VpbLocalDatabase.TryPruneScenePackages(live);
                }
                if (large.Count > 0 || pruned > 0) _generation++;
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.SceneExtract] scan aborted: " + ex.Message);
            }
            finally
            {
                _buf = null;
                _burst.Reset();
                _running = false;
                LogUtil.Log("[VPB.SceneExtract] scan done packages=" + items.Count + " rescanned=" + rescanned + " pruned=" + pruned
                    + " scenes=" + scenes + " largeScenes=" + large.Count + " personAtoms=" + atomsFound + " presets=" + presetsFound + " oversized=" + oversized
                    + " fallbacks=" + fallbacks + " failed=" + failed + " inflatedMB=" + (inflatedBytes / (1024 * 1024))
                    + " wallSec=" + (wall.ElapsedMilliseconds / 1000) + " gc0=" + (GC.CollectionCount(0) - gcStart) + " cancelled=" + _cancelRequested);
            }
        }

        private static ZipFile OpenZip(string varPath)
        {
            FileStream fs = File.Open(varPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Write | FileShare.Delete);
            var zip = new ZipFile(fs);
            zip.IsStreamOwner = true;
            return zip;
        }

        private static bool IsSceneEntry(ZipEntry entry)
        {
            if (!entry.IsFile) return false;
            string name = entry.Name;
            return name.StartsWith("Saves/scene/", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        }

        private static bool ScanEntry(ZipFile zip, ZipEntry entry, string pkgUid, List<SceneAtomExtractor.AtomRecord> found,
            List<SceneAtomRow> rows, ref int fallbacks, ref long inflatedBytes)
        {
            int length = ReadEntry(zip, entry);
            if (length < 0) return false;
            inflatedBytes += length;
            found.Clear();
            SceneAtomExtractor.Extract(_buf, length, pkgUid, found);
            if (SceneAtomExtractor.LastExtractUsedFallback) fallbacks++;
            for (int k = 0; k < found.Count; k++)
            {
                SceneAtomExtractor.AtomRecord a = found[k];
                rows.Add(new SceneAtomRow
                {
                    ScenePath = entry.Name,
                    AtomId = a.AtomId,
                    Start = a.Start,
                    End = a.End,
                    Character = a.Character,
                    Gender = (int)LooseVapGenderProbe.Resolve(a.Character, false),
                    Fps = a.Fps,
                    SkinPreset = a.SkinPreset
                });
            }
            Breathe();
            return true;
        }

        // Returns true when the entry is a Person preset (handled here), so the caller skips it as a scene.
        private static bool TryFingerprintPreset(ZipFile zip, ZipEntry entry, string pkgUid, List<PresetFpRow> presets)
        {
            if (!entry.IsFile) return false;
            string name = entry.Name;
            if (!name.StartsWith(PersonPresetPrefix, StringComparison.OrdinalIgnoreCase)) return false;
            if (!name.EndsWith(".vap", StringComparison.OrdinalIgnoreCase)) return true;
            int slash = name.IndexOf('/', PersonPresetPrefix.Length);
            if (slash < 0) return true;
            string kind = PresetFingerprint.KindForPresetFolder(name.Substring(PersonPresetPrefix.Length, slash - PersonPresetPrefix.Length));
            if (kind == null || entry.Size > MaxPresetBytes) return true;
            int length = ReadEntry(zip, entry);
            if (length <= 0) return true;
            int offset = length >= 3 && _buf[0] == 0xEF && _buf[1] == 0xBB && _buf[2] == 0xBF ? 3 : 0;
            string fp = PresetFingerprint.ComputeForPreset(System.Text.Encoding.UTF8.GetString(_buf, offset, length - offset), pkgUid, kind);
            if (fp != null) presets.Add(new PresetFpRow { InternalPath = name, Kind = kind, Fp = fp });
            Breathe();
            return true;
        }

        // Inflates into one reused buffer, resting between chunks so a 200 MB scene never runs as a single burst.
        private static int ReadEntry(ZipFile zip, ZipEntry entry)
        {
            try
            {
                long expected = entry.Size > 0 ? entry.Size : ReadChunkBytes;
                if (_buf == null || _buf.Length < expected) _buf = new byte[Math.Max(expected, 4L * 1024 * 1024)];
                int total = 0;
                using (Stream s = zip.GetInputStream(entry))
                {
                    while (true)
                    {
                        if (total == _buf.Length)
                        {
                            if (_buf.Length >= MaxSceneBytes) return -1;
                            Array.Resize(ref _buf, (int)Math.Min((long)_buf.Length * 2, MaxSceneBytes));
                        }
                        int n = s.Read(_buf, total, Math.Min(ReadChunkBytes, _buf.Length - total));
                        if (n <= 0) break;
                        total += n;
                        Breathe();
                        if (_cancelRequested) return -1;
                    }
                }
                return total;
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.SceneExtract] read failed " + entry.Name + ": " + ex.Message);
                return -1;
            }
        }
    }
}
