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
        /// <summary>Rows scanned per call at most; past it the result says truncated.</summary>
        internal const int MaxRows = 5000;

        internal static Func<ContentQuery, ContentSourceResult> Rows = LiveRows;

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
            Join(res);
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
            if (!ok)
            {
                res.RejectReason = string.IsNullOrEmpty(stats.RejectReason) ? "query_false" : stats.RejectReason;
                return false;
            }
            Dictionary<string, HashSet<string>> tags = VpbMcpTagStore.LoadCategory(q.Category);
            foreach (VpbLocalDatabase.Row r in raw)
            {
                if (res.Rows.Count >= MaxRows) { res.Truncated = true; break; }
                var row = NewRow(q.Category, r.PackageUid, r.InternalPath);
                row.Loaded = r.PackageIsLoaded;
                row.DateTicks = r.FirstScannedTicksOrInvalid;
                HashSet<string> t;
                if (tags.TryGetValue(r.PackageUid + VpbMcpTagStore.KeySeparator + r.InternalPath, out t))
                    row.Tags = new List<string>(t);
                res.Rows.Add(row);
            }
            return true;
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

        private static void Join(ContentSourceResult res)
        {
            if (res.Rows.Count == 0) return;

            Dictionary<string, int> ratings = null;
            try { if (RatingsManager.Instance != null) ratings = RatingsManager.Instance.SnapshotRatings(); }
            catch { ratings = null; }

            var keys = new List<string>(res.Rows.Count);
            foreach (ContentRow r in res.Rows) keys.Add(UsageKey(r.Ref));
            var usage = new Dictionary<string, VpbLocalDatabase.ItemUsage>();
            VpbLocalDatabase.TryReadItemUsage(keys, usage);

            Dictionary<string, VpbLocalDatabase.DataPackPackageMetrics> metrics = null;
            try { metrics = VpbLocalDatabase.GetDataPackPackageMetrics(); }
            catch { metrics = null; }
            res.DataPackOn = metrics != null;

            for (int i = 0; i < res.Rows.Count; i++)
            {
                ContentRow r = res.Rows[i];
                int rating;
                if (ratings != null && ratings.TryGetValue(r.Ref, out rating)) r.Rating = rating;
                int sep = r.Ref.IndexOf(":/", StringComparison.Ordinal);
                string pkg = r.Ref.Substring(0, sep);
                string path = r.Ref.Substring(sep + 2);
                try { r.Hidden = VpbHideIndex.IsItemHidden(pkg, path); } catch { r.Hidden = false; }
                VpbLocalDatabase.ItemUsage u;
                if (usage.TryGetValue(keys[i], out u))
                {
                    r.UseCount = u.UseCount;
                    r.LastUsedTicks = u.LastUsedBinary;
                }
                if (metrics != null) r.DataPack = HubFields(pkg, metrics);
            }
        }

        private static JSONClass HubFields(string pkg, Dictionary<string, VpbLocalDatabase.DataPackPackageMetrics> metrics)
        {
            VpbLocalDatabase.DataPackPackageMetrics m;
            bool hasMetrics = metrics.TryGetValue(pkg, out m);
            VpbLocalDatabase.DataPackLookOverlay overlay;
            bool hasOverlay = false;
            try { hasOverlay = VpbLocalDatabase.TryGetDataPackLookOverlay(pkg, out overlay); }
            catch { overlay = new VpbLocalDatabase.DataPackLookOverlay(); }
            if (!hasMetrics && !hasOverlay) return null;
            var o = new JSONClass();
            if (hasMetrics)
            {
                o["rating"].AsFloat = m.RatingX100 / 100f;
                o["downloads"].AsInt = m.Downloads;
            }
            if (hasOverlay)
            {
                if (!string.IsNullOrEmpty(overlay.Subject)) o["subject"] = overlay.Subject;
                if (!string.IsNullOrEmpty(overlay.HubTypeCategory)) o["hubType"] = overlay.HubTypeCategory;
            }
            return o;
        }
    }
}
