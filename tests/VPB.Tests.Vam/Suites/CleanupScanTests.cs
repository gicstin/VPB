using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// The var half of VPB's cleanup scan, static so the toolbox and the MCP tools run one scanner.
    /// </summary>
    [Collection(VamCollection.Name)]
    public class CleanupScanTests
    {
        public CleanupScanTests(VamFixture vam) { }

        internal static string Write(TempInstall install, string dir, string creator, string name, int version)
        {
            return new VarFixture(creator, name, version).WithMeta().WriteTo(install.EnsureDir(dir));
        }

        private static GalleryPanel.CleanupCandidate Find(List<GalleryPanel.CleanupCandidate> list, string relative)
        {
            foreach (var c in list)
                if (c.NormalizedPath.EndsWith(relative, StringComparison.OrdinalIgnoreCase)) return c;
            return null;
        }

        [Fact]
        public void Old_version_is_flagged_with_the_latest()
        {
            using (var install = new TempInstall("cleanscan"))
            {
                Write(install, "AddonPackages", "A", "Pkg", 1);
                Write(install, "AllPackages", "A", "Pkg", 3);
                var list = GalleryPanel.ScanVarCleanup();
                var old = Find(list, "AddonPackages/A.Pkg.1.var");
                Assert.NotNull(old);
                Assert.True(old.HasFlag(GalleryPanel.CleanupCandidateType.OldVersion));
                Assert.Contains("Old version (latest is .3)", old.Reasons);
                Assert.Null(Find(list, "AllPackages/A.Pkg.3.var"));
            }
        }

        [Fact]
        public void Identical_copy_outside_addon_is_the_duplicate_and_names_the_kept_copy()
        {
            using (var install = new TempInstall("cleanscan"))
            {
                string kept = Write(install, "AddonPackages", "A", "Dup", 2);
                File.Copy(kept, Path.Combine(install.EnsureDir("AllPackages"), "A.Dup.2.var"));
                var list = GalleryPanel.ScanVarCleanup();
                var dup = Find(list, "AllPackages/A.Dup.2.var");
                Assert.NotNull(dup);
                Assert.True(dup.HasFlag(GalleryPanel.CleanupCandidateType.Duplicate));
                Assert.EndsWith("AddonPackages/A.Dup.2.var", dup.KeepPath);
                Assert.Null(Find(list, "AddonPackages/A.Dup.2.var"));
            }
        }

        [Fact]
        public void Same_id_with_different_bytes_is_damaged_on_both()
        {
            using (var install = new TempInstall("cleanscan"))
            {
                Write(install, "AddonPackages", "A", "Clash", 1);
                string other = Path.Combine(install.EnsureDir("AllPackages"), "A.Clash.1.var");
                File.WriteAllText(other, "not the same bytes");
                var list = GalleryPanel.ScanVarCleanup();
                Assert.True(Find(list, "AddonPackages/A.Clash.1.var").HasFlag(GalleryPanel.CleanupCandidateType.Damaged));
                Assert.True(Find(list, "AllPackages/A.Clash.1.var").HasFlag(GalleryPanel.CleanupCandidateType.Damaged));
            }
        }

        [Fact]
        public void A_bad_file_name_is_damaged()
        {
            using (var install = new TempInstall("cleanscan"))
            {
                File.WriteAllText(Path.Combine(install.EnsureDir("AddonPackages"), "Bad-name.var"), "x");
                var bad = Find(GalleryPanel.ScanVarCleanup(), "AddonPackages/Bad-name.var");
                Assert.NotNull(bad);
                Assert.Contains("Invalid VAR filename format", bad.Reasons);
            }
        }

        [Fact]
        public void Files_already_in_deleted_packages_are_not_candidates()
        {
            using (var install = new TempInstall("cleanscan"))
            {
                Write(install, "AddonPackages", "A", "Gone", 2);
                Write(install, Path.Combine("AddonPackages", "DeletedPackages"), "A", "Gone", 1);
                Assert.Empty(GalleryPanel.ScanVarCleanup());
            }
        }

        [Fact]
        public void An_unflagged_package_is_not_a_candidate()
        {
            using (var install = new TempInstall("cleanscan"))
            {
                Write(install, "AddonPackages", "A", "Only", 1);
                Assert.Empty(GalleryPanel.ScanVarCleanup());
            }
        }

        [Fact]
        public void The_mover_puts_an_old_version_in_its_kind_folder()
        {
            using (var install = new TempInstall("cleanscan"))
            {
                Write(install, "AddonPackages", "A", "Mv", 1);
                Write(install, "AddonPackages", "A", "Mv", 2);
                var old = Find(GalleryPanel.ScanVarCleanup(), "AddonPackages/A.Mv.1.var");
                string reason, dst;
                Assert.True(GalleryPanel.MoveCleanupCandidate(old, out reason, out dst), reason);
                Assert.True(File.Exists(install.PathTo("DeletedPackages", "OldVersions", "A.Mv.1.var")));
                Assert.False(File.Exists(install.PathTo("AddonPackages", "A.Mv.1.var")));
                Assert.EndsWith("A.Mv.1.var", dst);
            }
        }
    }
}
