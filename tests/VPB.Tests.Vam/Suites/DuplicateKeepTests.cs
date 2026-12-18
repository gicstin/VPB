using System;
using System.Collections;
using System.Reflection;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class DuplicateKeepTests
    {
        public DuplicateKeepTests(VamFixture vam) { }

        // Builds the scan's candidate list (List<CleanupCandidate>) from paths as the scan stores them, and
        // returns the path PickDuplicateKeepCandidate keeps.
        private static string Keep(params string[] normalizedPaths)
        {
            Type candidateType = typeof(GalleryPanel).GetNestedType("CleanupCandidate", BindingFlags.NonPublic);
            MethodInfo pick = typeof(GalleryPanel).GetMethod("PickDuplicateKeepCandidate",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.True(candidateType != null && pick != null,
                "GalleryPanel.PickDuplicateKeepCandidate or CleanupCandidate is gone. It decides which copy of a " +
                "duplicated package the cleanup keeps; if it was renamed, update this test rather than deleting it.");

            var list = (IList)Activator.CreateInstance(
                typeof(System.Collections.Generic.List<>).MakeGenericType(candidateType));
            FieldInfo pathField = candidateType.GetField("NormalizedPath");
            foreach (string p in normalizedPaths)
            {
                object c = Activator.CreateInstance(candidateType, true);
                pathField.SetValue(c, p);
                list.Add(c);
            }
            object kept = pick.Invoke(null, new object[] { list });
            return (string)pathField.GetValue(kept);
        }

        // The scan reads AllPackages before AddonPackages and stores VaM-relative paths, which don't start
        // with '/', so neither copy matched "/AddonPackages/" or "/AllPackages/" and the first one listed
        // (the AllPackages copy) was kept.
        [Fact]
        public void The_AddonPackages_copy_is_kept_when_the_scan_lists_AllPackages_first()
        {
            Assert.Equal("AddonPackages/A.Pkg.1.var",
                Keep("AllPackages/A.Pkg.1.var", "AddonPackages/A.Pkg.1.var"));
        }

        [Fact]
        public void The_AddonPackages_copy_is_kept_whichever_order_the_scan_lists_them()
        {
            Assert.Equal("AddonPackages/A.Pkg.1.var",
                Keep("AddonPackages/A.Pkg.1.var", "AllPackages/A.Pkg.1.var"));
        }

        [Fact]
        public void A_copy_outside_both_folders_is_kept_over_the_AllPackages_one()
        {
            Assert.Equal("AddonPackages/Sub/A.Pkg.1.var",
                Keep("AllPackages/A.Pkg.1.var", "AddonPackages/Sub/A.Pkg.1.var"));
            Assert.Equal("Custom/A.Pkg.1.var", Keep("AllPackages/A.Pkg.1.var", "Custom/A.Pkg.1.var"));
        }

        [Fact]
        public void A_full_path_still_ranks_by_its_folder()
        {
            Assert.Equal("C:/VaM/AddonPackages/A.Pkg.1.var",
                Keep("C:/VaM/AllPackages/A.Pkg.1.var", "C:/VaM/AddonPackages/A.Pkg.1.var"));
        }
    }
}
