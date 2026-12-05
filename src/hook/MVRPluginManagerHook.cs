using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace VPB
{
    class MVRPluginManagerHook
    {
        [HarmonyTranspiler]
        [HarmonyPatch(typeof(MVRPluginManager), "SyncPluginUrlInternal")]
        internal static IEnumerable<CodeInstruction> FilterPluginLoad(IEnumerable<CodeInstruction> instructions)
        {
            var body = new List<CodeInstruction>(instructions);
            FieldInfo urlField = AccessTools.Field(typeof(MVRPlugin), "pluginURLJSON");
            MethodInfo getter = AccessTools.PropertyGetter(typeof(JSONStorableString), "val");
            int index = body.FindIndex(i => i.opcode == OpCodes.Ldfld && Equals(i.operand, urlField));
            if (index < 0 || index + 1 >= body.Count || !Equals(body[index + 1].operand, getter))
            {
                LogUtil.LogError("[VPB] Plugin loading rules unavailable: plugin URL read was not found.");
                return body;
            }
            body.Insert(index + 2, new CodeInstruction(OpCodes.Call,
                AccessTools.Method(typeof(MVRPluginManagerHook), nameof(AllowedPluginUrl))));
            return body;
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
