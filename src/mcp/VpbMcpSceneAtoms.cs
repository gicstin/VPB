using System;
using System.Collections;
using System.Collections.Generic;
using SimpleJSON;
using UnityEngine;
using VamMcpToolkit;
using VPB.src.util;

namespace VPB
{
    /// <summary>
    /// import_from_scene's other-atom and linked-CUA modes: VPB's import sidebar's atom import
    /// (SceneAtomImporter.ImportSelectedAtoms) and CUA import (CUAAtomImporter.ImportSelectedCUAsAsAtoms, merge
    /// only) without its UI. The sidebar's Remap Atom UIDs dialog becomes the remap / acceptSuggested arguments,
    /// resolved as the dialog resolves them (GalleryPanel.DefaultRemapChoices, SplitRemapChoices).
    /// </summary>
    internal static class VpbMcpSceneAtoms
    {
        internal sealed class AtomsRequest
        {
            public JSONClass Scene;
            public string From, To, HostUid;
            public HashSet<string> Ids;
            public bool Relative, SkipExisting;
            public Dictionary<string, string> UidRemap;
            public Dictionary<string, Dictionary<string, string>> ReceiverRemap;
        }

        internal sealed class CuasRequest
        {
            public JSONClass Scene;
            public string From, To, HostUid;
            /// <summary>Null: every CUA linked to the donor person, as VPB does with its picker off.</summary>
            public HashSet<string> Ids;
            public bool Relative;
        }

        internal static Func<JSONClass, string, List<SceneAtomImporter.SceneAtomEntry>> Enumerate;
        internal static Func<JSONClass, string, List<CUAAtomImporter.CuaEntry>> Cuas;
        internal static Func<JSONClass, HashSet<string>, string, List<SceneAtomImporter.BrokenUidRef>> Refs;
        internal static Func<List<SceneAtomImporter.BrokenUidRef>, List<SceneAtomImporter.BrokenUidRef>> Attention;
        internal static Func<List<SceneAtomImporter.BrokenUidRef>, Dictionary<string, Dictionary<string, string>>> AutoReceivers;
        internal static Func<List<SceneAtomImporter.BrokenUidRef>, Dictionary<string, string>, Dictionary<string, Dictionary<string, string>>> Receivers;
        internal static Func<AtomsRequest, IEnumerator> ImportAtoms;
        internal static Func<CuasRequest, IEnumerator> ImportCuas;
        internal static Action<IEnumerator> RunCoroutine;
        internal static Func<HashSet<string>> LiveUids;
        internal static Func<string, bool> RemoveAtom;
        /// <summary>Why an import cannot start now (VaM loading, a VPB import running), or null.</summary>
        internal static Func<string> Busy;
        internal static Action<string> LogError;

        static VpbMcpSceneAtoms() { ResetSeams(); }

        internal const long PendingAfterMs = 30000;
        /// <summary>The sidebar's cap on re-scans for references that atoms created by a choice bring in.</summary>
        internal const int MaxPasses = 8;
        /// <summary>An import our coroutine has not stepped for this long was stopped by Unity (its host went away).</summary>
        internal const long StaleAfterMs = 120000;

        private sealed class Added { public string Uid; public object Life; }
        private static readonly object s_Lock = new object();
        private static bool s_Running;
        private static List<Added> s_Last;
        private static long s_LastStepMs;
        private static Stack<IEnumerator> s_Stack;
        /// <summary>The donor scene of the last import started, for its log lines.</summary>
        private static string s_Scene;
        private static int s_RunId;

        internal static void ResetSeams()
        {
            Enumerate = SceneAtomImporter.EnumerateSceneAtoms;
            Cuas = CUAAtomImporter.EnumerateSceneCUAs;
            Refs = (scene, ids, to) => SceneAtomImporter.CollectBrokenExternalUidRefs(scene, ids, to)
                ?? new List<SceneAtomImporter.BrokenUidRef>();
            Attention = SceneAtomImporter.FilterUidRefsNeedingAttention;
            AutoReceivers = SceneAtomImporter.BuildAutoReceiverRemapByUid;
            Receivers = (rows, choices) => SceneAtomImporter.BuildReceiverRemapByUid(rows, choices, null);
            ImportAtoms = r => SceneAtomImporter.ImportSelectedAtoms(r.Scene, r.From, Find(r.To), r.HostUid, r.Ids,
                r.Relative, r.SkipExisting, r.UidRemap, r.ReceiverRemap);
            // Merge only: replaceExisting would remove CUAs VPB cannot put back.
            ImportCuas = r => CUAAtomImporter.ImportSelectedCUAsAsAtoms(r.Scene, r.From, Find(r.To), r.HostUid, r.Ids,
                r.Relative, false);
            RunCoroutine = e => NativeTextureOnDemandCache.ResolveCacheBuildHost().StartCoroutine(e);
            LiveUids = () =>
            {
                var uids = new HashSet<string>(StringComparer.Ordinal);
                SuperController sc = SuperController.singleton;
                if (sc != null) foreach (Atom at in sc.GetAtoms()) if (at != null) uids.Add(at.uid);
                return uids;
            };
            RemoveAtom = uid =>
            {
                Atom at = Find(uid);
                if (at == null) return false;
                SuperController.singleton.RemoveAtom(at);
                return true;
            };
            Busy = () =>
            {
                SuperController sc = SuperController.singleton;
                if (sc == null) return "VaM is not ready";
                if (SceneAtomImporter.IsImportRunning || CUAAtomImporter.IsImportRunning)
                    return "VPB is already importing atoms (its import sidebar or an earlier call); try again when it finishes";
                if (NativeTextureOnDemandCache.ResolveCacheBuildHost() == null) return "VPB has nothing to run the import on yet";
                return null;
            };
            LogError = m => LogUtil.LogError(m);
            Forget();
        }

        private static Atom Find(string uid)
        {
            if (string.IsNullOrEmpty(uid) || SuperController.singleton == null) return null;
            return SuperController.singleton.GetAtomByUid(uid);
        }

        /// <summary>Forget the last import's record (tests).</summary>
        internal static void Forget()
        {
            lock (s_Lock) { s_Running = false; s_Last = null; s_Stack = null; s_RunId++; }
            SceneAtomImporter.AtomSpawned = null;
        }

        // ---- atoms ----

        internal static VamMcpTools.Result List(VamMcpTools.Args a, VpbMcpSceneImport.Donor d)
        {
            string from = a.Has("from") ? a.Str("from") : null;
            var atoms = new JSONArray();
            foreach (SceneAtomImporter.SceneAtomEntry e in Enumerate(d.Scene, from))
            {
                var c = new JSONClass();
                c["id"] = e.Id ?? "";
                c["type"] = e.Type ?? "";
                c["linksToPerson"].AsBool = e.LinksToPerson;
                c["uidTaken"].AsBool = e.UidCollision;
                var kids = new JSONArray();
                if (e.SubSceneDescendantIds != null) foreach (string k in e.SubSceneDescendantIds) kids.Add(k);
                c["subSceneChildren"] = kids;
                atoms.Add(c);
            }
            var cuas = new JSONArray();
            foreach (CUAAtomImporter.CuaEntry e in Cuas(d.Scene, from))
            {
                var c = new JSONClass();
                c["id"] = e.Id ?? "";
                c["linksToPerson"].AsBool = e.LinksToPerson;
                cuas.Add(c);
            }
            var r = new JSONClass();
            r["scene"] = a.Str("scene");
            r["atoms"] = atoms;
            r["cuas"] = cuas;
            r["note"] = "Person atoms are not listed (people lists them). uidTaken: the open scene has that id; "
                + "import_atoms skips it unless skipExisting is false. linksToPerson needs 'from'.";
            return VamMcpTools.Ok(r);
        }

        // ---- import_atoms ----

        internal static VamMcpTools.Job StartAtoms(VamMcpTools.Args a, VpbMcpSceneImport.Donor d)
        {
            string from = a.Has("from") ? a.Str("from") : null, to = a.Has("to") ? a.Str("to") : null;
            string busy = BusyNow();
            if (busy != null) return Done(VamMcpTools.Error(busy));
            if (to != null)
            {
                VamMcpTools.Result gone = VpbMcpSceneImport.PersonProblem(to);
                if (gone != null) return Done(gone);
            }
            if (from != null && !VpbMcpSceneImport.People(d.Scene).Contains(from))
                return Done(VamMcpTools.Error("the scene has no Person '" + from + "' (import_from_scene people lists "
                    + "them); nothing was imported"));

            var listed = new HashSet<string>(StringComparer.Ordinal);
            var cuaIds = new HashSet<string>(StringComparer.Ordinal);
            // VPB's own AtomAlreadyInScene (the id, or a numbered copy 'id#N', is live): what skipExisting skips.
            var taken = new HashSet<string>(StringComparer.Ordinal);
            foreach (SceneAtomImporter.SceneAtomEntry e in Enumerate(d.Scene, from))
            {
                if (string.IsNullOrEmpty(e.Id)) continue;
                listed.Add(e.Id);
                if (e.Type == "CustomUnityAsset") cuaIds.Add(e.Id);
                if (e.UidCollision) taken.Add(e.Id);
            }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (a.Has("atoms"))
            {
                foreach (JSONNode n in (JSONArray)a.Node("atoms"))
                {
                    if (!listed.Contains(n.Value))
                        return Done(VamMcpTools.Error("the scene has no importable atom '" + n.Value + "' (atoms lists them; "
                            + "people are imported with import)"));
                    ids.Add(n.Value);
                }
            }
            else ids.UnionWith(listed);
            if (ids.Count == 0) return Done(VamMcpTools.Error("the scene has no atoms to import besides its people"));
            // VPB's importer places CUAs only against a donor and a target person, and skips them (with a log
            // line) otherwise.
            if (to == null && cuaIds.IsSupersetOf(ids))
                return Done(VamMcpTools.Error("VPB imports CUAs only with 'from' and 'to' (the donor person and the open "
                    + "scene's person to place them on); give both, or use import_cuas; nothing was imported"));
            bool skipExisting = !a.Has("skipExisting") || a.Node("skipExisting").Value == "true";
            List<string> imported, skippedCuas, skippedLive;
            Split(ids, to == null ? cuaIds : null, skipExisting ? taken : null, out imported, out skippedCuas, out skippedLive);
            if (imported.Count == 0)
                return Done(VamMcpTools.Error("the open scene already has every atom chosen (skipExisting skips them; "
                    + "false adds them renamed, e.g. '<id>#2'); nothing was imported"));

            Dictionary<string, string> uidMap;
            Dictionary<string, Dictionary<string, string>> receivers;
            VamMcpTools.Result refused = Resolve(a, d.Scene, ids, to, out uidMap, out receivers);
            if (refused != null) return Done(refused);

            var req = new AtomsRequest
            {
                Scene = d.Scene, From = from, To = to, HostUid = d.HostUid, Ids = ids,
                Relative = !a.Has("relativeToPerson") || a.Node("relativeToPerson").Value == "true",
                SkipExisting = skipExisting,
                UidRemap = uidMap, ReceiverRemap = receivers,
            };
            var r = new JSONClass();
            r["scene"] = a.Str("scene");
            // Again: the references may have added atoms to create.
            Split(ids, to == null ? cuaIds : null, skipExisting ? taken : null, out imported, out skippedCuas, out skippedLive);
            r["imported"] = Strings(imported);
            var skipped = new List<string>(skippedCuas);
            skipped.AddRange(skippedLive);
            r["skipped"] = Strings(skipped);
            string also = (skippedCuas.Count > 0 ? " skipped: CUAs, which VPB imports only with 'from' and 'to' (or use import_cuas)." : "")
                + (skippedLive.Count > 0 ? " skipped: atoms the open scene already has (skipExisting false adds them renamed)." : "");
            var remapped = new JSONClass();
            if (uidMap != null) foreach (KeyValuePair<string, string> kv in uidMap) remapped[kv.Key] = kv.Value;
            r["remapped"] = remapped;
            return Run(ImportAtoms(req), r, also);
        }

        /// <summary>The chosen ids VPB imports, and those its importer skips: CUAs without a target person, and
        /// (skipExisting) ids the open scene has.</summary>
        private static void Split(HashSet<string> ids, HashSet<string> cuasSkipped, HashSet<string> liveSkipped,
            out List<string> imported, out List<string> skippedCuas, out List<string> skippedLive)
        {
            imported = new List<string>();
            skippedCuas = new List<string>();
            skippedLive = new List<string>();
            foreach (string id in ids)
            {
                if (cuasSkipped != null && cuasSkipped.Contains(id)) skippedCuas.Add(id);
                else if (liveSkipped != null && liveSkipped.Contains(id)) skippedLive.Add(id);
                else imported.Add(id);
            }
        }

        /// <summary>
        /// VPB's reference gate (StartImportSelectedSceneAtoms and the Remap Atom UIDs dialog's passes): nothing
        /// to decide imports with the auto receiver map and no uid map; otherwise the caller's remap, or the
        /// dialog's defaults with acceptSuggested, decide every reference that needs a choice.
        /// </summary>
        private static VamMcpTools.Result Resolve(VamMcpTools.Args a, JSONClass scene, HashSet<string> ids, string to,
            out Dictionary<string, string> uidMap, out Dictionary<string, Dictionary<string, string>> receivers)
        {
            uidMap = null;
            receivers = null;
            bool accept = a.Has("acceptSuggested") && a.Node("acceptSuggested").Value == "true";
            JSONClass remap = a.Has("remap") ? (JSONClass)a.Node("remap") : null;
            var given = new Dictionary<string, string>(StringComparer.Ordinal);
            if (remap != null) foreach (KeyValuePair<string, JSONNode> kv in remap) given[kv.Key] = kv.Value.Value;

            List<SceneAtomImporter.BrokenUidRef> rows = Refs(scene, ids, to);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (SceneAtomImporter.BrokenUidRef row in rows) if (!string.IsNullOrEmpty(row.OriginalUid)) seen.Add(row.OriginalUid);
            if (Attention(rows).Count == 0 && remap == null)
            {
                receivers = NullIfEmpty(AutoReceivers(rows));
                return null;
            }

            HashSet<string> live = LiveUids();
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            Dictionary<string, Dictionary<string, string>> recv = null;
            var decided = new HashSet<string>(StringComparer.Ordinal);
            var resolvedByVpb = new HashSet<string>(StringComparer.Ordinal);
            for (int pass = 1; rows != null && rows.Count > 0; pass++)
            {
                var needs = new HashSet<string>(StringComparer.Ordinal);
                foreach (SceneAtomImporter.BrokenUidRef row in Attention(rows)) needs.Add(row.OriginalUid);
                Dictionary<string, string> choices = GalleryPanel.DefaultRemapChoices(rows);
                var undecided = new List<SceneAtomImporter.BrokenUidRef>();
                foreach (SceneAtomImporter.BrokenUidRef row in rows)
                {
                    string uid = row.OriginalUid;
                    if (string.IsNullOrEmpty(uid)) continue;
                    string pick;
                    if (given.TryGetValue(uid, out pick))
                    {
                        if (pick == "create")
                        {
                            if (!row.CanCreateFromSource)
                                return VamMcpTools.Error("remap '" + uid + "': 'create' needs the atom in the donor scene, and it is not there; nothing was imported");
                            choices[uid] = SceneAtomImporter.CreateNewUidSentinel;
                        }
                        else if (pick == "skip") choices[uid] = string.Empty;
                        else if (!live.Contains(pick))
                            return VamMcpTools.Error("remap '" + uid + "': the open scene has no atom '" + pick + "'; nothing was imported");
                        else choices[uid] = pick;
                    }
                    else if (needs.Contains(uid) && !accept) undecided.Add(row);
                }
                if (undecided.Count > 0) return Undecided(undecided);

                Dictionary<string, string> passMap;
                HashSet<string> create;
                GalleryPanel.SplitRemapChoices(choices,
                    v => string.Equals(v, SceneAtomImporter.CreateNewUidSentinel, StringComparison.Ordinal), out passMap, out create);
                foreach (KeyValuePair<string, string> kv in passMap) map[kv.Key] = kv.Value;
                recv = Merge(recv, Receivers(rows, choices));
                ids.UnionWith(create);
                foreach (SceneAtomImporter.BrokenUidRef row in rows) if (!string.IsNullOrEmpty(row.OriginalUid)) decided.Add(row.OriginalUid);

                // References the created atoms bring in, as the dialog's next pass sees them.
                var more = new List<SceneAtomImporter.BrokenUidRef>();
                foreach (SceneAtomImporter.BrokenUidRef row in Refs(scene, ids, to))
                    if (!string.IsNullOrEmpty(row.OriginalUid) && !decided.Contains(row.OriginalUid)) more.Add(row);
                foreach (SceneAtomImporter.BrokenUidRef row in more) seen.Add(row.OriginalUid);
                if (more.Count > 0 && Attention(more).Count == 0)
                {
                    foreach (SceneAtomImporter.BrokenUidRef row in more) resolvedByVpb.Add(row.OriginalUid);
                    recv = Merge(recv, AutoReceivers(more));
                    more.Clear();
                }
                if (pass >= MaxPasses) break; // as VPB: import with the rest left as they are
                rows = more;
            }
            foreach (string key in given.Keys)
            {
                if (!seen.Contains(key))
                    return VamMcpTools.Error("remap names '" + key + "', which no imported atom refers to outside the "
                        + "import; nothing was imported");
                if (!decided.Contains(key) && resolvedByVpb.Contains(key))
                    return VamMcpTools.Error("remap names '" + key + "', but VPB resolves '" + key + "' itself (it needs no "
                        + "choice), so a remap for it is never applied; drop it. Nothing was imported");
                if (!decided.Contains(key))
                    return VamMcpTools.Error("remap names '" + key + "', which VPB's Remap Atom UIDs dialog only reaches after "
                        + "its last pass (" + MaxPasses + "), so VPB would never apply it; nothing was imported");
            }
            uidMap = map.Count > 0 ? map : null;
            receivers = NullIfEmpty(recv);
            return null;
        }

        /// <summary>The hub passes on about 1000 characters of a plugin's error, so the remedy comes first and the
        /// list stops at this many.</summary>
        internal const int MaxListedRefs = 8;

        private static VamMcpTools.Result Undecided(List<SceneAtomImporter.BrokenUidRef> rows)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("nothing was imported: ").Append(rows.Count).Append(" atom(s) the import refers to need a choice "
                + "(VPB's Remap Atom UIDs dialog). Give remap {uid: a live atom id, 'create' (import it too; 'in donor' "
                + "ones) or 'skip'}, or acceptSuggested true for the dialog's choices (suggested, else create, else "
                + "skip). They are: ");
            for (int i = 0; i < rows.Count && i < MaxListedRefs; i++)
            {
                SceneAtomImporter.BrokenUidRef row = rows[i];
                if (i > 0) sb.Append("; ");
                sb.Append('\'').Append(row.OriginalUid).Append("' (").Append(row.SourceType ?? "?");
                if (!string.IsNullOrEmpty(row.SuggestedLiveUid)) sb.Append(", suggested '").Append(row.SuggestedLiveUid).Append('\'');
                if (row.CanCreateFromSource) sb.Append(", in donor");
                sb.Append(')');
            }
            if (rows.Count > MaxListedRefs) sb.Append("; and ").Append(rows.Count - MaxListedRefs).Append(" more");
            return VamMcpTools.Error(sb.ToString());
        }

        private static Dictionary<string, Dictionary<string, string>> Merge(
            Dictionary<string, Dictionary<string, string>> acc, Dictionary<string, Dictionary<string, string>> add)
        {
            if (add == null) return acc;
            if (acc == null) acc = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Dictionary<string, string>> kv in add)
            {
                if (kv.Value == null || kv.Value.Count == 0) continue;
                Dictionary<string, string> into;
                if (!acc.TryGetValue(kv.Key, out into)) acc[kv.Key] = into = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, string> rv in kv.Value) into[rv.Key] = rv.Value;
            }
            return acc;
        }

        private static Dictionary<string, Dictionary<string, string>> NullIfEmpty(Dictionary<string, Dictionary<string, string>> d)
        {
            return d == null || d.Count == 0 ? null : d;
        }

        // ---- import_cuas ----

        internal static VamMcpTools.Job StartCuas(VamMcpTools.Args a, VpbMcpSceneImport.Donor d)
        {
            string from = a.Str("from"), to = a.Str("to");
            string busy = BusyNow();
            if (busy != null) return Done(VamMcpTools.Error(busy));
            VamMcpTools.Result gone = VpbMcpSceneImport.PersonProblem(to);
            if (gone != null) return Done(gone);
            if (!VpbMcpSceneImport.People(d.Scene).Contains(from))
                return Done(VamMcpTools.Error("the scene has no Person '" + from + "' (import_from_scene people lists them)"));

            var listed = new HashSet<string>(StringComparer.Ordinal);
            var linked = new List<string>();
            foreach (CUAAtomImporter.CuaEntry e in Cuas(d.Scene, from))
            {
                listed.Add(e.Id);
                if (e.LinksToPerson) linked.Add(e.Id);
            }
            HashSet<string> ids = null;
            if (a.Has("cuas"))
            {
                ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (JSONNode n in (JSONArray)a.Node("cuas"))
                {
                    if (!listed.Contains(n.Value))
                        return Done(VamMcpTools.Error("the scene has no CUA '" + n.Value + "' (atoms lists them under cuas)"));
                    ids.Add(n.Value);
                }
            }
            else if (linked.Count == 0)
                return Done(VamMcpTools.Error("no CUA in the scene is linked to '" + from + "'; name the ones to add in 'cuas'"));

            var req = new CuasRequest
            {
                Scene = d.Scene, From = from, To = to, HostUid = d.HostUid, Ids = ids,
                Relative = !a.Has("relativeToPerson") || a.Node("relativeToPerson").Value == "true",
            };
            var r = new JSONClass();
            r["scene"] = a.Str("scene");
            r["from"] = from;
            r["to"] = to;
            r["imported"] = Strings(ids != null ? (IEnumerable<string>)ids : linked);
            return Run(ImportCuas(req), r, "");
        }

        // ---- running and the record ----

        private static string BusyNow()
        {
            if (RunningNow()) return "an earlier import_atoms / import_cuas is still running; try again when it finishes";
            if (VpbMcpAtomLife.SceneLoading()) return VpbMcpAtomLife.LoadingRefusal;
            return Busy();
        }

        /// <summary>Whether our import coroutine is still running. One not stepped for StaleAfterMs was stopped
        /// by Unity (its host destroyed) without reaching its end, so nothing else would ever clear it.</summary>
        private static bool RunningNow()
        {
            Stack<IEnumerator> stale = null;
            lock (s_Lock)
            {
                if (s_Running && VpbMcpWorker.Clock() - s_LastStepMs > StaleAfterMs)
                {
                    s_Running = false;
                    s_RunId++;                 // a Track that wakes after all publishes nothing
                    stale = s_Stack;
                    s_Stack = null;
                }
                else if (s_Running) return true;
            }
            if (stale != null)
            {
                // Unity dropped our coroutine mid-import, so VPB's own finally blocks never ran and its importer
                // still says it is running: end VPB's import as Track would have.
                SceneAtomImporter.AtomSpawned = null;
                Dispose(stale);
                LogError("[VPB] MCP import from " + s_Scene + " stopped: its coroutine was not stepped for " + (StaleAfterMs / 1000)
                    + " s (its host was destroyed); VPB's import was ended and nothing it added is recorded.");
            }
            return false;
        }

        private static void Dispose(Stack<IEnumerator> stack)
        {
            while (stack.Count > 0)
            {
                var d = stack.Pop() as IDisposable;
                if (d == null) continue;
                try { d.Dispose(); }
                catch (Exception) { }
            }
        }

        private static VamMcpTools.Job Run(IEnumerator import, JSONClass answer, string also)
        {
            HashSet<string> before = LiveUids();
            int generation = VpbMcpAtomLife.SceneGeneration;
            string scene = answer["scene"].Value;
            var job = new WaitJob(answer, also);
            var stack = new Stack<IEnumerator>();
            if (import != null) stack.Push(import);
            int run;
            lock (s_Lock)
            {
                s_Running = true;
                s_Last = null;
                s_LastStepMs = VpbMcpWorker.Clock();
                s_Stack = stack;
                s_Scene = scene;
                run = ++s_RunId;
            }
            // VPB reports each atom it creates as it creates it; its life is taken in that same frame, so an atom
            // made or replaced by anyone else, before or after, is never ours.
            var spawned = new List<Added>();
            SceneAtomImporter.AtomSpawned = uid =>
            {
                if (!string.IsNullOrEmpty(uid)) spawned.Add(new Added { Uid = uid, Life = VpbMcpSceneImport.AtomIdentity(uid) });
            };
            try { RunCoroutine(Track(stack, spawned, before, generation, run, job, scene)); }
            catch (Exception ex)
            {
                SceneAtomImporter.AtomSpawned = null;
                lock (s_Lock) { s_Running = false; s_Stack = null; }
                Dispose(stack);
                LogError("[VPB] MCP import from " + scene + " could not start: " + ex);
                return Done(VamMcpTools.Error("VPB could not start the import (" + ex.Message + "); nothing was imported"));
            }
            return job;
        }

        /// <summary>
        /// Steps VPB's import itself (nested enumerators flattened, Unity's own yield instructions passed on), so a
        /// throw inside it is caught here: Unity would otherwise end this coroutine too, leaving no record and the
        /// next import refused for good. Disposing the stack runs VPB's own finally blocks (its running flag).
        /// </summary>
        private static IEnumerator Track(Stack<IEnumerator> stack, List<Added> spawned, HashSet<string> before,
            int generation, int run, WaitJob job, string scene)
        {
            string failed = null;
            while (stack.Count > 0)
            {
                lock (s_Lock) s_LastStepMs = VpbMcpWorker.Clock();
                IEnumerator top = stack.Peek();
                bool more;
                try { more = top.MoveNext(); }
                catch (Exception ex)
                {
                    failed = ex.Message;
                    LogError("[VPB] MCP import from " + scene + " failed: " + ex);
                    break;
                }
                if (!more)
                {
                    stack.Pop();
                    continue;
                }
                var nested = top.Current as IEnumerator;
                if (nested != null) stack.Push(nested);
                else yield return top.Current;
            }
            // Declared stale and ended meanwhile (it was slow, not dropped): the next import owns the hook
            // and the record now.
            lock (s_Lock) if (run != s_RunId) yield break;
            Dispose(stack);
            SceneAtomImporter.AtomSpawned = null;
            // Only what VPB itself spawned, with the life it had then, and a SubScene's own atoms should VaM make
            // them; never an atom someone else added; and nothing at all across a scene load.
            var added = new List<Added>();
            string lost = null;
            if (generation != VpbMcpAtomLife.SceneGeneration || VpbMcpAtomLife.SceneLoading())
                lost = "A scene was loaded during the import, so nothing it added is recorded and undo_atoms has nothing to remove.";
            else
            {
                HashSet<string> live = LiveUids();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (Added x in spawned)
                    if (live.Contains(x.Uid) && seen.Add(x.Uid)) added.Add(x);
                foreach (string uid in live)
                    if (!before.Contains(uid) && !seen.Contains(uid) && UnderSpawnedSubScene(uid, spawned) && seen.Add(uid))
                        added.Add(new Added { Uid = uid, Life = VpbMcpSceneImport.AtomIdentity(uid) });
            }
            lock (s_Lock)
            {
                s_Last = lost != null ? null : added;
                s_Running = false;
                s_Stack = null;
            }
            job.Finished(added, failed, lost);
        }

        private static bool UnderSpawnedSubScene(string uid, List<Added> spawned)
        {
            foreach (Added s in spawned)
                if (uid.StartsWith(s.Uid + "/", StringComparison.Ordinal)) return true;
            return false;
        }

        private sealed class WaitJob : VamMcpTools.Job
        {
            private readonly JSONClass m_Answer;
            private readonly long m_Start = VpbMcpWorker.Clock();
            private List<Added> m_Added;
            private string m_Failed;
            private string m_Lost;

            private readonly string m_Also;

            internal WaitJob(JSONClass answer, string also) { m_Answer = answer; m_Also = also; }

            internal void Finished(List<Added> added, string failed, string lost)
            {
                lock (s_Lock) { m_Added = added; m_Failed = failed; m_Lost = lost; }
            }

            public override int MaxSteps { get { return int.MaxValue; } }

            public override VamMcpTools.Result Step()
            {
                List<Added> added;
                string failed, lost;
                lock (s_Lock) { added = m_Added; failed = m_Failed; lost = m_Lost; }
                if (added != null)
                {
                    var list = new List<string>();
                    foreach (Added x in added) list.Add(x.Uid);
                    m_Answer["added"] = Strings(list);
                    m_Answer["note"] = "VPB's import finished; undo_atoms removes the atoms it added." + m_Also;
                    if (failed != null)
                    {
                        m_Answer["failed"] = failed;
                        m_Answer["note"] = "VPB's import stopped with an error (failed; VaM's log has the stack). added lists "
                            + "what it made before that; undo_atoms removes them." + m_Also;
                    }
                    if (lost != null) m_Answer["note"] = lost + m_Also;
                    return VamMcpTools.Ok(m_Answer);
                }
                if (VpbMcpWorker.Clock() - m_Start < PendingAfterMs) return null;
                m_Answer["pending"].AsBool = true;
                m_Answer["note"] = "VPB is still importing (it spawns one atom a frame and waits for the person to settle); "
                    + "undo_atoms works once it finishes." + m_Also;
                return VamMcpTools.Ok(m_Answer);
            }
        }

        // ---- undo_atoms ----

        internal static VamMcpTools.Result Undo(VamMcpTools.Args a)
        {
            List<Added> last;
            if (RunningNow()) return VamMcpTools.Error("VPB is still importing; undo_atoms works once it finishes");
            lock (s_Lock)
            {
                if (VpbMcpAtomLife.SceneLoading()) return VamMcpTools.Error(VpbMcpAtomLife.LoadingRefusal);
                last = s_Last;
                s_Last = null;
            }
            if (last == null) return VamMcpTools.Error("nothing to undo: no import_atoms / import_cuas since VPB started (or it was undone)");
            HashSet<string> live = LiveUids();
            var removed = new List<string>();
            var gone = new List<string>();
            foreach (Added x in last)
            {
                // Only the atom the import added: VaM pools atoms, so the same id may be a different one now.
                if (live.Contains(x.Uid) && ReferenceEquals(x.Life, VpbMcpSceneImport.AtomIdentity(x.Uid)) && RemoveAtom(x.Uid))
                    removed.Add(x.Uid);
                else gone.Add(x.Uid);
            }
            var r = new JSONClass();
            r["removed"] = Strings(removed);
            r["gone"] = Strings(gone);
            r["note"] = gone.Count == 0 ? "VaM removed every atom the last import added."
                : "gone: removed or replaced since the import, so left alone.";
            return VamMcpTools.Ok(r);
        }

        private static JSONArray Strings(IEnumerable<string> items)
        {
            var arr = new JSONArray();
            foreach (string s in items) arr.Add(s);
            return arr;
        }

        private static VamMcpTools.Job Done(VamMcpTools.Result r) { return new VpbMcpModeTool.DoneJob(r); }
    }
}
