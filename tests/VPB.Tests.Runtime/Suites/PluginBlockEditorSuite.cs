using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "PluginBlockEditor", Order = 113)]
    public static class PluginBlockEditorSuite
    {
        [VpbRuntimeTest]
        public static void FloatingPluginRowOpensPackageActions()
        {
            CheckPluginPackageGesture(false);
        }

        [VpbRuntimeTest]
        public static void VrStationaryHoldSurvivesImmediateBeginDrag()
        {
            if (!VPB.src.util.XrUtils.IsVrActive()) RuntimeAssert.Inconclusive("Run in VR to check the stationary trigger hold.");
            CheckPluginPackageGesture(true);
        }

        private static void CheckPluginPackageGesture(bool hold)
        {
            if (Gallery.singleton != null)
                foreach (GalleryPanel panel in Gallery.singleton.Panels)
                {
                    if (panel == null) continue;
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    var root = (GameObject)typeof(GalleryPanel).GetField("_pluginsFloatRoot", flags).GetValue(panel);
                    if (root == null || !root.activeInHierarchy) continue;
                    foreach (var drag in root.GetComponentsInChildren<UIDraggableItem>())
                    {
                        if (drag.FileEntry == null || !(drag.FileEntry is VarFileEntry)) continue;
                        var input = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current);
                        input.button = hold ? UnityEngine.EventSystems.PointerEventData.InputButton.Left : UnityEngine.EventSystems.PointerEventData.InputButton.Right;
                        input.pointerCurrentRaycast = new UnityEngine.EventSystems.RaycastResult {
                            gameObject = drag.gameObject, worldPosition = drag.transform.position
                        };
                        try
                        {
                            drag.OnPointerDown(input);
                            if (hold)
                            {
                                drag.OnBeginDrag(input);
                                drag.OnDrag(input);
                                typeof(UIDraggableItem).GetField("_pointerDownTime", flags).SetValue(drag, Time.unscaledTime - 1f);
                                typeof(UIDraggableItem).GetMethod("Update", flags).Invoke(drag, null);
                            }
                            var menu = (GameObject)typeof(GalleryPanel).GetField("_pluginsPackageMenu", flags).GetValue(panel);
                            RuntimeAssert.NotNull(menu, "The package gesture must open actions on the pressed plugin.");
                            RuntimeAssert.Equal(3, menu.transform.Find("PackageActions").GetComponentsInChildren<Button>().Length,
                                "The plugin menu must offer AutoLoad, persistent whitelist and session whitelist.");
                        }
                        finally
                        {
                            drag.OnPointerUp(input);
                            typeof(GalleryPanel).GetMethod("ClosePluginsPackageMenu", flags).Invoke(panel, null);
                        }
                        return;
                    }
                }
            RuntimeAssert.Inconclusive("Open the floating Plugins window with a visible packaged script.");
        }

        [VpbRuntimeTest]
        public static void PackageShortcutsOnlyEditTheDraft()
        {
            if (Gallery.singleton != null)
                foreach (GalleryPanel panel in Gallery.singleton.Panels)
                {
                    if (panel == null || panel.canvas == null) continue;
                    FieldInfo stored = typeof(VPBConfig).GetField("PluginLoadBlockRules");
                    string original = (string)stored.GetValue(VPBConfig.Instance);
                    GameObject parent = new GameObject("TestPluginRules", typeof(RectTransform));
                    try
                    {
                        var host = (RectTransform)parent.transform;
                        host.SetParent(panel.canvas.transform, false);
                        host.sizeDelta = new Vector2(640, 440);
                        typeof(GalleryPanel).GetMethod("OpenPluginBlockEditor", BindingFlags.Instance | BindingFlags.NonPublic)
                            .Invoke(panel, new object[] { host, "Sample.Plugin.3" });
                        Transform window = host.Find("PluginBlockEditor/Panel");
                        RuntimeAssert.NotNull(window, "Plugin rules did not open under the selected window.");
                        InputField input = window.Find("Rules").GetComponent<InputField>();
                        RoundedRect backdrop = input.GetComponent<RoundedRect>();
                        RuntimeAssert.True(backdrop.excludeFromGlobalRadiusSync && backdrop.cornerRadiusFraction == 0f && backdrop.cornerRadius == 0f,
                            "The rule editor backdrop must stay rectangular when the gallery corner radius changes.");
                        UIHoverBorder hover = input.GetComponent<UIHoverBorder>();
                        hover.OnPointerEnter(null);
                        RoundedRectOutline rim = input.GetComponentInChildren<RoundedRectOutline>();
                        RuntimeAssert.True(rim != null && rim.cornerRadiusFraction == 0f && rim.excludeFromGlobalRadiusSync,
                            "Hovering over plugin rules must show a rectangular outline.");
                        hover.OnPointerExit(null);
                        input.text = "";
                        Button[] shortcuts = window.Find("PackageRules").GetComponentsInChildren<Button>();
                        shortcuts[0].onClick.Invoke();
                        shortcuts[1].onClick.Invoke();
                        shortcuts[1].onClick.Invoke();
                        RuntimeAssert.Equal("package Sample.Plugin\nversion Sample.Plugin.3", input.text,
                            "Package shortcuts must add the selected package and version once.");
                        input.text += "\nContains";
                        window.Find("Actions").GetChild(1).GetComponent<Button>().onClick.Invoke();
                        RuntimeAssert.True(window.Find("Error").gameObject.activeSelf, "An invalid rule needs a visible correction.");
                        window.Find("Actions").GetChild(0).GetComponent<Button>().onClick.Invoke();
                        RuntimeAssert.Equal(original, stored.GetValue(VPBConfig.Instance), "Cancelling the rule editor changed stored plugin rules.");
                    }
                    finally { Object.Destroy(parent); }
                    return;
                }
            RuntimeAssert.Inconclusive("Open a gallery panel before checking the plugin rule editor.");
        }
    }
}
