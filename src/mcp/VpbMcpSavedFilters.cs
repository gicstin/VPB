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

        static VpbMcpSavedFilters() { ResetSeams(); }

        internal static void ResetSeams()
        {
            Store = () => QuickFilterSettings.Instance;
            RefreshPanels = GalleryPanel.RefreshOpenQuickFilterPanels;
            CategoryPathOf = title =>
            {
                Gallery g = Gallery.singleton;
                if (g == null) return null;
                foreach (Gallery.Category c in g.CloneCategoriesForIndex())
                    if (c.name == title) return c.path;
                return null;
            };
        }

        /// <summary>The search arguments a VPB filter can hold; match, minRating and paging it cannot.</summary>
        internal static readonly string[] Holdable =
            { "category", "query", "creator", "tags", "excludeTags", "hidden", "loaded", "newestOnly", "used", "by" };

        private static QuickFilterEntry Find(string name)
        {
            QuickFilterSettings s = Store();
            if (s == null || s.Filters == null) return null;
            foreach (QuickFilterEntry f in s.Filters) if (f != null && f.Name == name) return f;
            return null;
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
            var e = new QuickFilterEntry();
            string category = Str(s, "category");
            List<string> tags = Lower(s, "tags");
            if (category == null && tags.Count == 0) { problem = "a saved filter needs 'category' (a gallery tab) or 'tags'"; return null; }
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
            return VamMcpTools.Ok(Described(e));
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
            JSONClass c = Described(e);
            if (e.IsMerged)
            {
                var parts = new JSONArray();
                foreach (QuickFilterEntry m in e.MergeMembers) parts.Add(Described(m));
                c["parts"] = parts;
                ((JSONArray)c["unmapped"]).Add("a merged filter: its parts are listed; save_filter saves one part each, not the merge");
            }
            c["pinned"].AsBool = e.Pinned;
            Store().RemoveFilter(e);
            RefreshPanels();
            if (Find(name) != null) return VamMcpTools.Error("VPB kept the filter '" + name + "'");
            c["gone"].AsBool = true;
            return VamMcpTools.Ok(c);
        }
    }
}
