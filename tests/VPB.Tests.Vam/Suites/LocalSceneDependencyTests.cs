using System.Collections.Generic;
using System.IO;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class LocalSceneDependencyTests
    {
        public LocalSceneDependencyTests(VamFixture vam) { }

        [Theory]
        [InlineData("latest")]
        [InlineData("min12")]
        [InlineData("123")]
        public void SpacedCreatorSurvivesEverySceneScan(string version)
        {
            string uid = "cs digital studio.Hair." + version;
            string json = "{\"path\":\"" + uid + ":/Custom/Hair/test.vam\",\"notes\":\"See Acme.Other.9 for details\"}";
            var expected = new[] { uid, "Acme.Other.9" };
            Assert.True(DependencyExtractor.ExtractDependenciesFromRawText(json).SetEquals(expected));
            Assert.True(DependencyExtractor.ExtractDependenciesFromJson(json, false).SetEquals(expected));
            Assert.True(VarNameParser.Parse(json).SetEquals(new[] { uid }), "Scene loading must resolve the same package as auto-install.");
        }

        [Fact]
        public void BareUidFieldsKeepTheFullCreator()
        {
            const string uid = "cs digital studio.Hair.1";
            string json = "{\"uid\":\"" + uid + "\"}";
            Assert.True(DependencyExtractor.ExtractDependenciesFromRawText(json).SetEquals(new[] { uid }));
            Assert.True(DependencyExtractor.ExtractDependenciesFromJson(json, false).SetEquals(new[] { uid }));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(8)]
        [InlineData(512)]
        public void ChunkBoundariesDoNotInventShorterPackageNamesOrVersions(int offset)
        {
            const string uid = "cs digital studio.Hair.123";
            string value = uid + ":/Custom/Hair/test.vam";
            string prefix = "{\"padding\":\"";
            string separator = "\",\"path\":\"";
            string json = prefix + new string('x', 65536 - prefix.Length - separator.Length - uid.Length + offset)
                + separator + value + "\"}";
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, json);
                Assert.True(DependencyExtractor.ExtractDependenciesFromFile(path).SetEquals(new[] { uid }),
                    "A local scene must request only the complete package UID when a read boundary divides its reference.");
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void PluginPrewarmKeepsTheFullCreatorName()
        {
            const string uid = "cs digital studio.Hair.3";
            var hosts = new HashSet<string>();
            var collect = typeof(SceneLoadingUtils).GetMethod("CollectPluginHostUidsFromContent",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            collect.Invoke(null, new object[] { "{\"plugin#0\":\"" + uid + ":/Custom/Scripts/Test.cs\"}", hosts });
            Assert.True(hosts.SetEquals(new[] { uid }), "The full plugin host UID must stay available for late restore.");
        }
    }
}
