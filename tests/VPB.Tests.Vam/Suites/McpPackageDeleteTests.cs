using System;
using System.Collections.Generic;
using System.IO;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// check_packages delete_check / deleted and delete_packages: VPB's own delete rules and mover, with
    /// nothing ever deleted for good (moves into DeletedPackages; restore puts a file back in the library).
    /// </summary>
    [Collection(VamCollection.Name)]
    public class McpPackageDeleteTests
    {
        public McpPackageDeleteTests(VamFixture vam) { }

        internal sealed class Sandbox : IDisposable
        {
            public readonly TempInstall Install = new TempInstall("mcpdelete");
            public readonly VamLibrary Library;
            public readonly List<string> FullRefreshes = new List<string>();
            public readonly List<string> InUse = new List<string>();
            public string ScenePackage;
            private readonly Func<bool> _busy = VpbMcpPackageMoves.RefreshInProgress;
            private readonly Func<ICollection<string>> _inUse = VpbMcpPackageMoves.InUseByScene;
            private readonly Action<string> _fullRefresh = VpbMcpPackageMoves.FullRefresh;
            private readonly Func<string> _scenePkg = VpbMcpPackageDelete.CurrentScenePackage;
            private readonly Action<List<string>> _afterMove = VpbMcpPackageDelete.AfterMove;

            public Sandbox()
            {
                Library = new VamLibrary(Install);
                ScanWhitelistManager.Reload();
                VpbMcpPackageMoves.RefreshInProgress = () => false;
                VpbMcpPackageMoves.InUseByScene = () => new List<string>(InUse);
                VpbMcpPackageMoves.FullRefresh = reason => FullRefreshes.Add(reason);
                VpbMcpPackageDelete.CurrentScenePackage = () => ScenePackage;
                VpbMcpPackageDelete.AfterMove = moved => { };
            }

            public VarPackage Stage(string creator, string name, int version, string dir = "AddonPackages")
            {
                var fixture = new VarFixture(creator, name, version).WithMeta();
                fixture.WriteTo(Install.PathTo(dir));
                return Library.Register(fixture.AsPackage(dir));
            }

            public bool OnDisk(string relative) { return File.Exists(Install.PathTo(relative.Split('/'))); }

            public string Deleted(string file, string sub = null)
            {
                string dir = sub == null ? Install.EnsureDir("DeletedPackages") : Install.EnsureDir("DeletedPackages", sub);
                string path = Path.Combine(dir, file);
                File.WriteAllText(path, "var");
                return path;
            }

            public void Dispose()
            {
                VpbMcpPackageMoves.RefreshInProgress = _busy;
                VpbMcpPackageMoves.InUseByScene = _inUse;
                VpbMcpPackageMoves.FullRefresh = _fullRefresh;
                VpbMcpPackageDelete.CurrentScenePackage = _scenePkg;
                VpbMcpPackageDelete.AfterMove = _afterMove;
                ScanWhitelistManager.Reload();
                Library.Dispose();
                Install.Dispose();
            }
        }

        internal static JSONNode Check(string json)
        {
            return McpResultCheck.Ok((t, j) => VpbMcpPackages.RunToEnd(new VamMcpTools.Args((JSONClass)JSON.Parse(j))),
                VpbMcpPackages.OutputSchemaOf, VpbMcpPackages.CheckTool, json);
        }

        private static JSONNode Verdict(JSONNode r, string package)
        {
            foreach (JSONNode v in (JSONArray)r["verdicts"]) if (v["package"].Value == package) return v;
            return null;
        }

        [Fact]
        public void Delete_check_changes_nothing()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                JSONNode r = Check("{\"mode\":\"delete_check\",\"packages\":[\"A.P.1\"]}");
                Assert.Equal("delete", Verdict(r, "A.P.1")["verdict"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.P.1.var"));
                Assert.False(Directory.Exists(box.Install.PathTo("DeletedPackages")));
                Assert.Empty(box.FullRefreshes);
            }
        }

        [Fact]
        public void Delete_check_marks_locked_blocked_and_open_scene_in_use()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "Locked", 1);
                box.Stage("A", "Scene", 1);
                box.Stage("A", "Dep", 1);
                LockedPackagesManager.Instance.SetLocked("A.Locked.1", true);
                box.ScenePackage = "A.Scene.1";
                box.InUse.Add("A.Dep.1");

                JSONNode r = Check("{\"mode\":\"delete_check\",\"packages\":[\"A.Locked.1\",\"A.Scene.1\",\"A.Dep.1\"]}");
                Assert.Equal("blocked", Verdict(r, "A.Locked.1")["verdict"].Value);
                Assert.Equal("locked", Verdict(r, "A.Locked.1")["reason"].Value);
                Assert.Equal("in_use", Verdict(r, "A.Scene.1")["verdict"].Value);
                Assert.Equal("in_use", Verdict(r, "A.Dep.1")["verdict"].Value);
            }
        }

        [Fact]
        public void Deleted_lists_newest_first_with_subfolders()
        {
            using (var box = new Sandbox())
            {
                string older = box.Deleted("A.Old.1.var");
                string newer = box.Deleted("A.New.2.var", "OldVersions");
                File.SetLastWriteTimeUtc(older, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                File.SetLastWriteTimeUtc(newer, new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));

                JSONNode r = Check("{\"mode\":\"deleted\"}");
                JSONArray files = (JSONArray)r["files"];
                Assert.Equal(2, files.Count);
                Assert.Equal("DeletedPackages/OldVersions/A.New.2.var", files[0]["file"].Value);
                Assert.Equal("A.New.2", files[0]["package"].Value);
                Assert.Equal("DeletedPackages/A.Old.1.var", files[1]["file"].Value);
                Assert.Equal(2, r["total"].AsInt);
            }
        }

        [Fact]
        public void Deleted_ignores_non_var_files()
        {
            using (var box = new Sandbox())
            {
                box.Deleted("A.P.1.var");
                box.Deleted("notes.txt");
                JSONNode r = Check("{\"mode\":\"deleted\"}");
                Assert.Equal(1, ((JSONArray)r["files"]).Count);
            }
        }

        private static VamMcpTools.Result CallDelete(string json)
        {
            return VpbMcpPackages.RunDelete(new VamMcpTools.Args((JSONClass)JSON.Parse(json)));
        }

        private static JSONNode Delete(string json)
        {
            return McpResultCheck.Ok((t, j) => CallDelete(j), VpbMcpPackages.OutputSchemaOf, VpbMcpPackages.DeleteTool, json);
        }

        private static JSONNode Row(JSONNode r, string list, string package)
        {
            foreach (JSONNode s in (JSONArray)r[list]) if (s["package"].Value == package) return s;
            return null;
        }

        [Fact]
        public void Delete_moves_to_DeletedPackages_and_refreshes_once()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                box.Stage("B", "Q", 1, "AllPackages");
                JSONNode r = Delete("{\"mode\":\"delete\",\"packages\":[\"A.P.1\",\"B.Q.1\"]}");
                Assert.Equal("AddonPackages/A.P.1.var", Row(r, "moved", "A.P.1")["from"].Value);
                Assert.Equal("DeletedPackages/A.P.1.var", Row(r, "moved", "A.P.1")["to"].Value);
                Assert.Equal("DeletedPackages/B.Q.1.var", Row(r, "moved", "B.Q.1")["to"].Value);
                Assert.False(box.OnDisk("AddonPackages/A.P.1.var"));
                Assert.True(box.OnDisk("DeletedPackages/A.P.1.var"));
                Assert.True(box.OnDisk("DeletedPackages/B.Q.1.var"));
                Assert.Single(box.FullRefreshes);
            }
        }

        [Fact]
        public void Delete_never_moves_a_locked_package()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                LockedPackagesManager.Instance.SetLocked("A.P.1", true);
                JSONNode r = Delete("{\"mode\":\"delete\",\"packages\":[\"A.P.1\"],\"force\":true}");
                Assert.Equal("locked", Row(r, "skipped", "A.P.1")["reason"].Value);
                McpResultCheck.NoItems(r["moved"]);
                Assert.True(box.OnDisk("AddonPackages/A.P.1.var"));
                Assert.Empty(box.FullRefreshes);
            }
        }

        [Fact]
        public void Delete_skips_open_scene_package_unless_force()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                box.ScenePackage = "A.P.1";
                JSONNode r = Delete("{\"mode\":\"delete\",\"packages\":[\"A.P.1\"]}");
                Assert.Equal(VpbMcpPackageDelete.InUseReason, Row(r, "skipped", "A.P.1")["reason"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.P.1.var"));

                r = Delete("{\"mode\":\"delete\",\"packages\":[\"A.P.1\"],\"force\":true}");
                Assert.NotNull(Row(r, "moved", "A.P.1"));
                Assert.NotNull(Row(r, "warnings", "A.P.1"));
                Assert.True(box.OnDisk("DeletedPackages/A.P.1.var"));
            }
        }

        [Fact]
        public void Delete_collapses_duplicates()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                JSONNode r = Delete("{\"mode\":\"delete\",\"packages\":[\"A.P.1\",\"a.p.1\"]}");
                Assert.Single((JSONArray)r["moved"]);
                McpResultCheck.NoItems(r["skipped"]);
            }
        }

        [Fact]
        public void Delete_refused_while_vam_refreshes()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                VpbMcpPackageMoves.RefreshInProgress = () => true;
                VamMcpTools.Result r = CallDelete("{\"mode\":\"delete\",\"packages\":[\"A.P.1\"]}");
                Assert.Equal("error", r.Status);
                Assert.Contains("refresh", r.Message);
                Assert.True(box.OnDisk("AddonPackages/A.P.1.var"));
            }
        }

        [Fact]
        public void Restore_puts_the_file_in_the_library()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                Delete("{\"mode\":\"delete\",\"packages\":[\"A.P.1\"]}");
                JSONNode r = Delete("{\"mode\":\"restore\",\"files\":[\"DeletedPackages/A.P.1.var\"]}");
                Assert.Equal("AllPackages/A.P.1.var", Row(r, "moved", "A.P.1")["to"].Value);
                Assert.True(box.OnDisk("AllPackages/A.P.1.var"));
                Assert.False(box.OnDisk("DeletedPackages/A.P.1.var"));
                Assert.Contains("load_packages load", r["note"].Value);
                Assert.Equal(2, box.FullRefreshes.Count);
            }
        }

        [Fact]
        public void Restore_strips_the_clash_stamp()
        {
            using (var box = new Sandbox())
            {
                box.Deleted("A.P.1__20261213_101010.var");
                JSONNode r = Delete("{\"mode\":\"restore\",\"files\":[\"DeletedPackages/A.P.1__20261213_101010.var\"]}");
                Assert.Equal("AllPackages/A.P.1.var", Row(r, "moved", "A.P.1")["to"].Value);
                Assert.True(box.OnDisk("AllPackages/A.P.1.var"));
            }
        }

        // Review A I2: VPB's cleanup mover stamps a clash as __yyyyMMdd_HHmmss_fff, _fff_N or __<guid>.
        [Theory]
        [InlineData("A.P.1__20261213_101010_123.var")]
        [InlineData("A.P.1__20261213_101010_123_7.var")]
        [InlineData("A.P.1__0123456789abcdef0123456789abcdef.var")]
        public void Restore_knows_the_cleanup_movers_clash_stamps(string name)
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                box.Deleted(name, "OldVersions");
                JSONNode r = Delete("{\"mode\":\"restore\",\"files\":[\"DeletedPackages/OldVersions/" + name + "\"]}");
                McpResultCheck.NoItems(r["moved"]);
                Assert.Contains("already installed", Row(r, "skipped", "A.P.1")["reason"].Value);
                Assert.True(box.OnDisk("DeletedPackages/OldVersions/" + name));

                JSONNode f = Check("{\"mode\":\"deleted\"}")["files"][0];
                Assert.Equal("A.P.1", f["package"].Value);
            }
        }

        [Fact]
        public void Restore_strips_a_cleanup_stamp_when_nothing_clashes()
        {
            using (var box = new Sandbox())
            {
                box.Deleted("A.P.1__20261213_101010_123.var", "OldVersions");
                JSONNode r = Delete("{\"mode\":\"restore\",\"files\":[\"DeletedPackages/OldVersions/A.P.1__20261213_101010_123.var\"]}");
                Assert.Equal("AllPackages/A.P.1.var", Row(r, "moved", "A.P.1")["to"].Value);
            }
        }

        // A name that is not a package id would land in AllPackages as a file VaM cannot read.
        [Theory]
        [InlineData("JackyCracky.Eve.1_1.var")]
        [InlineData("A.P.1__copy.var")]
        public void Restore_refuses_a_file_that_names_no_package(string name)
        {
            using (var box = new Sandbox())
            {
                box.Deleted(name);
                JSONNode r = Delete("{\"mode\":\"restore\",\"files\":[\"DeletedPackages/" + name + "\"]}");
                McpResultCheck.NoItems(r["moved"]);
                Assert.Contains("rename it", ((JSONArray)r["skipped"])[0]["reason"].Value);
                Assert.True(box.OnDisk("DeletedPackages/" + name));
                Assert.Empty(box.FullRefreshes);
            }
        }

        // Found while fixing review A: Assert.Empty((JSONArray)x) binds to Assert.Empty(string) through
        // JSONNode's implicit string conversion and passed with a moved file in the list.
        [Fact]
        public void No_items_fails_on_a_non_empty_array()
        {
            JSONNode moved = JSON.Parse("{\"moved\":[{\"package\":\"A.P.1\"}]}")["moved"];
            Assert.Empty((JSONArray)moved);   // the trap: this passes
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => McpResultCheck.NoItems(moved));
            McpResultCheck.NoItems(JSON.Parse("{\"moved\":[]}")["moved"]);
        }

        // Review A M7: check_packages deleted skips a link inside DeletedPackages; restore must not
        // follow one either (it would move a file from wherever the link points).
        [Fact]
        public void Restore_refuses_a_file_reached_through_a_link()
        {
            using (var box = new Sandbox())
            {
                string target = box.Install.EnsureDir("Custom");
                File.WriteAllText(Path.Combine(target, "A.X.1.var"), "var");
                box.Install.EnsureDir("DeletedPackages");
                Assert.True(FileManagerTests.TryCreateJunction(box.Install.PathTo("DeletedPackages", "Link"), target),
                    "could not create a junction for the test");

                Assert.Equal(0, Check("{\"mode\":\"deleted\"}")["files"].Count);
                JSONNode r = Delete("{\"mode\":\"restore\",\"files\":[\"DeletedPackages/Link/A.X.1.var\"]}");
                Assert.True(r["moved"].Count == 0 && r["skipped"].Count == 1, r.ToString());
                Assert.Contains("link", r["skipped"][0]["reason"].Value);
                Assert.True(box.OnDisk("Custom/A.X.1.var"));
                Assert.False(box.OnDisk("AllPackages/A.X.1.var"));
            }
        }

        [Fact]
        public void Restore_skips_a_package_already_present()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                box.Deleted("A.P.1.var", "OldVersions");
                JSONNode r = Delete("{\"mode\":\"restore\",\"files\":[\"DeletedPackages/OldVersions/A.P.1.var\"]}");
                McpResultCheck.NoItems(r["moved"]);
                Assert.Contains("AddonPackages", Row(r, "skipped", "A.P.1")["reason"].Value);
                Assert.True(box.OnDisk("DeletedPackages/OldVersions/A.P.1.var"));
                Assert.Empty(box.FullRefreshes);
            }
        }

        [Theory]
        [InlineData("DeletedPackages/../AddonPackages/A.P.1.var")]
        [InlineData("AddonPackages/A.P.1.var")]
        [InlineData("C:/Windows/A.P.1.var")]
        [InlineData("DeletedPackages/notes.json")]
        public void Restore_refuses_paths_outside_DeletedPackages(string file)
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                box.Deleted("notes.json");
                JSONNode r = Delete("{\"mode\":\"restore\",\"files\":[\"" + file + "\"]}");
                McpResultCheck.NoItems(r["moved"]);
                Assert.Single((JSONArray)r["skipped"]);
                Assert.True(box.OnDisk("AddonPackages/A.P.1.var"));
                Assert.False(box.OnDisk("AllPackages/A.P.1.var"));
            }
        }

        // Only the DeletedPackages guard stops this one: the file exists and its package is not installed.
        [Theory]
        [InlineData("DeletedPackages/../Custom/A.X.1.var")]
        [InlineData("Custom/A.X.1.var")]
        public void Restore_never_moves_a_var_from_outside_DeletedPackages(string file)
        {
            using (var box = new Sandbox())
            {
                File.WriteAllText(Path.Combine(box.Install.EnsureDir("Custom"), "A.X.1.var"), "var");
                JSONNode r = Delete("{\"mode\":\"restore\",\"files\":[\"" + file + "\"]}");
                McpResultCheck.NoItems(r["moved"]);
                Assert.True(box.OnDisk("Custom/A.X.1.var"));
                Assert.False(box.OnDisk("AllPackages/A.X.1.var"));
            }
        }

        private static JSONNode Load(string json)
        {
            return McpResultCheck.Ok((t, j) => VpbMcpPackages.RunLoad(new VamMcpTools.Args((JSONClass)JSON.Parse(j))),
                VpbMcpPackages.OutputSchemaOf, VpbMcpPackages.LoadTool, json);
        }

        private static bool Has(JSONNode list, string package)
        {
            foreach (JSONNode n in (JSONArray)list) if (n.Value == package) return true;
            return false;
        }

        [Fact]
        public void Lock_then_delete_is_blocked()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                JSONNode r = Load("{\"mode\":\"lock\",\"packages\":[\"A.P.1\"]}");
                Assert.True(Has(r["updated"], "A.P.1"));
                Assert.Equal("now", r["takesEffect"].Value);

                JSONNode d = Delete("{\"mode\":\"delete\",\"packages\":[\"A.P.1\"],\"force\":true}");
                Assert.Equal("locked", Row(d, "skipped", "A.P.1")["reason"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.P.1.var"));
            }
        }

        [Fact]
        public void Unlock_reverses_lock()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                Load("{\"mode\":\"lock\",\"packages\":[\"A.P.1\"]}");
                JSONNode again = Load("{\"mode\":\"lock\",\"packages\":[\"A.P.1\"]}");
                Assert.True(Has(again["unchanged"], "A.P.1"));

                JSONNode r = Load("{\"mode\":\"unlock\",\"packages\":[\"A.P.1\"]}");
                Assert.True(Has(r["updated"], "A.P.1"));
                Assert.False(LockedPackagesManager.Instance.IsLocked("A.P.1"));
            }
        }

        [Fact]
        public void Lock_persists_to_vpbs_file()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                Load("{\"mode\":\"lock\",\"packages\":[\"A.P.1\"]}");
                string file = box.Install.PathTo("Saves", "PluginData", "VPB", "locked_packages.json");
                Assert.Contains("A.P.1", File.ReadAllText(file));
            }
        }

        [Fact]
        public void Auto_install_on_writes_both_lists_and_says_next_start()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1, "AllPackages");
                JSONNode r = Load("{\"mode\":\"auto_install_on\",\"packages\":[\"A.P.1\"]}");
                Assert.True(Has(r["updated"], "A.P.1"));
                Assert.Equal("next_start", r["takesEffect"].Value);
                Assert.Contains("A.P.1", FileEntry.AutoInstallLookup);
                Assert.True(AutoLoadPackagesManager.Instance.IsAutoLoad("A.P.1"));
                Assert.Contains("A.P.1", File.ReadAllText(box.Install.PathTo("Saves", "PluginData", "VPB", "autoload_packages.json")));
            }
        }

        // Review A I3: with VPB's force-latest on for the group, its resolver turns A.B.1 into A.B.5;
        // auto_install must still mark (and clear) the exact package named, never the newest one.
        [Fact]
        public void Auto_install_marks_the_exact_version_under_force_latest()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "B", 1, "AllPackages");
                box.Stage("A", "B", 5, "AllPackages");
                var force = Settings.Instance.ForceLatestDependencies;
                var groups = Settings.Instance.ForceLatestDependencyPackageGroups;
                try
                {
                    HeadlessVam.OverrideSetting("ForceLatestDependencies", true);
                    HeadlessVam.OverrideSetting("ForceLatestDependencyPackageGroups", "A.B");
                    Assert.True(FileManager.ShouldForceLatestForPackageGroup("A.B"));

                    Load("{\"mode\":\"auto_install_on\",\"packages\":[\"A.B.5\"]}");
                    JSONNode r = Load("{\"mode\":\"auto_install_on\",\"packages\":[\"A.B.1\"]}");
                    Assert.True(Has(r["updated"], "A.B.1"));
                    Assert.Contains("A.B.1", FileEntry.AutoInstallLookup);

                    Load("{\"mode\":\"auto_install_off\",\"packages\":[\"A.B.1\"]}");
                    Assert.DoesNotContain("A.B.1", FileEntry.AutoInstallLookup);
                    Assert.Contains("A.B.5", FileEntry.AutoInstallLookup);
                }
                finally
                {
                    Settings.Instance.ForceLatestDependencies = force;
                    Settings.Instance.ForceLatestDependencyPackageGroups = groups;
                }
            }
        }

        [Fact]
        public void Auto_install_off_clears_both()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1, "AllPackages");
                Load("{\"mode\":\"auto_install_on\",\"packages\":[\"A.P.1\"]}");
                JSONNode r = Load("{\"mode\":\"auto_install_off\",\"packages\":[\"A.P.1\"]}");
                Assert.True(Has(r["updated"], "A.P.1"));
                Assert.DoesNotContain("A.P.1", FileEntry.AutoInstallLookup);
                Assert.False(AutoLoadPackagesManager.Instance.IsAutoLoad("A.P.1"));

                JSONNode again = Load("{\"mode\":\"auto_install_off\",\"packages\":[\"A.P.1\"]}");
                Assert.True(Has(again["unchanged"], "A.P.1"));
            }
        }

        // Final review C1: VPB's dependency resolver falls back to the newest version, so a missing
        // version must never stand in for an installed one (and dodge that one's lock).
        [Fact]
        public void Delete_never_falls_back_to_another_version()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 5);
                LockedPackagesManager.Instance.SetLocked("A.P.5", true);
                JSONNode r = Delete("{\"mode\":\"delete\",\"packages\":[\"A.P.1\"],\"force\":true}");
                McpResultCheck.NoItems(r["moved"]);
                Assert.Equal(VpbMcpPackageDelete.NotInstalledReason, Row(r, "skipped", "A.P.1")["reason"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.P.5.var"));

                JSONNode c = Check("{\"mode\":\"delete_check\",\"packages\":[\"A.P.1\"]}");
                Assert.Equal("blocked", Verdict(c, "A.P.1")["verdict"].Value);
            }
        }

        [Theory]
        [InlineData("A.P.latest")]
        [InlineData("A.P.min1")]
        [InlineData("AddonPackages/A.P.1.var")]
        [InlineData("../AddonPackages/A.P.1")]
        public void Delete_takes_only_an_exact_package_id(string id)
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                JSONNode r = Delete("{\"mode\":\"delete\",\"packages\":[\"" + id + "\"]}");
                McpResultCheck.NoItems(r["moved"]);
                Assert.True(box.OnDisk("AddonPackages/A.P.1.var"));
            }
        }

        // Final review C1 / I2: VPB's locked list is case-sensitive; the MCP uses the package's own uid.
        [Fact]
        public void A_case_differing_id_meets_the_lock()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                LockedPackagesManager.Instance.SetLocked("A.P.1", true);
                JSONNode r = Delete("{\"mode\":\"delete\",\"packages\":[\"a.p.1\"],\"force\":true}");
                McpResultCheck.NoItems(r["moved"]);
                Assert.Equal("locked", Row(r, "skipped", "A.P.1")["reason"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.P.1.var"));
            }
        }

        // Review A M4: a lock stored in another case (an older VPB, a hand edit) still blocks delete, as it
        // blocks cleanup.
        [Fact]
        public void A_lock_stored_in_another_case_blocks_delete()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                LockedPackagesManager.Instance.SetLocked("a.p.1", true);
                JSONNode r = Delete("{\"mode\":\"delete\",\"packages\":[\"A.P.1\"],\"force\":true}");
                McpResultCheck.NoItems(r["moved"]);
                Assert.Equal("locked", Row(r, "skipped", "A.P.1")["reason"].Value);
                Assert.True(box.OnDisk("AddonPackages/A.P.1.var"));
                Assert.Equal("blocked", Verdict(Check("{\"mode\":\"delete_check\",\"packages\":[\"A.P.1\"]}"), "A.P.1")["verdict"].Value);
            }
        }

        // With delete honouring a lock in any case, unlock must clear one in any case too.
        [Fact]
        public void Unlock_clears_a_lock_stored_in_another_case()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                LockedPackagesManager.Instance.SetLocked("a.p.1", true);
                JSONNode r = Load("{\"mode\":\"unlock\",\"packages\":[\"A.P.1\"]}");
                Assert.True(Has(r["updated"], "A.P.1"));
                Assert.False(VpbMcpPackageCleanup.Locked("A.P.1"));
                Assert.True(r["saved"].AsBool);
            }
        }

        [Fact]
        public void Lock_stores_the_packages_own_uid()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                JSONNode r = Load("{\"mode\":\"lock\",\"packages\":[\"a.p.1\"]}");
                Assert.True(Has(r["updated"], "A.P.1"));
                Assert.True(LockedPackagesManager.Instance.IsLocked("A.P.1"));
            }
        }

        // Final review I3: an id that is not installed is reported, not counted as changed or unchanged.
        [Fact]
        public void Lock_and_auto_install_report_an_unknown_id()
        {
            using (var box = new Sandbox())
            {
                JSONNode r = Load("{\"mode\":\"lock\",\"packages\":[\"A.Typo.1\"]}");
                Assert.True(Has(r["notFound"], "A.Typo.1"));
                Assert.False(LockedPackagesManager.Instance.IsLocked("A.Typo.1"));

                JSONNode a = Load("{\"mode\":\"auto_install_on\",\"packages\":[\"A.Typo.1\"]}");
                Assert.True(Has(a["notFound"], "A.Typo.1"));
                McpResultCheck.NoItems(a["unchanged"]);
            }
        }

        // An entry left for a package whose file is gone can still be cleared.
        [Fact]
        public void Unlock_clears_a_lock_on_a_package_no_longer_installed()
        {
            using (var box = new Sandbox())
            {
                LockedPackagesManager.Instance.SetLocked("A.Gone.1", true);
                JSONNode r = Load("{\"mode\":\"unlock\",\"packages\":[\"A.Gone.1\"]}");
                Assert.True(Has(r["updated"], "A.Gone.1"));
                Assert.False(LockedPackagesManager.Instance.IsLocked("A.Gone.1"));
            }
        }

        // Final review I1: an old version restores while a newer one is installed (VPB's OldVersions).
        [Fact]
        public void Restore_an_old_version_while_a_newer_one_is_installed()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 5);
                box.Deleted("A.P.1.var", "OldVersions");
                JSONNode r = Delete("{\"mode\":\"restore\",\"files\":[\"DeletedPackages/OldVersions/A.P.1.var\"]}");
                Assert.Equal("AllPackages/A.P.1.var", Row(r, "moved", "A.P.1")["to"].Value);
                Assert.True(box.OnDisk("AllPackages/A.P.1.var"));
                Assert.True(box.OnDisk("AddonPackages/A.P.5.var"));
            }
        }

        // Final review M2: Windows' *.var pattern also matches a longer extension such as .varbak.
        [Fact]
        public void Deleted_lists_only_dot_var_files()
        {
            using (var box = new Sandbox())
            {
                box.Deleted("A.P.1.var");
                box.Deleted("A.Q.1.varbak");
                JSONNode r = Check("{\"mode\":\"deleted\"}");
                Assert.Equal(1, ((JSONArray)r["files"]).Count);
            }
        }

        // Final review M1: the timestamp does not follow the culture's time separator.
        [Fact]
        public void Deleted_modified_is_iso_whatever_the_culture()
        {
            using (var box = new Sandbox())
            {
                box.Deleted("A.P.1.var");
                var before = System.Threading.Thread.CurrentThread.CurrentCulture;
                try
                {
                    System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("fi-FI");
                    JSONNode r = Check("{\"mode\":\"deleted\"}");
                    Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", r["files"][0]["modified"].Value);
                }
                finally { System.Threading.Thread.CurrentThread.CurrentCulture = before; }
            }
        }

        // Minor M3: a package over 2 GB reports its real size.
        [Fact]
        public void Size_over_two_gigabytes_is_not_clamped()
        {
            var o = new JSONClass();
            VpbMcpPackageDelete.PutSize(o, 3000000000L);
            Assert.Contains("3000000000", o.ToString());
        }

        // Minor M4: a file whose name is not a package id gets no package field.
        [Fact]
        public void Deleted_names_a_package_only_for_a_valid_id()
        {
            using (var box = new Sandbox())
            {
                box.Deleted("JackyCracky.Eve.1_1.var");
                JSONNode f = Check("{\"mode\":\"deleted\"}")["files"][0];
                Assert.Equal("DeletedPackages/JackyCracky.Eve.1_1.var", f["file"].Value);
                Assert.False(((JSONClass)f).HasKey("package"));
            }
        }

        // Minor M5: one unreadable subfolder does not fail the whole list.
        [Fact]
        public void Deleted_skips_an_unreadable_folder_and_names_it()
        {
            using (var box = new Sandbox())
            {
                box.Deleted("A.P.1.var");
                box.Deleted("A.Q.1.var", "Bad");
                Func<string, string[]> dirs = VpbMcpPackageDelete.ListDirs;
                VpbMcpPackageDelete.ListDirs = d =>
                {
                    if (d.EndsWith("Bad")) throw new UnauthorizedAccessException("denied");
                    return dirs(d);
                };
                try
                {
                    JSONNode r = Check("{\"mode\":\"deleted\"}");
                    Assert.Equal(1, ((JSONArray)r["files"]).Count);
                    Assert.Equal("DeletedPackages/Bad", r["unreadable"][0].Value);
                }
                finally { VpbMcpPackageDelete.ListDirs = dirs; }
            }
        }

        // Minor M6: a lock VPB could not write to its file is not reported as saved.
        [Fact]
        public void Lock_says_when_vpb_could_not_save_it()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                Action save = VpbMcpPackageDelete.SaveLocks;
                VpbMcpPackageDelete.SaveLocks = () => { };   // VPB's save failed: it only logs
                try
                {
                    JSONNode r = Load("{\"mode\":\"lock\",\"packages\":[\"A.P.1\"]}");
                    Assert.False(r["saved"].AsBool);
                    Assert.Contains("could not save", r["note"].Value);
                }
                finally { VpbMcpPackageDelete.SaveLocks = save; }
            }
        }

        [Fact]
        public void Lock_says_saved_when_it_is()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1);
                Assert.True(Load("{\"mode\":\"lock\",\"packages\":[\"A.P.1\"]}")["saved"].AsBool);
                Assert.True(Load("{\"mode\":\"auto_install_on\",\"packages\":[\"A.P.1\"]}")["saved"].AsBool);
                Assert.Contains("A.P.1", File.ReadAllText(box.Install.PathTo("Saves", "PluginData", "VPB", "AutoInstall.txt")));
            }
        }

        // Review A M6: saved used to read only autoload_packages.json; VPB logs and swallows a failed
        // write of AutoInstall.txt.
        [Fact]
        public void Auto_install_says_when_vpb_could_not_save_its_auto_install_list()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1, "AllPackages");
                box.Install.EnsureDir("Saves", "PluginData", "VPB", "AutoInstall.txt");
                JSONNode r = Load("{\"mode\":\"auto_install_on\",\"packages\":[\"A.P.1\"]}");
                Assert.True(Has(r["updated"], "A.P.1"));
                Assert.False(r["saved"].AsBool);
                Assert.Contains("AutoInstall", r["note"].Value);
            }
        }

        // An entry left for a package whose file is gone can still be turned off.
        [Fact]
        public void Auto_install_off_clears_a_package_no_longer_installed()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "Gone", 1, "AllPackages");
                Load("{\"mode\":\"auto_install_on\",\"packages\":[\"A.Gone.1\"]}");
                File.Delete(box.Install.PathTo("AllPackages", "A.Gone.1.var"));

                JSONNode r = Load("{\"mode\":\"auto_install_off\",\"packages\":[\"a.gone.1\"]}");
                Assert.True(Has(r["updated"], "A.Gone.1"));
                Assert.DoesNotContain("A.Gone.1", FileEntry.AutoInstallLookup);
                Assert.False(AutoLoadPackagesManager.Instance.IsAutoLoad("A.Gone.1"));
            }
        }

        // Review A M12: drives VPB's live status read with a staged AutoInstall entry (it used to echo a
        // hand-built PackageStatus, which no regression in the read could fail).
        [Fact]
        public void Status_reports_auto_install()
        {
            using (var box = new Sandbox())
            {
                box.Stage("A", "P", 1, "AllPackages");
                box.Stage("A", "Q", 1, "AllPackages");
                FileEntry.SetAutoInstallKey("A.P.1", true);
                Func<OnDemandSnapshot> state = VpbMcpPackageStatus.OnDemandState;
                VpbMcpPackageStatus.OnDemandState = () => new OnDemandSnapshot
                {
                    RegisteredOnDemand = new HashSet<string>(),
                    LastFailedTicks = new Dictionary<string, long>(),
                };
                try
                {
                    Assert.True(VpbMcpPackageStatus.LiveStatus("A.P.1").AutoInstall);
                    Assert.True(VpbMcpPackageStatus.LiveStatus("a.p.1").AutoInstall);
                    Assert.False(VpbMcpPackageStatus.LiveStatus("A.Q.1").AutoInstall);
                    Assert.True(VpbMcpPackageStatus.StatusJson(VpbMcpPackageStatus.LiveStatus("A.P.1"))["autoInstall"].AsBool);
                }
                finally { VpbMcpPackageStatus.OnDemandState = state; }
            }
        }
    }
}
