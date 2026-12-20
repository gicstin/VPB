using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class McpTagToolsTests
    {
        private const string Item = "Creator.Pack.1:/Saves/scene/one.json";

        public McpTagToolsTests(VamFixture vam) { }

        private sealed class CategorySource : IDisposable
        {
            private readonly Func<List<string>> _previous;

            public CategorySource(params string[] names)
            {
                _previous = VpbMcpTagStore.CategoryNamesSource;
                VpbMcpTagStore.CategoryNamesSource = delegate { return new List<string>(names); };
            }

            public void Dispose() { VpbMcpTagStore.CategoryNamesSource = _previous; }
        }

        private static VamMcpTools.Result Call(string tool, string json)
        {
            var args = JSON.Parse(json) as JSONClass;
            Assert.NotNull(args);
            return VpbMcpTagTools.Run(tool, new VamMcpTools.Args(args));
        }

        private static JSONNode Ok(string tool, string json)
        {
            return McpResultCheck.Ok(Call, VpbMcpTagTools.OutputSchemaOf, tool, json);
        }

        private static string Mismatch(JSONNode value, JSONNode schema, string at)
        {
            return McpResultCheck.Mismatch(value, schema, at);
        }

        [Fact]
        public void Host_id_publishes_as_vpb()
        {
            // The hub names a provider by GUID slug, plus '-<storeId>' unless the store id is "vamMcp".
            Assert.Equal("vamMcp", VpbMcpHost.HostId);
        }

        [Fact]
        public void Descriptions_name_no_old_tool_or_mode()
        {
            var built = new List<VamMcpTools.ToolBuilder>();
            VpbMcpTagTools.Declare(delegate(string name)
            {
                var b = new VamMcpTools.ToolBuilder(name);
                built.Add(b);
                return b;
            });
            Assert.Equal(new List<string> { "find_content", "organise_content", "delete_tags" },
                built.ConvertAll(b => b.Name));
            string[] stale = { "read tool", "edit tool", "delete tool", "get_item_tags", "find_items" };
            foreach (VamMcpTools.ToolBuilder b in built)
            {
                var texts = new List<string> { b.DescriptionText };
                foreach (VamMcpTools.ArgSpec arg in b.ArgList) texts.Add(arg.Description);
                foreach (string text in texts)
                    foreach (string old in stale)
                        Assert.False(text.IndexOf(old, StringComparison.OrdinalIgnoreCase) >= 0,
                            b.Name + " still names '" + old + "': " + text);
            }
        }

        [Theory]
        [InlineData("find_content")]
        [InlineData("organise_content")]
        [InlineData("delete_tags")]
        public void EachToolsOutputSchemaIsAFlatObjectTheHubCanPublish(string tool)
        {
            string text = VpbMcpTagTools.OutputSchemaOf(tool);
            JSONNode schema = JSON.Parse(text);
            Assert.Equal("object", schema["type"].Value);
            Assert.True(schema["required"] == null || schema["required"].Count == 0, tool + " requires a field some mode does not return.");
            foreach (string banned in new[] { "anyOf", "oneOf", "allOf" })
                Assert.DoesNotContain(banned, text);
            Assert.True(text.Length < 6000, tool + " output schema is larger than the hub's node budget allows.");
        }

        [Fact]
        public void PerCategoryCountsAndAnEditsCategoryIdAreDeclaredAsIntegers()
        {
            // SimpleJSON writes every number as a string; the hub retypes only what a schema declares.
            // list_tags' byCategory keys are the user's categories (a map, so additionalProperties),
            // and edit's tagCategory is a category object in some modes and a name in others.
            JSONNode read = JSON.Parse(VpbMcpTagTools.OutputSchemaOf("find_content"));
            JSONNode byCategory = read["properties"]["tags"]["items"]["properties"]["byCategory"];
            Assert.Equal("integer", byCategory["additionalProperties"]["type"].Value);
            JSONNode edit = JSON.Parse(VpbMcpTagTools.OutputSchemaOf("organise_content"));
            JSONNode tagCategory = edit["properties"]["tagCategory"];
            Assert.Equal("integer", tagCategory["properties"]["id"]["type"].Value);
            Assert.Equal(new List<string> { "object", "string" }, Names(tagCategory["type"]));
        }

        [Fact]
        public void TheResultCheckerReadsAdditionalPropertiesAsJsonSchemaDoes()
        {
            // {} and true admit any extra key; false admits none. (Absent stays strict on purpose:
            // every key a tool returns must be declared.)
            JSONNode value = JSON.Parse("{\"a\":1,\"k\":\"v\"}");
            const string head = "{\"type\":\"object\",\"properties\":{\"a\":{}},\"additionalProperties\":";
            Assert.Null(Mismatch(value, JSON.Parse(head + "{}}"), "x"));
            Assert.Null(Mismatch(value, JSON.Parse(head + "true}"), "x"));
            Assert.NotNull(Mismatch(value, JSON.Parse(head + "false}"), "x"));
            Assert.NotNull(Mismatch(value, JSON.Parse("{\"type\":\"object\",\"properties\":{\"a\":{}}}"), "x"));
        }

        private static List<string> Names(JSONNode array)
        {
            var list = new List<string>();
            foreach (JSONNode n in array.AsArray) list.Add(n.Value);
            return list;
        }

        private static JSONNode CategoryNamed(JSONNode listed, string name)
        {
            foreach (JSONNode c in listed["tagCategories"].AsArray)
                if (c["name"].Value == name) return c;
            return null;
        }

        private static JSONNode TagNamed(JSONNode listed, string name)
        {
            foreach (JSONNode t in listed["tags"].AsArray)
                if (t["name"].Value == name) return t;
            return null;
        }

        [Theory]
        [InlineData("find_content", "{\"mode\":\"bogus\"}", "'mode' must be one of: list_tags, get_item, search, list_saved_filters, history, list_tag_categories")]
        [InlineData("organise_content", "{\"mode\":\"delete_tag\",\"tag\":\"x\"}", "'mode' must be one of: add_tags, remove_tags")]
        [InlineData("delete_tags", "{\"mode\":\"add_tags\"}", "'mode' must be one of: delete_tag, delete_tag_category, merge_tags")]
        [InlineData("find_content", "{}", "'mode' must be one of")]
        public void AnUnknownModeNamesTheModesTheToolHas(string tool, string json, string expected)
        {
            VamMcpTools.Result r = Call(tool, json);
            Assert.Equal("error", r.Status);
            Assert.Contains(expected, r.Message);
            Assert.StartsWith(tool, r.Message);
        }

        [Theory]
        [InlineData("find_content", "{\"mode\":\"get_item\"}", "'item' is required")]
        [InlineData("find_content", "{\"mode\":\"list_tags\",\"item\":\"x\"}", "'item' is not an argument of this mode")]
        [InlineData("find_content", "{\"mode\":\"list_tag_categories\",\"limit\":5}", "'limit' is not an argument of this mode")]
        [InlineData("find_content", "{\"mode\":\"get_item\",\"item\":\"x\",\"tags\":[\"a\"]}", "'tags' is not an argument of this mode")]
        [InlineData("find_content", "{\"mode\":\"search\"}", "needs 'category'")]
        [InlineData("find_content", "{\"mode\":\"search\",\"tags\":[]}", "'tags' must hold 1 to 8 names")]
        [InlineData("find_content", "{\"mode\":\"search\",\"tags\":[\"1\",\"2\",\"3\",\"4\",\"5\",\"6\",\"7\",\"8\",\"9\"]}", "'tags' must hold 1 to 8 names")]
        [InlineData("find_content", "{\"mode\":\"search\",\"tags\":[\"\"]}", "'tags' must hold only non-empty strings")]
        [InlineData("find_content", "{\"mode\":\"search\",\"tags\":[\"a\"],\"limit\":0}", "'limit' must be 1 to 100")]
        [InlineData("find_content", "{\"mode\":\"search\",\"tags\":[\"a\"],\"limit\":101}", "'limit' must be 1 to 100")]
        [InlineData("find_content", "{\"mode\":\"search\",\"tags\":[\"a\"],\"offset\":-1}", "'offset' must be 0 or more")]
        [InlineData("find_content", "{\"mode\":\"search\",\"tags\":[\"a\"],\"match\":\"some\"}", "'match' must be 'all' or 'any'")]
        [InlineData("organise_content", "{\"mode\":\"add_tags\",\"item\":\"x\",\"tags\":[\"a\"]}", "'category' is required")]
        [InlineData("organise_content", "{\"mode\":\"remove_tags\",\"item\":\"x\",\"category\":\"Scenes\"}", "'tags' is required")]
        [InlineData("organise_content", "{\"mode\":\"rename_tag\",\"tag\":\"a\"}", "'newName' is required")]
        [InlineData("organise_content", "{\"mode\":\"rename_tag\",\"tag\":\"\",\"newName\":\"b\"}", "'tag' must not be empty")]
        [InlineData("organise_content", "{\"mode\":\"rename_tag\",\"tag\":\"a\",\"newName\":\"b\",\"color\":\"#112233\"}", "'color' is not an argument of this mode")]
        [InlineData("organise_content", "{\"mode\":\"create_tag_category\"}", "'tagCategory' is required")]
        [InlineData("organise_content", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"A\",\"color\":\"mcpred\"}", "'color' must be #RRGGBB")]
        [InlineData("organise_content", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"A\",\"color\":\"#12345\"}", "'color' must be #RRGGBB")]
        [InlineData("organise_content", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"A\",\"color\":\"#12345G\"}", "'color' must be #RRGGBB")]
        [InlineData("organise_content", "{\"mode\":\"rename_tag_category\",\"tagCategory\":\"A\"}", "'newName' is required")]
        [InlineData("organise_content", "{\"mode\":\"set_tag_category_color\",\"tagCategory\":\"A\"}", "'color' is required")]
        [InlineData("organise_content", "{\"mode\":\"set_tag_category\",\"tags\":[\"a\"]}", "'tagCategory' is required")]
        [InlineData("organise_content", "{\"mode\":\"clear_tag_category\",\"tags\":[\"a\"],\"tagCategory\":\"A\"}", "'tagCategory' is not an argument of this mode")]
        [InlineData("delete_tags", "{\"mode\":\"delete_tag\"}", "'tag' is required")]
        [InlineData("delete_tags", "{\"mode\":\"delete_tag_category\"}", "'tagCategory' is required")]
        [InlineData("delete_tags", "{\"mode\":\"merge_tags\",\"tags\":[\"a\"]}", "'into' is required")]
        [InlineData("delete_tags", "{\"mode\":\"merge_tags\",\"into\":\"b\"}", "'tags' is required")]
        [InlineData("delete_tags", "{\"mode\":\"delete_tag\",\"tag\":\"a\",\"into\":\"b\"}", "'into' is not an argument of this mode")]
        public void ARefusedCallNamesTheToolTheModeAndWhatWasWrong(string tool, string json, string expected)
        {
            VamMcpTools.Result r = Call(tool, json);
            Assert.Equal("error", r.Status);
            Assert.Contains(expected, r.Message);
            Assert.StartsWith(tool + " (mode '", r.Message);
        }

        [Fact]
        public void ATagCategoryNameOverSixtyFourCharactersIsRefusedBeforeVpbSeesIt()
        {
            VamMcpTools.Result r = Call("organise_content", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"" + new string('a', 65) + "\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("'tagCategory' must be 1 to 64 characters", r.Message);
        }

        [Fact]
        public void AnItemThatIsNotAPackageAddressIsRefusedWithTheReason()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            {
                VamMcpTools.Result loose = Call("find_content", "{\"mode\":\"get_item\",\"item\":\"C:/Games/x.json\"}");
                Assert.Equal("error", loose.Status);
                Assert.Contains("package uid", loose.Message);

                VamMcpTools.Result latest = Call("find_content", "{\"mode\":\"get_item\",\"item\":\"Creator.Pack.latest:/a.json\"}");
                Assert.Equal("error", latest.Status);
                Assert.Contains("concrete version", latest.Message);
            }
        }

        [Fact]
        public void ATagFiledUnderAnUnknownGalleryTabIsRefusedWithTheRealTabs()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes", "Appearance"))
            {
                VamMcpTools.Result r = Call("organise_content", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"scenes\",\"tags\":[\"mcpred\"]}");
                Assert.Equal("error", r.Status);
                Assert.Contains("Scenes, Appearance", r.Message);
            }
        }

        [Fact]
        public void TheAllTabRefusesNewTagsBecauseItListsPackagesNotItems()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes", "All"))
            {
                VamMcpTools.Result r = Call("organise_content", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"All\",\"tags\":[\"mcpred\"]}");
                Assert.Equal("error", r.Status);
                Assert.Contains("lists whole packages", r.Message);
            }
        }

        [Fact]
        public void ATagAddedToAnItemCanBeReadBackFoundAndRemoved()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes", "Appearance"))
            {
                int baseline = Ok("find_content", "{\"mode\":\"list_tags\"}")["totalAssignments"].AsInt;
                JSONNode added = Ok("organise_content", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"McpRed\",\"McpBlue\"]}");
                Assert.Equal(new List<string> { "mcpblue", "mcpred" }, Names(added["added"]));
                Assert.Equal(0, added["notApplied"].AsArray.Count);

                JSONNode item = Ok("find_content", "{\"mode\":\"get_item\",\"item\":\"" + Item + "\"}");
                Assert.Equal(1, item["tagged"].AsArray.Count);
                Assert.Equal("Scenes", item["tagged"][0]["category"].Value);
                Assert.Equal(new List<string> { "mcpblue", "mcpred" }, Names(item["tagged"][0]["tags"]));

                JSONNode found = Ok("find_content", "{\"mode\":\"search\",\"tags\":[\"mcpred\"]}");
                Assert.Equal(1, found["total"].AsInt);
                Assert.Equal(Item, found["items"][0]["ref"].Value);

                JSONNode none = Ok("find_content", "{\"mode\":\"search\",\"tags\":[\"mcpred\",\"mcpgreen\"],\"match\":\"all\"}");
                Assert.Equal(0, none["total"].AsInt);

                JSONNode either = Ok("find_content", "{\"mode\":\"search\",\"tags\":[\"mcpred\",\"mcpgreen\"],\"match\":\"any\"}");
                Assert.Equal(1, either["total"].AsInt);

                JSONNode listed = Ok("find_content", "{\"mode\":\"list_tags\"}");
                Assert.Equal(1, TagNamed(listed, "mcpred")["items"].AsInt);
                Assert.Equal(1, TagNamed(listed, "mcpred")["byCategory"]["Scenes"].AsInt);
                Assert.Equal(baseline + 2, listed["totalAssignments"].AsInt);

                JSONNode removed = Ok("organise_content", "{\"mode\":\"remove_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpred\"]}");
                Assert.Equal(new List<string> { "mcpred" }, Names(removed["removed"]));

                JSONNode after = Ok("find_content", "{\"mode\":\"get_item\",\"item\":\"" + Item + "\"}");
                Assert.Equal(new List<string> { "mcpblue" }, Names(after["tagged"][0]["tags"]));
            }
        }

        // Review B I-6: VaM resolves package entries case-insensitively, but VPB's tag rows match pkg_uid and
        // internal_path exactly and VPB keys them by its entry's own uid and path. A caller's other spelling
        // made a second row VPB's grid never shows.
        private sealed class EntrySource : IDisposable
        {
            private readonly Func<string, FileEntry> _previous = VpbMcpTagTools.ResolveItemEntry;

            public EntrySource(string uid, string path)
            {
                VpbMcpTagTools.ResolveItemEntry = delegate(string r)
                {
                    return string.Equals(r, uid + ":/" + path, StringComparison.OrdinalIgnoreCase)
                        ? new VarFileEntry(uid, path, DateTime.UtcNow, 1, "", "", 0) : null;
                };
            }

            public void Dispose() { VpbMcpTagTools.ResolveItemEntry = _previous; }
        }

        [Fact]
        public void TagsAreKeyedByVpbsOwnEntryNotTheCallersSpelling()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            using (new EntrySource("Creator.Pack.1", "Saves/scene/One.json"))
            {
                JSONNode added = Ok("organise_content", "{\"mode\":\"add_tags\",\"item\":\"creator.pack.1:/saves/scene/one.json\",\"category\":\"Scenes\",\"tags\":[\"mcpred\"]}");
                Assert.Contains("mcpred", VpbMcpTagStore.TagsForRow("Scenes", "Creator.Pack.1", "Saves/scene/One.json"));
                Assert.Empty(VpbMcpTagStore.TagsForRow("Scenes", "creator.pack.1", "saves/scene/one.json"));
                Assert.Equal("Creator.Pack.1:/Saves/scene/One.json", added["item"].Value);
                Ok("organise_content", "{\"mode\":\"add_tags\",\"item\":\"Creator.Pack.1:/Saves/scene/One.json\",\"category\":\"Scenes\",\"tags\":[\"mcpred\"]}");
                Assert.Equal(1, TagNamed(Ok("find_content", "{\"mode\":\"list_tags\"}"), "mcpred")["items"].AsInt);
                JSONNode item = Ok("find_content", "{\"mode\":\"get_item\",\"item\":\"CREATOR.PACK.1:/SAVES/SCENE/ONE.JSON\"}");
                Assert.Equal("mcpred", item["tagged"][0]["tags"][0].Value);
                JSONNode removed = Ok("organise_content", "{\"mode\":\"remove_tags\",\"item\":\"creator.pack.1:/saves/scene/one.json\",\"category\":\"Scenes\",\"tags\":[\"mcpred\"]}");
                Assert.Equal(new List<string> { "mcpred" }, Names(removed["removed"]));
            }
        }

        [Fact]
        public void AnItemVpbHasNoEntryForIsTaggedAsGivenAndSaysSo()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            using (new EntrySource("Other.Pack.1", "x.json"))
            {
                JSONNode added = Ok("organise_content", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpred\"]}");
                Assert.Equal(Item, added["item"].Value);
                Assert.Contains("as given", added["note"].Value);
            }
        }

        // Review B M-7: a read-back that fails after the write must say the write may have landed.
        [Theory]
        [InlineData("add_tags")]
        [InlineData("remove_tags")]
        public void AFailedReadBackAfterATagWriteSaysTheWriteMayHaveLanded(string mode)
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            {
                Func<string, string, string, HashSet<string>> real = VpbMcpTagStore.RowTagsSource;
                int reads = 0;
                VpbMcpTagStore.RowTagsSource = delegate(string c, string p, string i)
                {
                    if (++reads > 1) throw new InvalidOperationException("VPB could not read the item's tags");
                    return real(c, p, i);
                };
                try
                {
                    VamMcpTools.Result r = Call("organise_content", "{\"mode\":\"" + mode + "\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpred\"]}");
                    Assert.Equal("error", r.Status);
                    Assert.Contains("may have landed", r.Message);
                    Assert.Contains("get_item", r.Message);
                }
                finally { VpbMcpTagStore.RowTagsSource = real; }
            }
        }

        // Review B M-3: VPB's merge gives a target with no category the sources' shared one
        // (CarryGalleryUserTagCategory); the result must say so and the rebuild must undo it.
        [Fact]
        public void MergingIntoATagWithNoCategoryReportsTheCategoryVpbGaveIt()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            {
                Ok("organise_content", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpsrc\"]}");
                Ok("organise_content", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"McpCat\"}");
                Ok("organise_content", "{\"mode\":\"set_tag_category\",\"tags\":[\"mcpsrc\"],\"tagCategory\":\"McpCat\"}");
                JSONNode r = Ok("delete_tags", "{\"mode\":\"merge_tags\",\"tags\":[\"mcpsrc\"],\"into\":\"mcpdst\"}");
                Assert.Equal("McpCat", r["intoTagCategoryAfter"]["name"].Value);
                Assert.Contains("clear_tag_category", r["rebuild"].Value);
                JSONNode cats = Ok("find_content", "{\"mode\":\"list_tag_categories\"}");
                Assert.Equal(new List<string> { "mcpdst" }, Names(CategoryNamed(cats, "McpCat")["tags"]));
            }
        }

        [Fact]
        public void MergingTagsWhoseCategoriesDifferReportsNoCategoryForTheTarget()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            {
                Ok("organise_content", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpone\",\"mcptwo\"]}");
                Ok("organise_content", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"McpCat\"}");
                Ok("organise_content", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"McpOther\"}");
                Ok("organise_content", "{\"mode\":\"set_tag_category\",\"tags\":[\"mcpone\"],\"tagCategory\":\"McpCat\"}");
                Ok("organise_content", "{\"mode\":\"set_tag_category\",\"tags\":[\"mcptwo\"],\"tagCategory\":\"McpOther\"}");
                JSONNode r = Ok("delete_tags", "{\"mode\":\"merge_tags\",\"tags\":[\"mcpone\",\"mcptwo\"],\"into\":\"mcpdst\"}");
                Assert.Equal("", r["intoTagCategoryAfter"]["name"].Value);
                Assert.DoesNotContain("clear_tag_category", r["rebuild"].Value);
            }
        }

        [Fact]
        public void MergingIntoATagWithACategoryReportsTheCategoryItKeeps()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            {
                Ok("organise_content", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpsrc\",\"mcpdst\"]}");
                Ok("organise_content", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"McpCat\"}");
                Ok("organise_content", "{\"mode\":\"set_tag_category\",\"tags\":[\"mcpdst\"],\"tagCategory\":\"McpCat\"}");
                JSONNode r = Ok("delete_tags", "{\"mode\":\"merge_tags\",\"tags\":[\"mcpsrc\"],\"into\":\"mcpdst\"}");
                Assert.Equal("McpCat", r["intoTagCategory"]["name"].Value);
                Assert.Equal("McpCat", r["intoTagCategoryAfter"]["name"].Value);
                // The target had its category before the merge, so an undo has nothing to clear.
                Assert.DoesNotContain("clear_tag_category", r["rebuild"].Value);
                JSONNode cats = Ok("find_content", "{\"mode\":\"list_tag_categories\"}");
                Assert.Equal(new List<string> { "mcpdst" }, Names(CategoryNamed(cats, "McpCat")["tags"]));
            }
        }

        [Fact]
        public void TheIntoArgumentSaysATagWithNoCategoryTakesTheSourcesShared()
        {
            var built = new List<VamMcpTools.ToolBuilder>();
            VpbMcpTagTools.Declare(delegate(string name)
            {
                var b = new VamMcpTools.ToolBuilder(name);
                built.Add(b);
                return b;
            });
            foreach (VamMcpTools.ToolBuilder b in built)
                foreach (VamMcpTools.ArgSpec arg in b.ArgList)
                    if (arg.Name == "into") Assert.Contains("shared", arg.Description);
        }

        // Review B M-9: a panel still EXCLUDING a deleted or renamed tag filters on it too.
        private static GalleryPanel PanelFiltering(string[] included, string[] excluded)
        {
            // Unity objects cannot be constructed outside the engine; the tag sets are plain fields.
            var p = (GalleryPanel)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(GalleryPanel));
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            typeof(GalleryPanel).GetField("activeUserTags", flags).SetValue(p, new HashSet<string>(included, StringComparer.OrdinalIgnoreCase));
            typeof(GalleryPanel).GetField("excludedUserTags", flags).SetValue(p, new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase));
            return p;
        }

        [Fact]
        public void APanelExcludingAGoneTagIsReportedAsStale()
        {
            GalleryPanel p = PanelFiltering(new[] { "mcpred", "kept" }, new[] { "mcpgone", "other" });
            var gone = new HashSet<string>(new[] { "mcpred", "mcpgone" }, StringComparer.OrdinalIgnoreCase);
            List<string> included = p.McpActiveFiltersAmong(gone);
            List<string> excluded = p.McpExcludedFiltersAmong(gone);
            Assert.Equal(new List<string> { "mcpred" }, included);
            Assert.Equal(new List<string> { "mcpgone" }, excluded);
            JSONNode row = VpbMcpTagStore.StaleRow(2, included, excluded);
            Assert.Equal(2, row["panel"].AsInt);
            Assert.Equal("mcpred", row["tags"][0].Value);
            Assert.Equal("mcpgone", row["excludedTags"][0].Value);
            Assert.Null(Mismatch(row, JSON.Parse(VpbMcpTagTools.OutputSchemaOf("delete_tags"))["properties"]["gallery"]["properties"]["staleFilters"]["items"], "row"));

            GalleryPanel onlyExcluding = PanelFiltering(new string[0], new[] { "mcpgone" });
            Assert.NotNull(VpbMcpTagStore.StaleRow(0, onlyExcluding.McpActiveFiltersAmong(gone), onlyExcluding.McpExcludedFiltersAmong(gone)));
            GalleryPanel neither = PanelFiltering(new[] { "kept" }, new[] { "other" });
            Assert.Null(VpbMcpTagStore.StaleRow(0, neither.McpActiveFiltersAmong(gone), neither.McpExcludedFiltersAmong(gone)));
        }

        // Review B M-10: create_tag_category takes only #RRGGBB, so a rebuild must not tell it to take another.
        [Fact]
        public void DeletingACategoryWhoseColourIsNotHexSaysWhereToRestoreIt()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            {
                long id;
                Assert.True(VpbLocalDatabase.TryCreateGalleryUserTagCategory("McpNamed", "red", out id));
                JSONNode r = Ok("delete_tags", "{\"mode\":\"delete_tag_category\",\"tagCategory\":\"McpNamed\"}");
                Assert.Contains("Tag Editor", r["rebuild"].Value);
                Assert.True(VpbLocalDatabase.TryCreateGalleryUserTagCategory("McpHex", "#112233", out id));
                JSONNode hex = Ok("delete_tags", "{\"mode\":\"delete_tag_category\",\"tagCategory\":\"McpHex\"}");
                Assert.Contains("create_tag_category", hex["rebuild"].Value);
                Assert.Contains("#112233", hex["rebuild"].Value);
            }
        }

        [Fact]
        public void RemovingATagTheItemNeverHadIsReportedNotSilentlyIgnored()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            {
                Ok("organise_content", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpred\"]}");
                JSONNode r = Ok("organise_content", "{\"mode\":\"remove_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpgreen\"]}");
                Assert.Equal(0, r["removed"].AsArray.Count);
                Assert.Equal("mcpgreen", r["notRemoved"][0]["tag"].Value);
            }
        }

        [Fact]
        public void TagCategoriesCanBeCreatedFilledRecolouredRenamedAndDeleted()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            {
                int baseline = Ok("find_content", "{\"mode\":\"list_tags\"}")["totalAssignments"].AsInt;
                Ok("organise_content", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpred\",\"mcpred dress\"]}");

                JSONNode made = Ok("organise_content", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"McpColours\",\"color\":\"#CC3333\"}");
                Assert.True(made["created"].AsBool, "A new tag category was not reported as created.");
                Assert.Equal("#CC3333", made["tagCategory"]["color"].Value);

                JSONNode again = Ok("organise_content", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"McpColours\"}");
                Assert.False(again["created"].AsBool, "Creating a category that exists made a second one.");

                VamMcpTools.Result near = Call("organise_content", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"mcpcolours\"}");
                Assert.Equal("error", near.Status);
                Assert.Contains("already exists", near.Message);

                JSONNode set = Ok("organise_content", "{\"mode\":\"set_tag_category\",\"tags\":[\"mcpred\",\"mcpred dress\"],\"tagCategory\":\"McpColours\"}");
                Assert.True(set["complete"].AsBool, "Tags were not in their category after set_tag_category.");

                JSONNode cats = Ok("find_content", "{\"mode\":\"list_tag_categories\"}");
                Assert.Equal(new List<string> { "mcpred", "mcpred dress" }, Names(CategoryNamed(cats, "McpColours")["tags"]));

                JSONNode colour = Ok("organise_content", "{\"mode\":\"set_tag_category_color\",\"tagCategory\":\"McpColours\",\"color\":\"#3366CC\"}");
                Assert.Equal("#3366CC", colour["after"].Value);

                JSONNode renamedCat = Ok("organise_content", "{\"mode\":\"rename_tag_category\",\"tagCategory\":\"McpColours\",\"newName\":\"McpHues\"}");
                Assert.Equal("McpHues", renamedCat["after"].Value);

                JSONNode renamedTag = Ok("organise_content", "{\"mode\":\"rename_tag\",\"tag\":\"mcpred\",\"newName\":\"mcpcrimson\"}");
                Assert.True(renamedTag["complete"].AsBool, "Renaming a tag lost its child tag or its category.");
                Assert.Equal(2, renamedTag["renamed"].AsArray.Count);

                JSONNode afterRename = Ok("find_content", "{\"mode\":\"list_tag_categories\"}");
                Assert.Equal(new List<string> { "mcpcrimson", "mcpcrimson dress" }, Names(CategoryNamed(afterRename, "McpHues")["tags"]));

                JSONNode cleared = Ok("organise_content", "{\"mode\":\"clear_tag_category\",\"tags\":[\"mcpcrimson dress\"]}");
                Assert.True(cleared["complete"].AsBool, "A cleared tag still had a category.");

                JSONNode merged = Ok("delete_tags", "{\"mode\":\"merge_tags\",\"tags\":[\"mcpcrimson dress\"],\"into\":\"mcpcrimson\"}");
                Assert.True(merged["complete"].AsBool, "Merging tags left the source tag or lost its item.");

                JSONNode deletedCat = Ok("delete_tags", "{\"mode\":\"delete_tag_category\",\"tagCategory\":\"McpHues\"}");
                Assert.True(deletedCat["complete"].AsBool, "A deleted category still held tags.");
                Assert.Equal(new List<string> { "mcpcrimson" }, Names(deletedCat["tagsCleared"]));

                JSONNode deletedTag = Ok("delete_tags", "{\"mode\":\"delete_tag\",\"tag\":\"mcpcrimson\"}");
                Assert.True(deletedTag["complete"].AsBool, "A deleted tag still had item links.");
                Assert.Equal(1, deletedTag["itemsTotal"].AsInt);

                JSONNode empty = Ok("find_content", "{\"mode\":\"list_tags\"}");
                Assert.Equal(baseline, empty["totalAssignments"].AsInt);
                Assert.Null(TagNamed(empty, "mcpcrimson"));
            }
        }

        [Fact]
        public void RenamingATagOntoAnExistingTagIsRefusedBecauseThatIsAnIrreversibleMerge()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            {
                Ok("organise_content", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpred\",\"mcpcrimson\"]}");
                VamMcpTools.Result r = Call("organise_content", "{\"mode\":\"rename_tag\",\"tag\":\"mcpred\",\"newName\":\"mcpcrimson\"}");
                Assert.Equal("error", r.Status);
                Assert.Contains("MERGE", r.Message);
                Assert.Contains("delete_tags", r.Message);
            }
        }

        // ---- Review B I-3: rebuild data past the cap ----

        private sealed class RebuildFiles : IDisposable
        {
            private readonly Func<string> _previous;
            public readonly string Dir;

            public RebuildFiles(TempInstall install)
            {
                _previous = VpbMcpTagTools.RebuildDir;
                Dir = System.IO.Path.Combine(install.Root, "rebuild");
                VpbMcpTagTools.RebuildDir = () => Dir;
            }

            public string[] Files
            {
                get { return System.IO.Directory.Exists(Dir) ? System.IO.Directory.GetFiles(Dir) : new string[0]; }
            }

            public void Dispose() { VpbMcpTagTools.RebuildDir = _previous; }
        }

        private static void TagMany(string tag, int count, string prefix)
        {
            int n;
            for (int i = 0; i < count; i++)
                Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagsToRow("Scenes", "Creator.Pack.1",
                    "Saves/scene/" + prefix + i.ToString("000") + ".json", new[] { tag }, out n));
        }

        private static int Links(string tag)
        {
            JSONNode t = TagNamed(Ok("find_content", "{\"mode\":\"list_tags\"}"), tag);
            return t == null ? 0 : t["items"].AsInt;
        }

        [Fact]
        public void DeletingATagWithMoreLinksThanTheRebuildListHoldsIsRefusedUntilAcknowledged()
        {
            using (var install = new TempInstall("mcptags"))
            using (var files = new RebuildFiles(install))
            using (new CategorySource("Scenes"))
            {
                TagMany("mcpmany", 201, "m");
                VamMcpTools.Result r = Call("delete_tags", "{\"mode\":\"delete_tag\",\"tag\":\"mcpmany\"}");
                Assert.Equal("error", r.Status);
                Assert.Contains("201", r.Message);
                Assert.Contains("partialRebuild", r.Message);
                Assert.Contains("find_content", r.Message);
                Assert.Equal(201, Links("mcpmany"));

                JSONNode done = Ok("delete_tags", "{\"mode\":\"delete_tag\",\"tag\":\"mcpmany\",\"partialRebuild\":true}");
                Assert.True(done["complete"].AsBool);
                Assert.Equal(201, done["itemsTotal"].AsInt);
                Assert.Equal(1, done["itemsOmitted"].AsInt);
                Assert.Equal(0, Links("mcpmany"));
                Assert.Single(files.Files);
                Assert.Equal(files.Files[0], done["rebuildFile"].Value);
                Assert.Equal(201, JSON.Parse(System.IO.File.ReadAllText(files.Files[0]))["items"].Count);
            }
        }

        [Fact]
        public void MergingGivesTheSourcesItemsBeforeTheTargetsAndMarksWhatTheTargetHad()
        {
            using (var install = new TempInstall("mcptags"))
            using (var files = new RebuildFiles(install))
            using (new CategorySource("Scenes"))
            {
                TagMany("mcpblonde", 250, "b");
                TagMany("mcpblond", 40, "s");
                int n;
                Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagsToRow("Scenes", "Creator.Pack.1", "Saves/scene/b000.json", new[] { "mcpblond" }, out n));
                JSONNode r = Ok("delete_tags", "{\"mode\":\"merge_tags\",\"tags\":[\"mcpblond\"],\"into\":\"mcpblonde\"}");
                JSONNode src = r["sources"][0];
                Assert.Equal(41, src["items"].Count);
                Assert.Equal(0, src["itemsOmitted"].AsInt);
                int also = 0;
                foreach (JSONNode it in src["items"].AsArray) if (it["alsoInto"].AsBool) also++;
                Assert.Equal(1, also);
                Assert.Equal(250, r["intoBefore"]["itemsTotal"].AsInt);
                Assert.Equal(200 - 41, r["intoBefore"]["items"].Count);
                Assert.Contains("alsoInto", r["rebuild"].Value);
                Assert.Equal(250, JSON.Parse(System.IO.File.ReadAllText(r["rebuildFile"].Value))["intoBefore"]["items"].Count);
                Assert.True(r["complete"].AsBool);
            }
        }

        [Fact]
        public void MergingSourcesWithMoreLinksThanTheRebuildListHoldsIsRefusedUntilAcknowledged()
        {
            using (var install = new TempInstall("mcptags"))
            using (var files = new RebuildFiles(install))
            using (new CategorySource("Scenes"))
            {
                TagMany("mcpa", 120, "a");
                TagMany("mcpb", 120, "b");
                VamMcpTools.Result r = Call("delete_tags", "{\"mode\":\"merge_tags\",\"tags\":[\"mcpa\",\"mcpb\"],\"into\":\"mcpab\"}");
                Assert.Equal("error", r.Status);
                Assert.Contains("240", r.Message);
                Assert.Equal(120, Links("mcpa"));
                Assert.Equal(0, Links("mcpab"));
                JSONNode done = Ok("delete_tags", "{\"mode\":\"merge_tags\",\"tags\":[\"mcpa\",\"mcpb\"],\"into\":\"mcpab\",\"partialRebuild\":true}");
                Assert.True(done["complete"].AsBool);
                JSONNode saved = JSON.Parse(System.IO.File.ReadAllText(done["rebuildFile"].Value));
                Assert.Equal(120, saved["sources"][1]["items"].Count);
            }
        }

        // ---- Review B I-4: the hub passes on only ~1000 characters of an error ----

        [Fact]
        public void AFailureStateIsShortAndPutsItsStatusFieldsFirst()
        {
            var state = new JSONClass();
            state["tag"] = "mcpred";
            var items = new JSONArray();
            for (int i = 0; i < 200; i++)
            {
                var row = new JSONClass();
                row["category"] = "Scenes";
                row["item"] = "Creator.Pack.1:/Saves/scene/some-long-scene-name-" + i + ".json";
                items.Add(row);
            }
            state["items"] = items;
            state["itemsTotal"].AsInt = 200;
            state["rebuild"] = "to undo: add_tags with this tag to each item (category = its gallery tab), then set_tag_category";
            state["stillListed"].AsBool = false;
            state["linksLeft"].AsInt = 0;
            VamMcpTools.Result r = VpbMcpTagTools.Fail("VPB reported the tag deleted, but reading it back failed.", state);
            Assert.True(r.Message.Length <= 900, r.Message.Length + " characters: " + r.Message);
            Assert.Contains("stillListed", r.Message);
            Assert.Contains("linksLeft", r.Message);
            Assert.True(r.Message.IndexOf("stillListed", StringComparison.Ordinal) < r.Message.IndexOf("items\"", StringComparison.Ordinal));
        }

        [Fact]
        public void ACappedFailureLeavesRoomForTheModeLabelWithinTheHubsCut()
        {
            // Final review N9: VpbMcpModeTool prefixes "<tool> (mode '<mode>'): " (about 35 characters) to the
            // capped text; the hub then cuts at about 1000, so the cap leaves that room and the "..." shows.
            var state = new JSONClass();
            state["note"] = new string('x', 3000);
            VamMcpTools.Result r = VpbMcpTagTools.Fail(new string('m', 50), state);
            string labelled = "organise_tags (mode 'save_filter'): " + r.Message;
            Assert.True(labelled.Length <= 1000, labelled.Length + " characters");
            Assert.EndsWith("...", labelled);
        }

        [Fact]
        public void AReadBackThatFailsAfterADeleteKeepsTheWholeRebuildListInAFile()
        {
            using (var install = new TempInstall("mcptags"))
            using (var rebuild = new RebuildFiles(install))
            using (new CategorySource("Scenes"))
            {
                TagMany("mcpgone", 3, "g");
                Func<List<string>> real = VpbMcpTagStore.VocabularySource;
                int reads = 0;
                VpbMcpTagStore.VocabularySource = delegate
                {
                    if (++reads > 1) throw new InvalidOperationException("VPB could not read its tag vocabulary");
                    return real();
                };
                try
                {
                    VamMcpTools.Result r = Call("delete_tags", "{\"mode\":\"delete_tag\",\"tag\":\"mcpgone\"}");
                    Assert.Equal("error", r.Status);
                    Assert.Contains("may have landed", r.Message);
                    Assert.True(r.Message.Length <= 1000, r.Message.Length + " characters");
                    string[] files = rebuild.Files;
                    Assert.Single(files);
                    Assert.Contains(files[0], r.Message);
                    JSONNode saved = JSON.Parse(System.IO.File.ReadAllText(files[0]));
                    Assert.Equal("mcpgone", saved["tag"].Value);
                    Assert.Equal(3, saved["items"].Count);
                }
                finally
                {
                    VpbMcpTagStore.VocabularySource = real;
                }
            }
        }

        [Fact]
        public void AFailureCarriesWhatVpbHoldsNowInItsMessage()
        {
            var state = new JSONClass();
            state["before"] = "mcpred";
            VamMcpTools.Result r = VpbMcpTagTools.Fail("VPB reported failure.", state);
            Assert.Equal("error", r.Status);
            Assert.Contains("VPB reported failure.", r.Message);
            Assert.Contains("\"before\"", r.Message);
            Assert.Contains("mcpred", r.Message);
        }
    }
}
