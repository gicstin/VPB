using System;
using System.Collections.Generic;
using SimpleJSON;

namespace VPB
{
    /// <summary>
    /// Where find_content's rows come from. <see cref="Rows"/> is replaced by the headless tests; the
    /// default reads VPB's own stores and touches no GalleryPanel. With a category it reads VPB's
    /// gallery index (the same query the grid runs); without one it lists the tagged items of every
    /// tab from the tag store. Either way each row is then joined with ratings, hide markers, use
    /// history and the Hub data pack.
    /// </summary>
    internal static class VpbMcpContentSources
    {
        /// <summary>
        /// Rows scanned per call at most; past it the result says truncated. The cap comes before
        /// filtering and sorting, so it must hold a whole category: a bigger tab under a 5,000 cap
        /// left half of it out of every rating, tag and "newest" search. A row costs well under a
        /// millisecond since the Hub overlay moved to returned rows only.
        /// </summary>
        internal const int MaxRows = 50000;

        /// <summary>RejectReason prefix: VPB's index fell back to a query without this search's filters.</summary>
        internal const string FiltersDropped = "filters_dropped:";

        internal static Func<ContentQuery, ContentSourceResult> Rows = LiveRows;

        /// <summary>One installed package item with its signals; null when VPB has no entry for the ref.</summary>
        internal static Func<string, ContentRow> Item = LiveItem;

        /// <summary>VPB's entry for an item ref (FileManager.GetVarFileEntry); a seam for tests.</summary>
        internal static Func<string, VarFileEntry> ItemEntry = r => FileManager.GetVarFileEntry(r);

        /// <summary>The user's saved gallery filters (quick filters); null when VPB could not read them.</summary>
        internal static Func<List<QuickFilterEntry>> SavedFilters = LiveSavedFilters;

        /// <summary>One of VPB's history views, its rows carrying their use count and last use.</summary>
        internal static Func<GalleryHistoryFilterMode, ContentSourceResult> History = LiveHistory;

        /// <summary>
        /// Adds the Hub data pack's look overlay (subject, Hub type) to a row about to be returned.
        /// It costs a SQLite connection per package, so it runs only for the rows a call returns,
        /// never in <see cref="Join"/>: reading it for every candidate froze VaM for ~5 s per search
        /// on a large library.
        /// </summary>
        internal static Action<ContentRow> HubOverlay = LiveHubOverlay;

        /// <summary>Whether the user has VPB's Hub data pack (the metrics behind each row's hub fields).</summary>
        internal static Func<bool> DataPackOn = delegate
        {
            try { return VpbLocalDatabase.GetDataPackPackageMetrics() != null; }
            catch { return false; }
        };

        private static void LiveHubOverlay(ContentRow r)
        {
            int sep = r == null || r.Ref == null ? -1 : r.Ref.IndexOf(":/", StringComparison.Ordinal);
            if (sep <= 0) return; // a loose item: no package, no Hub entry
            VpbLocalDatabase.DataPackLookOverlay overlay;
            try { if (!VpbLocalDatabase.TryGetDataPackLookOverlay(r.Ref.Substring(0, sep), out overlay)) return; }
            catch { return; }
            bool subject = !string.IsNullOrEmpty(overlay.Subject);
            bool hubType = !string.IsNullOrEmpty(overlay.HubTypeCategory);
            if (!subject && !hubType) return;
            if (r.DataPack == null) r.DataPack = new JSONClass();
            if (subject) r.DataPack["subject"] = overlay.Subject;
            if (hubType) r.DataPack["hubType"] = overlay.HubTypeCategory;
        }

        internal static ContentRow LiveItem(string reference)
        {
            VarFileEntry entry = ItemEntry(reference);
            if (entry == null) return null;
            // VaM resolves the entry case-insensitively: key the row (ratings join, hide lookup) by VPB's own uid.
            if (!string.IsNullOrEmpty(entry.Uid)) reference = entry.Uid;
            int sep = reference.IndexOf(":/", StringComparison.Ordinal);
            if (sep <= 0) return null;
            string pkg = reference.Substring(0, sep);
            var row = NewRow("", pkg, reference.Substring(sep + 2));
            row.Ref = reference;
            try { row.Loaded = entry.Package != null && entry.Package.IsInstalled(); } catch { row.Loaded = false; }
            var res = new ContentSourceResult();
            res.Rows.Add(row);
            Join(res, true);
            return row;
        }

        /// <summary>VPB's own filter list (what its panel shows), the one save_filter and the other modes edit;
        /// its database can lag it, since QuickFilterSettings.Save swallows a failed write.</summary>
        private static List<QuickFilterEntry> LiveSavedFilters()
        {
            QuickFilterSettings s = VpbMcpSavedFilters.Store();
            return s == null || s.Filters == null ? null : new List<QuickFilterEntry>(s.Filters);
        }

        private static ContentSourceResult LiveHistory(GalleryHistoryFilterMode mode)
        {
            var res = new ContentSourceResult();
            var raw = new List<VpbLocalDatabase.Row>();
            VpbLocalDatabase.GalleryCategoryQueryStats stats;
            if (!VpbLocalDatabase.TryQueryGalleryHistoryRows(mode, GallerySearchQuery.Empty, raw, out stats))
            {
                res.RejectReason = string.IsNullOrEmpty(stats.RejectReason) ? "query_false" : stats.RejectReason;
                return res;
            }
            foreach (VpbLocalDatabase.Row r in raw)
            {
                if (res.Rows.Count >= MaxRows) { res.Truncated = true; break; }
                // No category: the history view (Recent, MostUsed...) is not a gallery tab, and history
                // rows do not say which tab an item is in.
                ContentRow row;
                if (!string.IsNullOrEmpty(r.PackageUid) && !string.IsNullOrEmpty(r.InternalPath))
                    row = NewRow("", r.PackageUid, r.InternalPath);
                else
                {
                    // A loose (non-package) item: its usage key is its only address.
                    row = new ContentRow();
                    row.Category = "";
                    row.Ref = r.ItemUsageKey ?? "";
                    row.Name = row.Ref.Substring(row.Ref.LastIndexOf('/') + 1);
                }
                row.Loaded = r.PackageIsLoaded;
                row.DateTicks = r.FirstScannedTicksOrInvalid;
                row.UseCount = r.ItemUsageCount;
                row.LastUsedTicks = r.ItemLastUsedBinary;
                res.Rows.Add(row);
            }
            Join(res, false);
            res.Ok = true;
            return res;
        }

        private static ContentSourceResult LiveRows(ContentQuery q)
        {
            var res = new ContentSourceResult();
            if (!string.IsNullOrEmpty(q.Category))
            {
                if (!IndexRows(q, res)) return res;
            }
            else
            {
                TaggedRows(res);
            }
            Join(res, true);
            res.Ok = true;
            return res;
        }

        private static bool IndexRows(ContentQuery q, ContentSourceResult res)
        {
            Gallery g = Gallery.singleton;
            if (g == null) { res.RejectReason = "gallery_singleton_null"; return false; }
            Gallery.Category cat = g.FindCategoryByName(q.Category);
            if (string.IsNullOrEmpty(cat.name)) { res.RejectReason = "category_not_found"; return false; }

            var raw = new List<VpbLocalDatabase.Row>();
            VpbLocalDatabase.GalleryCategoryQueryStats stats;
            bool ok = VpbLocalDatabase.TryQueryGalleryCategoryRows(
                q.Category, cat.extension, q.Creator ?? "", raw, out stats,
                0, -1, GallerySearchQuery.Parse(q.Query ?? ""), null, null, null, null, null,
                false, false, null,
                q.NewestOnly ? VpbLocalDatabase.PkgVersionFilterNewestOnly : VpbLocalDatabase.PkgVersionFilterOff);
            string rejected = RejectionOf(ok, stats.RejectReason);
            if (rejected != null) { res.RejectReason = rejected; return false; }
            AddIndexRows(res, q.Category, raw, VpbMcpTagStore.LoadCategory(q.Category));
            return true;
        }

        /// <summary>Why VPB's index answer cannot be used as this search's rows; null when it can.</summary>
        internal static string RejectionOf(bool ok, string rejectReason)
        {
            if (!ok) return string.IsNullOrEmpty(rejectReason) ? "query_false" : rejectReason;
            // VPB retries a bind/placeholder mismatch as a category-only query and returns true: those
            // rows ignore the search's query, creator and newest-only filters, so they are not matches.
            if (rejectReason != null && rejectReason.StartsWith("bind_retry_category_only", StringComparison.Ordinal))
                return FiltersDropped + rejectReason;
            return null;
        }

        /// <summary>The index rows as content rows with their user tags, up to <see cref="MaxRows"/>.</summary>
        internal static void AddIndexRows(ContentSourceResult res, string category, List<VpbLocalDatabase.Row> raw,
            Dictionary<string, HashSet<string>> tags)
        {
            foreach (VpbLocalDatabase.Row r in raw)
            {
                if (res.Rows.Count >= MaxRows) { res.Truncated = true; break; }
                var row = NewRow(category, r.PackageUid, r.InternalPath);
                row.Loaded = r.PackageIsLoaded;
                row.DateTicks = r.FirstScannedTicksOrInvalid;
                HashSet<string> t;
                if (tags.TryGetValue(r.PackageUid + VpbMcpTagStore.KeySeparator + r.InternalPath, out t))
                    row.Tags = new List<string>(t);
                res.Rows.Add(row);
            }
        }

        /// <summary>Whether VPB's gallery hides this package item: its own marker, or its package's.</summary>
        internal static bool IsHidden(string pkg, string path)
        {
            return VpbHideIndex.IsItemHidden(pkg, path) || VpbHideIndex.IsPackageHidden(pkg);
        }

        private static void TaggedRows(ContentSourceResult res)
        {
            foreach (string cat in VpbMcpTagStore.Categories())
            {
                foreach (KeyValuePair<string, HashSet<string>> kv in VpbMcpTagStore.LoadCategory(cat))
                {
                    int i = kv.Key.IndexOf(VpbMcpTagStore.KeySeparator);
                    if (i <= 0 || i == kv.Key.Length - 1) continue;
                    if (res.Rows.Count >= MaxRows) { res.Truncated = true; return; }
                    string pkg = kv.Key.Substring(0, i);
                    var row = NewRow(cat, pkg, kv.Key.Substring(i + 1));
                    row.Tags = new List<string>(kv.Value);
                    row.Loaded = PackageRegistered(pkg);
                    res.Rows.Add(row);
                }
            }
        }

        private static ContentRow NewRow(string category, string pkg, string path)
        {
            var row = new ContentRow();
            row.Category = category;
            row.Ref = pkg + ":/" + path;
            int dot = pkg.IndexOf('.');
            row.Creator = dot > 0 ? pkg.Substring(0, dot) : pkg;
            int slash = path.LastIndexOf('/');
            row.Name = slash >= 0 ? path.Substring(slash + 1) : path;
            return row;
        }

        /// <summary>Loaded = the .var sits in AddonPackages (VPB's own test). Never ensureInstalled:
        /// that default would load the package as a side effect of a read.</summary>
        private static bool PackageRegistered(string uid)
        {
            try
            {
                VarPackage p = FileManager.GetPackage(uid, false);
                return p != null && p.IsInstalled();
            }
            catch { return false; }
        }

        /// <summary>The usage key VPB records for an item (<see cref="VpbLocalDatabase.BuildUsageKey"/> of its entry).</summary>
        internal static string UsageKey(string reference)
        {
            return (reference ?? "").Replace('\\', '/').Trim().ToLowerInvariant();
        }

        private static void Join(ContentSourceResult res, bool readUsage)
        {
            if (res.Rows.Count == 0) return;

            Dictionary<string, int> ratings = null;
            try { if (RatingsManager.Instance != null) ratings = RatingsManager.Instance.SnapshotRatings(); }
            catch { ratings = null; }

            var keys = new List<string>(res.Rows.Count);
            foreach (ContentRow r in res.Rows) keys.Add(UsageKey(r.Ref));
            var usage = new Dictionary<string, VpbLocalDatabase.ItemUsage>();
            if (readUsage) VpbLocalDatabase.TryReadItemUsage(keys, usage);

            Dictionary<string, VpbLocalDatabase.DataPackPackageMetrics> metrics = null;
            try { metrics = VpbLocalDatabase.GetDataPackPackageMetrics(); }
            catch { metrics = null; }
            res.DataPackOn = metrics != null;

            Dictionary<string, int> looseRatings = null;
            for (int i = 0; i < res.Rows.Count; i++)
            {
                ContentRow r = res.Rows[i];
                int rating;
                if (ratings != null && ratings.TryGetValue(r.Ref, out rating)) r.Rating = rating;
                int sep = r.Ref.IndexOf(":/", StringComparison.Ordinal);
                if (sep <= 0)
                {
                    // A loose item: no package, no hide marker or Hub entry. Its ref is its lowercased usage
                    // key, while VPB keys its rating by the path in its own case.
                    if (r.Rating == 0 && ratings != null)
                    {
                        if (looseRatings == null) looseRatings = CaseInsensitive(ratings);
                        if (looseRatings.TryGetValue(r.Ref, out rating)) r.Rating = rating;
                    }
                    continue;
                }
                string pkg = r.Ref.Substring(0, sep);
                try { r.Hidden = IsHidden(pkg, r.Ref.Substring(sep + 2)); } catch { r.Hidden = false; }
                VpbLocalDatabase.ItemUsage u;
                if (usage.TryGetValue(keys[i], out u))
                {
                    r.UseCount = u.UseCount;
                    r.LastUsedTicks = u.LastUsedBinary;
                }
                if (metrics != null) r.DataPack = HubFields(pkg, metrics);
            }
        }

        private static Dictionary<string, int> CaseInsensitive(Dictionary<string, int> ratings)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, int> kv in ratings)
            {
                int had;
                if (!map.TryGetValue(kv.Key, out had) || kv.Value > had) map[kv.Key] = kv.Value;
            }
            return map;
        }

        // The Hub numbers every row needs for sorting: one dictionary read, no SQLite. The overlay
        // (subject, Hub type) is added later by HubOverlay, for returned rows only.
        private static JSONClass HubFields(string pkg, Dictionary<string, VpbLocalDatabase.DataPackPackageMetrics> metrics)
        {
            VpbLocalDatabase.DataPackPackageMetrics m;
            if (!metrics.TryGetValue(pkg, out m)) return null;
            var o = new JSONClass();
            o["rating"].AsFloat = m.RatingX100 / 100f;
            o["downloads"].AsInt = m.Downloads;
            return o;
        }
    }
}
