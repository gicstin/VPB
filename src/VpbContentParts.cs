using System;
using System.Collections.Generic;
using SimpleJSON;

namespace VPB
{
    internal enum ContentPartKind { WholeType, ClothingItem, HairItem, SkinSlot, LaterGroup }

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
        // 1 for a part that can be applied; a higher number marks a part that is listed only.
        public int Phase = 1;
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
            int materials = 0;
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
                if (id != "textures" && Array.IndexOf(MaterialIds, id) >= 0 && st.Count > 1) materials++;
            }
            if (materials > 0 && skinScope) parts.Add(Later("Materials", materials, 3));
            if (morphs > 0 && (everything || appearance || ownType == VpbResourceType.Morphs)) parts.Add(Later("Single morphs", morphs, 3));
            return parts;
        }

        private static ContentPart Later(string name, int count, int phase)
        {
            return new ContentPart { Kind = ContentPartKind.LaterGroup, DisplayName = name, Count = count, Phase = phase };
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
}
