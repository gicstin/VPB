using System.Collections.Generic;

namespace VPB
{
    public partial class GalleryPanel
    {
        internal void McpAfterTagCategoryChange()
        {
            AfterTagCategoryChange();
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
