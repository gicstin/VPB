using System;
using System.Collections.Generic;
using System.Text;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    internal static class VpbMcpPackageMoves
    {
        internal static Func<bool> RefreshInProgress = () => VamScanFilter.IsVamRefreshInProgress;

        /// <summary>The saved file alone misses what was added since the last save, and everything in a scene never saved.</summary>
        internal static Func<ICollection<string>> InUseByScene = delegate
        {
            string scene = VamHookPlugin.CurrentSceneSaveName;
            List<string> saved = string.IsNullOrEmpty(scene) ? null : VpbMcpPackageStatus.SceneClosure(scene);
            return InUseIn(saved, LiveSceneJson());
        };

        internal static Func<string, bool> IsScanExcluded = delegate(string uid)
        {
            VarPackage p = FileManager.GetPackage(uid, false);
            return p != null && ScanWhitelistManager.Instance.IsPackageScanExcluded(uid, p.Path);
        };

        internal static Func<string> LiveSceneJson = delegate
        {
            UnreadInScene.Clear();
            SuperController sc = SuperController.singleton;
            if (sc == null) return null;
            return SceneJson(() =>
            {
                JSONClass j = sc.GetSaveJSON(null, true, true);
                return j == null ? null : j.ToString();
            }, () => StorablesOf(sc), UnreadInScene);
        };

        internal static readonly List<string> UnreadInScene = new List<string>();

        /// <summary>One plugin that throws when it is saved makes VaM's whole scene save throw, so the scene is then read storable by storable.</summary>
        internal static string SceneJson(Func<string> whole, Func<IEnumerable<KeyValuePair<string, Func<string>>>> pieces, List<string> unread)
        {
            try { return whole(); }
            catch { }
            var all = new StringBuilder();
            foreach (KeyValuePair<string, Func<string>> piece in pieces())
            {
                try { all.AppendLine(piece.Value()); }
                catch { unread.Add(piece.Key); }
            }
            return all.ToString();
        }

        private static IEnumerable<KeyValuePair<string, Func<string>>> StorablesOf(SuperController sc)
        {
            foreach (Atom atom in sc.GetAtoms())
            {
                if (atom == null) continue;
                foreach (string id in atom.GetStorableIDs())
                {
                    JSONStorable storable = atom.GetStorableByID(id);
                    if (storable == null) continue;
                    yield return new KeyValuePair<string, Func<string>>(atom.uid + "/" + id,
                        () => storable.GetJSON(true, true, true).ToString());
                }
            }
        }

        internal static void WarnUnread(JSONArray warnings)
        {
            if (UnreadInScene.Count == 0) return;
            warnings.Add("the open scene may use it: VaM could not save " + string.Join(", ", UnreadInScene.ToArray())
                + ", so what that uses is unknown");
        }

        internal static ICollection<string> InUseIn(ICollection<string> savedClosure, string liveSceneJson)
        {
            var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (savedClosure != null) foreach (string u in savedClosure) all.Add(u);
            if (!string.IsNullOrEmpty(liveSceneJson))
            {
                var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                SceneLoadingUtils.CollectPackageUidsFromContent(liveSceneJson, named, null);
                foreach (string u in named) VpbMcpPackageStatus.AddWithDependencies(u, all);
            }
            return new List<string>(all);
        }

        internal static Action<string, List<string>> Refresh = delegate(string reason, List<string> moved)
        {
            FileManagerBridge.Refresh(reason, RefreshScope.InstallOnly, moved);
        };

        /// <summary>One requested package (with its dependencies) per frame and ONE refresh at the end: VPB's install byte-copies each .var, so a whole call in one frame freezes VaM.</summary>
        internal static VamMcpTools.Job StartLoad(VamMcpTools.Args a)
        {
            if (RefreshInProgress())
                return new VpbMcpModeTool.DoneJob(VamMcpTools.Error(
                    "VaM is refreshing its packages now; nothing was moved. Retry in a few seconds."));
            var uids = new List<string>();
            foreach (JSONNode n in (JSONArray)a.Node("packages")) uids.Add(n.Value);
            return new LoadJob(uids, !a.Has("withDependencies") || a.Bool("withDependencies"));
        }

        private sealed class LoadJob : VamMcpTools.Job
        {
            private readonly List<string> m_Uids;
            private readonly bool m_WithDeps;
            private readonly JSONArray m_Moved = new JSONArray();
            private readonly JSONArray m_Skipped = new JSONArray();
            private readonly List<string> m_Missing = new List<string>();
            private readonly List<string> m_MovedUids = new List<string>();
            private int m_Next;

            public LoadJob(List<string> uids, bool withDeps) { m_Uids = uids; m_WithDeps = withDeps; }

            public override int MaxSteps { get { return m_Uids.Count + 2; } }

            public override VamMcpTools.Result Step()
            {
                bool stopped = false;
                if (m_Next < m_Uids.Count)
                {
                    // A VaM refresh that starts mid-job stops the moves, as delete, unload and restore
                    // refuse during one; what moved stays moved and is reported.
                    if (m_Next > 0 && RefreshInProgress())
                    {
                        stopped = true;
                        while (m_Next < m_Uids.Count) m_Skipped.Add(Skip(m_Uids[m_Next++], "refresh_in_progress"));
                    }
                    else
                    {
                        LoadOne(m_Uids[m_Next++]);
                        if (m_Next < m_Uids.Count) return null;
                    }
                }
                JSONClass c = Done(m_Moved, m_Skipped, m_MovedUids, "load_packages load");
                var miss = new JSONArray();
                foreach (string m in m_Missing) miss.Add(m);
                c["missingDependencies"] = miss;
                var notes = new List<string>();
                if (stopped)
                    notes.Add("VaM began refreshing its packages, so the packages skipped as refresh_in_progress were "
                        + "not moved; call load again for them once it ends.");
                if (m_WithDeps && Settings.Instance != null && Settings.Instance.LoadDependenciesWithPackage != null
                    && !Settings.Instance.LoadDependenciesWithPackage.Value)
                    notes.Add("VPB's 'load dependencies with package' setting is off, so only the packages themselves moved.");
                var excluded = new JSONArray();
                foreach (string uid in m_MovedUids)
                {
                    bool ex = false;
                    try { ex = IsScanExcluded(uid); } catch { }
                    if (ex) excluded.Add(uid);
                }
                if (excluded.Count > 0)
                {
                    c["scanExcluded"] = excluded;
                    notes.Add("The packages in scanExcluded are outside VPB's scan whitelist, so VaM's startup scan skips "
                        + "them; VPB registers each on demand when a scene or plugin needs it. To see one in VaM's own "
                        + "browsers now, whitelist_add_package it, then refresh.");
                }
                if (notes.Count > 0) c["note"] = string.Join(" ", notes.ToArray());
                return VamMcpTools.Ok(c);
            }

            private void LoadOne(string uid)
            {
                VarPackage p = FileManager.GetPackage(uid, false);
                if (p == null) { m_Skipped.Add(Skip(uid, "not_found")); return; }
                var counts = new VarPackage.InstallLogCounts();
                counts.Records = new List<VarPackage.InstallRecord>();
                counts.MissingDependencies = new List<string>();
                try
                {
                    if (m_WithDeps) p.InstallRecursive(m_MovedUids, counts);
                    else p.InstallSelfForOperation(m_MovedUids, counts);
                }
                catch (Exception e)
                {
                    m_Skipped.Add(Skip(uid, "failed", e.Message));
                }
                foreach (VarPackage.InstallRecord r in counts.Records)
                {
                    if (r.Outcome == VarPackage.InstallOutcome.Moved) m_Moved.Add(Move(r.Uid, r.From, r.To));
                    else if (r.Uid == p.Uid) m_Skipped.Add(Skip(r.Uid, Reason(r.Outcome)));
                    // A dependency already in AddonPackages is the normal case: not worth a skip line.
                    else if (r.Outcome != VarPackage.InstallOutcome.AlreadyLoaded) m_Skipped.Add(Skip(r.Uid, Reason(r.Outcome)));
                }
                foreach (string m in counts.MissingDependencies) if (!m_Missing.Contains(m)) m_Missing.Add(m);
            }
        }

        internal static VamMcpTools.Result Unload(VamMcpTools.Args a)
        {
            if (RefreshInProgress())
                return VamMcpTools.Error("VaM is refreshing its packages now; nothing was moved. Retry in a few seconds.");
            bool force = a.Has("force") && a.Bool("force");
            var inUse = new HashSet<string>(InUseByScene() ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            var moved = new JSONArray();
            var skipped = new JSONArray();
            var movedUids = new List<string>();
            foreach (JSONNode n in (JSONArray)a.Node("packages"))
            {
                string uid = n.Value;
                VarPackage p = FileManager.GetPackage(uid, false);
                if (p == null) { skipped.Add(Skip(uid, "not_found")); continue; }
                if (!force && inUse.Contains(p.Uid)) { skipped.Add(Skip(p.Uid, "in_use_by_scene")); continue; }
                string from = p.Path;
                VarPackage.UninstallOutcome outcome;
                try
                {
                    if (p.UninstallSelf(out outcome))
                    {
                        moved.Add(Move(p.Uid, from, p.Path));
                        movedUids.Add(p.Uid);
                    }
                    else skipped.Add(Skip(p.Uid, Reason(outcome)));
                }
                catch (Exception e) { skipped.Add(Skip(p.Uid, "failed", e.Message)); }
            }
            JSONClass c = Done(moved, skipped, movedUids, "load_packages unload");
            // VPB's startup auto-install moves such a package back into AddonPackages (VamHookPlugin.TryAutoInstall).
            var warned = new JSONArray();
            foreach (string uid in movedUids)
            {
                bool auto = false;
                try { auto = FileEntry.AutoInstallLookup.Contains(uid); } catch { }
                var o = new JSONClass();
                var w = new JSONArray();
                if (auto)
                    w.Add("it is marked for auto-install: VPB moves it back into AddonPackages when VaM next starts "
                        + "(auto_install_off stops that)");
                WarnUnread(w);
                if (w.Count == 0) continue;
                o["package"] = uid;
                o["warnings"] = w;
                warned.Add(o);
            }
            if (warned.Count > 0) c["warnings"] = warned;
            return VamMcpTools.Ok(c);
        }

        private static JSONClass Done(JSONArray moved, JSONArray skipped, List<string> movedUids, string reason)
        {
            var c = new JSONClass();
            c["moved"] = moved;
            c["skipped"] = skipped;
            bool refresh = movedUids.Count > 0;
            if (refresh) Refresh(reason, movedUids);
            c["refreshed"].AsBool = refresh;
            return c;
        }

        /// <summary>VPB re-reads every .var, so a package written from outside VPB enters its index; the move refresh only syncs the packages it is handed.</summary>
        internal static Action<string> FullRefresh = reason =>
            FileManagerBridge.Refresh(reason, RefreshScope.Both, init: true);

        internal static VamMcpTools.Result RefreshNow()
        {
            FullRefresh("load_packages refresh");
            var c = new JSONClass();
            c["scheduled"].AsBool = true;
            // VPB coalesces refreshes; the native one runs on a later frame, not inside this call.
            c["ran"].AsBool = false;
            return VamMcpTools.Ok(c);
        }

        private static JSONClass Move(string uid, string from, string to)
        {
            var o = new JSONClass();
            o["package"] = uid;
            o["from"] = from ?? "";
            o["to"] = to ?? "";
            return o;
        }

        private static JSONClass Skip(string uid, string reason, string detail = null)
        {
            var o = new JSONClass();
            o["package"] = uid;
            o["reason"] = reason;
            if (!string.IsNullOrEmpty(detail)) o["detail"] = detail;
            return o;
        }

        private static string Reason(VarPackage.InstallOutcome o)
        {
            switch (o)
            {
                case VarPackage.InstallOutcome.AlreadyLoaded: return "already_loaded";
                case VarPackage.InstallOutcome.TargetExists: return "target_exists";
                case VarPackage.InstallOutcome.DirectoryInTheWay: return "directory_in_the_way";
                default: return "failed";
            }
        }

        private static string Reason(VarPackage.UninstallOutcome o)
        {
            switch (o)
            {
                case VarPackage.UninstallOutcome.NotLoaded: return "not_loaded";
                case VarPackage.UninstallOutcome.TargetExists: return "target_exists";
                default: return "failed";
            }
        }

        private static JSONClass WhitelistState()
        {
            ScanWhitelistManager w = ScanWhitelistManager.Instance;
            var o = new JSONClass();
            o["enabled"].AsBool = w.IsEnabled;
            var folders = new JSONArray();
            foreach (string f in w.GetWhitelistedFolders()) folders.Add(f);
            o["folders"] = folders;
            var overrides = new JSONArray();
            var ids = new List<string>(w.GetIncludedPackageUids());
            ids.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (string u in ids) overrides.Add(u);
            o["allowedPackages"] = overrides;
            return o;
        }

        /// <summary>An addition lets a package in at the next refresh; a removal or disabling only shows after VaM restarts (VaM keeps what it already registered).</summary>
        internal static VamMcpTools.Result Whitelist(Func<ScanWhitelistManager, bool> change, string takesEffect, string note)
        {
            ScanWhitelistManager w = ScanWhitelistManager.Instance;
            JSONClass before = WhitelistState();
            bool changed = change(w);
            bool saved = true;
            if (changed)
            {
                w.Save();
                // VPB's save logs a failure and carries on: read the file back.
                saved = w.FileMatchesMemory();
                try { Gallery.RefreshVisiblePanelRowVisuals(); } catch { }
            }
            var c = new JSONClass();
            c["before"] = before;
            c["after"] = WhitelistState();
            c["changed"].AsBool = changed;
            c["saved"].AsBool = saved;
            c["takesEffect"] = takesEffect;
            if (!saved)
                note = "VPB could not save its scan whitelist (see VaM's log): the change holds only until VaM closes."
                    + (note == null ? "" : " " + note);
            if (note != null) c["note"] = note;
            return VamMcpTools.Ok(c);
        }

        internal static VamMcpTools.Result SetEnabled(bool on)
        {
            return Whitelist(w =>
            {
                bool was = w.IsEnabled;
                w.SetEnabled(on);
                return was != on;
            }, "next_start",
                on ? null : "Disabled: the next VaM start does a full scan of every package in AddonPackages, which can be slow.");
        }
    }
}
