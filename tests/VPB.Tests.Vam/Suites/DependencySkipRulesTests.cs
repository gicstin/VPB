using System.IO;
using System.Collections.Generic;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class DependencySkipRulesTests
    {
        public DependencySkipRulesTests(VamFixture vam) { }

        [Fact]
        public void FailedRuleWritesPreserveTheSavedRulesAndSettingsRevision()
        {
            using (var install = new TempInstall("blocked-save"))
            {
                const string first = "Maker.Scene.1", second = "Maker.Scene.2";
                var rules = new DependencySkipRules();
                Assert.True(rules.SetRule(first, true));
                int before = rules.Revision;
                string path = Path.Combine(install.PluginDataDir, "skipped_dependencies.json");
                byte[] previous = File.ReadAllBytes(path);
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.False(rules.SetRule(second, true));
                    Assert.False(rules.SetRule(first, false));
                }
                Assert.Equal(before, rules.Revision);
                Assert.True(rules.Skips(first));
                Assert.False(rules.Skips(second));
                Assert.Equal(previous, File.ReadAllBytes(path));
                Assert.True(new DependencySkipRules().Skips(first));
            }
        }

        [Fact]
        public void ExactSkipPreventsForcedLatestRegistrationOnBehalfOfTheBlockedRequest()
        {
            using (var install = new TempInstall("skipped-force-latest"))
            using (var library = new VamLibrary(install))
            {
                library.AddScene("Creator", "Pack", 5);
                const string path = "Creator.Pack.1:/Saves/scene/sample.json";
                var rules = new DependencySkipRules();
                HeadlessVam.OverrideSetting("ForceLatestAllDependencies", true);
                try
                {
                    Assert.Equal("Creator.Pack.5:/Saves/scene/sample.json", VamOnDemandLoader.TryRewriteBestAvailableEntryPath(path, false, rules));
                    Assert.True(rules.SetRule("Creator.Pack.1", true));
                    Assert.Null(VamOnDemandLoader.TryRewriteBestAvailableEntryPath(path, true, rules));
                    Assert.True(rules.SetRule("Creator.Pack.1", false));
                    Assert.True(rules.SetRule("Creator.Pack.5", true));
                    Assert.Null(VamOnDemandLoader.TryRewriteBestAvailableEntryPath(path, true, rules));
                }
                finally { HeadlessVam.OverrideSetting("ForceLatestAllDependencies", false); }
            }
        }

        [Fact]
        public void TemporarySceneOverridesDropSkippedDependenciesAndKeepTheSelectedSceneHost()
        {
            using (new TempInstall("skipped-scene-overrides"))
            {
                var rules = new DependencySkipRules();
                rules.SetRule("Creator.Scene.*", true);
                rules.SetRule("Creator.Missing.*", true);
                rules.SetRule("Creator.Script.3", true);
                var uids = new HashSet<string> { "Creator.Scene.1", "Creator.Missing.9", "Creator.Missing.latest", "Creator.Script.3", "Creator.Script.2" };
                rules.ExcludeSkippedSceneDependencies(uids, "creator.scene.1");
                Assert.True(uids.SetEquals(new[] { "Creator.Scene.1", "Creator.Script.2" }));
                rules.ExcludeSkippedSceneDependencies(uids, null);
                Assert.True(uids.SetEquals(new[] { "Creator.Script.2" }));
            }
        }

        [Fact]
        public void MissingDependenciesCanBeSkippedReloadedAndAllowedAgain()
        {
            using (new TempInstall("skipped-dependencies"))
            {
                var rules = new DependencySkipRules();
                string exact = DependencySkipRules.RuleFor("cs digital studio.Hair.12", false);
                string group = DependencySkipRules.RuleFor("Maker.Preset.min3", true);
                Assert.Null(DependencySkipRules.RuleFor("Maker.Preset.latest", false));
                Assert.Null(DependencySkipRules.RuleFor("../Maker.Preset.1", true));
                rules.SetRule(exact, true);
                rules.SetRule(group, true);

                rules = new DependencySkipRules();
                Assert.True(rules.Skips("CS digital studio.Hair.12"));
                Assert.False(rules.Skips("cs digital studio.Hair.latest"));
                Assert.False(rules.Skips("cs digital studio.Hair.11"));
                Assert.True(rules.Skips("maker.preset.latest"));
                Assert.True(rules.Skips("maker.preset.min3"));
                Assert.True(rules.Skips("maker.preset.4"));
                Assert.False(rules.Skips("maker.preset2.4"));
                Assert.Equal(2, rules.ListRules().Count);
                rules.SetRule(exact, false);
                rules.SetRule(group, false);
                Assert.Empty(new DependencySkipRules().ListRules());
            }
        }
    }
}
