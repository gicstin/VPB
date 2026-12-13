using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using VPB.src.util;

namespace VPB
{
    internal static class FavoriteMorphCatalogHook
    {
        static readonly FieldInfo Unactivated = AccessTools.Field(typeof(DAZMorphBank), "_unactivatedMorphs");
        static int s_MainThread;
        static bool s_Enabled;
        [ThreadStatic] static bool s_Activating;

        internal static void PatchAll(Harmony harmony)
        {
            s_Enabled = false;
            s_MainThread = Thread.CurrentThread.ManagedThreadId;
            try
            {
                if (Unactivated == null) throw new MissingFieldException(typeof(DAZMorphBank).FullName, "_unactivatedMorphs");
                MethodInfo setter = AccessTools.Method(typeof(DAZMorph), "SetValueInternal", new[] { typeof(float) });
                MethodInfo resync = AccessTools.Method(typeof(GenerateDAZMorphsControlUI), "ResyncMorphs", Type.EmptyTypes);
                if (setter == null || resync == null) throw new MissingMethodException("Native morph value or UI refresh method");
                harmony.Patch(setter, prefix: new HarmonyMethod(typeof(FavoriteMorphCatalogHook), nameof(ActivateBeforeValueChange)));
                harmony.Patch(resync, transpiler: new HarmonyMethod(typeof(FavoriteMorphCatalogHook), nameof(IncludeInactiveFavorites)));
                s_Enabled = true;
                VPBLogger.Perf.LogMessage("[VPB.Morph] Favorite sliders retained independently of demand-loaded deformation data.", showInGame: true);
            }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogWarning("[VPB.Morph] Favorite slider retention unavailable; native morph UI remains active. " + ex, showInGame: true);
            }
        }

        internal static IEnumerable<CodeInstruction> IncludeInactiveFavorites(IEnumerable<CodeInstruction> instructions)
        {
            var body = new List<CodeInstruction>(instructions);
            MethodInfo getter = AccessTools.PropertyGetter(typeof(DAZMorphBank), "morphs");
            MethodInfo replacement = AccessTools.Method(typeof(FavoriteMorphCatalogHook), nameof(GetVisibleMorphs));
            int found = 0;
            foreach (CodeInstruction instruction in body)
                if ((instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) && Equals(instruction.operand, getter)) found++;
            if (found != 3) throw new InvalidOperationException("Unexpected morph UI bank reads: " + found);
            foreach (CodeInstruction instruction in body)
            {
                if ((instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) && Equals(instruction.operand, getter))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = replacement;
                }
            }
            return body;
        }

        internal static List<DAZMorph> GetVisibleMorphs(DAZMorphBank bank)
        {
            List<DAZMorph> active = bank.morphs;
            if (!s_Enabled) return active;
            try
            {
                List<DAZMorph> result = AddInactiveFavorites(active, Unactivated.GetValue(bank) as List<DAZMorph>);
                if (!ReferenceEquals(result, active) && (VPBLogger.Verbose || VpbPerfDiag.CachedEnabled))
                    VPBLogger.Perf.LogMessage("[VPB.Morph] favorite_catalog folder=" + bank.autoImportFolder
                        + " inactive_favorites=" + (result.Count - (active != null ? active.Count : 0)), showInGame: true);
                return result;
            }
            catch (Exception ex)
            {
                Disable("building favorite sliders", ex);
                return active;
            }
        }

        internal static List<DAZMorph> AddInactiveFavorites(List<DAZMorph> active, List<DAZMorph> inactive)
        {
            List<DAZMorph> result = active;
            if (inactive == null) return result;
            foreach (DAZMorph morph in inactive)
            {
                if (morph == null || !morph.favorite || !morph.visible || morph.disable
                    || !morph.isDemandLoaded || morph.isDemandActivated || morph.jsonFloat == null) continue;
                if (ReferenceEquals(result, active)) result = active != null ? new List<DAZMorph>(active) : new List<DAZMorph>();
                result.Add(morph);
            }
            return result;
        }

        internal static void ActivateBeforeValueChange(DAZMorph __instance, float __0)
        {
            if (!s_Enabled || s_Activating || __0 == 0f || !__instance.favorite
                || !__instance.isDemandLoaded || __instance.isDemandActivated) return;
            try
            {
                if (Thread.CurrentThread.ManagedThreadId != s_MainThread)
                    throw new InvalidOperationException("Inactive favorite changed outside the Unity thread: " + __instance.uid);
                ActivateFavorite(__instance);
            }
            catch (Exception ex) { Disable("activating favorite " + __instance.uid, ex); }
        }

        internal static void ActivateFavorite(DAZMorph morph)
        {
            DAZMorphBank bank = morph.morphBank;
            if (bank == null) throw new InvalidOperationException("Favorite has no morph bank: " + morph.uid);
            JSONStorableFloat binding = morph.jsonFloat;
            s_Activating = true;
            try
            {
                DAZMorph resolved = bank.GetMorphByUid(morph.uid);
                if (!ReferenceEquals(resolved, morph) || !morph.isDemandActivated)
                    throw new InvalidOperationException("Favorite no longer resolves to its displayed morph: " + morph.uid);
            }
            finally
            {
                if (binding != null) morph.jsonFloat = binding;
                s_Activating = false;
            }
            if (VPBLogger.Verbose || VpbPerfDiag.CachedEnabled)
                VPBLogger.Perf.LogMessage("[VPB.Morph] favorite_activated uid=" + morph.uid, showInGame: true);
        }

        static void Disable(string operation, Exception ex)
        {
            s_Enabled = false;
            VPBLogger.Perf.LogWarning("[VPB.Morph] Favorite retention disabled for this session after " + operation
                + "; native morph behavior remains active. " + ex, showInGame: true);
        }
    }
}
