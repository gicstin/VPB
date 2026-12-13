using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using VPB.src.util;

namespace VPB
{
    internal static class VamLoadPerfHooks
    {
        static bool s_Applied;
        static bool s_InstallationAttempted;
        static Harmony s_InventoryHarmony;
        static bool s_InventoryWasDetailed;

        public static void Apply(Harmony harmony)
        {
            if (harmony == null || s_Applied) return;
            s_Applied = true;

            ApplySettings();
            VamAssetBundleQueue.PatchAll(harmony);
            VamSceneLoadPhaseProfiler.PatchAll(harmony);
            VamFrameAttributionProfiler.Apply(harmony);
            s_InstallationAttempted = true;
            ReportStatus("startup");
        }

        public static void ApplySettings()
        {
            var s = Settings.Instance;
            if (s == null) return;
            try
            {
                if (s.LoadParallelAssetBundles != null)
                    VamAssetBundleQueue.Enabled = s.LoadParallelAssetBundles.Value;
                if (s.LoadParallelAssetBundleWorkers != null)
                    VamAssetBundleQueue.MaxConcurrent = Math.Max(1, Math.Min(16, s.LoadParallelAssetBundleWorkers.Value));
                if (s.LoadAttributeSlowFrames != null)
                    VamFrameAttributionProfiler.Enabled = s.LoadAttributeSlowFrames.Value;
                if (s.LoadProfileScenePhases != null)
                    VamSceneLoadPhaseProfiler.Enabled = s.LoadProfileScenePhases.Value;
                if (s.LoadProfileSlowFrameMs != null)
                    VamSceneLoadPhaseProfiler.SlowFrameMs = Math.Max(50, s.LoadProfileSlowFrameMs.Value);
                if (!VamSceneLoadPhaseProfiler.Enabled) VamSceneLoadPhaseProfiler.CancelLoad();
                else if (!VamFrameAttributionProfiler.Enabled) VamFrameAttributionProfiler.CancelLoad();
                if (s_InstallationAttempted) ReportStatus("settings");
            }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogWarning("Load performance settings apply failed: " + ex, showInGame: true);
            }
        }

        public static void Tick()
        {
            bool detailed = VpbPerfDiag.CachedEnabled;
            if (!detailed) s_InventoryWasDetailed = false;
            else if (!s_InventoryWasDetailed && s_InventoryHarmony != null) ReportInstalledHooks(s_InventoryHarmony);
            VamFrameAttributionProfiler.PumpPendingPatches();
            VamSceneLoadPhaseProfiler.Tick();
            VamFrameAttributionProfiler.TickSession();
        }

        internal static void ReportStatus(string reason)
        {
            var s = Settings.Instance;
            bool bundlesRequested = s != null && s.LoadParallelAssetBundles != null && s.LoadParallelAssetBundles.Value;
            VPBLogger.Perf.LogMessage("LOAD_DIAGNOSTICS reason=" + reason
                + " | bundles_requested=" + bundlesRequested + " installed=" + VamAssetBundleQueue.IsPatched
                + " enabled=" + (VamAssetBundleQueue.Enabled && VamAssetBundleQueue.IsPatched)
                + " workers=" + VamAssetBundleQueue.MaxConcurrent
                + " | scene_requested=" + VamSceneLoadPhaseProfiler.Enabled
                + " phase_hook_installed=" + VamSceneLoadPhaseProfiler.PhaseHookInstalled
                + " timing_hooks_installed=" + VamSceneLoadPhaseProfiler.InstalledTimingHooks
                + " missing_targets=" + VamSceneLoadPhaseProfiler.MissingTargets
                + " patch_failures=" + VamSceneLoadPhaseProfiler.PatchFailures
                + " | attribution_requested=" + VamFrameAttributionProfiler.Enabled
                + " initialized=" + VamFrameAttributionProfiler.Initialized
                + " patched=" + VamFrameAttributionProfiler.PatchedCount
                + " pending=" + VamFrameAttributionProfiler.PendingCount
                + " failed=" + VamFrameAttributionProfiler.PatchFailures
                + " recording=" + VamFrameAttributionProfiler.Recording
                + " restart_required=" + (VamFrameAttributionProfiler.Enabled && !VamFrameAttributionProfiler.Initialized)
                + " scene_collection_enabled=" + VamSceneLoadPhaseProfiler.Enabled, showInGame: true);
        }

        internal static void ReportInstalledHooks(Harmony harmony)
        {
            if (harmony == null) return;
            s_InventoryHarmony = harmony;
            bool detailed = VpbPerfDiag.CachedEnabled;
            s_InventoryWasDetailed = detailed;
            try
            {
                int count = 0;
                var groups = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (MethodBase target in harmony.GetPatchedMethods())
                {
                    var patches = Harmony.GetPatchInfo(target);
                    if (patches == null || !patches.Owners.Contains(harmony.Id)) continue;
                    count++;
                    if (!detailed) continue;
                    Type owner = target.DeclaringType;
                    string name = owner != null ? owner.FullName : "(global)";
                    List<string> methods;
                    if (!groups.TryGetValue(name, out methods)) groups[name] = methods = new List<string>();
                    methods.Add(target.ToString());
                }
                VPBLogger.Perf.LogMessage("HOOK_INVENTORY owner=" + harmony.Id + " installed_targets=" + count
                    + " | installation snapshot; each hook may have its own runtime setting", showInGame: true);
                foreach (var group in groups)
                {
                    group.Value.Sort(StringComparer.Ordinal);
                    var line = new StringBuilder();
                    for (int i = 0; i < group.Value.Count; i++)
                    {
                        if (line.Length != 0 && line.Length + group.Value[i].Length > 1800)
                        {
                            VPBLogger.Perf.LogMessage("HOOK_TARGETS " + group.Key + ": " + line, showInGame: true);
                            line.Length = 0;
                        }
                        if (line.Length != 0) line.Append("; ");
                        line.Append(group.Value[i]);
                    }
                    if (line.Length != 0)
                        VPBLogger.Perf.LogMessage("HOOK_TARGETS " + group.Key + ": " + line, showInGame: true);
                }
            }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogWarning("Installed hook inventory failed: " + ex, showInGame: true);
            }
        }
    }
}
