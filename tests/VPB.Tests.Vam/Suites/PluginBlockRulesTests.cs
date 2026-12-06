using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class PluginBlockRulesTests
    {
        public PluginBlockRulesTests(VamFixture vam) { }

        [Theory]
        [InlineData("^foo.*bar$", "FOO---BAR", true)]
        [InlineData("^foo.*bar$", "FOO---BAR!", false)]
        [InlineData(@"[^\d]+\.cs$|\.dll$", "a3.dll", true)]
        [InlineData(@"[^\d]+\.cs$|\.dll$", "a3.cs", false)]
        [InlineData(@"post.?magic", "custom/Post Magic.cs", true)]
        [InlineData(@"post.?magic", "custom/Post++Magic.cs", false)]
        [InlineData(@"\\\|\[", @"\|[", true)]
        [InlineData("^[a-z]*a+a?a*b$", "b", false)]
        public void SupportedExpressionsMatchPluginPaths(string pattern, string value, bool expected)
        {
            Assert.Equal(expected, new PluginBlockPattern(pattern).Matches(value));
        }

        [Theory]
        [InlineData("(a+)+")]
        [InlineData("a{2,6}")]
        [InlineData(@"a\1")]
        [InlineData(@"\bpost")]
        [InlineData("foo||bar")]
        [InlineData("[a-z")]
        [InlineData("a**")]
        public void UnsafeOrUnsupportedSyntaxIsRejectedBeforeSave(string pattern)
        {
            Assert.Throws<FormatException>(() => new PluginBlockPattern(pattern));
        }

        [Fact]
        public void OnlyLoadedValidRulesSilenceMissingDependencyWarnings()
        {
            using (var install = new TempInstall("plugin-warning"))
            {
                string path = GlobalInfo.PluginFile("plugin_load_rules.txt");
                File.WriteAllText(path, "unknown rule");
                Assert.False(PluginBlockRules.HasActiveRules);
                foreach (string rule in new[] { "package Author.Tool", "version Author.Tool.3", "contains PostMagic", "regex ^Tool" })
                {
                    Assert.True(PluginBlockRules.TrySave(rule, out string error), error);
                    Assert.True(PluginBlockRules.HasActiveRules);
                }
                Assert.True(PluginBlockRules.TrySave("  ", out string clearError), clearError);
                Assert.False(PluginBlockRules.HasActiveRules);
            }
        }

        [Fact]
        public void AdjacentRepeatsCompleteOnALongNonmatch()
        {
            Assert.False(new PluginBlockPattern("^a*a*a*a*a*a*a*a*a*a*b$").Matches(new string('a', 32000)));
        }

        [Fact]
        public void SavedRulesApplyToTheRequestedUrlAndResolvedPackage()
        {
            using (var install = new TempInstall("plugin-block"))
            {
                string error;
                string rules = "package CS Digital Studio.Lights\nversion Author.Tool.2\ncontains PostMagic\nregex ^Custom/.+/(FX|Camera)";
                Assert.False(PluginBlockRules.TrySave(rules, out error));
                rules = "package CS Digital Studio.Lights\nversion Author.Tool.2\ncontains PostMagic\nregex ^Custom/.+/FX[0-9]+\\.cs$|camera.?shake";
                string previouslySaved = VPBConfig.Instance.HubFetchMissingMode;
                VPBConfig.Instance.HubFetchMissingMode = "Off";
                Assert.True(PluginBlockRules.TrySave(rules, out error), error);
                Assert.Equal("Off", VPBConfig.Instance.HubFetchMissingMode);
                using (new TempInstall("other-profile")) Assert.Equal("", PluginBlockRules.Text);
                Assert.Equal(previouslySaved, VPBConfig.Instance.HubFetchMissingMode);
                Assert.Equal(rules, PluginBlockRules.Text);
                Assert.True(PluginBlockRules.Matches("CS digital studio.Lights.12:/Custom/Scripts/a.cs", null));
                Assert.True(PluginBlockRules.Matches("Author.Tool.latest:/a.cs", "Author.Tool.2"));
                Assert.True(PluginBlockRules.Matches("Other.Pack.3:/Custom/Scripts/PATCHED_postmagic.cslist", null));
                Assert.True(PluginBlockRules.Matches("Custom/Scripts/FX32.cs", null));
                Assert.True(PluginBlockRules.Matches("Other.Pack.1:/camera-shake.cs", null));
                Assert.False(PluginBlockRules.Matches("Author.Tool.1:/a.cs", null));
                Assert.False(PluginBlockRules.Matches("CS Digital Studio.LightsExtra.12:/a.cs", null));
                Assert.False(PluginBlockRules.Matches("Custom/Scripts/FX32.cslist", null));
                Assert.Equal("", MVRPluginManagerHook.AllowedPluginUrl("Custom/Scripts/PostMagic.cs"));
                Assert.Equal("Custom/Scripts/Other.cs", MVRPluginManagerHook.AllowedPluginUrl("Custom/Scripts/Other.cs"));
                Assert.False(PluginBlockRules.TrySave("regex (a+)+$", out error));
                Assert.Equal(rules, PluginBlockRules.Text);
                Assert.True(PluginBlockRules.TrySave("", out error), error);
                Assert.False(PluginBlockRules.Matches("Custom/Scripts/PostMagic.cs", null));
                using (new TempInstall("other-profile")) Assert.Equal("", PluginBlockRules.Text);
                Assert.Equal("", PluginBlockRules.Text);
            }
        }

        [Fact]
        public void FailedSaveLeavesExistingRulesActive()
        {
            using (var install = new TempInstall("plugin-block-write-error"))
            {
                string path = GlobalInfo.PluginFile("plugin_load_rules.txt");
                Assert.True(PluginBlockRules.TrySave("contains Existing", out string error), error);
                File.Move(path, path + ".original");
                Directory.CreateDirectory(path);
                Assert.False(PluginBlockRules.TrySave("contains Draft", out error));
                Assert.False(string.IsNullOrEmpty(error));
                Assert.Equal("contains Existing", PluginBlockRules.Text);
                Assert.True(PluginBlockRules.Matches("Custom/Scripts/Existing.cs", null));
                Assert.False(PluginBlockRules.Matches("Custom/Scripts/Draft.cs", null));
                Assert.Empty(Directory.GetFiles(install.PluginDataDir, "plugin_load_rules.txt.*.tmp"));
            }
        }

        [Fact]
        public void LoadingRulesRunAfterRemovingThePreviousPluginAndBeforeCheckingTheNewFile()
        {
            var cleanupMethod = AccessTools.Method(typeof(MVRPluginManager), "RemovePluginScriptControllers");
            var urlField = AccessTools.Field(typeof(MVRPlugin), "pluginURLJSON");
            var getter = AccessTools.PropertyGetter(typeof(JSONStorableString), "val");
            var exists = AccessTools.Method(typeof(MVR.FileManagement.FileManager), "FileExists",
                new[] { typeof(string), typeof(bool), typeof(bool) });
            var target = AccessTools.Method(typeof(MVRPluginManager), "SyncPluginUrlInternal");
            string il = BitConverter.ToString(target.GetMethodBody().GetILAsByteArray());
            string readUrl = InstructionBytes(OpCodes.Ldfld, urlField) + "-" + InstructionBytes(OpCodes.Callvirt, getter);
            Assert.True(il.IndexOf(InstructionBytes(OpCodes.Call, cleanupMethod), StringComparison.Ordinal) >= 0);
            Assert.True(il.IndexOf(readUrl, StringComparison.Ordinal) > il.IndexOf(InstructionBytes(OpCodes.Call, cleanupMethod), StringComparison.Ordinal));
            Assert.True(il.IndexOf(InstructionBytes(OpCodes.Call, exists), StringComparison.Ordinal) > il.IndexOf(readUrl, StringComparison.Ordinal));
            var instructions = new List<CodeInstruction>(MVRPluginManagerHook.FilterPluginLoad(new[] {
                new CodeInstruction(OpCodes.Call, cleanupMethod), new CodeInstruction(OpCodes.Ldfld, urlField),
                new CodeInstruction(OpCodes.Callvirt, getter), new CodeInstruction(OpCodes.Call, exists)
            }));
            int cleanup = instructions.FindIndex(i => i.operand is MethodInfo m && m.Name == "RemovePluginScriptControllers");
            int filter = instructions.FindIndex(i => i.operand is MethodInfo m && m.Name == "AllowedPluginUrl");
            int open = instructions.FindIndex(i => i.operand is MethodInfo m && m.Name == "FileExists");
            Assert.True(cleanup >= 0 && filter > cleanup && open > filter,
                "Changing a blocked slot must tear down its previous scripts before any check or load of the replacement file.");
            Assert.Equal(OpCodes.Call, instructions[filter].opcode);
        }

        private static string InstructionBytes(OpCode code, MemberInfo member)
        {
            return code.Value.ToString("X2") + "-" + BitConverter.ToString(BitConverter.GetBytes(member.MetadataToken));
        }
    }
}
