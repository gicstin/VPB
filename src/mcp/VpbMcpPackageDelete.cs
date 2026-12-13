using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>
    /// Deleting and restoring packages through VPB's own rules and mover (GalleryPanel.ClassifyForDelete,
    /// MovePackageToDeleted). Nothing is deleted for good: a delete moves the file into DeletedPackages, and
    /// restore moves it back into the library.
    /// </summary>
    internal static class VpbMcpPackageDelete
    {
        internal const string InUseReason = "the open scene uses it; delete skips it unless force";

        /// <summary>The open scene's own package (VPB's record of it).</summary>
        internal static Func<string> CurrentScenePackage = () => VamHookPlugin.CurrentScenePackageUid;

        /// <summary>What VPB's toolbox does to the open gallery after a move (its list purge); a no-op in tests.</summary>
        internal static Action<List<string>> AfterMove = moved => VpbMcpTagStore.RefreshGallery(null, p => p.McpAfterPackagesMoved(moved));

        private static readonly Regex ClashStamp = new Regex(@"__\d{8}_\d{6}$");

        /// <summary>VPB's verdict for each package, with the open-scene rule delete applies.</summary>
        internal static List<GalleryPanel.DeleteVerdict> Classify(IEnumerable<string> uids)
        {
            var inUse = new HashSet<string>(VpbMcpPackageMoves.InUseByScene() ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            return GalleryPanel.ClassifyForDelete(uids, CurrentScenePackage(), inUse, true);
        }

        internal static bool InUse(GalleryPanel.DeleteVerdict v) { return v.LoadedScene || v.UsedByScene; }

        internal static JSONArray Warnings(GalleryPanel.DeleteVerdict v)
        {
            var w = new JSONArray();
            if (v.LoadedScene) w.Add("it is the open scene's package");
            if (v.UsedByScene) w.Add("the open scene uses it");
            if (v.Dependents > 0) w.Add(v.Dependents + " installed packages depend on it");
            if (v.AutoInstall) w.Add("it is marked for auto-install");
            return w;
        }

        internal static VamMcpTools.Result CheckDelete(VamMcpTools.Args a)
        {
            var rows = new JSONArray();
            foreach (GalleryPanel.DeleteVerdict v in Classify(Unique((JSONArray)a.Node("packages"))))
            {
                var o = new JSONClass();
                o["package"] = v.Package;
                if (v.Blocked != null)
                {
                    o["verdict"] = "blocked";
                    o["reason"] = v.Blocked;
                }
                else if (InUse(v))
                {
                    o["verdict"] = "in_use";
                    o["reason"] = InUseReason;
                }
                else o["verdict"] = "delete";
                o["warnings"] = Warnings(v);
                o["dependents"].AsInt = v.Dependents;
                rows.Add(o);
            }
            var c = new JSONClass();
            c["verdicts"] = rows;
            return VamMcpTools.Ok(c);
        }

        /// <summary>The ids in the order given, each once (case-insensitive).</summary>
        internal static List<string> Unique(JSONArray list)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            foreach (JSONNode n in list) if (seen.Add(n.Value)) result.Add(n.Value);
            return result;
        }

        /// <summary>The package a DeletedPackages file name holds: the name without .var and a clash stamp.</summary>
        internal static string PackageOfFile(string fileName)
        {
            string stem = Path.GetFileNameWithoutExtension(fileName);
            return ClashStamp.Replace(stem, "");
        }

        internal static VamMcpTools.Result ListDeleted(VamMcpTools.Args a)
        {
            string root = GalleryPanel.DeletedPackagesDir();
            var files = new List<FileInfo>();
            if (Directory.Exists(root))
                foreach (string f in Directory.GetFiles(root, "*.var", SearchOption.AllDirectories))
                    files.Add(new FileInfo(f));
            files.Sort((x, y) =>
            {
                int t = y.LastWriteTimeUtc.CompareTo(x.LastWriteTimeUtc);
                return t != 0 ? t : string.Compare(x.FullName, y.FullName, StringComparison.OrdinalIgnoreCase);
            });
            int offset = VpbMcpPackages.Offset(a), limit = VpbMcpPackages.Limit(a);
            string vamRoot = Directory.GetCurrentDirectory();
            var rows = new JSONArray();
            for (int i = offset; i < files.Count && i < offset + limit; i++)
            {
                var o = new JSONClass();
                o["file"] = Relative(vamRoot, files[i].FullName);
                o["package"] = PackageOfFile(files[i].Name);
                o["sizeBytes"].AsInt = (int)Math.Min(files[i].Length, int.MaxValue);
                o["modified"] = files[i].LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ");
                rows.Add(o);
            }
            var c = new JSONClass();
            c["files"] = rows;
            VpbMcpPackages.Paging(c, files.Count, offset, limit);
            return VamMcpTools.Ok(c);
        }

        /// <summary>A path under the VaM root as 'Folder/File.var'.</summary>
        internal static string Relative(string vamRoot, string full)
        {
            string root = Path.GetFullPath(vamRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string f = Path.GetFullPath(full);
            if (f.StartsWith(root, StringComparison.OrdinalIgnoreCase)) f = f.Substring(root.Length);
            return f.Replace('\\', '/');
        }
    }
}
