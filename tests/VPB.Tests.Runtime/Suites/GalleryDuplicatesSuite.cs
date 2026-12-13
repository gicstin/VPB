using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "GalleryDuplicates", Order = 114)]
    public static class GalleryDuplicatesSuite
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;

        [VpbRuntimeTest]
        public static IEnumerator ToggleInOneGalleryUpdatesTheOther()
        {
            var panels = new List<GalleryPanel>();
            var menus = new List<GameObject>();
            if (Gallery.singleton != null)
                foreach (GalleryPanel panel in Gallery.singleton.Panels)
                {
                    if (panel == null || !panel.isActiveAndEnabled) continue;
                    var menu = typeof(GalleryPanel).GetField("globalSourceFilterMenuRoot", Members).GetValue(panel) as GameObject;
                    if (menu == null || !menu.transform.parent.gameObject.activeInHierarchy) continue;
                    panels.Add(panel);
                    menus.Add(menu);
                    if (panels.Count == 2) break;
                }
            if (panels.Count < 2) RuntimeAssert.Inconclusive("Open two gallery windows to verify the shared Duplicates control.");

            bool original = Settings.Instance.ShowGalleryDuplicates.Value;
            bool[] wasOpen = { menus[0].activeSelf, menus[1].activeSelf };
            try
            {
                for (int i = 0; i < panels.Count; i++)
                    typeof(GalleryPanel).GetMethod("ShowGlobalSourceFilterDropdown", Members).Invoke(panels[i], null);
                int next = original ? 0 : 1;
                Button toggle = FindSegment(menus[0], next);
                RuntimeAssert.NotNull(toggle, "The first gallery must offer the Duplicates control.");
                toggle.onClick.Invoke();
                yield return null;
                yield return null;
                RuntimeAssert.Equal(!original, Settings.Instance.ShowGalleryDuplicates.Value, "The global preference must follow the clicked segment.");
                Button selected = FindSegment(menus[1], next);
                RuntimeAssert.NotNull(selected, "The second gallery must offer the same visibility preference.");
                RuntimeAssert.Equal(GalleryUiColorTokens.AccentSelected, selected.GetComponent<Image>().color,
                    "The second open gallery must highlight the new preference.");
                if (!original)
                {
                    var displayed = typeof(GalleryPanel).GetProperty("DisplayedFiles", Members);
                    var filtered = typeof(GalleryPanel).GetField("currentFilteredFiles", Members);
                    RuntimeAssert.True(object.ReferenceEquals(filtered.GetValue(panels[1]), displayed.GetValue(panels[1], null)),
                        "Showing duplicates must restore the second gallery's full filtered results.");
                }
            }
            finally
            {
                Settings.Instance.ShowGalleryDuplicates.Value = original;
                for (int i = 0; i < panels.Count; i++)
                    if (!wasOpen[i]) typeof(GalleryPanel).GetMethod("HideGlobalSourceFilterDropdown", Members).Invoke(panels[i], null);
            }
        }

        private static Button FindSegment(GameObject menu, int index)
        {
            string label = VPBTranslation.T("gallery.filter.duplicates", "Duplicates");
            foreach (Text text in menu.GetComponentsInChildren<Text>(true))
            {
                if (text.text != label || text.transform.parent.name != "Label") continue;
                Transform segment = text.transform.parent.parent.Find("BrowseFilterSegments/Seg" + index);
                if (segment != null) return segment.GetComponent<Button>();
            }
            return null;
        }
    }
}
