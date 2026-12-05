using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "UserTagFilterRows", Order = 130)]
    public static class UserTagFilterRowsSuite
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;

        [VpbRuntimeTest]
        public static void UserTagFiltersAppearInTheirRespectiveSearchRows()
        {
            GalleryPanel panel = null;
            if (Gallery.singleton != null)
                foreach (GalleryPanel candidate in Gallery.singleton.Panels)
                    if (candidate != null && candidate.IsVisible &&
                        typeof(GalleryPanel).GetField("_titleSearchChipHostGO", Members).GetValue(candidate) != null)
                    {
                        panel = candidate;
                        break;
                    }
            if (panel == null) RuntimeAssert.Inconclusive("Open a gallery with a title search bar before checking filter rows.");

            var type = typeof(GalleryPanel);
            var includes = (HashSet<string>)type.GetField("activeUserTags", Members).GetValue(panel);
            var excludes = (HashSet<string>)type.GetField("excludedUserTags", Members).GetValue(panel);
            var modeField = type.GetField("_userTagAvailMode", Members);
            var mode = modeField.GetValue(panel);
            var render = type.GetMethod("RebuildTitleSearchChipUi", Members);
            const string include = "vpb runtime include sample";
            const string exclude = "vpb runtime exclude sample";
            bool addedInclude = includes.Add(include);
            bool addedExclude = excludes.Add(exclude);
            try
            {
                modeField.SetValue(panel, UserTagAvailMode.FilterByTags);
                if (!(bool)type.GetMethod("IsBrowseFilterChipContextActive", Members).Invoke(panel, null)
                    || (bool)type.GetField("isCollapsed", Members).GetValue(panel)
                    || (bool)type.GetField("settingsListViewActive", Members).GetValue(panel)
                    || (bool)type.GetField("cleanupModeActive", Members).GetValue(panel))
                    RuntimeAssert.Inconclusive("Open an expanded browsing gallery before checking user tag rows.");
                render.Invoke(panel, null);
                var includeRow = (RectTransform)type.GetField("_titleSearchChipInclContentRT", Members).GetValue(panel);
                var excludeRow = (RectTransform)type.GetField("_titleSearchChipExclContentRT", Members).GetValue(panel);
                RuntimeAssert.True(ContainsLabel(includeRow, "#" + include), "The Include row must show the selected user tag.");
                RuntimeAssert.True(ContainsLabel(excludeRow, "-#" + exclude), "The Exclude row must show the excluded user tag.");
            }
            finally
            {
                if (addedInclude) includes.Remove(include);
                if (addedExclude) excludes.Remove(exclude);
                modeField.SetValue(panel, mode);
                render.Invoke(panel, null);
            }
        }

        private static bool ContainsLabel(RectTransform row, string value)
        {
            foreach (Text label in row.GetComponentsInChildren<Text>())
                if (label.text == value) return true;
            return false;
        }
    }
}
