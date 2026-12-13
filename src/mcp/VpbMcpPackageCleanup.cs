using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>
    /// VPB's package cleanup scan (GalleryPanel.ScanVarCleanup: duplicates, old versions, damaged files),
    /// listed by check_packages cleanup and applied by delete_packages cleanup with the toolbox's own
    /// mover. Unlike the toolbox, the apply never moves a locked file or one tagged Exclude.
    /// </summary>
    internal static class VpbMcpPackageCleanup
    {
        private static readonly Regex ExactId = new Regex(@"^[^\\/.:]+\.[^\\/.:]+\.\d+$");

        internal const string NotCandidate = "not a cleanup candidate now (check_packages cleanup lists them)";
        internal const string ExcludedReason = "tagged Exclude in VPB's cleanup view";

        internal static string Kind(GalleryPanel.CleanupCandidateType t)
        {
            switch (t)
            {
                case GalleryPanel.CleanupCandidateType.Duplicate: return "duplicate";
                case GalleryPanel.CleanupCandidateType.OldVersion: return "old_version";
                default: return "damaged";
            }
        }

        private static readonly GalleryPanel.CleanupCandidateType[] Kinds =
        {
            GalleryPanel.CleanupCandidateType.Duplicate,
            GalleryPanel.CleanupCandidateType.OldVersion,
            GalleryPanel.CleanupCandidateType.Damaged,
        };

        /// <summary>The candidate's file as 'Folder/File.var' under the VaM root.</summary>
        internal static string FileOf(string vamRoot, string path)
        {
            try { return VpbMcpPackageDelete.Relative(vamRoot, Path.IsPathRooted(path) ? path : Path.Combine(vamRoot, path)); }
            catch { return (path ?? "").Replace('\\', '/'); }
        }

        /// <summary>The package a candidate holds, when its name is an exact id ('Creator.Package.N').</summary>
        internal static string PackageOf(GalleryPanel.CleanupCandidate c)
        {
            string pkg = c.PackageUid;
            if (string.IsNullOrEmpty(pkg))
                try { pkg = Path.GetFileNameWithoutExtension(c.SourcePath); } catch { pkg = null; }
            return pkg != null && ExactId.IsMatch(pkg) ? pkg : null;
        }

        /// <summary>VPB's lock list holds this package (any case: its keys are stored as given).</summary>
        internal static bool Locked(string package)
        {
            if (string.IsNullOrEmpty(package) || LockedPackagesManager.Instance == null) return false;
            foreach (string k in LockedPackagesManager.Instance.GetLockedPackages())
                if (string.Equals(k, package, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ---- The scan, in the background ----
        // VPB's toolbox scans on the main thread; on a big library that freezes VaM for a minute or more
        // (hashing each same-id, same-size copy), far past what an MCP call may wait. So the file half
        // runs on a worker, the rest on the main thread, and the result is kept until VaM's packages
        // refresh (FileManager.lastPackageRefreshTime, the toolbox cache's own clock).

        /// <summary>Starts the file scan off the main thread (tests run it at once).</summary>
        internal static Action<Action> StartWorker = work => System.Threading.ThreadPool.QueueUserWorkItem(_ => work());

        /// <summary>How long check_packages cleanup waits for a running scan before it answers pending.</summary>
        internal static int WaitMs = 4000;

        private static readonly object s_Lock = new object();
        private static bool s_Running;
        private static long s_StartClock;
        private static Dictionary<string, GalleryPanel.CleanupCandidate> s_Files;
        private static string s_Error;
        private static List<GalleryPanel.CleanupCandidate> s_Done;
        private static long s_DoneClock;
        private static System.Diagnostics.Stopwatch s_Watch;

        private static long Clock()
        {
            try { return FileManager.lastPackageRefreshTime.ToBinary(); } catch { return long.MinValue; }
        }

        internal static void Reset()
        {
            lock (s_Lock)
            {
                s_Running = false;
                s_Files = null;
                s_Error = null;
                s_Done = null;
                s_DoneClock = long.MinValue;
            }
        }

        /// <summary>
        /// Main thread: the current scan, or null while one runs (one is started when none is current).
        /// error is set once when the worker failed.
        /// </summary>
        internal static List<GalleryPanel.CleanupCandidate> Poll(out string error)
        {
            error = null;
            long now = Clock();
            lock (s_Lock)
            {
                List<GalleryPanel.CleanupCandidate> ready = TakeFinished(now, out error);
                if (ready != null || error != null) return ready;
                if (s_Running) return null;
                s_Running = true;
                s_StartClock = now;
                s_Watch = System.Diagnostics.Stopwatch.StartNew();
            }
            StartWorker(() =>
            {
                Dictionary<string, GalleryPanel.CleanupCandidate> files = null;
                string err = null;
                try { files = GalleryPanel.ScanVarCleanupFiles(); }
                catch (Exception ex) { err = ex.Message; }
                lock (s_Lock)
                {
                    s_Files = files;
                    s_Error = err;
                    s_Running = false;
                }
            });
            lock (s_Lock) return TakeFinished(now, out error);
        }

        /// <summary>Under s_Lock: the kept result if current, else a finished worker's, finished here.</summary>
        private static List<GalleryPanel.CleanupCandidate> TakeFinished(long now, out string error)
        {
            error = null;
            if (s_Done != null && s_DoneClock == now) return s_Done;
            if (s_Error != null)
            {
                error = s_Error;
                s_Error = null;
                s_Files = null;
                return null;
            }
            if (s_Files == null || s_Running) return null;
            var files = s_Files;
            s_Files = null;
            if (s_StartClock != now) return null; // packages changed while it ran: the caller starts another
            s_Done = GalleryPanel.FinishVarCleanupScan(files);
            s_DoneClock = now;
            LogUtil.LogWarning("[VPB] MCP cleanup scan: " + s_Done.Count + " candidates in "
                + (s_Watch != null ? s_Watch.ElapsedMilliseconds : 0) + " ms (off the main thread)");
            return s_Done;
        }

        internal const string PendingNote = "VPB's cleanup scan is running: it hashes each same-id copy of a "
            + "package, so a big library takes a minute or more. Nothing was changed; call again.";

        internal static VamMcpTools.Job StartList(VamMcpTools.Args a) { return new ListJob(a); }

        private sealed class ListJob : VamMcpTools.Job
        {
            private readonly VamMcpTools.Args m_Args;
            private System.Diagnostics.Stopwatch m_Watch;

            public ListJob(VamMcpTools.Args a) { m_Args = a; }

            /// <summary>Bounded by WaitMs, not by frames.</summary>
            public override int MaxSteps { get { return int.MaxValue; } }

            public override VamMcpTools.Result Step()
            {
                if (m_Watch == null) m_Watch = System.Diagnostics.Stopwatch.StartNew();
                string error;
                List<GalleryPanel.CleanupCandidate> all = Poll(out error);
                if (error != null) return VamMcpTools.Error("VPB's cleanup scan failed: " + error);
                if (all != null) return Page(m_Args, all);
                if (m_Watch.ElapsedMilliseconds < WaitMs) return null;
                var c = new JSONClass();
                c["pending"].AsBool = true;
                c["note"] = PendingNote;
                return VamMcpTools.Ok(c);
            }
        }

        private static VamMcpTools.Result Page(VamMcpTools.Args a, List<GalleryPanel.CleanupCandidate> all)
        {
            string root = Directory.GetCurrentDirectory();
            var counts = new Dictionary<string, int> { { "duplicate", 0 }, { "old_version", 0 }, { "damaged", 0 } };
            foreach (var c in all)
                foreach (var k in Kinds)
                    if (c.HasFlag(k)) counts[Kind(k)]++;
            int offset = VpbMcpPackages.Offset(a), limit = VpbMcpPackages.Limit(a);
            var rows = new JSONArray();
            for (int i = offset; i < all.Count && i < offset + limit; i++)
            {
                var c = all[i];
                var o = new JSONClass();
                o["file"] = FileOf(root, c.SourcePath);
                string pkg = PackageOf(c);
                if (pkg != null) o["package"] = pkg;
                var kinds = new JSONArray();
                foreach (var k in Kinds) if (c.HasFlag(k)) kinds.Add(Kind(k));
                o["kinds"] = kinds;
                var reasons = new List<string>(c.Reasons);
                reasons.Sort(StringComparer.OrdinalIgnoreCase);
                var r = new JSONArray();
                foreach (string s in reasons) r.Add(s);
                o["reasons"] = r;
                o["locked"].AsBool = Locked(pkg);
                o["excluded"].AsBool = c.IsExcluded;
                if (!string.IsNullOrEmpty(c.KeepPath)) o["keep"] = FileOf(root, c.KeepPath);
                rows.Add(o);
            }
            var result = new JSONClass();
            result["candidates"] = rows;
            var cj = new JSONClass();
            foreach (var kv in counts) cj[kv.Key].AsInt = kv.Value;
            result["counts"] = cj;
            VpbMcpPackages.Paging(result, all.Count, offset, limit);
            return VamMcpTools.Ok(result);
        }

        /// <summary>
        /// Moves the named files with VPB's cleanup mover (DeletedPackages/&lt;kind&gt;), each only if a fresh
        /// scan still lists it and it is neither locked nor tagged Exclude. One full refresh after the moves.
        /// </summary>
        internal static VamMcpTools.Result Apply(VamMcpTools.Args a)
        {
            if (VpbMcpPackageMoves.RefreshInProgress()) return VamMcpTools.Error(VpbMcpPackageDelete.BusyMessage);
            string scanError;
            List<GalleryPanel.CleanupCandidate> scan = Poll(out scanError);
            if (scanError != null) return VamMcpTools.Error("VPB's cleanup scan failed: " + scanError);
            if (scan == null)
            {
                var p = new JSONClass();
                p["moved"] = new JSONArray();
                p["skipped"] = new JSONArray();
                p["refreshed"].AsBool = false;
                p["pending"].AsBool = true;
                p["note"] = "Nothing was moved: it applies a finished scan. " + PendingNote;
                return VamMcpTools.Ok(p);
            }
            string root = Directory.GetCurrentDirectory();
            var byFile = new Dictionary<string, GalleryPanel.CleanupCandidate>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in scan)
            {
                string f = FileOf(root, c.SourcePath);
                if (!byFile.ContainsKey(f)) byFile[f] = c;
            }
            var moved = new JSONArray();
            var skipped = new JSONArray();
            var movedUids = new List<string>();
            foreach (string file in VpbMcpPackageDelete.Unique((JSONArray)a.Node("files")))
            {
                GalleryPanel.CleanupCandidate c;
                string key = file.Replace('\\', '/');
                if (!byFile.TryGetValue(key, out c)) { skipped.Add(VpbMcpPackageDelete.Skip(null, file, NotCandidate)); continue; }
                string pkg = PackageOf(c);
                if (Locked(pkg)) { skipped.Add(VpbMcpPackageDelete.Skip(pkg, file, "locked")); continue; }
                if (c.IsExcluded) { skipped.Add(VpbMcpPackageDelete.Skip(pkg, file, ExcludedReason)); continue; }
                // The scan is kept until VaM's packages refresh: a file moved by hand since is caught here.
                if (!File.Exists(c.SourcePath)) { skipped.Add(VpbMcpPackageDelete.Skip(pkg, file, "file not found (moved since the scan)")); continue; }
                if (!string.IsNullOrEmpty(c.KeepPath) && !File.Exists(c.KeepPath))
                {
                    skipped.Add(VpbMcpPackageDelete.Skip(pkg, file, "the copy VPB keeps (" + FileOf(root, c.KeepPath) + ") is gone; check_packages cleanup scans again after a refresh"));
                    continue;
                }
                string fail, dst;
                if (!GalleryPanel.MoveCleanupCandidate(c, out fail, out dst))
                {
                    skipped.Add(VpbMcpPackageDelete.Skip(pkg, file, "the move failed: " + (fail ?? "see VaM's log")));
                    continue;
                }
                moved.Add(VpbMcpPackageDelete.Move(pkg, FileOf(root, c.SourcePath), FileOf(root, dst)));
                if (pkg != null) movedUids.Add(pkg);
                byFile.Remove(key);
                lock (s_Lock) if (s_Done != null) s_Done.Remove(c);
            }
            if (moved.Count > 0)
            {
                try { VpbMcpPackageDelete.AfterMove(movedUids); }
                catch (Exception ex) { LogUtil.LogError("[VPB] delete_packages cleanup gallery purge: " + ex.Message); }
                VpbMcpPackageMoves.FullRefresh("delete_packages cleanup");
            }
            var result = new JSONClass();
            result["moved"] = moved;
            result["skipped"] = skipped;
            result["refreshed"].AsBool = moved.Count > 0;
            if (moved.Count > 0)
                result["note"] = "check_packages deleted lists the moved files; delete_packages restore puts one back.";
            return VamMcpTools.Ok(result);
        }
    }
}
