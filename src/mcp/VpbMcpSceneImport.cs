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

        internal static Func<string, Donor> ReadScene;
        internal static Func<string, string> AtomType;
        internal static Func<string, Action> CaptureUndo;
        /// <summary>A token for the atom's current life (VpbMcpAtomLife: VaM pools atoms), so an undo never lands on a different atom of that name.</summary>
        internal static Func<string, object> AtomIdentity;
        /// <summary>Applies one part from a fresh donor preset (VaM's .NET has no six-argument Action).</summary>
        internal delegate void ApplyPart(VpbResourceType type, JSONClass preset, Donor donor, string from, string to, bool merge);
        internal static ApplyPart Apply;
        /// <summary>Runs the pose apply once the target person has settled.</summary>
        internal static Action<string, Action> StartPose;

        private sealed class UndoEntry { public object Atom; public Action Restore; }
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
            ReadScene = scene =>
            {
                FileEntry e = null;
                try { e = FileManager.GetFileEntry(scene, true); } catch { e = null; }
                if (e == null) return null;
                JSONClass parsed = null;
                using (FileEntryStreamReader r = e.OpenStreamReader())
                {
                    JSONNode n = JSON.Parse(r.ReadToEnd());
                    parsed = n == null ? null : n.AsObject;
                }
                if (parsed == null) return null;
                VarFileEntry v = e as VarFileEntry;
                return new Donor { Scene = parsed, Entry = e, HostUid = v != null && v.Package != null ? v.Package.Uid : null };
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
                    new GalleryPanel.ImportSliceOptions
                    {
                        // Appearance follows the user's VPB clothing setting, as the sidebar's Import does.
                        AppearanceMode = VpbImportSource.SidebarClothingMode(false,
                            c != null ? c.AppearanceClothingApplyMode : "replace"),
                        MergeClothingOrHair = merge,
                        SourceAtomId = from,
                        SuppressScale = c != null && c.SuppressAppearanceScaleChange,
                    });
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
        private static List<string> People(JSONClass scene)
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

        private static Donor Read(string scene, out VamMcpTools.Result error)
        {
            error = null;
            Donor d = null;
            try { d = ReadScene(scene); } catch { d = null; }
            if (d == null || d.Scene == null)
                error = VamMcpTools.Error("VPB cannot read the scene '" + scene + "': give 'Saves/scene/<name>.json' or "
                    + "'Creator.Package.<version>:/Saves/scene/<name>.json', as find_content returns it");
            return d;
        }

        private static VamMcpTools.Result PeopleIn(VamMcpTools.Args a)
        {
            VamMcpTools.Result error;
            Donor d = Read(a.Str("scene"), out error);
            if (error != null) return error;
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

        private static VamMcpTools.Result Import(VamMcpTools.Args a)
        {
            string scene = a.Str("scene"), from = a.Str("from"), to = a.Str("to");
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            foreach (JSONNode n in (JSONArray)a.Node("parts"))
            {
                if (Array.IndexOf(Parts, n.Value) < 0)
                    return VamMcpTools.Error("'" + n.Value + "' is not a part import_from_scene applies (" + string.Join(", ", Parts)
                        + "); other atoms and linked CUAs stay in VPB's import sidebar");
                wanted.Add(n.Value);
            }
            VamMcpTools.Result error = Person(to);
            if (error != null) return error;
            Donor d = Read(scene, out error);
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

            s_Undo[to] = new UndoEntry { Atom = AtomIdentity(to), Restore = CaptureUndo(to) };
            bool merge = a.Has("mergeClothingAndHair") && a.Node("mergeClothingAndHair").Value == "true";
            var parts = new JSONArray();
            bool pose = false;
            foreach (int i in apply)
            {
                parts.Add(Parts[i]);
                VpbResourceType type = PartTypes[i];
                if (type == VpbResourceType.Pose) { pose = true; continue; }
                Apply(type, DonorPreset(d.Scene, from), d, from, to, merge);
            }
            if (pose)
                StartPose(to, () => Apply(VpbResourceType.Pose, DonorPreset(d.Scene, from), d, from, to, merge));

            var r = new JSONClass();
            r["scene"] = scene;
            r["from"] = from;
            r["to"] = to;
            r["parts"] = parts;
            if (skipped.Count > 0) r["skipped"] = skipped;
            r["poseQueued"].AsBool = pose;
            r["undo"] = "import_from_scene undo {to} puts back the look, clothing and hair from before this import";
            r["note"] = "VPB applied the parts as its import sidebar does; VaM loads them over the next frames"
                + (pose ? ", and the pose follows once the person has settled" : "") + ".";
            return VamMcpTools.Ok(r);
        }

        private static VamMcpTools.Result Undo(VamMcpTools.Args a)
        {
            string to = a.Str("to");
            VamMcpTools.Result error = Person(to);
            if (error != null) return error;
            UndoEntry undo;
            if (!s_Undo.TryGetValue(to, out undo) || undo == null || undo.Restore == null)
                return VamMcpTools.Error("nothing to undo: no import_from_scene import onto '" + to + "' since VPB started (or it was undone)");
            s_Undo.Remove(to);
            if (!ReferenceEquals(undo.Atom, AtomIdentity(to)))
                return VamMcpTools.Error("'" + to + "' is not the person the import was made on (a scene was loaded or the atom replaced since); nothing was changed");
            undo.Restore();
            var r = new JSONClass();
            r["to"] = to;
            r["undone"].AsBool = true;
            r["note"] = "VPB put back the look (morphs, skin, scale), clothing and hair from before the last import; "
                + "pose, plugins and physics are not in VPB's undo snapshot and stay as imported.";
            return VamMcpTools.Ok(r);
        }

        // ---- Declarations ----

        private static readonly VpbMcpModeTool Modes = new VpbMcpModeTool(Tool, new[]
        {
            new VpbMcpModeTool.Mode("people", new[] { "scene" }, new string[0], PeopleIn),
            new VpbMcpModeTool.Mode("import", new[] { "scene", "from", "to", "parts" }, new[] { "mergeClothingAndHair" }, Import),
            new VpbMcpModeTool.Mode("undo", new[] { "to" }, new string[0], Undo),
        }, new[] { "scene", "from", "to", "parts", "mergeClothingAndHair" }, ValueProblem);

        internal static VamMcpTools.Result Run(VamMcpTools.Args a) { return Modes.Run(a); }

        private static string ValueProblem(string arg, VamMcpTools.Args a)
        {
            if (arg == "mergeClothingAndHair")
            {
                string b = a.Node(arg).Value;
                return b == "true" || b == "false" ? null : "'mergeClothingAndHair' must be true or false";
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
            return arg == "parts" ? VamMcpTools.ArgType.Array
                : arg == "mergeClothingAndHair" ? VamMcpTools.ArgType.Boolean : VamMcpTools.ArgType.String;
        }

        private static string ArgDescription(string arg)
        {
            switch (arg)
            {
                case "scene": return "The donor scene: 'Saves/scene/<name>.json' or 'Creator.Package.<version>:/Saves/scene/<name>.json'.";
                case "from": return "The donor Person's id in that scene, as people lists it.";
                case "to": return "A Person atom's name in the open scene, e.g. 'Person'.";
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
                    + "the person has settled). VPB snapshots the person first; undo puts back the look, clothing "
                    + "and hair (not pose, plugins or physics). Answers when VaM starts loading. Other atoms and "
                    + "linked CUAs stay in the sidebar.")
                .Mutate(), ArgType, ArgDescription, OutputSchemaOf());
        }

        internal static string OutputSchemaOf()
        {
            const string S = VpbMcpTagTools.SchemaString, B = VpbMcpTagTools.SchemaBoolean;
            return VpbMcpTagTools.Obj("scene", S, "people", VpbMcpTagTools.StringList, "from", S, "to", S,
                "parts", VpbMcpTagTools.StringList, "skipped", VpbMcpTagTools.StringList, "poseQueued", B, "undo", S, "note", S, "undone", B);
        }
    }
}
