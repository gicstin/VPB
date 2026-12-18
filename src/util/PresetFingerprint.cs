using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SimpleJSON;

namespace VPB.src.util
{
    // Same fingerprint from a scene atom and from a packaged .vap, so matches ignore key order, formatting and package version.
    internal static class PresetFingerprint
    {
        internal const string Skin = "skin";
        internal const string Clothing = "clothing";
        internal const string Hair = "hair";
        internal const string Morphs = "morphs";
        internal const string Breast = "breast";
        internal const string Glute = "glute";
        internal const string Pose = "pose";
        internal const string Appearance = "appearance";

        // Matches the storable set VaM writes into Custom/Atom/Person/Skin presets.
        internal static readonly string[] SkinStorableIds = { "textures", "skin", "teeth", "tongue", "mouth" };

        private static readonly string[] BreastIds = { "BreastControl", "BreastPhysicsMesh" };
        private static readonly string[] GluteIds = { "GluteControl", "LowerPhysicsMesh" };

        private static readonly HashSet<string> PoseControlIds = new HashSet<string>(StringComparer.Ordinal)
        {
            "hipControl", "pelvisControl", "abdomenControl", "abdomen2Control", "chestControl", "neckControl", "headControl",
            "eyeTargetControl", "lShoulderControl", "rShoulderControl", "lArmControl", "rArmControl", "lElbowControl", "rElbowControl",
            "lHandControl", "rHandControl", "lThighControl", "rThighControl", "lKneeControl", "rKneeControl",
            "lFootControl", "rFootControl", "lToeControl", "rToeControl"
        };

        internal static string KindForPresetFolder(string folder)
        {
            switch (folder)
            {
                case "Skin": return Skin;
                case "Clothing": return Clothing;
                case "Hair": return Hair;
                case "Morphs": return Morphs;
                case "BreastPhysics": return Breast;
                case "GlutePhysics": return Glute;
                case "Pose": return Pose;
                case "Appearance": return Appearance;
                default: return null;
            }
        }

        internal static bool IsRelevantStorable(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            return id == "geometry"
                || Array.IndexOf(SkinStorableIds, id) >= 0
                || Array.IndexOf(BreastIds, id) >= 0
                || Array.IndexOf(GluteIds, id) >= 0
                || PoseControlIds.Contains(id);
        }

        // Fills kind -> fingerprint for every kind the storables carry; returns the geometry character name.
        internal static string Compute(IList<JSONNode> storables, string selfPackageUid, Dictionary<string, string> outFps)
        {
            var byId = new Dictionary<string, JSONNode>(StringComparer.Ordinal);
            for (int i = 0; i < storables.Count; i++)
            {
                JSONNode st = storables[i];
                if (st == null) continue;
                string id = st["id"].Value;
                if (IsRelevantStorable(id) && !byId.ContainsKey(id)) byId[id] = st;
            }
            string selfFamily = PackageFamily(selfPackageUid);
            JSONNode geometry;
            byId.TryGetValue("geometry", out geometry);
            string character = geometry != null ? geometry["character"].Value : "";
            var parts = new List<string>(64);

            string skin = null;
            JSONNode textures;
            if (byId.TryGetValue("textures", out textures) && textures is JSONClass)
            {
                foreach (KeyValuePair<string, JSONNode> kv in (JSONClass)textures)
                {
                    if (!kv.Key.EndsWith("Url", StringComparison.Ordinal)) continue;
                    string v = kv.Value != null ? kv.Value.Value : null;
                    if (!string.IsNullOrEmpty(v)) parts.Add(kv.Key + "=" + NormRef(v, selfFamily));
                }
                if (parts.Count > 0) skin = Hash(parts);
            }
            string clothing = geometry != null ? ItemListFingerprint(geometry["clothing"], selfFamily, parts) : null;
            string hair = geometry != null ? ItemListFingerprint(geometry["hair"], selfFamily, parts) : null;

            string morphs = null;
            JSONArray morphArr = geometry != null ? geometry["morphs"] as JSONArray : null;
            if (morphArr != null)
            {
                parts.Clear();
                for (int i = 0; i < morphArr.Count; i++)
                {
                    JSONNode m = morphArr[i];
                    if (m == null) continue;
                    string value = RoundOrRaw(m["value"].Value, 3);
                    if (value.Length == 0 || value == "0") continue;
                    string uid = m["uid"].Value;
                    if (string.IsNullOrEmpty(uid)) uid = m["name"].Value;
                    parts.Add(NormRef(uid, selfFamily) + "=" + value);
                }
                if (parts.Count > 0) morphs = Hash(parts);
            }

            string breast = FlatFingerprint(byId, BreastIds, parts);
            string glute = FlatFingerprint(byId, GluteIds, parts);

            string pose = null;
            parts.Clear();
            foreach (KeyValuePair<string, JSONNode> kv in byId)
            {
                if (!PoseControlIds.Contains(kv.Key)) continue;
                JSONNode p = FirstPresent(kv.Value, "position", "localPosition", "rootPosition");
                JSONNode r = FirstPresent(kv.Value, "rotation", "localRotation", "rootRotation");
                parts.Add(kv.Key
                    + "|" + RoundOrRaw(p["x"].Value, 2) + "," + RoundOrRaw(p["y"].Value, 2) + "," + RoundOrRaw(p["z"].Value, 2)
                    + "|" + RoundOrRaw(r["x"].Value, 1) + "," + RoundOrRaw(r["y"].Value, 1) + "," + RoundOrRaw(r["z"].Value, 1));
            }
            if (parts.Count > 0) pose = Hash(parts);

            if (skin != null) outFps[Skin] = skin;
            if (clothing != null) outFps[Clothing] = clothing;
            if (hair != null) outFps[Hair] = hair;
            if (morphs != null) outFps[Morphs] = morphs;
            if (breast != null) outFps[Breast] = breast;
            if (glute != null) outFps[Glute] = glute;
            if (pose != null) outFps[Pose] = pose;
            if (skin != null || clothing != null || hair != null || morphs != null)
                outFps[Appearance] = HashText(character + "|" + skin + "|" + clothing + "|" + hair + "|" + morphs);
            return character;
        }

        // Fingerprint of a packaged .vap for the single kind its folder declares; null when the preset carries nothing for that kind.
        internal static string ComputeForPreset(string presetText, string selfPackageUid, string kind)
        {
            JSONNode root;
            try { root = JSON.Parse(presetText); }
            catch { return null; }
            JSONArray storables = root != null ? root["storables"] as JSONArray : null;
            if (storables == null) return null;
            var list = new List<JSONNode>(storables.Count);
            for (int i = 0; i < storables.Count; i++) list.Add(storables[i]);
            var fps = new Dictionary<string, string>(StringComparer.Ordinal);
            Compute(list, selfPackageUid, fps);
            string fp;
            return fps.TryGetValue(kind, out fp) ? fp : null;
        }

        // Scenes and presets spell controller transforms three ways depending on parenting.
        private static JSONNode FirstPresent(JSONNode node, string a, string b, string c)
        {
            JSONNode v = node[a];
            if (v is JSONClass) return v;
            v = node[b];
            if (v is JSONClass) return v;
            return node[c];
        }

        private static string ItemListFingerprint(JSONNode listNode, string selfFamily, List<string> parts)
        {
            JSONArray arr = listNode as JSONArray;
            if (arr == null) return null;
            parts.Clear();
            for (int i = 0; i < arr.Count; i++)
            {
                JSONNode item = arr[i];
                if (item == null || item["enabled"].Value == "false") continue;
                string id = item["internalId"].Value;
                if (string.IsNullOrEmpty(id)) id = item["id"].Value;
                if (!string.IsNullOrEmpty(id)) parts.Add(NormRef(id, selfFamily));
            }
            return parts.Count > 0 ? Hash(parts) : null;
        }

        private static string FlatFingerprint(Dictionary<string, JSONNode> byId, string[] ids, List<string> parts)
        {
            parts.Clear();
            for (int i = 0; i < ids.Length; i++)
            {
                JSONNode st;
                if (!byId.TryGetValue(ids[i], out st) || !(st is JSONClass)) continue;
                foreach (KeyValuePair<string, JSONNode> kv in (JSONClass)st)
                {
                    if (kv.Key == "id" || kv.Value == null) continue;
                    // The string ToString() overload shares one static buffer with the main thread; this one does not.
                    string v = kv.Value is JSONClass || kv.Value is JSONArray ? JsonSerializationUtil.Serialize(kv.Value, 256) : RoundOrRaw(kv.Value.Value, 3);
                    parts.Add(ids[i] + "." + kv.Key + "=" + v);
                }
            }
            return parts.Count > 0 ? Hash(parts) : null;
        }

        // Pins SELF: to the owning package and drops the version so references to any version of a package compare equal.
        internal static string NormRef(string v, string selfFamily)
        {
            if (string.IsNullOrEmpty(v)) return "";
            v = v.Replace('\\', '/');
            if (v.StartsWith("SELF:/", StringComparison.Ordinal)) v = selfFamily + ":/" + v.Substring(6);
            int c = v.IndexOf(":/", StringComparison.Ordinal);
            if (c > 0) v = PackageFamily(v.Substring(0, c)) + v.Substring(c);
            return v.ToLowerInvariant();
        }

        internal static string PackageFamily(string uid)
        {
            if (string.IsNullOrEmpty(uid)) return "";
            int d = uid.LastIndexOf('.');
            if (d <= 0 || d == uid.Length - 1) return uid;
            string tail = uid.Substring(d + 1);
            if (tail == "latest") return uid.Substring(0, d);
            for (int i = 0; i < tail.Length; i++) if (tail[i] < '0' || tail[i] > '9') return uid;
            return uid.Substring(0, d);
        }

        private static string RoundOrRaw(string s, int digits)
        {
            if (string.IsNullOrEmpty(s)) return "";
            double d;
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return s;
            double r = Math.Round(d, digits);
            if (r == 0) r = 0;
            return r.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string Hash(List<string> parts)
        {
            parts.Sort(StringComparer.Ordinal);
            return HashText(string.Join("\n", parts.ToArray()));
        }

        internal static string HashText(string s)
        {
            using (var sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(s));
                var sb = new StringBuilder(h.Length * 2);
                for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
