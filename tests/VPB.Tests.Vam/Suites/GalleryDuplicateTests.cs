using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class GalleryDuplicateTests
    {
        private const string Stem = "Custom/Hair/Female/Alice/Waves/Waves";
        private const string Member = Stem + ".vam";

        public GalleryDuplicateTests(VamFixture vam) { }

        [Fact]
        public void CreatorFilterChoosesAmongSurvivingCopiesAndRestoresOriginal()
        {
            using (var install = new TempInstall())
            {
                var standalone = Hair(install, "Alice", "Waves", "red");
                var bob = Hair(install, "Bob", "Look", "red");
                var bobOther = Hair(install, "Bob", "SecondLook", "red");
                var changed = Hair(install, "Carl", "BlueLook", "blue");
                var broken = Hair(install, "Dora", "Missing", null);
                var loose = new SystemFileEntry("Custom/" + Member, DateTime.UtcNow, 3, true);
                var all = new List<FileEntry> { bobOther, changed, bob, standalone, broken, loose };
                Assert.Equal(new FileEntry[] { changed, standalone, broken, loose }, Project(all));
                Assert.Equal(new FileEntry[] { bob }, Project(new List<FileEntry> { bobOther, bob }));
                Assert.Equal(new FileEntry[] { bob }, Project(new List<FileEntry> { bob, bobOther }));
                Assert.Equal(new FileEntry[] { changed, standalone, broken, loose }, Project(all));
                Assert.Equal(6, all.Count);
            }
        }

        [Fact]
        public void ChangedFilterAndCancellationDiscardOldCandidates()
        {
            using (var install = new TempInstall())
            {
                var rows = new List<FileEntry> { Hair(install, "Bob", "Look", "red"), Hair(install, "Alice", "Waves", "red") };
                var scan = new GalleryPanel.DuplicateScan(rows);
                Assert.True(scan.Matches(rows));
                Assert.False(scan.Matches(new List<FileEntry>(rows)));
                rows.Reverse();
                Assert.False(scan.Matches(rows));
                scan.Cancelled = true;
                scan.Run();
                Assert.True(scan.Ready);
                Assert.Null(scan.Result);
            }
        }

        [Fact]
        public void PluginResourcesOutsideScriptFolderAndDifferentDependenciesStayVisible()
        {
            using (var install = new TempInstall())
            {
                const string path = "Custom/Scripts/Alice/Spin/Spin.cs";
                var rows = new List<FileEntry>();
                foreach (string creator in new string[] { "Alice", "Bob", "Carl", "Dora" })
                {
                    var package = new VarFixture(creator, creator == "Alice" ? "Spin" : "Look", 1)
                        .WithText(path, "class Spin { public string Lookup() { return Loader.Read(); } }")
                        .WithText("Custom/Shared/resource.bin", creator == "Carl" ? "changed" : "same")
                        .WithMeta(dependencies: new[] { creator == "Dora" ? "Test.Other.1" : "Test.Library.1" });
                    rows.Add(Row(package, package.WriteTo(install.AddonPackagesDir), path));
                }
                Assert.Equal(new[] { rows[0], rows[2], rows[3] }, Project(rows));
            }
        }

        [Fact]
        public void UpdatedSkinTextureInvalidatesAnEarlierMatch()
        {
            const string member = "Custom/Atom/Person/Skin/Alice/Preset_Rose.vap";
            using (var install = new TempInstall())
            {
                var rows = new List<FileEntry>();
                VarFixture copy = null;
                string archive = null;
                foreach (string creator in new string[] { "Alice", "Bob" })
                {
                    copy = new VarFixture(creator, creator == "Alice" ? "Rose" : "Look", 1)
                        .WithText(member, "{\"diffuse\":\"./rose.png\"}")
                        .WithText("Custom/Atom/Person/Skin/Alice/rose.png", "first")
                        .WithMeta();
                    archive = copy.WriteTo(install.AddonPackagesDir);
                    rows.Add(Row(copy, archive, member));
                }
                Assert.Equal(new[] { rows[0] }, Project(rows));
                DateTime previous = File.GetLastWriteTimeUtc(archive);
                copy.WithText("Custom/Atom/Person/Skin/Alice/rose.png", "other").WriteTo(install.AddonPackagesDir);
                File.SetLastWriteTimeUtc(archive, previous.AddMinutes(2));
                Assert.Equal(rows, Project(rows));
            }
        }

        [Theory]
        [InlineData("Custom/Atom/Person/Skin/Preset_Sample.vap", true)]
        [InlineData("Custom/Clothing/Female/Alice/Dress.vam", true)]
        [InlineData("Custom/Scripts/Alice/Test.cslist", true)]
        [InlineData("Saves/scene/sample.json", false)]
        [InlineData("Custom/Scripts/../sample.cs", false)]
        public void OnlyPackagedAssetPathsAreEligible(string path, bool eligible)
        {
            Assert.Equal(eligible, GalleryDuplicateFingerprint.GroupKey(path) != null);
        }

        private static VarFileEntry Hair(TempInstall install, string creator, string packageName, string texture)
        {
            var package = new VarFixture(creator, packageName, 1)
                .WithText(Member, "{\"creatorName\":\"Alice\"}")
                .WithText(Stem + ".vaj", "{\"texture\":\"./color.png\"}")
                .WithBytes(Stem + ".vab", new byte[] { 1, 2, 3 });
            if (texture != null) package.WithText(Path.GetDirectoryName(Member).Replace('\\', '/') + "/color.png", texture);
            string archive = package.WithMeta().WriteTo(install.AddonPackagesDir);
            return Row(package, archive, Member);
        }

        private static VarFileEntry Row(VarFixture package, string archive, string member)
        {
            return new VarFileEntry(package.Uid, member, DateTime.UtcNow, 1, archive + ":/" + member, archive);
        }

        private static List<FileEntry> Project(List<FileEntry> rows)
        {
            var scan = new GalleryPanel.DuplicateScan(rows);
            scan.Run();
            Assert.Null(scan.Error);
            return scan.Result ?? rows;
        }
    }
}
