using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SimpleJSON;

namespace VPB.src.util
{
    // Scenes often carry 10+ MB of Timeline data, so this walks the raw UTF-8 bytes once and only parses Person storables that fingerprints need.
    internal static class SceneAtomExtractor
    {
        private static readonly string[] SkinStorableIds = PresetFingerprint.SkinStorableIds;

        internal sealed class AtomRecord
        {
            public string AtomId;
            public string Character;
            // Byte range of the atom object in the inflated scene; -1 when the scene needed the lenient fallback parse.
            public int Start = -1;
            public int End = -1;
            public readonly Dictionary<string, string> Fps = new Dictionary<string, string>(StringComparer.Ordinal);
            // Skin-preset JSON kept inline because skins are small and applied often.
            public string SkinPreset;
        }

        [ThreadStatic] private static bool t_malformed;
        [ThreadStatic] private static byte[] t_closers;
        [ThreadStatic] private static MemoryStream t_slice;
        [ThreadStatic] private static List<JSONNode> t_nodes;

        internal static bool LastExtractUsedFallback { get { return t_malformed; } }

        internal static int Extract(string text, string selfPackageUid, List<AtomRecord> outAtoms)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            return Extract(bytes, bytes.Length, selfPackageUid, outAtoms);
        }

        // Falls back to VaM's own lenient parser when the byte walk hits JSON it cannot step through.
        internal static int Extract(byte[] buf, int length, string selfPackageUid, List<AtomRecord> outAtoms)
        {
            if (buf == null || length <= 0 || outAtoms == null) return 0;
            int before = outAtoms.Count;
            t_malformed = false;
            if (t_slice == null) t_slice = new MemoryStream(8192);
            ExtractSpans(buf, length, selfPackageUid, outAtoms);
            if (!t_malformed) return outAtoms.Count - before;
            outAtoms.RemoveRange(before, outAtoms.Count - before);
            int offset = HasBom(buf, length) ? 3 : 0;
            return ExtractParsed(Encoding.UTF8.GetString(buf, offset, length - offset), selfPackageUid, outAtoms);
        }

        // Timeline plugins and per-node animation tracks are most of an atom's bytes, and no preset kind reads them.
        internal static bool IsPlaybackStorable(string id)
        {
            return id != null && (id == "PluginManager"
                || id.StartsWith("plugin#", StringComparison.Ordinal)
                || id.EndsWith("Animation", StringComparison.Ordinal));
        }

        // Parses the atom object at [start, end) while copying every storable except plugin and animation ones; null when the bytes cannot be walked.
        internal static JSONClass ParseAtomWithoutPlayback(byte[] s, int start, int end)
        {
            if (s == null || start < 0 || end <= start || end > s.Length || s[start] != '{') return null;
            t_malformed = false;
            var ms = new MemoryStream(64 * 1024);
            ms.WriteByte((byte)'{');
            bool firstMember = true;
            int cursor = start + 1;
            int ks, ke, vs;
            while (true)
            {
                int r = NextKey(s, end, ref cursor, out ks, out ke, out vs);
                if (r == 0) break;
                if (r < 0) return null;
                if (!firstMember) ms.WriteByte((byte)',');
                firstMember = false;
                ms.Write(s, ks - 1, vs - (ks - 1));
                int ve;
                if (KeyEquals(s, ks, ke, "storables") && s[vs] == '[')
                {
                    ms.WriteByte((byte)'[');
                    bool firstStorable = true;
                    int inner = vs + 1;
                    int es;
                    while (true)
                    {
                        int ri = NextItem(s, end, ref inner, out es);
                        if (ri == 0) break;
                        if (ri < 0) return null;
                        int ee = SkipValue(s, end, es);
                        if (ee <= es) return null;
                        inner = ee;
                        if (s[es] == '{' && IsPlaybackStorable(ReadMemberString(s, end, es, "id"))) continue;
                        if (!firstStorable) ms.WriteByte((byte)',');
                        firstStorable = false;
                        ms.Write(s, es, ee - es);
                    }
                    ms.WriteByte((byte)']');
                    ve = inner;
                }
                else
                {
                    ve = SkipValue(s, end, vs);
                    if (ve <= vs) return null;
                    ms.Write(s, vs, ve - vs);
                }
                cursor = ve;
            }
            ms.WriteByte((byte)'}');
            try { return JSON.Parse(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length)) as JSONClass; }
            catch { return null; }
        }

        private static bool HasBom(byte[] b, int n)
        {
            return n >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
        }

        private static int ExtractParsed(string text, string selfPackageUid, List<AtomRecord> outAtoms)
        {
            JSONNode root;
            try { root = JSON.Parse(text); }
            catch { return 0; }
            JSONArray atoms = root != null ? root["atoms"].AsArray : null;
            if (atoms == null) return 0;
            int added = 0;
            var nodes = new List<JSONNode>(32);
            var skinSlice = new StringBuilder(4096);
            for (int a = 0; a < atoms.Count; a++)
            {
                JSONNode atom = atoms[a];
                if (atom == null || atom["type"].Value != "Person") continue;
                JSONArray storables = atom["storables"].AsArray;
                if (storables == null) continue;
                nodes.Clear();
                skinSlice.Length = 0;
                for (int i = 0; i < storables.Count; i++)
                {
                    JSONNode st = storables[i];
                    if (st == null) continue;
                    string id = st["id"].Value;
                    if (PresetFingerprint.IsRelevantStorable(id)) nodes.Add(st);
                    if (Array.IndexOf(SkinStorableIds, id) < 0) continue;
                    skinSlice.Append(',');
                    AppendCompact(JsonSerializationUtil.Serialize(st, 2048), skinSlice);
                }
                outAtoms.Add(BuildRecord(atom["id"].Value, nodes, skinSlice.ToString(), selfPackageUid, -1, -1));
                added++;
            }
            return added;
        }

        private static void ExtractSpans(byte[] s, int n, string selfPackageUid, List<AtomRecord> outAtoms)
        {
            int i = SkipWs(s, n, HasBom(s, n) ? 3 : 0);
            if (i >= n || s[i] != '{') { t_malformed = true; return; }
            int cursor = i + 1;
            int ks, ke, vs;
            while (true)
            {
                int r = NextKey(s, n, ref cursor, out ks, out ke, out vs);
                if (r <= 0) return;
                if (KeyEquals(s, ks, ke, "atoms") && s[vs] == '[')
                {
                    WalkAtoms(s, n, vs, selfPackageUid, outAtoms);
                    return;
                }
                int end = SkipValue(s, n, vs);
                if (end <= vs) { t_malformed = true; return; }
                cursor = end;
            }
        }

        private static int WalkAtoms(byte[] s, int n, int arrStart, string selfPackageUid, List<AtomRecord> outAtoms)
        {
            int cursor = arrStart + 1;
            int es;
            while (true)
            {
                int r = NextItem(s, n, ref cursor, out es);
                if (r == 0) return cursor;
                if (r < 0) return -1;
                int end = s[es] == '{' ? WalkAtom(s, n, es, selfPackageUid, outAtoms) : SkipValue(s, n, es);
                if (end <= es) { t_malformed = true; return -1; }
                cursor = end;
            }
        }

        private static int WalkAtom(byte[] s, int n, int objStart, string selfPackageUid, List<AtomRecord> outAtoms)
        {
            string atomId = null, atomType = null;
            bool collected = false;
            MemoryStream slice = t_slice;
            slice.SetLength(0);
            List<JSONNode> nodes = t_nodes ?? (t_nodes = new List<JSONNode>(32));
            nodes.Clear();
            int cursor = objStart + 1;
            int ks, ke, vs;
            while (true)
            {
                int r = NextKey(s, n, ref cursor, out ks, out ke, out vs);
                if (r == 0) break;
                if (r < 0) return -1;
                int end;
                bool personOrUnknown = atomType == null || atomType == "Person";
                if (personOrUnknown && KeyEquals(s, ks, ke, "storables") && s[vs] == '[')
                {
                    end = WalkStorables(s, n, vs, slice, nodes);
                    collected = true;
                }
                else
                {
                    end = SkipValue(s, n, vs);
                    if (end > vs)
                    {
                        if (KeyEquals(s, ks, ke, "id")) atomId = ReadString(s, vs, end);
                        else if (KeyEquals(s, ks, ke, "type")) atomType = ReadString(s, vs, end);
                    }
                }
                if (end <= vs) { t_malformed = true; return -1; }
                cursor = end;
            }
            if (atomType == "Person" && collected)
                outAtoms.Add(BuildRecord(atomId, nodes, Encoding.UTF8.GetString(slice.GetBuffer(), 0, (int)slice.Length), selfPackageUid, objStart, cursor));
            return cursor;
        }

        private static int WalkStorables(byte[] s, int n, int arrStart, MemoryStream slice, List<JSONNode> nodes)
        {
            int cursor = arrStart + 1;
            int es;
            while (true)
            {
                int r = NextItem(s, n, ref cursor, out es);
                if (r == 0) return cursor;
                if (r < 0) return -1;
                int ee = SkipValue(s, n, es);
                if (ee <= es) { t_malformed = true; return -1; }
                cursor = ee;
                if (s[es] != '{') continue;

                string storableId = ReadMemberString(s, n, es, "id");
                bool isSkin = storableId != null && Array.IndexOf(SkinStorableIds, storableId) >= 0;
                if (!isSkin && !PresetFingerprint.IsRelevantStorable(storableId)) continue;
                JSONNode node = null;
                try { node = JSON.Parse(Encoding.UTF8.GetString(s, es, ee - es)); }
                catch { node = null; }
                if (node != null) nodes.Add(node);
                if (!isSkin) continue;
                slice.WriteByte((byte)',');
                AppendCompact(s, es, ee, slice);
            }
        }

        // Storable ids come first, so this rarely walks far into the object.
        private static string ReadMemberString(byte[] s, int n, int objStart, string key)
        {
            int cursor = objStart + 1;
            int ks, ke, vs;
            while (NextKey(s, n, ref cursor, out ks, out ke, out vs) > 0)
            {
                int end = SkipValue(s, n, vs);
                if (end <= vs) return null;
                if (KeyEquals(s, ks, ke, key)) return ReadString(s, vs, end);
                cursor = end;
            }
            return null;
        }

        private static AtomRecord BuildRecord(string atomId, List<JSONNode> nodes, string skinStorablesWithLeadingCommas, string selfPackageUid, int start, int end)
        {
            var rec = new AtomRecord();
            rec.AtomId = string.IsNullOrEmpty(atomId) ? "Person" : atomId;
            rec.Start = start;
            rec.End = end;
            rec.Character = PresetFingerprint.Compute(nodes, selfPackageUid, rec.Fps) ?? "";
            if (!rec.Fps.ContainsKey(PresetFingerprint.Skin)) return rec;

            var preset = new StringBuilder(skinStorablesWithLeadingCommas.Length + 128);
            preset.Append("{\"setUnlistedParamsToDefault\":\"true\",\"storables\":[{\"id\":\"geometry\"");
            if (!string.IsNullOrEmpty(rec.Character))
            {
                preset.Append(",\"character\":");
                AppendQuoted(rec.Character, preset);
            }
            preset.Append('}');
            preset.Append(skinStorablesWithLeadingCommas);
            preset.Append("]}");
            // SELF: is relative to the containing package; pinning it keeps the stored preset valid outside the scene.
            if (!string.IsNullOrEmpty(selfPackageUid)) preset.Replace("\"SELF:/", "\"" + selfPackageUid + ":/");
            rec.SkinPreset = preset.ToString();
            return rec;
        }

        // Drops insignificant whitespace so identical skins from differently formatted scenes hash equal.
        private static void AppendCompact(byte[] s, int start, int end, MemoryStream into)
        {
            bool inStr = false;
            for (int i = start; i < end; i++)
            {
                byte c = s[i];
                if (inStr)
                {
                    into.WriteByte(c);
                    if (c == '\\' && i + 1 < end) { into.WriteByte(s[++i]); continue; }
                    if (c == '"') inStr = false;
                    continue;
                }
                if (c == '"') { inStr = true; into.WriteByte(c); continue; }
                if (c <= ' ') continue;
                into.WriteByte(c);
            }
        }

        private static void AppendCompact(string s, StringBuilder sb)
        {
            bool inStr = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (inStr)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < s.Length) { sb.Append(s[++i]); continue; }
                    if (c == '"') inStr = false;
                    continue;
                }
                if (c == '"') { inStr = true; sb.Append(c); continue; }
                if (c <= ' ') continue;
                sb.Append(c);
            }
        }

        private static void AppendQuoted(string value, StringBuilder sb)
        {
            sb.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '"' || c == '\\') sb.Append('\\');
                sb.Append(c);
            }
            sb.Append('"');
        }

        private static string ReadString(byte[] s, int vs, int ve)
        {
            if (vs >= ve) return "";
            if (s[vs] != '"') return Encoding.UTF8.GetString(s, vs, ve - vs).Trim();
            int inner = vs + 1, len = ve - vs - 2;
            if (len <= 0) return "";
            string raw = Encoding.UTF8.GetString(s, inner, len);
            if (raw.IndexOf('\\') < 0) return raw;
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '\\' && i + 1 < raw.Length)
                {
                    char nx = raw[++i];
                    switch (nx)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'u':
                            int code;
                            if (i + 4 < raw.Length && int.TryParse(raw.Substring(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out code))
                            {
                                sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        default: sb.Append(nx); break;
                    }
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool KeyEquals(byte[] s, int ks, int ke, string key)
        {
            if (ke - ks != key.Length) return false;
            for (int i = 0; i < key.Length; i++)
                if (s[ks + i] != key[i]) return false;
            return true;
        }

        private static int SkipWs(byte[] s, int n, int i)
        {
            while (i < n && s[i] <= ' ') i++;
            return i;
        }

        private static int SkipString(byte[] s, int n, int i)
        {
            i++;
            while (i < n)
            {
                byte c = s[i];
                if (c == '\\') i += 2;
                else if (c == '"') return i + 1;
                else i++;
            }
            return -1;
        }

        // Returns the index just past the value, or -1; mismatched bracket types mark the text malformed.
        private static int SkipValue(byte[] s, int n, int i)
        {
            i = SkipWs(s, n, i);
            if (i >= n) return -1;
            byte c = s[i];
            if (c == '"') return SkipString(s, n, i);
            if (c == '{' || c == '[')
            {
                if (t_closers == null) t_closers = new byte[1024];
                int depth = 0;
                while (i < n)
                {
                    c = s[i];
                    if (c == '"')
                    {
                        i = SkipString(s, n, i);
                        if (i < 0) return -1;
                        continue;
                    }
                    if (c == '{' || c == '[')
                    {
                        if (depth == t_closers.Length) Array.Resize(ref t_closers, depth * 2);
                        t_closers[depth++] = c == '{' ? (byte)'}' : (byte)']';
                    }
                    else if (c == '}' || c == ']')
                    {
                        if (t_closers[--depth] != c) { t_malformed = true; return -1; }
                        if (depth == 0) return i + 1;
                    }
                    i++;
                }
                return -1;
            }
            while (i < n && s[i] != ',' && s[i] != '}' && s[i] != ']') i++;
            return i;
        }

        // 1 = key read (value starts at vs), 0 = object closed (cursor just past '}'), -1 = malformed.
        private static int NextKey(byte[] s, int n, ref int cursor, out int ks, out int ke, out int vs)
        {
            ks = ke = vs = -1;
            int i = SkipWs(s, n, cursor);
            if (i < n && s[i] == ',') i = SkipWs(s, n, i + 1);
            if (i >= n) { t_malformed = true; return -1; }
            if (s[i] == '}') { cursor = i + 1; return 0; }
            if (s[i] != '"') { t_malformed = true; return -1; }
            int keyEnd = SkipString(s, n, i);
            if (keyEnd < 0) { t_malformed = true; return -1; }
            ks = i + 1;
            ke = keyEnd - 1;
            i = SkipWs(s, n, keyEnd);
            if (i >= n || s[i] != ':') { t_malformed = true; return -1; }
            vs = SkipWs(s, n, i + 1);
            if (vs >= n) { t_malformed = true; return -1; }
            return 1;
        }

        // 1 = element starts at es, 0 = array closed (cursor just past ']'), -1 = malformed.
        private static int NextItem(byte[] s, int n, ref int cursor, out int es)
        {
            es = -1;
            int i = SkipWs(s, n, cursor);
            if (i < n && s[i] == ',') i = SkipWs(s, n, i + 1);
            if (i >= n) { t_malformed = true; return -1; }
            if (s[i] == ']') { cursor = i + 1; return 0; }
            if (s[i] == '}' || s[i] == ',') { t_malformed = true; return -1; }
            es = i;
            return 1;
        }
    }
}
