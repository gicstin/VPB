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
            public void Dispose()
            {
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
        public void Frame_rate_follows_the_frame_times_fed_to_it()
        {
            for (int i = 0; i < 200; i++) VpbMcpPerformance.NoteFrame(1f / 60f);
            Assert.InRange(VpbMcpPerformance.CurrentFps, 59.5f, 60.5f);
            for (int i = 0; i < 200; i++) VpbMcpPerformance.NoteFrame(1f / 30f);
            Assert.InRange(VpbMcpPerformance.CurrentFps, 29.5f, 30.5f);
            // An unknown rate is left out rather than reported as 0 fps.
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

        [Fact]
        public void Unknown_mode_is_refused()
        {
            VamMcpTools.Result r = Call("{\"mode\":\"bogus\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("snapshot, last_scene_load, quality", r.Message);
        }
    }
}
