using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class McpPackageToolsTests
    {
        public McpPackageToolsTests(VamFixture vam) { }

        // Swaps every package source for a fake, and puts them all back on Dispose.
        private sealed class Fakes : IDisposable
        {
            private readonly Func<string, PackageStatus> _status = VpbMcpPackageStatus.Status;
            private readonly Func<string, List<string>> _scene = VpbMcpPackageStatus.SceneClosure;
            private readonly Func<string, HashSet<string>> _dependents = VpbMcpPackageStatus.Dependents;
            private readonly Func<List<string>> _missing = VpbMcpPackageStatus.MissingNames;
            private readonly Func<List<KeyValuePair<string, int>>> _groups = VpbMcpPackageStatus.InstalledGroups;
            private readonly Func<bool> _hubOn = VpbMcpPackageStatus.HubOn;
            private readonly Action<List<string>, Action<Dictionary<string, JSONClass>>> _hubFind = VpbMcpPackageStatus.HubFind;
            private readonly Func<string, bool> _installed = VpbMcpPackageStatus.Installed;

            public readonly List<List<string>> HubAsked = new List<List<string>>();

            public Fakes()
            {
                VpbMcpPackageStatus.Status = Where;
                VpbMcpPackageStatus.Installed = uid => Where(uid).Location != "missing";
                VpbMcpPackageStatus.SceneClosure = s => s == "A.Scene.1:/Saves/scene/s.json"
                    ? new List<string> { "B.Dep.2", "A.Scene.1", "C.Gone.1" } : null;
                VpbMcpPackageStatus.Dependents = p => p == "B.Dep.2"
                    ? new HashSet<string> { "A.Scene.1", "D.User.3" } : null;
                VpbMcpPackageStatus.MissingNames = () => new List<string> { "M.One.latest", "M.Two.latest", "M.Three.latest" };
                VpbMcpPackageStatus.InstalledGroups = () => new List<KeyValuePair<string, int>>
                {
                    new KeyValuePair<string, int>("O.Old", 2), new KeyValuePair<string, int>("O.Same", 5),
                };
                VpbMcpPackageStatus.HubOn = () => true;
                VpbMcpPackageStatus.HubFind = (names, done) => HubAsked.Add(new List<string>(names));
            }

            public void Dispose()
            {
                VpbMcpPackageStatus.Status = _status;
                VpbMcpPackageStatus.SceneClosure = _scene;
                VpbMcpPackageStatus.Dependents = _dependents;
                VpbMcpPackageStatus.MissingNames = _missing;
                VpbMcpPackageStatus.InstalledGroups = _groups;
                VpbMcpPackageStatus.HubOn = _hubOn;
                VpbMcpPackageStatus.HubFind = _hubFind;
                VpbMcpPackageStatus.Installed = _installed;
            }
        }

        [Fact]
        public void Scene_missing_count_covers_the_whole_closure_not_one_page()
        {
            using (new Fakes())
            {
                JSONNode r = Ok("{\"mode\":\"scene_packages\",\"scene\":\"A.Scene.1:/Saves/scene/s.json\",\"limit\":1}");
                Assert.Equal(1, r["packages"].Count);
                Assert.Equal(1, r["missingCount"].AsInt);
            }
        }

        // Live: load of Someone.Scene.1 reported Other.Outfit.latest missing,
        // which Creator.Look.1 (installed, in its graph) needs, while status read only the root's
        // own list. VarPackage.InstallRecursive follows each installed dependency's own list.
        [Fact]
        public void Missing_dependencies_follow_each_installed_dependency_as_vpb_load_does()
        {
            var deps = new Dictionary<string, string[]>
            {
                { "A.Root.1", new[] { "B.Mid.latest", "D.Gone.1" } },
                { "B.Mid.2", new[] { "C.Gone.latest", "A.Root.1", "D.Gone.1" } },
            };
            var installed = new Dictionary<string, string> { { "B.Mid.latest", "B.Mid.2" }, { "A.Root.1", "A.Root.1" } };
            List<string> missing = VpbMcpPackageStatus.MissingInGraph("A.Root.1",
                u => deps.ContainsKey(u) ? deps[u] : new string[0],
                (dep, referrer) => installed.ContainsKey(dep) ? installed[dep] : null);
            missing.Sort(StringComparer.Ordinal);
            Assert.Equal(new List<string> { "C.Gone.latest", "D.Gone.1" }, missing);
        }

        // Live: a package vam-mcp's installer had just written to AddonPackages read "missing",
        // because VPB had not scanned it yet. On disk but not in VPB's index is its own state.
        [Fact]
        public void A_var_in_addonpackages_that_vpb_has_not_scanned_is_unscanned_not_missing()
        {
            Assert.Equal("addon", VpbMcpPackageStatus.LocationOf("AddonPackages/A/A.P.1.var", false));
            Assert.Equal("library", VpbMcpPackageStatus.LocationOf("AllPackages/A.P.1.var", false));
            Assert.Equal("unscanned", VpbMcpPackageStatus.LocationOf(null, true));
            Assert.Equal("missing", VpbMcpPackageStatus.LocationOf(null, false));
        }

        [Fact]
        public void Check_description_says_unscanned_clears_with_a_refresh()
        {
            string d = VpbMcpPackages.CheckDescription;
            Assert.Contains("unscanned", d);
            Assert.Contains("load_packages refresh", d);
        }

        private static PackageStatus Where(string uid)
        {
            var s = new PackageStatus { Package = uid, MissingDependencies = new List<string>() };
            if (uid.StartsWith("A.")) s.Location = "addon";
            else if (uid.StartsWith("B.")) { s.Location = "library"; s.Dependents = 2; }
            else { s.Location = "missing"; s.MissingDependencies.Add("X.Y.1"); }
            s.RegisteredInVam = s.Location == "addon";
            return s;
        }

        private static VamMcpTools.Result Call(string json)
        {
            return VpbMcpPackages.RunToEnd(new VamMcpTools.Args((JSONClass)JSON.Parse(json)));
        }

        private static JSONNode Ok(string json)
        {
            return McpResultCheck.Ok((t, j) => Call(j), VpbMcpPackages.OutputSchemaOf, VpbMcpPackages.CheckTool, json);
        }

        private static string Error(string json)
        {
            VamMcpTools.Result r = Call(json);
            Assert.Equal("error", r.Status);
            return r.Message;
        }

        [Fact]
        public void Status_reports_each_location_distinctly()
        {
            using (new Fakes())
            {
                JSONNode r = Ok("{\"mode\":\"status\",\"packages\":[\"A.P.1\",\"B.P.1\",\"C.P.1\"]}");
                Assert.Equal(3, r["packages"].Count);
                Assert.Equal("addon", r["packages"][0]["location"].Value);
                Assert.Equal("library", r["packages"][1]["location"].Value);
                Assert.Equal("missing", r["packages"][2]["location"].Value);
                Assert.True(r["packages"][0]["registeredInVam"].AsBool);
                Assert.False(r["packages"][1]["registeredInVam"].AsBool);
                Assert.Equal("X.Y.1", r["packages"][2]["missingDependencies"][0].Value);
                Assert.Equal(2, r["packages"][1]["dependents"].AsInt);
            }
        }

        [Fact]
        public void Status_caps_at_fifty()
        {
            using (new Fakes())
            {
                var many = new List<string>();
                for (int i = 0; i < 51; i++) many.Add("\"A.P." + (i + 1) + "\"");
                string msg = Error("{\"mode\":\"status\",\"packages\":[" + string.Join(",", many.ToArray()) + "]}");
                Assert.Contains("1 to 50", msg);
            }
        }

        [Fact]
        public void Scene_packages_lists_closure_with_status()
        {
            using (new Fakes())
            {
                JSONNode r = Ok("{\"mode\":\"scene_packages\",\"scene\":\"A.Scene.1:/Saves/scene/s.json\"}");
                Assert.Equal(3, r["total"].AsInt);
                // Sorted by name, each with its status.
                Assert.Equal("A.Scene.1", r["packages"][0]["package"].Value);
                Assert.Equal("B.Dep.2", r["packages"][1]["package"].Value);
                Assert.Equal("missing", r["packages"][2]["location"].Value);
                Assert.Equal(1, r["missingCount"].AsInt);
                Assert.Contains("does not know", Error("{\"mode\":\"scene_packages\",\"scene\":\"Q.Q.1:/Saves/scene/n.json\"}"));
            }
        }

        [Fact]
        public void Dependents_of_unknown_package_is_empty_not_error()
        {
            using (new Fakes())
            {
                JSONNode none = Ok("{\"mode\":\"dependents\",\"package\":\"C.Nope.1\"}");
                Assert.False(none["known"].AsBool);
                Assert.Equal(0, none["dependents"].Count);
                JSONNode some = Ok("{\"mode\":\"dependents\",\"package\":\"B.Dep.2\"}");
                Assert.True(some["known"].AsBool);
                Assert.Equal("A.Scene.1", some["dependents"][0].Value);
                Assert.Equal("D.User.3", some["dependents"][1].Value);
                Assert.Equal(2, some["total"].AsInt);
            }
        }

        [Fact]
        public void Scan_whitelist_shape()
        {
            using (new TempInstall("mcppkgs"))
            {
                ScanWhitelistManager.Reload();
                try
                {
                    JSONNode r = Ok("{\"mode\":\"scan_whitelist\"}");
                    Assert.True(r["enabled"].AsBool, "a fresh install starts with VPB's fail-closed, enabled-empty whitelist");
                    Assert.Equal(0, r["folders"].Count);
                    Assert.NotNull(r["folders"] as JSONArray);
                    Assert.NotNull(r["allowedPackages"] as JSONArray);
                    Assert.NotNull(r["temporaryAllowedPackages"] as JSONArray);
                    Assert.True(((JSONClass)r).HasKey("scanAllowed"));
                    Assert.True(((JSONClass)r).HasKey("scanBlocked"));
                }
                finally { ScanWhitelistManager.Reload(); }
            }
        }

        [Fact]
        public void Missing_reports_hub_off_when_singleton_null()
        {
            using (var f = new Fakes())
            {
                VpbMcpPackageStatus.HubOn = () => false;
                JSONNode r = Ok("{\"mode\":\"missing\"}");
                Assert.Equal("off", r["hub"].Value);
                Assert.Equal(3, r["total"].AsInt);
                Assert.Equal("M.One.latest", r["items"][0]["package"].Value);
                Assert.Empty(f.HubAsked);
            }
        }

        [Fact]
        public void Missing_resolves_against_the_hub_when_it_answers()
        {
            using (var f = new Fakes())
            {
                VpbMcpPackageStatus.HubFind = (names, done) =>
                {
                    f.HubAsked.Add(new List<string>(names));
                    var found = new Dictionary<string, JSONClass>();
                    var row = new JSONClass();
                    row["filename"] = "M.One.4.var";
                    row["resource_id"] = "77";
                    found["M.One.latest"] = row;
                    done(found);
                };
                JSONNode r = Ok("{\"mode\":\"missing\"}");
                Assert.Equal("on", r["hub"].Value);
                Assert.True(r["items"][0]["onHub"].AsBool);
                Assert.Equal("M.One.4.var", r["items"][0]["hubFile"].Value);
                Assert.False(r["items"][1]["onHub"].AsBool);
            }
        }

        [Fact]
        public void Missing_job_returns_pending_with_partial_results_at_cap()
        {
            using (var f = new Fakes())
            {
                JSONNode r = Ok("{\"mode\":\"missing\"}");
                Assert.True(r["pending"].AsBool);
                Assert.Equal("pending", r["hub"].Value);
                Assert.Equal(3, r["items"].Count);
                Assert.Single(f.HubAsked);
            }
        }

        [Fact]
        public void Missing_pages_by_offset()
        {
            using (var f = new Fakes())
            {
                VpbMcpPackageStatus.HubOn = () => false;
                JSONNode first = Ok("{\"mode\":\"missing\",\"limit\":2}");
                Assert.Equal(2, first["items"].Count);
                Assert.Equal(2, first["nextOffset"].AsInt);
                JSONNode second = Ok("{\"mode\":\"missing\",\"offset\":2,\"limit\":2}");
                Assert.Equal(1, second["items"].Count);
                Assert.Equal("M.Two.latest", second["items"][0]["package"].Value); // sorted: One, Three, Two
                Assert.False(((JSONClass)second).HasKey("nextOffset"));
            }
        }

        [Fact]
        public void Outdated_lists_groups_the_hub_has_newer()
        {
            using (var f = new Fakes())
            {
                VpbMcpPackageStatus.HubFind = (names, done) =>
                {
                    f.HubAsked.Add(new List<string>(names));
                    var found = new Dictionary<string, JSONClass>();
                    var a = new JSONClass(); a["version"] = "7"; found["O.Old.latest"] = a;
                    var b = new JSONClass(); b["filename"] = "O.Same.5.var"; found["O.Same.latest"] = b;
                    done(found);
                };
                JSONNode r = Ok("{\"mode\":\"outdated\"}");
                Assert.Equal(1, r["items"].Count);
                Assert.Equal("O.Old", r["items"][0]["package"].Value);
                Assert.Equal(2, r["items"][0]["installed"].AsInt);
                Assert.Equal(7, r["items"][0]["hubVersion"].AsInt);
                Assert.Equal(2, r["scanned"].AsInt);
                Assert.Equal(new List<string> { "O.Old.latest", "O.Same.latest" }, f.HubAsked[0]);
            }
        }

        [Fact]
        public void Outdated_without_the_hub_says_so()
        {
            using (new Fakes())
            {
                VpbMcpPackageStatus.HubOn = () => false;
                JSONNode r = Ok("{\"mode\":\"outdated\"}");
                Assert.Equal("off", r["hub"].Value);
                Assert.Equal(0, r["items"].Count);
            }
        }

        [Fact]
        public void Snapshot_state_returns_a_copy()
        {
            OnDemandSnapshot first = VamOnDemandLoader.SnapshotState();
            first.RegisteredOnDemand.Add("Mutated.ByTest.1");
            first.LastFailedTicks["Mutated.ByTest.1"] = 1;
            OnDemandSnapshot second = VamOnDemandLoader.SnapshotState();
            Assert.DoesNotContain("Mutated.ByTest.1", second.RegisteredOnDemand);
            Assert.False(second.LastFailedTicks.ContainsKey("Mutated.ByTest.1"));
        }

        [Theory]
        [InlineData("{\"mode\":\"status\",\"packages\":[]}", "1 to 50")]
        [InlineData("{\"mode\":\"status\"}", "'packages' is required")]
        [InlineData("{\"mode\":\"missing\",\"limit\":101}", "'limit'")]
        [InlineData("{\"mode\":\"dependents\",\"package\":\"B.Dep.2\",\"scene\":\"x\"}", "not an argument of this mode")]
        public void Bad_values_are_refused(string json, string named)
        {
            using (new Fakes())
                Assert.Contains(named, Error(json));
        }
    }
}
