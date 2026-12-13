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

        internal static VamMcpTools.Result List(VamMcpTools.Args a)
        {
            List<GalleryPanel.CleanupCandidate> all = GalleryPanel.ScanVarCleanup();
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
            string root = Directory.GetCurrentDirectory();
            var byFile = new Dictionary<string, GalleryPanel.CleanupCandidate>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in GalleryPanel.ScanVarCleanup())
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
                string fail, dst;
                if (!GalleryPanel.MoveCleanupCandidate(c, out fail, out dst))
                {
                    skipped.Add(VpbMcpPackageDelete.Skip(pkg, file, "the move failed: " + (fail ?? "see VaM's log")));
                    continue;
                }
                moved.Add(VpbMcpPackageDelete.Move(pkg, FileOf(root, c.SourcePath), FileOf(root, dst)));
                if (pkg != null) movedUids.Add(pkg);
                byFile.Remove(key);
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
