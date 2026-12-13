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

        // The live status read calls into VaM (not reachable here); the live check covers the read itself.
        [Fact]
        public void Status_reports_auto_install()
        {
            Assert.True(VpbMcpPackageStatus.StatusJson(new PackageStatus { Package = "A.P.1", AutoInstall = true })["autoInstall"].AsBool);
            Assert.False(VpbMcpPackageStatus.StatusJson(new PackageStatus { Package = "A.P.1" })["autoInstall"].AsBool);
        }
    }
}
