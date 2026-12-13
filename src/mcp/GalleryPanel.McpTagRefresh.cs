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

        internal List<string> McpActiveFiltersAmong(ICollection<string> names)
        {
            var hit = new List<string>();
            foreach (string f in activeUserTags)
                if (f != null && names.Contains(f)) hit.Add(f);
            return hit;
        }
    }
}
