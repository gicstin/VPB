using UnityEngine;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "QuickFilterKeyboard", Order = 112)]
    public static class QuickFilterKeyboardSuite
    {
        [VpbRuntimeTest]
        public static void SceneNavigationDoesNotReusePresetSelection()
        {
            var window = new GameObject("PresetKeyboardWindow");
            var row = new GameObject("PresetKeyboardRow");
            var sceneTarget = new GameObject("SceneKeyboardTarget");
            row.transform.SetParent(window.transform, false);
            try
            {
                RuntimeAssert.False(QuickFiltersUI.OwnsKeyboardInput(window, row, sceneTarget, true),
                    "Moving over the scene must not randomize a previously selected filter preset.");
                RuntimeAssert.False(QuickFiltersUI.OwnsKeyboardInput(window, row, null, true),
                    "An empty scene pointer must not reuse stale preset selection for D.");
                RuntimeAssert.True(QuickFiltersUI.OwnsKeyboardInput(window, sceneTarget, row, true),
                    "Preset shortcuts must remain available while pointing at the preset window.");
                RuntimeAssert.True(QuickFiltersUI.OwnsKeyboardInput(window, row, null, false),
                    "Keyboard focus inside presets must still work when no pointer is available.");
            }
            finally
            {
                Object.Destroy(window);
                Object.Destroy(sceneTarget);
            }
        }

        [VpbRuntimeTest]
        public static void OnlyThePointedPresetWindowHandlesShortcuts()
        {
            var first = new GameObject("FirstPresetKeyboardWindow");
            var second = new GameObject("SecondPresetKeyboardWindow");
            try
            {
                RuntimeAssert.False(QuickFiltersUI.OwnsKeyboardInput(first, first, second, true),
                    "The previous preset window must not apply another item when a different window owns the pointer.");
                RuntimeAssert.True(QuickFiltersUI.OwnsKeyboardInput(second, first, second, true),
                    "The pointed preset window must handle its own shortcut.");
            }
            finally
            {
                Object.Destroy(first);
                Object.Destroy(second);
            }
        }

        [VpbRuntimeTest]
        public static void HiddenPresetWindowsCannotOwnKeyboardInput()
        {
            var parent = new GameObject("HiddenPresetKeyboardParent");
            var window = new GameObject("HiddenPresetKeyboardWindow");
            window.transform.SetParent(parent.transform, false);
            try
            {
                parent.SetActive(false);
                RuntimeAssert.False(QuickFiltersUI.OwnsKeyboardInput(window, window, window, true),
                    "A hidden gallery must not apply filter presets from stale pointer data.");
                RuntimeAssert.False(QuickFiltersUI.OwnsKeyboardInput(window, window, null, false),
                    "A hidden preset window must not retain keyboard ownership.");
            }
            finally { Object.Destroy(parent); }
        }
    }
}
