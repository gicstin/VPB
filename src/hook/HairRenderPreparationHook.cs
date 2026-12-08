using System;
using System.Collections.Generic;
using System.Diagnostics;
using GPUTools.Common.Scripts.PL.Abstract;
using GPUTools.Hair.Scripts;
using GPUTools.Hair.Scripts.Runtime.Data;
using GPUTools.Hair.Scripts.Runtime.Kernels;
using GPUTools.Hair.Scripts.Runtime.Physics;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using VPB.src.util;

namespace VPB
{
    public static class HairRenderPreparationHook
    {
        static readonly Dictionary<HairPhysicsWorld, HairRenderPreparation> s_ByWorld =
            new Dictionary<HairPhysicsWorld, HairRenderPreparation>();
        static readonly List<HairRenderPreparation> s_Preparations = new List<HairRenderPreparation>();
        static HairSettings s_CurrentHair;
        static bool s_Active;
        static bool s_Failed;
        static Exception s_LoggedNativeException;

        struct DispatchState
        {
            internal HairRenderPreparation Preparation;
            internal long Started;
            internal bool Metrics;
        }

        public static void PatchAll(Harmony harmony)
        {
            bool wasActive = s_Active;
            string stage = "patch HairSettings.LateUpdate";
            try
            {
                harmony.Patch(AccessTools.Method(typeof(HairSettings), "LateUpdate", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(HairRenderPreparationHook), nameof(BeforeHairUpdate)),
                    finalizer: new HarmonyMethod(typeof(HairRenderPreparationHook), nameof(AfterHairUpdate)));
                stage = "patch HairPhysicsWorld.Dispatch";
                harmony.Patch(AccessTools.Method(typeof(HairPhysicsWorld), "Dispatch", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(HairRenderPreparationHook), nameof(BeforeDispatch)),
                    finalizer: new HarmonyMethod(typeof(HairRenderPreparationHook), nameof(AfterDispatch)));
                stage = "patch HairPhysicsWorld.Dispose";
                harmony.Patch(AccessTools.Method(typeof(HairPhysicsWorld), "Dispose", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(HairRenderPreparationHook), nameof(BeforeDispose)),
                    finalizer: new HarmonyMethod(typeof(HairRenderPreparationHook), nameof(AfterDispose)));
                stage = "subscribe Camera.onPreCull";
                Camera.onPreCull -= BeforeCameraCull;
                Camera.onPreCull += BeforeCameraCull;
                s_Failed = false;
                s_Active = true;
                if (!wasActive)
                    VPBLogger.Perf.LogMessage("[VPB.Hair] Render preparation active: HairSettings.LateUpdate, HairPhysicsWorld.Dispatch/Dispose and Camera.onPreCull hooked; non-shadow, non-styling hair wakes before rendering.", showInGame: true);
            }
            catch (Exception ex)
            {
                DisableAfterFailure(stage, null, ex);
            }
        }

        static void BeforeHairUpdate(HairSettings __instance, out HairSettings __state)
        {
            __state = s_CurrentHair;
            s_LoggedNativeException = null;
            s_CurrentHair = s_Active ? __instance : null;
        }

        static Exception AfterHairUpdate(Exception __exception, HairSettings __state)
        {
            HairSettings hair = s_CurrentHair;
            s_CurrentHair = __state;
            bool report = __exception != null && !ReferenceEquals(__exception, s_LoggedNativeException);
            s_LoggedNativeException = null;
            if (report)
            {
                try
                {
                    VPBLogger.Perf.LogError("[VPB.Hair] Native HairSettings.LateUpdate failed; hair="
                        + (hair != null ? hair.name : "<none>") + " | " + __exception, showInGame: true);
                }
                catch { }
            }
            return __exception;
        }

        static void BeforeDispatch(HairPhysicsWorld __instance, HairDataFacade ___data,
            TesselateKernel ___tesselateKernel, TesselateWithNormalsKernel ___tesselateWithNormalsKernel,
            TesselateWithNormalsRenderRigidityKernel ___tesselateWithNormalsRenderRigidityKernel,
            out DispatchState __state)
        {
            __state = new DispatchState { Metrics = VpbPerfDiag.CachedEnabled };
            try
            {
                HairRenderPreparation preparation;
                if (s_ByWorld.TryGetValue(__instance, out preparation) && preparation != null)
                {
                    if (__state.Metrics && preparation.Pending)
                        LogUtil.PerfAdd("vam_hair_unseen_skipped", 0d, 0);
                    preparation.Pending = false;
                }
                if (!s_Active || s_Failed || s_CurrentHair == null || ___data.StyleMode || ___data.CastShadows)
                    return;
                if (!CanDeferKernels(___tesselateKernel, ___tesselateWithNormalsKernel,
                    ___tesselateWithNormalsRenderRigidityKernel))
                    return;
                try
                {
                    var command = s_CurrentHair.HairBuidCommand;
                    if (command == null || command.render == null) return;
                    if (preparation == null)
                    {
                        var renderer = command.render.GetComponent<MeshRenderer>();
                        if (renderer == null) return;
                        preparation = command.render.gameObject.AddComponent<HairRenderPreparation>();
                        preparation.Owner = s_CurrentHair;
                        preparation.Renderer = renderer;
                        s_ByWorld[__instance] = preparation;
                        s_Preparations.Add(preparation);
                    }
                    if (preparation.Renderer == null || preparation.Renderer.isVisible
                        || preparation.Renderer.shadowCastingMode != ShadowCastingMode.Off)
                        return;
                    preparation.Tessellation = ___tesselateKernel;
                    preparation.Normals = ___tesselateWithNormalsKernel;
                    preparation.Rigidity = ___tesselateWithNormalsRenderRigidityKernel;
                    preparation.Suppress();
                    __state.Preparation = preparation;
                }
                catch (Exception ex)
                {
                    if (preparation != null) preparation.Restore();
                    DisableAfterFailure("defer HairPhysicsWorld.Dispatch", s_CurrentHair, ex);
                }
            }
            finally
            {
                if (__state.Metrics) __state.Started = Stopwatch.GetTimestamp();
            }
        }

        internal static bool CanDeferKernels(KernelBase tessellation, KernelBase normals, KernelBase rigidity)
        {
            return (tessellation != null || normals != null)
                && (tessellation == null || tessellation.IsEnabled)
                && (normals == null || normals.IsEnabled)
                && (rigidity == null || rigidity.IsEnabled);
        }

        static Exception AfterDispatch(Exception __exception, DispatchState __state)
        {
            long elapsed = __state.Metrics ? Stopwatch.GetTimestamp() - __state.Started : 0;
            if (__state.Preparation != null)
            {
                __state.Preparation.Restore();
                __state.Preparation.Pending = __exception == null;
            }
            if (__exception != null) s_LoggedNativeException = __exception;
            try
            {
                if (__state.Metrics)
                {
                    if (__state.Preparation != null)
                        LogUtil.PerfAdd("vam_hair_deferred", 0d, 0, __exception != null);
                    LogUtil.PerfAdd("vam_hair_dispatch_cpu", elapsed * 1000d / Stopwatch.Frequency, 0, __exception != null);
                }
                if (__exception != null)
                    VPBLogger.Perf.LogError("[VPB.Hair] Native HairPhysicsWorld.Dispatch failed; hair="
                        + (s_CurrentHair != null ? s_CurrentHair.name : "<none>") + " | " + __exception, showInGame: true);
            }
            catch { }
            return __exception;
        }

        static void BeforeDispose(HairPhysicsWorld __instance, out HairSettings __state)
        {
            __state = null;
            HairRenderPreparation preparation;
            if (!s_ByWorld.TryGetValue(__instance, out preparation)) return;
            if (preparation != null) __state = preparation.Owner;
            s_ByWorld.Remove(__instance);
            s_Preparations.Remove(preparation);
            if (preparation == null) return;
            preparation.Pending = false;
            preparation.Restore();
            UnityEngine.Object.Destroy(preparation);
        }

        static Exception AfterDispose(Exception __exception, HairSettings __state)
        {
            if (__exception != null)
            {
                try
                {
                    VPBLogger.Perf.LogError("[VPB.Hair] Native HairPhysicsWorld.Dispose failed; hair="
                        + (__state != null ? __state.name : "<none>") + " | " + __exception, showInGame: true);
                }
                catch { }
            }
            return __exception;
        }

        static void BeforeCameraCull(Camera camera)
        {
            for (int i = 0; i < s_Preparations.Count; i++)
            {
                HairRenderPreparation preparation = s_Preparations[i];
                if (preparation == null || !preparation.Pending) continue;
                try
                {
                    if (s_Failed || preparation.Owner == null || preparation.Renderer == null
                        || preparation.Owner.ShadowSettings.CastShadows
                        || preparation.Owner.PhysicsSettings.StyleMode
                        || preparation.Renderer.shadowCastingMode != ShadowCastingMode.Off)
                        preparation.Prepare();
                }
                catch (Exception ex)
                {
                    DisableAfterFailure("Camera.onPreCull", preparation.Owner, ex);
                    preparation.Prepare();
                }
            }
        }

        internal static void DisableAfterFailure(string stage, HairSettings hair, Exception ex)
        {
            s_Failed = true;
            try
            {
                VPBLogger.Perf.LogError("[VPB.Hair] Render preparation optimization disabled; stage=" + stage
                    + "; hair=" + (hair != null ? hair.name : "<none>") + " | " + ex, showInGame: true);
            }
            catch { }
        }

        public static void Shutdown()
        {
            s_Active = false;
            s_CurrentHair = null;
            Camera.onPreCull -= BeforeCameraCull;
            for (int i = 0; i < s_Preparations.Count; i++)
            {
                HairRenderPreparation preparation = s_Preparations[i];
                if (preparation == null) continue;
                preparation.Restore();
                preparation.Prepare();
                UnityEngine.Object.Destroy(preparation);
            }
            s_Preparations.Clear();
            s_ByWorld.Clear();
        }
    }

    public sealed class HairRenderPreparation : MonoBehaviour
    {
        internal HairSettings Owner;
        internal MeshRenderer Renderer;
        internal KernelBase Tessellation;
        internal KernelBase Normals;
        internal KernelBase Rigidity;
        internal bool Pending;
        bool suppressed;
        int preparedFrame = -1;

        internal void Suppress()
        {
            suppressed = true;
            if (Tessellation != null) Tessellation.IsEnabled = false;
            if (Normals != null) Normals.IsEnabled = false;
            if (Rigidity != null) Rigidity.IsEnabled = false;
        }

        internal void Restore()
        {
            if (!suppressed) return;
            suppressed = false;
            if (Tessellation != null) Tessellation.IsEnabled = true;
            if (Normals != null) Normals.IsEnabled = true;
            if (Rigidity != null) Rigidity.IsEnabled = true;
        }

        internal void Prepare()
        {
            if (!Pending) return;
            Pending = false;
            bool metrics = VpbPerfDiag.CachedEnabled;
            long started = metrics ? Stopwatch.GetTimestamp() : 0;
            bool failed = false;
            long stopped = 0;
            try
            {
                if (Tessellation != null) Tessellation.Dispatch();
                else if (Normals != null) Normals.Dispatch();
                if (metrics) preparedFrame = Time.frameCount;
            }
            catch (Exception ex)
            {
                if (metrics) stopped = Stopwatch.GetTimestamp();
                failed = true;
                HairRenderPreparationHook.DisableAfterFailure("deferred tessellation", Owner, ex);
            }
            finally
            {
                if (metrics)
                    LogUtil.PerfAdd("vam_hair_deferred_prepare_cpu",
                        ((stopped != 0 ? stopped : Stopwatch.GetTimestamp()) - started) * 1000d / Stopwatch.Frequency, 0, failed);
            }
        }

        void OnWillRenderObject()
        {
            if (VpbPerfDiag.CachedEnabled && !Pending && preparedFrame == Time.frameCount)
                LogUtil.PerfAdd("vam_hair_prepared_reuse", 0d, 0);
            Prepare();
        }

        void OnDestroy()
        {
            Pending = false;
            Restore();
        }
    }
}
