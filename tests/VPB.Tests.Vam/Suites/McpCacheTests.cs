using System;
using System.Collections.Generic;
using System.IO;
using SimpleJSON;
using VamMcpToolkit;

using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// check_cache / cache_textures / purge_cache: VPB's texture cache (wave 2 part 2). VPB's own scans,
    /// batches and compression sit behind seams; the stale delete runs on real files.
    /// </summary>
    [Collection(VamCollection.Name)]
    public class McpCacheTests : IDisposable
    {
        private readonly TempInstall _install = new TempInstall("cache");
        private readonly string _cacheDir;
        private readonly List<VpbMcpCache.StaleFile> _stale = new List<VpbMcpCache.StaleFile>();
        private readonly HashSet<string> _exemptUids = new HashSet<string>();
        private readonly HashSet<string> _usedSince = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _batches = new List<string>();
        private bool _texturesBusy;
        private ImageLoadingMgr.ZstdStats _compression = new ImageLoadingMgr.ZstdStats();
        private int _compressStarts;
        private long _now = 5000000;
        private bool _compressionStarts = true;
        private int _cancels;
        private int _reads;

        public McpCacheTests(VamFixture vam)
        {
            _cacheDir = Path.Combine(_install.Root, "Cache", "Textures");
            Directory.CreateDirectory(_cacheDir);
            VpbMcpCache.Reset();
            VpbMcpWorker.Start = work => work();
            VpbMcpWorker.Clock = () => _now;
            VpbMcpCache.CacheRoot = () => _cacheDir;
            VpbMcpCache.ReadSizes = () => { _reads++; return new VpbMcpCache.Sizes { NativeBytes = 3000, ZstdBytes = 1000, Compressible = 4 }; };
            VpbMcpCache.ReadStale = () => new List<VpbMcpCache.StaleFile>(_stale);
            VpbMcpCache.Exempt = uids => uids != null && uids.Exists(_exemptUids.Contains);
            VpbMcpCache.StaleNow = () =>
            {
                var now = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (VpbMcpCache.StaleFile f in _stale) if (!_usedSince.Contains(f.Path)) now[f.Path] = f.Packages;
                return now;
            };
            VpbMcpCache.TexturesBusy = () => _texturesBusy;
            VpbMcpCache.Compression = () => _compression;
            VpbMcpCache.DeletesOriginals = () => true;
            VpbMcpCache.PackageFile = id => id == "A.Pkg.1" ? "AllPackages/A.Pkg.1.var" : null;
            VpbMcpCache.StartTextureBatch = (scenes, packages, purge) =>
            {
                _batches.Add((purge ? "purge:" : "build:") + string.Join(",", scenes.ToArray()) + "|" + string.Join(",", packages.ToArray()));
                return null;
            };
            VpbMcpCache.StartCompression = () =>
            {
                _compressStarts++;
                if (_compressionStarts) _compression = new ImageLoadingMgr.ZstdStats { IsRunning = true };
            };
            VpbMcpCache.CancelWork = () => _cancels++;
        }

        [Fact]
        public void Textures_count_as_busy_between_the_items_of_a_batch()
        {
            // Review W2 #3: VPB clears its on-demand flag for a frame between batch items
            // (BatchItemDone; yield return null), so the batch flag must count too, or a status
            // read mid-batch says idle and a second build starts a parallel batch.
            var batch = typeof(VPB.NativeTextureOnDemandCache).GetField("s_BatchMode",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(batch);
            VpbMcpCache.ResetSeams();
            try
            {
                batch.SetValue(null, true);
                Assert.True(VpbMcpCache.TexturesBusy());
            }
            finally { batch.SetValue(null, false); }
            Assert.False(VpbMcpCache.TexturesBusy());
        }

        public void Dispose()
        {
            VpbMcpWorker.Start = VpbMcpWorker.Pool;
            VpbMcpWorker.Clock = VpbMcpWorker.Monotonic;
            VpbMcpCache.ResetSeams();
            VpbMcpCache.Reset();
            _install.Dispose();
        }

        private string StageStale(string name, int bytes, params string[] uids)
        {
            string p = Path.Combine(_cacheDir, name);
            File.WriteAllBytes(p, new byte[bytes]);
            File.WriteAllText(p + "meta", "{}");
            _stale.Add(new VpbMcpCache.StaleFile
            {
                Path = p,
                Bytes = bytes,
                LastAccessedBinary = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc).ToBinary(),
                Packages = new List<string>(uids),
            });
            return p;
        }

        // ---- check_cache ----

        [Fact]
        public void Status_reports_sizes_stale_totals_and_running_work()
        {
            StageStale("a.vamcache", 100);
            StageStale("b.vamcache", 50);
            _texturesBusy = true;
            _compression = new ImageLoadingMgr.ZstdStats { IsRunning = true, ProcessedFiles = 3, TotalFiles = 9, FailedCount = 1 };
            JSONNode r = CheckCache("{\"mode\":\"status\"}");
            Assert.Equal(3000, r["nativeBytes"].AsDouble);
            Assert.Equal(1000, r["zstdBytes"].AsDouble);
            Assert.Equal(4, r["compressibleCount"].AsInt);
            Assert.Equal(2, r["stale"]["count"].AsInt);
            Assert.Equal(150, r["stale"]["bytes"].AsDouble);
            Assert.Equal(7, r["stale"]["olderThanDays"].AsInt);
            Assert.True(r["work"]["textures"].AsBool);
            Assert.True(r["work"]["compression"]["running"].AsBool);
            Assert.Equal(3, r["work"]["compression"]["processed"].AsInt);
            Assert.Equal(1, r["work"]["compression"]["failed"].AsInt);
            Assert.True(r["compressDeletesOriginals"].AsBool);
        }

        [Fact]
        public void Stale_lists_files_with_their_packages_and_leaves_out_exempt_ones()
        {
            StageStale("a.vamcache", 100, "A.Pkg.1");
            StageStale("b.vamcache", 50, "Rated.Pkg.2");
            _exemptUids.Add("Rated.Pkg.2");
            JSONNode r = CheckCache("{\"mode\":\"stale\"}");
            Assert.Equal(1, r["total"].AsInt);
            JSONNode f = r["files"][0];
            Assert.Equal("Cache/Textures/a.vamcache", f["file"].Value);
            Assert.Equal(100, f["bytes"].AsDouble);
            Assert.Equal("2026-11-01", f["lastUsed"].Value);
            Assert.Equal("A.Pkg.1", f["packages"][0].Value);
        }

        [Fact]
        public void Status_answers_pending_while_the_read_runs()
        {
            Action held = null;
            VpbMcpWorker.Start = work => held = work;
            VpbMcpCache.WaitMs = 0;
            JSONNode r = CheckCache("{\"mode\":\"status\"}");
            Assert.True(r["pending"].AsBool);
            held();
            r = CheckCache("{\"mode\":\"status\"}");
            Assert.Equal(3000, r["nativeBytes"].AsDouble);
        }

        [Fact]
        public void Status_shows_running_work_even_while_the_read_is_pending()
        {
            VpbMcpWorker.Start = work => { };
            VpbMcpCache.WaitMs = 0;
            _texturesBusy = true;
            JSONNode r = CheckCache("{\"mode\":\"status\"}");
            Assert.True(r["pending"].AsBool);
            Assert.True(r["work"]["textures"].AsBool);
        }

        [Fact]
        public void Status_says_how_old_its_reading_is()
        {
            CheckCache("{\"mode\":\"status\"}");
            _now += 125000;
            JSONNode r = CheckCache("{\"mode\":\"status\"}");
            // Check the key first: reading a missing key through SimpleJSON's indexer adds it.
            Assert.Contains("\"readAgoSec\"", r.ToString());
            Assert.Equal(125, r["readAgoSec"].AsInt);
            Assert.Equal(1, _reads);
        }

        [Fact]
        public void Purge_stale_that_deletes_nothing_does_not_say_it_deleted()
        {
            JSONNode r = Purge("{\"mode\":\"stale\",\"files\":[\"Cache/Textures/zzz.vamcache\"]}");
            Assert.DoesNotContain("Deleted for good", r["note"].Value);
        }

        [Fact]
        public void Status_is_read_again_after_a_purge()
        {
            StageStale("a.vamcache", 100);
            CheckCache("{\"mode\":\"status\"}");
            CheckCache("{\"mode\":\"status\"}");
            Assert.Equal(1, _reads);
            Purge("{\"mode\":\"stale\"}");
            CheckCache("{\"mode\":\"status\"}");
            Assert.Equal(2, _reads);
        }

        // Review A M2: a reading taken while VPB's batch or compression ran is not kept once the work ends.
        [Fact]
        public void A_reading_taken_during_work_is_read_again_when_the_work_ends()
        {
            _texturesBusy = true;
            CheckCache("{\"mode\":\"status\"}");
            CheckCache("{\"mode\":\"status\"}");
            Assert.Equal(1, _reads);
            _texturesBusy = false;
            CheckCache("{\"mode\":\"status\"}");
            Assert.Equal(2, _reads);
            CheckCache("{\"mode\":\"status\"}");
            Assert.Equal(2, _reads);

            _compression = new ImageLoadingMgr.ZstdStats { IsRunning = true };
            CheckCache("{\"mode\":\"status\"}");
            Assert.Equal(3, _reads);
            _compression = new ImageLoadingMgr.ZstdStats { IsRunning = false };
            CheckCache("{\"mode\":\"status\"}");
            Assert.Equal(4, _reads);
        }

        // Final review N10: work the user starts in VPB's panel while a reading walks the cache, ending before
        // the next check_cache, left the reading (sizes from mid-work) kept for up to 10 minutes.
        [Fact]
        public void A_reading_that_vpb_work_began_during_is_read_again()
        {
            VpbMcpCache.ReadSizes = () =>
            {
                _reads++;
                if (_reads == 1) _texturesBusy = true;    // VPB's batch starts while the cache is being walked
                return new VpbMcpCache.Sizes { NativeBytes = 3000, ZstdBytes = 1000, Compressible = 4 };
            };
            CheckCache("{\"mode\":\"status\"}");
            _texturesBusy = false;                        // and ends before the agent's next call
            int before = _reads;
            CheckCache("{\"mode\":\"status\"}");
            Assert.True(_reads > before, "the reading from during the work was kept");
            int after = _reads;
            CheckCache("{\"mode\":\"status\"}");
            Assert.Equal(after, _reads);                  // a reading with no work around it is kept
        }

        // ---- cache_textures ----

        [Fact]
        public void Build_starts_vpbs_batch_for_installed_packages_and_local_scenes()
        {
            Directory.CreateDirectory(Path.Combine(_install.Root, "Saves", "scene"));
            File.WriteAllText(Path.Combine(_install.Root, "Saves", "scene", "s.json"), "{}");
            JSONNode r = Textures("{\"mode\":\"build\",\"packages\":[\"A.Pkg.1\",\"No.Such.1\"],\"scenes\":[\"Saves/scene/s.json\",\"Saves/scene/gone.json\",\"../x.json\"]}");
            Assert.True(r["started"].AsBool);
            Assert.Equal(new[] { "build:Saves/scene/s.json|AllPackages/A.Pkg.1.var" }, _batches);
            Assert.Equal(3, ((JSONArray)r["skipped"]).Count);
            Assert.Contains("not installed", Row(r, "No.Such.1")["reason"].Value);
            Assert.Contains("not found", Row(r, "Saves/scene/gone.json")["reason"].Value);
            Assert.Contains("Saves/", Row(r, "../x.json")["reason"].Value);
        }

        [Fact]
        public void Build_with_nothing_to_do_starts_nothing()
        {
            JSONNode r = Textures("{\"mode\":\"build\",\"packages\":[\"No.Such.1\"]}");
            Assert.False(r["started"].AsBool);
            Assert.Empty(_batches);
        }

        [Fact]
        public void Build_is_refused_while_vpb_is_caching_or_compressing()
        {
            _texturesBusy = true;
            VamMcpTools.Result r = CallTextures("{\"mode\":\"build\",\"packages\":[\"A.Pkg.1\"]}");
            Assert.Equal("error", r.Status);
            Assert.Contains("running", r.Message);
            _texturesBusy = false;
            _compression = new ImageLoadingMgr.ZstdStats { IsRunning = true };
            Assert.Equal("error", CallTextures("{\"mode\":\"build\",\"packages\":[\"A.Pkg.1\"]}").Status);
            Assert.Empty(_batches);
        }

        [Fact]
        public void Cancel_stops_vpbs_running_cache_work()
        {
            _texturesBusy = true;
            JSONNode r = Textures("{\"mode\":\"cancel\"}");
            Assert.Equal(1, _cancels);
            Assert.True(r["wasRunning"].AsBool);
        }

        [Fact]
        public void Cancel_with_nothing_running_cancels_nothing()
        {
            // Review W2 minor 9: VPB's own cancel acts on the active job only; with none, a cancel
            // would still kill VPB's on-demand zstd writer processes.
            JSONNode r = Textures("{\"mode\":\"cancel\"}");
            Assert.Equal(0, _cancels);
            Assert.False(r["wasRunning"].AsBool);
            Assert.Contains("nothing", r["note"].Value);
        }

        // ---- purge_cache ----

        [Fact]
        public void Purge_stale_deletes_every_stale_file_and_its_meta()
        {
            string a = StageStale("a.vamcache", 100);
            string b = StageStale("b.vamcache", 50);
            JSONNode r = Purge("{\"mode\":\"stale\"}");
            Assert.False(File.Exists(a));
            Assert.False(File.Exists(a + "meta"));
            Assert.False(File.Exists(b));
            Assert.Equal(2, ((JSONArray)r["deleted"]).Count);
            Assert.Equal(150, r["freedBytes"].AsDouble);
        }

        [Fact]
        public void Purge_stale_with_files_deletes_only_those()
        {
            string a = StageStale("a.vamcache", 100);
            string b = StageStale("b.vamcache", 50);
            JSONNode r = Purge("{\"mode\":\"stale\",\"files\":[\"cache/textures/A.vamcache\",\"Cache/Textures/zzz.vamcache\"]}");
            Assert.False(File.Exists(a));
            Assert.True(File.Exists(b));
            Assert.Contains("not a stale", Row(r, "Cache/Textures/zzz.vamcache", "skipped", "file")["reason"].Value);
        }

        [Fact]
        public void Purge_stale_never_deletes_an_exempt_file()
        {
            string a = StageStale("a.vamcache", 100, "Rated.Pkg.2");
            _exemptUids.Add("Rated.Pkg.2");
            Purge("{\"mode\":\"stale\",\"files\":[\"Cache/Textures/a.vamcache\"]}");
            Assert.True(File.Exists(a));
        }

        // Review W2 #5: the reading can be up to 10 minutes old; each delete re-checks VPB's usage log
        // and exemptions as they are now.
        [Fact]
        public void Purge_stale_keeps_a_file_used_since_the_reading()
        {
            string a = StageStale("a.vamcache", 100);
            CheckCache("{\"mode\":\"stale\"}");
            _usedSince.Add(a);
            JSONNode r = Purge("{\"mode\":\"stale\"}");
            Assert.True(File.Exists(a));
            Assert.Contains("used since", Row(r, "Cache/Textures/a.vamcache", "skipped", "file")["reason"].Value);
            Assert.Equal(0, r["freedBytes"].AsDouble);
        }

        [Fact]
        public void Purge_stale_keeps_a_file_exempted_since_the_reading()
        {
            string a = StageStale("a.vamcache", 100, "Rated.Pkg.2");
            CheckCache("{\"mode\":\"stale\"}");
            _exemptUids.Add("Rated.Pkg.2");
            JSONNode r = Purge("{\"mode\":\"stale\"}");
            Assert.True(File.Exists(a));
            Assert.Contains("keeps", Row(r, "Cache/Textures/a.vamcache", "skipped", "file")["reason"].Value);
        }

        [Fact]
        public void Purge_stale_does_not_count_a_file_already_gone_as_freed()
        {
            string a = StageStale("a.vamcache", 100);
            CheckCache("{\"mode\":\"stale\"}");
            File.Delete(a);
            JSONNode r = Purge("{\"mode\":\"stale\"}");
            Assert.Equal(0, r["freedBytes"].AsDouble);
            Assert.Equal(0, ((JSONArray)r["deleted"]).Count);
            Assert.Contains("already gone", Row(r, "Cache/Textures/a.vamcache", "skipped", "file")["reason"].Value);
        }

        [Fact]
        public void Purge_stale_deletes_at_most_500_files_a_call_and_says_how_many_remain()
        {
            // Review W2 #4: each delete is a file, its meta and a database row on VaM's main thread.
            for (int i = 0; i < 502; i++) StageStale("f" + i.ToString("D3") + ".vamcache", 1);
            JSONNode r = Purge("{\"mode\":\"stale\"}");
            Assert.Equal(500, ((JSONArray)r["deleted"]).Count);
            Assert.Equal(2, r["remaining"].AsInt);
            Assert.Equal(2, Directory.GetFiles(_cacheDir, "*.vamcache").Length);
        }

        [Fact]
        public void Purge_stale_never_deletes_outside_the_texture_cache()
        {
            string outside = Path.Combine(_install.Root, "Saves", "keep.json");
            Directory.CreateDirectory(Path.GetDirectoryName(outside));
            File.WriteAllText(outside, "{}");
            _stale.Add(new VpbMcpCache.StaleFile { Path = outside, Bytes = 2, Packages = new List<string>() });
            JSONNode r = Purge("{\"mode\":\"stale\"}");
            Assert.True(File.Exists(outside));
            Assert.Contains("outside", Row(r, "Saves/keep.json", "skipped", "file")["reason"].Value);
        }

        [Fact]
        public void Purge_stale_without_a_finished_read_deletes_nothing()
        {
            string a = StageStale("a.vamcache", 100);
            VpbMcpWorker.Start = work => { };
            JSONNode r = Purge("{\"mode\":\"stale\"}");
            Assert.True(r["pending"].AsBool);
            Assert.True(File.Exists(a));
        }

        [Fact]
        public void Purge_textures_starts_vpbs_purge_batch()
        {
            JSONNode r = Purge("{\"mode\":\"textures\",\"packages\":[\"A.Pkg.1\"]}");
            Assert.True(r["started"].AsBool);
            Assert.Equal(new[] { "purge:|AllPackages/A.Pkg.1.var" }, _batches);
        }

        [Fact]
        public void Compress_starts_vpbs_bulk_compression_and_says_it_deletes_originals()
        {
            JSONNode r = Purge("{\"mode\":\"compress\"}");
            Assert.True(r["started"].AsBool);
            Assert.True(r["deletesOriginals"].AsBool);
            Assert.Equal(1, _compressStarts);
        }

        [Fact]
        public void Compress_says_so_when_vpb_did_not_start()
        {
            // Review W2 minor 8: VPB returns silently when its image manager is not up or VaM's cache
            // folder is missing; started must come from VPB's own stats, not be assumed.
            _compressionStarts = false;
            VamMcpTools.Result r = CallPurge("{\"mode\":\"compress\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("did not start", r.Message);
        }

        [Fact]
        public void Compress_is_refused_while_it_runs()
        {
            _compression = new ImageLoadingMgr.ZstdStats { IsRunning = true };
            Assert.Equal("error", CallPurge("{\"mode\":\"compress\"}").Status);
            Assert.Equal(0, _compressStarts);
        }

        // ---- helpers ----

        private static JSONNode CheckCache(string json)
        {
            return McpResultCheck.Ok((t, j) => VpbMcpCache.RunCheckToEnd(Args(j)), VpbMcpCache.OutputSchemaOf, VpbMcpCache.CheckTool, json);
        }

        private static VamMcpTools.Result CallTextures(string json) { return VpbMcpCache.RunTextures(Args(json)); }

        private static JSONNode Textures(string json)
        {
            return McpResultCheck.Ok((t, j) => CallTextures(j), VpbMcpCache.OutputSchemaOf, VpbMcpCache.TexturesTool, json);
        }

        private static VamMcpTools.Result CallPurge(string json) { return VpbMcpCache.RunPurge(Args(json)); }

        private static JSONNode Purge(string json)
        {
            return McpResultCheck.Ok((t, j) => CallPurge(j), VpbMcpCache.OutputSchemaOf, VpbMcpCache.PurgeTool, json);
        }

        private static VamMcpTools.Args Args(string json) { return new VamMcpTools.Args((JSONClass)JSON.Parse(json)); }

        private static JSONNode Row(JSONNode r, string item, string list = "skipped", string key = "item")
        {
            foreach (JSONNode s in (JSONArray)r[list]) if (s[key].Value == item) return s;
            return null;
        }
    }
}
