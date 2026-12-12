using System;
using System.Collections;
using System.Collections.Generic;
using MeshVR;
using UnityEngine;
using VPB.src.util;

namespace VPB
{
    public static class VpbPerfController
    {
        struct PerfStep
        {
            public float CurveDensity;
            public float HairMultiplier;
            public string MirrorTexSize;
        }

        struct AppliedValues
        {
            public float CurveDensity;
            public float HairMultiplier;
            public string MirrorTexSize;
        }

        struct VaMQualityStep
        {
            public float RenderScale;
            public int MsaaLevel;
            public int PixelLightCount;
            public UserPreferences.ShaderLOD ShaderLod;
            public int SmoothPasses;
            public bool MirrorReflections;
            public bool RealtimeReflectionProbes;
            public bool SoftPhysics;
            public UserPreferences.GlowEffectsLevel GlowEffects;
        }

        static readonly string[] s_VaMQualityPresetByStep =
        {
            "UltraLow", "UltraLow", "Low", "Low", "Low", "Mid", "Mid", "High", "Ultra", "Max",
        };

        static readonly VaMQualityStep s_QualityUltraLow = new VaMQualityStep { RenderScale = 1f, MsaaLevel = 0, PixelLightCount = 0, ShaderLod = UserPreferences.ShaderLOD.Low, SmoothPasses = 1, MirrorReflections = false, RealtimeReflectionProbes = false, SoftPhysics = false, GlowEffects = UserPreferences.GlowEffectsLevel.Off };
        static readonly VaMQualityStep s_QualityLow = new VaMQualityStep { RenderScale = 1f, MsaaLevel = 2, PixelLightCount = 1, ShaderLod = UserPreferences.ShaderLOD.Low, SmoothPasses = 1, MirrorReflections = false, RealtimeReflectionProbes = false, SoftPhysics = false, GlowEffects = UserPreferences.GlowEffectsLevel.Off };
        static readonly VaMQualityStep s_QualityMid = new VaMQualityStep { RenderScale = 1f, MsaaLevel = 4, PixelLightCount = 2, ShaderLod = UserPreferences.ShaderLOD.High, SmoothPasses = 1, MirrorReflections = false, RealtimeReflectionProbes = false, SoftPhysics = true, GlowEffects = UserPreferences.GlowEffectsLevel.Low };
        static readonly VaMQualityStep s_QualityHigh = new VaMQualityStep { RenderScale = 1f, MsaaLevel = 4, PixelLightCount = 2, ShaderLod = UserPreferences.ShaderLOD.High, SmoothPasses = 2, MirrorReflections = true, RealtimeReflectionProbes = true, SoftPhysics = true, GlowEffects = UserPreferences.GlowEffectsLevel.Low };
        static readonly VaMQualityStep s_QualityUltra = new VaMQualityStep { RenderScale = 1.5f, MsaaLevel = 2, PixelLightCount = 3, ShaderLod = UserPreferences.ShaderLOD.High, SmoothPasses = 3, MirrorReflections = true, RealtimeReflectionProbes = true, SoftPhysics = true, GlowEffects = UserPreferences.GlowEffectsLevel.High };
        static readonly VaMQualityStep s_QualityMax = new VaMQualityStep { RenderScale = 2f, MsaaLevel = 2, PixelLightCount = 4, ShaderLod = UserPreferences.ShaderLOD.High, SmoothPasses = 4, MirrorReflections = true, RealtimeReflectionProbes = true, SoftPhysics = true, GlowEffects = UserPreferences.GlowEffectsLevel.High };

        static readonly PerfStep[] s_Steps =
        {
            new PerfStep { CurveDensity = 10f, HairMultiplier = 2f, MirrorTexSize = "512" },
            new PerfStep { CurveDensity = 12f, HairMultiplier = 4f, MirrorTexSize = "512" },
            new PerfStep { CurveDensity = 14f, HairMultiplier = 6f, MirrorTexSize = "512" },
            new PerfStep { CurveDensity = 16f, HairMultiplier = 8f, MirrorTexSize = "1024" },
            new PerfStep { CurveDensity = 18f, HairMultiplier = 10f, MirrorTexSize = "1024" },
            new PerfStep { CurveDensity = 20f, HairMultiplier = 12f, MirrorTexSize = "1024" },
            new PerfStep { CurveDensity = 24f, HairMultiplier = 16f, MirrorTexSize = "1024" },
            new PerfStep { CurveDensity = 28f, HairMultiplier = 22f, MirrorTexSize = "2048" },
            new PerfStep { CurveDensity = 30f, HairMultiplier = 28f, MirrorTexSize = "2048" },
            new PerfStep { CurveDensity = 32f, HairMultiplier = 32f, MirrorTexSize = "2048" },
        };

        public const int PerfStepScaleVersion = 3;

        public static int StepCount { get { return s_Steps != null ? s_Steps.Length : 0; } }

        /// <summary>One step of the table: what it sets hair and mirrors to, and the VaM quality preset it maps to.</summary>
        internal static void DescribeStep(int i, out float curveDensity, out float hairMultiplier, out string mirrorTexSize, out string vamQuality)
        {
            PerfStep p = s_Steps[i];
            curveDensity = p.CurveDensity;
            hairMultiplier = p.HairMultiplier;
            mirrorTexSize = p.MirrorTexSize;
            vamQuality = i < s_VaMQualityPresetByStep.Length ? s_VaMQualityPresetByStep[i] : "";
        }

        /// <summary>
        /// Advances each time a step is applied or the scene's values are restored, so a caller can
        /// tell when its change has landed (applying waits for the scene on a later frame).
        /// </summary>
        internal static int QualityGeneration { get; private set; }

        /// <summary>Whether the scene's own values were saved, so turning the mode off can put them back.</summary>
        internal static bool SceneValuesCaptured { get { return s_BaselineCaptured || s_Snapshot.Captured; } }
        public static bool Enabled { get; private set; }
        public static int StepIndex { get; private set; }

        static readonly VpbPerfSnapshot s_Snapshot = new VpbPerfSnapshot();
        static readonly Dictionary<string, Coroutine> s_HairApplyByAtomUid =
            new Dictionary<string, Coroutine>(StringComparer.Ordinal);
        static bool s_Initialized;
        static long s_VerifiedWrites;
        static long s_ChangedValues;
        static long s_ApplyFailures;
        static string s_WriteTarget;
        static bool s_GiveMeFpsWarned;
        static bool s_RecaptureSnapshotBeforeApply;
        /// <summary>Block applies while scene loads (native values must load first).</summary>
        static bool s_SuppressApply;
        /// <summary>Config wants perf on; waiting for scene load before capture + Enabled=true.</summary>
        static bool s_AutoEnableAfterSceneLoad;
        static bool s_BaselineCaptured;
        static Coroutine s_ApplyCo;

        public static bool IsAutoEnablePending { get { return s_AutoEnableAfterSceneLoad; } }

        /// <summary>User wants perf on (saved cfg), including after restart before apply.</summary>
        public static bool IsPerfModeWanted
        {
            get
            {
                if (Enabled || s_AutoEnableAfterSceneLoad) return true;
                try
                {
                    var cfg = VPBConfig.Instance;
                    return cfg != null && cfg.PerfModeEnabled;
                }
                catch { return false; }
            }
        }

        public static void Initialize()
        {
            if (s_Initialized) return;
            s_Initialized = true;
            try
            {
                var sc = SuperController.singleton;
                if (sc != null)
                    sc.onAtomAddedHandlers += OnAtomAdded;
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.Perf] Initialize handlers: " + ex.Message);
            }

            try
            {
                var cfg = VPBConfig.Instance;
                if (cfg == null) return;
                StepIndex = VPBConfig.ClampPerfStepIndex(cfg.PerfStepIndex);
                Enabled = false;
                s_AutoEnableAfterSceneLoad = cfg.PerfModeEnabled;
                StopPendingApply();
                RefreshAllGalleryFooters();
            }
            catch { }
        }

        public static void Shutdown()
        {
            if (!s_Initialized) return;
            s_Initialized = false;
            try
            {
                var sc = SuperController.singleton;
                if (sc != null)
                    sc.onAtomAddedHandlers -= OnAtomAdded;
            }
            catch { }
            StopAllHairApplyCoroutines();
            try { SetEnabled(false, false, false); } catch { }
        }

        static void StopAllHairApplyCoroutines()
        {
            if (VamHookPlugin.singleton == null)
            {
                s_HairApplyByAtomUid.Clear();
                return;
            }
            foreach (Coroutine co in s_HairApplyByAtomUid.Values)
            {
                if (co == null) continue;
                try { VamHookPlugin.singleton.StopCoroutine(co); } catch { }
            }
            s_HairApplyByAtomUid.Clear();
        }

        static void StopPendingApply()
        {
            StopAllHairApplyCoroutines();
            if (s_ApplyCo != null && VamHookPlugin.singleton != null)
            {
                try { VamHookPlugin.singleton.StopCoroutine(s_ApplyCo); } catch { }
            }
            s_ApplyCo = null;
        }

        public static void CancelAutoEnableAfterSceneLoad(bool persist, bool showStatus)
        {
            if (!s_AutoEnableAfterSceneLoad) return;
            StopPendingApply();
            s_AutoEnableAfterSceneLoad = false;
            Enabled = false;
            if (persist) PersistSettings();
            if (showStatus) NotifyStatus();
            RefreshAllGalleryFooters();
        }

        public static void SetEnabled(bool enabled, bool persist, bool showStatus)
        {
            if (!enabled)
            {
                StopPendingApply();
                s_AutoEnableAfterSceneLoad = false;
                s_SuppressApply = true;
                try
                {
                    if (s_BaselineCaptured || s_Snapshot.Captured)
                        RestoreSnapshot();
                }
                finally
                {
                    s_BaselineCaptured = false;
                    s_SuppressApply = false;
                    Enabled = false;
                }
            }
            else if (Enabled)
            {
                RefreshAllGalleryFooters();
                if (persist) PersistSettings();
                if (showStatus) NotifyStatus();
                return;
            }
            else
            {
                s_AutoEnableAfterSceneLoad = false;
                StopPendingApply();
                Enabled = true;
                WarnGiveMeFpsConflictOnce();
                s_RecaptureSnapshotBeforeApply = true;
                ScheduleApply(showStatus);
            }

            if (persist) PersistSettings();
            if (showStatus) NotifyStatus();
            RefreshAllGalleryFooters();
        }

        public static void SetStepIndex(int index, bool persist, bool applyNow, bool showStatus)
        {
            int clamped = VPBConfig.ClampPerfStepIndex(index);
            if (clamped == StepIndex)
            {
                RefreshAllGalleryFooters();
                return;
            }
            StepIndex = clamped;
            if (persist) PersistSettings();
            if (applyNow && Enabled)
                ScheduleApply(false);
            if (showStatus) NotifyStatus();
            RefreshAllGalleryFooters();
        }

        public static void StepBy(int delta, bool persist, bool showStatus)
        {
            if (delta == 0) return;
            int next = StepIndex + delta;
            if (next < 0 || next >= StepCount) return;
            SetStepIndex(next, persist, true, showStatus);
        }

        public static bool CanStepDown()
        {
            return StepIndex > 0;
        }

        public static bool CanStepUp()
        {
            return StepIndex < StepCount - 1;
        }

        public static void RefreshAllGalleryFooters()
        {
            try
            {
                if (Gallery.singleton == null || Gallery.singleton.Panels == null) return;
                foreach (GalleryPanel panel in Gallery.singleton.Panels)
                {
                    if (panel != null) panel.RefreshFooterPerfChrome();
                }
            }
            catch { }
            try { VamHookPlugin.singleton?.RefreshQuickMenuPerfModeSlots(); } catch { }
        }

        public static Color GetToggleBackdropColor()
        {
            if (Enabled) return GalleryUiColorTokens.ActiveOn;
            if (IsPerfModeWanted) return new Color(0.18f, 0.22f, 0.20f, 0.65f);
            return new Color(0.12f, 0.12f, 0.14f, 0.55f);
        }

        public static Color GetToggleTextColor()
        {
            if (Enabled) return new Color(0.45f, 0.95f, 0.50f, 1f);
            if (IsPerfModeWanted) return new Color(0.55f, 0.85f, 0.58f, 1f);
            return Color.white;
        }

        public static Color GetStepButtonColor(bool canUse)
        {
            if (!IsPerfModeWanted || !canUse) return new Color(0.12f, 0.12f, 0.14f, 0.35f);
            if (!Enabled) return new Color(0.18f, 0.22f, 0.20f, 0.65f);
            return GalleryUiColorTokens.ChromeIconWell;
        }

        public static string GetToggleLabel()
        {
            if (!IsPerfModeWanted)
                return VPBTranslation.T("gallery.perf.off", "Off");
            return StepIndex.ToString();
        }

        public static int StepIndexMax()
        {
            return Math.Max(0, StepCount - 1);
        }

        public static string GetTooltip()
        {
            string baseTip = VPBTranslation.T("gallery.perf.tooltip.toggle",
                "Scenes load at native quality first. When On, your quality level applies after load; Off restores this scene's saved values.");
            if (s_AutoEnableAfterSceneLoad && !Enabled)
                return baseTip + " " + VPBTranslation.T("gallery.perf.tooltip.pending",
                    "(Waiting for scene load — click Off to keep native quality.)");
            return baseTip;
        }

        public static string GetStepTooltip()
        {
            return string.Format(
                VPBTranslation.T("gallery.perf.tooltip.step",
                    "Quality level {0} of {1} (0 = lowest, 5 = balanced, 9 = highest). Choose targets in Settings → Quality."),
                StepIndex,
                StepIndexMax());
        }

        public static void OnApplyTargetsChanged()
        {
            if (!Enabled) return;
            s_RecaptureSnapshotBeforeApply = true;
            ScheduleApply(false);
        }

        public static void OnSceneLoadStarting(string saveName, bool loadMerge)
        {
            if (loadMerge) return;
            try
            {
                StopPendingApply();
                Enabled = false;
                s_SuppressApply = false;
                ResetSnapshot();
                s_BaselineCaptured = false;

                var cfg = VPBConfig.Instance;
                if (cfg != null)
                    StepIndex = VPBConfig.ClampPerfStepIndex(cfg.PerfStepIndex);

                s_AutoEnableAfterSceneLoad = cfg != null && cfg.PerfModeEnabled;
                LogUtil.Log("[VPB.Perf] scene load started autoEnable=" + (s_AutoEnableAfterSceneLoad ? "1" : "0")
                    + " save=" + (saveName ?? ""));
                RefreshAllGalleryFooters();
            }
            catch { }
        }

        public static void OnSceneLoadComplete()
        {
            try
            {
                if (!s_AutoEnableAfterSceneLoad)
                    return;
                LogUtil.Log("[VPB.Perf] scene load complete — scheduling auto-enable");
                SchedulePostSceneLoadAutoEnable(false);
            }
            catch { }
        }

        internal static void OnHairLoadCompleted(DAZHairGroup hair)
        {
            if (!Enabled || s_SuppressApply || s_AutoEnableAfterSceneLoad) return;
            try
            {
                if (hair == null || hair.characterSelector == null) return;
                Atom atom = hair.characterSelector.containingAtom;
                if (atom != null && atom.type == "Person")
                    SchedulePersonHairApply(atom);
            }
            catch { }
        }

        static void SchedulePostSceneLoadAutoEnable(bool showStatus)
        {
            StopPendingApply();
            if (VamHookPlugin.singleton == null)
            {
                if (!s_AutoEnableAfterSceneLoad) return;
                CaptureSnapshotForCurrentScene(resetFirst: true);
                s_BaselineCaptured = s_Snapshot.Captured;
                Enabled = true;
                WarnGiveMeFpsConflictOnce();
                ApplyStepImmediate();
                s_AutoEnableAfterSceneLoad = false;
                if (showStatus) NotifyStatus();
                RefreshAllGalleryFooters();
                return;
            }
            if (s_ApplyCo != null)
            {
                try { VamHookPlugin.singleton.StopCoroutine(s_ApplyCo); } catch { }
                s_ApplyCo = null;
            }
            s_ApplyCo = VamHookPlugin.singleton.StartCoroutine(PostSceneLoadAutoEnableCo(showStatus));
        }

        static IEnumerator PostSceneLoadAutoEnableCo(bool showStatus)
        {
            Enabled = false;
            s_SuppressApply = true;
            try
            {
                // SCENE_LOAD_TOTAL already finished; only wait for per-hair sim controls.
                yield return WaitForNativePersonStateReady();
                yield return new WaitForSeconds(0.35f);

                if (!s_AutoEnableAfterSceneLoad)
                    yield break;

                CaptureSnapshotForCurrentScene(resetFirst: true);
                s_BaselineCaptured = s_Snapshot.Captured;

                Enabled = true;
                s_AutoEnableAfterSceneLoad = false;
                s_SuppressApply = false;
                WarnGiveMeFpsConflictOnce();
                ApplyStepImmediate();
                ScheduleAllPersonHairApply();
                PersistSettings();
                if (showStatus) NotifyStatus();
            }
            finally
            {
                s_SuppressApply = false;
                s_ApplyCo = null;
                RefreshAllGalleryFooters();
            }
        }

        static void ScheduleAllPersonHairApply()
        {
            try
            {
                var sc = SuperController.singleton;
                if (sc == null) return;
                foreach (Atom atom in sc.GetAtoms())
                {
                    if (atom != null && atom.type == "Person")
                        SchedulePersonHairApply(atom);
                }
            }
            catch { }
        }

        static void OnAtomAdded(Atom atom)
        {
            try
            {
                if (atom == null || !Enabled || s_SuppressApply) return;
                var cfg = VPBConfig.Instance;
                if (cfg != null && !cfg.PerfApplyHair && !cfg.PerfApplyMirrors) return;
                if (cfg == null || cfg.PerfApplyHair)
                    SchedulePersonHairApply(atom);
                else if (cfg.PerfApplyMirrors)
                {
                    AppliedValues v = GetValuesForStep(StepIndex);
                    SetMirrorTextureSize(atom, v.MirrorTexSize);
                }
            }
            catch { }
        }

        public static void SchedulePersonHairApply(Atom atom)
        {
            if (!Enabled || s_SuppressApply || s_AutoEnableAfterSceneLoad || atom == null || atom.type != "Person") return;
            try
            {
                var cfg = VPBConfig.Instance;
                if (cfg != null && !cfg.PerfApplyHair) return;
            }
            catch { return; }
            try
            {
                if (VamHookPlugin.singleton == null)
                {
                    ApplyPersonHair(atom, GetValuesForStep(StepIndex));
                    return;
                }

                string uid = atom.uid;
                if (string.IsNullOrEmpty(uid)) return;

                if (s_HairApplyByAtomUid.TryGetValue(uid, out Coroutine existing) && existing != null)
                {
                    try { VamHookPlugin.singleton.StopCoroutine(existing); } catch { }
                }

                Coroutine co = VamHookPlugin.singleton.StartCoroutine(ApplyPersonHairWhenReadyCo(atom));
                s_HairApplyByAtomUid[uid] = co;
            }
            catch { }
        }

        static void ScheduleApply(bool showStatus)
        {
            if (!Enabled) return;
            if (VamHookPlugin.singleton == null)
            {
                if (s_RecaptureSnapshotBeforeApply)
                {
                    CaptureSnapshotForCurrentScene(resetFirst: true);
                    s_BaselineCaptured = s_Snapshot.Captured;
                    s_RecaptureSnapshotBeforeApply = false;
                }
                ApplyStepImmediate();
                if (showStatus) NotifyStatus();
                return;
            }
            if (s_ApplyCo != null)
            {
                try { VamHookPlugin.singleton.StopCoroutine(s_ApplyCo); } catch { }
                s_ApplyCo = null;
            }
            s_ApplyCo = VamHookPlugin.singleton.StartCoroutine(ApplyWhenReadyCo(showStatus));
        }

        static IEnumerator ApplyWhenReadyCo(bool showStatus)
        {
            try
            {
                yield return WaitForSceneReady();
                if (!Enabled)
                    yield break;

                if (s_RecaptureSnapshotBeforeApply)
                {
                    CaptureSnapshotForCurrentScene(resetFirst: true);
                    s_BaselineCaptured = s_Snapshot.Captured;
                    s_RecaptureSnapshotBeforeApply = false;
                }
                ApplyStepImmediate();
                if (showStatus) NotifyStatus();
            }
            finally
            {
                s_ApplyCo = null;
            }
        }

        /// <summary>After scene load, wait until person hair/mirror storables reflect scene JSON.</summary>
        static IEnumerator WaitForNativePersonStateReady()
        {
            for (int i = 0; i < 24; i++)
            {
                if (AllTrackedPersonsNativeReady())
                    yield break;
                yield return new WaitForSeconds(0.25f);
            }
            yield return null;
        }

        static bool AllTrackedPersonsNativeReady()
        {
            try
            {
                var sc = SuperController.singleton;
                if (sc == null) return true;
                foreach (Atom atom in sc.GetAtoms())
                {
                    if (atom == null || atom.type != "Person") continue;
                    if (!PersonHairControlsReady(atom))
                        return false;
                }
                return true;
            }
            catch
            {
                return true;
            }
        }

        static IEnumerator ApplyPersonHairWhenReadyCo(Atom atom)
        {
            string uid = atom != null ? atom.uid : null;
            yield return null;

            AppliedValues v = GetValuesForStep(StepIndex);
            for (int i = 0; i < 24; i++)
            {
                if (!Enabled || s_SuppressApply || s_AutoEnableAfterSceneLoad || atom == null) yield break;
                ApplyPersonHair(atom, v);
                if (PersonHairControlsReady(atom))
                    break;
                yield return new WaitForSeconds(0.25f);
            }

            if (!string.IsNullOrEmpty(uid))
                s_HairApplyByAtomUid.Remove(uid);
        }

        static IEnumerator ApplyAtomWhenReady(Atom atom)
        {
            AppliedValues v = GetValuesForStep(StepIndex);
            for (int i = 0; i < 12; i++)
            {
                if (!Enabled || atom == null) yield break;
                if (!SuperController.singleton.isLoading && !SuperController.singleton.freezeAnimation)
                {
                    var cfg = VPBConfig.Instance;
                    if (atom.type == "Person" && (cfg == null || cfg.PerfApplyHair))
                        SchedulePersonHairApply(atom);
                    if (cfg == null || cfg.PerfApplyMirrors)
                        SetMirrorTextureSize(atom, v.MirrorTexSize);
                    yield break;
                }
                yield return new WaitForSeconds(0.35f);
            }
        }

        static bool PersonHairControlsReady(Atom atom)
        {
            if (atom == null) return true;
            try
            {
                var geometry = atom.GetStorableByID("geometry") as DAZCharacterSelector;
                if (geometry == null || geometry.hairItems == null) return true;

                DAZHairGroup[] items = geometry.hairItems;
                for (int i = 0; i < items.Length; i++)
                {
                    DAZHairGroup item = items[i];
                    if (item == null || !item.active) continue;
                    if (!item.ready) return false;
                    if (item.GetComponentInChildren<HairSimControl>(true) == null)
                        return false;
                }

                return true;
            }
            catch
            {
                return true;
            }
        }

        static IEnumerator WaitForSceneReady()
        {
            var sc = SuperController.singleton;
            if (sc == null) yield break;
            int frames = 0;
            while (sc.isLoading && frames < 600)
            {
                frames++;
                yield return null;
            }
            frames = 0;
            while (sc.freezeAnimation && frames < 120)
            {
                frames++;
                yield return null;
            }
            yield return null;
        }

        static AppliedValues GetValuesForStep(int index)
        {
            int i = VPBConfig.ClampPerfStepIndex(index);
            var s = s_Steps[i];
            return new AppliedValues
            {
                CurveDensity = s.CurveDensity,
                HairMultiplier = s.HairMultiplier,
                MirrorTexSize = s.MirrorTexSize,
            };
        }

        static void ApplyStepImmediate()
        {
            if (!Enabled || s_SuppressApply) return;
            AppliedValues v = GetValuesForStep(StepIndex);
            long writes = s_VerifiedWrites, changed = s_ChangedValues, failures = s_ApplyFailures;
            try
            {
                ApplyGlobalForStep(StepIndex);
                var cfg = VPBConfig.Instance;
                bool applyHair = cfg == null || cfg.PerfApplyHair;
                bool applyMirrors = cfg == null || cfg.PerfApplyMirrors;
                s_WriteTarget = "scene atoms";
                foreach (Atom atom in SuperController.singleton.GetAtoms())
                {
                    if (atom == null) continue;
                    if (atom.type == "Person" && applyHair)
                        ApplyPersonHair(atom, v, false);
                    if (applyMirrors)
                        SetMirrorTextureSize(atom, v.MirrorTexSize, false);
                }
            }
            catch (Exception ex)
            {
                s_ApplyFailures++;
                VPBLogger.Perf.LogError("[VPB.Perf] Quality apply failed; target=" + s_WriteTarget + " | " + ex, showInGame: true);
            }
            finally
            {
                LogQualityOutcome("apply step=" + StepIndex + " requestedHair=" + v.CurveDensity + "x" + v.HairMultiplier
                    + " requestedMirror=" + v.MirrorTexSize, writes, changed, failures, true);
            }
            unchecked { QualityGeneration++; }
        }

        static bool AnyGlobalApplyTarget(VPBConfig cfg)
        {
            if (cfg == null) return false;
            return cfg.PerfApplyRenderScale
                || cfg.PerfApplyMsaa
                || cfg.PerfApplyPixelLightCount
                || cfg.PerfApplySmoothPasses
                || cfg.PerfApplyMirrorReflections
                || cfg.PerfApplyRealtimeReflectionProbes
                || cfg.PerfApplySoftPhysics
                || cfg.PerfApplyGlowEffects;
        }

        static VaMQualityStep GetVaMQualityForStep(int stepIndex)
        {
            int i = VPBConfig.ClampPerfStepIndex(stepIndex);
            string preset = s_VaMQualityPresetByStep[i];
            if (string.Equals(preset, "UltraLow", StringComparison.OrdinalIgnoreCase)) return s_QualityUltraLow;
            if (string.Equals(preset, "Low", StringComparison.OrdinalIgnoreCase)) return s_QualityLow;
            if (string.Equals(preset, "Mid", StringComparison.OrdinalIgnoreCase)) return s_QualityMid;
            if (string.Equals(preset, "High", StringComparison.OrdinalIgnoreCase)) return s_QualityHigh;
            if (string.Equals(preset, "Ultra", StringComparison.OrdinalIgnoreCase)) return s_QualityUltra;
            return s_QualityMax;
        }

        static void ApplyGlobalForStep(int stepIndex)
        {
            var cfg = VPBConfig.Instance;
            if (cfg == null || !AnyGlobalApplyTarget(cfg)) return;
            UserPreferences up = UserPreferences.singleton;
            if (up == null)
            {
                s_ApplyFailures++;
                VPBLogger.Perf.LogWarning("[VPB.Perf] Requested global quality targets were not applied: UserPreferences is unavailable.", showInGame: true);
                return;
            }

            int i = VPBConfig.ClampPerfStepIndex(stepIndex);
            VaMQualityStep q = GetVaMQualityForStep(i);
            if (cfg.PerfApplyRenderScale)
            {
                s_WriteTarget = "global.renderScale";
                var previous = up.renderScale;
                up.renderScale = q.RenderScale;
                RecordQualityWrite(s_WriteTarget, previous, q.RenderScale, up.renderScale);
            }
            if (cfg.PerfApplyMsaa)
            {
                s_WriteTarget = "global.msaaLevel";
                var previous = up.msaaLevel;
                up.msaaLevel = q.MsaaLevel;
                RecordQualityWrite(s_WriteTarget, previous, q.MsaaLevel, up.msaaLevel);
            }
            if (cfg.PerfApplyPixelLightCount)
            {
                s_WriteTarget = "global.pixelLightCount";
                var previous = up.pixelLightCount;
                up.pixelLightCount = q.PixelLightCount;
                RecordQualityWrite(s_WriteTarget, previous, q.PixelLightCount, up.pixelLightCount);
            }
            if (cfg.PerfApplySmoothPasses)
            {
                s_WriteTarget = "global.smoothPasses";
                var previous = up.smoothPasses;
                up.smoothPasses = q.SmoothPasses;
                RecordQualityWrite(s_WriteTarget, previous, q.SmoothPasses, up.smoothPasses);
            }
            if (cfg.PerfApplyMirrorReflections)
            {
                s_WriteTarget = "global.mirrorReflections";
                var previous = up.mirrorReflections;
                up.mirrorReflections = q.MirrorReflections;
                RecordQualityWrite(s_WriteTarget, previous, q.MirrorReflections, up.mirrorReflections);
            }
            if (cfg.PerfApplyRealtimeReflectionProbes)
            {
                s_WriteTarget = "global.realtimeReflectionProbes";
                var previous = up.realtimeReflectionProbes;
                up.realtimeReflectionProbes = q.RealtimeReflectionProbes;
                RecordQualityWrite(s_WriteTarget, previous, q.RealtimeReflectionProbes, up.realtimeReflectionProbes);
            }
            if (cfg.PerfApplySoftPhysics)
            {
                s_WriteTarget = "global.softPhysics";
                var previous = up.softPhysics;
                up.softPhysics = q.SoftPhysics;
                RecordQualityWrite(s_WriteTarget, previous, q.SoftPhysics, up.softPhysics);
            }
            if (cfg.PerfApplyGlowEffects)
            {
                s_WriteTarget = "global.glowEffects";
                var previous = up.glowEffects;
                up.glowEffects = q.GlowEffects;
                RecordQualityWrite(s_WriteTarget, previous, q.GlowEffects, up.glowEffects);
            }
        }

        static void ApplyPersonHair(Atom atom, AppliedValues v, bool reportOutcome = true)
        {
            if (!Enabled || s_SuppressApply || s_AutoEnableAfterSceneLoad || atom == null || atom.type != "Person") return;
            long writes = s_VerifiedWrites, changed = s_ChangedValues, failures = s_ApplyFailures;
            try
            {
                foreach (DAZHairGroup hairGroup in atom.GetComponentsInChildren<DAZHairGroup>(true))
                {
                    HairSimControl hairControl = hairGroup != null ? hairGroup.GetComponentInChildren<HairSimControl>(true) : null;
                    if (hairControl == null) continue;
                    string context = "atom=" + atom.uid + " hair=" + hairGroup.uid;
                    WriteFloatParam(hairControl, "curveDensity", v.CurveDensity, context);
                    WriteFloatParam(hairControl, "hairMultiplier", v.HairMultiplier, context);
                }
            }
            catch (Exception ex)
            {
                s_ApplyFailures++;
                VPBLogger.Perf.LogError("[VPB.Perf] Hair quality apply failed; atom=" + atom.uid + " | " + ex, showInGame: true);
            }
            finally
            {
                if (reportOutcome && (s_ChangedValues != changed || s_ApplyFailures != failures))
                    LogQualityOutcome("hair apply atom=" + atom.uid + " requested=" + v.CurveDensity + "x" + v.HairMultiplier,
                        writes, changed, failures, false);
            }
        }

        static void ApplyMirrorTexture(Atom atom, string textureSize)
        {
            if (!Enabled) return;
            SetMirrorTextureSize(atom, textureSize);
        }

        static void SetMirrorTextureSize(Atom atom, string textureSize, bool reportOutcome = true)
        {
            if (atom == null || string.IsNullOrEmpty(textureSize)) return;
            long writes = s_VerifiedWrites, changed = s_ChangedValues, failures = s_ApplyFailures;
            try
            {
                JSONStorable mirror = atom.GetStorableByID("MirrorRender");
                if (mirror == null) return;
                var ts = mirror.GetStringChooserJSONParam("textureSize");
                if (ts == null)
                {
                    s_ApplyFailures++;
                    VPBLogger.Perf.LogWarning("[VPB.Perf] Mirror quality target missing; atom=" + atom.uid + " param=textureSize", showInGame: true);
                    return;
                }
                string previous = ts.val;
                ts.val = textureSize;
                RecordQualityWrite("atom=" + atom.uid + " mirror.textureSize", previous, textureSize, ts.val);
            }
            catch (Exception ex)
            {
                s_ApplyFailures++;
                VPBLogger.Perf.LogError("[VPB.Perf] Mirror quality write failed; atom=" + atom.uid + " requested=" + textureSize
                    + " | " + ex, showInGame: true);
            }
            finally
            {
                if (reportOutcome && (s_ChangedValues != changed || s_ApplyFailures != failures))
                    LogQualityOutcome("mirror apply atom=" + atom.uid + " requested=" + textureSize,
                        writes, changed, failures, false);
            }
        }

        static void ResetSnapshot()
        {
            s_Snapshot.Captured = false;
            s_Snapshot.Persons.Clear();
            s_Snapshot.Global.Captured = false;
        }

        /// <summary>In-memory baseline for current scene only (restore on Off). Not saved into scene files.</summary>
        static void CaptureSnapshotForCurrentScene(bool resetFirst)
        {
            if (resetFirst)
                ResetSnapshot();
            try
            {
                var cfg = VPBConfig.Instance;
                if (cfg != null && AnyGlobalApplyTarget(cfg))
                    CaptureGlobalSnapshot();

                bool capturePerson = cfg == null || cfg.PerfApplyHair || cfg.PerfApplyMirrors;
                if (capturePerson)
                {
                    foreach (Atom atom in SuperController.singleton.GetAtoms())
                    {
                        if (atom == null || atom.type != "Person") continue;
                        s_Snapshot.Persons.Add(CapturePerson(atom, cfg));
                    }
                }
                s_Snapshot.Captured = s_Snapshot.Persons.Count > 0 || s_Snapshot.Global.Captured;
                if (s_Snapshot.Captured)
                {
                    string sample = GetBaselineHairSample();
                    LogUtil.Log("[VPB.Perf] baseline captured persons=" + s_Snapshot.Persons.Count
                        + " hair=" + CountHairSnapshots() + " global=" + (s_Snapshot.Global.Captured ? "1" : "0")
                        + (string.IsNullOrEmpty(sample) ? "" : " sample=" + sample));
                }
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.Perf] CaptureSnapshot: " + ex.Message);
            }
        }

        static int CountHairSnapshots()
        {
            int n = 0;
            foreach (VpbPersonPerfSnapshot p in s_Snapshot.Persons)
                if (p != null && p.Hair != null) n += p.Hair.Count;
            return n;
        }

        static string GetBaselineHairSample()
        {
            foreach (VpbPersonPerfSnapshot p in s_Snapshot.Persons)
            {
                if (p == null || p.Hair == null || p.Hair.Count == 0) continue;
                VpbHairPerfSnapshot h = p.Hair[0];
                if (h == null) continue;
                return h.CurveDensity.ToString("0.##") + "x" + h.HairMultiplier.ToString("0.##");
            }
            return null;
        }

        static void CaptureGlobalSnapshot()
        {
            UserPreferences up = UserPreferences.singleton;
            if (up == null) return;
            var g = s_Snapshot.Global;
            g.RenderScale = up.renderScale;
            g.MsaaLevel = up.msaaLevel;
            g.PixelLightCount = up.pixelLightCount;
            g.ShaderLod = (int)up.shaderLOD;
            g.SmoothPasses = up.smoothPasses;
            g.MirrorReflections = up.mirrorReflections;
            g.RealtimeReflectionProbes = up.realtimeReflectionProbes;
            g.SoftPhysics = up.softPhysics;
            g.GlowEffects = (int)up.glowEffects;
            g.Captured = true;
        }

        static VpbPersonPerfSnapshot CapturePerson(Atom atom, VPBConfig cfg)
        {
            var snap = new VpbPersonPerfSnapshot { AtomUid = atom.uid };
            bool captureHair = cfg == null || cfg.PerfApplyHair;
            bool captureMirrors = cfg == null || cfg.PerfApplyMirrors;

            if (captureHair)
            {
                try
                {
                    foreach (DAZHairGroup hairGroup in atom.GetComponentsInChildren<DAZHairGroup>(true))
                    {
                        HairSimControl hc = hairGroup != null ? hairGroup.GetComponentInChildren<HairSimControl>(true) : null;
                        if (hc == null) continue;
                        var h = new VpbHairPerfSnapshot
                        {
                            HairItemUid = hairGroup.uid,
                            ControlUid = hc.name,
                        };
                        h.CurveDensity = ReadFloat(hc, "curveDensity", h.CurveDensity);
                        h.HairMultiplier = ReadFloat(hc, "hairMultiplier", h.HairMultiplier);
                        snap.Hair.Add(h);
                    }
                }
                catch { }
            }

            if (captureMirrors)
            {
                try
                {
                    JSONStorable mirror = atom.GetStorableByID("MirrorRender");
                    if (mirror != null)
                    {
                        snap.HasMirrorRender = true;
                        var ts = mirror.GetStringChooserJSONParam("textureSize");
                        if (ts != null) snap.MirrorTextureSize = ts.val;
                    }
                }
                catch { }
            }

            return snap;
        }

        static float ReadFloat(JSONStorable storable, string param, float fallback)
        {
            try
            {
                var f = storable.GetFloatJSONParam(param);
                if (f != null) return f.val;
            }
            catch { }
            return fallback;
        }

        static void RestoreSnapshot()
        {
            if (!s_Snapshot.Captured) return;
            long writes = s_VerifiedWrites, changed = s_ChangedValues, failures = s_ApplyFailures;
            try
            {
                if (s_Snapshot.Global.Captured)
                    RestoreGlobalSnapshot();
                foreach (VpbPersonPerfSnapshot ps in s_Snapshot.Persons)
                    RestorePerson(ps);
            }
            catch (Exception ex)
            {
                s_ApplyFailures++;
                VPBLogger.Perf.LogError("[VPB.Perf] Quality restore failed; target=" + s_WriteTarget + " | " + ex, showInGame: true);
            }
            finally
            {
                LogQualityOutcome("restore", writes, changed, failures, true);
                s_Snapshot.Captured = false;
                s_Snapshot.Persons.Clear();
                s_Snapshot.Global.Captured = false;
                s_BaselineCaptured = false;
                unchecked { QualityGeneration++; }
            }
        }

        static void RestoreGlobalSnapshot()
        {
            UserPreferences up = UserPreferences.singleton;
            var g = s_Snapshot.Global;
            if (!g.Captured) return;
            if (up == null)
            {
                s_ApplyFailures++;
                VPBLogger.Perf.LogWarning("[VPB.Perf] Global quality baseline was not restored: UserPreferences is unavailable.", showInGame: true);
                return;
            }
            try
            {
                s_WriteTarget = "global.renderScale";
                var previousRenderScale = up.renderScale;
                up.renderScale = g.RenderScale;
                RecordQualityWrite(s_WriteTarget, previousRenderScale, g.RenderScale, up.renderScale);
                s_WriteTarget = "global.msaaLevel";
                var previousMsaaLevel = up.msaaLevel;
                up.msaaLevel = g.MsaaLevel;
                RecordQualityWrite(s_WriteTarget, previousMsaaLevel, g.MsaaLevel, up.msaaLevel);
                s_WriteTarget = "global.pixelLightCount";
                var previousPixelLightCount = up.pixelLightCount;
                up.pixelLightCount = g.PixelLightCount;
                RecordQualityWrite(s_WriteTarget, previousPixelLightCount, g.PixelLightCount, up.pixelLightCount);
                s_WriteTarget = "global.shaderLOD";
                var previousShaderLod = up.shaderLOD;
                up.shaderLOD = (UserPreferences.ShaderLOD)g.ShaderLod;
                RecordQualityWrite(s_WriteTarget, previousShaderLod, (UserPreferences.ShaderLOD)g.ShaderLod, up.shaderLOD);
                s_WriteTarget = "global.smoothPasses";
                var previousSmoothPasses = up.smoothPasses;
                up.smoothPasses = g.SmoothPasses;
                RecordQualityWrite(s_WriteTarget, previousSmoothPasses, g.SmoothPasses, up.smoothPasses);
                s_WriteTarget = "global.mirrorReflections";
                var previousMirrorReflections = up.mirrorReflections;
                up.mirrorReflections = g.MirrorReflections;
                RecordQualityWrite(s_WriteTarget, previousMirrorReflections, g.MirrorReflections, up.mirrorReflections);
                s_WriteTarget = "global.realtimeReflectionProbes";
                var previousRealtimeReflectionProbes = up.realtimeReflectionProbes;
                up.realtimeReflectionProbes = g.RealtimeReflectionProbes;
                RecordQualityWrite(s_WriteTarget, previousRealtimeReflectionProbes, g.RealtimeReflectionProbes, up.realtimeReflectionProbes);
                s_WriteTarget = "global.softPhysics";
                var previousSoftPhysics = up.softPhysics;
                up.softPhysics = g.SoftPhysics;
                RecordQualityWrite(s_WriteTarget, previousSoftPhysics, g.SoftPhysics, up.softPhysics);
                s_WriteTarget = "global.glowEffects";
                var previousGlowEffects = up.glowEffects;
                up.glowEffects = (UserPreferences.GlowEffectsLevel)g.GlowEffects;
                RecordQualityWrite(s_WriteTarget, previousGlowEffects, (UserPreferences.GlowEffectsLevel)g.GlowEffects, up.glowEffects);
            }
            catch (Exception ex)
            {
                s_ApplyFailures++;
                VPBLogger.Perf.LogError("[VPB.Perf] Global quality restore failed; target=" + s_WriteTarget + " | " + ex, showInGame: true);
            }
        }

        static void RestorePerson(VpbPersonPerfSnapshot ps)
        {
            if (ps == null || string.IsNullOrEmpty(ps.AtomUid)) return;
            Atom atom = SuperController.singleton.GetAtomByUid(ps.AtomUid);
            if (atom == null) return;

            try
            {
                foreach (VpbHairPerfSnapshot h in ps.Hair)
                {
                    HairSimControl hc = FindHairControl(atom, h);
                    if (hc == null) continue;
                    string context = "restore atom=" + atom.uid + " hair=" + h.HairItemUid;
                    WriteFloatParam(hc, "curveDensity", h.CurveDensity, context);
                    WriteFloatParam(hc, "hairMultiplier", h.HairMultiplier, context);
                }
            }
            catch (Exception ex)
            {
                s_ApplyFailures++;
                VPBLogger.Perf.LogError("[VPB.Perf] Person quality restore failed; atom=" + ps.AtomUid + " | " + ex, showInGame: true);
            }

            if (ps.HasMirrorRender && !string.IsNullOrEmpty(ps.MirrorTextureSize))
                SetMirrorTextureSize(atom, ps.MirrorTextureSize, false);
        }

        static HairSimControl FindHairControl(Atom atom, VpbHairPerfSnapshot h)
        {
            if (atom == null || h == null) return null;
            foreach (DAZHairGroup hairGroup in atom.GetComponentsInChildren<DAZHairGroup>(true))
            {
                if (hairGroup == null) continue;
                if (!string.IsNullOrEmpty(h.HairItemUid)
                    && !string.Equals(hairGroup.uid, h.HairItemUid, StringComparison.Ordinal))
                    continue;
                if (string.IsNullOrEmpty(h.HairItemUid)
                    && !string.IsNullOrEmpty(h.ControlUid))
                {
                    HairSimControl byName = hairGroup.GetComponentInChildren<HairSimControl>(true);
                    if (byName == null || byName.name != h.ControlUid) continue;
                }
                HairSimControl hc = hairGroup.GetComponentInChildren<HairSimControl>(true);
                if (hc != null) return hc;
            }
            return null;
        }

        static void WriteFloatParam(JSONStorable storable, string param, float value, string context)
        {
            if (storable == null) return;
            JSONStorableFloat field = null;
            float previous = 0f;
            Exception writeError = null;
            try
            {
                field = storable.GetFloatJSONParam(param);
                if (field != null)
                {
                    previous = field.val;
                    field.val = value;
                }
            }
            catch (Exception ex) { writeError = ex; }
            try { storable.SetFloatParamValue(param, value); }
            catch (Exception ex)
            {
                s_ApplyFailures++;
                VPBLogger.Perf.LogError("[VPB.Perf] Quality write failed; " + context + " param=" + param
                    + " requested=" + value + " | " + ex, showInGame: true);
            }
            if (writeError != null)
            {
                s_ApplyFailures++;
                VPBLogger.Perf.LogError("[VPB.Perf] Initial quality write failed; fallback attempted; " + context
                    + " param=" + param + " requested=" + value + " | " + writeError, showInGame: true);
            }
            if (field == null)
            {
                s_ApplyFailures++;
                VPBLogger.Perf.LogWarning("[VPB.Perf] Quality write could not be verified; " + context
                    + " param=" + param + " requested=" + value + " target unavailable.", showInGame: true);
                return;
            }
            RecordQualityWrite(context + " param=" + param, previous, value, field.val);
        }

        static void RecordQualityWrite(string target, object previous, object requested, object actual)
        {
            if (!Equals(requested, actual))
            {
                s_ApplyFailures++;
                VPBLogger.Perf.LogWarning("[VPB.Perf] Quality readback differs; " + target
                    + " requested=" + requested + " actual=" + actual, showInGame: true);
                return;
            }
            s_VerifiedWrites++;
            if (!Equals(previous, actual)) s_ChangedValues++;
        }

        static void LogQualityOutcome(string operation, long writes, long changed, long failures, bool includeGlobal)
        {
            try
            {
                string global = "";
                if (includeGlobal)
                {
                    var cfg = VPBConfig.Instance;
                    UserPreferences up = UserPreferences.singleton;
                    global = " configuredTargets[hair/mirror/render/msaa/lights/smooth/reflections/probes/soft/glow]="
                        + (cfg == null ? "<unavailable>" : cfg.PerfApplyHair + "/" + cfg.PerfApplyMirrors + "/"
                            + cfg.PerfApplyRenderScale + "/" + cfg.PerfApplyMsaa + "/" + cfg.PerfApplyPixelLightCount + "/"
                            + cfg.PerfApplySmoothPasses + "/" + cfg.PerfApplyMirrorReflections + "/"
                            + cfg.PerfApplyRealtimeReflectionProbes + "/" + cfg.PerfApplySoftPhysics + "/" + cfg.PerfApplyGlowEffects);
                    if (up != null)
                        global += " observedGlobal[render/msaa/lights/shader/smooth/reflections/probes/soft/glow]="
                            + up.renderScale + "/" + up.msaaLevel + "/" + up.pixelLightCount + "/" + up.shaderLOD + "/" + up.smoothPasses + "/"
                            + up.mirrorReflections + "/" + up.realtimeReflectionProbes + "/" + up.softPhysics + "/" + up.glowEffects;
                }
                VPBLogger.Perf.LogMessage("[VPB.Perf] Quality " + operation
                    + " verifiedWrites=" + (s_VerifiedWrites - writes) + " changed=" + (s_ChangedValues - changed)
                    + " failures=" + (s_ApplyFailures - failures) + global, showInGame: true);
            }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogError("[VPB.Perf] Quality result reporting failed; operation=" + operation + " | " + ex, showInGame: true);
            }
        }

        static void PersistSettings()
        {
            try
            {
                var cfg = VPBConfig.Instance;
                if (cfg == null) return;
                cfg.PerfModeEnabled = Enabled || s_AutoEnableAfterSceneLoad;
                cfg.PerfStepIndex = StepIndex;
                int max = Math.Max(0, StepCount - 1);
                cfg.PerfBlend = max > 0 ? (float)StepIndex / (float)max : 0f;
                cfg.Save(false, false);
            }
            catch { }
        }

        static void NotifyStatus()
        {
            try
            {
                string msg = Enabled
                    ? string.Format(
                        VPBTranslation.T("gallery.perf.status_on", "Quality level {0} of {1}"),
                        StepIndex,
                        StepIndexMax())
                    : VPBTranslation.T("gallery.perf.status_off", "Quality off");
                if (Gallery.singleton == null || Gallery.singleton.Panels == null) return;
                foreach (GalleryPanel panel in Gallery.singleton.Panels)
                {
                    if (panel == null) continue;
                    panel.ShowTemporaryStatus(msg, 2f);
                    break;
                }
            }
            catch { }
        }

        static void WarnGiveMeFpsConflictOnce()
        {
            if (s_GiveMeFpsWarned) return;
            try
            {
                var inst = Settings.Instance;
                if (inst == null || inst.PerfDetectGiveMeFpsConflict == null || !inst.PerfDetectGiveMeFpsConflict.Value)
                    return;
            }
            catch { return; }

            try
            {
                var sc = SuperController.singleton;
                if (sc == null) return;
                MVRPluginManager pm = sc.GetComponentInChildren<MVRPluginManager>();
                if (pm == null) return;
                foreach (MVRScript script in pm.GetComponentsInChildren<MVRScript>(true))
                {
                    if (script == null || script.name == null) continue;
                    if (script.name.IndexOf("GiveMeFPS", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    s_GiveMeFpsWarned = true;
                    LogUtil.LogWarning("[VPB.Perf] GiveMeFPS detected — may fight hair/mirror tuning.");
                    return;
                }
            }
            catch { }
        }
    }
}
