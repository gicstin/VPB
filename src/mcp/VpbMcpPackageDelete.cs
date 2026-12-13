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

        internal const string BusyMessage = "VaM is refreshing its packages now; nothing was moved. Retry in a few seconds.";

        /// <summary>
        /// Moves packages into DeletedPackages with VPB's own rules and mover. A blocked package (locked,
        /// missing, already deleted) is never moved; one the open scene uses only with force. One full
        /// refresh after the moves, as VPB's toolbox delete does.
        /// </summary>
        internal static VamMcpTools.Result Delete(VamMcpTools.Args a)
        {
            if (VpbMcpPackageMoves.RefreshInProgress()) return VamMcpTools.Error(BusyMessage);
            bool force = a.Has("force") && a.Bool("force");
            string root = Directory.GetCurrentDirectory();
            string dir = GalleryPanel.DeletedPackagesDir();
            var moved = new JSONArray();
            var skipped = new JSONArray();
            var warned = new JSONArray();
            var movedUids = new List<string>();
            foreach (GalleryPanel.DeleteVerdict v in Classify(Unique((JSONArray)a.Node("packages"))))
            {
                if (v.Blocked != null) { skipped.Add(Skip(v.Package, null, v.Blocked)); continue; }
                if (InUse(v) && !force) { skipped.Add(Skip(v.Package, null, InUseReason)); continue; }
                string from, to;
                if (!GalleryPanel.MovePackageToDeleted(v.Package, dir, out from, out to))
                {
                    skipped.Add(Skip(v.Package, null, "the move failed (see VaM's log)"));
                    continue;
                }
                moved.Add(Move(v.Package, Relative(root, from), Relative(root, to)));
                movedUids.Add(v.Package);
                JSONArray w = Warnings(v);
                if (w.Count > 0)
                {
                    var o = new JSONClass();
                    o["package"] = v.Package;
                    o["warnings"] = w;
                    warned.Add(o);
                }
            }
            if (movedUids.Count > 0)
            {
                try { AfterMove(movedUids); } catch (Exception ex) { LogUtil.LogError("[VPB] delete_packages gallery purge: " + ex.Message); }
                VpbMcpPackageMoves.FullRefresh("delete_packages delete");
            }
            var c = new JSONClass();
            c["moved"] = moved;
            c["skipped"] = skipped;
            c["warnings"] = warned;
            c["refreshed"].AsBool = movedUids.Count > 0;
            return VamMcpTools.Ok(c);
        }

        /// <summary>
        /// Moves .var files out of DeletedPackages into AllPackages (VPB's library), under the package's
        /// own name (a clash stamp is dropped). A package already present is skipped, never overwritten.
        /// </summary>
        internal static VamMcpTools.Result Restore(VamMcpTools.Args a)
        {
            if (VpbMcpPackageMoves.RefreshInProgress()) return VamMcpTools.Error(BusyMessage);
            string root = Path.GetFullPath(Directory.GetCurrentDirectory());
            string deletedRoot = Path.GetFullPath(GalleryPanel.DeletedPackagesDir()).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string library = Path.Combine(root, "AllPackages");
            var moved = new JSONArray();
            var skipped = new JSONArray();
            foreach (string file in Unique((JSONArray)a.Node("files")))
            {
                string full;
                try { full = Path.GetFullPath(Path.IsPathRooted(file) ? file : Path.Combine(root, file)); }
                catch { skipped.Add(Skip(null, file, "not a valid path")); continue; }
                if (!full.StartsWith(deletedRoot, StringComparison.OrdinalIgnoreCase)
                    || !full.EndsWith(".var", StringComparison.OrdinalIgnoreCase))
                {
                    skipped.Add(Skip(null, file, "not a .var file in DeletedPackages (check_packages deleted lists them)"));
                    continue;
                }
                if (!File.Exists(full)) { skipped.Add(Skip(null, file, "file not found")); continue; }
                string pkg = PackageOfFile(Path.GetFileName(full));
                string dest = Path.Combine(library, pkg + ".var");
                if (Present(pkg) || File.Exists(dest))
                {
                    skipped.Add(Skip(pkg, file, "already installed (AddonPackages or AllPackages); nothing was overwritten"));
                    continue;
                }
                try
                {
                    Directory.CreateDirectory(library);
                    File.Move(full, dest);
                }
                catch (Exception ex)
                {
                    skipped.Add(Skip(pkg, file, "the move failed: " + ex.Message));
                    continue;
                }
                moved.Add(Move(pkg, Relative(root, full), Relative(root, dest)));
            }
            if (moved.Count > 0) VpbMcpPackageMoves.FullRefresh("delete_packages restore");
            var c = new JSONClass();
            c["moved"] = moved;
            c["skipped"] = skipped;
            c["refreshed"].AsBool = moved.Count > 0;
            if (moved.Count > 0)
                c["note"] = "Restored to AllPackages (VPB's library, loaded on demand); load_packages load puts a package in AddonPackages.";
            return VamMcpTools.Ok(c);
        }

        /// <summary>lock / unlock in VPB's locked list (a locked package is never deleted); saved once.</summary>
        internal static VamMcpTools.Result SetLocks(VamMcpTools.Args a, bool locked)
        {
            LockedPackagesManager m = LockedPackagesManager.Instance;
            var changed = new List<string>();
            var unchanged = new List<string>();
            foreach (string uid in Unique((JSONArray)a.Node("packages")))
            {
                if (m.IsLocked(uid) == locked) { unchanged.Add(uid); continue; }
                m.SetLocked(uid, locked, false);
                changed.Add(uid);
            }
            if (changed.Count > 0) m.Save();
            return Changes(changed, unchanged, "now");
        }

        /// <summary>
        /// auto_install_on / off: VPB's AutoInstall and auto-load lists (and its scan whitelist when that is
        /// on), as its toolbox does; VPB acts on them when VaM next starts. Saved once.
        /// </summary>
        internal static VamMcpTools.Result SetAutoInstall(VamMcpTools.Args a, bool on)
        {
            var changed = new List<string>();
            var unchanged = new List<string>();
            bool whitelistDirty = false;
            foreach (string uid in Unique((JSONArray)a.Node("packages")))
            {
                GalleryPanel.AutoInstallStep step = GalleryPanel.SetPackageAutoInstall(uid, on);
                if (step.ScanWhitelist) whitelistDirty = true;
                (step.Any ? changed : unchanged).Add(uid);
            }
            if (changed.Count > 0) AutoLoadPackagesManager.Instance.Save();
            if (whitelistDirty) ScanWhitelistManager.Instance.Save();
            return Changes(changed, unchanged, "next_start");
        }

        private static VamMcpTools.Result Changes(List<string> changed, List<string> unchanged, string effective)
        {
            var c = new JSONClass();
            var ch = new JSONArray();
            foreach (string s in changed) ch.Add(s);
            var un = new JSONArray();
            foreach (string s in unchanged) un.Add(s);
            c["updated"] = ch;
            c["unchanged"] = un;
            c["takesEffect"] = effective;
            return VamMcpTools.Ok(c);
        }

        /// <summary>The package is on disk where VaM or VPB finds it (VPB's own resolver).</summary>
        internal static Func<string, bool> Present = uid =>
        {
            string p = GalleryPanel.ResolveVarPathForUid(uid);
            return !string.IsNullOrEmpty(p) && File.Exists(p);
        };

        private static JSONClass Skip(string package, string file, string reason)
        {
            var o = new JSONClass();
            if (package != null) o["package"] = package;
            if (file != null) o["file"] = file;
            o["reason"] = reason;
            return o;
        }

        private static JSONClass Move(string package, string from, string to)
        {
            var o = new JSONClass();
            o["package"] = package;
            o["from"] = from;
            o["to"] = to;
            return o;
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
