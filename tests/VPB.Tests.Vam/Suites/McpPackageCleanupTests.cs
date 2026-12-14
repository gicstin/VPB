using System.Collections.Generic;
using System.IO;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// check_packages cleanup and delete_packages cleanup: VPB's package cleanup scan, listed and applied
    /// with its own mover; a locked or excluded file is never moved.
    /// </summary>
    [Collection(VamCollection.Name)]
    public class McpPackageCleanupTests : System.IDisposable
    {
        private readonly System.Action<System.Action> _startWorker = VpbMcpWorker.Start;
        private readonly int _waitMs = VpbMcpPackageCleanup.WaitMs;
        private int _scans;

        /// <summary>The scan runs at once, on the test's thread, and each start is counted.</summary>
        public McpPackageCleanupTests(VamFixture vam)
        {
            VpbMcpPackageCleanup.Reset();
            VpbMcpWorker.Start = work => { _scans++; work(); };
        }

        public void Dispose()
        {
            VpbMcpWorker.Start = _startWorker;
            VpbMcpPackageCleanup.WaitMs = _waitMs;
            VpbMcpPackageCleanup.Reset();
        }

        [Fact]
        public void Cleanup_answers_pending_while_the_scan_runs_then_lists()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                System.Action held = null;
                VpbMcpWorker.Start = work => held = work;
                VpbMcpPackageCleanup.WaitMs = 0;
                JSONNode r = Check("{\"mode\":\"cleanup\"}");
                Assert.True(r["pending"].AsBool);
                Assert.Contains("call again", r["note"].Value);
                Assert.Null(r["candidates"] as JSONArray);
                held();
                r = Check("{\"mode\":\"cleanup\"}");
                Assert.False(r["pending"].AsBool);
                Assert.Equal(2, r["total"].AsInt);
            }
        }

        [Fact]
        public void Cleanup_reuses_the_scan_until_vams_packages_change()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                Check("{\"mode\":\"cleanup\"}");
                Check("{\"mode\":\"cleanup\",\"offset\":1}");
                Assert.Equal(1, _scans);
            }
        }

        [Fact]
        public void Cleanup_apply_without_a_finished_scan_starts_one_and_moves_nothing()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                VpbMcpWorker.Start = work => { _scans++; };
                JSONNode r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.1.var\"]}");
                Assert.True(r["pending"].AsBool);
                McpResultCheck.NoItems(r["moved"]);
                Assert.Equal(1, _scans);
                Assert.True(box.OnDisk("AddonPackages/A.Old.1.var"));
            }
        }

        [Fact]
        public void Cleanup_apply_skips_a_file_gone_since_the_scan()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                Check("{\"mode\":\"cleanup\"}");
                File.Delete(box.Install.PathTo("AddonPackages", "A.Old.1.var"));
                JSONNode r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.1.var\"]}");
                Assert.Contains("not found", Row(r, "skipped", "file", "AddonPackages/A.Old.1.var")["reason"].Value);
            }
        }

        [Fact]
        public void Cleanup_apply_skips_a_duplicate_whose_kept_copy_is_gone()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                Check("{\"mode\":\"cleanup\"}");
                File.Delete(box.Install.PathTo("AddonPackages", "A.Dup.1.var"));
                JSONNode r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AllPackages/A.Dup.1.var\"]}");
                Assert.Contains("keeps", Row(r, "skipped", "file", "AllPackages/A.Dup.1.var")["reason"].Value);
                Assert.True(box.OnDisk("AllPackages/A.Dup.1.var"));
            }
        }

        [Fact]
        public void Cleanup_apply_drops_moved_files_from_the_kept_scan()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                Delete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.1.var\"]}");
                JSONNode r = Check("{\"mode\":\"cleanup\"}");
                Assert.Equal(1, r["total"].AsInt);
                Assert.Null(Row(r, "candidates", "file", "AddonPackages/A.Old.1.var"));
            }
        }

        private static JSONNode Check(string json) { return McpPackageDeleteTests.Check(json); }

        private static VamMcpTools.Result CallDelete(string json)
        {
            return VpbMcpPackages.RunDelete(new VamMcpTools.Args((JSONClass)JSON.Parse(json)));
        }

        private static JSONNode Delete(string json)
        {
            return McpResultCheck.Ok((t, j) => CallDelete(j), VpbMcpPackages.OutputSchemaOf, VpbMcpPackages.DeleteTool, json);
        }

        private static JSONNode Row(JSONNode r, string list, string key, string value)
        {
            foreach (JSONNode s in (JSONArray)r[list]) if (s[key].Value == value) return s;
            return null;
        }

        private static List<string> Values(JSONNode arr)
        {
            var l = new List<string>();
            foreach (JSONNode n in (JSONArray)arr) l.Add(n.Value);
            return l;
        }

        /// <summary>A.Old.1 (old), A.Old.2, A.Dup.1 in AddonPackages plus a byte-identical copy in AllPackages.</summary>
        private static void StageLibrary(McpPackageDeleteTests.Sandbox box)
        {
            box.Stage("A", "Old", 1);
            box.Stage("A", "Old", 2);
            box.Stage("A", "Dup", 1);
            File.Copy(box.Install.PathTo("AddonPackages", "A.Dup.1.var"),
                Path.Combine(box.Install.EnsureDir("AllPackages"), "A.Dup.1.var"));
        }

        [Fact]
        public void Cleanup_lists_each_candidate_with_its_kinds_reasons_and_kept_copy()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                JSONNode r = Check("{\"mode\":\"cleanup\"}");
                Assert.Equal(2, r["total"].AsInt);
                JSONNode old = Row(r, "candidates", "file", "AddonPackages/A.Old.1.var");
                Assert.Equal("A.Old.1", old["package"].Value);
                Assert.Equal(new List<string> { "old_version" }, Values(old["kinds"]));
                Assert.Contains("Old version (latest is .2)", Values(old["reasons"]));
                Assert.False(old["locked"].AsBool);
                Assert.False(old["excluded"].AsBool);
                JSONNode dup = Row(r, "candidates", "file", "AllPackages/A.Dup.1.var");
                Assert.Equal(new List<string> { "duplicate" }, Values(dup["kinds"]));
                Assert.Equal("AddonPackages/A.Dup.1.var", dup["keep"].Value);
                Assert.Equal(1, r["counts"]["duplicate"].AsInt);
                Assert.Equal(1, r["counts"]["old_version"].AsInt);
                Assert.Equal(0, r["counts"]["damaged"].AsInt);
            }
        }

        [Fact]
        public void Cleanup_marks_a_locked_candidate()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                LockedPackagesManager.Instance.SetLocked("A.Old.1", true, false);
                JSONNode r = Check("{\"mode\":\"cleanup\"}");
                Assert.True(Row(r, "candidates", "file", "AddonPackages/A.Old.1.var")["locked"].AsBool);
            }
        }

        [Fact]
        public void Cleanup_pages()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                JSONNode r = Check("{\"mode\":\"cleanup\",\"limit\":1}");
                Assert.Equal(1, ((JSONArray)r["candidates"]).Count);
                Assert.Equal(1, r["nextOffset"].AsInt);
                Assert.Equal(2, r["total"].AsInt);
            }
        }

        [Fact]
        public void Cleanup_apply_moves_a_candidate_into_its_kind_folder_and_refreshes_once()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                JSONNode r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.1.var\",\"allpackages/a.dup.1.var\"]}");
                JSONNode old = Row(r, "moved", "package", "A.Old.1");
                Assert.Equal("AddonPackages/A.Old.1.var", old["from"].Value);
                Assert.Equal("DeletedPackages/OldVersions/A.Old.1.var", old["to"].Value);
                Assert.Equal("DeletedPackages/Duplicates/A.Dup.1.var", Row(r, "moved", "package", "A.Dup.1")["to"].Value);
                Assert.True(box.OnDisk("DeletedPackages/OldVersions/A.Old.1.var"));
                Assert.False(box.OnDisk("AddonPackages/A.Old.1.var"));
                Assert.True(box.OnDisk("AddonPackages/A.Dup.1.var"));
                Assert.Equal(1, box.FullRefreshes.Count);
                Assert.True(r["refreshed"].AsBool);
            }
        }

        [Fact]
        public void Cleanup_apply_refuses_what_is_not_a_candidate_now()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                JSONNode r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.2.var\",\"AddonPackages/A.Dup.1.var\",\"../outside.var\"]}");
                Assert.Equal(0, ((JSONArray)r["moved"]).Count);
                Assert.Equal(3, ((JSONArray)r["skipped"]).Count);
                Assert.Contains("not a cleanup candidate", Row(r, "skipped", "file", "AddonPackages/A.Old.2.var")["reason"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.Old.2.var"));
                Assert.True(box.OnDisk("AddonPackages/A.Dup.1.var"));
                Assert.Equal(0, box.FullRefreshes.Count);
                Assert.False(r["refreshed"].AsBool);
            }
        }

        [Fact]
        public void Cleanup_apply_never_moves_a_locked_file()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                LockedPackagesManager.Instance.SetLocked("A.Old.1", true, false);
                JSONNode r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.1.var\",\"AllPackages/A.Dup.1.var\"]}");
                Assert.Equal("locked", Row(r, "skipped", "file", "AddonPackages/A.Old.1.var")["reason"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.Old.1.var"));
                Assert.NotNull(Row(r, "moved", "package", "A.Dup.1"));
            }
        }

        [Fact]
        public void Cleanup_apply_never_moves_an_excluded_file()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                VpbLocalDatabase.TryAddCleanupExcludes(new List<string> { "A.Old.1" });
                Assert.True(Row(Check("{\"mode\":\"cleanup\"}"), "candidates", "file", "AddonPackages/A.Old.1.var")["excluded"].AsBool);
                JSONNode r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.1.var\"]}");
                Assert.Contains("Exclude", Row(r, "skipped", "file", "AddonPackages/A.Old.1.var")["reason"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.Old.1.var"));
            }
        }

        [Fact]
        public void Cleanup_apply_never_moves_a_file_excluded_after_the_scan()
        {
            // Review W2 #6: the scan is kept until VaM's packages refresh; an Exclude tag added in VPB's
            // cleanup view since must still hold.
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                Assert.False(Row(Check("{\"mode\":\"cleanup\"}"), "candidates", "file", "AddonPackages/A.Old.1.var")["excluded"].AsBool);
                VpbLocalDatabase.TryAddCleanupExcludes(new List<string> { "A.Old.1" });
                JSONNode r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.1.var\"]}");
                Assert.Contains("Exclude", Row(r, "skipped", "file", "AddonPackages/A.Old.1.var")["reason"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.Old.1.var"));
            }
        }

        [Fact]
        public void The_toolbox_can_tell_a_package_scan_is_already_running()
        {
            // Review W2 minor 10: the toolbox scans on VaM's main thread; while an MCP worker holds the
            // scan lock it must say so rather than block VaM until the worker finishes.
            var field = typeof(GalleryPanel).GetField("s_VarFileScanLock",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(field);
            object scanLock = field.GetValue(null);
            Assert.False(GalleryPanel.IsVarCleanupScanRunning());
            using (var held = new System.Threading.ManualResetEvent(false))
            using (var release = new System.Threading.ManualResetEvent(false))
            {
                var t = new System.Threading.Thread(() =>
                {
                    lock (scanLock) { held.Set(); release.WaitOne(); }
                });
                t.Start();
                held.WaitOne();
                try { Assert.True(GalleryPanel.IsVarCleanupScanRunning()); }
                finally { release.Set(); t.Join(); }
            }
            Assert.False(GalleryPanel.IsVarCleanupScanRunning());
        }

        // Review A I4: delete skips a package the open scene uses unless force; cleanup moved it with no
        // check and no warning (an old version a scene pins is the common case).
        [Fact]
        public void Cleanup_apply_skips_what_the_open_scene_uses_unless_force()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                box.InUse.Add("A.Old.1");
                JSONNode r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.1.var\"]}");
                McpResultCheck.NoItems(r["moved"]);
                Assert.Equal(VpbMcpPackageCleanup.InUseReason, Row(r, "skipped", "file", "AddonPackages/A.Old.1.var")["reason"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.Old.1.var"));
                Assert.Equal(0, box.FullRefreshes.Count);

                r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.1.var\"],\"force\":true}");
                Assert.NotNull(Row(r, "moved", "package", "A.Old.1"));
                Assert.Contains("the open scene uses it", Values(Row(r, "warnings", "package", "A.Old.1")["warnings"]));
                Assert.True(box.OnDisk("DeletedPackages/OldVersions/A.Old.1.var"));
            }
        }

        [Fact]
        public void Cleanup_apply_skips_the_open_scenes_own_package_unless_force()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                box.ScenePackage = "A.Old.1";
                JSONNode r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.1.var\"]}");
                Assert.Equal(VpbMcpPackageCleanup.InUseReason, Row(r, "skipped", "file", "AddonPackages/A.Old.1.var")["reason"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.Old.1.var"));
            }
        }

        // A duplicate whose kept copy stays installed loses the scene nothing.
        [Fact]
        public void Cleanup_apply_moves_a_duplicate_the_open_scene_uses()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                box.InUse.Add("A.Dup.1");
                JSONNode r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AllPackages/A.Dup.1.var\"]}");
                Assert.NotNull(Row(r, "moved", "package", "A.Dup.1"));
                Assert.Null(Row(r, "warnings", "package", "A.Dup.1"));
                Assert.True(box.OnDisk("AddonPackages/A.Dup.1.var"));
            }
        }

        // Review A M8: the gallery purge removes by uid; a duplicate's uid is also its kept, installed
        // copy, which must not vanish from the open gallery.
        [Fact]
        public void Cleanup_apply_purges_only_packages_no_longer_installed()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                var purged = new List<string>();
                VpbMcpPackageDelete.AfterMove = moved => purged.AddRange(moved);
                JSONNode r = Delete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.1.var\",\"AllPackages/A.Dup.1.var\"]}");
                Assert.Equal(2, r["moved"].Count);
                Assert.Equal(new List<string> { "A.Old.1" }, purged);
            }
        }

        // Review A M3: between queueing the MCP scan and its worker taking the scan lock, the toolbox
        // must still see a scan coming, or its main-thread scan and the worker block each other.
        [Fact]
        public void The_toolbox_sees_an_mcp_scan_that_is_queued_but_not_yet_running()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                System.Action held = null;
                VpbMcpWorker.Start = work => held = work;
                VpbMcpPackageCleanup.WaitMs = 0;
                Assert.False(GalleryPanel.IsVarCleanupScanRunning());
                Assert.True(Check("{\"mode\":\"cleanup\"}")["pending"].AsBool);
                Assert.True(GalleryPanel.IsVarCleanupScanRunning());
                held();
                Assert.False(GalleryPanel.IsVarCleanupScanRunning());
            }
        }

        [Fact]
        public void Cleanup_apply_answers_busy_during_a_refresh()
        {
            using (var box = new McpPackageDeleteTests.Sandbox())
            {
                StageLibrary(box);
                VpbMcpPackageMoves.RefreshInProgress = () => true;
                VamMcpTools.Result r = CallDelete("{\"mode\":\"cleanup\",\"files\":[\"AddonPackages/A.Old.1.var\"]}");
                Assert.Equal("error", r.Status);
                Assert.Contains(VpbMcpPackageDelete.BusyMessage, r.Message);
                Assert.True(box.OnDisk("AddonPackages/A.Old.1.var"));
            }
        }
    }
}
