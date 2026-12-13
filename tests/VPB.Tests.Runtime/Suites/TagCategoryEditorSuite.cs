using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "TagCategoryEditor", Order = 112)]
    public static class TagCategoryEditorSuite
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;

        [VpbRuntimeTest]
        public static void EmptySelectionOpensManageAndNewCategoryOnEditor()
        {
            if (Gallery.singleton != null)
                foreach (GalleryPanel panel in Gallery.singleton.Panels)
                {
                    if (panel == null) continue;
                    var host = (GameObject)typeof(GalleryPanel).GetField("_detailStripTagMenuPanelGO", Members).GetValue(panel);
                    var selection = (HashSet<string>)typeof(GalleryPanel).GetField("_userTagEditorRowSelection", Members).GetValue(panel);
                    if (host == null || !host.activeInHierarchy || selection == null || selection.Count != 0) continue;
                    if (host.transform.Find("VPB_TagCategoryModal") != null || host.transform.Find("TextInputOverlay") != null) continue;
                    typeof(GalleryPanel).GetMethod("UserTagEditorOpenCategoryDialog", Members).Invoke(panel, null);
                    Transform modal = host.transform.Find("VPB_TagCategoryModal");
                    try
                    {
                        RuntimeAssert.NotNull(modal, "Opening categories with no selected tags did not open the editor dialog.");
                        typeof(GalleryPanel).GetMethod("OpenNewTagCategoryDialog", Members).Invoke(panel, new object[] { false });
                        Transform prompt = host.transform.Find("TextInputOverlay");
                        RuntimeAssert.NotNull(prompt, "New Category opened outside the editor.");
                        RuntimeAssert.NotNull(prompt.GetComponentInChildren<InputField>(), "New Category has no editable name field.");
                    }
                    finally
                    {
                        typeof(GalleryPanel).GetMethod("CloseTagCategoryEditorModal", Members).Invoke(panel, null);
                        Transform prompt = host.transform.Find("TextInputOverlay");
                        if (prompt != null) Object.Destroy(prompt.gameObject);
                    }
                    return;
                }
            RuntimeAssert.Inconclusive("Open the tag editor with no selected tags and close its dialogs.");
        }
    }
}
