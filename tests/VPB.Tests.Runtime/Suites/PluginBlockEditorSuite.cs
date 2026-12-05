using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "PluginBlockEditor", Order = 113)]
    public static class PluginBlockEditorSuite
    {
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
