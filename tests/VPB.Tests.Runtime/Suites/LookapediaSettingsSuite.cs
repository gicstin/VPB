using System;
using System.Collections;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "LookapediaSettings", Order = 140)]
    public static class LookapediaSettingsSuite
    {
        [VpbRuntimeTest]
        public static IEnumerator FloatsOnlySettingsObserveCatalogUpdates()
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
            if (panel == null) RuntimeAssert.Inconclusive("Open Settings in floats-only mode to check update status.");
            var revision = typeof(GalleryPanel).GetField("_floatDataPackStatusRevisionSeen", flags);
            var service = typeof(GalleryPanel).Assembly.GetType("VPB.VpbDataPackService");
            const BindingFlags shared = BindingFlags.Static | BindingFlags.NonPublic;
            service.GetMethod("BumpStatusRevision", shared).Invoke(null, null);
            int expected = (int)service.GetProperty("StatusRevision", shared).GetValue(null, null);
            for (int frame = 0; frame < 10 && (int)revision.GetValue(panel) < expected; frame++) yield return null;
            RuntimeAssert.True((int)revision.GetValue(panel) >= expected, "Floating Settings must refresh when the catalog update finishes.");
        }

        [VpbRuntimeTest]
        public static IEnumerator ExpandedLooksLikePinsItsControlsOutsideTheScrollingList()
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
                        RuntimeAssert.True(scroll.content != null && !strip.IsChildOf(scroll.content), "The actions must stay fixed while names scroll.");
                        RuntimeAssert.True(header.Find("LooksLikeSelectionMode") != null, "The header must offer the S/M button.");
                        RuntimeAssert.True(strip.GetChild(index + 1).name == "LookapediaUpdateAction" &&
                            strip.GetChild(index + 2).name == "LookapediaClearAction", "Both actions must sit directly below Looks like.");
                        Vector3 bottom = strip.TransformPoint(new Vector3(0f, strip.rect.yMin, 0f));
                        float listTop = scroll.viewport.rect.yMax;
                        RuntimeAssert.True(scroll.viewport.InverseTransformPoint(bottom).y >= listTop - 1f,
                            "Pinned controls must end above the first visible name, including in a short pane.");
                        Button bucket = header.GetChild(0).GetComponent<Button>();
                        bucket.onClick.Invoke();
                        yield return null;
                        try
                        {
                            RuntimeAssert.True(strip.Find("LookapediaUpdateAction") == null && strip.Find("LookapediaClearAction") == null,
                                "Collapsing the bucket must release both action rows.");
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
        public static void FilterSettingsOfferTheUpdateWithTheLookalikePack()
        {
            GalleryPanel panel = null;
            if (Gallery.singleton != null)
                foreach (var candidate in Gallery.singleton.Panels)
                    if (candidate != null && candidate.IsVisible) { panel = candidate; break; }
            if (panel == null) RuntimeAssert.Inconclusive("Open a VPB gallery to check its filter settings.");
            var lookup = typeof(GalleryPanel).GetMethod("GetInternalSettingDefinition", BindingFlags.Instance | BindingFlags.NonPublic);
            object pack = lookup.Invoke(panel, new object[] { "datapacks.lookapedia" });
            object update = lookup.Invoke(panel, new object[] { "datapacks.lookapediaUpdate" });
            RuntimeAssert.True(pack != null && update != null, "The gallery needs both Look-A-Pedia controls.");
            var type = update.GetType();
            var section = type.GetField("SubGroupKey");
            RuntimeAssert.True(Equals(section.GetValue(pack), section.GetValue(update)), "The update belongs beside the filter it updates.");
            var visible = (Func<bool>)type.GetField("RowVisible").GetValue(update);
            var enabled = (Func<bool>)type.GetField("GetBool").GetValue(pack);
            RuntimeAssert.True(visible() == enabled(), "Update visibility must follow the lookalike pack setting.");
            RuntimeAssert.True(type.GetField("OnAction").GetValue(update) != null, "The update control needs a manual fetch action.");
            object clear = lookup.Invoke(panel, new object[] { "datapacks.lookapediaClear" });
            RuntimeAssert.True(clear != null && Equals(section.GetValue(pack), section.GetValue(clear)),
                "Cache rebuild belongs in the data pack filter settings.");

            if (!enabled() || !((Func<bool>)type.GetField("ActionEnabled").GetValue(update))())
                RuntimeAssert.Inconclusive("Enable Look-A-Pedia and wait for any update to finish.");
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var galleryType = typeof(GalleryPanel);
            var menu = (GameObject)galleryType.GetField("globalSourceFilterMenuPanelGO", flags).GetValue(panel);
            if (menu == null) RuntimeAssert.Inconclusive("Open a gallery with the title-bar Filter menu.");
            foreach (bool rebuild in new[] { false, true })
            {
                galleryType.GetMethod("ShowGlobalSourceFilterDropdown", flags).Invoke(panel, null);
                var row = menu.transform.Find(rebuild ? "LookapediaClearAction" : "LookapediaUpdateAction");
                RuntimeAssert.True(row != null && row.gameObject.activeInHierarchy, "Filter menu action must be visible.");
                row.GetComponent<Button>().onClick.Invoke();
                var modal = (GameObject)galleryType.GetField("_confirmOverlayGO", flags).GetValue(panel);
                RuntimeAssert.True(modal != null && modal.activeInHierarchy, "The warning must appear before fetching.");
                string expected = (string)galleryType.GetMethod("LookapediaActionWarning", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { rebuild });
                RuntimeAssert.True(Equals(expected, galleryType.GetField("_confirmMessage", flags).GetValue(panel)),
                    "Each action needs its own time warning.");
                galleryType.GetMethod("ConfirmOverlayCancel", flags).Invoke(panel, null);
            }
        }
    }
}
