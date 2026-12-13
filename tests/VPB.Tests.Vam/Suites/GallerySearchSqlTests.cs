using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class GallerySearchSqlTests
    {
        public GallerySearchSqlTests(VamFixture vam) { }

        private static int Placeholders(string sql)
        {
            int n = 0;
            foreach (char c in sql ?? "") if (c == '?') n++;
            return n;
        }

        // GalleryCategoryWhereContext is a struct: the search clause was written into a copy, its binds into
        // the shared list. Every title-bar search then failed the placeholder check and VPB re-ran the query
        // for the whole tab ("sqlite_bind_mismatch placeholders=1 binds=6" for one word).
        [Theory]
        [InlineData("goddess")]
        [InlineData("tag:blonde")]
        [InlineData("red dress -latex")]
        public void A_title_bar_search_puts_its_clause_and_its_binds_in_the_same_where(string text)
        {
            VpbLocalDatabase.GalleryCategoryWhereContext ctx = VpbLocalDatabase.BuildGalleryCategoryWhere(
                null, "Scenes", "", -1, GallerySearchQuery.Parse(text), null, null, null, null, false, false);
            Assert.NotEmpty(ctx.NameBindValues);
            Assert.Equal(ctx.NameBindValues.Count, Placeholders(ctx.NameAndFragment));
        }
    }
}
