using System;
using System.Collections.Generic;
using System.Reflection;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "SceneLoadPreparation", Order = 116)]
    public static class SceneLoadPreparationSuite
    {
        const BindingFlags StaticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        [VpbRuntimeTest]
        public static void BusySceneReplacementDoesNotResetTheCurrentLoad()
        {
            CheckRejectedLoad(false);
        }

        [VpbRuntimeTest]
        public static void BusySceneMergeDoesNotResetTheCurrentLoad()
        {
            CheckRejectedLoad(true);
        }

        static void CheckRejectedLoad(bool merge)
        {
            SuperController sc = RequireIdleController();
            ImageLoadingMgr loader = ImageLoadingMgr.singleton;
            if (loader == null) RuntimeAssert.Inconclusive("The texture loader must be initialized before checking scene preparation.");
            FieldInfo loading = typeof(SuperController).GetField("_isLoading", InstanceMembers);
            FieldInfo generation = typeof(ImageLoadingMgr).GetField("loadGeneration", InstanceMembers);
            FieldInfo registryField = typeof(SuperControllerHook).GetField("simTextureRegistry", StaticMembers);
            var registry = (HashSet<string>)registryField.GetValue(null);
            var savedRegistry = new HashSet<string>(registry);
            int savedGeneration = (int)generation.GetValue(loader);
            string savedName = LogUtil.GetSceneLoadName();
            string savedCurrentName = VamHookPlugin.CurrentSceneSaveName;
            string savedCurrentUid = VamHookPlugin.CurrentScenePackageUid;
            const string marker = "Custom/VPBTest/current-map.png";
            try
            {
                SuperControllerHook.RegisterSimTexture(marker);
                loading.SetValue(sc, true);
                if (merge) sc.LoadMerge("Saves/scene/VPBTest-rejected-merge.json");
                else sc.Load("Saves/scene/VPBTest-rejected-replacement.json");

                RuntimeAssert.Equal(savedGeneration, generation.GetValue(loader),
                    "A scene request rejected by VaM canceled the current scene's pending texture work.");
                RuntimeAssert.True(SuperControllerHook.IsSimulationTexturePath(marker),
                    "A rejected scene request cleared the current scene's SIM texture registry.");
                RuntimeAssert.Equal(savedName, LogUtil.GetSceneLoadName(), "A rejected scene request replaced the current loading timer identity.");
                RuntimeAssert.Equal(savedCurrentName, VamHookPlugin.CurrentSceneSaveName, "A rejected scene request changed the current scene path.");
                RuntimeAssert.Equal(savedCurrentUid, VamHookPlugin.CurrentScenePackageUid, "A rejected scene request changed the current scene package.");
                RuntimeAssert.False(LogUtil.IsSceneLoadActive(), "A rejected scene request started a new VPB load window.");
            }
            finally
            {
                loading.SetValue(sc, false);
                registry.Clear();
                foreach (string path in savedRegistry) registry.Add(path);
                VamHookPlugin.CurrentSceneSaveName = savedCurrentName;
                VamHookPlugin.CurrentScenePackageUid = savedCurrentUid;
                if (LogUtil.IsSceneLoadActive()) LogUtil.EndSceneLoadTotal("TestCleanup.RejectedLoad");
            }
        }

        [VpbRuntimeTest]
        public static void RejectedPostfixKeepsTheExistingInternalLoadAfterNativeFlagClears()
        {
            SuperController sc = RequireIdleController();
            FieldInfo internalActive = typeof(LogUtil).GetField("sceneLoadInternalActive", StaticMembers);
            MethodInfo postfix = typeof(SuperControllerHook).GetMethod("PostLoadInternal", StaticMembers);
            try
            {
                internalActive.SetValue(null, true);
                object[] args = postfix.GetParameters().Length == 5
                    ? new object[] { sc, "Saves/scene/VPBTest-rejected.json", false, false, false }
                    : new object[] { sc, "Saves/scene/VPBTest-rejected.json", false, false };
                postfix.Invoke(null, args);
                RuntimeAssert.True(LogUtil.IsSceneLoadInternalActive(),
                    "The rejected request's postfix completed another load after the native flag changed.");
            }
            finally
            {
                internalActive.SetValue(null, false);
            }
        }

        [VpbRuntimeTest]
        public static void NativeLoadingQueryTracksCurrentControllerAndMissingSingleton()
        {
            SuperController sc = RequireIdleController();
            FieldInfo loading = typeof(SuperController).GetField("_isLoading", InstanceMembers);
            FieldInfo singleton = typeof(SuperController).GetField("_singleton", StaticMembers);
            try
            {
                RuntimeAssert.True(LogUtil.TryGetSuperControllerLoading() == false, "An idle native controller must report not loading.");
                loading.SetValue(sc, true);
                RuntimeAssert.True(LogUtil.TryGetSuperControllerLoading() == true, "The native loading flag must be observed without a stale cached result.");
                singleton.SetValue(null, null);
                RuntimeAssert.Null(LogUtil.TryGetSuperControllerLoading(), "A missing native controller must remain distinguishable from an idle controller.");
                singleton.SetValue(null, sc);
                loading.SetValue(sc, false);
                RuntimeAssert.True(LogUtil.TryGetSuperControllerLoading() == false, "Restoring the controller must resume native loading-state queries.");
            }
            finally
            {
                singleton.SetValue(null, sc);
                loading.SetValue(sc, false);
            }
        }

        static SuperController RequireIdleController()
        {
            SuperController sc = SuperController.singleton;
            if (sc == null || sc.isLoading || LogUtil.IsSceneLoadActive() || LogUtil.IsSceneLoadInternalActive())
                RuntimeAssert.Inconclusive("Wait for scene loading to finish before checking rejected scene requests.");
            return sc;
        }
    }
}
