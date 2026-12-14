using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using SimpleJSON;

namespace VPB
{
    internal static class VpbMcpTagStore
    {
        internal const char KeySeparator = (char)31;

        internal static Func<List<string>> CategoryNamesSource = GalleryCategoryNames;

        private static List<string> GalleryCategoryNames()
        {
            VamHookPlugin hook = VamHookPlugin.singleton;
            if (hook == null) throw new InvalidOperationException("VPB's gallery is not initialised");
            List<Gallery.Category> list = hook.GalleryCategoryList;
            if (list == null)
            {
                hook.EnsureGalleryCategories();
                list = hook.GalleryCategoryList;
            }
            if (list == null) throw new InvalidOperationException("VPB has no gallery category list");
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Gallery.Category cat in list)
            {
                string name = cat.name;
                if (string.IsNullOrEmpty(name) || !seen.Add(name)) continue;
                if (VpbLocalDatabase.IsGalleryAllVarPseudoCategory(name)) continue;
                names.Add(name);
            }
            return names;
        }

        internal static List<string> Categories()
        {
            return CategoryNamesSource();
        }

        /// <summary>Every tag name VPB has; replaced by the headless tests to fail a read.</summary>
        internal static Func<List<string>> VocabularySource = ReadVocabulary;

        private static List<string> ReadVocabulary()
        {
            var names = new List<string>();
            if (!VpbLocalDatabase.TryReadAllGalleryUserTagNames(names))
                throw new InvalidOperationException("VPB could not read its tag vocabulary");
            return names;
        }

        internal static List<string> Vocabulary()
        {
            return VocabularySource();
        }

        internal static Dictionary<string, HashSet<string>> LoadCategory(string category)
        {
            var rows = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            if (!VpbLocalDatabase.TryLoadGalleryUserTagsForCategory(category, rows))
                throw new InvalidOperationException("VPB could not load the tags of category " + category);
            return rows;
        }

        /// <summary>One item's tags in one tab; replaced by the headless tests to fail a read.</summary>
        internal static Func<string, string, string, HashSet<string>> RowTagsSource = ReadRowTags;

        private static HashSet<string> ReadRowTags(string category, string pkg, string path)
        {
            var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!VpbLocalDatabase.TryGetGalleryUserTagsForRow(category, pkg, path, tags))
                throw new InvalidOperationException("VPB could not read the item's tags");
            return tags;
        }

        internal static HashSet<string> TagsForRow(string category, string pkg, string path)
        {
            return RowTagsSource(category, pkg, path);
        }

        internal static bool Assign(string category, string pkg, string path, List<string> tags, out int inserted)
        {
            return VpbLocalDatabase.TryAssignGalleryUserTagsToRow(category, pkg, path, tags, out inserted);
        }

        internal static bool Remove(string category, string pkg, string path, List<string> tags, out int deleted)
        {
            return VpbLocalDatabase.TryRemoveGalleryUserTagsFromRow(category, pkg, path, tags, out deleted);
        }

        internal static List<VpbLocalDatabase.GalleryUserTagCategoryInfo> ListCategories()
        {
            var rows = new List<VpbLocalDatabase.GalleryUserTagCategoryInfo>();
            if (!VpbLocalDatabase.TryListGalleryUserTagCategories(rows))
                throw new InvalidOperationException("VPB could not list its tag categories");
            return rows;
        }

        internal static Dictionary<string, long> Assignments()
        {
            var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (!VpbLocalDatabase.TryReadGalleryUserTagCategoryAssignments(map))
                throw new InvalidOperationException("VPB could not read its tag-category assignments");
            return map;
        }

        internal static List<string[]> AllLinks()
        {
            var rows = new List<VpbLocalDatabase.GalleryUserTagAssignmentRow>();
            if (!VpbLocalDatabase.TryReadAllGalleryUserTagAssignments(rows))
                throw new InvalidOperationException("VPB could not read its tag assignments");
            var links = new List<string[]>();
            foreach (VpbLocalDatabase.GalleryUserTagAssignmentRow r in rows)
                links.Add(new[] { r.TagName ?? "", r.Category ?? "", r.PkgUid ?? "", r.InternalPath ?? "" });
            return links;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<GalleryPanel> OpenPanels()
        {
            Gallery gallery = Gallery.singleton;
            var open = new List<GalleryPanel>();
            if (gallery == null) return open;
            foreach (GalleryPanel p in gallery.Panels) if (p != null) open.Add(p);
            return open;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool PanelIsActive(GalleryPanel p)
        {
            return p != null && p.isActiveAndEnabled;
        }

        /// <summary>One open panel still filtering on gone tags (included or excluded); null when it is not.</summary>
        internal static JSONClass StaleRow(int panel, List<string> included, List<string> excluded)
        {
            if (included.Count == 0 && excluded.Count == 0) return null;
            var row = new JSONClass();
            row["panel"].AsInt = panel;
            included.Sort(StringComparer.OrdinalIgnoreCase);
            excluded.Sort(StringComparer.OrdinalIgnoreCase);
            var tagList = new JSONArray();
            foreach (string t in included) tagList.Add(t);
            row["tags"] = tagList;
            var excludedList = new JSONArray();
            foreach (string t in excluded) excludedList.Add(t);
            row["excludedTags"] = excludedList;
            return row;
        }

        internal static JSONClass RefreshGallery(ICollection<string> gone)
        {
            return RefreshGallery(gone, null);
        }

        /// <summary>As above; <paramref name="after"/> also runs on each open panel (a write's own repaint).</summary>
        internal static JSONClass RefreshGallery(ICollection<string> gone, Action<GalleryPanel> after)
        {
            var r = new JSONClass();
            int refreshed = 0, failed = 0, skippedInactive = 0;
            string why = null;
            var stale = new JSONArray();
            var goneSet = gone != null ? new HashSet<string>(gone, StringComparer.OrdinalIgnoreCase) : null;
            try
            {
                List<GalleryPanel> panels = ReferenceEquals(Gallery.singleton, null) ? null : OpenPanels();
                if (panels != null)
                {
                    int index = -1;
                    foreach (GalleryPanel p in panels)
                    {
                        index++;
                        bool tagRefresh = goneSet != null && PanelIsActive(p);
                        if (goneSet != null && !tagRefresh) skippedInactive++;
                        try
                        {
                            if (tagRefresh) p.McpAfterTagsRemoved();
                            p.McpAfterTagCategoryChange();
                            if (after != null) after(p);
                            refreshed++;
                        }
                        catch (Exception) { failed++; }
                        if (goneSet == null) continue;
                        JSONClass row = StaleRow(index, p.McpActiveFiltersAmong(goneSet), p.McpExcludedFiltersAmong(goneSet));
                        if (row != null) stale.Add(row);
                    }
                }
            }
            catch (Exception e) { why = "the gallery refresh failed: " + e.Message; }
            r["refreshedPanels"].AsInt = refreshed;
            r["failedPanels"].AsInt = failed;
            if (why != null) r["why"] = why;
            if (goneSet != null)
            {
                r["skippedInactivePanels"].AsInt = skippedInactive;
                r["staleFilters"] = stale;
                if (stale.Count > 0)
                    r["staleMeans"] = "these open gallery panels still filter on a tag that no longer exists "
                        + "(tags: shown only with it; excludedTags: hidden with it); clear it in that panel's tag filter";
            }
            return r;
        }
    }
}
