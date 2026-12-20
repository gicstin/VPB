using System;
using System.Collections;
using System.Collections.Generic;
using SimpleJSON;
using UnityEngine;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>
    /// Donor-scene import (wave 2 part 6): import_from_scene runs VPB's import sidebar Apply without its UI.
    /// Each part gets a fresh copy of the donor atom (<see cref="DonorPreset"/>, built as the sidebar builds it) and
    /// goes through the sidebar's own prepare and apply (GalleryPanel.ApplyImportSlice); pose waits until the person settles,
    /// as the sidebar does. Other atoms and linked CUAs are not imported (the sidebar's remap dialog is a
    /// person's decision and deleting the target's CUAs is destructive).
    /// </summary>
    internal static class VpbMcpSceneImport
    {
        internal const string Tool = "import_from_scene";

        internal sealed class Donor
        {
            public JSONClass Scene;
            public FileEntry Entry;
            public string HostUid;
        }

        /// <summary>A donor scene's text, read on the main thread (VaM's file entries), parsed later on a worker.</summary>
        internal sealed class RawDonor
        {
            public string Text;
            public FileEntry Entry;
            public string HostUid;
        }

        internal static Func<string, RawDonor> ReadRaw;
        internal static Func<string, string> AtomType;
        internal static Func<string, Action> CaptureUndo;
        /// <summary>A token for the atom's current life (VpbMcpAtomLife: VaM pools atoms), so an undo never lands on a different atom of that name.</summary>
        internal static Func<string, object> AtomIdentity;
        /// <summary>Applies one part from a fresh donor preset (VaM's .NET has no six-argument Action).</summary>
        internal delegate void ApplyPart(VpbResourceType type, JSONClass preset, Donor donor, string from, string to, bool merge);
        internal static ApplyPart Apply;
        /// <summary>Runs the pose apply once the target person has settled.</summary>
        internal static Action<string, Action> StartPose;

        private sealed class UndoEntry { public object Atom; public Action Restore; public bool Undone; }

        /// <summary>Parts VPB's import snapshot does not cover (GalleryPanel.CaptureAtomSnapshotAction leaves
        /// pose and plugins out), so undo cannot put them back.</summary>
        private static readonly HashSet<string> NotUndoableParts = new HashSet<string>(StringComparer.Ordinal)
            { "plugins", "pose" };
        private static readonly Dictionary<string, UndoEntry> s_Undo = new Dictionary<string, UndoEntry>();

        /// <summary>Parts in the order they are applied; pose always last.</summary>
        internal static readonly string[] Parts =
            { "appearance", "skin", "morphs", "clothing", "hair", "breast_physics", "glute_physics", "plugins", "pose" };

        private static readonly VpbResourceType[] PartTypes =
        {
            VpbResourceType.Appearance, VpbResourceType.Skin, VpbResourceType.Morphs, VpbResourceType.Clothing,
            VpbResourceType.Hair, VpbResourceType.BreastPhysics, VpbResourceType.Glute, VpbResourceType.Plugins,
            VpbResourceType.Pose,
        };

        static VpbMcpSceneImport() { ResetSeams(); }

        internal static void ResetSeams()
        {
            s_Undo.Clear();
            AtomIdentity = uid => VpbMcpAtomLife.TokenOf(FindAtom(uid));
            ReadRaw = scene =>
            {
                FileEntry e = null;
                try { e = FileManager.GetFileEntry(scene, true); } catch { e = null; }
                if (e == null) return null;
                string text;
                using (FileEntryStreamReader r = e.OpenStreamReader()) text = r.ReadToEnd();
                VarFileEntry v = e as VarFileEntry;
                return new RawDonor { Text = text, Entry = e, HostUid = v != null && v.Package != null ? v.Package.Uid : null };
            };

            AtomType = uid =>
            {
                Atom a = FindAtom(uid);
                return a == null ? null : a.type;
            };
            CaptureUndo = uid => GalleryPanel.CaptureAtomSnapshotAction(FindAtom(uid));
            Apply = (type, preset, donor, from, to, merge) =>
            {
                VPBConfig c = VPBConfig.Instance;
                GalleryPanel.ApplyImportSlice(type, preset, donor.Entry, FindAtom(to), donor.HostUid,
                    SliceOptions(from, merge, c != null && c.SuppressAppearanceScaleChange));
            };
            StartPose = (to, apply) =>
            {
                MonoBehaviour host = NativeTextureOnDemandCache.ResolveCacheBuildHost();
                if (host == null) { apply(); return; }
                host.StartCoroutine(PoseWhenSettled(to, apply));
            };
        }

        /// <summary>A fresh copy of the scene's Person 'from' as a preset, as VPB's sidebar builds one
        /// (VpbImportSource.Preset, then Clone, so the parsed scene is never changed).</summary>
        internal static JSONClass DonorPreset(JSONClass scene, string from)
        {
            return VpbImportSource.Clone(VpbImportSource.Preset(scene, VpbImportSourceKind.Scene, from));
        }

        /// <summary>The import sidebar's options as it stands untouched, with the caller's donor and merge choice.
        /// Appearance follows the user's VPB clothing setting, as the sidebar's Import does.</summary>
        internal static GalleryPanel.ImportSliceOptions SliceOptions(string from, bool merge, bool suppressScale)
        {
            VPBConfig c = VPBConfig.Instance;
            return new GalleryPanel.ImportSliceOptions
            {
                AppearanceMode = VpbImportSource.SidebarClothingMode(false,
                    c != null ? c.AppearanceClothingApplyMode : "replace"),
                MergeClothingOrHair = merge,
                SourceAtomId = from,
                SuppressScale = suppressScale,
            };
        }

        private static IEnumerator PoseWhenSettled(string to, Action apply)
        {
            yield return VPB.src.util.CUAAtomImporter.WaitForPersonSettled(FindAtom(to));
            if (FindAtom(to) == null) yield break;
            try { apply(); }
            catch (Exception ex) { LogUtil.LogWarning("[VPB] MCP import pose failed: " + ex.Message); }
        }

        private static Atom FindAtom(string uid)
        {
            SuperController sc = SuperController.singleton;
            return sc == null || string.IsNullOrEmpty(uid) ? null : sc.GetAtomByUid(uid);
        }

        /// <summary>The scene's Person atoms by the id VPB's picker gives them ("Person_" + index when unnamed).</summary>
        internal static List<string> People(JSONClass scene)
        {
            var people = new List<string>();
            JSONArray atoms = scene["atoms"] as JSONArray;
            if (atoms == null) return people;
            for (int i = 0; i < atoms.Count; i++)
            {
                JSONClass a = atoms[i] as JSONClass;
                if (a == null || a["type"].Value != "Person") continue;
                people.Add(Id(a, i));
            }
            return people;
        }

        /// <summary>The donor person's storables (null when the scene has no such person).</summary>
        private static JSONArray StorablesOf(JSONClass scene, string from)
        {
            JSONArray atoms = scene["atoms"] as JSONArray;
            for (int i = 0; atoms != null && i < atoms.Count; i++)
            {
                JSONClass a = atoms[i] as JSONClass;
                if (a == null || a["type"].Value != "Person" || Id(a, i) != from) continue;
                return a["storables"] as JSONArray ?? new JSONArray();
            }
            return null;
        }

        private static string[] ToArray(JSONArray list)
        {
            var o = new string[list.Count];
            for (int i = 0; i < list.Count; i++) o[i] = list[i].Value;
            return o;
        }

        private static string Id(JSONClass a, int i)
        {
            string id = a["id"] != null ? a["id"].Value : null;
            return string.IsNullOrEmpty(id) ? "Person_" + i : id;
        }

        private static VamMcpTools.Result Unreadable(string scene)
        {
            return VamMcpTools.Error("VPB cannot read the scene '" + scene + "': give 'Saves/scene/<name>.json' or "
                + "'Creator.Package.<version>:/Saves/scene/<name>.json', as find_content returns it");
        }

        /// <summary>
        /// Reads the donor scene's text on the main thread (VaM's file entries) and parses it on a worker, as
        /// VPB's import sidebar does (ImportSceneJsonLoadRoutine), then runs the mode's work on the main thread.
        /// </summary>
        internal sealed class DonorJob : VamMcpTools.Job
        {
            internal const long MaxParseMs = 60000;
            private readonly string m_Scene;
            private readonly Func<Donor, VamMcpTools.Job> m_Then;
            private VamMcpTools.Job m_Inner;
            private readonly object m_Lock = new object();
            private RawDonor m_Raw;
            private bool m_Started, m_Parsed;
            private JSONClass m_Json;
            private long m_StartMs;

            internal DonorJob(string scene, Func<Donor, VamMcpTools.Job> then) { m_Scene = scene; m_Then = then; }

            public override int MaxSteps { get { return int.MaxValue; } }

            public override VamMcpTools.Result Step()
            {
                if (m_Inner != null) return m_Inner.Step();
                if (!m_Started)
                {
                    m_Started = true;
                    try { m_Raw = ReadRaw(m_Scene); } catch { m_Raw = null; }
                    if (m_Raw == null || string.IsNullOrEmpty(m_Raw.Text)) return Unreadable(m_Scene);
                    m_StartMs = VpbMcpWorker.Clock();
                    string text = m_Raw.Text;
                    VpbMcpWorker.Start(() =>
                    {
                        JSONClass json = null;
                        try { JSONNode n = JSON.Parse(text); json = n == null ? null : n.AsObject; }
                        catch { json = null; }
                        lock (m_Lock) { m_Json = json; m_Parsed = true; }
                    });
                }
                bool parsed;
                JSONClass scene;
                lock (m_Lock) { parsed = m_Parsed; scene = m_Json; }
                if (!parsed)
                {
                    if (VpbMcpWorker.Clock() - m_StartMs > MaxParseMs)
                        return VamMcpTools.Error("VPB took over " + (MaxParseMs / 1000) + " s to parse the scene '" + m_Scene + "'; nothing was changed");
                    return null;
                }
                if (scene == null) return Unreadable(m_Scene);
                m_Inner = m_Then(new Donor { Scene = scene, Entry = m_Raw.Entry, HostUid = m_Raw.HostUid });
                return m_Inner.Step();
            }
        }

        private static VamMcpTools.Job PeopleStart(VamMcpTools.Args a)
        {
            return new DonorJob(a.Str("scene"), d => Done(PeopleIn(a, d)));
        }

        private static VamMcpTools.Result PeopleIn(VamMcpTools.Args a, Donor d)
        {
            var list = new JSONArray();
            foreach (string p in People(d.Scene)) list.Add(p);
            var r = new JSONClass();
            r["scene"] = a.Str("scene");
            r["people"] = list;
            return VamMcpTools.Ok(r);
        }

        private static VamMcpTools.Result Person(string to)
        {
            string type = AtomType(to);
            if (type == null) return VamMcpTools.Error("no atom is named '" + to + "' in the open scene");
            if (type != "Person") return VamMcpTools.Error("'" + to + "' is a " + type + ", not a Person");
            return null;
        }

        private static VamMcpTools.Job ImportStart(VamMcpTools.Args a)
        {
            // Refuse a bad call before reading a large scene.
            VamMcpTools.Result error = WantedParts(a, new HashSet<string>(StringComparer.Ordinal)) ?? Person(a.Str("to"));
            if (error != null) return new VpbMcpModeTool.DoneJob(error);
            return new DonorJob(a.Str("scene"), d => Done(Import(a, d)));
        }

        private static VamMcpTools.Job Done(VamMcpTools.Result r) { return new VpbMcpModeTool.DoneJob(r); }

        private static VamMcpTools.Job AtomsStart(VamMcpTools.Args a)
        {
            return new DonorJob(a.Str("scene"), d => Done(VpbMcpSceneAtoms.List(a, d)));
        }

        private static VamMcpTools.Job ImportAtomsStart(VamMcpTools.Args a)
        {
            // Refuse a bad call before reading a large scene.
            if (a.Has("from") != a.Has("to"))
                return Done(VamMcpTools.Error("'from' and 'to' go together: the donor person and the open scene's person "
                    + "the atoms are placed relative to (CUAs among the atoms need both)"));
            if (a.Has("to"))
            {
                VamMcpTools.Result error = Person(a.Str("to"));
                if (error != null) return Done(error);
            }
            return new DonorJob(a.Str("scene"), d => VpbMcpSceneAtoms.StartAtoms(a, d));
        }

        private static VamMcpTools.Job ImportCuasStart(VamMcpTools.Args a)
        {
            VamMcpTools.Result error = Person(a.Str("to"));
            if (error != null) return Done(error);
            return new DonorJob(a.Str("scene"), d => VpbMcpSceneAtoms.StartCuas(a, d));
        }

        /// <summary>A Person atom's name in the open scene, or why not.</summary>
        internal static VamMcpTools.Result PersonProblem(string to) { return Person(to); }

        private static VamMcpTools.Result WantedParts(VamMcpTools.Args a, HashSet<string> wanted)
        {
            foreach (JSONNode n in (JSONArray)a.Node("parts"))
            {
                if (Array.IndexOf(Parts, n.Value) < 0)
                    return VamMcpTools.Error("'" + n.Value + "' is not a part import_from_scene applies (" + string.Join(", ", Parts)
                        + "); other atoms and linked CUAs stay in VPB's import sidebar");
                wanted.Add(n.Value);
            }
            return null;
        }

        private static VamMcpTools.Result Import(VamMcpTools.Args a, Donor d)
        {
            string scene = a.Str("scene"), from = a.Str("from"), to = a.Str("to");
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            // Checked again: the person may have gone while the scene was parsed.
            VamMcpTools.Result error = WantedParts(a, wanted) ?? Person(to);
            if (error != null) return error;
            if (!People(d.Scene).Contains(from))
                return VamMcpTools.Error("the scene has no Person '" + from + "' (import_from_scene people lists them)");

            // Like VPB's sidebar, a part the donor has none of (clothing, hair, morphs, plugins) is not applied:
            // an empty clothing list in Replace mode would strip the target.
            Dictionary<VpbResourceType, int> counts = GalleryPanel.CountPersonDerivedTypes(StorablesOf(d.Scene, from));
            var skipped = new JSONArray();
            var apply = new List<int>();
            for (int i = 0; i < Parts.Length; i++)
            {
                if (!wanted.Contains(Parts[i])) continue;
                int c;
                if (counts.TryGetValue(PartTypes[i], out c) && c == 0) skipped.Add(Parts[i]);
                else apply.Add(i);
            }
            if (apply.Count == 0)
                return VamMcpTools.Error("'" + from + "' has none of " + string.Join(", ", ToArray(skipped))
                    + ", so VPB's import sidebar would not apply them; nothing was changed");
            if (VpbMcpAtomLife.SceneLoading()) return VamMcpTools.Error(VpbMcpAtomLife.LoadingRefusal + "; nothing was changed");

            var entry = new UndoEntry { Atom = AtomIdentity(to), Restore = CaptureUndo(to) };
            s_Undo[to] = entry;
            bool merge = a.Has("mergeClothingAndHair") && a.Node("mergeClothingAndHair").Value == "true";
            var parts = new JSONArray();
            var notUndoable = new JSONArray();
            bool pose = false;
            foreach (int i in apply)
            {
                parts.Add(Parts[i]);
                if (NotUndoableParts.Contains(Parts[i])) notUndoable.Add(Parts[i]);
                VpbResourceType type = PartTypes[i];
                if (type == VpbResourceType.Pose) { pose = true; continue; }
                Apply(type, DonorPreset(d.Scene, from), d, from, to, merge);
            }
            if (pose)
                StartPose(to, () =>
                {
                    // The person settles frames later: by then this import may be undone, or 'to' another person.
                    if (entry.Undone || !ReferenceEquals(entry.Atom, AtomIdentity(to))) return;
                    try { Apply(VpbResourceType.Pose, DonorPreset(d.Scene, from), d, from, to, merge); }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException("the pose of '" + from + "' in " + scene + " onto '" + to
                            + "': " + ex.Message, ex);
                    }
                });

            var r = new JSONClass();
            r["scene"] = scene;
            r["from"] = from;
            r["to"] = to;
            r["parts"] = parts;
            if (skipped.Count > 0) r["skipped"] = skipped;
            r["poseQueued"].AsBool = pose;
            r["notUndoable"] = notUndoable;
            r["undo"] = "import_from_scene undo {to} puts back the look, clothing, hair and breast and glute physics from before this import";
            r["note"] = "VPB applied the parts as its import sidebar does; VaM loads them over the next frames"
                + (pose ? ", and the pose follows once the person has settled" : "") + ".";
            return VamMcpTools.Ok(r);
        }

        private static VamMcpTools.Result Undo(VamMcpTools.Args a)
        {
            string to = a.Str("to");
            VamMcpTools.Result error = Person(to);
            if (error != null) return error;
            if (VpbMcpAtomLife.SceneLoading()) return VamMcpTools.Error(VpbMcpAtomLife.LoadingRefusal + "; nothing was changed");
            UndoEntry undo;
            if (!s_Undo.TryGetValue(to, out undo) || undo == null || undo.Restore == null)
                return VamMcpTools.Error("nothing to undo: no import_from_scene import onto '" + to + "' since VPB started (or it was undone)");
            s_Undo.Remove(to);
            undo.Undone = true;
            if (!ReferenceEquals(undo.Atom, AtomIdentity(to)))
                return VamMcpTools.Error("'" + to + "' is not the person the import was made on (a scene was loaded or the atom replaced since); nothing was changed");
            undo.Restore();
            var r = new JSONClass();
            r["to"] = to;
            r["undone"].AsBool = true;
            r["note"] = "VPB put back the look (morphs, skin, scale), clothing, hair and breast and glute physics from "
                + "before the last import; pose and plugins are not in VPB's undo snapshot and stay as imported (a pose still waiting "
                + "for the person to settle is dropped).";
            return VamMcpTools.Ok(r);
        }

        // ---- Declarations ----

        private static readonly VpbMcpModeTool Modes = new VpbMcpModeTool(Tool, new[]
        {
            new VpbMcpModeTool.Mode("people", new[] { "scene" }, new string[0], (Func<VamMcpTools.Args, VamMcpTools.Job>)PeopleStart),
            new VpbMcpModeTool.Mode("import", new[] { "scene", "from", "to", "parts" }, new[] { "mergeClothingAndHair" },
                (Func<VamMcpTools.Args, VamMcpTools.Job>)ImportStart),
            new VpbMcpModeTool.Mode("undo", new[] { "to" }, new string[0], Undo),
            new VpbMcpModeTool.Mode("atoms", new[] { "scene" }, new[] { "from" }, (Func<VamMcpTools.Args, VamMcpTools.Job>)AtomsStart),
            new VpbMcpModeTool.Mode("import_atoms", new[] { "scene" },
                new[] { "atoms", "from", "to", "relativeToPerson", "skipExisting", "remap", "acceptSuggested" },
                (Func<VamMcpTools.Args, VamMcpTools.Job>)ImportAtomsStart),
            new VpbMcpModeTool.Mode("import_cuas", new[] { "scene", "from", "to" }, new[] { "cuas", "relativeToPerson" },
                (Func<VamMcpTools.Args, VamMcpTools.Job>)ImportCuasStart),
            new VpbMcpModeTool.Mode("undo_atoms", new string[0], new string[0], VpbMcpSceneAtoms.Undo),
        }, new[] { "scene", "from", "to", "parts", "mergeClothingAndHair", "atoms", "cuas", "relativeToPerson", "skipExisting",
            "remap", "acceptSuggested" }, ValueProblem);

        internal static VamMcpTools.Result Run(VamMcpTools.Args a) { return Modes.RunToEnd(a); }

        internal static VamMcpTools.Job Start(VamMcpTools.Args a) { return Modes.StartJob(a); }

        private static string ValueProblem(string arg, VamMcpTools.Args a)
        {
            if (arg == "mergeClothingAndHair" || arg == "relativeToPerson" || arg == "skipExisting" || arg == "acceptSuggested")
            {
                string b = a.Node(arg).Value;
                return b == "true" || b == "false" ? null : "'" + arg + "' must be true or false";
            }
            if (arg == "atoms" || arg == "cuas")
            {
                JSONArray list = a.Node(arg) as JSONArray;
                if (list == null || list.Count < 1) return "'" + arg + "' must name 1 or more atoms";
                foreach (JSONNode n in list)
                    if (n == null || n is JSONClass || n is JSONArray || string.IsNullOrEmpty(n.Value))
                        return "'" + arg + "' must hold only atom ids";
                return null;
            }
            if (arg == "remap")
            {
                JSONClass map = a.Node(arg) as JSONClass;
                if (map == null || map.Count < 1) return "'remap' must be an object of {donor atom id: live atom id, 'create' or 'skip'}";
                foreach (KeyValuePair<string, JSONNode> kv in map)
                    if (kv.Value == null || kv.Value is JSONClass || kv.Value is JSONArray || string.IsNullOrEmpty(kv.Value.Value))
                        return "'remap' values must be a live atom id, 'create' or 'skip'";
                return null;
            }
            if (arg == "parts")
            {
                JSONArray list = a.Node(arg) as JSONArray;
                if (list == null || list.Count < 1 || list.Count > Parts.Length) return "'parts' must hold 1 to " + Parts.Length + " parts";
                foreach (JSONNode n in list)
                    if (n == null || n is JSONClass || n is JSONArray || string.IsNullOrEmpty(n.Value))
                        return "'parts' must hold only non-empty strings";
                return null;
            }
            return string.IsNullOrEmpty(a.Str(arg)) ? "'" + arg + "' must not be empty" : null;
        }

        private static int ArgType(string arg)
        {
            switch (arg)
            {
                case "parts": case "atoms": case "cuas": return VamMcpTools.ArgType.Array;
                case "remap": return VamMcpTools.ArgType.Object;
                case "mergeClothingAndHair": case "relativeToPerson": case "skipExisting": case "acceptSuggested":
                    return VamMcpTools.ArgType.Boolean;
                default: return VamMcpTools.ArgType.String;
            }
        }

        private static string ArgDescription(string arg)
        {
            switch (arg)
            {
                case "scene": return "The donor scene: 'Saves/scene/<name>.json' or 'Creator.Package.<version>:/Saves/scene/<name>.json'.";
                case "from": return "The donor Person's id in that scene, as people lists it (import_atoms: with 'to').";
                case "to": return "A Person atom's name in the open scene, e.g. 'Person'.";
                case "atoms": return "import_atoms: donor atom ids, as atoms lists them (default all).";
                case "cuas": return "import_cuas: CUA ids, as atoms lists them (default every CUA linked to 'from').";
                case "relativeToPerson": return "Place them relative to 'to' as they were to 'from' (default true, as VPB).";
                case "skipExisting": return "import_atoms: skip an atom whose id the open scene has (default true); "
                    + "false adds it renamed '<id>#2'.";
                case "remap": return "import_atoms: for a reference VPB asks about, {donor id: a live atom id, 'create' "
                    + "(import it too) or 'skip' (leave the reference)}.";
                case "acceptSuggested": return "import_atoms: take VPB's pre-filled Remap Atom UIDs choices for the rest.";
                case "parts": return "What to take: " + string.Join(", ", Parts) + ".";
                case "mergeClothingAndHair": return "clothing / hair: add to what the person wears instead of replacing it (default false).";
                default: return "";
            }
        }

        internal static void Declare(Func<string, VamMcpTools.ToolBuilder> tool)
        {
            Modes.Declare(tool(Tool)
                .Title("Import a person's look, outfit or pose from another scene")
                .Description(
                    "VPB's import sidebar without its UI. people: the Person atoms of a scene on disk. import: "
                    + "apply a donor Person's parts to a person in the open scene, as the sidebar's Apply does "
                    + "(appearance, skin, morphs, clothing, hair, breast and glute physics, plugins; pose last, once "
                    + "settled); undo puts back all but plugins and pose. atoms: the scene's other atoms and CUAs. "
                    + "import_atoms: add them (default all); references VPB would ask about (its Remap Atom UIDs) "
                    + "are refused by name until remap or acceptSuggested decides them. import_cuas: add CUAs linked "
                    + "to the donor person onto 'to' (merge; nothing removed). undo_atoms: remove what the last "
                    + "import_atoms / import_cuas added.")
                .Mutate(), ArgType, ArgDescription, OutputSchemaOf());
        }

        internal static string OutputSchemaOf()
        {
            const string S = VpbMcpTagTools.SchemaString, B = VpbMcpTagTools.SchemaBoolean;
            return VpbMcpTagTools.Obj("scene", S, "people", VpbMcpTagTools.StringList, "from", S, "to", S,
                "parts", VpbMcpTagTools.StringList, "skipped", VpbMcpTagTools.StringList, "poseQueued", B, "notUndoable", VpbMcpTagTools.StringList, "undo", S, "note", S, "undone", B,
                "atoms", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("id", S, "type", S, "linksToPerson", B, "uidTaken", B,
                    "subSceneChildren", VpbMcpTagTools.StringList)),
                "cuas", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("id", S, "linksToPerson", B)),
                "imported", VpbMcpTagTools.StringList, "added", VpbMcpTagTools.StringList, "pending", B, "failed", S,
                "remapped", VpbMcpTagTools.SchemaAny, "removed", VpbMcpTagTools.StringList, "gone", VpbMcpTagTools.StringList);
        }
    }
}
