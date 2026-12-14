using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>
    /// Saved filters (wave 2 part 4): VPB's own filter list (QuickFilterSettings, saved to its database
    /// and quick_filters.json on every change), edited with the arguments find_content search takes.
    /// save_filter is the inverse of list_saved_filters' mapping (VpbMcpContentSearch.FilterToSearchArgs),
    /// so a filter saved here lists back as the search it was saved from.
    /// </summary>
    internal static class VpbMcpSavedFilters
    {
        internal static Func<QuickFilterSettings> Store;
        /// <summary>A gallery tab's path from its title (VPB applies a filter's tab by path), or null.</summary>
        internal static Func<string, string> CategoryPathOf;
        /// <summary>VPB's open filter panels re-read the list (what its own UI does after each change).</summary>
        internal static Action RefreshPanels;
        /// <summary>The filters VPB's saved copy holds: what its Load would give at the next start.</summary>
        internal static Func<List<QuickFilterEntry>> Persisted;

        static VpbMcpSavedFilters() { ResetSeams(); }

        internal static void ResetSeams()
        {
            Store = () => QuickFilterSettings.Instance;
            RefreshPanels = GalleryPanel.RefreshOpenQuickFilterPanels;
            // A fresh QuickFilterSettings runs VPB's own Load: its database, or quick_filters.json without one.
            Persisted = () => new QuickFilterSettings().Filters;
            CategoryPathOf = title =>
            {
                Gallery g = Gallery.singleton;
                if (g == null) return null;
                foreach (Gallery.Category c in g.CloneCategoriesForIndex())
                    if (c.name == title) return c.path;
                return null;
            };
        }

        /// <summary>The search arguments a VPB filter can hold; minRating and paging it cannot, and match only
        /// as VPB's global tag setting.</summary>
        internal static readonly string[] Holdable =
            { "category", "query", "creator", "tags", "match", "excludeTags", "hidden", "loaded", "newestOnly", "used", "by" };

        private static QuickFilterEntry Find(string name)
        {
            QuickFilterSettings s = Store();
            if (s == null || s.Filters == null) return null;
            foreach (QuickFilterEntry f in s.Filters) if (f != null && f.Name == name) return f;
            return null;
        }

        private static QuickFilterEntry Named(List<QuickFilterEntry> list, string name)
        {
            if (list == null) return null;
            foreach (QuickFilterEntry f in list) if (f != null && f.Name == name) return f;
            return null;
        }

        /// <summary>
        /// Null when VPB's saved copy holds the change (kept), else the error to return. QuickFilterSettings.Save
        /// swallows a failed write, so the in-memory list alone does not prove the change will survive a restart.
        /// </summary>
        private static VamMcpTools.Result NotKept(Func<List<QuickFilterEntry>, bool> kept, string lacks)
        {
            List<QuickFilterEntry> saved;
            try { saved = Persisted(); }
            catch (Exception) { saved = null; }
            if (saved != null && kept(saved)) return null;
            return VamMcpTools.Error("not saved: VPB's filter list has the change for this session, but its saved copy "
                + "(its database, or quick_filters.json without one) " + (saved == null ? "could not be read" : lacks)
                + ", so the change would be undone at VaM's next restart. find_content list_saved_filters shows the "
                + "live list.");
        }

        private static VamMcpTools.Result Missing(string name)
        {
            return VamMcpTools.Error("no saved filter is named '" + name + "' (names match exactly; find_content "
                + "list_saved_filters lists them)");
        }

        /// <summary>A VPB filter from search arguments; problem names what it cannot hold.</summary>
        internal static QuickFilterEntry FromSearch(JSONClass s, out string problem)
        {
            problem = null;
            foreach (KeyValuePair<string, JSONNode> kv in s)
                if (Array.IndexOf(Holdable, kv.Key) < 0)
                {
                    problem = "a saved filter cannot hold '" + kv.Key + "' (it holds " + string.Join(", ", Holdable) + ")";
                    return null;
                }
            // The nested object skips the tool's own argument checks: apply search's rules for the tag lists.
            var asArgs = new VamMcpTools.Args(s);
            foreach (string key in new[] { "tags", "excludeTags" })
            {
                if (!Has(s, key)) continue;
                problem = VpbMcpTagTools.ValueProblem(key, asArgs);
                if (problem != null) return null;
            }
            var e = new QuickFilterEntry();
            string category = Str(s, "category");
            List<string> tags = Lower(s, "tags");
            if (category == null && tags.Count == 0) { problem = "a saved filter needs 'category' (a gallery tab) or 'tags'"; return null; }
            {
                // Omitted, it is 'all', as find_content's search reads it.
                bool given = Has(s, "match");
                string match = given ? s["match"].Value : "all";
                if (match != "all" && match != "any") { problem = "'match' must be 'all' or 'any'"; return null; }
                // VPB has no per-filter AND/OR; with fewer than 2 tags the setting is moot.
                string vpb = VpbMcpContentSearch.TagMatch();
                if (tags.Count >= 2 && match != vpb)
                {
                    problem = "a saved filter cannot hold match " + (given ? "'" + match + "'" : "'all' (find_content's default)")
                        + ": VPB combines a filter's tags by one global setting (tag filter combine mode), now '" + vpb
                        + "'; pass match '" + vpb + "' to save it as VPB will apply it";
                    return null;
                }
            }
            if (category != null)
            {
                string path = CategoryPathOf(category);
                if (path == null) { problem = "VPB has no gallery tab '" + category + "' (find_content list_tags lists them)"; return null; }
                e.CategoryTitle = category;
                e.CategoryPath = path;
            }
            string query = Str(s, "query");
            if (query != null && category == null) { problem = "'query' needs 'category' (VPB searches text in one tab)"; return null; }
            e.SearchText = query;
            e.Creator = Str(s, "creator");
            e.UserTags = tags;
            e.ExcludedUserTags = Lower(s, "excludeTags");
            if (!Mode(s, "hidden", new[] { "exclude", "include", "only" }, ref e.BrowseHiddenMode, out problem)) return null;
            if (!Mode(s, "loaded", new[] { "any", "loaded", "unloaded" }, ref e.BrowseLoadedMode, out problem)) return null;
            if (!Mode(s, "used", new[] { "any", null, "never" }, ref e.BrowseUnusedMode, out problem)) return null;
            if (Has(s, "newestOnly"))
            {
                string b = s["newestOnly"].Value;
                if (b != "true" && b != "false") { problem = "'newestOnly' must be true or false"; return null; }
                e.BrowseOldVersionsMode = b == "true" ? 1 : 0;
            }
            string by = Str(s, "by");
            if (by != null)
            {
                SortType t;
                switch (by)
                {
                    case "name": t = SortType.Name; break;
                    case "rating": t = SortType.Rating; break;
                    case "useCount": t = SortType.UsageCount; break;
                    case "date": t = SortType.DateAdded; break;
                    case "hubRating": t = SortType.HubRating; break;
                    case "hubDownloads": t = SortType.HubDownloads; break;
                    default: problem = "a saved filter cannot sort by '" + by + "' (VPB's sorts: name, rating, useCount, date, hubRating, hubDownloads)"; return null;
                }
                // As search sorts: names A to Z, everything else highest first.
                e.SortState = new SortState(t, t == SortType.Name ? SortDirection.Ascending : SortDirection.Descending);
            }
            return e;
        }

        private static bool Has(JSONClass s, string key)
        {
            foreach (KeyValuePair<string, JSONNode> kv in s) if (kv.Key == key) return true;
            return false;
        }

        private static string Str(JSONClass s, string key)
        {
            if (!Has(s, key)) return null;
            string v = s[key].Value;
            return string.IsNullOrEmpty(v) ? null : v;
        }

        private static List<string> Lower(JSONClass s, string key)
        {
            var list = new List<string>();
            if (!Has(s, key)) return list;
            JSONArray arr = s[key] as JSONArray;
            if (arr == null) return list;
            foreach (JSONNode n in arr)
                if (n != null && !string.IsNullOrEmpty(n.Value)) list.Add(n.Value.Trim().ToLowerInvariant());
            return list;
        }

        /// <summary>A Browse* cycle from its search value (index = VPB's mode; a null entry it cannot hold).</summary>
        private static bool Mode(JSONClass s, string key, string[] values, ref int mode, out string problem)
        {
            problem = null;
            if (!Has(s, key)) return true;
            string v = s[key].Value;
            int i = Array.IndexOf(values, v);
            if (i < 0 || v == null)
            {
                var ok = new List<string>();
                foreach (string x in values) if (x != null) ok.Add(x);
                problem = "a saved filter cannot hold " + key + " '" + v + "' (it holds " + string.Join(", ", ok.ToArray()) + ")";
                return false;
            }
            mode = i;
            return true;
        }

        private static JSONClass Described(QuickFilterEntry f)
        {
            var c = new JSONClass();
            c["filter"] = f.Name ?? "";
            JSONClass args = VpbMcpContentSearch.FilterToSearchArgs(f);
            c["search"] = args["search"];
            c["unmapped"] = args["unmapped"];
            return c;
        }

        internal static VamMcpTools.Result Save(VamMcpTools.Args a)
        {
            string name = (a.Str("filter") ?? "").Trim();
            JSONClass search = a.Node("search") as JSONClass;
            if (search == null) return VamMcpTools.Error("'search' must be an object of find_content search arguments");
            if (Find(name) != null)
                return VamMcpTools.Error("a saved filter named '" + name + "' already exists (rename_filter or delete_tags delete_filter it first)");
            string problem;
            QuickFilterEntry e = FromSearch(search, out problem);
            if (e == null) return VamMcpTools.Error(problem);
            e.Name = name;
            Store().AddFilter(e);
            RefreshPanels();
            VamMcpTools.Result lost = NotKept(saved => Named(saved, name) != null, "lacks it");
            if (lost != null) return lost;
            return VamMcpTools.Ok(Described(e));
        }

        /// <summary>
        /// The quick-filter panel's Merge without its UI: the sources' leaves (a merged source adds its own,
        /// past QuickFiltersMergeMaxMembers VPB refuses, as here), VPB's "A + B" name, VPB's merged entry.
        /// </summary>
        internal static VamMcpTools.Result Merge(VamMcpTools.Args a)
        {
            var sources = new List<QuickFilterEntry>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            var from = new JSONArray();
            foreach (JSONNode n in (JSONArray)a.Node("filters"))
            {
                if (!names.Add(n.Value)) return VamMcpTools.Error("'" + n.Value + "' is named twice in 'filters'");
                QuickFilterEntry e = Find(n.Value);
                if (e == null) return Missing(n.Value);
                sources.Add(e);
                from.Add(n.Value);
            }
            int max = GalleryUiDesignTokens.QuickFiltersMergeMaxMembers;
            int all = 0;
            var counts = new List<string>();
            foreach (QuickFilterEntry e in sources)
            {
                int n = QuickFiltersUI.MergeLeafCount(e);
                all += n;
                counts.Add("'" + e.Name + "' " + n);
            }
            // VPB's panel refuses a selection past its limit ("Merge limit is 6 filters"), never drops members.
            if (all > max)
                return VamMcpTools.Error("VPB's merge limit is " + max + " members; these give " + all + " ("
                    + string.Join(", ", counts.ToArray()) + "; a merged filter counts its own members). Nothing was saved.");
            var leaves = new List<QuickFilterEntry>();
            foreach (QuickFilterEntry e in sources) QuickFilterEntry.CollectMergeLeaves(e, leaves, max);
            if (leaves.Count < 2) return VamMcpTools.Error("a merged filter needs 2 or more members; these give " + leaves.Count);
            string name = a.Has("filter") ? a.Str("filter").Trim() : QuickFiltersUI.BuildMergeNameFromSelection(sources);
            if (Find(name) != null)
                return VamMcpTools.Error("a saved filter named '" + name + "' already exists (give 'filter' a new name)");
            QuickFilterEntry merged = QuickFilterEntry.CreateMerged(name, leaves);
            Store().AddFilter(merged);
            RefreshPanels();
            VamMcpTools.Result lost = NotKept(delegate(List<QuickFilterEntry> saved)
            {
                QuickFilterEntry f = Named(saved, name);
                return f != null && f.IsMerged;
            }, "lacks it");
            if (lost != null) return lost;
            var c = new JSONClass();
            c["filter"] = merged.Name;
            var parts = new JSONArray();
            foreach (QuickFilterEntry m in merged.MergeMembers) parts.Add(Described(m));
            c["parts"] = parts;
            c["from"] = from;
            c["note"] = "VPB's panel shows it as one button: a click shows what any member matches; its dice picks one item "
                + "per member in order. Members are copies, so later edits to a source do not reach it; to change "
                + "its members, delete_filter it and merge again.";
            return VamMcpTools.Ok(c);
        }

        internal static VamMcpTools.Result Rename(VamMcpTools.Args a)
        {
            string name = a.Str("filter");
            string to = (a.Str("newName") ?? "").Trim();
            QuickFilterEntry e = Find(name);
            if (e == null) return Missing(name);
            if (to.Length == 0) return VamMcpTools.Error("'newName' must not be empty");
            if (to != name && Find(to) != null) return VamMcpTools.Error("a saved filter named '" + to + "' already exists");
            Store().RenameFilter(e, to);
            RefreshPanels();
            VamMcpTools.Result lost = NotKept(saved => Named(saved, to) != null && (to == name || Named(saved, name) == null),
                "still has the old name");
            if (lost != null) return lost;
            var c = new JSONClass();
            c["filter"] = e.Name;
            c["before"] = name;
            c["after"] = e.Name;
            return VamMcpTools.Ok(c);
        }

        internal static VamMcpTools.Result Pin(VamMcpTools.Args a, bool pinned)
        {
            string name = a.Str("filter");
            QuickFilterEntry e = Find(name);
            if (e == null) return Missing(name);
            bool was = e.Pinned;
            Store().SetPinned(e, pinned);
            RefreshPanels();
            string filterName = e.Name;
            VamMcpTools.Result lost = NotKept(delegate(List<QuickFilterEntry> saved)
            {
                QuickFilterEntry f = Named(saved, filterName);
                return f != null && f.Pinned == pinned;
            }, "does not have the new pin state");
            if (lost != null) return lost;
            var c = new JSONClass();
            c["filter"] = e.Name;
            c["previous"].AsBool = was;
            c["now"].AsBool = e.Pinned;
            return VamMcpTools.Ok(c);
        }

        internal static VamMcpTools.Result Delete(VamMcpTools.Args a)
        {
            string name = a.Str("filter");
            QuickFilterEntry e = Find(name);
            if (e == null) return Missing(name);
            JSONClass c;
            if (e.IsMerged)
            {
                // Its own tab is only its first member's (CreateMerged), so as a 'search' it would rebuild a
                // plain one-tab filter; it is its parts, as list_saved_filters shows it.
                c = new JSONClass();
                c["filter"] = e.Name ?? "";
                var parts = new JSONArray();
                foreach (QuickFilterEntry m in e.MergeMembers) parts.Add(Described(m));
                c["parts"] = parts;
                var unmapped = new JSONArray();
                unmapped.Add("a merged filter: its parts are listed; save_filter each part, then merge_filters them to rebuild it");
                c["unmapped"] = unmapped;
            }
            else c = Described(e);
            c["pinned"].AsBool = e.Pinned;
            Store().RemoveFilter(e);
            RefreshPanels();
            if (Find(name) != null) return VamMcpTools.Error("VPB kept the filter '" + name + "'");
            VamMcpTools.Result lost = NotKept(saved => Named(saved, name) == null, "still holds it");
            if (lost != null) return lost;
            c["gone"].AsBool = true;
            return VamMcpTools.Ok(c);
        }
    }
}
