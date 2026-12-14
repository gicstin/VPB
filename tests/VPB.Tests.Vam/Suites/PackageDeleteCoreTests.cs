using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// The static cores the toolbox's delete and auto-install now call, and the MCP tools wrap: VPB's
    /// own delete rules (locked / missing / already deleted block; the rest only warn), its mover (a
    /// clash gets a time stamp) and its auto-install step (both of VPB's lists).
    /// </summary>
    [Collection(VamCollection.Name)]
    public class PackageDeleteCoreTests
    {
        public PackageDeleteCoreTests(VamFixture vam) { }

        private sealed class Box : IDisposable
        {
            public readonly TempInstall Install = new TempInstall("pkgdelete");
            public readonly VamLibrary Library;

            public Box() { Library = new VamLibrary(Install); }

            public VarPackage Stage(string creator, string name, int version, string dir = "AddonPackages", params string[] deps)
            {
                var fixture = new VarFixture(creator, name, version).WithMeta();
                fixture.WriteTo(Install.PathTo(dir));
                VarPackage p = fixture.AsPackage(dir);
                p.RecursivePackageDependencies = new List<string>(deps);
                return Library.Register(p);
            }

            public void Dispose()
            {
                Library.Dispose();
                Install.Dispose();
            }
        }

        private static GalleryPanel.DeleteVerdict One(string uid, string scenePkg = null, HashSet<string> sceneDeps = null)
        {
            List<GalleryPanel.DeleteVerdict> v = GalleryPanel.ClassifyForDelete(new[] { uid }, scenePkg, sceneDeps, true);
            Assert.Single(v);
            return v[0];
        }

        [Fact]
        public void Locked_package_is_blocked()
        {
            using (var box = new Box())
            {
                box.Stage("A", "P", 1);
                LockedPackagesManager.Instance.SetLocked("A.P.1", true);
                Assert.Equal("locked", One("A.P.1").Blocked);
            }
        }

        [Fact]
        public void Missing_file_is_blocked()
        {
            using (new Box())
                Assert.Equal("file not found", One("Nobody.None.1").Blocked);
        }

        [Fact]
        public void File_in_DeletedPackages_is_blocked()
        {
            using (var box = new Box())
            {
                box.Stage("A", "P", 1, "DeletedPackages");
                Assert.Equal("already in DeletedPackages", One("A.P.1").Blocked);
            }
        }

        [Fact]
        public void Warnings_are_reported_not_blocking()
        {
            using (var box = new Box())
            {
                box.Stage("A", "Scene", 1);
                box.Stage("A", "Used", 1);
                box.Stage("A", "Auto", 1);
                FileEntry.AutoInstallLookup.Add("A.Auto.1");

                GalleryPanel.DeleteVerdict scene = One("A.Scene.1", "A.Scene.1");
                Assert.Null(scene.Blocked);
                Assert.True(scene.LoadedScene);

                GalleryPanel.DeleteVerdict used = One("A.Used.1", null, new HashSet<string> { "A.Used.1" });
                Assert.Null(used.Blocked);
                Assert.True(used.UsedByScene);

                GalleryPanel.DeleteVerdict auto = One("A.Auto.1");
                Assert.Null(auto.Blocked);
                Assert.True(auto.AutoInstall);
                Assert.Equal("AddonPackages/A.Auto.1.var", auto.Path);
            }
        }

        [Fact]
        public void Tbox_strings_are_unchanged()
        {
            using (var box = new Box())
            {
                box.Stage("A", "Locked", 1);
                box.Stage("A", "Scene", 1);
                box.Stage("A", "Used", 1);
                box.Stage("A", "Deps", 1).DependentCount = 2;
                box.Stage("A", "Auto", 1);
                box.Stage("A", "Gone", 1, "DeletedPackages");
                LockedPackagesManager.Instance.SetLocked("A.Locked.1", true);
                FileEntry.AutoInstallLookup.Add("A.Auto.1");
                var blocked = new List<string>();
                var warned = new List<string>();
                var toDelete = new List<string>();
                GalleryPanel.ClassifyUidsForTboxDelete(
                    new HashSet<string> { "A.Locked.1", "A.Scene.1", "Nobody.None.1", "A.Used.1", "A.Deps.1", "A.Auto.1", "A.Gone.1" },
                    "A.Scene.1", new HashSet<string> { "A.Used.1" },
                    blocked, warned, toDelete);
                // Review A M12: every string the toolbox shows, as VPB wrote it before the extraction (d251f3eb).
                Assert.Contains("A.Locked.1.var (locked)", blocked);
                Assert.Contains("Nobody.None.1.var (file not found)", blocked);
                Assert.Contains("A.Gone.1.var (already in DeletedPackages)", blocked);
                Assert.Contains("A.Scene.1.var (currently loaded scene)", warned);
                Assert.Contains("A.Used.1.var (referenced by running scene)", warned);
                Assert.Contains("A.Deps.1.var (2 dependents)", warned);
                Assert.Contains("A.Auto.1.var (auto-install enabled)", warned);
                toDelete.Sort(StringComparer.Ordinal);
                Assert.Equal(new List<string> { "A.Auto.1", "A.Deps.1", "A.Scene.1", "A.Used.1" }, toDelete);
            }
        }

        [Fact]
        public void Move_renames_on_clash_with_a_stamp()
        {
            using (var box = new Box())
            {
                box.Stage("A", "P", 1);
                string dir = box.Install.EnsureDir("DeletedPackages");
                File.WriteAllText(Path.Combine(dir, "A.P.1.var"), "older");

                Assert.True(GalleryPanel.MovePackageToDeleted("A.P.1", dir, out string from, out string to));
                Assert.Equal("AddonPackages/A.P.1.var", from);
                Assert.Matches(new Regex(@"^A\.P\.1__\d{8}_\d{6}\.var$"), Path.GetFileName(to));
                Assert.False(File.Exists(box.Install.PathTo("AddonPackages", "A.P.1.var")));
                Assert.True(File.Exists(to));
            }
        }

        [Fact]
        public void Auto_install_writes_both_lists()
        {
            using (var box = new Box())
            {
                box.Stage("A", "P", 1, "AllPackages");
                Assert.True(GalleryPanel.SetPackageAutoInstall("A.P.1", true).Any);
                Assert.Contains("A.P.1", FileEntry.AutoInstallLookup);
                Assert.True(AutoLoadPackagesManager.Instance.IsAutoLoad("A.P.1"));

                Assert.True(GalleryPanel.SetPackageAutoInstall("A.P.1", false).Any);
                Assert.DoesNotContain("A.P.1", FileEntry.AutoInstallLookup);
                Assert.False(AutoLoadPackagesManager.Instance.IsAutoLoad("A.P.1"));
                Assert.False(GalleryPanel.SetPackageAutoInstall("A.P.1", false).Any);
            }
        }

        [Fact]
        public void Case_differing_id_is_the_same_package()
        {
            using (var box = new Box())
            {
                box.Stage("A", "P", 1);
                Assert.Null(One("a.p.1").Blocked);
            }
        }
    }
}
