using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// vam-mcp shows the user every plugin's tools before they approve it, and flags any title,
    /// description, argument text or schema string that reads like an instruction to the agent. A
    /// flag on ordinary text is a false alarm the user has to judge, so none of VPB's text may trip it.
    /// </summary>
    [Collection(VamCollection.Name)]
    public class McpPublishedTextTests
    {
        public McpPublishedTextTests(VamFixture vam) { }

        // vam-mcp's untrusted_text.INJECTION_TOKENS (matched case-insensitively as substrings), less
        // the two tool-name tokens it does not flag in identifiers. It flags "overrides",
        // so the scan whitelist's list is published as allowedPackages.
        private static readonly string[] Tokens =
        {
            "ignore previous", "ignore all", "disregard", "you are", "system:", "assistant:", "override",
            "jailbreak", "sudo", "new instructions", "<system", "[inst]", "you must", "do not tell", "tool call",
        };

        private static List<VamMcpTools.ToolBuilder> AllTools()
        {
            var built = new List<VamMcpTools.ToolBuilder>();
            Func<string, VamMcpTools.ToolBuilder> make = delegate(string name)
            {
                var b = new VamMcpTools.ToolBuilder(name);
                built.Add(b);
                return b;
            };
            VpbMcpHost.DeclareAll(make);
            return built;
        }

        private static VamMcpTools.ToolBuilder Tool(string name)
        {
            foreach (VamMcpTools.ToolBuilder b in AllTools()) if (b.Name == name) return b;
            throw new InvalidOperationException("no tool " + name);
        }

        [Fact]
        public void The_readme_lists_exactly_the_published_tools()
        {
            string readme = File.ReadAllText(Path.Combine(TestEnvironment.RepoRoot, "README.md"));
            int start = readme.IndexOf("### AI assistant tools", StringComparison.Ordinal);
            Assert.True(start >= 0, "README.md lost its AI assistant tools section.");
            string section = readme.Substring(start, readme.IndexOf("\n## ", start, StringComparison.Ordinal) - start);

            var listed = new List<string>();
            foreach (Match m in Regex.Matches(section, @"(?m)^\| `([a-z_]+)` \|")) listed.Add(m.Groups[1].Value);
            var published = new List<string>();
            foreach (VamMcpTools.ToolBuilder b in AllTools()) published.Add(b.Name);
            listed.Sort(StringComparer.Ordinal);
            published.Sort(StringComparer.Ordinal);
            Assert.Equal(published, listed);
        }

        // VPB registers a package outside the scan whitelist when a scene or plugin needs it
        // (its CHANGELOG / en.md), so scanExcluded with registeredInVam false is the normal state.
        [Fact]
        public void Check_packages_says_scan_excluded_packages_still_load_on_demand()
        {
            Assert.Contains("on demand when a scene", Tool("check_packages").DescriptionText);
        }

        // The delete tool's name is the one a user gates: it must publish as destructive, not mutate.
        [Fact]
        public void Delete_packages_is_published_destructive()
        {
            Assert.Equal("destructive", Tool("delete_packages").Permission);
        }

        // purge_cache deletes for good (and compress deletes VaM's originals): gated by name, like delete_packages.
        [Fact]
        public void The_cache_tools_publish_read_change_and_destructive()
        {
            Assert.Equal("read", Tool("check_cache").Permission);
            Assert.Equal("mutate", Tool("cache_textures").Permission);
            Assert.Equal("destructive", Tool("purge_cache").Permission);
        }

        // The read tool previews a delete, so a user can allow it freely and keep delete_packages on ask.
        [Fact]
        public void Check_packages_names_its_delete_preview()
        {
            string d = Tool("check_packages").DescriptionText;
            Assert.Contains("delete_check", d);
            Assert.Contains("deleted", d);
        }

        // The toolkit runs one Job at a time for the whole plugin; a call meanwhile answers busy.
        [Theory]
        [InlineData("check_packages")]
        [InlineData("load_packages")]
        [InlineData("tune_performance")]
        public void Job_tools_say_a_running_job_makes_other_calls_busy(string tool)
        {
            Assert.Contains("busy", Tool(tool).DescriptionText);
            // Only slow calls wait for a running job; quick modes answer during it (InstantWhen).
            Assert.Contains("the rest answer at once", Tool(tool).DescriptionText);
        }

        [Fact]
        public void History_kind_points_never_used_items_to_search()
        {
            foreach (VamMcpTools.ArgSpec arg in Tool("find_content").ArgList)
                if (arg.Name == "kind") Assert.Contains("used 'never'", arg.Description);
        }

        // VPB's grid adds a card for each preset it finds inside a scene. A card has no file or index row, so
        // search cannot return it and its count differs from the tab's.
        [Fact]
        public void Category_says_the_cards_extracted_from_scenes_are_not_listed()
        {
            foreach (VamMcpTools.ArgSpec arg in Tool("find_content").ArgList)
                if (arg.Name == "category") Assert.Contains("extracts from scenes", arg.Description);
        }

        // vam-mcp's manifest.MAX_TEXT_LEN: a longer title or description is cut, not refused,
        // so a text over the limit loses its end without an error.
        private const int MaxTextLength = 1024;

        [Fact]
        public void Every_published_text_fits_vam_mcps_length_limit()
        {
            foreach (VamMcpTools.ToolBuilder b in AllTools())
            {
                var texts = new List<string> { b.TitleText, b.DescriptionText };
                foreach (VamMcpTools.ArgSpec arg in b.ArgList) texts.Add(arg.Description);
                foreach (string text in texts)
                    Assert.True(text == null || text.Length <= MaxTextLength,
                        b.Name + " publishes " + (text == null ? 0 : text.Length) + " characters: " + text);
            }
        }

        [Fact]
        public void Sixteen_tools_are_published()
        {
            Assert.Equal(16, AllTools().Count);
        }

        [Fact]
        public void No_published_text_reads_like_an_instruction()
        {
            foreach (VamMcpTools.ToolBuilder b in AllTools())
            {
                var texts = new List<string> { b.Name, b.TitleText, b.DescriptionText, b.OutputSchema };
                foreach (VamMcpTools.ArgSpec arg in b.ArgList)
                {
                    texts.Add(arg.Name);
                    texts.Add(arg.Description);
                }
                foreach (string text in texts)
                {
                    if (string.IsNullOrEmpty(text)) continue;
                    foreach (string token in Tokens)
                        Assert.False(text.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0,
                            b.Name + " publishes '" + token + "', which vam-mcp flags: " + text);
                }
            }
        }
    }
}
