using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>
    /// check_packages: where packages are, what VaM sees, what a scene needs, and (through VPB's Hub
    /// client) what is missing or outdated. The Hub modes are Jobs that page the library, so a big
    /// library is never one unbounded call.
    /// </summary>
    internal static class VpbMcpPackages
    {
        internal const string CheckTool = "check_packages";
        private const int MaxStatus = 50;
        internal const int DefaultLimit = 25;
        private const int MaxLimit = 100;

        /// <summary>Frames a Hub page may wait for its answer before the call returns what it has.</summary>
        internal const int HubWaitSteps = 200;

        private static readonly string[] None = VpbMcpModeTool.None;
        private static readonly string[] Page = { "offset", "limit" };
        private static readonly string[] CheckArgs = { "packages", "scene", "package", "offset", "limit" };

        private static VpbMcpModeTool.Mode M(string name, string[] required, string[] optional, Func<VamMcpTools.Args, VamMcpTools.Result> run)
        {
            return new VpbMcpModeTool.Mode(name, required, optional, run);
        }

        private static VpbMcpModeTool.Mode J(string name, string[] required, string[] optional, Func<VamMcpTools.Args, VamMcpTools.Job> start)
        {
            return new VpbMcpModeTool.Mode(name, required, optional, start);
        }

        private static readonly VpbMcpModeTool Check = new VpbMcpModeTool(CheckTool, new[]
        {
            M("status", new[] { "packages" }, None, StatusOf),
            M("scene_packages", new[] { "scene" }, Page, ScenePackages),
            M("dependents", new[] { "package" }, Page, DependentsOf),
            J("missing", None, Page, a => new HubPageJob(a, false)),
            J("outdated", None, Page, a => new HubPageJob(a, true)),
            M("scan_whitelist", None, None, a => ScanWhitelist()),
            M("delete_check", new[] { "packages" }, None, VpbMcpPackageDelete.CheckDelete),
            M("deleted", None, Page, VpbMcpPackageDelete.ListDeleted),
            J("cleanup", None, Page, VpbMcpPackageCleanup.StartList),
        }, CheckArgs, ValueProblem);

        internal const string LoadTool = "load_packages";
        private const int MaxMoves = 50;
        private static readonly string[] LoadArgs = { "packages", "withDependencies", "force", "folder", "package" };
        private const string NextRefresh = "next_refresh", NextStart = "next_start";

        private static readonly VpbMcpModeTool LoadPackages = new VpbMcpModeTool(LoadTool, new[]
        {
            new VpbMcpModeTool.Mode("load", new[] { "packages" }, new[] { "withDependencies" },
                (Func<VamMcpTools.Args, VamMcpTools.Job>)VpbMcpPackageMoves.StartLoad),
            M("unload", new[] { "packages" }, new[] { "force" }, VpbMcpPackageMoves.Unload),
            M("whitelist_add_folder", new[] { "folder" }, None,
                a => VpbMcpPackageMoves.Whitelist(w => w.AddFolder(a.Str("folder")), NextRefresh, null)),
            M("whitelist_remove_folder", new[] { "folder" }, None,
                a => VpbMcpPackageMoves.Whitelist(w => w.RemoveFolder(a.Str("folder")), NextStart, null)),
            M("whitelist_add_package", new[] { "package" }, None,
                a => VpbMcpPackageMoves.Whitelist(w => w.AddUidOverride(a.Str("package")), NextRefresh, null)),
            M("whitelist_remove_package", new[] { "package" }, None,
                a => VpbMcpPackageMoves.Whitelist(w => w.RemoveUidOverride(a.Str("package")), NextStart, null)),
            M("whitelist_enable", None, None, a => VpbMcpPackageMoves.SetEnabled(true)),
            M("whitelist_disable", None, None, a => VpbMcpPackageMoves.SetEnabled(false)),
            M("refresh", None, None, a => VpbMcpPackageMoves.RefreshNow()),
            M("lock", new[] { "packages" }, None, a => VpbMcpPackageDelete.SetLocks(a, true)),
            M("unlock", new[] { "packages" }, None, a => VpbMcpPackageDelete.SetLocks(a, false)),
            M("auto_install_on", new[] { "packages" }, None, a => VpbMcpPackageDelete.SetAutoInstall(a, true)),
            M("auto_install_off", new[] { "packages" }, None, a => VpbMcpPackageDelete.SetAutoInstall(a, false)),
        }, LoadArgs, LoadValueProblem);

        internal const string DeleteTool = "delete_packages";
        private static readonly string[] DeleteArgs = { "packages", "force", "files" };

        private static readonly VpbMcpModeTool DeletePackages = new VpbMcpModeTool(DeleteTool, new[]
        {
            M("delete", new[] { "packages" }, new[] { "force" }, VpbMcpPackageDelete.Delete),
            M("restore", new[] { "files" }, None, VpbMcpPackageDelete.Restore),
            M("cleanup", new[] { "files" }, new[] { "force" }, VpbMcpPackageCleanup.Apply),
        }, DeleteArgs, DeleteValueProblem);

        /// <summary>One delete_packages call (tests).</summary>
        internal static VamMcpTools.Result RunDelete(VamMcpTools.Args a) { return DeletePackages.Run(a); }

        private static int DeleteArgType(string arg)
        {
            return arg == "force" ? VamMcpTools.ArgType.Boolean : VamMcpTools.ArgType.Array;
        }

        private static string DeleteArgDescription(string arg)
        {
            switch (arg)
            {
                case "packages": return "delete: 1 to " + MaxMoves + " package ids ('Creator.Package.<version>').";
                case "force": return "delete / cleanup: also move a package the open scene uses (default false: it is skipped). A locked package is never moved.";
                case "files": return "restore / cleanup: 1 to " + MaxMoves + " files as check_packages deleted / cleanup list them ('Folder/<file>.var').";
                default: return "";
            }
        }

        private static string DeleteValueProblem(string arg, VamMcpTools.Args a)
        {
            if (arg != "files") return LoadValueProblem(arg, a);
            JSONArray list = a.Node(arg) as JSONArray;
            if (list == null || list.Count < 1 || list.Count > MaxMoves)
                return "'files' must hold 1 to " + MaxMoves + " paths";
            foreach (JSONNode n in list)
                if (n == null || n is JSONClass || n is JSONArray || string.IsNullOrEmpty(n.Value))
                    return "'files' must hold only non-empty strings";
            return null;
        }

        internal static void Declare(VamMcpTools tools) { Declare(tools.Tool); }

        /// <summary>One load_packages call (tests).</summary>
        internal static VamMcpTools.Result RunLoad(VamMcpTools.Args a) { return LoadPackages.Run(a); }

        /// <summary>One load_packages call as the hub runs it, a frame per Step (tests).</summary>
        internal static VamMcpTools.Job StartLoad(VamMcpTools.Args a) { return LoadPackages.StartJob(a); }

        private static int LoadArgType(string arg)
        {
            switch (arg)
            {
                case "packages": return VamMcpTools.ArgType.Array;
                case "withDependencies":
                case "force": return VamMcpTools.ArgType.Boolean;
                default: return VamMcpTools.ArgType.String;
            }
        }

        private static string LoadArgDescription(string arg)
        {
            switch (arg)
            {
                case "packages": return "load / unload / lock / unlock / auto_install_on / auto_install_off: 1 to " + MaxMoves + " package ids ('Creator.Package.<version>').";
                case "withDependencies": return "load: also load every dependency (default true), as VPB's own load does.";
                case "force": return "unload: also unload a package the open scene uses (default false: it is skipped).";
                case "folder": return "whitelist_add_folder / whitelist_remove_folder: a folder under the VaM root, e.g. 'AddonPackages/Creator'.";
                case "package": return "whitelist_add_package / whitelist_remove_package: a package id to let in whatever its folder.";
                default: return "";
            }
        }

        private static string LoadValueProblem(string arg, VamMcpTools.Args a)
        {
            switch (arg)
            {
                case "packages":
                    {
                        JSONArray list = a.Node(arg) as JSONArray;
                        if (list == null || list.Count < 1 || list.Count > MaxMoves)
                            return "'packages' must hold 1 to " + MaxMoves + " package ids";
                        foreach (JSONNode n in list)
                            if (n == null || n is JSONClass || n is JSONArray || string.IsNullOrEmpty(n.Value))
                                return "'packages' must hold only non-empty strings";
                        return null;
                    }
                case "withDependencies":
                case "force":
                    {
                        string b = a.Node(arg).Value;
                        return b == "true" || b == "false" ? null : "'" + arg + "' must be true or false";
                    }
                case "folder":
                case "package":
                    return string.IsNullOrEmpty(a.Str(arg)) ? "'" + arg + "' must not be empty" : null;
                default: return null;
            }
        }

        /// <summary>The toolkit runs one slow Job at a time for the whole plugin (VamMcpTools.StartJob); a mode
        /// tool's instant modes answer beside it (InstantWhen).</summary>
        internal const string OneJob = "One slow VPB call runs at a time (a Hub check, a scan, a load, a quality "
            + "change); other slow calls answer busy until it ends, the rest answer at once.";

        internal const string CheckDescription =
            "Read where packages are and what VaM makes of them. status: up to 50 packages, each: "
            + "location (addon = AddonPackages; library = AllPackages, loaded on demand; unscanned = in "
            + "AddonPackages, not yet scanned by VPB, until load_packages refresh; missing), scan whitelist "
            + "exclusion, VaM registration, recent on-demand failure, locked, hidden, auto-install, "
            + "dependents and missing dependencies in its graph. scanExcluded packages register on demand when a scene needs them "
            + "(registeredInVam false is normal). scene_packages: a scene's package closure with "
            + "status (missingCount counts all). dependents: what needs a package. missing / outdated: "
            + "missing dependencies or newer Hub versions. scan_whitelist: VPB's whitelist. "
            + "delete_check: delete_packages' verdict per package. deleted: DeletedPackages' files. "
            + "cleanup: VPB's cleanup scan (duplicate, old, damaged). " + OneJob;

        internal static void Declare(Func<string, VamMcpTools.ToolBuilder> tool)
        {
            Check.Declare(tool(CheckTool)
                .Title("Check VaM packages: where they are and what a scene needs")
                .Description(CheckDescription)
                .Read(), ArgType, ArgDescription, OutputSchemaOf(CheckTool));
            LoadPackages.Declare(tool(LoadTool)
                .Title("Load or unload VaM packages and edit VPB's scan whitelist")
                .Description(
                    "Move packages the way VPB's own load and unload do, and edit its scan whitelist. load: "
                    + "AllPackages -> AddonPackages, with dependencies by default; unload: back again, skipping a "
                    + "package the open scene uses unless force. Both list every move ({package, from, to}), every "
                    + "skip with its reason, missing dependencies, and refresh VaM once. Whitelist modes save at once "
                    + "and say when VaM sees the change: an addition at the next refresh, a removal at the next "
                    + "start. refresh: ask VPB to refresh VaM's packages. lock / unlock: VPB's locked list (a locked "
                    + "package is never deleted). auto_install_on / off: VPB moves the package into AddonPackages "
                    + "when VaM next starts. Each lists updated and unchanged packages. " + OneJob)
                .Mutate(), LoadArgType, LoadArgDescription, OutputSchemaOf(LoadTool));
            DeletePackages.Declare(tool(DeleteTool)
                .Title("Delete VaM packages to DeletedPackages, or restore them")
                .Description(
                    "Delete packages the way VPB's own delete does: each .var moves into DeletedPackages under the "
                    + "VaM folder, never erased, and VaM refreshes once. A locked, missing or already deleted package "
                    + "is skipped; so is one the open scene uses, unless force. Each move is listed ({package, from, "
                    + "to}), with every skip's reason and warnings (dependents, auto-install). check_packages "
                    + "delete_check shows the same verdicts without moving anything. restore: files from "
                    + "check_packages deleted go back to AllPackages (VPB's library); a package already installed is "
                    + "skipped, never overwritten. cleanup: files check_packages cleanup lists move to "
                    + "DeletedPackages/<kind> with VPB's cleanup mover; a locked or Exclude-tagged file is skipped, "
                    + "and one the open scene uses as delete does (a duplicate whose kept copy stays is not)."),
                DeleteArgType, DeleteArgDescription, OutputSchemaOf(DeleteTool));
        }

        /// <summary>One call stepped to its end (tests; the live path is the toolkit's Tick()).</summary>
        internal static VamMcpTools.Result RunToEnd(VamMcpTools.Args a) { return Check.RunToEnd(a); }

        private static int ArgType(string arg)
        {
            switch (arg)
            {
                case "packages": return VamMcpTools.ArgType.Array;
                case "offset":
                case "limit": return VamMcpTools.ArgType.Integer;
                default: return VamMcpTools.ArgType.String;
            }
        }

        private static string ArgDescription(string arg)
        {
            switch (arg)
            {
                case "packages": return "status / delete_check: 1 to " + MaxStatus + " package ids ('Creator.Package.<version>').";
                case "scene": return "scene_packages: a scene's address, 'Creator.Package.<version>:/Saves/scene/<file>.json'.";
                case "package": return "dependents: a package id ('Creator.Package.<version>').";
                case "offset": return "Where the page starts (default 0); a result with more carries 'nextOffset'.";
                case "limit": return "Page size, 1 to " + MaxLimit + " (default " + DefaultLimit + ").";
                default: return "";
            }
        }

        private static string ValueProblem(string arg, VamMcpTools.Args a)
        {
            switch (arg)
            {
                case "packages":
                    {
                        JSONArray list = a.Node(arg) as JSONArray;
                        if (list == null || list.Count < 1 || list.Count > MaxStatus)
                            return "'packages' must hold 1 to " + MaxStatus + " package ids";
                        foreach (JSONNode n in list)
                            if (n == null || n is JSONClass || n is JSONArray || string.IsNullOrEmpty(n.Value))
                                return "'packages' must hold only non-empty strings";
                        return null;
                    }
                case "scene":
                case "package":
                    return string.IsNullOrEmpty(a.Str(arg)) ? "'" + arg + "' must not be empty" : null;
                case "offset":
                    {
                        int o;
                        return int.TryParse(a.Node(arg).Value, out o) && o >= 0 ? null : "'offset' must be 0 or more";
                    }
                case "limit":
                    {
                        int l;
                        return int.TryParse(a.Node(arg).Value, out l) && l >= 1 && l <= MaxLimit
                            ? null : "'limit' must be 1 to " + MaxLimit;
                    }
                default: return null;
            }
        }

        internal static int Offset(VamMcpTools.Args a) { return a.Has("offset") ? a.Int("offset") : 0; }

        internal static int Limit(VamMcpTools.Args a) { return a.Has("limit") ? a.Int("limit") : DefaultLimit; }

        /// <summary>total, offset, limit and (when more remain) nextOffset.</summary>
        internal static void Paging(JSONClass c, int total, int offset, int limit)
        {
            c["total"].AsInt = total;
            c["offset"].AsInt = offset;
            c["limit"].AsInt = limit;
            if (offset + limit < total) c["nextOffset"].AsInt = offset + limit;
        }

        private static List<string> Sorted(IEnumerable<string> items)
        {
            var list = new List<string>(items);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        private static VamMcpTools.Result StatusOf(VamMcpTools.Args a)
        {
            var rows = new JSONArray();
            foreach (JSONNode n in (JSONArray)a.Node("packages"))
                rows.Add(VpbMcpPackageStatus.StatusJson(VpbMcpPackageStatus.Status(n.Value)));
            var c = new JSONClass();
            c["packages"] = rows;
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result ScenePackages(VamMcpTools.Args a)
        {
            string scene = a.Str("scene");
            List<string> closure = VpbMcpPackageStatus.SceneClosure(scene);
            if (closure == null)
                return VamMcpTools.Error("VPB does not know scene '" + scene + "'. find_content search with "
                    + "category 'Scenes' lists the scenes VPB has.");
            List<string> all = Sorted(closure);
            int offset = Offset(a), limit = Limit(a);
            var rows = new JSONArray();
            int missing = 0;
            for (int i = 0; i < all.Count; i++)
            {
                // missingCount covers the whole closure (a cheap lookup each); the full status probe
                // runs only for this page.
                if (!VpbMcpPackageStatus.Installed(all[i])) missing++;
                if (i < offset || i >= offset + limit) continue;
                rows.Add(VpbMcpPackageStatus.StatusJson(VpbMcpPackageStatus.Status(all[i])));
            }
            var c = new JSONClass();
            c["scene"] = scene;
            c["packages"] = rows;
            c["missingCount"].AsInt = missing;
            Paging(c, all.Count, offset, limit);
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result DependentsOf(VamMcpTools.Args a)
        {
            string pkg = a.Str("package");
            HashSet<string> found = VpbMcpPackageStatus.Dependents(pkg);
            List<string> all = found == null ? new List<string>() : Sorted(found);
            int offset = Offset(a), limit = Limit(a);
            var list = new JSONArray();
            for (int i = offset; i < all.Count && i < offset + limit; i++) list.Add(all[i]);
            var c = new JSONClass();
            c["package"] = pkg;
            // known:false is not an error: VPB's dependency index simply has nothing pointing at it.
            c["known"].AsBool = found != null;
            c["dependents"] = list;
            Paging(c, all.Count, offset, limit);
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result ScanWhitelist()
        {
            ScanWhitelistManager w = ScanWhitelistManager.Instance;
            var c = new JSONClass();
            c["enabled"].AsBool = w.IsEnabled;
            c["folders"] = Strings(w.GetWhitelistedFolders());
            c["allowedPackages"] = Strings(w.GetIncludedPackageUids());
            c["temporaryAllowedPackages"] = Strings(w.GetTemporaryUidOverrides());
            c["scanAllowed"].AsInt = VamScanFilter.ScanAllowedCount;
            c["scanBlocked"].AsInt = VamScanFilter.ScanBlockedCount;
            return VamMcpTools.Ok(c);
        }

        private static JSONArray Strings(IEnumerable<string> items)
        {
            var a = new JSONArray();
            foreach (string s in Sorted(items)) a.Add(s);
            return a;
        }

        /// <summary>
        /// One page of missing or outdated, checked against the Hub. Step one asks VPB's Hub client for
        /// the page's names; later steps only look for the answer. If it has not come within
        /// HubWaitSteps frames the call returns the local page with pending:true (call again).
        /// </summary>
        private sealed class HubPageJob : VamMcpTools.Job
        {
            private readonly bool m_Outdated;
            private readonly int m_Offset, m_Limit, m_Total;
            private readonly List<string> m_Names = new List<string>();
            private readonly List<int> m_Installed = new List<int>();
            private bool m_Started, m_Answered;
            private Dictionary<string, JSONClass> m_Answer;
            private int m_Steps;

            public override int MaxSteps { get { return HubWaitSteps + 10; } }

            public HubPageJob(VamMcpTools.Args a, bool outdated)
            {
                m_Outdated = outdated;
                m_Offset = Offset(a);
                m_Limit = Limit(a);
                if (outdated)
                {
                    var groups = VpbMcpPackageStatus.InstalledGroups();
                    groups.Sort((x, y) => StringComparer.OrdinalIgnoreCase.Compare(x.Key, y.Key));
                    m_Total = groups.Count;
                    for (int i = m_Offset; i < groups.Count && i < m_Offset + m_Limit; i++)
                    {
                        m_Names.Add(groups[i].Key + ".latest");
                        m_Installed.Add(groups[i].Value);
                    }
                }
                else
                {
                    List<string> missing = Sorted(VpbMcpPackageStatus.MissingNames());
                    m_Total = missing.Count;
                    for (int i = m_Offset; i < missing.Count && i < m_Offset + m_Limit; i++) m_Names.Add(missing[i]);
                }
            }

            public override VamMcpTools.Result Step()
            {
                if (!m_Started)
                {
                    m_Started = true;
                    if (m_Names.Count == 0) return Finish("on");
                    if (!VpbMcpPackageStatus.HubOn()) return Finish("off");
                    VpbMcpPackageStatus.HubFind(new List<string>(m_Names), delegate(Dictionary<string, JSONClass> found)
                    {
                        m_Answer = found;
                        m_Answered = true;
                    });
                }
                if (m_Answered) return Finish(m_Answer == null ? "error" : "on");
                if (++m_Steps >= HubWaitSteps) return Finish("pending");
                return null;
            }

            private VamMcpTools.Result Finish(string hub)
            {
                var items = new JSONArray();
                for (int i = 0; i < m_Names.Count; i++)
                {
                    string name = m_Names[i];
                    JSONClass row = null;
                    if (m_Answer != null) m_Answer.TryGetValue(name, out row);
                    if (m_Outdated)
                    {
                        int hubVersion = VpbMcpPackageStatus.HubVersion(row);
                        if (hub != "on" || hubVersion <= m_Installed[i]) continue;
                        var o = new JSONClass();
                        o["package"] = name.Substring(0, name.Length - ".latest".Length);
                        o["installed"].AsInt = m_Installed[i];
                        o["hubVersion"].AsInt = hubVersion;
                        items.Add(o);
                    }
                    else
                    {
                        var o = new JSONClass();
                        o["package"] = name;
                        if (hub == "on")
                        {
                            string file = row == null ? null : row["filename"].Value;
                            bool onHub = !string.IsNullOrEmpty(file) && file != "null";
                            o["onHub"].AsBool = onHub;
                            if (onHub) o["hubFile"] = file;
                            string rid = row == null ? null : row["resource_id"].Value;
                            if (onHub && !string.IsNullOrEmpty(rid) && rid != "null") o["resourceId"] = rid;
                        }
                        items.Add(o);
                    }
                }
                var c = new JSONClass();
                c["hub"] = hub;
                c["items"] = items;
                if (m_Outdated) c["scanned"].AsInt = m_Names.Count;
                if (hub == "pending")
                {
                    c["pending"].AsBool = true;
                    c["note"] = "The Hub had not answered for this page yet; call again with the same offset.";
                }
                else if (hub == "off")
                    c["note"] = m_Outdated ? "VPB's Hub is off, so newer versions cannot be checked."
                        : "VPB's Hub is off: these are the local results only.";
                else if (hub == "error")
                    c["note"] = "VPB's Hub lookup failed for this page (see VaM's log); retry later.";
                Paging(c, m_Total, m_Offset, m_Limit);
                return VamMcpTools.Ok(c);
            }
        }

        internal static string OutputSchemaOf(string tool)
        {
            const string S = VpbMcpTagTools.SchemaString, I = VpbMcpTagTools.SchemaInteger, B = VpbMcpTagTools.SchemaBoolean;
            if (tool == LoadTool)
            {
                string state = VpbMcpTagTools.Obj("enabled", B, "folders", VpbMcpTagTools.StringList,
                    "allowedPackages", VpbMcpTagTools.StringList);
                return VpbMcpTagTools.Obj(
                    "moved", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("package", S, "from", S, "to", S)),
                    "skipped", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("package", S, "reason", S, "detail", S)),
                    "missingDependencies", VpbMcpTagTools.StringList, "scanExcluded", VpbMcpTagTools.StringList,
                    "warnings", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("package", S, "warnings", VpbMcpTagTools.StringList)),
                    "refreshed", B, "note", S,
                    "before", state, "after", state, "changed", B, "takesEffect", S,
                    "scheduled", B, "ran", B,
                    "updated", VpbMcpTagTools.StringList, "unchanged", VpbMcpTagTools.StringList,
                    "notFound", VpbMcpTagTools.StringList, "saved", B);
            }
            if (tool == DeleteTool)
                return VpbMcpTagTools.Obj(
                    "moved", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("package", S, "from", S, "to", S)),
                    "skipped", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("package", S, "file", S, "reason", S)),
                    "warnings", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("package", S, "warnings", VpbMcpTagTools.StringList)),
                    "refreshed", B, "note", S, "pending", B);
            if (tool != CheckTool) return null;
            string status = VpbMcpTagTools.Obj("package", S, "location", S, "scanExcluded", B, "registeredInVam", B,
                "onDemand", B, "recentFailure", B, "locked", B, "hidden", B, "autoInstall", B, "dependents", I,
                "missingDependencies", VpbMcpTagTools.StringList);
            return VpbMcpTagTools.Obj(
                "packages", VpbMcpTagTools.Arr(status),
                "verdicts", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("package", S, "verdict", S, "reason", S,
                    "warnings", VpbMcpTagTools.StringList, "dependents", I)),
                "files", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("file", S, "package", S, "sizeBytes", I, "modified", S)), "unreadable", VpbMcpTagTools.StringList,
                "candidates", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("file", S, "package", S, "kinds", VpbMcpTagTools.StringList,
                    "reasons", VpbMcpTagTools.StringList, "locked", B, "excluded", B, "keep", S)),
                "counts", VpbMcpTagTools.Obj("duplicate", I, "old_version", I, "damaged", I),
                "scene", S, "missingCount", I,
                "package", S, "known", B, "dependents", VpbMcpTagTools.StringList,
                "hub", S, "pending", B, "note", S, "scanned", I,
                "items", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("package", S, "onHub", B, "hubFile", S, "resourceId", S,
                    "installed", I, "hubVersion", I)),
                "total", I, "offset", I, "limit", I, "nextOffset", I,
                "enabled", B, "folders", VpbMcpTagTools.StringList, "allowedPackages", VpbMcpTagTools.StringList,
                "temporaryAllowedPackages", VpbMcpTagTools.StringList, "scanAllowed", I, "scanBlocked", I);
        }
    }
}
