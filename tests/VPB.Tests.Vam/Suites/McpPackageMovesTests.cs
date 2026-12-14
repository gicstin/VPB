using System;
using System.Collections.Generic;
using System.IO;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class McpPackageMovesTests
    {
        public McpPackageMovesTests(VamFixture vam) { }

        // A sandbox install with a package registry, the refresh counted instead of run.
        private sealed class Sandbox : IDisposable
        {
            public readonly TempInstall Install = new TempInstall("mcpmoves");
            public readonly VamLibrary Library;
            public readonly List<List<string>> Refreshes = new List<List<string>>();
            public readonly List<string> FullRefreshes = new List<string>();
            private readonly Func<bool> _busy = VpbMcpPackageMoves.RefreshInProgress;
            private readonly Func<ICollection<string>> _inUse = VpbMcpPackageMoves.InUseByScene;
            private readonly Action<string, List<string>> _refresh = VpbMcpPackageMoves.Refresh;
            private readonly Action<string> _fullRefresh = VpbMcpPackageMoves.FullRefresh;

            public Sandbox()
            {
                Library = new VamLibrary(Install);
                ScanWhitelistManager.Reload();
                VpbMcpPackageMoves.RefreshInProgress = () => false;
                VpbMcpPackageMoves.InUseByScene = () => new List<string>();
                VpbMcpPackageMoves.Refresh = (reason, moved) => Refreshes.Add(new List<string>(moved));
                VpbMcpPackageMoves.FullRefresh = reason => FullRefreshes.Add(reason);
            }

            /// <summary>A real .var in AllPackages (or AddonPackages), registered with VPB's FileManager.</summary>
            public VarPackage Stage(string creator, string name, int version, string dir = "AllPackages", params string[] deps)
            {
                var fixture = new VarFixture(creator, name, version).WithMeta();
                fixture.WriteTo(Install.PathTo(dir));
                VarPackage p = fixture.AsPackage(dir);
                p.RecursivePackageDependencies = new List<string>(deps);
                return Library.Register(p);
            }

            public bool OnDisk(string relative) { return File.Exists(Install.PathTo(relative.Split('/'))); }

            public void Dispose()
            {
                VpbMcpPackageMoves.RefreshInProgress = _busy;
                VpbMcpPackageMoves.InUseByScene = _inUse;
                VpbMcpPackageMoves.Refresh = _refresh;
                VpbMcpPackageMoves.FullRefresh = _fullRefresh;
                ScanWhitelistManager.Reload();
                Library.Dispose();
                Install.Dispose();
            }
        }

        private static VamMcpTools.Result Call(string json)
        {
            return VpbMcpPackages.RunLoad(new VamMcpTools.Args((JSONClass)JSON.Parse(json)));
        }

        private static JSONNode Ok(string json)
        {
            return McpResultCheck.Ok((t, j) => Call(j), VpbMcpPackages.OutputSchemaOf, VpbMcpPackages.LoadTool, json);
        }

        private static JSONNode Skip(JSONNode r, string package)
        {
            foreach (JSONNode s in (JSONArray)r["skipped"]) if (s["package"].Value == package) return s;
            return null;
        }

        [Fact]
        public void Load_moves_package_and_dependency_and_refreshes_once()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "Dep", 1);
                box.Stage("A", "Root", 1, "AllPackages", "A.Dep.1");
                JSONNode r = Ok("{\"mode\":\"load\",\"packages\":[\"A.Root.1\"]}");
                Assert.Equal(2, r["moved"].Count);
                Assert.True(box.OnDisk("AddonPackages/A.Root.1.var"));
                Assert.True(box.OnDisk("AddonPackages/A.Dep.1.var"));
                Assert.Single(box.Refreshes);
                Assert.Contains("A.Dep.1", box.Refreshes[0]);
                Assert.True(r["refreshed"].AsBool);
            }
        }

        // VPB's install byte-copies the .var: up to 50 packages and their dependencies in one frame froze
        // VaM, and a hub that gave up first lost the move list the agent needs to undo. One requested
        // package (with its dependencies) per frame; one refresh at the end.
        [Fact]
        public void Load_moves_one_requested_package_per_frame()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "One", 1);
                box.Stage("A", "Two", 1);
                VamMcpTools.Job job = VpbMcpPackages.StartLoad(new VamMcpTools.Args(
                    (JSONClass)JSON.Parse("{\"mode\":\"load\",\"packages\":[\"A.One.1\",\"A.Two.1\"]}")));
                Assert.Null(job.Step());
                Assert.True(box.OnDisk("AddonPackages/A.One.1.var"));
                Assert.False(box.OnDisk("AddonPackages/A.Two.1.var"));
                Assert.Empty(box.Refreshes);
                VamMcpTools.Result r = null;
                for (int i = 1; i < job.MaxSteps && r == null; i++) r = job.Step();
                Assert.NotNull(r);
                Assert.Equal("ok", r.Status);
                Assert.Equal(2, r.Content["moved"].Count);
                Assert.True(box.OnDisk("AddonPackages/A.Two.1.var"));
                Assert.Single(box.Refreshes);
            }
        }

        // Review A M9: a VaM refresh that starts mid-job stops the moves (delete, unload and restore refuse
        // during one); what moved is reported and the rest is named.
        [Fact]
        public void Load_stops_when_vam_starts_refreshing_mid_job()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "One", 1);
                box.Stage("A", "Two", 1);
                VamMcpTools.Job job = VpbMcpPackages.StartLoad(new VamMcpTools.Args(
                    (JSONClass)JSON.Parse("{\"mode\":\"load\",\"packages\":[\"A.One.1\",\"A.Two.1\"]}")));
                Assert.Null(job.Step());
                VpbMcpPackageMoves.RefreshInProgress = () => true;
                VamMcpTools.Result r = job.Step();
                Assert.NotNull(r);
                Assert.Equal("ok", r.Status);
                Assert.Equal(1, r.Content["moved"].Count);
                Assert.False(box.OnDisk("AddonPackages/A.Two.1.var"));
                Assert.Equal("refresh_in_progress", Skip(r.Content, "A.Two.1")["reason"].Value);
                Assert.Contains("refresh", r.Content["note"].Value);
            }
        }

        // Seen live: with VPB's scan whitelist on, a loaded package sits in AddonPackages but VaM never
        // registers it, and the result read like success. VPB's own load does the same; the result says so.
        [Fact]
        public void Load_names_moved_packages_the_scan_whitelist_keeps_from_vam()
        {
            using (var box = new Sandbox())
            {
                Func<string, bool> was = VpbMcpPackageMoves.IsScanExcluded;
                VpbMcpPackageMoves.IsScanExcluded = uid => uid == "A.Root.1";
                try
                {
                    box.Stage("A", "Dep", 1);
                    box.Stage("A", "Root", 1, "AllPackages", "A.Dep.1");
                    JSONNode r = Ok("{\"mode\":\"load\",\"packages\":[\"A.Root.1\"]}");
                    Assert.Equal(new[] { "A.Root.1" }, new[] { r["scanExcluded"][0].Value });
                    Assert.Equal(1, r["scanExcluded"].Count);
                    // VPB registers a scan-excluded package on demand when a scene or plugin needs it
                    // (its CHANGELOG / en.md); whitelisting is only for seeing it in VaM's own browser now.
                    Assert.Contains("on demand", r["note"].Value);
                    Assert.Contains("whitelist_add_package", r["note"].Value);
                }
                finally { VpbMcpPackageMoves.IsScanExcluded = was; }
            }
        }

        [Fact]
        public void Load_without_dependencies_moves_only_the_package()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "Dep", 1);
                box.Stage("A", "Root", 1, "AllPackages", "A.Dep.1");
                JSONNode r = Ok("{\"mode\":\"load\",\"packages\":[\"A.Root.1\"],\"withDependencies\":false}");
                Assert.Equal(1, r["moved"].Count);
                Assert.False(box.OnDisk("AddonPackages/A.Dep.1.var"));
            }
        }

        [Fact]
        public void Load_moves_list_real_paths()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "Root", 1);
                JSONNode r = Ok("{\"mode\":\"load\",\"packages\":[\"A.Root.1\"]}");
                JSONNode m = r["moved"][0];
                Assert.Equal("A.Root.1", m["package"].Value);
                Assert.Equal("AllPackages/A.Root.1.var", m["from"].Value);
                Assert.Equal("AddonPackages/A.Root.1.var", m["to"].Value);
                Assert.False(box.OnDisk(m["from"].Value));
                Assert.True(box.OnDisk(m["to"].Value));
            }
        }

        [Fact]
        public void Unload_reverses_load()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "Root", 1);
                Ok("{\"mode\":\"load\",\"packages\":[\"A.Root.1\"]}");
                JSONNode r = Ok("{\"mode\":\"unload\",\"packages\":[\"A.Root.1\"]}");
                Assert.Equal("AddonPackages/A.Root.1.var", r["moved"][0]["from"].Value);
                Assert.Equal("AllPackages/A.Root.1.var", r["moved"][0]["to"].Value);
                Assert.True(box.OnDisk("AllPackages/A.Root.1.var"));
                Assert.False(box.OnDisk("AddonPackages/A.Root.1.var"));
                Assert.Equal(2, box.Refreshes.Count);
            }
        }

        [Fact]
        public void Load_does_not_overwrite_an_existing_target()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "Root", 1);
                string target = box.Install.PathTo("AddonPackages", "A.Root.1.var");
                File.WriteAllText(target, "someone else's file");
                JSONNode r = Ok("{\"mode\":\"load\",\"packages\":[\"A.Root.1\"]}");
                Assert.Equal(0, r["moved"].Count);
                Assert.Equal("target_exists", Skip(r, "A.Root.1")["reason"].Value);
                Assert.Equal("someone else's file", File.ReadAllText(target));
                Assert.True(box.OnDisk("AllPackages/A.Root.1.var"));
                Assert.False(r["refreshed"].AsBool);
                Assert.Empty(box.Refreshes);
            }
        }

        [Fact]
        public void Load_reports_missing_dependency()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "Root", 1, "AllPackages", "Z.Gone.3");
                JSONNode r = Ok("{\"mode\":\"load\",\"packages\":[\"A.Root.1\"]}");
                Assert.Equal(1, r["moved"].Count);
                Assert.Equal("Z.Gone.3", r["missingDependencies"][0].Value);
                Assert.Equal("not_found", Skip(Ok("{\"mode\":\"load\",\"packages\":[\"Q.Nope.1\"]}"), "Q.Nope.1")["reason"].Value);
            }
        }

        // A package written to AddonPackages from outside VPB (vam-mcp's installer, a copy by hand) is
        // not in VPB's index until VPB scans: refresh must run the scan the gallery's own Refresh
        // button runs, not the move-only sync, which takes in nothing it was not handed.
        [Fact]
        public void Refresh_runs_vpbs_full_scan_like_the_gallery_button()
        {
            using (var box = new Sandbox())
            {
                JSONNode r = Ok("{\"mode\":\"refresh\"}");
                Assert.Single(box.FullRefreshes);
                Assert.Empty(box.Refreshes);
                Assert.True(r["scheduled"].AsBool);
            }
        }

        [Fact]
        public void Load_refused_while_vam_refreshes()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "Root", 1);
                VpbMcpPackageMoves.RefreshInProgress = () => true;
                VamMcpTools.Result r = Call("{\"mode\":\"load\",\"packages\":[\"A.Root.1\"]}");
                Assert.Equal("error", r.Status);
                Assert.Contains("refresh", r.Message);
                Assert.True(box.OnDisk("AllPackages/A.Root.1.var"));
            }
        }

        [Fact]
        public void Install_outcome_names_each_reason()
        {
            using (var box = new Sandbox())
            {
                VarPackage.InstallOutcome o;
                Assert.True(box.Stage("O", "Moved", 1).InstallSelf(out o));
                Assert.Equal(VarPackage.InstallOutcome.Moved, o);

                Assert.False(box.Stage("O", "Here", 1, "AddonPackages").InstallSelf(out o));
                Assert.Equal(VarPackage.InstallOutcome.AlreadyLoaded, o);

                VarPackage exists = box.Stage("O", "Exists", 1);
                File.WriteAllText(box.Install.PathTo("AddonPackages", "O.Exists.1.var"), "x");
                Assert.False(exists.InstallSelf(out o));
                Assert.Equal(VarPackage.InstallOutcome.TargetExists, o);

                VarPackage dir = box.Stage("O", "Dir", 1);
                Directory.CreateDirectory(box.Install.PathTo("AddonPackages", "O.Dir.1.var"));
                Assert.False(dir.InstallSelf(out o));
                Assert.Equal(VarPackage.InstallOutcome.DirectoryInTheWay, o);

                // The public call keeps its old answer for each case.
                Assert.True(box.Stage("P", "Moved", 1).InstallSelf());
                Assert.False(box.Stage("P", "Here", 1, "AddonPackages").InstallSelf());
                VarPackage pe = box.Stage("P", "Exists", 1);
                File.WriteAllText(box.Install.PathTo("AddonPackages", "P.Exists.1.var"), "x");
                Assert.False(pe.InstallSelf());

                VarPackage.UninstallOutcome u;
                Assert.False(box.Stage("U", "Lib", 1).UninstallSelf(out u));
                Assert.Equal(VarPackage.UninstallOutcome.NotLoaded, u);
                VarPackage clash = box.Stage("U", "Clash", 1, "AddonPackages");
                File.WriteAllText(box.Install.PathTo("AllPackages", "U.Clash.1.var"), "x");
                Assert.False(clash.UninstallSelf(out u));
                Assert.Equal(VarPackage.UninstallOutcome.TargetExists, u);
                Assert.True(box.Stage("U", "Back", 1, "AddonPackages").UninstallSelf(out u));
                Assert.Equal(VarPackage.UninstallOutcome.Moved, u);
            }
        }

        // The saved scene file misses what was added since the last save (or everything, for a scene
        // never saved); the open scene is what VaM has loaded.
        [Fact]
        public void A_package_only_the_open_scene_uses_counts_as_in_use()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "Saved", 1);
                box.Stage("A", "Added", 1);
                string live = "{\"atoms\":[{\"id\":\"Person\",\"storables\":[{\"id\":\"geometry\","
                    + "\"clothing\":[{\"id\":\"A.Added.1:/Custom/Clothing/Female/A/Top/Top.vam\"}]}]}]}";
                using (new ClearingDependencyReader("A.Added.1", "A.AddedDep.1"))
                {
                    ICollection<string> inUse = VpbMcpPackageMoves.InUseIn(new List<string> { "A.Saved.1" }, live);
                    Assert.Contains("A.Saved.1", inUse);
                    Assert.Contains("A.Added.1", inUse);
                    Assert.Contains("A.AddedDep.1", inUse);
                    Assert.Contains("A.Added.1", VpbMcpPackageMoves.InUseIn(null, live));
                    Assert.Empty(VpbMcpPackageMoves.InUseIn(null, null));
                }
            }
        }

        // VPB's TryReadRecursiveDependencyUids CLEARS the set it is given: reading several packages'
        // dependencies into one set kept only the last package's.
        [Fact]
        public void Dependencies_of_several_packages_add_up()
        {
            using (new ClearingDependencyReader("A.One.1", "A.OneDep.1", "A.Two.1", "A.TwoDep.1"))
            {
                var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                VpbMcpPackageStatus.AddWithDependencies("A.One.1", all);
                VpbMcpPackageStatus.AddWithDependencies("A.Two.1", all);
                Assert.Equal(new[] { "A.One.1", "A.OneDep.1", "A.Two.1", "A.TwoDep.1" },
                    new SortedSet<string>(all, StringComparer.Ordinal));
            }
        }

        /// <summary>Stands in for VPB's dependency read, which clears its output set first.</summary>
        private sealed class ClearingDependencyReader : IDisposable
        {
            private readonly Func<string, HashSet<string>, bool> _read = VpbMcpPackageStatus.ReadDependencies;

            /// <param name="pairs">package, dependency, package, dependency, ...</param>
            public ClearingDependencyReader(params string[] pairs)
            {
                VpbMcpPackageStatus.ReadDependencies = (uid, into) =>
                {
                    into.Clear();
                    for (int i = 0; i + 1 < pairs.Length; i += 2)
                        if (pairs[i] == uid) into.Add(pairs[i + 1]);
                    return true;
                };
            }

            public void Dispose() { VpbMcpPackageStatus.ReadDependencies = _read; }
        }

        [Fact]
        public void Unload_of_package_in_use_needs_force()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "Root", 1, "AddonPackages");
                VpbMcpPackageMoves.InUseByScene = () => new List<string> { "A.Root.1" };
                JSONNode r = Ok("{\"mode\":\"unload\",\"packages\":[\"A.Root.1\"]}");
                Assert.Equal("in_use_by_scene", Skip(r, "A.Root.1")["reason"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.Root.1.var"));
                JSONNode forced = Ok("{\"mode\":\"unload\",\"packages\":[\"A.Root.1\"],\"force\":true}");
                Assert.Equal(1, forced["moved"].Count);
                Assert.True(box.OnDisk("AllPackages/A.Root.1.var"));
            }
        }

        // Review A M10: VPB moves an auto-install package back into AddonPackages at the next start, so
        // the unload does not stick; the reply says so, as delete's warnings do.
        [Fact]
        public void Unload_warns_when_the_package_is_marked_for_auto_install()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "Auto", 1, "AddonPackages");
                box.Stage("A", "Plain", 1, "AddonPackages");
                FileEntry.SetAutoInstallKey("A.Auto.1", true);
                JSONNode r = Ok("{\"mode\":\"unload\",\"packages\":[\"A.Auto.1\",\"A.Plain.1\"]}");
                Assert.Equal(2, r["moved"].Count);
                JSONArray warned = (JSONArray)r["warnings"];
                Assert.Equal(1, warned.Count);
                Assert.Equal("A.Auto.1", warned[0]["package"].Value);
                Assert.Contains("auto-install", warned[0]["warnings"][0].Value);
            }
        }

        [Fact]
        public void Whitelist_add_is_next_refresh_remove_is_next_start()
        {
            using (new Sandbox())
            {
                JSONNode add = Ok("{\"mode\":\"whitelist_add_folder\",\"folder\":\"AddonPackages/Fav\"}");
                Assert.Equal("next_refresh", add["takesEffect"].Value);
                Assert.Equal(0, add["before"]["folders"].Count);
                Assert.Equal("AddonPackages/Fav", add["after"]["folders"][0].Value);
                JSONNode rem = Ok("{\"mode\":\"whitelist_remove_folder\",\"folder\":\"AddonPackages/Fav\"}");
                Assert.Equal("next_start", rem["takesEffect"].Value);
                Assert.Equal(0, rem["after"]["folders"].Count);
                Assert.Equal("next_refresh", Ok("{\"mode\":\"whitelist_add_package\",\"package\":\"A.B.1\"}")["takesEffect"].Value);
                Assert.Equal("next_start", Ok("{\"mode\":\"whitelist_remove_package\",\"package\":\"A.B.1\"}")["takesEffect"].Value);
                JSONNode off = Ok("{\"mode\":\"whitelist_disable\"}");
                Assert.Equal("next_start", off["takesEffect"].Value);
                Assert.Contains("full scan", off["note"].Value);
                Assert.False(off["after"]["enabled"].AsBool);
                Assert.True(Ok("{\"mode\":\"whitelist_enable\"}")["after"]["enabled"].AsBool);
            }
        }

        [Fact]
        public void Whitelist_change_is_saved()
        {
            using (new Sandbox())
            {
                Ok("{\"mode\":\"whitelist_add_folder\",\"folder\":\"AddonPackages/Kept\"}");
                ScanWhitelistManager.Reload();
                Assert.Contains("AddonPackages/Kept", ScanWhitelistManager.Instance.GetWhitelistedFolders());
            }
        }

        // Review A M5: VPB's whitelist save logs and swallows a failure; the reply must not say saved.
        [Fact]
        public void Whitelist_says_when_vpb_could_not_save_it()
        {
            using (var box = new Sandbox())
            {
                Assert.True(Ok("{\"mode\":\"whitelist_add_folder\",\"folder\":\"AddonPackages/A\"}")["saved"].AsBool);
                // A folder where VPB writes its temp file makes the save fail inside VPB.
                box.Install.EnsureDir("Saves", "PluginData", "VPB", "scan_whitelist.json.tmp");
                JSONNode r = Ok("{\"mode\":\"whitelist_add_folder\",\"folder\":\"AddonPackages/B\"}");
                Assert.True(r["changed"].AsBool);
                Assert.False(r["saved"].AsBool);
                Assert.Contains("could not save", r["note"].Value);
            }
        }
    }
}
