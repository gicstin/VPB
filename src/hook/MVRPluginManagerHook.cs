using System;
using HarmonyLib;

namespace VPB
{
    class MVRPluginManagerHook
    {
        internal sealed class PendingLoad
        {
            internal MVRPlugin Slot;
            internal JSONStorableUrl OriginalUrl;
            internal PendingLoad Previous;
        }

        [ThreadStatic]
        private static PendingLoad currentLoad;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(MVRPluginManager), "SyncPluginUrlInternal")]
        internal static void PreSyncPluginUrl(MVRPlugin mvrp, out PendingLoad __state)
        {
            __state = new PendingLoad { Slot = mvrp, Previous = currentLoad };
            currentLoad = __state;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(MVRPluginManager), "RemovePluginScriptControllers")]
        internal static void PrepareReplacement(MVRPlugin mvrp)
        {
            PendingLoad load = currentLoad;
            if (load == null || mvrp == null || load.Slot != mvrp || mvrp.pluginURLJSON == null) return;
            load.Slot = null;
            string url = mvrp.pluginURLJSON.val;
            if (string.IsNullOrEmpty(url) || !string.IsNullOrEmpty(AllowedPluginUrl(url))) return;
            var emptySlot = new JSONStorableUrl(mvrp.pluginURLJSON.name, "");
            load.OriginalUrl = mvrp.pluginURLJSON;
            mvrp.pluginURLJSON = emptySlot;
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(MVRPluginManager), "SyncPluginUrlInternal")]
        internal static void RestorePluginSlot(MVRPlugin mvrp, PendingLoad __state)
        {
            if (__state == null) return;
            if (__state.OriginalUrl != null) mvrp.pluginURLJSON = __state.OriginalUrl;
            currentLoad = __state.Previous;
        }

        internal static string AllowedPluginUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return url;
            try
            {
                if (!string.IsNullOrEmpty(PluginBlockRules.Text))
                {
                    MVR.FileManagement.VarFileEntry entry = MVR.FileManagement.FileManager.GetVarFileEntry(url);
                    if (PluginBlockRules.Matches(url, entry != null && entry.Package != null ? entry.Package.Uid : null))
                    {
                        LogUtil.Log("[VPB] Skipped blocked plugin: " + url);
                        return "";
                    }
                }
            }
            catch (Exception e)
            {
                LogUtil.LogError("[VPB] Could not check plugin rules for " + url + ": " + e.Message);
                return "";
            }
            try
            {
                string parentUid = VamOnDemandLoader.UidFromEntryPath(url);
                if (!string.IsNullOrEmpty(parentUid) && VamOnDemandLoader.EnsureDeclaredDependenciesActivatedForParent(parentUid))
                    VamOnDemandLoader.EnsurePackageMorphsIngested(null, "plugin_dep:" + parentUid);
            }
            catch (Exception e)
            {
                LogUtil.Log("[VPB PluginDep] " + e);
            }
            return url;
        }
    }
}
