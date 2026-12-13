using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>One gallery item as find_content reports it: VPB's index row joined with the user's
    /// own signals (rating, tags, hide marker, use history) and, when enabled, the Hub data pack.</summary>
    internal sealed class ContentRow
    {
        public string Ref;
        public string Category;
        public string Creator;
        public string Name;
        public int Rating;
        public List<string> Tags = new List<string>();
        public bool Hidden;
        public int UseCount;
        /// <summary>DateTime.ToBinary of the last use; 0 = never used.</summary>
        public long LastUsedTicks;
        public bool Loaded;
        /// <summary>DateTime.ToBinary of when VPB first indexed the package (its "New" sort); 0 = unknown.</summary>
        public long DateTicks;
        /// <summary>Hub data-pack fields (rating, downloads, subject, hubType); null = pack off or no entry.</summary>
        public JSONClass DataPack;
    }

    internal sealed class ContentQuery
    {
        public string Query;
        public string Category;
        public List<string> Tags = new List<string>();
        public bool MatchAll = true;
        public List<string> ExcludeTags = new List<string>();
        public string Creator;
        public int MinRating;
        public string Hidden = "exclude";
        public string Loaded = "any";
        public bool NewestOnly = true;
        public string Used = "any";
        public string By = "date";
        public int Offset;
        public int Limit = 25;
    }

    internal sealed class ContentSourceResult
    {
        public bool Ok;
        public string RejectReason;
        public List<ContentRow> Rows = new List<ContentRow>();
        public bool Truncated;
        public bool DataPackOn;
    }

    /// <summary>find_content's search: filter, sort and page rows from <see cref="VpbMcpContentSources"/>.
    /// Pure over its rows, so the headless suite tests it with an injected source.</summary>
    internal static class VpbMcpContentSearch
    {
        internal static readonly string[] HiddenValues = { "exclude", "only", "include" };
        internal static readonly string[] LoadedValues = { "any", "loaded", "unloaded" };
        internal static readonly string[] UsedValues = { "any", "used", "never" };
        internal static readonly string[] ByValues = { "date", "rating", "lastUsed", "useCount", "name", "hubRating", "hubDownloads" };

        // Reasons VPB gives while its index catches up; anything else will not fix itself.
        // gallery_singleton_null: VPB has not built its gallery yet (it does at startup).
        private static readonly string[] TransientReasons = { "rebuild_running", "index_stale_or_empty_sig", "sqlite_unavailable", "gallery_singleton_null" };

        /// <summary>
        /// Whether VPB's grid needs ALL of a filter's user tags (its global Isolate setting) or ANY
        /// (Compound, the default). VPB has no per-filter AND/OR; replaced by the headless tests.
        /// </summary>
        internal static Func<bool> UserTagsRequireAll = () => GalleryPanel.UserTagFilterRequiresAllTagsGlobal();

        internal static ContentQuery FromArgs(VamMcpTools.Args a)
        {
            var q = new ContentQuery();
            q.Query = a.Str("query");
            q.Category = a.Str("category");
            q.Tags = LowerList(a.Node("tags"));
            if (a.Has("match")) q.MatchAll = a.Str("match") != "any";
            q.ExcludeTags = LowerList(a.Node("excludeTags"));
            q.Creator = a.Str("creator");
            q.MinRating = a.Int("minRating");
            if (a.Has("hidden")) q.Hidden = a.Str("hidden");
            if (a.Has("loaded")) q.Loaded = a.Str("loaded");
            if (a.Has("newestOnly")) q.NewestOnly = a.Bool("newestOnly");
            if (a.Has("used")) q.Used = a.Str("used");
            if (a.Has("by")) q.By = a.Str("by");
            q.Offset = Math.Max(0, a.Int("offset"));
            if (a.Has("limit")) q.Limit = a.Int("limit");
            return q;
        }

        private static List<string> LowerList(JSONNode node)
        {
            var list = new List<string>();
            JSONArray arr = node as JSONArray;
            if (arr == null) return list;
            foreach (JSONNode n in arr)
            {
                string s = n == null ? null : n.Value;
                if (!string.IsNullOrEmpty(s)) list.Add(s.Trim().ToLowerInvariant());
            }
            return list;
        }

        internal static bool IsTransient(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return false;
            foreach (string t in TransientReasons) if (reason.StartsWith(t, StringComparison.Ordinal)) return true;
            return false;
        }

        internal static VamMcpTools.Result Search(ContentQuery q)
        {
            if (string.IsNullOrEmpty(q.Category) && q.Tags.Count == 0)
                return VamMcpTools.Error("search needs 'category' (a gallery tab) or 'tags' (to search every tab's tagged items)");
            if (!string.IsNullOrEmpty(q.Query) && string.IsNullOrEmpty(q.Category))
                return VamMcpTools.Error("'query' runs VPB's search in one gallery tab: give 'category' too");

            ContentSourceResult src = VpbMcpContentSources.Rows(q);
            if (src == null || !src.Ok)
            {
                string reason = src == null || string.IsNullOrEmpty(src.RejectReason) ? "unknown" : src.RejectReason;
                if (IsTransient(reason))
                    return VamMcpTools.Error("VPB's gallery index is not ready (" + reason + "); retry in a few seconds. "
                        + "This is not an empty result.");
                if (reason.StartsWith(VpbMcpContentSources.FiltersDropped, StringComparison.Ordinal))
                    return VamMcpTools.Error("VPB's gallery index could not apply this search's filters (query, creator, "
                        + "newest-only) and fell back to the whole tab, so its rows would not be matches; none are "
                        + "returned. Try the search without 'query'. (" + reason + ")");
                if (reason == "category_not_found")
                    return VamMcpTools.Error("VPB has no gallery tab '" + q.Category + "'; find_content list_tags lists "
                        + "the valid tabs. (" + reason + ")");
                return VamMcpTools.Error("VPB could not list the category (" + reason + ")");
            }

            // Tagged rows from every tab carry no index data: no dates, and every version is listed.
            bool tagsOnly = string.IsNullOrEmpty(q.Category);
            string by = tagsOnly && q.By == "date" ? "name" : q.By;

            var hits = new List<ContentRow>();
            foreach (ContentRow r in src.Rows) if (Passes(r, q)) hits.Add(r);
            hits.Sort(Comparer(by));

            bool packOn = src.DataPackOn;
            foreach (ContentRow r in src.Rows) if (r.DataPack != null) { packOn = true; break; }

            var items = new JSONArray();
            for (int i = q.Offset; i < hits.Count && i < q.Offset + q.Limit; i++) items.Add(RowJson(hits[i]));
            var c = new JSONClass();
            c["items"] = items;
            c["total"].AsInt = hits.Count;
            c["offset"].AsInt = q.Offset;
            c["limit"].AsInt = q.Limit;
            c["has_more"].AsBool = q.Offset + q.Limit < hits.Count;
            c["truncated"].AsBool = src.Truncated;
            c["dataPack"] = packOn ? "on" : "off";
            if (tagsOnly)
                c["note"] = "A search by tags across every tab lists each tagged version (newestOnly does not apply) "
                    + "and has no dates, so it sorts by name unless 'by' names another order.";
            return VamMcpTools.Ok(c);
        }

        private static bool Passes(ContentRow r, ContentQuery q)
        {
            if (q.Hidden == "exclude" && r.Hidden) return false;
            if (q.Hidden == "only" && !r.Hidden) return false;
            if (q.Loaded == "loaded" && !r.Loaded) return false;
            if (q.Loaded == "unloaded" && r.Loaded) return false;
            if (q.Used == "used" && r.UseCount <= 0) return false;
            if (q.Used == "never" && r.UseCount > 0) return false;
            if (r.Rating < q.MinRating) return false;
            if (!string.IsNullOrEmpty(q.Creator) && !string.Equals(r.Creator, q.Creator, StringComparison.OrdinalIgnoreCase))
                return false;
            if (q.Tags.Count > 0)
            {
                int have = 0;
                foreach (string t in q.Tags) if (HasTag(r, t)) have++;
                if (q.MatchAll ? have != q.Tags.Count : have == 0) return false;
            }
            foreach (string t in q.ExcludeTags) if (HasTag(r, t)) return false;
            return true;
        }

        private static bool HasTag(ContentRow r, string tag)
        {
            if (r.Tags == null) return false;
            foreach (string t in r.Tags) if (string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static Comparison<ContentRow> Comparer(string by)
        {
            // Every key ends in the Ref, then the tab (ordinal; a tags-only search lists an item once per
            // tab it is tagged in), so equal keys never reorder between pages.
            return delegate(ContentRow x, ContentRow y)
            {
                int d = 0;
                switch (by)
                {
                    case "rating": d = y.Rating.CompareTo(x.Rating); break;
                    case "useCount": d = y.UseCount.CompareTo(x.UseCount); break;
                    case "lastUsed": d = y.LastUsedTicks.CompareTo(x.LastUsedTicks); break;
                    case "name": d = string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase); break;
                    case "hubRating": d = HubNumber(y, "rating").CompareTo(HubNumber(x, "rating")); break;
                    case "hubDownloads": d = HubNumber(y, "downloads").CompareTo(HubNumber(x, "downloads")); break;
                    default: d = y.DateTicks.CompareTo(x.DateTicks); break;
                }
                if (d == 0) d = string.CompareOrdinal(x.Ref, y.Ref);
                return d != 0 ? d : string.CompareOrdinal(x.Category, y.Category);
            };
        }

        private static float HubNumber(ContentRow r, string key)
        {
            if (r.DataPack == null || !r.DataPack.HasKey(key)) return -1f;
            return r.DataPack[key].AsFloat;
        }

        internal static JSONClass RowJson(ContentRow r)
        {
            var o = new JSONClass();
            o["ref"] = r.Ref ?? "";
            o["category"] = r.Category ?? "";
            o["creator"] = r.Creator ?? "";
            o["name"] = r.Name ?? "";
            o["rating"].AsInt = r.Rating;
            var tags = new JSONArray();
            if (r.Tags != null)
            {
                var sorted = new List<string>(r.Tags);
                sorted.Sort(StringComparer.Ordinal);
                foreach (string t in sorted) tags.Add(t);
            }
            o["tags"] = tags;
            o["hidden"].AsBool = r.Hidden;
            o["useCount"].AsInt = r.UseCount;
            string last = Iso(r.LastUsedTicks);
            if (last != null) o["lastUsed"] = last;
            string date = Iso(r.DateTicks);
            if (date != null) o["date"] = date;
            o["loaded"].AsBool = r.Loaded;
            Action<ContentRow> overlay = VpbMcpContentSources.HubOverlay; // only rows being returned pay for it
            if (overlay != null) overlay(r);
            if (r.DataPack != null) o["hub"] = r.DataPack;
            return o;
        }

        // ---- list_saved_filters ----

        /// <summary>
        /// One saved filter as find_content search arguments: { search: {...}, unmapped: [...] }. Every
        /// setting search cannot express is named in unmapped, never dropped silently (the meanings of
        /// VPB's Browse* cycles are in CategoryFilterState.cs).
        /// </summary>
        internal static JSONClass FilterToSearchArgs(QuickFilterEntry f)
        {
            var s = new JSONClass();
            var unmapped = new JSONArray();
            // Untagged-only (2) and tagged-only (3) are exclusive browses: VPB ignores the filter's
            // include/exclude tags in them (GalleryPanel.IsUserTagIncludeExcludeFilterArmed).
            bool presence = f.UserTagAvailFilterMode == 2 || f.UserTagAvailFilterMode == 3;
            JSONArray include = presence ? new JSONArray() : Strings(f.UserTags);
            JSONArray exclude = presence ? new JSONArray() : Strings(f.ExcludedUserTags);
            // search refuses text without a tab, and a search with neither a tab nor user tags.
            bool tab = !string.IsNullOrEmpty(f.CategoryTitle);
            if (tab) s["category"] = f.CategoryTitle;
            else if (include.Count == 0)
                unmapped.Add("no gallery tab and no user tags: search needs one of them ('category' or 'tags')");
            if (!string.IsNullOrEmpty(f.SearchText))
            {
                if (tab) s["query"] = f.SearchText;
                else unmapped.Add("search text '" + f.SearchText + "' (search runs text in one gallery tab only)");
            }
            if (!string.IsNullOrEmpty(f.Creator)) s["creator"] = f.Creator;
            if (include.Count > 0)
            {
                s["tags"] = include;
                // VPB has no per-filter AND/OR: its grid combines the tags by one global setting.
                if (include.Count >= 2) s["match"] = TagMatch();
            }
            if (exclude.Count > 0) s["excludeTags"] = exclude;
            if (f.Tags != null && f.Tags.Count > 0)
                unmapped.Add("VaM content tags (" + string.Join(", ", f.Tags.ToArray()) + "): search filters user tags only");
            if (presence)
            {
                unmapped.Add(f.UserTagAvailFilterMode == 2 ? "untagged items only" : "tagged items only");
                JSONArray ignored = Strings(f.UserTags);
                foreach (JSONNode n in Strings(f.ExcludedUserTags)) ignored.Add("not " + n.Value);
                if (ignored.Count > 0)
                    unmapped.Add("user tags (" + Joined(ignored) + "): VPB ignores them in this mode");
            }

            switch (f.BrowseHiddenMode)
            {
                case 1: s["hidden"] = "include"; break;
                case 2: s["hidden"] = "only"; break;
            }
            switch (f.BrowseLoadedMode)
            {
                case 1: s["loaded"] = "loaded"; break;
                case 2: s["loaded"] = "unloaded"; break;
            }
            switch (f.BrowseOldVersionsMode)
            {
                case 0: s["newestOnly"].AsBool = false; break;
                case 2: unmapped.Add("old versions only"); break;
            }
            switch (f.BrowseUnusedMode)
            {
                case 1: unmapped.Add("unused items sorted first"); break;
                case 2: s["used"] = "never"; break;
            }
            if (f.BrowseAlwaysLoadedMode != 0) unmapped.Add("always-loaded (auto-install) packages");
            if (!string.IsNullOrEmpty(f.LicenseFilter)) unmapped.Add("license type " + f.LicenseFilter);
            if (!string.IsNullOrEmpty(f.PackagePathFilter)) unmapped.Add("package path " + f.PackagePathFilter);
            if (f.GlobalSourceFilter != 0) unmapped.Add(f.GlobalSourceFilter == 1 ? "local files only" : "package files only");
            if (f.ClothingSubfilter != 0 || f.HairSubfilter != 0 || f.AppearanceSubfilter != 0
                || f.PosePeopleFilter != 0 || f.SceneHubSubfilter != 0)
                unmapped.Add("a category subfilter (clothing, hair, appearance, pose or scene type)");

            if (f.SortState != null)
            {
                string by = SortName(f.SortState.Type);
                if (by == null) unmapped.Add("sort " + f.SortState.Type);
                else
                {
                    s["by"] = by;
                    bool ours = by == "name" ? f.SortState.Direction == SortDirection.Ascending
                        : f.SortState.Direction == SortDirection.Descending;
                    if (!ours) unmapped.Add("sort direction " + f.SortState.Direction + " (search sorts " + by
                        + (by == "name" ? " A to Z)" : " highest first)"));
                }
            }
            // VPB restores a filter's tab only when it has one (GalleryPanel.QuickFilter).
            if (!tab && include.Count > 0)
                unmapped.Add("no gallery tab: VPB applies this filter in the tab that is open; search reads every "
                    + "tab's tagged items");

            var o = new JSONClass();
            o["search"] = s;
            o["unmapped"] = unmapped;
            return o;
        }

        /// <summary>How VPB's grid combines a filter's user tags right now: "all" (Isolate) or "any" (Compound).</summary>
        internal static string TagMatch()
        {
            return UserTagsRequireAll() ? "all" : "any";
        }

        private static string SortName(SortType t)
        {
            switch (t)
            {
                case SortType.Name: return "name";
                case SortType.Rating: return "rating";
                case SortType.UsageCount: return "useCount";
                case SortType.DateAdded: return "date";
                case SortType.HubRating: return "hubRating";
                case SortType.HubDownloads: return "hubDownloads";
                default: return null;
            }
        }

        private static JSONArray Strings(List<string> items)
        {
            var a = new JSONArray();
            if (items == null) return a;
            foreach (string s in items) if (!string.IsNullOrEmpty(s)) a.Add(s);
            return a;
        }

        private static string Joined(JSONArray items)
        {
            var parts = new List<string>();
            foreach (JSONNode n in items) parts.Add(n.Value);
            return string.Join(", ", parts.ToArray());
        }

        internal static VamMcpTools.Result ListSavedFilters()
        {
            List<QuickFilterEntry> filters = VpbMcpContentSources.SavedFilters();
            if (filters == null) return VamMcpTools.Error("VPB could not read its saved filters");
            var list = new JSONArray();
            foreach (QuickFilterEntry f in filters)
            {
                var o = new JSONClass();
                o["name"] = f.Name ?? "";
                if (f.IsMerged)
                {
                    // Browsing a merged filter shows the OR of its parts: no single search expresses it.
                    var parts = new JSONArray();
                    foreach (QuickFilterEntry m in f.MergeMembers)
                    {
                        JSONClass p = FilterToSearchArgs(m);
                        p["name"] = m.Name ?? "";
                        parts.Add(p);
                    }
                    o["parts"] = parts;
                }
                else
                {
                    JSONClass args = FilterToSearchArgs(f);
                    o["search"] = args["search"];
                    o["unmapped"] = args["unmapped"];
                }
                list.Add(o);
            }
            var c = new JSONClass();
            c["filters"] = list;
            return VamMcpTools.Ok(c);
        }

        // ---- history ----

        internal static readonly string[] HistoryKinds = { "recent", "most_used" };
        internal static readonly string[] HistoryCategories = { "Scenes", "Appearance", "Clothing", "Hair", "Plugins", "Pose", "Body", "Misc" };
        private static readonly GalleryHistoryFilterMode[] HistoryModes =
        {
            GalleryHistoryFilterMode.Scenes, GalleryHistoryFilterMode.Appearance, GalleryHistoryFilterMode.Clothing,
            GalleryHistoryFilterMode.Hair, GalleryHistoryFilterMode.Plugins, GalleryHistoryFilterMode.Pose,
            GalleryHistoryFilterMode.Body, GalleryHistoryFilterMode.Misc,
        };

        internal static VamMcpTools.Result History(string kind, string category, int limit)
        {
            GalleryHistoryFilterMode mode;
            if (string.IsNullOrEmpty(category))
                mode = kind == "most_used" ? GalleryHistoryFilterMode.MostUsed : GalleryHistoryFilterMode.Recent;
            else
            {
                int i = Array.IndexOf(HistoryCategories, category);
                if (i < 0)
                    return VamMcpTools.Error("'category' for history must be one of: " + string.Join(", ", HistoryCategories)
                        + " (VPB's history views; got '" + category + "')");
                mode = HistoryModes[i];
            }
            ContentSourceResult src = VpbMcpContentSources.History(mode);
            if (src == null || !src.Ok)
            {
                string reason = src == null || string.IsNullOrEmpty(src.RejectReason) ? "unknown" : src.RejectReason;
                return VamMcpTools.Error("VPB could not read its history (" + reason + ")"
                    + (IsTransient(reason) ? "; retry in a few seconds" : ""));
            }
            var rows = new List<ContentRow>(src.Rows);
            rows.Sort(Comparer(kind == "most_used" ? "useCount" : "lastUsed"));
            var items = new JSONArray();
            for (int i = 0; i < rows.Count && i < limit; i++) items.Add(RowJson(rows[i]));
            var c = new JSONClass();
            c["kind"] = kind;
            if (!string.IsNullOrEmpty(category)) c["category"] = category;
            c["items"] = items;
            c["total"].AsInt = rows.Count;
            c["limit"].AsInt = limit;
            c["truncated"].AsBool = src.Truncated;
            return VamMcpTools.Ok(c);
        }

        /// <summary>ISO-8601 UTC for a DateTime.ToBinary value; null for 0 or an unreadable one.</summary>
        internal static string Iso(long binary)
        {
            if (binary <= 0) return null;
            try
            {
                return DateTime.FromBinary(binary).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ",
                    System.Globalization.CultureInfo.InvariantCulture);
            }
            catch
            {
                return null;
            }
        }
    }
}
