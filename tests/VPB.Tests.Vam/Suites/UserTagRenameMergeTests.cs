using System;
using System.Collections.Generic;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class UserTagRenameMergeTests
    {
        private const string GalleryCategory = "Scenes";
        private const string Pkg = "Creator.Pack.1";
        private const string ItemPath = "Saves/scene/one.json";

        public UserTagRenameMergeTests(VamFixture vam) { }

        private static void Tag(params string[] names)
        {
            int inserted;
            Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagsToRow(GalleryCategory, Pkg, ItemPath, names, out inserted),
                "Could not tag the fixture row, so nothing below means anything.");
        }

        private static long NewCategory(string name)
        {
            long id;
            Assert.True(VpbLocalDatabase.TryCreateGalleryUserTagCategory(name, "#cc3333", out id),
                "Could not create the fixture category " + name + ".");
            return id;
        }

        private static void Categorise(string tag, long categoryId)
        {
            Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagCategory(tag, categoryId),
                "Could not put the fixture tag " + tag + " in a category.");
        }

        private static Dictionary<string, long> Categories()
        {
            var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            Assert.True(VpbLocalDatabase.TryReadGalleryUserTagCategoryAssignments(map));
            return map;
        }

        private static HashSet<string> TagsOnRow()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Assert.True(VpbLocalDatabase.TryGetGalleryUserTagsForRow(GalleryCategory, Pkg, ItemPath, names));
            return names;
        }

        [Fact]
        public void RenamePreviewWorksWhenThePrefixHasChildTags()
        {
            using (new TempInstall("tagrename"))
            {
                Tag("red", "red dress");

                string normalized;
                bool wouldMerge;
                Assert.True(
                    VpbLocalDatabase.TryPreviewGalleryUserTagRenameMergeConflict("red", "crimson", out normalized, out wouldMerge),
                    "Renaming a tag that has child tags (red -> crimson with 'red dress' present) is rejected as an invalid name in the Tag Editor.");
                Assert.False(wouldMerge, "The rename preview asks to merge into a tag that does not exist.");
            }
        }

        [Fact]
        public void RenamePreviewStillSeesAClashAfterAFreeName()
        {
            using (new TempInstall("tagrename"))
            {
                Tag("red", "red dress", "crimson dress");

                string normalized;
                bool wouldMerge;
                Assert.True(
                    VpbLocalDatabase.TryPreviewGalleryUserTagRenameMergeConflict("red", "crimson", out normalized, out wouldMerge),
                    "Renaming a tag that has child tags is rejected as an invalid name in the Tag Editor.");
                Assert.True(wouldMerge,
                    "'red dress' -> 'crimson dress' merges into an existing tag, but the Tag Editor does not ask before merging.");
            }
        }

        [Fact]
        public void RenameKeepsTheCategoryOfTheTagAndItsChildren()
        {
            using (new TempInstall("tagrename"))
            {
                Tag("red", "red dress");
                long colours = NewCategory("Colours");
                Categorise("red", colours);
                Categorise("red dress", colours);

                string normalized;
                int moved;
                Assert.True(VpbLocalDatabase.TryRenameGalleryUserTagPrefixWithChildren("red", "crimson", out normalized, out moved));

                Assert.Equal(new HashSet<string>(new[] { "crimson", "crimson dress" }), TagsOnRow());
                Dictionary<string, long> map = Categories();
                Assert.True(map.ContainsKey("crimson") && map["crimson"] == colours,
                    "A renamed tag drops out of its category and loses its colour in the Tag Editor.");
                Assert.True(map.ContainsKey("crimson dress") && map["crimson dress"] == colours,
                    "A child tag renamed along with its prefix drops out of its category.");
            }
        }

        [Fact]
        public void RenameIntoAnExistingTagKeepsThatTagsCategory()
        {
            using (new TempInstall("tagrename"))
            {
                Tag("red", "crimson");
                long colours = NewCategory("Colours");
                long moods = NewCategory("Moods");
                Categorise("red", colours);
                Categorise("crimson", moods);

                string normalized;
                int moved;
                Assert.True(VpbLocalDatabase.TryRenameGalleryUserTagPrefixWithChildren("red", "crimson", out normalized, out moved));

                Dictionary<string, long> map = Categories();
                Assert.True(map.ContainsKey("crimson") && map["crimson"] == moods,
                    "Renaming onto an existing tag overwrote that tag's own category.");
            }
        }

        [Fact]
        public void MergeIntoANewNameKeepsTheCategoryTheSourcesShare()
        {
            using (new TempInstall("tagmerge"))
            {
                Tag("red", "scarlet");
                long colours = NewCategory("Colours");
                Categorise("red", colours);
                Categorise("scarlet", colours);

                string normalized;
                int moved;
                Assert.True(VpbLocalDatabase.TryMergeGalleryUserTagsInto(new[] { "red", "scarlet" }, "crimson", out normalized, out moved));

                Assert.Equal(new HashSet<string>(new[] { "crimson" }), TagsOnRow());
                Dictionary<string, long> map = Categories();
                Assert.True(map.ContainsKey("crimson") && map["crimson"] == colours,
                    "Merging tags from one category into a new name leaves the merged tag uncategorised.");
            }
        }

        [Fact]
        public void MergeIntoAnExistingTagKeepsThatTagsCategory()
        {
            using (new TempInstall("tagmerge"))
            {
                Tag("red", "crimson");
                long colours = NewCategory("Colours");
                long moods = NewCategory("Moods");
                Categorise("red", colours);
                Categorise("crimson", moods);

                string normalized;
                int moved;
                Assert.True(VpbLocalDatabase.TryMergeGalleryUserTagsInto(new[] { "red" }, "crimson", out normalized, out moved));

                Dictionary<string, long> map = Categories();
                Assert.True(map.ContainsKey("crimson") && map["crimson"] == moods,
                    "Merging into an existing tag overwrote that tag's own category.");
            }
        }

        [Fact]
        public void MergeOfSourcesFromDifferentCategoriesDoesNotPickOne()
        {
            using (new TempInstall("tagmerge"))
            {
                Tag("red", "calm");
                long colours = NewCategory("Colours");
                long moods = NewCategory("Moods");
                Categorise("red", colours);
                Categorise("calm", moods);

                string normalized;
                int moved;
                Assert.True(VpbLocalDatabase.TryMergeGalleryUserTagsInto(new[] { "red", "calm" }, "mixed", out normalized, out moved));

                Assert.False(Categories().ContainsKey("mixed"),
                    "Merging tags from two categories put the result in one of them, chosen by selection order.");
            }
        }

        [Fact]
        public void MergeIgnoresUncategorisedSources()
        {
            using (new TempInstall("tagmerge"))
            {
                Tag("red", "plain");
                long colours = NewCategory("Colours");
                Categorise("red", colours);

                string normalized;
                int moved;
                Assert.True(VpbLocalDatabase.TryMergeGalleryUserTagsInto(new[] { "red", "plain" }, "crimson", out normalized, out moved));

                Dictionary<string, long> map = Categories();
                Assert.True(map.ContainsKey("crimson") && map["crimson"] == colours,
                    "Merging a categorised tag with an uncategorised one leaves the merged tag uncategorised.");
            }
        }

        [Fact]
        public void MergeIntoAnUncategorisedExistingTagGivesItTheSourcesCategory()
        {
            using (new TempInstall("tagmerge"))
            {
                Tag("red", "crimson");
                long colours = NewCategory("Colours");
                Categorise("red", colours);

                string normalized;
                int moved;
                Assert.True(VpbLocalDatabase.TryMergeGalleryUserTagsInto(new[] { "red" }, "crimson", out normalized, out moved));

                Dictionary<string, long> map = Categories();
                Assert.True(map.ContainsKey("crimson") && map["crimson"] == colours,
                    "Merging a categorised tag into an uncategorised one loses the category.");
            }
        }

        [Fact]
        public void MergeIntoOneOfTheSourcesKeepsItsCategory()
        {
            using (new TempInstall("tagmerge"))
            {
                Tag("red", "crimson");
                long colours = NewCategory("Colours");
                long moods = NewCategory("Moods");
                Categorise("red", colours);
                Categorise("crimson", moods);

                string normalized;
                int moved;
                Assert.True(VpbLocalDatabase.TryMergeGalleryUserTagsInto(new[] { "red", "crimson" }, "crimson", out normalized, out moved));

                Assert.Equal(new HashSet<string>(new[] { "crimson" }), TagsOnRow());
                Dictionary<string, long> map = Categories();
                Assert.True(map.ContainsKey("crimson") && map["crimson"] == moods,
                    "Merging a selection into one of its own tags changed that tag's category.");
            }
        }
    }
}
