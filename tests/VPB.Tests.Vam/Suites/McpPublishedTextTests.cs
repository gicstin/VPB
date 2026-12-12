using System;
using System.Collections.Generic;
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
        // the two tool-name tokens it does not flag in identifiers. Seen live: the scan
        // whitelist's "overrides" flagged check_packages and load_packages.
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
            VpbMcpTagTools.Declare(make);
            VpbMcpPackages.Declare(make);
            VpbMcpPerformance.DeclareMeasure(make);
            VpbMcpPerformance.DeclareTune(make);
            return built;
        }

        [Fact]
        public void Seven_tools_are_published()
        {
            Assert.Equal(7, AllTools().Count);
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
