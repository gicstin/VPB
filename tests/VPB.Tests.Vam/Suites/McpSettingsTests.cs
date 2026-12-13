using System;
using System.Collections.Generic;
using System.IO;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// Settings (wave 2 part 5): check_settings and change_settings read and change an allow-list of
    /// VPB's settings through the same fields and saves VPB's own settings panel uses.
    /// </summary>
    [Collection(VamCollection.Name)]
    public class McpSettingsTests : IDisposable
    {
        private readonly TempInstall _install = new TempInstall("settings");
        private readonly VPBConfig _config = new VPBConfig();

        public McpSettingsTests(VamFixture vam)
        {
            VpbMcpSettings.Config = () => _config;
        }

        public void Dispose()
        {
            VpbMcpSettings.ResetSeams();
            _install.Dispose();
        }

        private static VamMcpTools.Result Call(string tool, string json)
        {
            var a = new VamMcpTools.Args((JSONClass)JSON.Parse(json));
            return tool == VpbMcpSettings.CheckTool ? VpbMcpSettings.RunCheck(a) : VpbMcpSettings.RunChange(a);
        }

        private static JSONNode Ok(string tool, string json)
        {
            return McpResultCheck.Ok((t, j) => Call(t, j), VpbMcpSettings.OutputSchemaOf, tool, json);
        }

        private static JSONNode Row(JSONNode r, string key)
        {
            foreach (JSONNode s in (JSONArray)r["settings"]) if (s["key"].Value == key) return s;
            return null;
        }

        [Fact]
        public void List_describes_every_setting_on_the_allow_list()
        {
            JSONNode r = Ok(VpbMcpSettings.CheckTool, "{\"mode\":\"list\"}");
            var keys = new List<string>();
            foreach (JSONNode s in (JSONArray)r["settings"])
            {
                keys.Add(s["key"].Value);
                Assert.Contains(s["type"].Value, new[] { "bool", "int", "choice" });
                Assert.Contains(s["effect"].Value, new[] { "now", "next use", "next scene load", "next start" });
                Assert.False(string.IsNullOrEmpty(s["about"].Value), s["key"].Value);
            }
            Assert.Equal(VpbMcpSettings.Keys.Length, keys.Count);
            Assert.True(keys.Count >= 15, "about 20 settings");
        }

        [Theory]
        [InlineData("StartupScenePath")]
        [InlineData("ForceLatestDependencies")]
        [InlineData("ForceExactPackageVersions")]
        [InlineData("LoadParallelAssetBundles")]
        [InlineData("LoadAttributeSlowFrames")]
        [InlineData("DeleteOriginalCacheAfterCompression")]
        [InlineData("GalleryKey")]
        [InlineData("LoadDependenciesWithPackage")]
        public void Settings_vpb_decides_alone_are_not_on_the_list(string never)
        {
            foreach (string k in VpbMcpSettings.Keys)
                Assert.False(k.Equals(never, StringComparison.OrdinalIgnoreCase), k);
            VamMcpTools.Result r = Call(VpbMcpSettings.ChangeTool, "{\"mode\":\"set\",\"values\":{\"" + never + "\":true}}");
            Assert.Equal("error", r.Status);
            Assert.Contains("not one", r.Message);
        }

        [Fact]
        public void Get_reads_the_values_vpb_holds()
        {
            _config.ClothingReplaceStrictness = 0;
            _config.SceneImportCacheLimitMb = 2048;
            _config.BlockInGameMessages = "VR Only";
            JSONNode r = Ok(VpbMcpSettings.CheckTool, "{\"mode\":\"get\",\"keys\":[\"replaceStrictness\",\"sceneImportCacheMb\",\"blockInGameMessages\"]}");
            Assert.Equal("Exact swap", Row(r, "replaceStrictness")["choice"].Value);
            Assert.Equal(2048, Row(r, "sceneImportCacheMb")["value"].AsInt);
            Assert.Equal("VR Only", Row(r, "blockInGameMessages")["choice"].Value);
            Assert.Equal(1024, Row(r, "sceneImportCacheMb")["default"].AsInt);
        }

        [Fact]
        public void Set_changes_vpbs_setting_saves_it_and_reads_it_back()
        {
            JSONNode r = Ok(VpbMcpSettings.ChangeTool,
                "{\"mode\":\"set\",\"values\":{\"replaceByFit\":false,\"replaceStrictness\":\"What it hides\",\"blockInGameMessages\":\"Both\"}}");
            Assert.False(_config.ClothingReplaceUseGeometry);
            Assert.Equal(1, _config.ClothingReplaceStrictness);
            Assert.Equal("Both", _config.BlockInGameMessages);
            Assert.Equal(3, ((JSONArray)r["changed"]).Count);
            JSONNode fit = ((JSONArray)r["changed"])[0];
            Assert.Equal("replaceByFit", fit["key"].Value);
            Assert.True(fit["before"].AsBool);
            Assert.False(fit["after"].AsBool);
        }

        [Fact]
        public void Each_setting_is_saved_to_vpbs_config_on_its_own()
        {
            Ok(VpbMcpSettings.ChangeTool, "{\"mode\":\"set\",\"values\":{\"blockInGameMessages\":\"Desktop Only\"}}");
            string cfg = File.ReadAllText(Path.Combine(_install.Root, "Saves", "PluginData", "VPB", "VPB.cfg"));
            Assert.Contains("Desktop Only", cfg);
        }

        [Fact]
        public void Set_clamps_a_number_with_vpbs_own_clamp_and_says_so()
        {
            JSONNode r = Ok(VpbMcpSettings.ChangeTool, "{\"mode\":\"set\",\"values\":{\"sceneImportCacheMb\":100000}}");
            Assert.Equal(VPBConfig.SceneImportCacheLimitMbMax, _config.SceneImportCacheLimitMb);
            JSONNode c = ((JSONArray)r["changed"])[0];
            Assert.Equal(VPBConfig.SceneImportCacheLimitMbMax, c["after"].AsInt);
            Assert.Contains("clamped", c["note"].Value);
        }

        [Theory]
        [InlineData("{\"replaceByFit\":\"yes\"}", "true or false")]
        [InlineData("{\"replaceStrictness\":\"Sometimes\"}", "Exact swap")]
        [InlineData("{\"sceneImportCacheMb\":\"lots\"}", "whole number")]
        [InlineData("{\"noSuchSetting\":1}", "not one")]
        public void Set_refuses_a_wrong_value_and_changes_nothing(string values, string named)
        {
            bool fitBefore = _config.ClothingReplaceUseGeometry;
            VamMcpTools.Result r = Call(VpbMcpSettings.ChangeTool, "{\"mode\":\"set\",\"values\":{\"replaceByFit\":false," + values.Substring(1) + "}");
            Assert.Equal("error", r.Status);
            Assert.Contains(named, r.Message);
            Assert.Equal(fitBefore, _config.ClothingReplaceUseGeometry);
        }

        [Fact]
        public void Values_are_typed_so_vam_mcp_sends_booleans_and_numbers_not_strings()
        {
            // vam-mcp turns a quoted "false" or "5" into a JSON boolean or number only where the schema
            // declares that type and not string; an untyped value arrives as a string.
            JSONNode check = JSON.Parse(VpbMcpSettings.OutputSchemaOf(VpbMcpSettings.CheckTool));
            JSONNode row = check["properties"]["settings"]["items"]["properties"];
            foreach (string k in new[] { "value", "default" })
            {
                string t = row[k]["type"].ToString();
                Assert.Contains("boolean", t);
                Assert.Contains("integer", t);
                Assert.DoesNotContain("string", t);
            }
            Assert.Equal("string", row["choice"]["type"].Value);
            JSONNode change = JSON.Parse(VpbMcpSettings.OutputSchemaOf(VpbMcpSettings.ChangeTool));
            JSONNode crow = change["properties"]["changed"]["items"]["properties"];
            Assert.DoesNotContain("string", crow["before"]["type"].ToString());
            Assert.Equal("string", crow["afterChoice"]["type"].Value);

            JSONNode got = Ok(VpbMcpSettings.CheckTool, "{\"mode\":\"get\",\"keys\":[\"blockInGameMessages\"]}");
            JSONNode b = Row(got, "blockInGameMessages");
            Assert.Equal("Off", b["choice"].Value);
            Assert.False(b.ToString().Contains("\"value\""), b.ToString());
        }

        [Fact]
        public void Reset_puts_vpbs_default_back()
        {
            _config.ClothingReplaceStrictness = 0;
            _config.HideMissingDependencyLogs = false;
            JSONNode r = Ok(VpbMcpSettings.ChangeTool, "{\"mode\":\"reset\",\"keys\":[\"replaceStrictness\",\"hideMissingDependencyLogs\"]}");
            Assert.Equal(2, _config.ClothingReplaceStrictness);
            Assert.True(_config.HideMissingDependencyLogs);
            Assert.Equal(2, ((JSONArray)r["changed"]).Count);
        }

        [Fact]
        public void A_value_already_set_is_reported_unchanged()
        {
            JSONNode r = Ok(VpbMcpSettings.ChangeTool, "{\"mode\":\"set\",\"values\":{\"replaceByFit\":true}}");
            Assert.Empty((JSONArray)r["changed"]);
            Assert.Equal("replaceByFit", ((JSONArray)r["unchanged"])[0].Value);
        }

        [Fact]
        public void A_bepinex_setting_vpb_has_not_loaded_is_refused_not_guessed()
        {
            VpbMcpSettings.Bep = () => null;
            JSONNode got = Ok(VpbMcpSettings.CheckTool, "{\"mode\":\"get\",\"keys\":[\"textureCompression\"]}");
            JSONNode row = Row(got, "textureCompression");
            Assert.True(row.ToString().Contains("\"unavailable\""), row.ToString());
            VamMcpTools.Result r = Call(VpbMcpSettings.ChangeTool, "{\"mode\":\"set\",\"values\":{\"textureCompression\":false}}");
            Assert.Equal("error", r.Status);
            Assert.Contains("loaded", r.Message);
        }
    }
}
