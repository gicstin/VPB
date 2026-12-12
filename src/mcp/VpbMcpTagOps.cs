using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    internal static partial class VpbMcpTagTools
    {
        private static bool TryParseItem(string raw, out string pkg, out string path, out string why)
        {
            pkg = path = why = null;
            if (string.IsNullOrEmpty(raw)) { why = "'item' is required"; return false; }
            int sep = raw.IndexOf(":/", StringComparison.Ordinal);
            if (sep < 0)
            {
                why = "'item' must be a package address 'Creator.Package.<version>:/path'; loose files "
                    + "are not supported";
                return false;
            }
            pkg = raw.Substring(0, sep).Trim();
            path = raw.Substring(sep + 2).Replace('\\', '/').TrimStart('/');
            if (pkg.Length == 0 || path.Length == 0)
            {
                why = "'item' needs both a package and a path: 'Creator.Package.<version>:/path'";
                return false;
            }
            if (pkg.EndsWith(".latest", StringComparison.OrdinalIgnoreCase))
            {
                why = "'item' must name a concrete version; VPB keys tags by version. Resolve .latest "
                    + "with vam_find_content first";
                return false;
            }
            string[] parts = pkg.Split('.');
            bool shaped = parts.Length == 3 && pkg.IndexOfAny(new[] { ':', '/', '\\' }) < 0;
            if (shaped)
                foreach (string part in parts) if (part.Trim().Length == 0) shaped = false;
            if (shaped)
                foreach (char ch in parts[2]) if (ch < '0' || ch > '9') shaped = false;
            if (!shaped)
            {
                why = "'item' must start with a package uid 'Creator.Package.<version>' (a number), "
                    + "not '" + pkg + "'";
                return false;
            }
            return true;
        }

        private static bool TrySplitKey(string key, out string pkg, out string path)
        {
            pkg = path = null;
            int i = key == null ? -1 : key.IndexOf(VpbMcpTagStore.KeySeparator);
            if (i <= 0 || i == key.Length - 1) return false;
            pkg = key.Substring(0, i);
            path = key.Substring(i + 1);
            return true;
        }

        private static bool TryGalleryCategory(string raw, out string why)
        {
            why = null;
            List<string> cats = VpbMcpTagStore.Categories();
            if (!string.IsNullOrEmpty(raw) && cats.Contains(raw)) return true;
            why = "'category' must be one of VPB's gallery categories, spelled exactly: "
                + string.Join(", ", cats.ToArray());
            return false;
        }

        private static VamMcpTools.Result ListTags()
        {
            List<string> cats = VpbMcpTagStore.Categories();
            var items = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var byCat = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
            var display = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int total = 0, unparsed = 0;
            foreach (string cat in cats)
            {
                foreach (KeyValuePair<string, HashSet<string>> kv in VpbMcpTagStore.LoadCategory(cat))
                {
                    string pkg, path;
                    if (!TrySplitKey(kv.Key, out pkg, out path)) { unparsed++; continue; }
                    foreach (string tag in kv.Value)
                    {
                        total++;
                        if (!display.ContainsKey(tag)) display[tag] = tag;
                        int n;
                        items[tag] = items.TryGetValue(tag, out n) ? n + 1 : 1;
                        Dictionary<string, int> per;
                        if (!byCat.TryGetValue(tag, out per))
                            byCat[tag] = per = new Dictionary<string, int>(StringComparer.Ordinal);
                        per[cat] = per.TryGetValue(cat, out n) ? n + 1 : 1;
                    }
                }
            }
            foreach (string tag in VpbMcpTagStore.Vocabulary())
                if (!display.ContainsKey(tag)) display[tag] = tag;

            var tags = new JSONArray();
            foreach (string tag in Sorted(display.Values))
            {
                var t = new JSONClass();
                t["name"] = tag;
                int n;
                t["items"].AsInt = items.TryGetValue(tag, out n) ? n : 0;
                var per = new JSONClass();
                Dictionary<string, int> counts;
                if (byCat.TryGetValue(tag, out counts))
                    foreach (KeyValuePair<string, int> kv in counts) per[kv.Key].AsInt = kv.Value;
                t["byCategory"] = per;
                tags.Add(t);
            }
            var c = new JSONClass();
            c["tags"] = tags;
            c["totalAssignments"].AsInt = total;
            c["categories"] = Strings(cats);
            c["unparsedRows"].AsInt = unparsed;
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result ItemTags(VamMcpTools.Args a)
        {
            string pkg, path, why;
            if (!TryParseItem(a.Str("item"), out pkg, out path, out why)) return Bad(why);
            var tagged = new JSONArray();
            foreach (string cat in VpbMcpTagStore.Categories())
            {
                HashSet<string> tags = VpbMcpTagStore.TagsForRow(cat, pkg, path);
                if (tags.Count == 0) continue;
                var row = new JSONClass();
                row["category"] = cat;
                row["tags"] = Strings(Sorted(tags));
                tagged.Add(row);
            }
            var c = new JSONClass();
            c["item"] = pkg + ":/" + path;
            c["package"] = pkg;
            c["path"] = path;
            c["tagged"] = tagged;
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result FindTagged(VamMcpTools.Args a)
        {
            List<string> wanted;
            string why;
            if (!TryReadTags(a.Node("tags"), out wanted, out why)) return Bad(why);
            string match = a.Has("match") ? a.Str("match") : "all";
            if (string.IsNullOrEmpty(match)) match = "all";
            if (match != "all" && match != "any") return Bad("'match' is 'all' or 'any'");
            string only = a.Has("category") ? a.Str("category") : null;
            List<string> cats;
            if (!string.IsNullOrEmpty(only))
            {
                if (!TryGalleryCategory(only, out why)) return Bad(why);
                cats = new List<string> { only };
            }
            else cats = VpbMcpTagStore.Categories();

            int offset = Math.Max(0, a.Int("offset"));
            int limit = a.Has("limit") ? a.Int("limit") : 0;
            if (limit <= 0) limit = FindDefaultLimit;
            if (limit > FindMaxLimit) limit = FindMaxLimit;

            var hits = new List<string[]>();
            var tagsOf = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            int unparsed = 0;
            foreach (string cat in cats)
            {
                foreach (KeyValuePair<string, HashSet<string>> kv in VpbMcpTagStore.LoadCategory(cat))
                {
                    string pkg, path;
                    if (!TrySplitKey(kv.Key, out pkg, out path)) { unparsed++; continue; }
                    int have = 0;
                    foreach (string t in wanted) if (kv.Value.Contains(t)) have++;
                    if (match == "all" ? have != wanted.Count : have == 0) continue;
                    hits.Add(new[] { cat, pkg, path });
                    tagsOf[cat + "\n" + pkg + "\n" + path] = kv.Value;
                }
            }
            hits.Sort(delegate(string[] x, string[] y)
            {
                for (int i = 0; i < 3; i++)
                {
                    int d = string.Compare(x[i], y[i], StringComparison.OrdinalIgnoreCase);
                    if (d != 0) return d;
                }
                return 0;
            });

            var items = new JSONArray();
            for (int i = offset; i < hits.Count && i < offset + limit; i++)
            {
                string[] h = hits[i];
                var row = new JSONClass();
                row["category"] = h[0];
                row["item"] = h[1] + ":/" + h[2];
                row["package"] = h[1];
                row["path"] = h[2];
                row["tags"] = Strings(Sorted(tagsOf[h[0] + "\n" + h[1] + "\n" + h[2]]));
                items.Add(row);
            }
            var c = new JSONClass();
            c["items"] = items;
            c["total"].AsInt = hits.Count;
            c["offset"].AsInt = offset;
            c["limit"].AsInt = limit;
            c["has_more"].AsBool = offset + limit < hits.Count;
            c["unparsedRows"].AsInt = unparsed;
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result WriteTags(VamMcpTools.Args args, bool add)
        {
            string pkg, path, why;
            if (!TryParseItem(args.Str("item"), out pkg, out path, out why)) return Bad(why);
            string cat = args.Str("category");
            if (!TryGalleryCategory(cat, out why)) return Bad(why);
            if (add && string.Equals(cat, PackageListCategory, StringComparison.Ordinal))
                return Bad("VPB's '" + PackageListCategory + "' tab lists whole "
                    + "packages, not items, so a tag filed there would never be shown. Use the item's own "
                    + "tab (e.g. Scenes, Appearance), or EVERYTHING.");
            List<string> tags;
            if (!TryReadTags(args.Node("tags"), out tags, out why)) return Bad(why);

            HashSet<string> before = VpbMcpTagStore.TagsForRow(cat, pkg, path);
            int n;
            bool ok = add
                ? VpbMcpTagStore.Assign(cat, pkg, path, tags, out n)
                : VpbMcpTagStore.Remove(cat, pkg, path, tags, out n);
            HashSet<string> after = VpbMcpTagStore.TagsForRow(cat, pkg, path);

            var c = new JSONClass();
            c["item"] = pkg + ":/" + path;
            c["category"] = cat;
            c["before"] = Strings(Sorted(before));
            c["after"] = Strings(Sorted(after));
            bool known = false;
            try { known = MVR.FileManagement.FileManager.FileExists(pkg + ":/" + path, false, false); }
            catch (Exception) { }
            c["knownToVaM"].AsBool = known;
            if (!ok)
                return Fail("VPB reported failure (its SQLite store may be unavailable). 'before' and "
                    + "'after' show what it holds now.", c);

            var requested = new HashSet<string>(tags, StringComparer.OrdinalIgnoreCase);
            var changed = new List<string>();
            foreach (string stored in Sorted(add ? after : before))
            {
                if (!requested.Contains(stored)) continue;
                if (add ? !before.Contains(stored) : !after.Contains(stored)) changed.Add(stored);
            }
            var notDone = new JSONArray();
            foreach (string t in tags)
            {
                bool had = before.Contains(t), has = after.Contains(t);
                if (add ? (!had && has) : (had && !has)) continue;
                if (add ? has : !had)
                {
                    if (add) continue;
                    var r = new JSONClass();
                    r["tag"] = t;
                    r["reason"] = "the item did not carry it";
                    notDone.Add(r);
                    continue;
                }
                var miss = new JSONClass();
                miss["tag"] = t;
                miss["reason"] = add
                    ? "VPB committed but the item does not carry it: its per-item cap or its name rules"
                    : "VPB committed but the item still carries it";
                notDone.Add(miss);
            }
            c[add ? "added" : "removed"] = Strings(changed);
            c[add ? "notApplied" : "notRemoved"] = notDone;
            return VamMcpTools.Ok(c);
        }
    }
}
