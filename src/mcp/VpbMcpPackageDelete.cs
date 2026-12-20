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
        /// <summary>sizeBytes as a whole number, not clamped at int's 2 GB.</summary>
        internal static void PutSize(JSONClass o, long bytes) { o["sizeBytes"].AsDouble = bytes; }

        /// <summary>A folder's subfolders and .var files (seams: one unreadable folder is reported, not fatal).</summary>
        internal static Func<string, string[]> ListDirs = Directory.GetDirectories;
        internal static Func<string, string[]> ListFiles = dir => Directory.GetFiles(dir, "*.var");
        internal const string NotInstalledReason = "not installed: give an exact installed id, 'Creator.Package.<version>'";

        /// <summary>The open scene's own package (VPB's record of it).</summary>
        internal static Func<string> CurrentScenePackage = () => VamHookPlugin.CurrentScenePackageUid;

        /// <summary>What VPB's toolbox does to the open gallery after a move (its list purge); a no-op in tests.</summary>
        internal static Action<List<string>> AfterMove = moved => VpbMcpTagStore.RefreshGallery(null, p => p.McpAfterPackagesMoved(moved));

        /// <summary>
        /// VPB's clash stamps: the toolbox delete's __yyyyMMdd_HHmmss, and the cleanup mover's
        /// (PickUniqueDestPath) __yyyyMMdd_HHmmss_fff, ..._fff_N and __&lt;guid&gt;.
        /// </summary>
        private static readonly Regex ClashStamp = new Regex(@"__(\d{8}_\d{6}(_\d{3}(_\d+)?)?|[0-9a-fA-F]{32})$");

        private static readonly Regex ExactId = new Regex(@"^[^\\/.:]+\.[^\\/.:]+\.\d+$");

        /// <summary>
        /// The installed package's own uid for an exact id ('Creator.Package.<version>', any case), or
        /// null. Never VPB's dependency resolver: that falls back to another version and takes .latest,
        /// .minN and paths, so a missing id would stand in for (and skip the lock of) a different file.
        /// </summary>
        internal static string ExactUid(string id)
        {
            if (string.IsNullOrEmpty(id) || !ExactId.IsMatch(id)) return null;
            VarPackage p = null;
            try { p = FileManager.GetPackage(id, false); } catch { }
            if (p == null || !string.Equals(p.Uid, id, StringComparison.OrdinalIgnoreCase)) return null;
            return p.Uid;
        }

        /// <summary>The verdicts for the exact ids, and the ids that are not installed packages.</summary>
        internal static List<GalleryPanel.DeleteVerdict> Classify(JSONArray ids, List<string> notInstalled)
        {
            var uids = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in Unique(ids))
            {
                string uid = ExactUid(id);
                if (uid == null) notInstalled.Add(id);
                else if (seen.Add(uid)) uids.Add(uid);
            }
            var inUse = new HashSet<string>(VpbMcpPackageMoves.InUseByScene() ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            List<GalleryPanel.DeleteVerdict> verdicts = GalleryPanel.ClassifyForDelete(uids, CurrentScenePackage(), inUse, true);
            // Refuse a move whose file is not named for the package asked for, so a delete never moves
            // some other file VPB's path lookup lands on.
            foreach (GalleryPanel.DeleteVerdict v in verdicts)
            {
                // VPB's IsLocked is case-sensitive; a key stored in another case (an older build, a hand
                // edit) still locks the package, as it does for cleanup.
                if (v.Blocked == null && VpbMcpPackageCleanup.Locked(v.Package)) v.Blocked = "locked";
                if (v.Blocked == null && !string.IsNullOrEmpty(v.Path)
                    && !string.Equals(Path.GetFileNameWithoutExtension(v.Path), v.Package, StringComparison.OrdinalIgnoreCase))
                    v.Blocked = "resolves to another file (" + v.Path.Replace('\\', '/') + ")";
            }
            return verdicts;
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
            var notInstalled = new List<string>();
            List<GalleryPanel.DeleteVerdict> verdicts = Classify((JSONArray)a.Node("packages"), notInstalled);
            foreach (string id in notInstalled)
            {
                var o = new JSONClass();
                o["package"] = id;
                o["verdict"] = "blocked";
                o["reason"] = NotInstalledReason;
                o["warnings"] = new JSONArray();
                o["dependents"].AsInt = 0;
                rows.Add(o);
            }
            foreach (GalleryPanel.DeleteVerdict v in verdicts)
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
            var unreadable = new List<string>();
            string vamRoot = Directory.GetCurrentDirectory();
            if (Directory.Exists(root)) CollectVars(root, vamRoot, files, unreadable);
            files.Sort((x, y) =>
            {
                int t = y.LastWriteTimeUtc.CompareTo(x.LastWriteTimeUtc);
                return t != 0 ? t : string.Compare(x.FullName, y.FullName, StringComparison.OrdinalIgnoreCase);
            });
            int offset = VpbMcpPackages.Offset(a), limit = VpbMcpPackages.Limit(a);
            var rows = new JSONArray();
            for (int i = offset; i < files.Count && i < offset + limit; i++)
            {
                var o = new JSONClass();
                o["file"] = Relative(vamRoot, files[i].FullName);
                // A name that is not 'Creator.Package.<version>' (e.g. a copy's 'X.Y.1_1') names no package.
                string pkg = PackageOfFile(files[i].Name);
                if (ExactId.IsMatch(pkg)) o["package"] = pkg;
                long size = 0;
                try { size = files[i].Length; } catch { }
                PutSize(o, size);
                o["modified"] = files[i].LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
                rows.Add(o);
            }
            var c = new JSONClass();
            c["files"] = rows;
            if (unreadable.Count > 0) c["unreadable"] = Strings(unreadable);
            VpbMcpPackages.Paging(c, files.Count, offset, limit);
            return VamMcpTools.Ok(c);
        }

        /// <summary>Every .var under <paramref name="dir"/>; a folder that cannot be read is listed, not fatal.</summary>
        private static void CollectVars(string dir, string vamRoot, List<FileInfo> into, List<string> unreadable)
        {
            string[] subdirs, vars;
            try
            {
                subdirs = ListDirs(dir);
                vars = ListFiles(dir);
            }
            catch (Exception)
            {
                unreadable.Add(Relative(vamRoot, dir));
                return;
            }
            foreach (string f in vars)
                if (f.EndsWith(".var", StringComparison.OrdinalIgnoreCase)) into.Add(new FileInfo(f));
            foreach (string d in subdirs)
            {
                bool link = false;
                try { link = (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0; } catch { }
                if (!link) CollectVars(d, vamRoot, into, unreadable);
            }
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
            var notInstalled = new List<string>();
            List<GalleryPanel.DeleteVerdict> verdicts = Classify((JSONArray)a.Node("packages"), notInstalled);
            foreach (string id in notInstalled) skipped.Add(Skip(id, null, NotInstalledReason));
            foreach (GalleryPanel.DeleteVerdict v in verdicts)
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
                try { AfterMove(movedUids); }
                catch (Exception ex)
                {
                    LogUtil.LogError("[VPB] delete_packages gallery purge failed for "
                        + string.Join(", ", movedUids.ToArray()) + ": " + ex.Message);
                }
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
                if (LinkBetween(deletedRoot, full))
                {
                    skipped.Add(Skip(null, file, "it sits behind a link (junction or symlink) inside DeletedPackages, "
                        + "which check_packages deleted does not list; nothing was moved"));
                    continue;
                }
                if (!File.Exists(full)) { skipped.Add(Skip(null, file, "file not found")); continue; }
                string pkg = PackageOfFile(Path.GetFileName(full));
                if (!ExactId.IsMatch(pkg))
                {
                    // Under this name it would sit in AllPackages as a file VaM cannot read as a package.
                    skipped.Add(Skip(null, file, "rename it by hand to 'Creator.Package.<version>.var' first: "
                        + "its name does not say which package it is; nothing was moved"));
                    continue;
                }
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
                c["note"] = "Restored to AllPackages (VPB's library, loaded on demand); load_packages load puts a package in AddonPackages. check_packages status can read missing for a few calls while VPB's scan runs.";
            return VamMcpTools.Ok(c);
        }

        /// <summary>
        /// The file or a folder between it and <paramref name="root"/> (a full path ending in a separator)
        /// is a reparse point. CollectVars does not follow those, so restore must not either.
        /// </summary>
        private static bool LinkBetween(string root, string full)
        {
            string p = full;
            while (p != null && p.Length > root.Length && p.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                        return true;
                }
                catch { return true; }
                p = Path.GetDirectoryName(p);
            }
            return false;
        }

        /// <summary>lock / unlock in VPB's locked list (a locked package is never deleted); saved once.</summary>
        internal static VamMcpTools.Result SetLocks(VamMcpTools.Args a, bool locked)
        {
            LockedPackagesManager m = LockedPackagesManager.Instance;
            var changed = new List<string>();
            var unchanged = new List<string>();
            var notFound = new List<string>();
            var clearedKeys = new List<string>();
            foreach (string id in Unique((JSONArray)a.Node("packages")))
            {
                // VPB's list is case-sensitive and keyed by the package's own uid. unlock also clears an
                // entry left for a package that is no longer installed.
                string uid = ExactUid(id);
                if (uid == null && !locked) uid = StoredKey(m.GetLockedPackages(), id);
                if (uid == null) { notFound.Add(id); continue; }
                if (!locked)
                {
                    // delete honours a lock stored in any case, so unlock clears every case of it.
                    var keys = StoredKeys(m.GetLockedPackages(), uid);
                    if (keys.Count == 0) { unchanged.Add(uid); continue; }
                    foreach (string k in keys) m.SetLocked(k, false, false);
                    changed.Add(uid);
                    clearedKeys.AddRange(keys);
                    continue;
                }
                if (m.IsLocked(uid)) { unchanged.Add(uid); continue; }
                m.SetLocked(uid, true, false);
                changed.Add(uid);
            }
            bool saved = true;
            if (changed.Count > 0)
            {
                SaveLocks();
                saved = OnDisk(LockedFile, locked ? changed : clearedKeys, locked);
            }
            return Changes(changed, unchanged, notFound, "now", saved, "locked list");
        }

        internal const string LockedFile = "locked_packages.json", AutoLoadFile = "autoload_packages.json";

        /// <summary>VPB's own save of its locked list (a seam: a failed save is only logged by VPB).</summary>
        internal static Action SaveLocks = () => LockedPackagesManager.Instance.Save();

        /// <summary>The entry a list holds for <paramref name="id"/>, matched ignoring case (VPB keys are case-sensitive).</summary>
        private static string StoredKey(IEnumerable<string> list, string id)
        {
            if (list == null) return null;
            foreach (string k in list) if (string.Equals(k, id, StringComparison.OrdinalIgnoreCase)) return k;
            return null;
        }

        /// <summary>Every entry a list holds for <paramref name="id"/>, matched ignoring case.</summary>
        private static List<string> StoredKeys(IEnumerable<string> list, string id)
        {
            var keys = new List<string>();
            if (list != null)
                foreach (string k in list) if (string.Equals(k, id, StringComparison.OrdinalIgnoreCase)) keys.Add(k);
            return keys;
        }

        /// <summary>
        /// VPB's list file holds (or lacks) each key: its managers log a failed save and carry on, so the
        /// reply reads the file back rather than trusting the call.
        /// </summary>
        private static bool OnDisk(string fileName, List<string> keys, bool present)
        {
            try
            {
                string path = Path.Combine(Path.Combine(Path.Combine(Path.Combine(Directory.GetCurrentDirectory(), "Saves"), "PluginData"), "VPB"), fileName);
                var onDisk = new HashSet<string>();
                if (File.Exists(path))
                {
                    JSONArray list = JSON.Parse(File.ReadAllText(path)) as JSONArray;
                    if (list == null) return false;
                    foreach (JSONNode n in list) onDisk.Add(n.Value);
                }
                foreach (string k in keys) if (onDisk.Contains(k) != present) return false;
                return true;
            }
            catch { return false; }
        }

        /// <summary>Removes a package's AutoInstall and auto-load entries directly (its file may be gone).</summary>
        private static bool ClearAutoInstallEntries(string key)
        {
            bool any = false;
            if (FileEntry.AutoInstallLookup.Contains(key))
            {
                any = true;
                // As VPB's own SetPackageAutoInstall: a failed write of AutoInstall.txt is logged.
                try { FileEntry.SetAutoInstallKey(key, false); }
                catch (Exception ex) { LogUtil.LogError("[VPB] auto_install_off " + key + ": " + ex.Message); }
            }
            if (AutoLoadPackagesManager.Instance.IsAutoLoad(key)) { AutoLoadPackagesManager.Instance.SetAutoLoad(key, false, false); any = true; }
            return any;
        }

        /// <summary>
        /// auto_install_on / off: VPB's AutoInstall and auto-load lists (and its scan whitelist when that is
        /// on), as its toolbox does; VPB acts on them when VaM next starts. Saved once.
        /// </summary>
        internal static VamMcpTools.Result SetAutoInstall(VamMcpTools.Args a, bool on)
        {
            var changed = new List<string>();
            var unchanged = new List<string>();
            var notFound = new List<string>();
            bool whitelistDirty = false;
            foreach (string id in Unique((JSONArray)a.Node("packages")))
            {
                string uid = ExactUid(id);
                if (uid == null && !on)
                {
                    // An entry left for a package that is no longer installed can still be cleared.
                    var stored = new List<string>(FileEntry.AutoInstallLookup);
                    stored.AddRange(AutoLoadPackagesManager.Instance.GetAutoLoadPackages());
                    uid = StoredKey(stored, id);
                    if (uid != null && ClearAutoInstallEntries(uid)) { changed.Add(uid); continue; }
                }
                if (uid == null) { notFound.Add(id); continue; }
                GalleryPanel.AutoInstallStep step = GalleryPanel.SetPackageAutoInstall(uid, on);
                if (step.ScanWhitelist) whitelistDirty = true;
                // VPB's own path needs the file; with it gone, clear the entries directly.
                bool cleared = !on && ClearAutoInstallEntries(uid);
                (step.Any || cleared ? changed : unchanged).Add(uid);
            }
            // VPB logs a failed write of each list and carries on: read every list it wrote back.
            var unsaved = new List<string>();
            if (changed.Count > 0)
            {
                AutoLoadPackagesManager.Instance.Save();
                if (!OnDisk(AutoLoadFile, changed, on)) unsaved.Add("auto-load list");
                if (!AutoInstallFileMatches(changed)) unsaved.Add("AutoInstall list");
            }
            if (whitelistDirty)
            {
                ScanWhitelistManager.Instance.Save();
                if (!ScanWhitelistManager.Instance.FileMatchesMemory()) unsaved.Add("scan whitelist");
            }
            return Changes(changed, unchanged, notFound, "next_start", unsaved.Count == 0,
                string.Join(" and ", unsaved.ToArray()));
        }

        /// <summary>AutoInstall.txt agrees with VPB's AutoInstall list in memory for each key.</summary>
        private static bool AutoInstallFileMatches(List<string> keys)
        {
            try
            {
                var onDisk = new HashSet<string>();
                string path = GlobalInfo.AutoInstallPath;
                if (File.Exists(path))
                {
                    // VPB writes it with JsonUtility: {"names":[...]}.
                    JSONArray names = JSON.Parse(File.ReadAllText(path))["names"] as JSONArray;
                    if (names == null) return false;
                    foreach (JSONNode n in names) onDisk.Add(n.Value);
                }
                else if (Directory.Exists(path)) return false;
                HashSet<string> live = FileEntry.AutoInstallLookup;
                foreach (string k in keys) if (onDisk.Contains(k) != live.Contains(k)) return false;
                return true;
            }
            catch { return false; }
        }

        private static VamMcpTools.Result Changes(List<string> changed, List<string> unchanged, List<string> notFound,
            string effective, bool saved, string listName)
        {
            var c = new JSONClass();
            c["updated"] = Strings(changed);
            c["unchanged"] = Strings(unchanged);
            c["notFound"] = Strings(notFound);
            c["takesEffect"] = effective;
            c["saved"].AsBool = saved;
            if (!saved)
                c["note"] = "VPB could not save its " + listName + " (see VaM's log): the change holds only until VaM closes.";
            return VamMcpTools.Ok(c);
        }

        private static JSONArray Strings(List<string> items)
        {
            var a = new JSONArray();
            foreach (string s in items) a.Add(s);
            return a;
        }

        /// <summary>
        /// This exact package is installed: its file is in AddonPackages or AllPackages, or VPB has it
        /// registered at a path that exists. Another version of it does not count.
        /// </summary>
        internal static Func<string, bool> Present = uid =>
        {
            string root = Directory.GetCurrentDirectory();
            if (File.Exists(Path.Combine(Path.Combine(root, "AddonPackages"), uid + ".var"))) return true;
            if (File.Exists(Path.Combine(Path.Combine(root, "AllPackages"), uid + ".var"))) return true;
            if (ExactUid(uid) == null) return false;
            VarPackage p = null;
            try { p = FileManager.GetPackage(uid, false); } catch { }
            return p != null && !string.IsNullOrEmpty(p.Path) && File.Exists(p.Path);
        };

        internal static JSONClass Skip(string package, string file, string reason)
        {
            var o = new JSONClass();
            if (package != null) o["package"] = package;
            if (file != null) o["file"] = file;
            o["reason"] = reason;
            return o;
        }

        internal static JSONClass Move(string package, string from, string to)
        {
            var o = new JSONClass();
            if (package != null) o["package"] = package;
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
