using System;
using System.Collections;
using System.Collections.Generic;
using SimpleJSON;
using UnityEngine;
using UnityEngine.EventSystems;
using VPB.src.util;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "VamIntegration", Order = 20)]
    public static class VamIntegrationSuite
    {
        [VpbRuntimeTest]
        public static void MissingPackagePromptDistinguishesLaunchDownloadAndCancel()
        {
            GalleryPanel host = null;
            if (Gallery.singleton != null && !VpbHubDependencyFetcher.Busy)
                foreach (GalleryPanel panel in Gallery.singleton.Panels)
                    if (panel != null && panel.CanHostHubFetchModal && !panel.IsHubFetchConfirmOpen)
                    {
                        host = panel;
                        break;
                    }
            if (host == null) RuntimeAssert.Inconclusive("Open a gallery panel with no pending Hub download.");
            if (Gallery.IsSuppressed() || LogUtil.IsSceneClickActive() || !VpbHubDependencyFetcher.AutoFetchEnabled)
                RuntimeAssert.Inconclusive("Wait for scene loading to finish and enable fetching missing packages.");
            var plan = new VpbHubDependencyFetcher.FetchPlan();
            plan.Names.Add("Creator.Example.1");
            plan.Sizes.Add(1024);
            plan.TotalBytes = 1024;
            var cancel = VPBTranslation.T("gallery.hubfetch.confirm.cancel", "Cancel");
            var launch = VPBTranslation.T("gallery.hubfetch.confirm.launch_anyway", "Launch anyway");
            var download = VPBTranslation.T("gallery.hubfetch.confirm.download_short", "Download");
            var close = VPBTranslation.T("gallery.side.close", "Close");
            try
            {
                var answer = ClickSceneHubChoice(host, plan, cancel, cancel, launch, download);
                RuntimeAssert.True(answer == VpbHubDependencyFetcher.ConfirmChoice.Cancel,
                    "Cancel must decline the pending launch.");
                CheckDeclinedScenePreparation(answer == VpbHubDependencyFetcher.ConfirmChoice.Cancel);
                RuntimeAssert.True(ClickSceneHubChoice(host, plan, launch, cancel, launch, download)
                    == VpbHubDependencyFetcher.ConfirmChoice.LaunchAnyway, "Launch anyway must skip the download.");
                RuntimeAssert.True(ClickSceneHubChoice(host, plan, download, cancel, launch, download)
                    == VpbHubDependencyFetcher.ConfirmChoice.Download, "Download must fetch missing packages.");
                bool? standalone = null;
                host.RequestHubFetchConfirm(plan, ok => standalone = ok);
                var singleDownload = VPBTranslation.T("gallery.hubfetch.confirm.download_one", "Download 1 package");
                ClickHubButton(host, singleDownload, cancel, singleDownload);
                RuntimeAssert.True(standalone == true, "Standalone Download must fetch the package.");

                plan.Names.Clear();
                plan.Sizes.Clear();
                plan.NotOnHub.Add("Creator.Example.1");
                RuntimeAssert.True(ClickSceneHubChoice(host, plan, launch, cancel, launch)
                    == VpbHubDependencyFetcher.ConfirmChoice.LaunchAnyway, "Unavailable packages must still allow launch.");
                host.RequestHubFetchConfirm(plan, ok => standalone = ok);
                ClickHubButton(host, close, close);
                RuntimeAssert.True(standalone == false, "Standalone Close must exit the unavailable list.");
            }
            finally
            {
                if (host.IsHubFetchConfirmOpen)
                    typeof(GalleryPanel).GetMethod("HideHubFetchConfirmModal",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(host, null);
            }
        }

        private static VpbHubDependencyFetcher.ConfirmChoice? ClickSceneHubChoice(GalleryPanel host,
            VpbHubDependencyFetcher.FetchPlan plan, string click, params string[] labels)
        {
            VpbHubDependencyFetcher.ConfirmChoice? answer = null;
            host.RequestSceneHubFetchConfirm(plan, value => answer = value);
            ClickHubButton(host, click, labels);
            return answer;
        }

        private static void ClickHubButton(GalleryPanel host, string click, params string[] labels)
        {
            GameObject modal = (GameObject)typeof(GalleryPanel).GetField("_hubFetchModalRoot",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(host);
            var shown = new HashSet<string>();
            UnityEngine.UI.Button selected = null;
            foreach (var button in modal.GetComponentsInChildren<UnityEngine.UI.Button>())
            {
                if (button.transform.parent.name != "Buttons") continue;
                var label = button.GetComponentInChildren<UnityEngine.UI.Text>();
                if (label == null) continue;
                shown.Add(label.text);
                if (label.text == click) selected = button;
            }
            RuntimeAssert.True(shown.SetEquals(labels), "Prompt choices must match the pending action and Hub availability.");
            RuntimeAssert.NotNull(selected, "The requested Hub prompt button is missing.");
            selected.onClick.Invoke();
            RuntimeAssert.False(host.IsHubFetchConfirmOpen, "Choosing an action must close the Hub prompt.");
        }

        private static void CheckDeclinedScenePreparation(bool declined)
        {
            const string path = "Saves/scene/VPB-test-cancel.json";
            var flags = System.Reflection.BindingFlags.NonPublic;
            Type stateType = typeof(UI).GetNestedType("SceneLoadPrepOutcome", flags);
            object state = Activator.CreateInstance(stateType, true);
            var prepare = typeof(UI).GetMethod("PrepareSceneEntryCoroutine", flags | System.Reflection.BindingFlags.Static);
            IEnumerator routine = (IEnumerator)prepare.Invoke(null, new object[] {
                null, null, path, true, RefreshScope.InstallOnly, "test", "test", state });
            LogUtil.BeginSceneClick(path);
            try
            {
                RuntimeAssert.True(routine.MoveNext(), "Preparation should begin before asking about dependencies.");
                RuntimeAssert.True(routine.MoveNext(), "Preparation should check installed dependencies.");
                IEnumerator ensureInstalled = (IEnumerator)routine.Current;
                while (ensureInstalled.MoveNext()) { }
                RuntimeAssert.True(routine.MoveNext(), "Preparation must inspect the dependency result.");
                stateType.GetField("EnsureResult").SetValue(state, new SceneLoadingUtils.EnsureInstalledResult {
                    MissingCount = 1, MissingKeys = new List<string> { "Creator.Example.1" } });
                RuntimeAssert.True(routine.MoveNext() && routine.Current is IEnumerator,
                    "A missing dependency must yield the Hub request before launch.");
                stateType.GetField("Cancelled").SetValue(state, declined);
                RuntimeAssert.False(routine.MoveNext(), "Declining the Hub request must immediately stop preparation.");
                RuntimeAssert.False((bool)stateType.GetField("Success").GetValue(state),
                    "Both launch callers require unsuccessful preparation to keep the current scene.");
                RuntimeAssert.True(stateType.GetField("NormalizedPath").GetValue(state) == null,
                    "No scene should be prepared for the loader after cancelling.");
                RuntimeAssert.False(Gallery.IsSuppressed() || LogUtil.IsSceneClickActive(),
                    "The next scene selection must have refresh and timing available.");
            }
            finally
            {
                Gallery.SuppressAutoRefresh(false);
                LogUtil.CancelSceneClick(path);
                ((IDisposable)routine).Dispose();
            }
        }

        [VpbRuntimeTest]
        public static void SuperControllerIsAvailable()
        {
            RuntimeAssert.NotNull(SuperController.singleton,
                "SuperController.singleton is null after the settle wait. Every later test in this suite " +
                "depends on VaM being up, so raise the settle time rather than trusting the results.");
        }

        [VpbRuntimeTest]
        public static void UnprefixedCustomPathsAreQualifiedAgainstTheOwningPackage()
        {
            string ownerUid = FindAnyInstalledPackageUid();
            if (ownerUid == null)
                RuntimeAssert.Inconclusive(
                    "no VAR package is installed in this VaM, so there is no owning package to qualify " +
                    "an unprefixed Custom/ path against. Install any .var and re-arm.");

            JSONClass preset = JSON.Parse(
                "{ \"storables\" : [ { \"id\" : \"geometry\", \"clothing\" : [ " +
                "{ \"id\" : \"Custom/Clothing/Female/nothing/nothing.vam\" } ] } ] }").AsObject;

            RuntimeAssert.DoesNotThrow(
                () => VarPresetPathFixups.Apply(preset, ownerUid + ":/Custom/Atom/Person/Appearance/look.vap"),
                "VarPresetPathFixups.Apply threw on the unprefixed-Custom-path branch. This is the branch the " +
                "headless suite cannot reach, because it routes through VaM's package-aware path resolution.");

            string id = preset["storables"].AsArray[0].AsObject["clothing"].AsArray[0].AsObject["id"].Value;
            RuntimeAssert.False(string.IsNullOrEmpty(id),
                "The clothing reference was blanked out rather than left alone or qualified.");
        }

        [VpbRuntimeTest]
        public static void PackageAwarePathsResolveThroughTheFileManager()
        {
            string uid = FindAnyInstalledPackageUid();
            if (uid == null)
                RuntimeAssert.Inconclusive(
                    "no VAR package is installed in this VaM, so no package-aware path exists to resolve. " +
                    "Install any .var and re-arm.");

            string metaPath = uid + ":/meta.json";
            RuntimeAssert.True(MVR.FileManagement.FileManager.FileExists(metaPath),
                "FileManager.FileExists says " + metaPath + " is missing, but the package is registered. " +
                "VPB hooks this method; a hook that stops resolving package-internal paths makes the whole " +
                "gallery look empty.");
        }

        [VpbRuntimeTest]
        public static void ARealGameObjectAndRectTransformCanBeBuiltAndTornDown()
        {
            GameObject go = null;
            try
            {
                go = new GameObject("VpbRuntimeTestProbe", typeof(RectTransform));
                var rect = go.GetComponent<RectTransform>();

                RuntimeAssert.NotNull(rect, "RectTransform was not attached.");

                rect.sizeDelta = new Vector2(320f, 240f);
                RuntimeAssert.Approximately(320f, rect.sizeDelta.x, 0.001f, "sizeDelta.x did not stick.");
                RuntimeAssert.Approximately(240f, rect.sizeDelta.y, 0.001f, "sizeDelta.y did not stick.");
            }
            finally
            {
                if (go != null) UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [VpbRuntimeTest]
        public static void ContextMenuBackdropRoutesRightClickWithoutDismissing()
        {
            GameObject go = null;
            try
            {
                go = new GameObject("VpbRuntimeContextMenuBackdrop");
                UIAlternateClickBackdrop backdrop = go.AddComponent<UIAlternateClickBackdrop>();
                bool leftClicked = false;
                bool rightClicked = false;
                backdrop.OnLeftClick = () => leftClicked = true;
                backdrop.OnRightClick = data => rightClicked = data != null;

                PointerEventData right = new PointerEventData(EventSystem.current);
                right.button = PointerEventData.InputButton.Right;
                backdrop.OnPointerClick(right);

                RuntimeAssert.True(rightClicked,
                    "A right-click on the context-menu backdrop did not reach the gallery item behind it.");
                RuntimeAssert.False(leftClicked,
                    "A right-click on the context-menu backdrop dismissed the current menu before the next item could open.");

                PointerEventData left = new PointerEventData(EventSystem.current);
                left.button = PointerEventData.InputButton.Left;
                backdrop.OnPointerClick(left);

                RuntimeAssert.True(leftClicked,
                    "A left-click outside the context menu no longer dismisses it.");
            }
            finally
            {
                if (go != null) UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [VpbRuntimeTest]
        public static IEnumerator ADestroyedGameObjectIsGoneOnTheNextFrame()
        {
            var go = new GameObject("VpbRuntimeTestDestroyProbe");
            UnityEngine.Object.Destroy(go);

            yield return null;

            RuntimeAssert.True(go == null,
                "Unity's fake-null did not report the destroyed object as null on the next frame. VPB relies on " +
                "that check after every yield and thread hop before touching a VaM object.");
        }

        [VpbRuntimeTest]
        public static void TheEngineClockIsRunning()
        {
            RuntimeAssert.True(Time.realtimeSinceStartup > 0f,
                "Time.realtimeSinceStartup is not advancing. LogUtil.EngineRealtime falls back to 0 when the " +
                "engine is absent; seeing 0 here means the plugin is measuring nothing.");
        }

        [VpbRuntimeTest]
        public static void VpbConfigIsLoadedFromTheRealInstall()
        {
            VPBConfig cfg = VPBConfig.Instance;
            RuntimeAssert.NotNull(cfg, "VPBConfig.Instance is null in the running game.");

            string path = cfg.ConfigPathForDebug;
            RuntimeAssert.False(string.IsNullOrEmpty(path), "VPBConfig resolved an empty config path.");
            RuntimeAssert.True(path.IndexOf("PluginData", StringComparison.OrdinalIgnoreCase) >= 0,
                "VPBConfig is not resolving under Saves/PluginData - it is reading or writing somewhere else: " + path);
        }

        [VpbRuntimeTest]
        public static void TheGalleryIndexAgreesWithTheLivePackageInventory()
        {
            var groups = new List<string>();
            if (!VpbLocalDatabase.TryReadIndexedPackageGroups(groups))
                RuntimeAssert.Inconclusive(
                    "the gallery SQLite index could not be read, so there is nothing to compare the live " +
                    "package inventory against. Let the index finish building and re-arm.");
            if (groups.Count == 0)
                RuntimeAssert.Inconclusive(
                    "the gallery index holds no package groups - an empty library or an index that has not " +
                    "been built yet. Nothing to agree or disagree with.");

            int resolvable = 0;
            int checkedGroups = 0;
            for (int i = 0; i < groups.Count && checkedGroups < 50; i++)
            {
                string group = groups[i];
                if (string.IsNullOrEmpty(group)) continue;
                checkedGroups++;

                string uid;
                if (VpbLocalDatabase.TryResolveLatestUidFromIndex(group, out uid) && !string.IsNullOrEmpty(uid))
                    resolvable++;
            }

            RuntimeAssert.True(checkedGroups == 0 || resolvable > 0,
                "The index lists " + groups.Count + " package groups but none of the first " + checkedGroups +
                " resolves to a uid. The index and the live inventory have diverged, which shows up as a gallery " +
                "full of rows that do nothing when clicked.");
        }

        private static string FindAnyInstalledPackageUid()
        {
            try
            {
                Dictionary<string, VarPackage> packages = FileManager.PackagesByUid;
                if (packages == null) return null;
                foreach (KeyValuePair<string, VarPackage> kv in packages)
                {
                    if (!string.IsNullOrEmpty(kv.Key)) return kv.Key;
                }
            }
            catch { }
            return null;
        }
    }
}
