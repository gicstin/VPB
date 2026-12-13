using System;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class McpPerformanceToolsTests
    {
        public McpPerformanceToolsTests(VamFixture vam) { }

        private static VamMcpTools.Result Call(string json)
        {
            return VpbMcpPerformance.RunMeasure(new VamMcpTools.Args((JSONClass)JSON.Parse(json)));
        }

        private static JSONNode Ok(string json)
        {
            return McpResultCheck.Ok((t, j) => Call(j), VpbMcpPerformance.OutputSchemaOf, VpbMcpPerformance.MeasureTool, json);
        }

        private sealed class Swap : IDisposable
        {
            private readonly Func<SceneLoadRecord> _last = VpbMcpPerformance.LastLoad;
            private readonly Func<bool> _busy = VpbMcpPerformance.LoadInProgress;
            private readonly Func<JSONClass> _snap = VpbMcpPerformance.Snapshot;
            private readonly SceneLoadRecord _lastRecord = LogUtil.LastSceneLoad;
            private readonly SceneLoadRecord _pendingRecord = LogUtil.PendingSceneLoad;
            // A test notes into a fresh pending record, so VPB's own one is put back untouched.
            public Swap() { LogUtil.RestoreSceneLoadRecords(_lastRecord, new SceneLoadRecord()); }
            public void Dispose()
            {
                LogUtil.RestoreSceneLoadRecords(_lastRecord, _pendingRecord);
                VpbMcpPerformance.LastLoad = _last;
                VpbMcpPerformance.LoadInProgress = _busy;
                VpbMcpPerformance.Snapshot = _snap;
            }
        }

        [Fact]
        public void Scene_load_total_line_is_byte_identical()
        {
            // The line as VPB's session log holds it (BepInEx/VPB/logs): vam-mcp's
            // vam_adapter_vpb_load_stats parses this line, so its bytes must never change.
            Assert.Equal(
                "SCENE_LOAD_TOTAL AutoEnd.NotLoading+ImagesIdleWindow | Saves/scene/Example.json | 16837.04ms",
                LogUtil.FormatSceneLoadTotal("AutoEnd.NotLoading+ImagesIdleWindow", "Saves/scene/Example.json", 16837.04));
        }

        [Fact]
        public void Last_scene_load_before_any_load_says_none()
        {
            using (new Swap())
            {
                VpbMcpPerformance.LastLoad = () => null;
                VpbMcpPerformance.LoadInProgress = () => false;
                JSONNode r = Ok("{\"mode\":\"last_scene_load\"}");
                Assert.Equal(0, r["serial"].AsInt);
                Assert.True(r["none"].AsBool);
                Assert.False(r["inProgress"].AsBool);
            }
        }

        [Fact]
        public void Publishing_a_record_advances_the_serial()
        {
            using (new Swap())
            {
                VpbMcpPerformance.LoadInProgress = () => false;
                int before = LogUtil.LastSceneLoad == null ? 0 : LogUtil.LastSceneLoad.Serial;
                var phases = new JSONClass();
                phases["preNotLoadingSec"].AsDouble = 1.5;
                LogUtil.NotePendingSceneLoad("phases", phases);
                LogUtil.PublishPendingSceneLoad(before + 1, "Saves/scene/x.json", 1234.5);
                Assert.Equal(before + 1, LogUtil.LastSceneLoad.Serial);
                JSONNode r = Ok("{\"mode\":\"last_scene_load\"}");
                Assert.Equal(before + 1, r["serial"].AsInt);
                Assert.Equal("Saves/scene/x.json", r["scene"].Value);
                Assert.Equal(1234.5, r["totalMs"].AsDouble, 3);
                Assert.Equal(1.5, r["phases"]["preNotLoadingSec"].AsDouble, 3);
                Assert.False(((JSONClass)r).HasKey("none"));

                // The next record starts empty: phases from this load never leak into the next.
                LogUtil.PublishPendingSceneLoad(before + 2, "Saves/scene/y.json", 10);
                Assert.Null(LogUtil.LastSceneLoad.Phases);
            }
        }

        // Review A M11: the fake "y.json" record must not outlive the test that published it.
        [Fact]
        public void Publishing_test_leaves_no_scene_load_record_behind()
        {
            SceneLoadRecord before = LogUtil.LastSceneLoad;
            SceneLoadRecord pending = LogUtil.PendingSceneLoad;
            JSONClass phases = pending.Phases;
            Publishing_a_record_advances_the_serial();
            Assert.Same(before, LogUtil.LastSceneLoad);
            Assert.Same(pending, LogUtil.PendingSceneLoad);
            Assert.Same(phases, pending.Phases);
            Assert.Null(pending.Scene);
        }

        [Fact]
        public void Snapshot_to_json_has_memory_and_fps_fields()
        {
            var s = new VpbPerfTelemetry.Snapshot();
            s.valid = true;
            s.managedHeap = 100;
            s.monoHeap = 200;
            s.allocHeap = 300;
            s.processMemoryValid = true;
            s.processWorkingSet = 4000;
            s.processPrivateBytes = 5000;
            s.ilmTextureCacheBytes = 66;
            JSONClass j = VpbMcpPerformance.SnapshotJson(VpbPerfTelemetry.ToJson(s), 59.5f);
            Assert.Equal(100, j["memory"]["managedHeapBytes"].AsInt);
            Assert.Equal(4000, j["memory"]["workingSetBytes"].AsInt);
            Assert.Equal(5000, j["memory"]["privateBytes"].AsInt);
            Assert.Equal(66, j["caches"]["imageTextureBytes"].AsInt);
            Assert.Equal(59.5, j["fps"].AsDouble, 3);

            using (new Swap())
            {
                VpbMcpPerformance.Snapshot = () => j;
                Assert.Equal(59.5, Ok("{\"mode\":\"snapshot\"}")["fps"].AsDouble, 3);
            }
        }

        [Fact]
        public void An_unknown_frame_rate_is_left_out()
        {
            // The rate itself is VPB's VpbFrameRate (frames over real time); before its first window
            // it reads 0, which must not be reported as 0 fps.
            Assert.False(VpbMcpPerformance.SnapshotJson(new JSONClass(), 0f).HasKey("fps"));
        }

        [Fact]
        public void Process_memory_is_absent_when_unread()
        {
            var s = new VpbPerfTelemetry.Snapshot();
            s.valid = true;
            JSONClass j = VpbPerfTelemetry.ToJson(s);
            Assert.False(((JSONClass)j["memory"]).HasKey("workingSetBytes"));
        }

        [Fact]
        public void Mono_heap_is_absent_when_unity_cannot_read_it()
        {
            // Release players return 0 from Profiler.GetMonoUsedSizeLong (seen live).
            var s = new VpbPerfTelemetry.Snapshot();
            s.valid = true;
            s.managedHeap = 100;
            JSONClass j = VpbPerfTelemetry.ToJson(s);
            Assert.False(((JSONClass)j["memory"]).HasKey("monoHeapBytes"));
            s.monoHeap = 7;
            Assert.Equal(7, VpbPerfTelemetry.ToJson(s)["memory"]["monoHeapBytes"].AsInt);
        }

        private static string ValueType(JSONNode schema, params string[] path)
        {
            JSONNode n = schema;
            foreach (string p in path) n = n["properties"][p];
            return n["additionalProperties"]["type"].Value;
        }

        [Fact]
        public void Measure_maps_declare_their_value_types_so_vam_mcp_returns_numbers()
        {
            // vam-mcp converts a plugin's string values only where the output schema types them
            // (output_types.coerce, additionalProperties for a map); untyped, memory came back as "8292634624".
            JSONNode m = JSON.Parse(VpbMcpPerformance.OutputSchemaOf(VpbMcpPerformance.MeasureTool));
            foreach (string k in new[] { "memory", "caches", "queues", "phases", "frames" })
                Assert.Equal("number", ValueType(m, k));
            Assert.Equal("number", ValueType(m, "profile", "phasesMs"));
            Assert.Equal("number", m["properties"]["profile"]["properties"]["totalMs"]["type"].Value);
            Assert.Equal("integer", m["properties"]["profile"]["properties"]["slowFrames"]["type"].Value);
            Assert.Equal("boolean", ValueType(m, "targets"));
        }

        [Fact]
        public void Tune_previous_and_now_are_typed_like_the_quality_state()
        {
            JSONNode t = JSON.Parse(VpbMcpPerformance.OutputSchemaOf(VpbMcpPerformance.TuneTool));
            foreach (string k in new[] { "previous", "now" })
            {
                JSONNode p = t["properties"][k]["properties"];
                Assert.Equal("boolean", p["enabled"]["type"].Value);
                Assert.Equal("integer", p["step"]["type"].Value);
                Assert.Equal("boolean", ValueType(t, k, "targets"));
                Assert.Equal("boolean", p["live"]["type"].Value);
            }
        }

        [Fact]
        public void Quality_reports_step_table_of_ten()
        {
            JSONNode r = Ok("{\"mode\":\"quality\"}");
            Assert.Equal(10, r["steps"].Count);
            Assert.Equal(0, r["steps"][0]["step"].AsInt);
            Assert.Equal("UltraLow", r["steps"][0]["vamQuality"].Value);
            Assert.Equal("Max", r["steps"][9]["vamQuality"].Value);
            Assert.Equal(32.0, r["steps"][9]["hairCurveDensity"].AsDouble, 3);
            Assert.True(((JSONClass)r).HasKey("enabled"));
            Assert.True(((JSONClass)r).HasKey("step"));
            Assert.True(((JSONClass)r["loadProfiling"]).HasKey("live"));
        }

        // ---- tune_performance ----

        private static VamMcpTools.Result Tune(string json)
        {
            return VpbMcpPerformance.RunTune(new VamMcpTools.Args((JSONClass)JSON.Parse(json)));
        }

        private static JSONNode TuneOk(string json)
        {
            return McpResultCheck.Ok((t, j) => Tune(j), VpbMcpPerformance.OutputSchemaOf, VpbMcpPerformance.TuneTool, json);
        }

        /// <summary>
        /// Stands in for VpbPerfController when quality mode is ON: the real one applies through a
        /// coroutine on VPB's MonoBehaviour, which the headless harness has not got.
        /// </summary>
        private sealed class FakeQuality : IDisposable
        {
            private readonly Func<bool> _on = VpbMcpPerformance.QualityOn;
            private readonly Func<int> _step = VpbMcpPerformance.QualityStep;
            private readonly Func<int> _gen = VpbMcpPerformance.QualityGeneration;
            private readonly Action<bool, bool> _setOn = VpbMcpPerformance.SetQualityOn;
            private readonly Action<int, bool> _setStep = VpbMcpPerformance.SetQualityStep;
            private readonly Func<bool> _pending = VpbMcpPerformance.QualityAutoEnablePending;
            private readonly Action<bool> _cancel = VpbMcpPerformance.CancelQualityAutoEnable;
            /// <summary>VPB will turn the mode on itself once the loaded scene settles.</summary>
            public bool Pending;
            public int Cancels;
            public bool On;
            public int Step;
            public int Gen;
            public int Calls;
            public bool LastPersist;
            /// <summary>Frames (generation reads) before a scheduled apply lands; int.MaxValue = never.</summary>
            public int ApplyAfterReads = 3;
            private bool _applyPending;
            private int _reads;

            public FakeQuality(bool on, int step)
            {
                On = on;
                Step = step;
                VpbMcpPerformance.QualityOn = () => On;
                VpbMcpPerformance.QualityStep = () => Step;
                VpbMcpPerformance.QualityGeneration = () =>
                {
                    if (_applyPending && ++_reads > ApplyAfterReads) { Gen++; _applyPending = false; }
                    return Gen;
                };
                VpbMcpPerformance.SetQualityOn = (v, persist) =>
                {
                    Calls++;
                    LastPersist = persist;
                    if (v && !On) _applyPending = true;
                    if (!v && On) Gen++; // VPB restores the scene's values inside SetEnabled(false)
                    On = v;
                };
                VpbMcpPerformance.SetQualityStep = (v, persist) =>
                {
                    Calls++;
                    LastPersist = persist;
                    if (On && v != Step) _applyPending = true;
                    Step = v;
                };
                VpbMcpPerformance.QualityAutoEnablePending = () => Pending;
                VpbMcpPerformance.CancelQualityAutoEnable = persist =>
                {
                    Cancels++;
                    LastPersist = persist;
                    Pending = false;
                };
            }

            public void Dispose()
            {
                VpbMcpPerformance.QualityOn = _on;
                VpbMcpPerformance.QualityStep = _step;
                VpbMcpPerformance.QualityGeneration = _gen;
                VpbMcpPerformance.SetQualityOn = _setOn;
                VpbMcpPerformance.SetQualityStep = _setStep;
                VpbMcpPerformance.QualityAutoEnablePending = _pending;
                VpbMcpPerformance.CancelQualityAutoEnable = _cancel;
            }
        }

        // After a scene load VPB waits for the scene to settle, then turns the mode on and saves its
        // config. An 'off' in that window used to read as "already off" and then be overridden.
        [Fact]
        public void Off_while_vpb_waits_to_auto_enable_cancels_it()
        {
            using (var q = new FakeQuality(false, 3))
            {
                q.Pending = true;
                JSONNode r = TuneOk("{\"mode\":\"off\"}");
                Assert.True(r["changed"].AsBool);
                Assert.Equal(1, q.Cancels);
                Assert.False(q.Pending);
                Assert.False(q.LastPersist);
            }
        }

        // A step-only set while VPB waits to turn the mode on must move the step and leave the
        // auto-enable alone, as VPB's footer +/- does; it used to cancel it, leaving the mode off.
        [Fact]
        public void Set_step_while_vpb_waits_to_auto_enable_keeps_the_auto_enable()
        {
            using (var q = new FakeQuality(false, 3))
            {
                q.Pending = true;
                JSONNode r = TuneOk("{\"mode\":\"set\",\"step\":5}");
                Assert.Equal(0, q.Cancels);
                Assert.True(q.Pending);
                Assert.Equal(5, q.Step);
                Assert.False(q.On);
                Assert.True(r["changed"].AsBool);
                Assert.Equal(5, r["now"]["step"].AsInt);
                Assert.True(r["now"]["autoEnablePending"].AsBool);
            }
        }

        [Fact]
        public void Set_enabled_false_while_vpb_waits_to_auto_enable_still_cancels_it()
        {
            using (var q = new FakeQuality(false, 3))
            {
                q.Pending = true;
                JSONNode r = TuneOk("{\"mode\":\"set\",\"enabled\":false}");
                Assert.True(r["changed"].AsBool);
                Assert.Equal(1, q.Cancels);
                Assert.False(q.Pending);
            }
        }

        // Live: with a ~460 ms stall once a second, successive snapshots read 32, 4, 32, 4 fps while
        // vam_health averaged 18. VPB counts frames over half a second, so one reading is one window.
        [Fact]
        public void Measure_description_says_fps_is_one_half_second_window()
        {
            string d = VpbMcpPerformance.MeasureDescription;
            Assert.Contains("half second", d);
            Assert.DoesNotContain("the current frame rate", d);
        }

        [Fact]
        public void Tune_description_says_an_unpersisted_set_lasts_until_the_next_scene_load()
        {
            // VPB re-reads its saved setting at every full scene load (VpbPerfController.OnSceneLoadStarting).
            string d = VpbMcpPerformance.TuneDescription;
            Assert.Contains("until the next scene load", d);
            Assert.DoesNotContain("quality mode for this session", d);
        }

        private static int OtherStep(int step) { return step == 3 ? 4 : 3; }

        [Fact]
        public void Set_without_persist_leaves_vpb_config_untouched()
        {
            // Covers VPB's own config file and BepInEx settings. VaM's own preferences (render
            // scale, MSAA, ...) are NOT covered, by design: VPB's global targets write them when
            // the mode is on, and the result's warning says so. Quality mode is off here, so the
            // real controller only moves its step.
            using (new TempInstall("tune"))
            {
                int before = VpbPerfController.StepIndex;
                try
                {
                    Assert.False(VpbPerfController.Enabled);
                    VPBConfig.Instance.Save();
                    string path = VPBConfig.Instance.ConfigPathForDebug;
                    byte[] bytes = System.IO.File.ReadAllBytes(path);
                    var profile = HeadlessVam.OverrideSetting("LoadProfileScenePhases", true);
                    int want = OtherStep(before);
                    JSONNode r = TuneOk("{\"mode\":\"set\",\"step\":" + want + "}");
                    Assert.True(r["changed"].AsBool);
                    Assert.False(r["persisted"].AsBool);
                    Assert.Equal(want, VpbPerfController.StepIndex);
                    Assert.Equal(want, r["now"]["step"].AsInt);
                    Assert.Equal(before, r["previous"]["step"].AsInt);
                    Assert.Equal(bytes, System.IO.File.ReadAllBytes(path));
                    Assert.True(profile.Value);
                    if (r["globalTargets"].Count > 0) Assert.Contains("VaM's own preferences", r["warning"].Value);
                }
                finally { VpbPerfController.SetStepIndex(before, false, false, false); }
            }
        }

        [Fact]
        public void Set_with_persist_writes_config()
        {
            using (new TempInstall("tune"))
            {
                int before = VpbPerfController.StepIndex;
                try
                {
                    int want = OtherStep(before);
                    JSONNode r = TuneOk("{\"mode\":\"set\",\"step\":" + want + ",\"persist\":true}");
                    Assert.True(r["persisted"].AsBool);
                    VPBConfig.ReloadFromDisk();
                    Assert.Equal(want, VPBConfig.Instance.PerfStepIndex);
                }
                finally { VpbPerfController.SetStepIndex(before, false, false, false); }
            }
        }

        [Fact]
        public void Set_needs_enabled_or_step()
        {
            VamMcpTools.Result r = Tune("{\"mode\":\"set\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("'enabled'", r.Message);
            Assert.Contains("'step'", r.Message);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(10)]
        public void Step_out_of_range_refused(int step)
        {
            using (var q = new FakeQuality(true, 2))
            {
                VamMcpTools.Result r = Tune("{\"mode\":\"set\",\"step\":" + step + "}");
                Assert.Equal("error", r.Status);
                Assert.Contains("0 to 9", r.Message);
                Assert.Equal(0, q.Calls);
            }
        }

        [Fact]
        public void Off_finishes_when_restore_bumps_the_generation()
        {
            using (var q = new FakeQuality(true, 6))
            {
                JSONNode r = TuneOk("{\"mode\":\"off\"}");
                Assert.True(r["changed"].AsBool);
                Assert.True(r["previous"]["enabled"].AsBool);
                Assert.False(r["now"]["enabled"].AsBool);
                Assert.False(((JSONClass)r).HasKey("pending"));
                Assert.Equal(1, q.Gen);
                Assert.False(q.LastPersist);
            }
        }

        [Fact]
        public void Set_on_finishes_when_the_apply_bumps_the_generation()
        {
            using (var q = new FakeQuality(false, 2))
            {
                JSONNode r = TuneOk("{\"mode\":\"set\",\"enabled\":true,\"step\":7}");
                Assert.True(r["changed"].AsBool);
                Assert.True(r["now"]["enabled"].AsBool);
                Assert.Equal(7, r["now"]["step"].AsInt);
                Assert.False(((JSONClass)r).HasKey("pending"));
                Assert.Equal(1, q.Gen);
            }
        }

        [Fact]
        public void Set_same_step_returns_unchanged_without_a_job()
        {
            using (var q = new FakeQuality(true, 4))
            {
                JSONNode r = TuneOk("{\"mode\":\"set\",\"enabled\":true,\"step\":4}");
                Assert.False(r["changed"].AsBool);
                Assert.Equal(r["previous"].ToString(), r["now"].ToString());
                Assert.Equal(0, q.Calls);
            }
        }

        [Fact]
        public void Off_when_already_off_returns_unchanged()
        {
            using (var q = new FakeQuality(false, 4))
            {
                JSONNode r = TuneOk("{\"mode\":\"off\"}");
                Assert.False(r["changed"].AsBool);
                Assert.Equal(0, q.Calls);
            }
        }

        [Fact]
        public void Job_reports_pending_at_cap()
        {
            using (var q = new FakeQuality(true, 2))
            {
                q.ApplyAfterReads = int.MaxValue;
                JSONNode r = TuneOk("{\"mode\":\"set\",\"step\":5}");
                Assert.True(r["pending"].AsBool);
                Assert.True(r["changed"].AsBool);
                Assert.Equal(5, r["now"]["step"].AsInt);
            }
        }

        [Fact]
        public void Profile_next_load_leaves_the_setting_unchanged()
        {
            bool live = VamSceneLoadPhaseProfiler.Enabled;
            try
            {
                var saved = HeadlessVam.OverrideSetting("LoadProfileScenePhases", false);
                JSONNode r = TuneOk("{\"mode\":\"profile_next_load\",\"on\":true}");
                Assert.True(VamSceneLoadPhaseProfiler.Enabled);
                Assert.False(saved.Value);
                Assert.True(r["now"]["live"].AsBool);
                Assert.False(r["now"]["saved"].AsBool);
                Assert.Contains("this session", r["note"].Value);
            }
            finally { VamSceneLoadPhaseProfiler.Enabled = live; }
        }

        [Fact]
        public void Unknown_mode_is_refused()
        {
            VamMcpTools.Result r = Call("{\"mode\":\"bogus\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("snapshot, last_scene_load, quality", r.Message);
        }
    }
}
