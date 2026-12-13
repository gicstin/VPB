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

        /// <summary>
        /// VPB's own frame rate: rendered frames counted over half a second of real time
        /// (<see cref="VpbFrameRate"/>, ticked by VamHookPlugin.Update). deltaTime can read VaM's fixed
        /// loop cadence (a flat 72) instead.
        /// </summary>
        internal static float CurrentFps { get { return VpbFrameRate.Current; } }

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

        internal const string MeasureDescription =
            "Read VPB's performance readings; nothing is changed. snapshot: memory (managed, Unity, process "
            + "working set), VPB's image caches and queues, and fps: the frames VPB counted in its last half "
            + "second, so one long frame drags a single reading down (vam_health's fps is a longer average); "
            + "read it several times before trusting it. last_scene_load: the "
            + "last finished scene load (its serial, total time, phases, frame times, memory change, and the "
            + "phase profile when load profiling was on) and whether a load is running now; compare serials "
            + "to tell a new load from an old one. quality: VPB's quality mode (on/off, step, the step table, "
            + "what it applies to) and whether load profiling is on.";

        internal static void DeclareMeasure(Func<string, VamMcpTools.ToolBuilder> tool)
        {
            Measure.Declare(tool(MeasureTool)
                .Title("Measure VaM performance as VPB sees it")
                .Description(MeasureDescription)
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
            c["enabled"].AsBool = QualityOn();
            // After a scene load VPB turns the mode on itself once the scene settles.
            if (QualityAutoEnablePending()) c["autoEnablePending"].AsBool = true;
            c["step"].AsInt = QualityStep();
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
            c["loadProfiling"] = LoadProfiling();
            return c;
        }

        // ---- tune_performance ----

        internal const string TuneTool = "tune_performance";
        private const int ApplyWaitSteps = 200;
        private static readonly string[] TuneArgs = { "enabled", "step", "persist", "on" };

        internal static Func<bool> QualityOn = () => VpbPerfController.Enabled;
        internal static Func<int> QualityStep = () => VpbPerfController.StepIndex;
        internal static Func<int> QualityGeneration = () => VpbPerfController.QualityGeneration;
        internal static Action<bool, bool> SetQualityOn = (on, persist) => VpbPerfController.SetEnabled(on, persist, false);
        internal static Action<int, bool> SetQualityStep = (step, persist) => VpbPerfController.SetStepIndex(step, persist, true, false);
        /// <summary>After a scene load VPB turns the mode on itself once the scene settles (and saves it).</summary>
        internal static Func<bool> QualityAutoEnablePending = () => VpbPerfController.IsAutoEnablePending;
        internal static Action<bool> CancelQualityAutoEnable = persist => VpbPerfController.CancelAutoEnableAfterSceneLoad(persist, false);

        internal const string TuneDescription =
            "Change VPB's quality mode. set: turn it on or off and/or pick a step (0 = most "
            + "frames, 9 = best looking; measure_performance quality lists what each step does); off: turn it "
            + "off, putting the scene's own values back (it also cancels VPB turning the mode back on after a "
            + "scene load). The call waits until VPB has applied the change, or returns pending:true. Without "
            + "persist:true a change lasts until the next scene load, when VPB goes back to its saved setting; "
            + "VPB's own config is written only with persist:true, but its global targets "
            + "write VaM's own preferences (render scale, MSAA, ...) whenever the mode applies. "
            + "profile_next_load: turn VPB's scene-load phase profiler on or off for this session only. "
            + VpbMcpPackages.OneJob;

        private static readonly VpbMcpModeTool Tune = new VpbMcpModeTool(TuneTool, new[]
        {
            new VpbMcpModeTool.Mode("set", None, new[] { "enabled", "step", "persist" }, (Func<VamMcpTools.Args, VamMcpTools.Job>)StartSet),
            new VpbMcpModeTool.Mode("off", None, new[] { "persist" },
                (Func<VamMcpTools.Args, VamMcpTools.Job>)(a => StartChange(false, QualityStep(), Persist(a)))),
            M("profile_next_load", new[] { "on" }, None, ProfileNextLoad),
        }, TuneArgs, TuneValueProblem);

        internal static void DeclareTune(Func<string, VamMcpTools.ToolBuilder> tool)
        {
            Tune.Declare(tool(TuneTool)
                .Title("Set VPB's quality mode and load profiling")
                .Description(TuneDescription)
                .Mutate(), TuneArgType, TuneArgDescription, OutputSchemaOf(TuneTool));
        }

        internal static VamMcpTools.Result RunTune(VamMcpTools.Args a) { return Tune.Run(a); }

        private static int TuneArgType(string arg)
        {
            return arg == "step" ? VamMcpTools.ArgType.Integer : VamMcpTools.ArgType.Boolean;
        }

        private static string TuneArgDescription(string arg)
        {
            switch (arg)
            {
                case "enabled": return "set: true turns the quality mode on, false turns it off.";
                case "step": return "set: the quality step, 0 to 9 (0 = most frames, 9 = best looking).";
                case "persist": return "set / off: also save to VPB's config so it holds after a restart (default false).";
                case "on": return "profile_next_load: true profiles scene loads, false stops.";
                default: return "";
            }
        }

        private static string TuneValueProblem(string arg, VamMcpTools.Args a)
        {
            string v = a.Node(arg).Value;
            if (arg == "step")
            {
                int s;
                int max = VpbPerfController.StepCount - 1;
                return int.TryParse(v, out s) && s >= 0 && s <= max ? null : "'step' must be 0 to " + max + " (got '" + v + "')";
            }
            return v == "true" || v == "false" ? null : "'" + arg + "' must be true or false";
        }

        private static bool Persist(VamMcpTools.Args a) { return a.Has("persist") && a.Bool("persist"); }

        private static VamMcpTools.Job StartSet(VamMcpTools.Args a)
        {
            if (!a.Has("enabled") && !a.Has("step"))
                return new VpbMcpModeTool.DoneJob(VamMcpTools.Error("set needs 'enabled', 'step' or both"));
            int step = a.Has("step") ? a.Int("step") : QualityStep();
            bool persist = Persist(a);
            if (!a.Has("enabled") && !QualityOn() && QualityAutoEnablePending())
            {
                // VPB will turn the mode on once the scene settles: a step-only set moves the step and
                // leaves that alone, as VPB's footer +/- does (only an explicit off cancels it).
                JSONClass previous = QualityState();
                bool moved = QualityStep() != step;
                if (moved) SetQualityStep(step, persist);
                return new VpbMcpModeTool.DoneJob(VamMcpTools.Ok(TuneResult(moved, previous, QualityState(), persist && moved, false)));
            }
            bool on = a.Has("enabled") ? a.Bool("enabled") : QualityOn();
            return StartChange(on, step, persist);
        }

        /// <summary>
        /// Asks VPB for one quality state. A request VPB already meets returns at once, unchanged.
        /// Turning off finishes inside VPB's call; turning on or moving the step while on waits for
        /// VPB's apply (it waits for the scene first) to advance QualityGeneration.
        /// </summary>
        private static VamMcpTools.Job StartChange(bool on, int step, bool persist)
        {
            JSONClass previous = QualityState();
            bool wasOn = QualityOn();
            // After a scene load VPB turns the mode on (and saves it) once the scene settles: an off in
            // that window must cancel it, or it reads "already off" and is overridden moments later.
            if (!on && !wasOn && QualityAutoEnablePending())
            {
                CancelQualityAutoEnable(persist);
                if (QualityStep() != step) SetQualityStep(step, persist);
                return new VpbMcpModeTool.DoneJob(VamMcpTools.Ok(TuneResult(true, previous, QualityState(), persist, false)));
            }
            if (wasOn == on && QualityStep() == step)
            {
                if (persist) SetQualityOn(on, true); // VPB saves both values; nothing is applied
                return new VpbMcpModeTool.DoneJob(VamMcpTools.Ok(TuneResult(false, previous, previous, persist, false)));
            }
            int gen = QualityGeneration();
            if (on)
            {
                if (QualityStep() != step) SetQualityStep(step, persist);
                if (!wasOn) SetQualityOn(true, persist);
            }
            else
            {
                if (wasOn) SetQualityOn(false, persist);
                if (QualityStep() != step) SetQualityStep(step, persist);
            }
            return new ApplyJob(previous, gen, on, persist);
        }

        private sealed class ApplyJob : VamMcpTools.Job
        {
            private readonly JSONClass m_Previous;
            private readonly int m_Gen;
            private readonly bool m_On, m_Persist;
            private int m_Steps;

            public ApplyJob(JSONClass previous, int gen, bool on, bool persist)
            {
                m_Previous = previous;
                m_Gen = gen;
                m_On = on;
                m_Persist = persist;
            }

            public override int MaxSteps { get { return ApplyWaitSteps + 10; } }

            public override VamMcpTools.Result Step()
            {
                m_Steps++;
                // Off restores inside VPB's call; nothing is applied while the mode stays off.
                bool landed = QualityGeneration() != m_Gen || !m_On || !QualityOn();
                if (!landed && m_Steps < ApplyWaitSteps) return null;
                return VamMcpTools.Ok(TuneResult(true, m_Previous, QualityState(), m_Persist, !landed));
            }
        }

        private static JSONClass TuneResult(bool changed, JSONClass previous, JSONClass now, bool persisted, bool pending)
        {
            var c = new JSONClass();
            c["changed"].AsBool = changed;
            c["previous"] = previous;
            c["now"] = now;
            var targets = GlobalTargets();
            c["globalTargets"] = targets;
            c["persisted"].AsBool = persisted;
            if (pending) c["pending"].AsBool = true;
            if (targets.Count > 0)
                c["warning"] = "While the mode is on, VPB writes these to VaM's own preferences, which VaM saves itself: "
                    + "they can outlive this session even with persist false. Turning the mode off puts the scene's values back.";
            return c;
        }

        /// <summary>The VaM preferences VPB's quality mode writes, from its PerfApply* settings.</summary>
        private static JSONArray GlobalTargets()
        {
            var a = new JSONArray();
            VPBConfig cfg = VPBConfig.Instance;
            if (cfg == null) return a;
            if (cfg.PerfApplyRenderScale) a.Add("renderScale");
            if (cfg.PerfApplyMsaa) a.Add("msaa");
            if (cfg.PerfApplyPixelLightCount) a.Add("pixelLights");
            if (cfg.PerfApplySmoothPasses) a.Add("smoothPasses");
            if (cfg.PerfApplyMirrorReflections) a.Add("mirrorReflections");
            if (cfg.PerfApplyRealtimeReflectionProbes) a.Add("reflectionProbes");
            if (cfg.PerfApplySoftPhysics) a.Add("softPhysics");
            if (cfg.PerfApplyGlowEffects) a.Add("glow");
            return a;
        }

        private static VamMcpTools.Result ProfileNextLoad(VamMcpTools.Args a)
        {
            JSONClass previous = LoadProfiling();
            VamSceneLoadPhaseProfiler.Enabled = a.Bool("on");
            var c = new JSONClass();
            c["changed"].AsBool = previous["live"].AsBool != VamSceneLoadPhaseProfiler.Enabled;
            c["previous"] = previous;
            c["now"] = LoadProfiling();
            c["note"] = "For this session, until VPB's settings are applied again; VPB's saved "
                + "'profile scene phases' setting is unchanged.";
            return VamMcpTools.Ok(c);
        }

        private static JSONClass LoadProfiling()
        {
            var prof = new JSONClass();
            prof["live"].AsBool = VamSceneLoadPhaseProfiler.Enabled;
            Settings s = Settings.Instance;
            if (s != null && s.LoadProfileScenePhases != null) prof["saved"].AsBool = s.LoadProfileScenePhases.Value;
            return prof;
        }

        internal static string OutputSchemaOf(string tool)
        {
            const string S = VpbMcpTagTools.SchemaString, I = VpbMcpTagTools.SchemaInteger,
                B = VpbMcpTagTools.SchemaBoolean;
            const string N = "{\"type\":\"number\"}";
            // Maps name their values' type: vam-mcp converts VPB's string-encoded numbers only where
            // the schema types them (additionalProperties for a map with VPB's own keys).
            const string NumMap = "{\"type\":\"object\",\"additionalProperties\":{\"type\":\"number\"}}";
            const string BoolMap = "{\"type\":\"object\",\"additionalProperties\":{\"type\":\"boolean\"}}";
            string steps = VpbMcpTagTools.Arr(VpbMcpTagTools.Obj("step", I, "hairCurveDensity", N, "hairMultiplier", N,
                "mirrorTextureSize", S, "vamQuality", S));
            string profiling = VpbMcpTagTools.Obj("live", B, "saved", B);
            if (tool == MeasureTool)
                return VpbMcpTagTools.Obj(
                    "memory", NumMap, "caches", NumMap, "queues", NumMap, "packages", I, "galleryPanels", I, "fps", N,
                    "serial", I, "none", B, "inProgress", B, "scene", S, "totalMs", N,
                    "phases", NumMap, "frames", NumMap,
                    "profile", VpbMcpTagTools.Obj("totalMs", N, "phasesMs", NumMap, "slowFrames", I),
                    "enabled", B, "autoEnablePending", B, "step", I, "sceneValuesSaved", B, "steps", steps,
                    "targets", BoolMap, "loadProfiling", profiling);
            if (tool == TuneTool)
            {
                // previous / now: the quality state (set, off) or the profiler's {live, saved}.
                string state = VpbMcpTagTools.Obj("enabled", B, "autoEnablePending", B, "step", I, "sceneValuesSaved", B, "steps", steps,
                    "targets", BoolMap, "loadProfiling", profiling, "live", B, "saved", B);
                return VpbMcpTagTools.Obj(
                    "changed", B, "previous", state, "now", state, "globalTargets", VpbMcpTagTools.StringList,
                    "persisted", B, "pending", B, "warning", S, "note", S);
            }
            return null;
        }
    }
}
