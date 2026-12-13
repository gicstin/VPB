using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MeshVR;
using UnityEngine;
using VPB.src.util;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace VPB
{
    internal static class CustomUnityAssetOptimization
    {
        static Atom s_RegistrationAtom;
        static FieldInfo s_AssetName;
        static FieldInfo s_BundleRequest;
        static MethodInfo s_SetLoading;

        internal struct RegistrationState
        {
            internal Atom PreviousAtom;
            internal long Started;
        }

        internal static void Apply(Harmony harmony)
        {
            try
            {
                s_AssetName = AccessTools.Field(typeof(CustomUnityAssetLoader), "assetNameJSON");
                s_BundleRequest = AccessTools.Field(typeof(CustomUnityAssetLoader), "bundleRequest");
                s_SetLoading = AccessTools.Property(typeof(CustomUnityAssetLoader), "isLoading").GetSetMethod(true);
                if (s_AssetName == null || s_BundleRequest == null || s_SetLoading == null)
                    throw new MissingMemberException("CustomUnityAssetLoader loading state");

                var begin = new HarmonyMethod(typeof(CustomUnityAssetOptimization), nameof(BeginRegistration));
                var end = new HarmonyMethod(typeof(CustomUnityAssetOptimization), nameof(EndRegistration));
                harmony.Patch(AccessTools.Method(typeof(CustomUnityAssetLoader), "SyncAssetName", new[] { typeof(string) }),
                    prefix: begin, finalizer: end);
                harmony.Patch(AccessTools.Method(typeof(CustomUnityAssetLoader), "SceneRequestCallback",
                    new[] { typeof(AssetLoader.SceneLoadIntoTransformRequest) }), prefix: begin, finalizer: end);
                harmony.Patch(AccessTools.Method(typeof(Atom), "RegisterDynamicMeshRenderer", new[] { typeof(MeshRenderer) }),
                    prefix: new HarmonyMethod(typeof(CustomUnityAssetOptimization), nameof(RegisterRenderer)));
                harmony.Patch(AccessTools.Method(typeof(CustomUnityAssetLoader), "Remove", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(CustomUnityAssetOptimization), nameof(CancelPendingLoad)));
                VPBLogger.Perf.LogMessage("[VPB.Perf] Custom asset hooks installed: renderer registration, prefab prefetch and cancellation; enabled="
                    + VamAssetBundleQueue.Enabled + " bundle_queue_active="
                    + (VamAssetBundleQueue.Enabled && VamAssetBundleQueue.IsPatched), showInGame: true);
            }
            catch (Exception ex)
            {
                s_AssetName = null;
                VPBLogger.Perf.LogWarning("[VPB.Perf] Custom asset optimization setup failed: " + ex, showInGame: true);
            }
        }

        internal static void BeginRegistration(CustomUnityAssetLoader __instance, out RegistrationState __state)
        {
            __state = new RegistrationState
            {
                PreviousAtom = s_RegistrationAtom,
                Started = VpbPerfDiag.CachedEnabled ? Stopwatch.GetTimestamp() : 0
            };
            s_RegistrationAtom = VamAssetBundleQueue.Enabled ? __instance.containingAtom : null;
        }

        internal static Exception EndRegistration(CustomUnityAssetLoader __instance, MethodBase __originalMethod,
            RegistrationState __state, Exception __exception)
        {
            s_RegistrationAtom = __state.PreviousAtom;
            try
            {
                if (__state.Started != 0)
                    LogUtil.PerfAdd("vam_cua_native_completion", (Stopwatch.GetTimestamp() - __state.Started) * 1000.0 / Stopwatch.Frequency,
                        0, __exception != null);
                if (__exception != null)
                    VPBLogger.Perf.LogError("[VPB.Perf] Custom asset native completion failed: method="
                        + (__originalMethod != null ? __originalMethod.Name : "?") + " " + DescribeLoader(__instance)
                        + " exception=" + __exception, showInGame: true);
            }
            catch { }
            return __exception;
        }

        static bool RegisterRenderer(Atom __instance, MeshRenderer mr, ref List<MeshRenderer> ____dynamicMeshRenderers)
        {
            if (!ReferenceEquals(__instance, s_RegistrationAtom)) return true;
            if (!mr.enabled) return false;
            long started = VpbPerfDiag.CachedEnabled ? Stopwatch.GetTimestamp() : 0;
            if (____dynamicMeshRenderers == null) ____dynamicMeshRenderers = new List<MeshRenderer>();
            ____dynamicMeshRenderers.Add(mr);
            mr.enabled = !((!__instance.excludeFromTempDisableRender && __instance.tempDisableRender)
                || (!__instance.excludeFromGlobalDisableRender && __instance.globalDisableRender));
            if (started != 0)
                LogUtil.PerfAdd("vam_cua_renderer_registration", (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency, 0);
            return false;
        }

        static void CancelPendingLoad(CustomUnityAssetLoader __instance, AssetLoader.AssetBundleFromFileRequest ___bundleRequest)
        {
            if (!VamAssetBundleQueue.CancelRequest(___bundleRequest)) return;
            try { s_SetLoading.Invoke(__instance, new object[] { false }); }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogError("[VPB.Perf] Custom asset loading flag release failed: "
                    + DescribeRequest(___bundleRequest) + " exception=" + ex, showInGame: true);
            }
        }

        internal static bool IsObsolete(AssetLoader.AssetBundleFromFileRequest request)
        {
            if (request == null || request.callback == null) return false;
            if (request.callback.Method.Name != "BundleRequestCallback") return false;
            var target = request.callback.Target as CustomUnityAssetLoader;
            if (ReferenceEquals(target, null)) return false;
            if (target == null) return true;
            return s_BundleRequest != null && !ReferenceEquals(s_BundleRequest.GetValue(target), request);
        }

        internal static AssetBundleRequest Prefetch(AssetLoader.AssetBundleFromFileRequest request, AssetBundle bundle)
        {
            if (s_AssetName == null || bundle == null || request == null || request.callback == null) return null;
            var target = request.callback.Target as CustomUnityAssetLoader;
            if (target == null || request.callback.Method.Name != "BundleRequestCallback") return null;
            long started = 0;
            bool failed = false;
            try
            {
                var selection = s_AssetName.GetValue(target) as JSONStorableStringChooser;
                string name = selection != null ? selection.val : null;
                if (string.IsNullOrEmpty(name) || !name.EndsWith(".prefab", StringComparison.Ordinal) || !bundle.Contains(name)) return null;
                started = VpbPerfDiag.CachedEnabled ? Stopwatch.GetTimestamp() : 0;
                AssetBundleRequest result = bundle.LoadAssetAsync<GameObject>(name);
                if (result == null)
                {
                    failed = true;
                    VPBLogger.Perf.LogWarning("[VPB.Perf] Prefab prefetch returned no request: "
                        + DescribeRequest(request), showInGame: true);
                }
                return result;
            }
            catch (Exception ex)
            {
                failed = true;
                VPBLogger.Perf.LogWarning("[VPB.Perf] Prefab prefetch failed: " + DescribeRequest(request)
                    + " exception=" + ex, showInGame: true);
                return null;
            }
            finally
            {
                if (started != 0)
                    LogUtil.PerfAdd("vam_cua_prefetch_submit", (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency, 0, failed);
            }
        }

        internal static string DescribeRequest(AssetLoader.AssetBundleFromFileRequest request)
        {
            if (request == null) return "request=<missing>";
            return "bundle=" + request.path + " callback=" + (request.callback != null ? request.callback.Method.ToString() : "<none>")
                + " " + DescribeLoader(request.callback != null ? request.callback.Target as CustomUnityAssetLoader : null);
        }

        static string DescribeLoader(CustomUnityAssetLoader loader)
        {
            if (loader == null) return "atom=<unavailable>";
            var request = s_BundleRequest != null ? s_BundleRequest.GetValue(loader) as AssetLoader.AssetBundleFromFileRequest : null;
            var selection = s_AssetName != null ? s_AssetName.GetValue(loader) as JSONStorableStringChooser : null;
            return "atom=" + (loader.containingAtom != null ? loader.containingAtom.uid : "<none>")
                + " selected_bundle=" + (request != null ? request.path : "<none>")
                + " prefab=" + (selection != null ? selection.val : "<none>");
        }
    }
}
