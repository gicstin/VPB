using System.Collections.Generic;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class GalleryUserTagRenameTests
    {
        public GalleryUserTagRenameTests(VamFixture vam) { }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void RecreatingAPurgedOrMergedTagDropsCachedMetadata(bool purge)
        {
            using (new TempInstall("tag-recreation"))
            {
                Assert.True(VpbLocalDatabase.TryCreateGalleryUserTagCategory("Outerwear", "#112233", out long category));
                Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagCategory("jacket", category));
                Assert.True(VpbLocalDatabase.TrySetUserTagDisplayOrder(false, "jacket", 5));
                var order = new Dictionary<string, VpbLocalDatabase.UserTagDisplayOrder>();
                Assert.True(VpbLocalDatabase.TryReadUserTagDisplayOrder(order));
                Assert.Equal(5, order["jacket"].TagPosition);
                int cachedRevision = VpbLocalDatabase.UserTagCategoryRevision;
                if (purge) Assert.True(VpbLocalDatabase.TryPurgeGalleryUserTagGlobally("jacket", out _));
                else Assert.True(VpbLocalDatabase.TryMergeGalleryUserTagsInto(new[] { "jacket" }, "coat", out _, out _));
                Assert.True(VpbLocalDatabase.TryEnsureGalleryUserTagInVocabulary("jacket", out _));
                Assert.NotEqual(cachedRevision, VpbLocalDatabase.UserTagCategoryRevision);
                Assert.True(VpbLocalDatabase.TryReadUserTagDisplayOrder(order));
                Assert.False(order.ContainsKey("jacket"));
            }
        }

        [Fact]
        public void CustomDisplayOrderSurvivesRenamesAndBlankRestoresCurrentTagSort()
        {
            using (var install = new TempInstall("tag-display-order"))
            {
                Assert.True(VpbLocalDatabase.TryCreateGalleryUserTagCategory("A", "#112233", out long a));
                Assert.True(VpbLocalDatabase.TryCreateGalleryUserTagCategory("B", "#223344", out long b));
                Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagCategory("shirt", a));
                Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagCategory("coat", a));
                Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagCategory("jeans", b));
                using (var legacy = new VpbSqlite3.Connection(install.DatabasePath))
                    legacy.ExecUtf8("DROP TABLE gallery_user_tag_order; DROP TABLE gallery_user_tag_category_order;" +
                        "DELETE FROM meta WHERE k='schema_migration:user_tag_display_order_v1'; UPDATE meta SET v='13' WHERE k='schema_version';");
                Assert.True(VpbLocalDatabase.TrySetUserTagDisplayOrder(true, "B", 1));
                Assert.True(VpbLocalDatabase.TrySetUserTagDisplayOrder(false, "coat", 2));
                Assert.True(VpbLocalDatabase.TryRenameGalleryUserTagPrefixWithChildren("coat", "jacket", out _, out _));
                Assert.True(VpbLocalDatabase.TryRenameGalleryUserTagCategory(b, "Bottoms"));

                var order = new Dictionary<string, VpbLocalDatabase.UserTagDisplayOrder>();
                Assert.True(VpbLocalDatabase.TryReadUserTagDisplayOrder(order));
                var tags = new List<string> { "shirt", "jacket", "jeans" };
                GalleryPanel.SortUserTagsByCategory(tags, name => order[name]);
                Assert.Equal(new[] { "jeans", "jacket", "shirt" }, tags);
                Assert.True(VpbLocalDatabase.TrySetUserTagDisplayOrder(false, "jacket", int.MaxValue));
                Assert.True(VpbLocalDatabase.TrySetUserTagDisplayOrder(true, "Bottoms", int.MaxValue));
                Assert.True(VpbLocalDatabase.TryReadUserTagDisplayOrder(order));
                tags = new List<string> { "shirt", "jacket", "jeans" };
                GalleryPanel.SortUserTagsByCategory(tags, name => order[name]);
                Assert.Equal(new[] { "shirt", "jacket", "jeans" }, tags);
            }
        }

        [Theory]
        [InlineData("warm", "bright")]
        [InlineData("warm", "warm light")]
        [InlineData("warm light", "warm")]
        public void RenamingBranchPreservesEachCategoryAndExistingMergeDestination(string before, string after)
        {
            using (new TempInstall("tag-rename"))
            {
                Assert.True(VpbLocalDatabase.TryCreateGalleryUserTagCategory("first", "#112233", out long first));
                Assert.True(VpbLocalDatabase.TryCreateGalleryUserTagCategory("second", "#223344", out long second));
                Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagCategory(before, first));
                Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagCategory(before + " light", second));
                Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagCategory(before + " portrait", first));
                bool externalDestination = !after.StartsWith(before + " ");
                if (externalDestination)
                    Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagCategory(after + " portrait", second));

                Assert.True(VpbLocalDatabase.TryRenameGalleryUserTagPrefixWithChildren(before, after, out _, out _));
                var categories = new Dictionary<string, long>();
                Assert.True(VpbLocalDatabase.TryReadGalleryUserTagCategoryAssignments(categories));
                Assert.Equal(first, categories[after]);
                Assert.Equal(second, categories[after + " light"]);
                Assert.Equal(externalDestination ? second : first, categories[after + " portrait"]);
            }
        }
    }
}
