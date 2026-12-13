using System.Reflection;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "SceneTargetRefresh", Order = 111)]
    public static class SceneTargetRefreshSuite
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;

        [VpbRuntimeTest]
        public static void OpenOutlinerKeepsItsPendingRebuildUntilLoadingEnds()
        {
            VPBConfig config = VPBConfig.Instance;
            if (config == null || LogUtil.IsSceneLoading() || config.IsLoadingScene)
                RuntimeAssert.Inconclusive("Wait for the scene load to finish before testing deferred outliner refresh.");

            GalleryPanel panel = FindOpenOutliner();
            FieldInfo queued = typeof(GalleryPanel).GetField("_outlinerRebuildQueued", Members);
            FieldInfo model = typeof(GalleryPanel).GetField("_outlinerModel", Members);
            FieldInfo targetLoading = typeof(GalleryPanel).GetField("_outlinerTargetsSceneWasLoading", Members);
            MethodInfo tick = typeof(GalleryPanel).GetMethod("TickOutliner", Members);
            PropertyInfo loading = typeof(VPBConfig).GetProperty("IsLoadingScene");
            bool previousQueued = (bool)queued.GetValue(panel);
            bool previousTargetLoading = (bool)targetLoading.GetValue(panel);
            object previousModel = model.GetValue(panel);
            try
            {
                queued.SetValue(panel, true);
                targetLoading.SetValue(panel, true);
                loading.SetValue(config, true, null);
                tick.Invoke(panel, null);
                RuntimeAssert.False((bool)targetLoading.GetValue(panel),
                    "Deferring model rebuilds stopped the outliner observing native scene target transitions.");
                RuntimeAssert.True((bool)queued.GetValue(panel),
                    "The outliner consumed a rebuild while scene atoms were still loading.");
                RuntimeAssert.True(object.ReferenceEquals(previousModel, model.GetValue(panel)),
                    "The outliner rebuilt its model from an incomplete scene.");

                loading.SetValue(config, false, null);
                tick.Invoke(panel, null);
                RuntimeAssert.False((bool)queued.GetValue(panel),
                    "The outliner did not consume its pending rebuild after loading ended.");
                RuntimeAssert.False(object.ReferenceEquals(previousModel, model.GetValue(panel)),
                    "The outliner kept its stale model after loading ended.");
            }
            finally
            {
                loading.SetValue(config, false, null);
                queued.SetValue(panel, previousQueued);
                targetLoading.SetValue(panel, previousTargetLoading);
            }
        }

        private static GalleryPanel FindOpenOutliner()
        {
            if (Gallery.singleton != null)
                foreach (GalleryPanel panel in Gallery.singleton.Panels)
                    if (panel != null && panel.canvas != null
                        && (bool)typeof(GalleryPanel).GetMethod("IsSceneOutlinerOpen", Members).Invoke(panel, null))
                        return panel;

            RuntimeAssert.Inconclusive("Open the scene outliner before testing deferred refresh.");
            return null;
        }
    }
}
