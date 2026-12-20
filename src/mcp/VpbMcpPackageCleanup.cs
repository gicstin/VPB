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
    /// mover. Unlike the toolbox, the apply never moves a locked file or one tagged Exclude, and moves a
    /// package the open scene uses only with force, as delete does.
    /// </summary>
    internal static class VpbMcpPackageCleanup
    {
        private static readonly Regex ExactId = new Regex(@"^[^\\/.:]+\.[^\\/.:]+\.\d+$");

        internal const string NotCandidate = "not a cleanup candidate now (check_packages cleanup lists them)";
        internal const string ExcludedReason = "tagged Exclude in VPB's cleanup view";
        internal const string InUseReason = "the open scene uses it; cleanup skips it unless force";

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

        /// <summary>How long check_packages cleanup waits for a running scan before it answers pending.</summary>
        internal static int WaitMs = 4000;

        internal static long PackageClock()
        {
            try { return FileManager.lastPackageRefreshTime.ToBinary(); } catch { return long.MinValue; }
        }

        private static readonly VpbMcpBackground<Dictionary<string, GalleryPanel.CleanupCandidate>, List<GalleryPanel.CleanupCandidate>> s_Scan =
            new VpbMcpBackground<Dictionary<string, GalleryPanel.CleanupCandidate>, List<GalleryPanel.CleanupCandidate>>(
                "cleanup scan", GalleryPanel.ScanVarCleanupFiles, GalleryPanel.FinishVarCleanupScan, PackageClock);

        internal static void Reset() { s_Scan.Reset(); }

        /// <summary>An MCP cleanup scan is queued or running (before its worker takes VPB's scan lock).</summary>
        internal static bool ScanQueuedOrRunning { get { return s_Scan.Running; } }

        /// <summary>Main thread: the current scan, or null while one runs (one is started when none is current).</summary>
        internal static List<GalleryPanel.CleanupCandidate> Poll(out string error) { return s_Scan.Poll(out error); }

        internal const string PendingNote = "VPB's cleanup scan is running: it hashes each same-id copy of a "
            + "package, so a big library takes a minute or more. Nothing was changed; call again.";

        internal static VamMcpTools.Job StartList(VamMcpTools.Args a)
        {
            return new VpbMcpPollJob<List<GalleryPanel.CleanupCandidate>>(Poll, all => Page(a, all),
                "VPB's cleanup scan", PendingNote, WaitMs);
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

        /// <summary>A duplicate whose kept copy is still there: moving it leaves the package installed.</summary>
        internal static bool KeptCopyStays(GalleryPanel.CleanupCandidate c)
        {
            return c.HasFlag(GalleryPanel.CleanupCandidateType.Duplicate)
                && !string.IsNullOrEmpty(c.KeepPath) && File.Exists(c.KeepPath);
        }

        /// <summary>delete's verdicts (open scene, dependents, auto-install) for the packages the files hold.</summary>
        private static Dictionary<string, GalleryPanel.DeleteVerdict> SceneVerdicts(List<string> files,
            Dictionary<string, GalleryPanel.CleanupCandidate> byFile)
        {
            var pkgs = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                GalleryPanel.CleanupCandidate c;
                if (!byFile.TryGetValue(file.Replace('\\', '/'), out c) || KeptCopyStays(c)) continue;
                string pkg = PackageOf(c);
                if (pkg != null && seen.Add(pkg)) pkgs.Add(pkg);
            }
            var inUse = new HashSet<string>(VpbMcpPackageMoves.InUseByScene() ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            var map = new Dictionary<string, GalleryPanel.DeleteVerdict>(StringComparer.OrdinalIgnoreCase);
            foreach (GalleryPanel.DeleteVerdict v in GalleryPanel.ClassifyForDelete(pkgs, VpbMcpPackageDelete.CurrentScenePackage(), inUse, true))
            {
                // A verdict blocked before its auto-install read (no file resolved) still warns from VPB's list.
                if (v.Blocked != null && !v.AutoInstall)
                    try { v.AutoInstall = FileEntry.AutoInstallLookup.Contains(v.Package); } catch { }
                map[v.Package] = v;
            }
            return map;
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
            bool force = a.Has("force") && a.Bool("force");
            var moved = new JSONArray();
            var skipped = new JSONArray();
            var warned = new JSONArray();
            var movedUids = new List<string>();
            // Read now, like Locked: an Exclude tag added in VPB's cleanup view after the scan still holds.
            var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { VpbLocalDatabase.TryReadCleanupExcludedUids(excluded); }
            catch { excluded.Clear(); }
            List<string> files = VpbMcpPackageDelete.Unique((JSONArray)a.Node("files"));
            Dictionary<string, GalleryPanel.DeleteVerdict> verdicts = null;
            foreach (string file in files)
            {
                GalleryPanel.CleanupCandidate c;
                string key = file.Replace('\\', '/');
                if (!byFile.TryGetValue(key, out c)) { skipped.Add(VpbMcpPackageDelete.Skip(null, file, NotCandidate)); continue; }
                string pkg = PackageOf(c);
                if (Locked(pkg)) { skipped.Add(VpbMcpPackageDelete.Skip(pkg, file, "locked")); continue; }
                if (c.IsExcluded || GalleryPanel.IsCleanupCandidateExcluded(c, excluded)) { skipped.Add(VpbMcpPackageDelete.Skip(pkg, file, ExcludedReason)); continue; }
                // The scan is kept until VaM's packages refresh: a file moved by hand since is caught here.
                if (!File.Exists(c.SourcePath)) { skipped.Add(VpbMcpPackageDelete.Skip(pkg, file, "file not found (moved since the scan)")); continue; }
                if (!string.IsNullOrEmpty(c.KeepPath) && !File.Exists(c.KeepPath))
                {
                    skipped.Add(VpbMcpPackageDelete.Skip(pkg, file, "the copy VPB keeps (" + FileOf(root, c.KeepPath) + ") is gone; check_packages cleanup scans again after a refresh"));
                    continue;
                }
                // delete's rules for the open scene: a package it uses moves only with force, and the move
                // carries delete's warnings. A duplicate leaves its kept copy installed, so nothing is lost.
                GalleryPanel.DeleteVerdict v = null;
                bool keptStays = KeptCopyStays(c);
                if (pkg != null && !keptStays)
                {
                    if (verdicts == null) verdicts = SceneVerdicts(files, byFile);
                    verdicts.TryGetValue(pkg, out v);
                }
                if (v != null && VpbMcpPackageDelete.InUse(v) && !force) { skipped.Add(VpbMcpPackageDelete.Skip(pkg, file, InUseReason)); continue; }
                string fail, dst;
                if (!GalleryPanel.MoveCleanupCandidate(c, out fail, out dst))
                {
                    skipped.Add(VpbMcpPackageDelete.Skip(pkg, file, "the move failed: " + (fail ?? "see VaM's log")));
                    continue;
                }
                moved.Add(VpbMcpPackageDelete.Move(pkg, FileOf(root, c.SourcePath), FileOf(root, dst)));
                // The gallery purge removes by uid: a duplicate's uid is its kept copy, still installed.
                if (pkg != null && !keptStays) movedUids.Add(pkg);
                if (v != null)
                {
                    JSONArray w = VpbMcpPackageDelete.Warnings(v);
                    if (w.Count > 0)
                    {
                        var o = new JSONClass();
                        o["package"] = pkg;
                        o["warnings"] = w;
                        warned.Add(o);
                    }
                }
                byFile.Remove(key);
                { var kept = s_Scan.Kept; if (kept != null) kept.Remove(c); }
            }
            if (moved.Count > 0)
            {
                if (movedUids.Count > 0)
                    try { VpbMcpPackageDelete.AfterMove(movedUids); }
                    catch (Exception ex) { LogUtil.LogError("[VPB] delete_packages cleanup gallery purge failed for "
                        + string.Join(", ", movedUids.ToArray()) + ": " + ex.Message); }
                VpbMcpPackageMoves.FullRefresh("delete_packages cleanup");
            }
            var result = new JSONClass();
            result["moved"] = moved;
            result["skipped"] = skipped;
            result["warnings"] = warned;
            result["refreshed"].AsBool = moved.Count > 0;
            if (moved.Count > 0)
                result["note"] = "check_packages deleted lists the moved files; delete_packages restore puts one back.";
            return VamMcpTools.Ok(result);
        }
    }
}
