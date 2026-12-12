using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>
    /// load_packages: moves packages between AllPackages and AddonPackages through VPB's own install
    /// calls, and edits VPB's scan whitelist the way its editor does. Every move is reported with the
    /// paths VPB itself recorded; every skip says why, from VPB's own outcome.
    /// </summary>
    internal static class VpbMcpPackageMoves
    {
        internal static Func<bool> RefreshInProgress = () => VamScanFilter.IsVamRefreshInProgress;

        /// <summary>The packages the open scene needs (its closure); empty with no scene open.</summary>
        internal static Func<ICollection<string>> InUseByScene = delegate
        {
            string scene = VamHookPlugin.CurrentSceneSaveName;
            if (string.IsNullOrEmpty(scene)) return new List<string>();
            List<string> closure = VpbMcpPackageStatus.SceneClosure(scene);
            return closure ?? new List<string>();
        };

        internal static Action<string, List<string>> Refresh = delegate(string reason, List<string> moved)
        {
            FileManagerBridge.Refresh(reason, RefreshScope.InstallOnly, moved);
        };

        internal static VamMcpTools.Result Load(VamMcpTools.Args a)
        {
            if (RefreshInProgress())
                return VamMcpTools.Error("VaM is refreshing its packages now; nothing was moved. Retry in a few seconds.");
            bool withDeps = !a.Has("withDependencies") || a.Bool("withDependencies");
            var moved = new JSONArray();
            var skipped = new JSONArray();
            var missing = new List<string>();
            var movedUids = new List<string>();
            foreach (JSONNode n in (JSONArray)a.Node("packages"))
            {
                string uid = n.Value;
                VarPackage p = FileManager.GetPackage(uid, false);
                if (p == null) { skipped.Add(Skip(uid, "not_found")); continue; }
                var counts = new VarPackage.InstallLogCounts();
                counts.Records = new List<VarPackage.InstallRecord>();
                counts.MissingDependencies = new List<string>();
                try
                {
                    if (withDeps) p.InstallRecursive(movedUids, counts);
                    else p.InstallSelfForOperation(movedUids, counts);
                }
                catch (Exception e)
                {
                    skipped.Add(Skip(uid, "failed", e.Message));
                }
                foreach (VarPackage.InstallRecord r in counts.Records)
                {
                    if (r.Outcome == VarPackage.InstallOutcome.Moved) moved.Add(Move(r.Uid, r.From, r.To));
                    else if (r.Uid == p.Uid) skipped.Add(Skip(r.Uid, Reason(r.Outcome)));
                    // A dependency already in AddonPackages is the normal case: not worth a skip line.
                    else if (r.Outcome != VarPackage.InstallOutcome.AlreadyLoaded) skipped.Add(Skip(r.Uid, Reason(r.Outcome)));
                }
                foreach (string m in counts.MissingDependencies) if (!missing.Contains(m)) missing.Add(m);
            }
            JSONClass c = Done(moved, skipped, movedUids, "load_packages load");
            var miss = new JSONArray();
            foreach (string m in missing) miss.Add(m);
            c["missingDependencies"] = miss;
            if (withDeps && Settings.Instance != null && Settings.Instance.LoadDependenciesWithPackage != null
                && !Settings.Instance.LoadDependenciesWithPackage.Value)
                c["note"] = "VPB's 'load dependencies with package' setting is off, so only the packages themselves moved.";
            return VamMcpTools.Ok(c);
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
            return VamMcpTools.Ok(Done(moved, skipped, movedUids, "load_packages unload"));
        }

        /// <summary>One refresh per call, after all moves, and only when something moved.</summary>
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

        internal static VamMcpTools.Result RefreshNow()
        {
            Refresh("load_packages refresh", new List<string>());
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

        // ---- scan whitelist ----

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

        /// <summary>
        /// One whitelist edit, saved as VPB's editor saves it. An addition lets a package in at the
        /// next refresh; a removal or disabling only shows after VaM restarts (VaM keeps what it
        /// already registered).
        /// </summary>
        internal static VamMcpTools.Result Whitelist(Func<ScanWhitelistManager, bool> change, string takesEffect, string note)
        {
            ScanWhitelistManager w = ScanWhitelistManager.Instance;
            JSONClass before = WhitelistState();
            bool changed = change(w);
            if (changed)
            {
                w.Save();
                try { Gallery.RefreshVisiblePanelRowVisuals(); } catch { }
            }
            var c = new JSONClass();
            c["before"] = before;
            c["after"] = WhitelistState();
            c["changed"].AsBool = changed;
            c["takesEffect"] = takesEffect;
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
