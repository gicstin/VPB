using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;
using CatRow = VPB.VpbLocalDatabase.GalleryUserTagCategoryInfo;

namespace VPB
{
    internal static partial class VpbMcpTagTools
    {
        private const int CategoryNamesShown = 30;
        private const int RebuildItemCap = 200;

        /// <summary>Where a delete or merge that could not be read back keeps its whole rebuild data.</summary>
        internal static Func<string> RebuildDir = delegate
        {
            string cache = VpbSqlite3.GetCacheVpbDirectoryOrFallback();
            return string.IsNullOrEmpty(cache) ? null : System.IO.Path.Combine(cache, "mcp-rebuild");
        };
        private const string LoosePkgUid = "__local__";
        private const string CreateRefused = "VPB did not create the category: its store may be unavailable, "
            + "or it already holds VPB's maximum of 512 categories.";
        private const string MayHaveLanded = "The write may have landed: read mode list_tag_categories (or "
            + "list_tags) of find_content to check.";

        private static void PutId(JSONClass c, string key, long id)
        {
            if (id >= int.MinValue && id <= int.MaxValue) c[key].AsInt = (int)id;
            else c[key] = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static JSONClass CategoryJson(CatRow row)
        {
            var c = new JSONClass();
            PutId(c, "id", row.Id);
            c["name"] = row.Name;
            c["color"] = row.Color;
            return c;
        }

        private static string CategoryNames(List<CatRow> cats)
        {
            if (cats.Count == 0) return "(none yet)";
            var names = new List<string>();
            for (int i = 0; i < cats.Count && i < CategoryNamesShown; i++) names.Add("'" + cats[i].Name + "'");
            string s = string.Join(", ", names.ToArray());
            if (cats.Count > CategoryNamesShown) s += " and " + (cats.Count - CategoryNamesShown) + " more";
            return s;
        }

        private static bool TryCategoryName(string raw, string label, out string name, out string why)
        {
            why = null;
            name = (raw ?? "").Trim();
            if (name.Length == 0)
            {
                why = label + " is required: a category name of 1 to " + CategoryNameMax + " characters";
                return false;
            }
            if (name.Length > CategoryNameMax)
            {
                why = label + " is " + name.Length + " characters; VPB allows at most " + CategoryNameMax;
                return false;
            }
            foreach (char ch in name)
            {
                if (ch != '\t' && char.IsControl(ch))
                {
                    why = label + " may not hold a line break or a control character";
                    return false;
                }
            }
            return true;
        }

        private static bool TryTagName(string raw, string label, out string norm, out string why)
        {
            why = null;
            norm = (raw ?? "").Trim().ToLowerInvariant();
            if (norm.Length == 0) { why = label + " is required: a tag name"; return false; }
            if (norm.Length > TagNameMax)
            {
                why = label + " is " + norm.Length + " characters; VPB allows at most " + TagNameMax;
                return false;
            }
            foreach (char ch in norm)
            {
                if (ch != '\t' && char.IsControl(ch))
                {
                    why = label + " may not hold a line break or a control character";
                    return false;
                }
            }
            return true;
        }

        private static bool FindCategory(List<CatRow> cats, long id, out CatRow row)
        {
            foreach (CatRow r in cats) if (r.Id == id) { row = r; return true; }
            row = new CatRow();
            return false;
        }

        private static bool FindCategoryByName(List<CatRow> cats, string name, out CatRow row)
        {
            foreach (CatRow r in cats)
                if (string.Equals(r.Name, name, StringComparison.Ordinal)) { row = r; return true; }
            row = new CatRow();
            return false;
        }

        private static string CategoryLabel(List<CatRow> now, List<CatRow> then, long id)
        {
            CatRow row;
            if (FindCategory(now, id, out row) || FindCategory(then, id, out row)) return row.Name;
            return "(category id " + id + ")";
        }

        private static VamMcpTools.Result ListTagCategories()
        {
            List<CatRow> cats = VpbMcpTagStore.ListCategories();
            Dictionary<string, long> assigned = VpbMcpTagStore.Assignments();
            var members = new Dictionary<long, List<string>>();
            foreach (CatRow row in cats) if (!members.ContainsKey(row.Id)) members[row.Id] = new List<string>();
            var dangling = new JSONArray();
            foreach (string tag in Sorted(assigned.Keys))
            {
                long id = assigned[tag];
                List<string> into;
                if (members.TryGetValue(id, out into)) { into.Add(tag); continue; }
                var d = new JSONClass();
                d["tag"] = tag;
                PutId(d, "categoryId", id);
                dangling.Add(d);
            }
            var uncategorized = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string tag in VpbMcpTagStore.Vocabulary())
                if (!assigned.ContainsKey(tag) && !uncategorized.ContainsKey(tag)) uncategorized[tag] = tag;

            var list = new JSONArray();
            foreach (CatRow row in cats)
            {
                JSONClass c = CategoryJson(row);
                c["tags"] = Strings(Sorted(members[row.Id]));
                list.Add(c);
            }
            var outc = new JSONClass();
            outc["tagCategories"] = list;
            outc["uncategorized"] = Strings(uncategorized.Values);
            outc["danglingTags"] = dangling;
            outc["means"] = "each VPB tag category (id, name, colour) with the tags in it; uncategorized: "
                + "tags in none; danglingTags: tags whose category id names no category";
            return VamMcpTools.Ok(outc);
        }

        private static VamMcpTools.Result CreateTagCategory(VamMcpTools.Args args)
        {
            string name, why;
            if (!TryCategoryName(args.Str("tagCategory"), "'tagCategory'", out name, out why)) return Bad(why);
            string requested = ArgText(args, "color");
            if (requested.Length > 0 && !IsHexColor(requested))
                return Bad("'color' must be #RRGGBB (e.g. " + DefaultCategoryColor + "), not '" + requested + "'");
            string color = requested.Length > 0 ? requested : DefaultCategoryColor;

            List<CatRow> before = VpbMcpTagStore.ListCategories();
            foreach (CatRow row in before)
            {
                if (string.Equals(row.Name, name, StringComparison.Ordinal))
                {
                    var same = new JSONClass();
                    same["created"].AsBool = false;
                    same["tagCategory"] = CategoryJson(row);
                    same["categoriesBefore"].AsInt = before.Count;
                    same["categoriesAfter"].AsInt = before.Count;
                    if (requested.Length > 0 && !string.Equals(requested, row.Color, StringComparison.OrdinalIgnoreCase))
                    {
                        same["colorNotApplied"] = requested;
                        same["note"] = "the category already exists; its colour is unchanged (mode "
                            + "set_tag_category_color changes it)";
                    }
                    return VamMcpTools.Ok(same);
                }
            }
            foreach (CatRow row in before)
            {
                if (string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase))
                    return Bad("a tag category '" + row.Name + "' already exists; VPB would "
                        + "store '" + name + "' as a second, near-identical one (names keep their case). "
                        + "Use '" + row.Name + "'.");
            }

            var beforeIds = new HashSet<long>();
            foreach (CatRow row in before) beforeIds.Add(row.Id);

            long id;
            bool ok = VpbLocalDatabase.TryCreateGalleryUserTagCategory(name, color, out id);
            var c = new JSONClass();
            c["categoriesBefore"].AsInt = before.Count;
            List<CatRow> after;
            try { after = VpbMcpTagStore.ListCategories(); }
            catch (InvalidOperationException e)
            {
                if (!ok) return Fail(CreateRefused, c);
                c["gallery"] = VpbMcpTagStore.RefreshGallery(null);
                return Fail("VPB reported the category created, but reading it back "
                    + "failed (" + e.Message + "). " + MayHaveLanded, c);
            }
            c["categoriesAfter"].AsInt = after.Count;
            CatRow made;
            if (id < 0 || !FindCategory(after, id, out made))
            {
                if (!ok) return Fail(CreateRefused, c);
                c["gallery"] = VpbMcpTagStore.RefreshGallery(null);
                return Fail((id < 0
                        ? "VPB reported the category created but returned no id"
                        : "VPB reported category id " + id + " created, but no category with that id was read back")
                    + ". " + MayHaveLanded, c);
            }
            c["created"].AsBool = !beforeIds.Contains(made.Id);
            c["tagCategory"] = CategoryJson(made);
            c["gallery"] = VpbMcpTagStore.RefreshGallery(null);
            if (!string.Equals(made.Name, name, StringComparison.Ordinal))
                return Fail("VPB answered with category id " + made.Id + ", which reads "
                    + "back as '" + made.Name + "', not '" + name + "'. " + MayHaveLanded, c);
            if (!ok) c["note"] = "VPB reported failure, but the category reads back as created";
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result SetTagCategory(VamMcpTools.Args args, bool set)
        {
            List<string> asked;
            string why;
            if (!TryReadTags(args.Node("tags"), out asked, out why)) return Bad(why);

            List<CatRow> cats = VpbMcpTagStore.ListCategories();
            var target = new CatRow { Id = -1 };
            if (set)
            {
                string name = ArgText(args, "tagCategory");
                if (!FindCategoryByName(cats, name, out target))
                    return Bad("'tagCategory' must name an existing VPB tag category, spelled "
                        + "exactly (case too): " + CategoryNames(cats) + ". Create one first.");
                if (target.Id < 0)
                    return Fail("VPB lists the category '" + target.Name + "' with id "
                        + target.Id + "; VPB would read that as 'clear', so nothing was written.", new JSONClass());
            }

            var vocabulary = new HashSet<string>(VpbMcpTagStore.Vocabulary(), StringComparer.Ordinal);
            var tags = new List<string>();
            var unknown = new List<string>();
            foreach (string t in asked)
            {
                string norm = t.Trim().ToLowerInvariant();
                if (vocabulary.Contains(norm)) tags.Add(norm);
                else unknown.Add(t);
            }
            if (unknown.Count > 0)
                return Bad("not in VPB's tag list: " + string.Join(", ", unknown.ToArray())
                    + ". A category is set only on existing tags (nothing was written); tag an item to add a name.");

            Dictionary<string, long> before = VpbMcpTagStore.Assignments();
            bool ok = VpbLocalDatabase.TryAssignGalleryUserTagCategoryBatch(tags, set ? target.Id : -1);
            Dictionary<string, long> after;
            List<CatRow> catsAfter;
            try
            {
                after = VpbMcpTagStore.Assignments();
                catsAfter = VpbMcpTagStore.ListCategories();
            }
            catch (InvalidOperationException e)
            {
                var lost = new JSONClass();
                if (set) lost["tagCategory"] = CategoryJson(target);
                lost["requested"] = Strings(Sorted(tags));
                lost["gallery"] = VpbMcpTagStore.RefreshGallery(null);
                return Fail((ok ? "VPB reported the write committed" : "VPB reported failure")
                    + ", but reading the tags' categories back failed (" + e.Message + "). "
                    + MayHaveLanded, lost);
            }

            var rows = new JSONArray();
            var changed = new List<string>();
            var notApplied = new JSONArray();
            foreach (string t in Sorted(tags))
            {
                long b, af;
                bool had = before.TryGetValue(t, out b), has = after.TryGetValue(t, out af);
                var r = new JSONClass();
                r["tag"] = t;
                r["before"] = had ? CategoryLabel(catsAfter, cats, b) : "";
                r["after"] = has ? CategoryLabel(catsAfter, cats, af) : "";
                rows.Add(r);
                if (had != has || (had && af != b)) changed.Add(t);
                bool reached = set ? (has && af == target.Id) : !has;
                if (!reached)
                {
                    var miss = new JSONClass();
                    miss["tag"] = t;
                    miss["reason"] = set
                        ? "VPB committed but the tag is not in the category on read-back"
                        : "VPB committed but the tag still has a category on read-back";
                    notApplied.Add(miss);
                }
            }
            var c = new JSONClass();
            if (set) c["tagCategory"] = CategoryJson(target);
            c["tags"] = rows;
            c["changed"] = Strings(changed);
            c["notApplied"] = notApplied;
            c["complete"].AsBool = notApplied.Count == 0;
            c["means"] = "before/after: each tag's category as read from VPB before and after the write; '' = none";
            if (!ok)
                return Fail("VPB reported failure (its SQLite store may be unavailable). "
                    + "'tags' shows what it holds now.", c);
            c["gallery"] = VpbMcpTagStore.RefreshGallery(null);
            return VamMcpTools.Ok(c);
        }

        private static Dictionary<string, List<string[]>> ItemsOf(ICollection<string> tags)
        {
            var found = new Dictionary<string, List<string[]>>(StringComparer.OrdinalIgnoreCase);
            foreach (string t in tags) found[t] = new List<string[]>();
            foreach (string[] link in VpbMcpTagStore.AllLinks())
            {
                List<string[]> list;
                if (found.TryGetValue(link[0], out list)) list.Add(new[] { link[1], link[2], link[3] });
            }
            foreach (List<string[]> list in found.Values)
                list.Sort(delegate(string[] x, string[] y)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        int d = string.Compare(x[i], y[i], StringComparison.OrdinalIgnoreCase);
                        if (d != 0) return d;
                    }
                    return 0;
                });
            return found;
        }

        private static string LinkKey(string[] it) { return it[0] + "\n" + it[1] + "\n" + it[2]; }

        /// <summary>
        /// The item rows that rebuild a tag, up to the budget. intoKeys (merge sources only) marks the links the
        /// merge target already had, so undoing a merge needs no full list of the target's own items.
        /// </summary>
        private static void PutItems(JSONClass into, List<string[]> items, HashSet<string> addable, ref int budget,
            HashSet<string> intoKeys)
        {
            var arr = new JSONArray();
            int shown = 0, notRestorable = 0;
            foreach (string[] it in items)
            {
                bool loose = string.Equals(it[1], LoosePkgUid, StringComparison.Ordinal);
                string note = loose ? "a loose file: add_tags takes package items only"
                    : !addable.Contains(it[0]) ? "a category add_tags does not offer (not a gallery tab items are filed in)"
                    : null;
                if (note != null) notRestorable++;
                if (budget <= 0) continue;
                var row = new JSONClass();
                row["category"] = it[0];
                row["item"] = loose ? it[2] : it[1] + ":/" + it[2];
                if (note != null) row["note"] = note;
                if (intoKeys != null && intoKeys.Contains(LinkKey(it))) row["alsoInto"].AsBool = true;
                arr.Add(row);
                shown++;
                budget--;
            }
            into["items"] = arr;
            into["itemsTotal"].AsInt = items.Count;
            into["itemsOmitted"].AsInt = items.Count - shown;
            into["itemsNotRestorable"].AsInt = notRestorable;
        }

        /// <summary>
        /// Refuses a delete or merge whose rebuild list would be cut, unless the caller acknowledged that
        /// (partialRebuild): the items list is the only record of which items carried the tag.
        /// </summary>
        private static VamMcpTools.Result RebuildTooLong(VamMcpTools.Args args, int links, string listWith)
        {
            if (links <= RebuildItemCap || args.Bool("partialRebuild")) return null;
            return Bad("this would remove " + links + " item links, more than the " + RebuildItemCap + " its rebuild "
                + "list holds, so nothing was changed. List every one first with find_content search " + listWith
                + " and hidden 'include', paged by offset; then call again with partialRebuild true.");
        }

        /// <summary>
        /// The whole rebuild data of a delete or merge whose outcome could not be confirmed, written where it
        /// survives the call (an error carries no data); the file's path, or null when it could not be written.
        /// </summary>
        private static string SaveRebuild(string mode, JSONClass data)
        {
            try
            {
                string dir = RebuildDir();
                if (string.IsNullOrEmpty(dir)) return null;
                System.IO.Directory.CreateDirectory(dir);
                string path = System.IO.Path.Combine(dir, mode + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff",
                    System.Globalization.CultureInfo.InvariantCulture) + ".json");
                System.IO.File.WriteAllText(path, data.ToString());
                return path;
            }
            catch (Exception) { return null; }
        }

        /// <summary>A failure after a delete or merge wrote: the rebuild data is kept in a file, named first.</summary>
        private static VamMcpTools.Result FailKeepingRebuild(string mode, string message, JSONClass shown, JSONClass full)
        {
            string path = SaveRebuild(mode, full);
            return Fail((path != null ? "The whole rebuild data is in " + path + ". "
                : "The rebuild data could not be saved to a file; 'items' below is cut. ") + message, shown);
        }

        /// <summary>A delete or merge whose rebuild list was cut (partialRebuild) keeps the whole of it in a file.</summary>
        private static void KeepCutRebuild(string mode, JSONClass c, JSONClass full, bool cut)
        {
            if (!cut) return;
            string path = SaveRebuild(mode, full);
            if (path != null) c["rebuildFile"] = path;
            else c["rebuild"] = c["rebuild"].Value + "; the items lists are cut and the whole of them could not "
                + "be saved to a file";
        }

        private static HashSet<string> AddableCategories()
        {
            var set = new HashSet<string>(VpbMcpTagStore.Categories(), StringComparer.Ordinal);
            set.Remove(PackageListCategory);
            return set;
        }

        private static HashSet<string> VocabularySet()
        {
            return new HashSet<string>(VpbMcpTagStore.Vocabulary(), StringComparer.Ordinal);
        }

        private static JSONClass TagCategoryOf(Dictionary<string, long> assigned, List<CatRow> cats, string tag)
        {
            long id;
            CatRow row;
            if (!assigned.TryGetValue(tag, out id) || !FindCategory(cats, id, out row)) return null;
            return CategoryJson(row);
        }

        private static VamMcpTools.Result RenameTag(VamMcpTools.Args args)
        {
            string tag, newName, why;
            if (!TryTagName(args.Str("tag"), "'tag'", out tag, out why)) return Bad(why);
            if (!TryTagName(args.Str("newName"), "'newName'", out newName, out why)) return Bad(why);
            if (string.Equals(tag, newName, StringComparison.Ordinal))
                return Bad("'newName' is the tag's own name (tag names are lowercase)");
            HashSet<string> vocab = VocabularySet();
            if (!vocab.Contains(tag))
                return Bad("not in VPB's tag list: " + tag + ". Nothing was renamed.");

            var pairs = new List<string[]>();
            foreach (string v in Sorted(vocab))
            {
                if (string.Equals(v, tag, StringComparison.OrdinalIgnoreCase)) pairs.Add(new[] { v, newName });
                else if (v.Length > tag.Length && v.StartsWith(tag, StringComparison.OrdinalIgnoreCase)
                    && v[tag.Length] == ' ')
                    pairs.Add(new[] { v, newName + v.Substring(tag.Length) });
            }
            var tos = new HashSet<string>(StringComparer.Ordinal);
            var collisions = new List<string>();
            foreach (string[] p in pairs)
            {
                if (p[1].Length > TagNameMax)
                    return Bad("renaming '" + p[0] + "' would make '" + p[1].Substring(0, 40)
                        + "...' longer than " + TagNameMax + " characters. Nothing was renamed.");
                tos.Add(p[1]);
                if (vocab.Contains(p[1]) && !string.Equals(p[1], p[0], StringComparison.Ordinal)) collisions.Add(p[1]);
            }
            if (pairs.Count == 1 && collisions.Count == 0)
            {
                string previewName;
                bool vpbSaysMerge;
                if (!VpbLocalDatabase.TryPreviewGalleryUserTagRenameMergeConflict(tag, newName, out previewName, out vpbSaysMerge))
                    return Bad("VPB refuses this rename (its own preview). Nothing was renamed.");
                if (vpbSaysMerge) collisions.Add(newName);
            }
            if (collisions.Count > 0)
                return Bad("renaming '" + tag + "' to '" + newName + "' would MERGE into a tag "
                    + "that already exists: " + string.Join(", ", collisions.ToArray()) + ". That cannot be "
                    + "undone, so it is mode merge_tags of delete_tags, which asks you first. "
                    + "Nothing was renamed.");
            var froms = new List<string>();
            foreach (string[] p in pairs) froms.Add(p[0]);
            var fromSet = new HashSet<string>(froms, StringComparer.Ordinal);
            var swept = new List<string>();
            foreach (string v in Sorted(vocab))
                if (v.Length > newName.Length && v.StartsWith(newName, StringComparison.OrdinalIgnoreCase)
                    && v[newName.Length] == ' ' && !tos.Contains(v) && !fromSet.Contains(v))
                    swept.Add("'" + v + "'");
            if (swept.Count > 0)
                return Bad("renaming back ('" + newName + "' to '" + tag + "') would also rename "
                    + string.Join(", ", swept.ToArray()) + " (VPB renames every '" + newName + " ...' tag), so "
                    + "this rename could not be undone. Choose another name. Nothing was renamed.");

            List<CatRow> cats = VpbMcpTagStore.ListCategories();
            Dictionary<string, long> catBefore = VpbMcpTagStore.Assignments();
            Dictionary<string, List<string[]>> itemsBefore = ItemsOf(froms);
            int linksBefore = 0;
            foreach (List<string[]> list in itemsBefore.Values) linksBefore += list.Count;

            string renamedTo;
            int moved;
            bool ok = VpbLocalDatabase.TryRenameGalleryUserTagPrefixWithChildren(tag, newName, out renamedTo, out moved);
            bool keptAll = true;
            if (ok)
            {
                var byCategory = new Dictionary<long, List<string>>();
                foreach (string[] p in pairs)
                {
                    long id;
                    if (!catBefore.TryGetValue(p[0], out id)) continue;
                    List<string> list;
                    if (!byCategory.TryGetValue(id, out list)) byCategory[id] = list = new List<string>();
                    list.Add(p[1]);
                }
                foreach (KeyValuePair<long, List<string>> kv in byCategory)
                    if (!VpbLocalDatabase.TryAssignGalleryUserTagCategoryBatch(kv.Value, kv.Key)) keptAll = false;
            }

            var c = new JSONClass();
            c["tag"] = tag;
            c["newName"] = newName;
            HashSet<string> vocabAfter;
            Dictionary<string, long> catAfter;
            Dictionary<string, List<string[]>> itemsAfter;
            try
            {
                vocabAfter = VocabularySet();
                catAfter = VpbMcpTagStore.Assignments();
                itemsAfter = ItemsOf(new List<string>(tos));
            }
            catch (InvalidOperationException e)
            {
                c["gallery"] = VpbMcpTagStore.RefreshGallery(froms);
                return Fail((ok ? "VPB reported the rename" : "VPB reported failure")
                    + ", but reading it back failed (" + e.Message + "). " + MayHaveLanded, c);
            }
            var rows = new JSONArray();
            var notRenamed = new List<string>();
            var categoryNotKept = new List<string>();
            foreach (string[] p in pairs)
            {
                var r = new JSONClass();
                r["from"] = p[0];
                r["to"] = p[1];
                r["items"].AsInt = itemsBefore[p[0]].Count;
                r["itemsAfter"].AsInt = itemsAfter[p[1]].Count;
                long had;
                bool hadCategory = catBefore.TryGetValue(p[0], out had);
                r["tagCategory"] = hadCategory ? CategoryLabel(cats, cats, had) : "";
                rows.Add(r);
                if (vocabAfter.Contains(p[0]) || !vocabAfter.Contains(p[1])
                    || itemsAfter[p[1]].Count < itemsBefore[p[0]].Count)
                    notRenamed.Add(p[0]);
                long now;
                if (hadCategory && (!catAfter.TryGetValue(p[1], out now) || now != had)) categoryNotKept.Add(p[1]);
            }
            c["renamed"] = rows;
            c["itemLinksMoved"].AsInt = moved;
            c["vpbCountAgrees"].AsBool = moved == linksBefore;
            c["notRenamed"] = Strings(notRenamed);
            c["categoryNotKept"] = Strings(categoryNotKept);
            c["undo"] = "rename_tag with tag '" + newName + "' and newName '" + tag + "'";
            c["means"] = "renamed: each tag VPB renamed (the tag and its '<tag> ...' children), its item count "
                + "before and after, and the category it was put back in; vpbCountAgrees: VPB's own count of "
                + "moved links equals the links read before";
            if (!ok)
                return Fail("VPB reported failure (its SQLite store may be unavailable). "
                    + "'notRenamed' shows what it holds now.", c);
            c["gallery"] = VpbMcpTagStore.RefreshGallery(froms);
            if (!keptAll && categoryNotKept.Count == 0) categoryNotKept.Add("(VPB reported a failed re-assign)");
            c["complete"].AsBool = notRenamed.Count == 0 && categoryNotKept.Count == 0;
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result DeleteTag(VamMcpTools.Args args)
        {
            string tag, why;
            if (!TryTagName(args.Str("tag"), "'tag'", out tag, out why)) return Bad(why);
            if (!VocabularySet().Contains(tag))
                return Bad("not in VPB's tag list: " + tag + ". Nothing was deleted.");
            List<CatRow> cats = VpbMcpTagStore.ListCategories();
            JSONClass category = TagCategoryOf(VpbMcpTagStore.Assignments(), cats, tag);
            List<string[]> items = ItemsOf(new[] { tag })[tag];
            VamMcpTools.Result tooLong = RebuildTooLong(args, items.Count, "{tags:['" + tag + "']}");
            if (tooLong != null) return tooLong;

            var c = new JSONClass();
            var full = new JSONClass();
            HashSet<string> addable = AddableCategories();
            foreach (JSONClass o in new[] { c, full })
            {
                o["tag"] = tag;
                if (category != null) o["tagCategory"] = category;
                int budget = ReferenceEquals(o, c) ? RebuildItemCap : int.MaxValue;
                PutItems(o, items, addable, ref budget, null);
                o["rebuild"] = "to undo: add_tags with this tag to each item (category = its gallery tab), then "
                    + "set_tag_category if it had one; items with a note cannot be put back by add_tags";
            }

            int removed;
            bool ok = VpbLocalDatabase.TryPurgeGalleryUserTagGlobally(tag, out removed);
            bool stillListed;
            int linksLeft;
            try
            {
                stillListed = VocabularySet().Contains(tag);
                linksLeft = ItemsOf(new[] { tag })[tag].Count;
            }
            catch (InvalidOperationException e)
            {
                c["gallery"] = VpbMcpTagStore.RefreshGallery(new[] { tag });
                return FailKeepingRebuild("delete_tag", (ok ? "VPB reported the tag deleted" : "VPB reported failure")
                    + ", but reading it back failed (" + e.Message + "). " + MayHaveLanded, c, full);
            }
            c["itemLinksRemoved"].AsInt = removed;
            c["vpbCountAgrees"].AsBool = removed == items.Count;
            c["stillListed"].AsBool = stillListed;
            c["linksLeft"].AsInt = linksLeft;
            if (!ok)
                return FailKeepingRebuild("delete_tag", "VPB reported failure (its SQLite store may be unavailable). "
                    + "'stillListed' and 'linksLeft' show what it holds now.", c, full);
            c["gallery"] = VpbMcpTagStore.RefreshGallery(new[] { tag });
            if (stillListed)
                return FailKeepingRebuild("delete_tag", "VPB reported the tag deleted, but it is still listed on "
                    + "read-back.", c, full);
            c["complete"].AsBool = linksLeft == 0;
            KeepCutRebuild("delete_tag", c, full, c["itemsOmitted"].AsInt > 0);
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result MergeTags(VamMcpTools.Args args)
        {
            List<string> asked;
            string into, why;
            if (!TryReadTags(args.Node("tags"), out asked, out why)) return Bad(why);
            if (!TryTagName(args.Str("into"), "'into'", out into, out why)) return Bad(why);
            HashSet<string> vocab = VocabularySet();
            var sources = new List<string>();
            var unknown = new List<string>();
            foreach (string t in asked)
            {
                string norm = t.Trim().ToLowerInvariant();
                if (vocab.Contains(norm)) { if (!sources.Contains(norm)) sources.Add(norm); }
                else unknown.Add(t);
            }
            if (unknown.Count > 0)
                return Bad("not in VPB's tag list: " + string.Join(", ", unknown.ToArray())
                    + ". Nothing was merged.");
            var real = new List<string>();
            foreach (string s in sources) if (!string.Equals(s, into, StringComparison.Ordinal)) real.Add(s);
            if (real.Count == 0)
                return Bad("'tags' names only the target itself; nothing would be merged.");

            List<CatRow> cats = VpbMcpTagStore.ListCategories();
            Dictionary<string, long> assigned = VpbMcpTagStore.Assignments();
            var wanted = new List<string>(real);
            wanted.Add(into);
            Dictionary<string, List<string[]>> itemsBefore = ItemsOf(wanted);
            bool intoExisted = vocab.Contains(into);
            HashSet<string> addable = AddableCategories();
            int sourceLinks = 0;
            foreach (string s in real) sourceLinks += itemsBefore[s].Count;
            // Only the sources' items rebuild a merge (alsoInto marks what the target already had), so only
            // they count against the rebuild list.
            VamMcpTools.Result tooLong = RebuildTooLong(args, sourceLinks,
                "{tags:[t]} for each source t");
            if (tooLong != null) return tooLong;

            var intoKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (string[] it in itemsBefore[into]) intoKeys.Add(LinkKey(it));
            var expected = new HashSet<string>(intoKeys, StringComparer.Ordinal);
            foreach (string s in real)
                foreach (string[] it in itemsBefore[s]) expected.Add(LinkKey(it));
            JSONClass intoCategory = TagCategoryOf(assigned, cats, into);

            var c = new JSONClass();
            var full = new JSONClass();
            foreach (JSONClass o in new[] { c, full })
            {
                o["into"] = into;
                o["intoExisted"].AsBool = intoExisted;
                if (intoCategory != null) o["intoTagCategory"] = intoCategory;
                int budget = ReferenceEquals(o, c) ? RebuildItemCap : int.MaxValue;
                // Sources first: they are what an undo needs; the target's own list only fills what is left.
                var srcs = new JSONArray();
                foreach (string s in real)
                {
                    var row = new JSONClass();
                    row["tag"] = s;
                    JSONClass sc = TagCategoryOf(assigned, cats, s);
                    if (sc != null) row["tagCategory"] = sc;
                    PutItems(row, itemsBefore[s], addable, ref budget, intoKeys);
                    srcs.Add(row);
                }
                var intoBefore = new JSONClass();
                PutItems(intoBefore, itemsBefore[into], addable, ref budget, null);
                o["intoBefore"] = intoBefore;
                o["sources"] = srcs;
                o["rebuild"] = "to undo: for each source, add_tags to its items and set_tag_category if it had "
                    + "one; then remove_tags of the target from each source item without alsoInto (the target "
                    + "had those before)";
            }
            bool cut = c["intoBefore"]["itemsOmitted"].AsInt > 0;
            foreach (JSONNode row in c["sources"].AsArray) if (row["itemsOmitted"].AsInt > 0) cut = true;

            string mergedInto;
            int moved;
            bool ok = VpbLocalDatabase.TryMergeGalleryUserTagsInto(sources, into, out mergedInto, out moved);
            HashSet<string> vocabAfter;
            List<string[]> intoAfter;
            JSONClass intoCategoryAfter;
            try
            {
                vocabAfter = VocabularySet();
                intoAfter = ItemsOf(new[] { into })[into];
                intoCategoryAfter = TagCategoryOf(VpbMcpTagStore.Assignments(), VpbMcpTagStore.ListCategories(), into);
            }
            catch (InvalidOperationException e)
            {
                c["gallery"] = VpbMcpTagStore.RefreshGallery(real);
                return FailKeepingRebuild("merge_tags", (ok ? "VPB reported the merge" : "VPB reported failure")
                    + ", but reading it back failed (" + e.Message + "). " + MayHaveLanded, c, full);
            }
            var notRemoved = new List<string>();
            foreach (string s in real) if (vocabAfter.Contains(s)) notRemoved.Add(s);
            var carried = new HashSet<string>(StringComparer.Ordinal);
            foreach (string[] it in intoAfter) carried.Add(LinkKey(it));
            int notMoved = 0;
            foreach (string key in expected) if (!carried.Contains(key)) notMoved++;
            c["itemLinksMoved"].AsInt = moved;
            c["vpbCountAgrees"].AsBool = moved == sourceLinks;
            c["notRemoved"] = Strings(notRemoved);
            c["intoItemsAfter"].AsInt = intoAfter.Count;
            c["itemsNotMoved"].AsInt = notMoved;
            // Read back, not assumed: whether VPB gives an uncategorised target the sources' category is its call.
            if (intoCategoryAfter != null) c["intoTagCategoryAfter"] = intoCategoryAfter;
            if (intoCategory == null && intoCategoryAfter != null)
                c["rebuild"] = c["rebuild"].Value + "; VPB also gave the target the sources' shared category, so "
                    + "clear_tag_category the target";
            if (!ok)
                return FailKeepingRebuild("merge_tags", "VPB reported failure (its SQLite store may be unavailable). "
                    + "'notRemoved' shows what it holds now.", c, full);
            c["gallery"] = VpbMcpTagStore.RefreshGallery(real);
            c["complete"].AsBool = notRemoved.Count == 0 && notMoved == 0 && vocabAfter.Contains(into);
            if (intoCategory == null && intoCategoryAfter != null) full["rebuild"] = c["rebuild"];
            KeepCutRebuild("merge_tags", c, full, cut);
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result RenameTagCategory(VamMcpTools.Args args)
        {
            string name = ArgText(args, "tagCategory");
            string newName, why;
            if (!TryCategoryName(args.Str("newName"), "'newName'", out newName, out why)) return Bad(why);
            List<CatRow> cats = VpbMcpTagStore.ListCategories();
            CatRow target;
            if (!FindCategoryByName(cats, name, out target))
                return Bad("'tagCategory' must name an existing VPB tag category, spelled "
                    + "exactly (case too): " + CategoryNames(cats) + ".");
            if (string.Equals(target.Name, newName, StringComparison.Ordinal))
                return Bad("'newName' is the category's own name");
            foreach (CatRow row in cats)
            {
                if (row.Id == target.Id) continue;
                if (string.Equals(row.Name, newName, StringComparison.OrdinalIgnoreCase))
                    return Bad("a tag category '" + row.Name + "' already exists; two categories "
                        + "cannot share a name (or differ only in case). Nothing was renamed.");
            }
            if (target.Id < 0)
                return Fail("VPB lists the category '" + target.Name + "' with id " + target.Id
                    + "; VPB's rename ignores a negative id, so nothing was renamed.", new JSONClass());
            bool ok = VpbLocalDatabase.TryRenameGalleryUserTagCategory(target.Id, newName);
            var c = new JSONClass();
            c["before"] = target.Name;
            List<CatRow> after;
            try { after = VpbMcpTagStore.ListCategories(); }
            catch (InvalidOperationException e)
            {
                c["gallery"] = VpbMcpTagStore.RefreshGallery(null);
                return Fail((ok ? "VPB reported the rename" : "VPB reported failure")
                    + ", but reading it back failed (" + e.Message + "). " + MayHaveLanded, c);
            }
            CatRow now;
            bool found = FindCategory(after, target.Id, out now);
            c["after"] = found ? now.Name : "";
            if (found) c["tagCategory"] = CategoryJson(now);
            if (!ok)
                return Fail("VPB reported failure (its SQLite store may be unavailable).", c);
            c["gallery"] = VpbMcpTagStore.RefreshGallery(null);
            if (!found || !string.Equals(now.Name, newName, StringComparison.Ordinal))
                return Fail("VPB reported the rename, but the category reads back as '"
                    + (found ? now.Name : "(gone)") + "'.", c);
            c["undo"] = "rename_tag_category with tagCategory '" + newName + "' and newName '" + target.Name + "'";
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result SetTagCategoryColor(VamMcpTools.Args args)
        {
            string name = ArgText(args, "tagCategory");
            string color = ArgText(args, "color");
            if (!IsHexColor(color))
                return Bad("'color' is required: #RRGGBB (e.g. " + DefaultCategoryColor + "), not '" + color + "'");
            List<CatRow> cats = VpbMcpTagStore.ListCategories();
            CatRow target;
            if (!FindCategoryByName(cats, name, out target))
                return Bad("'tagCategory' must name an existing VPB tag category, spelled "
                    + "exactly (case too): " + CategoryNames(cats) + ".");
            if (target.Id < 0)
                return Fail("VPB lists the category '" + target.Name + "' with id " + target.Id
                    + "; VPB's recolour ignores a negative id, so nothing changed.", new JSONClass());
            bool ok = VpbLocalDatabase.TrySetGalleryUserTagCategoryColor(target.Id, color);
            var c = new JSONClass();
            c["tagCategory"] = target.Name;
            c["before"] = target.Color;
            List<CatRow> after;
            try { after = VpbMcpTagStore.ListCategories(); }
            catch (InvalidOperationException e)
            {
                c["gallery"] = VpbMcpTagStore.RefreshGallery(null);
                return Fail((ok ? "VPB reported the colour set" : "VPB reported failure")
                    + ", but reading it back failed (" + e.Message + "). " + MayHaveLanded, c);
            }
            CatRow now;
            bool found = FindCategory(after, target.Id, out now);
            c["after"] = found ? now.Color : "";
            if (!ok)
                return Fail("VPB reported failure (its SQLite store may be unavailable).", c);
            c["gallery"] = VpbMcpTagStore.RefreshGallery(null);
            if (!found || !string.Equals(now.Color, color, StringComparison.OrdinalIgnoreCase))
                return Fail("VPB reported the colour set, but the category reads back as '"
                    + (found ? now.Color : "(gone)") + "'.", c);
            c["undo"] = IsHexColor(target.Color)
                ? "set_tag_category_color with color '" + target.Color + "'"
                : "the old colour '" + target.Color + "' is not #RRGGBB, which this mode sets; restore it in "
                    + "VPB's Tag Editor (Category, then Manage categories, then Color)";
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result DeleteTagCategory(VamMcpTools.Args args)
        {
            string name = ArgText(args, "tagCategory");
            List<CatRow> cats = VpbMcpTagStore.ListCategories();
            CatRow target;
            if (!FindCategoryByName(cats, name, out target))
                return Bad("'tagCategory' must name an existing VPB tag category, spelled "
                    + "exactly (case too): " + CategoryNames(cats) + ".");
            if (target.Id < 0)
                return Fail("VPB lists the category '" + target.Name + "' with id "
                    + target.Id + "; VPB's delete ignores a negative id, so nothing was deleted.", new JSONClass());

            Dictionary<string, long> before = VpbMcpTagStore.Assignments();
            var members = new List<string>();
            foreach (KeyValuePair<string, long> kv in before) if (kv.Value == target.Id) members.Add(kv.Key);
            var c = new JSONClass();
            c["deleted"] = CategoryJson(target);
            c["tagsCleared"] = Strings(Sorted(members));
            c["rebuild"] = IsHexColor(target.Color)
                ? "to undo: create_tag_category with this name and colour " + target.Color + " (VPB gives it a new id), "
                    + "then set_tag_category with tagsCleared"
                : "to undo: create_tag_category with this name (VPB gives it a new id), then set_tag_category with "
                    + "tagsCleared; the old colour '" + target.Color + "' is not #RRGGBB, which create_tag_category "
                    + "takes, so restore it in VPB's Tag Editor (Category, then Manage categories, then Color)";

            bool ok = VpbLocalDatabase.TryDeleteGalleryUserTagCategory(target.Id);
            List<CatRow> after;
            Dictionary<string, long> assigned;
            try
            {
                after = VpbMcpTagStore.ListCategories();
                assigned = VpbMcpTagStore.Assignments();
            }
            catch (InvalidOperationException e)
            {
                c["gallery"] = VpbMcpTagStore.RefreshGallery(null);
                return Fail((ok ? "VPB reported the category deleted" : "VPB reported failure")
                    + ", but reading it back failed (" + e.Message + "). " + MayHaveLanded, c);
            }
            CatRow still;
            bool stillListed = FindCategory(after, target.Id, out still);
            var notCleared = new List<string>();
            foreach (KeyValuePair<string, long> kv in assigned) if (kv.Value == target.Id) notCleared.Add(kv.Key);
            c["stillListed"].AsBool = stillListed;
            c["notCleared"] = Strings(Sorted(notCleared));
            if (!ok)
                return Fail("VPB reported failure (its SQLite store may be unavailable). "
                    + "'stillListed' and 'notCleared' show what it holds now.", c);
            c["gallery"] = VpbMcpTagStore.RefreshGallery(null);
            if (stillListed)
                return Fail("VPB reported the category deleted, but it is still listed "
                    + "on read-back.", c);
            c["complete"].AsBool = notCleared.Count == 0;
            return VamMcpTools.Ok(c);
        }
    }
}
