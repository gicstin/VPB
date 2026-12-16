using System;
using System.Collections;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "LooksLikeSettings", Order = 140)]
    public static class LooksLikeSettingsSuite
    {
        [VpbRuntimeTest]
        public static IEnumerator FloatsOnlySettingsObservePackStatus()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            GalleryPanel panel = null;
            if (Gallery.singleton != null)
                foreach (var candidate in Gallery.singleton.Panels)
                    if (candidate != null && (bool)typeof(GalleryPanel).GetField("_floatsOnly", flags).GetValue(candidate)
                        && (bool)typeof(GalleryPanel).GetMethod("IsSettingsPanelOpen", flags).Invoke(candidate, null))
                    {
                        panel = candidate;
                        break;
                    }
            if (panel == null) RuntimeAssert.Inconclusive("Open Settings in floats-only mode to check pack status.");
            var revision = typeof(GalleryPanel).GetField("_floatDataPackStatusRevisionSeen", flags);
            var service = typeof(GalleryPanel).Assembly.GetType("VPB.VpbDataPackService");
            const BindingFlags shared = BindingFlags.Static | BindingFlags.NonPublic;
            service.GetMethod("BumpStatusRevision", shared).Invoke(null, null);
            int expected = (int)service.GetProperty("StatusRevision", shared).GetValue(null, null);
            for (int frame = 0; frame < 10 && (int)revision.GetValue(panel) < expected; frame++) yield return null;
            RuntimeAssert.True((int)revision.GetValue(panel) >= expected, "Floating Settings must refresh when the pack status changes.");
        }

        [VpbRuntimeTest]
        public static IEnumerator ExpandedLooksLikePinsItsHeaderOutsideTheScrollingList()
        {
            if (Gallery.singleton != null)
                foreach (var panel in Gallery.singleton.Panels)
                {
                    if (panel == null || !panel.IsVisible) continue;
                    foreach (bool left in new[] { true, false })
                    {
                        var lookup = typeof(GalleryPanel).GetMethod("GetUserTagAvailScrollRect", BindingFlags.Instance | BindingFlags.NonPublic);
                        var scroll = (ScrollRect)lookup.Invoke(panel, new object[] { left });
                        if (scroll == null) continue;
                        var strip = (RectTransform)scroll.transform.Find(left ? "VPB_UserTagsAvailPinnedSticky_L" : "VPB_UserTagsAvailPinnedSticky_R");
                        if (strip == null || !strip.gameObject.activeInHierarchy) continue;
                        var header = strip.Find("LooksLikeHeader");
                        if (header == null) continue;
                        int index = header.GetSiblingIndex();
                        RuntimeAssert.True(scroll.content != null && !strip.IsChildOf(scroll.content), "The header must stay fixed while names scroll.");
                        RuntimeAssert.True(header.Find("LooksLikeSelectionMode") != null, "The header must offer the S/M button.");
                        Vector3 bottom = strip.TransformPoint(new Vector3(0f, strip.rect.yMin, 0f));
                        float listTop = scroll.viewport.rect.yMax;
                        RuntimeAssert.True(scroll.viewport.InverseTransformPoint(bottom).y >= listTop - 1f,
                            "Pinned rows must end above the first visible name, including in a short pane.");
                        Button bucket = header.GetChild(0).GetComponent<Button>();
                        bucket.onClick.Invoke();
                        yield return null;
                        try
                        {
                            RuntimeAssert.True(strip.Find("LooksLikeHeader") == null, "Collapsing the bucket must release the header controls.");
                        }
                        finally
                        {
                            strip.GetChild(index).GetComponent<Button>().onClick.Invoke();
                        }
                        yield break;
                    }
                }
            RuntimeAssert.Inconclusive("Open the Tags filter and expand Looks like.");
        }

        [VpbRuntimeTest]
        public static void FilterSettingsOfferOnlyTheShippedPack()
        {
            GalleryPanel panel = null;
            if (Gallery.singleton != null)
                foreach (var candidate in Gallery.singleton.Panels)
                    if (candidate != null && candidate.IsVisible) { panel = candidate; break; }
            if (panel == null) RuntimeAssert.Inconclusive("Open a VPB gallery to check its filter settings.");
            var lookup = typeof(GalleryPanel).GetMethod("GetInternalSettingDefinition", BindingFlags.Instance | BindingFlags.NonPublic);
            object pack = lookup.Invoke(panel, new object[] { "datapacks.looksLike" });
            object status = lookup.Invoke(panel, new object[] { "datapacks.looksLikeStatus" });
            RuntimeAssert.True(pack != null && status != null, "The gallery needs the Looks like toggle and its status row.");
            var type = status.GetType();
            var section = type.GetField("SubGroupKey");
            RuntimeAssert.True(Equals(section.GetValue(pack), section.GetValue(status)), "The status belongs beside the toggle it reports on.");
            var visible = (Func<bool>)type.GetField("RowVisible").GetValue(status);
            var enabled = (Func<bool>)type.GetField("GetBool").GetValue(pack);
            RuntimeAssert.True(visible() == enabled(), "Status visibility must follow the Looks like setting.");

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var galleryType = typeof(GalleryPanel);
            var menu = (GameObject)galleryType.GetField("globalSourceFilterMenuPanelGO", flags).GetValue(panel);
            if (menu == null) RuntimeAssert.Inconclusive("Open a gallery with the title-bar Filter menu.");
            galleryType.GetMethod("ShowGlobalSourceFilterDropdown", flags).Invoke(panel, null);
            foreach (Transform row in menu.transform)
                RuntimeAssert.True(!row.name.EndsWith("UpdateAction", StringComparison.Ordinal) && !row.name.EndsWith("ClearAction", StringComparison.Ordinal),
                    "The Filter menu must not offer a catalog download: " + row.name);
        }
    }
}
