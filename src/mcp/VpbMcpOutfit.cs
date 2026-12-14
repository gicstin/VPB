using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>
    /// Outfits (wave 2 part 3): check_outfit reads a look's pieces (VpbImport.ListAppearanceOutfitItems), what
    /// VPB's Replace would take off for them (VpbClothingReplace.CollectDisplacedParams) and what a person
    /// wears; merge_outfit runs VPB's Merge Outfit (VpbImport.MergeAppearanceOutfitItems) after capturing VPB's
    /// clothing and hair undo state, and undo puts that state back. Seams take atom names, so tests need no
    /// Unity objects.
    /// </summary>
    internal static class VpbMcpOutfit
    {
        internal const string CheckTool = "check_outfit";
        internal const string MergeTool = "merge_outfit";
        internal const int MaxItems = 30;

        /// <summary>The atom's type ("Person", ...), or null when there is no such atom.</summary>
        internal static Func<string, string> AtomType;
        /// <summary>A look's pieces from its item address, or null when VPB does not know the look.</summary>
        internal static Func<string, bool, List<AppearanceOutfitPickItem>> ListItems;
        /// <summary>The geometry params ("clothing:uid") VPB's Replace would turn off for one piece, or null when VPB cannot tell.</summary>
        internal static Func<string, string, List<string>> Displaced;
        /// <summary>Worn ("clothing" or "hair", uid) pairs on a person.</summary>
        internal static Func<string, List<KeyValuePair<string, string>>> Worn;
        /// <summary>VPB's Replace strictness by its panel name, or null when Replace by fit is off.</summary>
        internal static Func<string> ReplaceSetting;
        /// <summary>Captures VPB's clothing and hair undo state now; the action puts it back.</summary>
        internal static Func<string, Action> CaptureUndo;
        /// <summary>The fuller snapshot VPB's import sidebar takes (skin, textures, morphs, clothing and hair), for a
        /// merge that brings the look's skin.</summary>
        internal static Func<string, Action> CaptureLookUndo;
        /// <summary>A token for the atom's current life (VpbMcpAtomLife: VaM pools atoms), so an undo never lands on a different atom of that name.</summary>
        internal static Func<string, object> AtomIdentity;
        internal static Action<string, string, List<string>> Merge;

        private sealed class UndoEntry { public object Atom; public Action Restore; public bool Skin; }
        private static readonly Dictionary<string, UndoEntry> s_Undo = new Dictionary<string, UndoEntry>();

        static VpbMcpOutfit() { ResetSeams(); }

        internal static void ResetSeams()
        {
            s_Undo.Clear();
            AtomIdentity = uid => VpbMcpAtomLife.TokenOf(FindAtom(uid));
            AtomType = uid =>
            {
                Atom a = FindAtom(uid);
                return a == null ? null : a.type;
            };
            ListItems = (look, hairAndSkin) =>
            {
                FileEntry e = Entry(look);
                return e == null ? null : VpbImport.ListAppearanceOutfitItems(e, null, hairAndSkin);
            };
            Displaced = (atom, item) => VpbClothingReplace.CollectDisplacedParams(FindAtom(atom), item, Entry(item));
            Worn = uid =>
            {
                var worn = new List<KeyValuePair<string, string>>();
                Atom a = FindAtom(uid);
                JSONStorable g = a == null ? null : a.GetStorableByID("geometry");
                if (g == null) return worn;
                foreach (string n in g.GetBoolParamNames())
                {
                    string kind = n.StartsWith("clothing:", StringComparison.Ordinal) ? "clothing"
                        : n.StartsWith("hair:", StringComparison.Ordinal) ? "hair" : null;
                    if (kind == null) continue;
                    JSONStorableBool on = g.GetBoolJSONParam(n);
                    if (on != null && on.val) worn.Add(new KeyValuePair<string, string>(kind, n.Substring(kind.Length + 1)));
                }
                return worn;
            };
            ReplaceSetting = () =>
            {
                VPBConfig c = VPBConfig.Instance;
                if (c == null || !c.ClothingReplaceUseGeometry) return null;
                int v = c.ClothingReplaceStrictness;
                return v <= 0 ? "Exact swap" : v >= 2 ? "Anything in the way" : "What it hides";
            };
            CaptureUndo = uid =>
            {
                ClothingLoadingUtils.ClothingHairUndoState state = ClothingLoadingUtils.CaptureClothingHairUndoState(FindAtom(uid));
                return () =>
                {
                    Atom a = FindAtom(uid);
                    if (a != null) ClothingLoadingUtils.RestoreClothingHairUndoState(a, state);
                };
            };
            CaptureLookUndo = uid => GalleryPanel.CaptureAtomSnapshotAction(FindAtom(uid));
            Merge = (look, atom, uids) => VpbImport.MergeAppearanceOutfitItems(Entry(look), FindAtom(atom), uids, null);
        }

        private static Atom FindAtom(string uid)
        {
            SuperController sc = SuperController.singleton;
            return sc == null || string.IsNullOrEmpty(uid) ? null : sc.GetAtomByUid(uid);
        }

        private static FileEntry Entry(string itemRef)
        {
            try { return FileManager.GetFileEntry(itemRef, true); }
            catch { return null; }
        }

        private static string Kind(AppearanceOutfitPickKind k)
        {
            return k == AppearanceOutfitPickKind.Hair ? "hair" : k == AppearanceOutfitPickKind.Skin ? "skin" : "clothing";
        }

        private static VamMcpTools.Result Person(string atom)
        {
            string type = AtomType(atom);
            if (type == null) return VamMcpTools.Error("no atom is named '" + atom + "' in the scene");
            if (type != "Person") return VamMcpTools.Error("'" + atom + "' is a " + type + ", not a Person");
            return null;
        }

        private static List<AppearanceOutfitPickItem> Look(string look, bool hairAndSkin, out VamMcpTools.Result error)
        {
            error = null;
            List<AppearanceOutfitPickItem> items = null;
            try { items = ListItems(look, hairAndSkin); } catch { items = null; }
            if (items == null)
                error = VamMcpTools.Error("VPB does not know the look '" + look + "': give an installed appearance "
                    + "preset as 'Creator.Package.<version>:/path.vap', as find_content returns it");
            return items;
        }

        /// <summary>The picked pieces (every clothing piece when none are named), or an error naming one the look lacks.</summary>
        private static List<string> Picked(VamMcpTools.Args a, List<AppearanceOutfitPickItem> items, out VamMcpTools.Result error)
        {
            error = null;
            var picked = new List<string>();
            JSONArray want = a.Has("items") ? a.Node("items") as JSONArray : null;
            if (want == null)
            {
                foreach (AppearanceOutfitPickItem i in items)
                    if (i.Kind == AppearanceOutfitPickKind.Clothing) picked.Add(i.Uid);
                if (picked.Count == 0) error = VamMcpTools.Error("the look has no clothing to merge");
                return picked;
            }
            foreach (JSONNode n in want)
            {
                AppearanceOutfitPickItem found = null;
                foreach (AppearanceOutfitPickItem i in items)
                    if (string.Equals(i.Uid, n.Value, StringComparison.OrdinalIgnoreCase)) { found = i; break; }
                if (found == null)
                {
                    error = VamMcpTools.Error("the look has no piece '" + n.Value + "' (check_outfit items lists them; "
                        + "hair and skin need includeHairAndSkin there); nothing was merged");
                    return null;
                }
                picked.Add(found.Uid);
            }
            return picked;
        }

        private static VamMcpTools.Result Items(VamMcpTools.Args a)
        {
            VamMcpTools.Result error;
            List<AppearanceOutfitPickItem> items = Look(a.Str("look"), a.Has("includeHairAndSkin") && a.Node("includeHairAndSkin").Value == "true", out error);
            if (error != null) return error;
            var list = new JSONArray();
            foreach (AppearanceOutfitPickItem i in items)
            {
                var c = new JSONClass();
                c["uid"] = i.Uid ?? "";
                c["name"] = i.DisplayName ?? "";
                c["category"] = i.CategoryLabel ?? "";
                c["kind"] = Kind(i.Kind);
                list.Add(c);
            }
            var r = new JSONClass();
            r["look"] = a.Str("look");
            r["items"] = list;
            return VamMcpTools.Ok(r);
        }

        private static VamMcpTools.Result WornNow(VamMcpTools.Args a)
        {
            string atom = a.Str("atom");
            VamMcpTools.Result bad = Person(atom);
            if (bad != null) return bad;
            var clothing = new JSONArray();
            var hair = new JSONArray();
            foreach (KeyValuePair<string, string> w in Worn(atom)) (w.Key == "hair" ? hair : clothing).Add(w.Value);
            var r = new JSONClass();
            r["atom"] = atom;
            r["clothing"] = clothing;
            r["hair"] = hair;
            return VamMcpTools.Ok(r);
        }

        private static VamMcpTools.Result DisplacedBy(VamMcpTools.Args a)
        {
            string atom = a.Str("atom");
            VamMcpTools.Result error = Person(atom);
            if (error != null) return error;
            List<AppearanceOutfitPickItem> items = Look(a.Str("look"), true, out error);
            if (error != null) return error;
            List<string> picked = Picked(a, items, out error);
            if (error != null) return error;
            var r = new JSONClass();
            r["atom"] = atom;
            string setting = ReplaceSetting();
            if (setting == null)
            {
                r["note"] = "VPB's Replace by fit is off (change_settings replaceByFit), so Replace takes off nothing by fit.";
                r["items"] = new JSONArray();
                return VamMcpTools.Ok(r);
            }
            r["replaceStrictness"] = setting;
            var list = new JSONArray();
            foreach (string uid in picked)
            {
                var row = new JSONClass();
                row["uid"] = uid;
                List<string> off = null;
                try { off = Displaced(atom, uid); } catch { off = null; }
                if (off == null)
                    row["unknown"] = "VPB has no footprint for this piece (it learns one when the piece is first worn or its file is read)";
                else
                {
                    var t = new JSONArray();
                    foreach (string p in off) t.Add(p.StartsWith("clothing:", StringComparison.Ordinal) ? p.Substring("clothing:".Length) : p);
                    row["takesOff"] = t;
                }
                list.Add(row);
            }
            r["items"] = list;
            r["note"] = "What VPB's Replace (drag with Replace on) would take off for each piece; merge_outfit merge takes off nothing.";
            return VamMcpTools.Ok(r);
        }

        private static VamMcpTools.Result MergeLook(VamMcpTools.Args a)
        {
            string atom = a.Str("atom");
            string look = a.Str("look");
            VamMcpTools.Result error = Person(atom);
            if (error != null) return error;
            List<AppearanceOutfitPickItem> items = Look(look, true, out error);
            if (error != null) return error;
            List<string> picked = Picked(a, items, out error);
            if (error != null) return error;
            if (VpbMcpAtomLife.SceneLoading()) return VamMcpTools.Error(VpbMcpAtomLife.LoadingRefusal + "; nothing was changed");
            bool skin = picked.Contains(VpbImport.MergeOutfitSkinUid);
            s_Undo[atom] = new UndoEntry { Atom = AtomIdentity(atom), Restore = skin ? CaptureLookUndo(atom) : CaptureUndo(atom), Skin = skin };
            Merge(look, atom, picked);
            var merged = new JSONArray();
            foreach (string uid in picked) merged.Add(uid);
            var r = new JSONClass();
            r["atom"] = atom;
            r["look"] = look;
            r["merged"] = merged;
            r["undo"] = "merge_outfit undo {atom} puts back the clothing and hair worn before this merge"
                + (skin ? ", and the look (morphs, skin, scale), as VPB's snapshot with the skin holds them" : "");
            r["note"] = "VPB merged the pieces onto what the person wears, with the look's materials; VaM loads them "
                + "over the next frames (check_outfit worn reads them).";
            return VamMcpTools.Ok(r);
        }

        private static VamMcpTools.Result Undo(VamMcpTools.Args a)
        {
            string atom = a.Str("atom");
            VamMcpTools.Result error = Person(atom);
            if (error != null) return error;
            if (VpbMcpAtomLife.SceneLoading()) return VamMcpTools.Error(VpbMcpAtomLife.LoadingRefusal + "; nothing was changed");
            UndoEntry undo;
            if (!s_Undo.TryGetValue(atom, out undo) || undo == null || undo.Restore == null)
                return VamMcpTools.Error("nothing to undo: no merge_outfit merge onto '" + atom + "' since VPB started (or it was undone)");
            s_Undo.Remove(atom);
            if (!ReferenceEquals(undo.Atom, AtomIdentity(atom)))
                return VamMcpTools.Error("'" + atom + "' is not the person the merge was made on (a scene was loaded or the atom replaced since); nothing was changed");
            undo.Restore();
            var r = new JSONClass();
            r["atom"] = atom;
            r["undone"].AsBool = true;
            r["note"] = "VPB put back the clothing and hair" + (undo.Skin ? " and the look (morphs, skin, scale)" : "")
                + " from before the last merge; VaM reloads them over the next frames.";
            return VamMcpTools.Ok(r);
        }

        // ---- Declarations ----

        private static readonly string[] None = new string[0];

        private static readonly VpbMcpModeTool Check = new VpbMcpModeTool(CheckTool, new[]
        {
            new VpbMcpModeTool.Mode("items", new[] { "look" }, new[] { "includeHairAndSkin" }, Items),
            new VpbMcpModeTool.Mode("displaced", new[] { "atom", "look" }, new[] { "items" }, DisplacedBy),
            new VpbMcpModeTool.Mode("worn", new[] { "atom" }, None, WornNow),
        }, new[] { "look", "atom", "items", "includeHairAndSkin" }, ValueProblem);

        private static readonly VpbMcpModeTool MergeTools = new VpbMcpModeTool(MergeTool, new[]
        {
            new VpbMcpModeTool.Mode("merge", new[] { "atom", "look" }, new[] { "items" }, MergeLook),
            new VpbMcpModeTool.Mode("undo", new[] { "atom" }, None, Undo),
        }, new[] { "atom", "look", "items" }, ValueProblem);

        internal static VamMcpTools.Result RunCheck(VamMcpTools.Args a) { return Check.Run(a); }
        internal static VamMcpTools.Result RunMerge(VamMcpTools.Args a) { return MergeTools.Run(a); }

        private static string ValueProblem(string arg, VamMcpTools.Args a)
        {
            if (arg == "includeHairAndSkin")
            {
                string b = a.Node(arg).Value;
                return b == "true" || b == "false" ? null : "'includeHairAndSkin' must be true or false";
            }
            if (arg == "items")
            {
                JSONArray list = a.Node(arg) as JSONArray;
                if (list == null || list.Count < 1 || list.Count > MaxItems) return "'items' must hold 1 to " + MaxItems + " pieces";
                foreach (JSONNode n in list)
                    if (n == null || n is JSONClass || n is JSONArray || string.IsNullOrEmpty(n.Value))
                        return "'items' must hold only non-empty strings";
                return null;
            }
            return string.IsNullOrEmpty(a.Str(arg)) ? "'" + arg + "' must not be empty" : null;
        }

        private static int ArgType(string arg)
        {
            return arg == "items" ? VamMcpTools.ArgType.Array
                : arg == "includeHairAndSkin" ? VamMcpTools.ArgType.Boolean : VamMcpTools.ArgType.String;
        }

        private static string ArgDescription(string arg)
        {
            switch (arg)
            {
                case "look": return "An installed appearance preset (a look): 'Creator.Package.<version>:/path.vap', as find_content returns it.";
                case "atom": return "A Person atom's name in the scene, e.g. 'Person'.";
                case "items": return "1 to " + MaxItems + " pieces by uid, as check_outfit items lists them; omitted: every clothing piece of the look.";
                case "includeHairAndSkin": return "items: also list the look's hair and its skin (default false).";
                default: return "";
            }
        }

        internal static void Declare(Func<string, VamMcpTools.ToolBuilder> tool)
        {
            Check.Declare(tool(CheckTool)
                .Title("Check a look's outfit against a person")
                .Description(
                    "Read outfits as VPB's Merge Outfit and Replace see them; nothing is changed. items: a look's "
                    + "clothing pieces (uid, name, category; hair and skin with includeHairAndSkin). displaced: for "
                    + "each piece (all clothing when items is omitted), which worn clothing VPB's Replace would take "
                    + "off, at VPB's Replace strictness; 'unknown' when VPB has no footprint for a piece yet. worn: "
                    + "the clothing and hair a person wears now.")
                .Read(), ArgType, ArgDescription, OutputSchemaOf(CheckTool));
            MergeTools.Declare(tool(MergeTool)
                .Title("Merge a look's outfit onto a person")
                .Description(
                    "VPB's Merge Outfit: merge: put a look's picked pieces (all its clothing when items is "
                    + "omitted; hair and skin when named) onto a person on top of what they wear, with the look's "
                    + "materials; nothing is taken off. VPB captures the clothing and hair worn first (with the skin, "
                    + "the look too: morphs, skin, scale). undo: put that back (the last merge per person, once). Answers when VaM starts loading the pieces; "
                    + "check_outfit worn reads the result. To wear a single item, use vam-mcp's own wear tools.")
                .Mutate(), ArgType, ArgDescription, OutputSchemaOf(MergeTool));
        }

        internal static string OutputSchemaOf(string tool)
        {
            const string S = VpbMcpTagTools.SchemaString, B = VpbMcpTagTools.SchemaBoolean;
            string list = VpbMcpTagTools.StringList;
            if (tool == CheckTool)
                return VpbMcpTagTools.Obj(
                    "look", S, "atom", S, "replaceStrictness", S, "note", S, "clothing", list, "hair", list,
                    "items", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("uid", S, "name", S, "category", S, "kind", S,
                        "takesOff", list, "unknown", S)));
            return VpbMcpTagTools.Obj("atom", S, "look", S, "merged", list, "undo", S, "note", S, "undone", B);
        }
    }
}
