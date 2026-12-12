using System;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>
    /// measure_performance: VPB's own readings of memory, frame rate, the last scene load and its
    /// quality mode. Reading never changes a logging or quality setting.
    /// </summary>
    internal static class VpbMcpPerformance
    {
        internal const string MeasureTool = "measure_performance";
        private static readonly string[] None = VpbMcpModeTool.None;

        internal static Func<SceneLoadRecord> LastLoad = () => LogUtil.LastSceneLoad;
        internal static Func<bool> LoadInProgress = () => LogUtil.SceneLoadInProgress;
        internal static Func<JSONClass> Snapshot = () => SnapshotJson(VpbPerfTelemetry.ToJson(VpbPerfTelemetry.Capture()), CurrentFps);

        // VPB keeps no frame rate of its own: the host feeds every frame's time here.
        private static float s_FrameMsAvg = -1f;

        internal static void NoteFrame(float seconds)
        {
            if (seconds <= 0f) return;
            float ms = seconds * 1000f;
            s_FrameMsAvg = s_FrameMsAvg < 0f ? ms : s_FrameMsAvg * 0.9f + ms * 0.1f;
        }

        /// <summary>Smoothed frames per second (about the last 10 frames); 0 before the first frame.</summary>
        internal static float CurrentFps { get { return s_FrameMsAvg > 0f ? 1000f / s_FrameMsAvg : 0f; } }

        private static VpbMcpModeTool.Mode M(string name, string[] required, string[] optional, Func<VamMcpTools.Args, VamMcpTools.Result> run)
        {
            return new VpbMcpModeTool.Mode(name, required, optional, run);
        }

        private static readonly VpbMcpModeTool Measure = new VpbMcpModeTool(MeasureTool, new[]
        {
            M("snapshot", None, None, a => VamMcpTools.Ok(Snapshot())),
            M("last_scene_load", None, None, a => LastSceneLoad()),
            M("quality", None, None, a => VamMcpTools.Ok(QualityState())),
        }, None, null);

        internal static void DeclareMeasure(Func<string, VamMcpTools.ToolBuilder> tool)
        {
            Measure.Declare(tool(MeasureTool)
                .Title("Measure VaM performance as VPB sees it")
                .Description(
                    "Read VPB's performance readings; nothing is changed. snapshot: memory (managed, Unity, process "
                    + "working set), VPB's image caches and queues, and the current frame rate. last_scene_load: the "
                    + "last finished scene load (its serial, total time, phases, frame times, memory change, and the "
                    + "phase profile when load profiling was on) and whether a load is running now; compare serials "
                    + "to tell a new load from an old one. quality: VPB's quality mode (on/off, step, the step table, "
                    + "what it applies to) and whether load profiling is on.")
                .Read(), a => VamMcpTools.ArgType.String, a => "", OutputSchemaOf(MeasureTool));
        }

        internal static VamMcpTools.Result RunMeasure(VamMcpTools.Args a) { return Measure.Run(a); }

        internal static JSONClass SnapshotJson(JSONClass telemetry, float fps)
        {
            JSONClass j = telemetry ?? new JSONClass();
            if (fps > 0f) j["fps"].AsDouble = Math.Round(fps, 2);
            return j;
        }

        private static VamMcpTools.Result LastSceneLoad()
        {
            SceneLoadRecord r = LastLoad();
            var c = new JSONClass();
            c["inProgress"].AsBool = LoadInProgress();
            if (r == null)
            {
                c["serial"].AsInt = 0;
                c["none"].AsBool = true;
                return VamMcpTools.Ok(c);
            }
            c["serial"].AsInt = r.Serial;
            c["scene"] = r.Scene ?? "";
            c["totalMs"].AsDouble = Math.Round(r.TotalMs, 2);
            if (r.Phases != null) c["phases"] = r.Phases;
            if (r.Frames != null) c["frames"] = r.Frames;
            if (r.Memory != null) c["memory"] = r.Memory;
            if (r.Profile != null) c["profile"] = r.Profile;
            return VamMcpTools.Ok(c);
        }

        internal static JSONClass QualityState()
        {
            var c = new JSONClass();
            c["enabled"].AsBool = VpbPerfController.Enabled;
            c["step"].AsInt = VpbPerfController.StepIndex;
            c["sceneValuesSaved"].AsBool = VpbPerfController.SceneValuesCaptured;
            var steps = new JSONArray();
            for (int i = 0; i < VpbPerfController.StepCount; i++)
            {
                float curve, hair;
                string mirror, vam;
                VpbPerfController.DescribeStep(i, out curve, out hair, out mirror, out vam);
                var s = new JSONClass();
                s["step"].AsInt = i;
                s["hairCurveDensity"].AsDouble = curve;
                s["hairMultiplier"].AsDouble = hair;
                s["mirrorTextureSize"] = mirror;
                s["vamQuality"] = vam;
                steps.Add(s);
            }
            c["steps"] = steps;
            VPBConfig cfg = VPBConfig.Instance;
            if (cfg != null)
            {
                var t = new JSONClass();
                t["hair"].AsBool = cfg.PerfApplyHair;
                t["mirrors"].AsBool = cfg.PerfApplyMirrors;
                t["renderScale"].AsBool = cfg.PerfApplyRenderScale;
                t["msaa"].AsBool = cfg.PerfApplyMsaa;
                t["pixelLights"].AsBool = cfg.PerfApplyPixelLightCount;
                t["smoothPasses"].AsBool = cfg.PerfApplySmoothPasses;
                t["mirrorReflections"].AsBool = cfg.PerfApplyMirrorReflections;
                t["reflectionProbes"].AsBool = cfg.PerfApplyRealtimeReflectionProbes;
                t["softPhysics"].AsBool = cfg.PerfApplySoftPhysics;
                t["glow"].AsBool = cfg.PerfApplyGlowEffects;
                c["targets"] = t;
            }
            var prof = new JSONClass();
            prof["live"].AsBool = VamSceneLoadPhaseProfiler.Enabled;
            Settings s2 = Settings.Instance;
            if (s2 != null && s2.LoadProfileScenePhases != null) prof["saved"].AsBool = s2.LoadProfileScenePhases.Value;
            c["loadProfiling"] = prof;
            return c;
        }

        internal static string OutputSchemaOf(string tool)
        {
            const string S = VpbMcpTagTools.SchemaString, I = VpbMcpTagTools.SchemaInteger,
                B = VpbMcpTagTools.SchemaBoolean, A = VpbMcpTagTools.SchemaAny;
            const string N = "{\"type\":\"number\"}";
            if (tool == MeasureTool)
                return VpbMcpTagTools.Obj(
                    "memory", A, "caches", A, "queues", A, "packages", I, "galleryPanels", I, "fps", N,
                    "serial", I, "none", B, "inProgress", B, "scene", S, "totalMs", N,
                    "phases", A, "frames", A, "profile", A,
                    "enabled", B, "step", I, "sceneValuesSaved", B,
                    "steps", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("step", I, "hairCurveDensity", N, "hairMultiplier", N,
                        "mirrorTextureSize", S, "vamQuality", S)),
                    "targets", A, "loadProfiling", VpbMcpTagTools.Obj("live", B, "saved", B));
            return null;
        }
    }
}
