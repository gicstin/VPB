using System;
using System.Collections.Generic;
using SimpleJSON;

namespace VPB.src.util
{
    // Where a texture goes on a Person: one of the 24 skin slots, or a texture slot of a material such as irises.
    internal struct SlotChoice
    {
        public string Target;
        public string Type;
        public string Reason;

        public bool IsComplete { get { return !string.IsNullOrEmpty(Target) && !string.IsNullOrEmpty(Type); } }
    }

    internal static class TextureSlots
    {
        internal static readonly string[] SkinTargets = { "face", "torso", "limbs", "genitals" };
        internal static readonly string[] MaterialTargets = { "irises", "sclera", "lacrimals", "lashes", "teeth", "tongue", "mouth" };
        internal static readonly string[] Types = { "Diffuse", "Specular", "Gloss", "Normal", "Detail", "Decal" };

        private static readonly string[] MaterialParams =
        {
            "customTexture_MainTex", "customTexture_SpecTex", "customTexture_GlossTex", "customTexture_BumpMap", null, "customTexture_DecalTex"
        };

        internal static bool IsSkinTarget(string target)
        {
            return Array.IndexOf(SkinTargets, target) >= 0;
        }

        // Parameter name on the target storable, or null when that target has no slot of this type.
        internal static string ParamFor(string target, string type)
        {
            int t = Array.IndexOf(Types, type);
            if (t < 0 || string.IsNullOrEmpty(target)) return null;
            return IsSkinTarget(target) ? target + type + "Url" : MaterialParams[t];
        }

        // Eyelashes use a different storable per body, so "lashes" maps to both and the caller takes the one the target has.
        internal static string[] StorableIdsFor(string target)
        {
            if (IsSkinTarget(target)) return new[] { "textures" };
            if (target == "lashes") return new[] { "FemaleEyelashes", "MaleEyelashes" };
            return new[] { target };
        }

        internal static string Label(string target, string type)
        {
            if (string.IsNullOrEmpty(target)) return "";
            string t = char.ToUpperInvariant(target[0]) + target.Substring(1);
            return string.IsNullOrEmpty(type) ? t : t + " " + type;
        }

        internal static bool TryFromParam(string storableId, string param, out string target, out string type)
        {
            target = type = null;
            if (string.IsNullOrEmpty(storableId) || string.IsNullOrEmpty(param)) return false;
            if (storableId == "textures")
            {
                if (!param.EndsWith("Url", StringComparison.Ordinal)) return false;
                string body = param.Substring(0, param.Length - 3);
                for (int r = 0; r < SkinTargets.Length; r++)
                {
                    if (!body.StartsWith(SkinTargets[r], StringComparison.Ordinal)) continue;
                    string rest = body.Substring(SkinTargets[r].Length);
                    if (Array.IndexOf(Types, rest) < 0) return false;
                    target = SkinTargets[r];
                    type = rest;
                    return true;
                }
                return false;
            }
            string mat = storableId == "FemaleEyelashes" || storableId == "MaleEyelashes" ? "lashes" : storableId;
            if (Array.IndexOf(MaterialTargets, mat) < 0) return false;
            int p = Array.IndexOf(MaterialParams, param);
            if (p < 0) return false;
            target = mat;
            type = Types[p];
            return true;
        }

        // Adds every texture a preset (or a stored skin payload) references, keyed by its normalized package path.
        internal static void CollectReferences(JSONNode presetRoot, string selfPackageUid, string reason, Dictionary<string, SlotChoice> into)
        {
            JSONArray storables = presetRoot != null ? presetRoot["storables"] as JSONArray : null;
            if (storables == null || into == null) return;
            string selfFamily = PresetFingerprint.PackageFamily(selfPackageUid);
            for (int i = 0; i < storables.Count; i++)
            {
                JSONClass st = storables[i] as JSONClass;
                if (st == null) continue;
                string id = st["id"].Value;
                foreach (KeyValuePair<string, JSONNode> kv in st)
                {
                    if (kv.Value == null || kv.Value is JSONClass || kv.Value is JSONArray) continue;
                    string target, type;
                    if (!TryFromParam(id, kv.Key, out target, out type)) continue;
                    string value = kv.Value.Value;
                    if (string.IsNullOrEmpty(value) || value.IndexOf(":/", StringComparison.Ordinal) < 0) continue;
                    string key = PresetFingerprint.NormRef(value, selfFamily);
                    if (!into.ContainsKey(key)) into[key] = new SlotChoice { Target = target, Type = type, Reason = reason };
                }
            }
        }

        internal static string KeyFor(string packageUid, string internalPath)
        {
            return (PresetFingerprint.PackageFamily(packageUid) + ":/" + internalPath).ToLowerInvariant();
        }

        // File-name guess: the target and the type are found separately, so one may be known without the other.
        internal static SlotChoice FromName(string internalPath)
        {
            var choice = new SlotChoice();
            if (string.IsNullOrEmpty(internalPath)) return choice;
            string lower = internalPath.ToLowerInvariant();
            int slash = lower.LastIndexOf('/');
            string leaf = slash >= 0 ? lower.Substring(slash + 1) : lower;
            int dot = leaf.LastIndexOf('.');
            string stem = dot > 0 ? leaf.Substring(0, dot) : leaf;
            int parentSlash = slash > 0 ? lower.LastIndexOf('/', slash - 1) : -1;
            string parent = slash > 0 ? lower.Substring(parentSlash + 1, slash - parentSlash - 1) : "";

            choice.Target = TargetFromWords(stem) ?? TargetFromWords(parent);
            choice.Type = TypeFromWords(stem) ?? (ContainsAny(parent, "decal", "tattoo", "makeup") ? "Decal" : null);
            if (choice.Target != null || choice.Type != null) choice.Reason = "from the file name";
            return choice;
        }

        private static string TargetFromWords(string s)
        {
            if (ContainsAny(s, "iris")) return "irises";
            if (ContainsAny(s, "sclera")) return "sclera";
            if (ContainsAny(s, "lash")) return "lashes";
            if (ContainsAny(s, "teeth", "tooth")) return "teeth";
            if (ContainsAny(s, "tongue")) return "tongue";
            if (ContainsAny(s, "face", "head")) return "face";
            if (ContainsAny(s, "torso", "body", "chest")) return "torso";
            if (ContainsAny(s, "limb", "arm", "leg")) return "limbs";
            if (ContainsAny(s, "genital", "gens", "vagina", "penis")) return "genitals";
            return null;
        }

        private static string TypeFromWords(string stem)
        {
            if (ContainsAny(stem, "decal", "tattoo", "makeup", "freckle", "blush", "lipstick", "eyeshadow", "eyebrow")) return "Decal";
            if (ContainsAny(stem, "diffuse")) return "Diffuse";
            if (ContainsAny(stem, "specular")) return "Specular";
            if (ContainsAny(stem, "gloss")) return "Gloss";
            if (ContainsAny(stem, "normal")) return "Normal";
            if ((" " + stem.Replace('_', ' ').Replace('-', ' ') + " ").IndexOf(" dec ", StringComparison.Ordinal) >= 0) return "Decal";
            // Single-letter suffixes such as "_S" only count as the last token of the name.
            int cut = stem.LastIndexOfAny(new[] { '_', '-', ' ', '.' });
            string tail = cut >= 0 ? stem.Substring(cut + 1) : "";
            switch (tail)
            {
                case "d": case "diff": case "dec": return tail == "dec" ? "Decal" : "Diffuse";
                case "s": case "spec": return "Specular";
                case "g": return "Gloss";
                case "n": case "nm": case "norm": return "Normal";
                default: return null;
            }
        }

        private static bool ContainsAny(string s, params string[] words)
        {
            for (int i = 0; i < words.Length; i++)
                if (s.IndexOf(words[i], StringComparison.Ordinal) >= 0) return true;
            return false;
        }
    }
}
