using System.Collections.Generic;
using SimpleJSON;
using VPB.src.util;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class SceneAtomExtractorTests
    {
        public SceneAtomExtractorTests(VamFixture vam) { }

        private const string Scene =
            "{ \"version\" : \"1.22\", \"atoms\" : [\n" +
            "  { \"id\" : \"CoreControl\", \"type\" : \"CoreControl\", \"storables\" : [ { \"id\" : \"textures\", \"faceDiffuseUrl\" : \"x\" } ] },\n" +
            "  { \"id\" : \"Person#2\", \"on\" : \"true\", \"type\" : \"Person\", \"storables\" : [\n" +
            "    { \"id\" : \"geometry\", \"character\" : \"Female 1\", \"clothing\" : [ { \"id\" : \"SELF:/Custom/Clothing/Female/a/Dress.vam\", \"enabled\" : \"true\" }, { \"id\" : \"Off.Thing.2:/x.vam\", \"enabled\" : \"false\" } ], \"morphs\" : [ { \"uid\" : \"a}b\", \"value\" : \"0.5\" } ] },\n" +
            "    { \"id\" : \"plugin#0_VamTimeline.AtomPlugin\", \"Animation\" : { \"Clips\" : [ \"{[\\\"quoted]}\" ] } },\n" +
            "    { \"id\" : \"textures\", \"faceDiffuseUrl\" : \"SELF:/Custom/Atom/Person/Textures/face.jpg\" },\n" +
            "    { \"id\" : \"skin\", \"Gloss\" : \"4\" },\n" +
            "    { \"id\" : \"hipControl\", \"position\" : { \"x\" : \"0.1\", \"y\" : \"1\", \"z\" : \"0\" }, \"rotation\" : { \"x\" : \"0\", \"y\" : \"90\", \"z\" : \"0\" } }\n" +
            "  ] },\n" +
            "  { \"id\" : \"Person\", \"type\" : \"Person\", \"storables\" : [ { \"id\" : \"textures\" }, { \"id\" : \"skin\" } ] }\n" +
            "] }";

        private static SceneAtomExtractor.AtomRecord First(string scene, string pkg)
        {
            var found = new List<SceneAtomExtractor.AtomRecord>();
            SceneAtomExtractor.Extract(scene, pkg, found);
            return found.Count > 0 ? found[0] : null;
        }

        [Fact]
        public void FindsEveryPersonWithRangeAndPinnedSkinPreset()
        {
            var found = new List<SceneAtomExtractor.AtomRecord>();
            Assert.Equal(2, SceneAtomExtractor.Extract(Scene, "Creator.Pkg.3", found));
            SceneAtomExtractor.AtomRecord a = found[0];
            Assert.Equal("Person#2", a.AtomId);
            Assert.Equal("Female 1", a.Character);
            Assert.True(a.Start > 0 && a.End > a.Start);
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(Scene);
            Assert.Equal("Person#2", JSON.Parse(System.Text.Encoding.UTF8.GetString(bytes, a.Start, a.End - a.Start))["id"].Value);
            Assert.Contains(PresetFingerprint.Skin, a.Fps.Keys);
            Assert.Contains(PresetFingerprint.Clothing, a.Fps.Keys);
            Assert.Contains(PresetFingerprint.Pose, a.Fps.Keys);
            JSONArray storables = JSON.Parse(a.SkinPreset)["storables"].AsArray;
            Assert.Equal("Creator.Pkg.3:/Custom/Atom/Person/Textures/face.jpg", storables[1]["faceDiffuseUrl"].Value);
            Assert.DoesNotContain(PresetFingerprint.Skin, found[1].Fps.Keys);
        }

        [Fact]
        public void MatchingVapGivesTheSameFingerprintDespiteKeyOrderAndVersion()
        {
            SceneAtomExtractor.AtomRecord a = First(Scene, "Creator.Pkg.3");
            string skinVap = "{ \"storables\" : [ { \"faceDiffuseUrl\" : \"Creator.Pkg.latest:/Custom/Atom/Person/Textures/face.jpg\", \"id\" : \"textures\" }, { \"id\" : \"geometry\", \"character\" : \"Female 1\" } ] }";
            string clothingVap = "{ \"storables\" : [ { \"id\" : \"geometry\", \"clothing\" : [ { \"id\" : \"Creator.Pkg.1:/Custom/Clothing/Female/a/Dress.vam\" } ] } ] }";
            Assert.Equal(a.Fps[PresetFingerprint.Skin], PresetFingerprint.ComputeForPreset(skinVap, "Other.Pkg.1", PresetFingerprint.Skin));
            Assert.Equal(a.Fps[PresetFingerprint.Clothing], PresetFingerprint.ComputeForPreset(clothingVap, "Other.Pkg.1", PresetFingerprint.Clothing));
        }

        [Fact]
        public void FormattingDoesNotChangeFingerprints()
        {
            SceneAtomExtractor.AtomRecord a = First(Scene, "P.1");
            SceneAtomExtractor.AtomRecord b = First(Scene.Replace("\n", "").Replace(" : ", ":"), "P.1");
            Assert.Equal(a.Fps, b.Fps);
        }

        [Fact]
        public void BrokenMorphListFallsBackInsteadOfLooping()
        {
            string broken = Scene.Replace("[ { \"uid\" : \"a}b\", \"value\" : \"0.5\" } ]", "[ { \"uid\" : \"a\" }, \"uid\" : \"b\" } ]");
            var found = new List<SceneAtomExtractor.AtomRecord>();
            SceneAtomExtractor.Extract(broken, "P.1", found);
            Assert.True(SceneAtomExtractor.LastExtractUsedFallback);
        }

        [Fact]
        public void MalformedSceneYieldsNothing()
        {
            var found = new List<SceneAtomExtractor.AtomRecord>();
            Assert.Equal(0, SceneAtomExtractor.Extract("{ \"atoms\" : [ { \"id\" : \"P\", \"type\" : \"Person\", \"storables\" : [ { \"id\"", "P.1", found));
            Assert.Equal(0, SceneAtomExtractor.Extract("not json", "P.1", found));
        }

        [Fact]
        public void StoredRangeReadsTheSameAtomBackFromTheZip()
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vpb-sceneextract-" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            string var = System.IO.Path.Combine(dir, "Creator.Pkg.3.var");
            try
            {
                using (var zs = new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(System.IO.File.Create(var)))
                {
                    zs.PutNextEntry(new ICSharpCode.SharpZipLib.Zip.ZipEntry("Saves/scene/a.json"));
                    byte[] b = System.Text.Encoding.UTF8.GetBytes(Scene);
                    zs.Write(b, 0, b.Length);
                    zs.CloseEntry();
                }
                SceneAtomExtractor.AtomRecord a = First(Scene, "Creator.Pkg.3");
                JSONClass atom = VPB.GalleryPanel.ReadSceneAtom(var, "Saves/scene/a.json", "Person#2", a.Start, a.End);
                Assert.Equal("Person#2", atom["id"].Value);
                var ids = new List<string>();
                foreach (JSONNode st in atom["storables"].AsArray) ids.Add(st["id"].Value);
                Assert.Equal(new[] { "geometry", "textures", "skin", "hipControl" }, ids.ToArray());
                Assert.Equal("true", atom["on"].Value);
                Assert.Equal("Person#2", VPB.GalleryPanel.ReadSceneAtom(var, "Saves/scene/a.json", "Person#2", -1, -1)["id"].Value);
                Assert.Equal("Person#2", VPB.GalleryPanel.ReadSceneAtom(var, "Saves/scene/a.json", "Person#2", 3, 9)["id"].Value);
            }
            finally { System.IO.Directory.Delete(dir, true); }
        }

        [Theory]
        [InlineData("Creator.Pkg.12", "Creator.Pkg")]
        [InlineData("Creator.Pkg.latest", "Creator.Pkg")]
        [InlineData("Creator.Pkg", "Creator.Pkg")]
        [InlineData("Creator.Pkg.v2", "Creator.Pkg.v2")]
        public void PackageFamilyDropsOnlyTheVersion(string uid, string family)
        {
            Assert.Equal(family, PresetFingerprint.PackageFamily(uid));
        }
    }
}
