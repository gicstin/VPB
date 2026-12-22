using System;
using System.Collections.Generic;
using System.Globalization;
using SimpleJSON;

namespace VPB
{
    internal enum ContentPartKind { WholeType, ClothingItem, HairItem, SkinSlot, Material, Morph }

    internal sealed class ContentPart
    {
        public ContentPartKind Kind;
        public VpbResourceType Type;
        public string DisplayName;
        public string Detail;
        public string ItemUid;
        public string StorableId;
        public string PackageUid;
        public int Count;
    }

    // Breaks one preset, or one scene atom wrapped as a preset, into the parts the contents window lists.
    internal static class VpbContentParts
    {
        private static readonly VpbResourceType[] WholeTypes =
        {
            VpbResourceType.Appearance, VpbResourceType.Clothing, VpbResourceType.Hair, VpbResourceType.Skin,
            VpbResourceType.Morphs, VpbResourceType.Pose, VpbResourceType.BreastPhysics, VpbResourceType.Glute
        };

        private static readonly string[] MaterialIds =
        {
            "skin", "teeth", "tongue", "mouth", "irises", "sclera", "lacrimals", "FemaleEyelashes", "MaleEyelashes"
        };

        // ownType is null for a scene atom; a typed .vap offers only its own type, because a Pose preset also stores morphs and "All morphs" from it would reset the target's other morphs.
        internal static List<ContentPart> Project(JSONClass presetView, string selfPackageUid, VpbResourceType? ownType)
        {
            bool everything = ownType == null;
            bool appearance = ownType == VpbResourceType.Appearance;
            var parts = new List<ContentPart>();
            JSONArray storables = presetView != null ? presetView["storables"] as JSONArray : null;
            if (storables == null) return parts;

            int clothing = VpbImportSource.Count(presetView, VpbResourceType.Clothing);
            int hair = VpbImportSource.Count(presetView, VpbResourceType.Hair);
            int skin = VpbImportSource.Count(presetView, VpbResourceType.Skin);
            int morphs = VpbImportSource.Count(presetView, VpbResourceType.Morphs);
            // A skin or clothing preset also carries a geometry storable; only call it an appearance when it spans several types.
            int appearanceSpan = (clothing > 0 ? 1 : 0) + (hair > 0 ? 1 : 0) + (skin > 0 ? 1 : 0) + (morphs > 0 ? 1 : 0);

            for (int i = 0; i < WholeTypes.Length; i++)
            {
                VpbResourceType type = WholeTypes[i];
                if (!everything && !appearance && type != ownType) continue;
                // An appearance preset holds BreastControl and GluteControl, which the pose matcher would count as a pose.
                if (appearance && type == VpbResourceType.Pose) continue;
                int count = type == VpbResourceType.Appearance ? (appearanceSpan >= 2 ? 1 : 0) : VpbImportSource.Count(presetView, type);
                if (count <= 0) continue;
                parts.Add(new ContentPart { Kind = ContentPartKind.WholeType, Type = type, DisplayName = WholeTypeLabel(type), Count = count });
            }

            List<AppearanceOutfitPickItem> items = VpbImport.ListAppearanceOutfitItems(null, presetView, includeSkinAndHair: true);
            for (int i = 0; i < items.Count; i++)
            {
                AppearanceOutfitPickItem item = items[i];
                if (item.Kind != AppearanceOutfitPickKind.Clothing && item.Kind != AppearanceOutfitPickKind.Hair) continue;
                bool isHair = item.Kind == AppearanceOutfitPickKind.Hair;
                if (!everything && !appearance && ownType != (isHair ? VpbResourceType.Hair : VpbResourceType.Clothing)) continue;
                parts.Add(new ContentPart
                {
                    Kind = isHair ? ContentPartKind.HairItem : ContentPartKind.ClothingItem,
                    Type = isHair ? VpbResourceType.Hair : VpbResourceType.Clothing,
                    DisplayName = item.DisplayName,
                    Detail = item.CategoryLabel,
                    ItemUid = item.Uid,
                    PackageUid = PackageUidOf(item.Uid, selfPackageUid),
                    Count = 1
                });
            }

            bool skinScope = everything || appearance || ownType == VpbResourceType.Skin;
            for (int i = 0; i < storables.Count; i++)
            {
                JSONClass st = storables[i] as JSONClass;
                if (st == null) continue;
                string id = st["id"].Value;
                if (skinScope)
                {
                    // Texture files in use: the 24 skin slots, and the texture slots of materials such as irises.
                    foreach (KeyValuePair<string, JSONNode> kv in st)
                    {
                        string target, type;
                        if (kv.Value == null || kv.Value is JSONClass || kv.Value is JSONArray || kv.Value.Value.Length == 0) continue;
                        if (!VPB.src.util.TextureSlots.TryFromParam(id, kv.Key, out target, out type)) continue;
                        parts.Add(new ContentPart
                        {
                            Kind = ContentPartKind.SkinSlot,
                            Type = VpbResourceType.Skin,
                            DisplayName = VPB.src.util.TextureSlots.Label(target, type),
                            Detail = kv.Value.Value,
                            ItemUid = kv.Key,
                            StorableId = id,
                            PackageUid = PackageUidOf(kv.Value.Value, selfPackageUid),
                            Count = 1
                        });
                    }
                }
                if (skinScope && id != "textures" && Array.IndexOf(MaterialIds, id) >= 0 && st.Count > 1 && !IsOtherBodyEyelashes(id, storables))
                    parts.Add(new ContentPart
                    {
                        Kind = ContentPartKind.Material,
                        Type = VpbResourceType.Skin,
                        DisplayName = MaterialLabel(id),
                        Detail = st["hideMaterial"].Value == "true" ? "hidden in source" : "",
                        ItemUid = id,
                        StorableId = id,
                        Count = st.Count - 1
                    });
            }
            if (everything || appearance || ownType == VpbResourceType.Morphs) AddMorphParts(storables, selfPackageUid, parts);
            return parts;
        }

        private static void AddMorphParts(JSONArray storables, string selfPackageUid, List<ContentPart> parts)
        {
            for (int i = 0; i < storables.Count; i++)
            {
                JSONClass st = storables[i] as JSONClass;
                JSONArray morphs = st != null && st["id"].Value == "geometry" ? st["morphs"] as JSONArray : null;
                for (int m = 0; morphs != null && m < morphs.Count; m++)
                {
                    JSONClass entry = morphs[m] as JSONClass;
                    string key = entry != null ? MorphKey(entry) : "";
                    if (key.Length == 0) continue;
                    string uid = entry["uid"].Value, name = entry["name"].Value;
                    parts.Add(new ContentPart
                    {
                        Kind = ContentPartKind.Morph,
                        Type = VpbResourceType.Morphs,
                        DisplayName = name.Length > 0 ? name : uid,
                        Detail = entry["value"].Value,
                        ItemUid = key,
                        PackageUid = PackageUidOf(uid, selfPackageUid),
                        Count = 1
                    });
                }
            }
        }

        // A morph entry is identified by its uid, or by its name for built-in morphs that carry none.
        internal static string MorphKey(JSONClass entry)
        {
            string uid = entry["uid"].Value;
            return uid.Length > 0 ? uid : entry["name"].Value;
        }

        // An appearance stores eyelashes for both bodies; the pair the source's own body does not wear is left out.
        private static bool IsOtherBodyEyelashes(string id, JSONArray storables)
        {
            if (id != "FemaleEyelashes" && id != "MaleEyelashes") return false;
            for (int i = 0; i < storables.Count; i++)
            {
                JSONClass st = storables[i] as JSONClass;
                if (st == null || st["id"].Value != "geometry") continue;
                VPB.src.util.LooseVapGenderProbe.Gender body = VPB.src.util.LooseVapGenderProbe.Resolve(st["character"].Value, st["useFemaleMorphsOnMale"].AsBool);
                if (body != VPB.src.util.LooseVapGenderProbe.Gender.Female && body != VPB.src.util.LooseVapGenderProbe.Gender.Male) return false;
                return (id == "MaleEyelashes") != (body == VPB.src.util.LooseVapGenderProbe.Gender.Male);
            }
            return false;
        }

        internal static string MaterialLabel(string storableId)
        {
            if (storableId == "FemaleEyelashes") return "Eyelashes (female)";
            if (storableId == "MaleEyelashes") return "Eyelashes (male)";
            if (storableId == "skin") return "Skin material";
            return char.ToUpperInvariant(storableId[0]) + storableId.Substring(1);
        }

        internal static string WholeTypeLabel(VpbResourceType type)
        {
            switch (type)
            {
                case VpbResourceType.Appearance: return "Whole appearance";
                case VpbResourceType.Clothing: return "All clothing";
                case VpbResourceType.Hair: return "All hair";
                case VpbResourceType.Skin: return "Skin";
                case VpbResourceType.Morphs: return "All morphs";
                case VpbResourceType.Pose: return "Pose";
                case VpbResourceType.BreastPhysics: return "Breast physics";
                case VpbResourceType.Glute: return "Glute physics";
                default: return type.ToString();
            }
        }

        // "Creator.Pkg.3:/Custom/..." -> "Creator.Pkg.3"; SELF: resolves to the source's own package; built-in items have none.
        internal static string PackageUidOf(string itemUid, string selfPackageUid)
        {
            if (string.IsNullOrEmpty(itemUid)) return null;
            int sep = itemUid.IndexOf(":/", StringComparison.Ordinal);
            if (sep <= 0) return null;
            string prefix = itemUid.Substring(0, sep);
            return prefix == "SELF" ? selfPackageUid : prefix;
        }
    }

    // Builds the full parameter set of one material storable, so a merge load leaves the target's material an exact copy of the source's.
    internal static class VpbMaterialCopy
    {
        // Every parameter in fallback gets a value: the source's where it has one, the fallback's otherwise.
        internal static JSONClass Overlay(string storableId, JSONClass fallback, JSONClass source)
        {
            var result = new JSONClass();
            result["id"] = storableId;
            foreach (KeyValuePair<string, JSONNode> kv in fallback)
            {
                JSONNode fromSource = source != null ? source[kv.Key] : null;
                result[kv.Key] = fromSource != null ? fromSource : kv.Value;
            }
            return result;
        }

        internal static int CountDifferences(JSONClass wanted, JSONClass actual, List<string> names)
        {
            int n = 0;
            foreach (KeyValuePair<string, JSONNode> kv in wanted)
            {
                if (kv.Key == "id" || Same(kv.Value, actual[kv.Key])) continue;
                n++;
                if (names != null && names.Count < 5) names.Add(kv.Key);
            }
            return n;
        }

        private static bool Same(JSONNode a, JSONNode b)
        {
            if (a is JSONClass || b is JSONClass)
                return Same(a["h"], b["h"]) && Same(a["s"], b["s"]) && Same(a["v"], b["v"]);
            string x = a.Value ?? "", y = b.Value ?? "";
            float fx, fy;
            if (float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out fx)
                && float.TryParse(y, NumberStyles.Float, CultureInfo.InvariantCulture, out fy))
                return Math.Abs(fx - fy) < 0.0005f;
            // VaM may rewrite the package prefix of a path (".latest" to a version), so paths compare from the separator on.
            int cx = x.IndexOf(":/", StringComparison.Ordinal), cy = y.IndexOf(":/", StringComparison.Ordinal);
            if (cx >= 0 && cy >= 0) return string.Equals(x.Substring(cx), y.Substring(cy), StringComparison.OrdinalIgnoreCase);
            return string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        }
    }
}
