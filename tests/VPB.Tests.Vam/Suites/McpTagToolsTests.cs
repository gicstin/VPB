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
            VamMcpTools.Result r = Call(tool, json);
            Assert.True(r.Status == "ok", tool + " " + json + " failed in the game with: " + r.Message);
            JSONNode schema = JSON.Parse(VpbMcpTagTools.OutputSchemaOf(tool));
            string mismatch = Mismatch(r.Content, schema, tool);
            Assert.True(mismatch == null, tool + " " + json + " returned a result the hub would refuse: " + mismatch);
            return r.Content;
        }

        private static string Mismatch(JSONNode value, JSONNode schema, string at)
        {
            var types = schema["type"] as JSONArray;
            if (types != null)
            {
                // A type list: the value must fit one of them (object and string, for edit's tagCategory).
                string first = null;
                foreach (JSONNode t in types)
                {
                    var one = JSON.Parse(schema.ToString()) as JSONClass;
                    one["type"] = t.Value;
                    string why = Mismatch(value, one, at);
                    if (why == null) return null;
                    if (first == null) first = why;
                }
                return first;
            }
            string type = schema["type"].Value;
            if (string.IsNullOrEmpty(type)) return null;
            if (type == "object")
            {
                var obj = value as JSONClass;
                if (obj == null) return at + " is not an object";
                var props = schema["properties"] as JSONClass;
                JSONNode extra = schema["additionalProperties"];
                // A schema (even {}) or true admits extra keys; false or absent (strict here on purpose) does not.
                bool closed = extra == null || !(extra is JSONClass) && extra.Value != "true";
                if (!closed && !(extra is JSONClass)) extra = new JSONClass();
                if ((props == null || props.Count == 0) && closed) return null;
                foreach (KeyValuePair<string, JSONNode> kv in obj)
                {
                    JSONNode sub = props != null && props.HasKey(kv.Key) ? props[kv.Key] : closed ? null : extra;
                    if (sub == null) return at + "." + kv.Key + " is not in the output schema";
                    string inner = Mismatch(kv.Value, sub, at + "." + kv.Key);
                    if (inner != null) return inner;
                }
                return null;
            }
            if (type == "array")
            {
                var arr = value as JSONArray;
                if (arr == null) return at + " is not an array";
                foreach (JSONNode n in arr)
                {
                    string inner = Mismatch(n, schema["items"], at + "[]");
                    if (inner != null) return inner;
                }
                return null;
            }
            if (value is JSONClass || value is JSONArray) return at + " is a container where the schema has a scalar";
            if (type == "integer")
            {
                long l;
                return long.TryParse(value.Value, out l) ? null : at + " is '" + value.Value + "', not an integer";
            }
            if (type == "boolean")
                return value.Value == "true" || value.Value == "false" ? null : at + " is '" + value.Value + "', not a boolean";
            return null;
        }

        [Theory]
        [InlineData("read")]
        [InlineData("edit")]
        [InlineData("delete")]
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
            JSONNode read = JSON.Parse(VpbMcpTagTools.OutputSchemaOf("read"));
            JSONNode byCategory = read["properties"]["tags"]["items"]["properties"]["byCategory"];
            Assert.Equal("integer", byCategory["additionalProperties"]["type"].Value);
            JSONNode edit = JSON.Parse(VpbMcpTagTools.OutputSchemaOf("edit"));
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
        [InlineData("read", "{\"mode\":\"bogus\"}", "'mode' must be one of: list_tags, get_item_tags, find_items, list_tag_categories")]
        [InlineData("edit", "{\"mode\":\"delete_tag\",\"tag\":\"x\"}", "'mode' must be one of: add_tags, remove_tags")]
        [InlineData("delete", "{\"mode\":\"add_tags\"}", "'mode' must be one of: delete_tag, delete_tag_category, merge_tags")]
        [InlineData("read", "{}", "'mode' must be one of")]
        public void AnUnknownModeNamesTheModesTheToolHas(string tool, string json, string expected)
        {
            VamMcpTools.Result r = Call(tool, json);
            Assert.Equal("error", r.Status);
            Assert.Contains(expected, r.Message);
            Assert.StartsWith(tool, r.Message);
        }

        [Theory]
        [InlineData("read", "{\"mode\":\"get_item_tags\"}", "'item' is required")]
        [InlineData("read", "{\"mode\":\"list_tags\",\"item\":\"x\"}", "'item' is not an argument of this mode")]
        [InlineData("read", "{\"mode\":\"list_tag_categories\",\"limit\":5}", "'limit' is not an argument of this mode")]
        [InlineData("read", "{\"mode\":\"get_item_tags\",\"item\":\"x\",\"tags\":[\"a\"]}", "'tags' is not an argument of this mode")]
        [InlineData("read", "{\"mode\":\"find_items\"}", "'tags' is required")]
        [InlineData("read", "{\"mode\":\"find_items\",\"tags\":[]}", "'tags' must hold 1 to 8 names")]
        [InlineData("read", "{\"mode\":\"find_items\",\"tags\":[\"1\",\"2\",\"3\",\"4\",\"5\",\"6\",\"7\",\"8\",\"9\"]}", "'tags' must hold 1 to 8 names")]
        [InlineData("read", "{\"mode\":\"find_items\",\"tags\":[\"\"]}", "'tags' must hold only non-empty strings")]
        [InlineData("read", "{\"mode\":\"find_items\",\"tags\":[\"a\"],\"limit\":0}", "'limit' must be 1 to 100")]
        [InlineData("read", "{\"mode\":\"find_items\",\"tags\":[\"a\"],\"limit\":101}", "'limit' must be 1 to 100")]
        [InlineData("read", "{\"mode\":\"find_items\",\"tags\":[\"a\"],\"offset\":-1}", "'offset' must be 0 or more")]
        [InlineData("read", "{\"mode\":\"find_items\",\"tags\":[\"a\"],\"match\":\"some\"}", "'match' must be 'all' or 'any'")]
        [InlineData("edit", "{\"mode\":\"add_tags\",\"item\":\"x\",\"tags\":[\"a\"]}", "'category' is required")]
        [InlineData("edit", "{\"mode\":\"remove_tags\",\"item\":\"x\",\"category\":\"Scenes\"}", "'tags' is required")]
        [InlineData("edit", "{\"mode\":\"rename_tag\",\"tag\":\"a\"}", "'newName' is required")]
        [InlineData("edit", "{\"mode\":\"rename_tag\",\"tag\":\"\",\"newName\":\"b\"}", "'tag' must not be empty")]
        [InlineData("edit", "{\"mode\":\"rename_tag\",\"tag\":\"a\",\"newName\":\"b\",\"color\":\"#112233\"}", "'color' is not an argument of this mode")]
        [InlineData("edit", "{\"mode\":\"create_tag_category\"}", "'tagCategory' is required")]
        [InlineData("edit", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"A\",\"color\":\"mcpred\"}", "'color' must be #RRGGBB")]
        [InlineData("edit", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"A\",\"color\":\"#12345\"}", "'color' must be #RRGGBB")]
        [InlineData("edit", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"A\",\"color\":\"#12345G\"}", "'color' must be #RRGGBB")]
        [InlineData("edit", "{\"mode\":\"rename_tag_category\",\"tagCategory\":\"A\"}", "'newName' is required")]
        [InlineData("edit", "{\"mode\":\"set_tag_category_color\",\"tagCategory\":\"A\"}", "'color' is required")]
        [InlineData("edit", "{\"mode\":\"set_tag_category\",\"tags\":[\"a\"]}", "'tagCategory' is required")]
        [InlineData("edit", "{\"mode\":\"clear_tag_category\",\"tags\":[\"a\"],\"tagCategory\":\"A\"}", "'tagCategory' is not an argument of this mode")]
        [InlineData("delete", "{\"mode\":\"delete_tag\"}", "'tag' is required")]
        [InlineData("delete", "{\"mode\":\"delete_tag_category\"}", "'tagCategory' is required")]
        [InlineData("delete", "{\"mode\":\"merge_tags\",\"tags\":[\"a\"]}", "'into' is required")]
        [InlineData("delete", "{\"mode\":\"merge_tags\",\"into\":\"b\"}", "'tags' is required")]
        [InlineData("delete", "{\"mode\":\"delete_tag\",\"tag\":\"a\",\"into\":\"b\"}", "'into' is not an argument of this mode")]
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
            VamMcpTools.Result r = Call("edit", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"" + new string('a', 65) + "\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("'tagCategory' must be 1 to 64 characters", r.Message);
        }

        [Fact]
        public void AnItemThatIsNotAPackageAddressIsRefusedWithTheReason()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            {
                VamMcpTools.Result loose = Call("read", "{\"mode\":\"get_item_tags\",\"item\":\"C:/Games/x.json\"}");
                Assert.Equal("error", loose.Status);
                Assert.Contains("package uid", loose.Message);

                VamMcpTools.Result latest = Call("read", "{\"mode\":\"get_item_tags\",\"item\":\"Creator.Pack.latest:/a.json\"}");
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
                VamMcpTools.Result r = Call("edit", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"scenes\",\"tags\":[\"mcpred\"]}");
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
                VamMcpTools.Result r = Call("edit", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"All\",\"tags\":[\"mcpred\"]}");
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
                int baseline = Ok("read", "{\"mode\":\"list_tags\"}")["totalAssignments"].AsInt;
                JSONNode added = Ok("edit", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"McpRed\",\"McpBlue\"]}");
                Assert.Equal(new List<string> { "mcpblue", "mcpred" }, Names(added["added"]));
                Assert.Equal(0, added["notApplied"].AsArray.Count);

                JSONNode item = Ok("read", "{\"mode\":\"get_item_tags\",\"item\":\"" + Item + "\"}");
                Assert.Equal(1, item["tagged"].AsArray.Count);
                Assert.Equal("Scenes", item["tagged"][0]["category"].Value);
                Assert.Equal(new List<string> { "mcpblue", "mcpred" }, Names(item["tagged"][0]["tags"]));

                JSONNode found = Ok("read", "{\"mode\":\"find_items\",\"tags\":[\"mcpred\"]}");
                Assert.Equal(1, found["total"].AsInt);
                Assert.Equal(Item, found["items"][0]["item"].Value);

                JSONNode none = Ok("read", "{\"mode\":\"find_items\",\"tags\":[\"mcpred\",\"mcpgreen\"],\"match\":\"all\"}");
                Assert.Equal(0, none["total"].AsInt);

                JSONNode either = Ok("read", "{\"mode\":\"find_items\",\"tags\":[\"mcpred\",\"mcpgreen\"],\"match\":\"any\"}");
                Assert.Equal(1, either["total"].AsInt);

                JSONNode listed = Ok("read", "{\"mode\":\"list_tags\"}");
                Assert.Equal(1, TagNamed(listed, "mcpred")["items"].AsInt);
                Assert.Equal(1, TagNamed(listed, "mcpred")["byCategory"]["Scenes"].AsInt);
                Assert.Equal(baseline + 2, listed["totalAssignments"].AsInt);

                JSONNode removed = Ok("edit", "{\"mode\":\"remove_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpred\"]}");
                Assert.Equal(new List<string> { "mcpred" }, Names(removed["removed"]));

                JSONNode after = Ok("read", "{\"mode\":\"get_item_tags\",\"item\":\"" + Item + "\"}");
                Assert.Equal(new List<string> { "mcpblue" }, Names(after["tagged"][0]["tags"]));
            }
        }

        [Fact]
        public void RemovingATagTheItemNeverHadIsReportedNotSilentlyIgnored()
        {
            using (new TempInstall("mcptags"))
            using (new CategorySource("Scenes"))
            {
                Ok("edit", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpred\"]}");
                JSONNode r = Ok("edit", "{\"mode\":\"remove_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpgreen\"]}");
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
                int baseline = Ok("read", "{\"mode\":\"list_tags\"}")["totalAssignments"].AsInt;
                Ok("edit", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpred\",\"mcpred dress\"]}");

                JSONNode made = Ok("edit", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"McpColours\",\"color\":\"#CC3333\"}");
                Assert.True(made["created"].AsBool, "A new tag category was not reported as created.");
                Assert.Equal("#CC3333", made["tagCategory"]["color"].Value);

                JSONNode again = Ok("edit", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"McpColours\"}");
                Assert.False(again["created"].AsBool, "Creating a category that exists made a second one.");

                VamMcpTools.Result near = Call("edit", "{\"mode\":\"create_tag_category\",\"tagCategory\":\"mcpcolours\"}");
                Assert.Equal("error", near.Status);
                Assert.Contains("already exists", near.Message);

                JSONNode set = Ok("edit", "{\"mode\":\"set_tag_category\",\"tags\":[\"mcpred\",\"mcpred dress\"],\"tagCategory\":\"McpColours\"}");
                Assert.True(set["complete"].AsBool, "Tags were not in their category after set_tag_category.");

                JSONNode cats = Ok("read", "{\"mode\":\"list_tag_categories\"}");
                Assert.Equal(new List<string> { "mcpred", "mcpred dress" }, Names(CategoryNamed(cats, "McpColours")["tags"]));

                JSONNode colour = Ok("edit", "{\"mode\":\"set_tag_category_color\",\"tagCategory\":\"McpColours\",\"color\":\"#3366CC\"}");
                Assert.Equal("#3366CC", colour["after"].Value);

                JSONNode renamedCat = Ok("edit", "{\"mode\":\"rename_tag_category\",\"tagCategory\":\"McpColours\",\"newName\":\"McpHues\"}");
                Assert.Equal("McpHues", renamedCat["after"].Value);

                JSONNode renamedTag = Ok("edit", "{\"mode\":\"rename_tag\",\"tag\":\"mcpred\",\"newName\":\"mcpcrimson\"}");
                Assert.True(renamedTag["complete"].AsBool, "Renaming a tag lost its child tag or its category.");
                Assert.Equal(2, renamedTag["renamed"].AsArray.Count);

                JSONNode afterRename = Ok("read", "{\"mode\":\"list_tag_categories\"}");
                Assert.Equal(new List<string> { "mcpcrimson", "mcpcrimson dress" }, Names(CategoryNamed(afterRename, "McpHues")["tags"]));

                JSONNode cleared = Ok("edit", "{\"mode\":\"clear_tag_category\",\"tags\":[\"mcpcrimson dress\"]}");
                Assert.True(cleared["complete"].AsBool, "A cleared tag still had a category.");

                JSONNode merged = Ok("delete", "{\"mode\":\"merge_tags\",\"tags\":[\"mcpcrimson dress\"],\"into\":\"mcpcrimson\"}");
                Assert.True(merged["complete"].AsBool, "Merging tags left the source tag or lost its item.");

                JSONNode deletedCat = Ok("delete", "{\"mode\":\"delete_tag_category\",\"tagCategory\":\"McpHues\"}");
                Assert.True(deletedCat["complete"].AsBool, "A deleted category still held tags.");
                Assert.Equal(new List<string> { "mcpcrimson" }, Names(deletedCat["tagsCleared"]));

                JSONNode deletedTag = Ok("delete", "{\"mode\":\"delete_tag\",\"tag\":\"mcpcrimson\"}");
                Assert.True(deletedTag["complete"].AsBool, "A deleted tag still had item links.");
                Assert.Equal(1, deletedTag["itemsTotal"].AsInt);

                JSONNode empty = Ok("read", "{\"mode\":\"list_tags\"}");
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
                Ok("edit", "{\"mode\":\"add_tags\",\"item\":\"" + Item + "\",\"category\":\"Scenes\",\"tags\":[\"mcpred\",\"mcpcrimson\"]}");
                VamMcpTools.Result r = Call("edit", "{\"mode\":\"rename_tag\",\"tag\":\"mcpred\",\"newName\":\"mcpcrimson\"}");
                Assert.Equal("error", r.Status);
                Assert.Contains("MERGE", r.Message);
                Assert.Contains("delete tool", r.Message);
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
