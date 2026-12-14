using System.Collections.Generic;

namespace VPB
{
    public partial class GalleryPanel
    {
        /// <summary>The list purge VPB's own delete does after moving packages away (PerformDeleteMove).</summary>
        internal void McpAfterPackagesMoved(List<string> moved)
        {
            PurgeGalleryEntriesForMovedPackages(new HashSet<string>(moved, System.StringComparer.OrdinalIgnoreCase));
        }

        internal void McpAfterTagCategoryChange()
        {
            AfterTagCategoryChange();
        }

        /// <summary>
        /// The repaint VPB's own action does after the same write: the rating strip and a rating sort or
        /// filter (AfterItemRatingsMutated, NotifyCreatorRatingChanged), or the hide filter and the grid
        /// (as TboxHideSelectedPackages does).
        /// </summary>
        internal void McpAfterSignal(string kind, FileEntry entry)
        {
            if (kind == VpbMcpContentSignals.ItemRatingChanged)
            {
                AfterItemRatingsMutated(entry);
                if (recyclingGrid != null) recyclingGrid.Refresh();
            }
            else if (kind == VpbMcpContentSignals.CreatorRatingChanged)
            {
                NotifyCreatorRatingChanged();
                if (recyclingGrid != null) recyclingGrid.Refresh();
            }
            else if (kind == VpbMcpContentSignals.HiddenChanged)
            {
                // Unhiding needs the entries back, which only a rebuild of the list gives.
                RefreshFilesThenUpdateTabs(true);
                RemoveCurrentGalleryEntriesMatchingHideFilter();
                if (recyclingGrid != null) recyclingGrid.Refresh();
            }
        }

        internal void McpAfterTagsRemoved()
        {
            InvalidateTags();
            RefreshFilesThenUpdateTabs(true);
        }

        /// <summary>The panel's included tag filters among these names.</summary>
        internal List<string> McpActiveFiltersAmong(ICollection<string> names)
        {
            return Among(activeUserTags, names);
        }

        /// <summary>The panel's excluded tag filters among these names.</summary>
        internal List<string> McpExcludedFiltersAmong(ICollection<string> names)
        {
            return Among(excludedUserTags, names);
        }

        private static List<string> Among(IEnumerable<string> filters, ICollection<string> names)
        {
            var hit = new List<string>();
            if (filters == null) return hit;
            foreach (string f in filters)
                if (f != null && names.Contains(f)) hit.Add(f);
            return hit;
        }
    }
}
