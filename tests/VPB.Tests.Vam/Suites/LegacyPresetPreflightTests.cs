using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using SimpleJSON;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class LegacyPresetPreflightTests
    {
        static string requestedPath;
        static int sourceReads;
        static int dependencyPasses;
        static string dependencyText;

        public LegacyPresetPreflightTests(VamFixture vam) { }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LegacyPreflightReadsOnceForSimTexturesAndDependencies(bool appearance)
        {
            CheckPreflight(appearance, "{\"simTexture\":\"./maps/custom.png\",\"atoms\":[]}", true);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MalformedSimJsonDoesNotSkipDependencyPreflight(bool appearance)
        {
            CheckPreflight(appearance, "{\"simTexture\":\"unterminated", false);
        }

        [Theory]
        [InlineData(false, "uid", "SELF:/Custom/maps/custom.png", "Custom/maps/custom.png")]
        [InlineData(true, "latest", "SELF:/Custom/maps/custom.png", "Custom/maps/custom.png")]
        [InlineData(false, "file", "SELF:/Custom/maps/custom.png", "Custom/maps/custom.png")]
        [InlineData(true, "uid", "SELF:\\Custom/maps/custom.png", "Custom/maps/custom.png")]
        [InlineData(false, "latest", "SELF:\\textures/custom.png", "textures/custom.png")]
        [InlineData(false, "latest", "./maps/custom.png", "Saves/scene/maps/custom.png")]
        [InlineData(true, "file", "./maps/custom.png", "Saves/scene/maps/custom.png")]
        public void PackagedLegacyPreflightKeepsSimReferencesAndOriginalDependencyText(
            bool appearance, string address, string texturePath, string expectedTexturePath)
        {
            var root = new JSONClass();
            root["simTexture"] = texturePath;
            root["atoms"] = new JSONArray();
            CheckPreflight(appearance, root.ToString(), true, address, expectedTexturePath);
        }

        static void CheckPreflight(bool appearance, string text, bool valid,
            string packageAddress = null, string expectedTexturePath = null)
        {
            using (var install = new TempInstall("legacy-preset-preflight"))
            using (var library = new VamLibrary(install))
            {
                if (packageAddress == null)
                {
                    requestedPath = Path.Combine(install.EnsureDir("Saves", "scene"), "legacy.json");
                    File.WriteAllText(requestedPath, text);
                }
                else
                {
                    var package = library.Add(new VarFixture("Creator", "LegacyPreset", 7)
                        .WithText("Saves/scene/legacy.json", text).WithMeta());
                    string prefix = packageAddress == "latest" ? "Creator.LegacyPreset.latest"
                        : packageAddress == "file" ? package.Path : package.Uid;
                    requestedPath = prefix + ":/Saves/scene/legacy.json";
                    Assert.NotNull(FileManager.GetVarFileEntry(requestedPath));
                }
                sourceReads = 0;
                dependencyPasses = 0;
                dependencyText = null;
                HeadlessVam.ClearLog();
                var registry = (HashSet<string>)AccessTools.Field(typeof(SuperControllerHook), "simTextureRegistry").GetValue(null);
                var savedRegistry = new HashSet<string>(registry);
                var harmony = new Harmony("vpb.tests.legacy-preset-preflight");
                MethodInfo load = AccessTools.Method(typeof(UI), "LoadJSONWithFallback", new[] { typeof(string), typeof(FileEntry) });
                MethodInfo read = AccessTools.Method(typeof(FileManager), "OpenStreamReader", new[] { typeof(string), typeof(bool) });
                MethodInfo dependencies = AccessTools.Method(typeof(FileButton), "EnsureInstalledInternal", new[] { typeof(string) });
                try
                {
                    registry.Clear();
                    harmony.Patch(load, prefix: new HarmonyMethod(typeof(LegacyPresetPreflightTests), "ReadLooseJson"));
                    harmony.Patch(read, prefix: new HarmonyMethod(typeof(LegacyPresetPreflightTests), "CountSourceRead"));
                    harmony.Patch(dependencies, prefix: new HarmonyMethod(typeof(LegacyPresetPreflightTests), "CaptureDependencies"));

                    if (appearance) AtomHook.PreLoadAppearancePreset(null, requestedPath);
                    else AtomHook.PreLoadPreset(null, requestedPath);

                    Assert.True(sourceReads == 1,
                        "Applying a legacy preset must not read its source separately for SIM textures and dependencies; reads=" + sourceReads);
                    Assert.Equal(1, dependencyPasses);
                    Assert.Equal(text, dependencyText);
                    if (valid)
                    {
                        string resolvedTexture = packageAddress == null
                            ? Path.Combine(install.Root, "Saves/scene/maps/custom.png")
                            : "Creator.LegacyPreset.7:/" + expectedTexturePath;
                        Assert.True(SuperControllerHook.IsSimulationTexturePath(resolvedTexture),
                            "The shared preset read must keep resolved packaged and relative SIM textures CPU-readable: " + resolvedTexture);
                    }
                    else
                    {
                        Assert.Contains("Failed to parse preset", HeadlessVam.LogDump());
                    }
                }
                finally
                {
                    harmony.Unpatch(load, HarmonyPatchType.Prefix, harmony.Id);
                    harmony.Unpatch(read, HarmonyPatchType.Prefix, harmony.Id);
                    harmony.Unpatch(dependencies, HarmonyPatchType.Prefix, harmony.Id);
                    registry.Clear();
                    foreach (string path in savedRegistry) registry.Add(path);
                    requestedPath = null;
                }
            }
        }

        static bool ReadLooseJson(string path, ref JSONNode __result)
        {
            if (!string.Equals(path, requestedPath, StringComparison.Ordinal)) return true;
            sourceReads++;
            __result = JSON.Parse(File.ReadAllText(path));
            return false;
        }

        static void CountSourceRead(string path)
        {
            if (string.Equals(path, requestedPath, StringComparison.Ordinal)) sourceReads++;
        }

        static bool CaptureDependencies(string text)
        {
            dependencyPasses++;
            dependencyText = text;
            return false;
        }
    }
}
