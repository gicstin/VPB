using VPB.src.util;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class SceneExtractFileEntryTests
    {
        public SceneExtractFileEntryTests(VamFixture vam) { }

        [Fact]
        public void NameAndPathDropCharactersPathRejectsWhileLookupFieldsStayRaw()
        {
            var row = new SceneExtractCardRow
            {
                Fp = "abc",
                PkgUid = "Creator.Pkg.3",
                ScenePath = "Saves/scene/A<B.json",
                AtomId = "Haley|Tess",
                UseCount = 1
            };

            var card = new SceneExtractFileEntry(PresetFingerprint.Appearance, row, null);

            char[] rejected = System.IO.Path.GetInvalidPathChars();
            Assert.Equal(-1, card.Name.IndexOfAny(rejected));
            Assert.Equal(-1, card.Path.IndexOfAny(rejected));
            Assert.StartsWith("Haley_Tess", card.Name);
            Assert.Equal("Haley|Tess", card.AtomId);
            Assert.Equal("Saves/scene/A<B.json", card.ScenePath);
        }
    }
}
