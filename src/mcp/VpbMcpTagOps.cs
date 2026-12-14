using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    internal static partial class VpbMcpTagTools
    {
        /// <summary>VPB's entry for an item address, or null when it has none (e.g. its package is gone).</summary>
        internal static Func<string, FileEntry> ResolveItemEntry = r => FileManager.GetVarFileEntry(r);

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

        private const string AsGiven = "VPB has no entry for this item (is its package gone?), so its tags are read and "
            + "written under the address as given";

        /// <summary>
        /// Swaps a parsed address for the keys VPB tags its entry by (its own uid and path: VaM resolves
        /// an address case-insensitively, VPB's tag rows match exactly). False when VPB has no entry, so the
        /// address stays as given.
        /// </summary>
        private static bool ToVpbKeys(ref string pkg, ref string path)
        {
            FileEntry entry = null;
            try { entry = ResolveItemEntry(pkg + ":/" + path); } catch (Exception) { entry = null; }
            string p, ip;
            if (entry == null || !GalleryPanel.GalleryRowKeysForUserTags(entry, out p, out ip)) return false;
            pkg = p;
            path = ip;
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
            bool vpbEntry = ToVpbKeys(ref pkg, ref path);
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
            if (!vpbEntry) c["note"] = AsGiven;
            return VamMcpTools.Ok(c);
        }

        /// <summary>
        /// get_item: the item's tags per tab (the old get_item_tags fields) plus its signals. Unknown
        /// means VPB has neither an installed entry nor any tag for it; a tagged item whose package is
        /// gone still reads back, with installed false.
        /// </summary>
        private static VamMcpTools.Result GetItem(VamMcpTools.Args a)
        {
            VamMcpTools.Result tags = ItemTags(a);
            if (tags.Status != "ok") return tags;
            var c = (JSONClass)tags.Content;
            string reference = c["item"].Value;
            ContentRow row = VpbMcpContentSources.Item(reference);
            if (row == null && c["tagged"].Count == 0)
                return Bad("VPB does not know '" + reference + "': no installed package item has that address and "
                    + "it carries no tags. find_content search lists what VPB has.");
            c["installed"].AsBool = row != null;
            if (row == null) return VamMcpTools.Ok(c);
            JSONClass signals = VpbMcpContentSearch.RowJson(row);
            foreach (KeyValuePair<string, JSONNode> kv in signals)
            {
                // 'tags' would clash with list_tags' key; 'tagged' already carries them per tab.
                if (kv.Key == "tags" || (kv.Key == "category" && kv.Value.Value.Length == 0)) continue;
                c[kv.Key] = kv.Value;
            }
            // Spec D5: a data pack the user has not enabled is reported, not left out.
            c["dataPack"] = signals.HasKey("hub") || VpbMcpContentSources.DataPackOn() ? "on" : "off";
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result WriteTags(VamMcpTools.Args args, bool add)
        {
            string pkg, path, why;
            if (!TryParseItem(args.Str("item"), out pkg, out path, out why)) return Bad(why);
            bool vpbEntry = ToVpbKeys(ref pkg, ref path);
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

            var c = new JSONClass();
            c["item"] = pkg + ":/" + path;
            c["category"] = cat;
            HashSet<string> after;
            try { after = VpbMcpTagStore.TagsForRow(cat, pkg, path); }
            catch (InvalidOperationException e)
            {
                c["before"] = Strings(Sorted(before));
                c["requested"] = Strings(tags);
                return Fail((ok ? "VPB reported the tags " + (add ? "added" : "removed") : "VPB reported failure")
                    + ", but reading the item's tags back failed (" + e.Message + "). The write may have landed: "
                    + "read mode get_item of find_content to check.", c);
            }
            c["before"] = Strings(Sorted(before));
            c["after"] = Strings(Sorted(after));
            bool known = false;
            try { known = MVR.FileManagement.FileManager.FileExists(pkg + ":/" + path, false, false); }
            catch (Exception) { }
            c["knownToVaM"].AsBool = known;
            if (!vpbEntry) c["note"] = AsGiven;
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
