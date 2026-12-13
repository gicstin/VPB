using System;
using System.IO;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// Saved filters (wave 2 part 4): organise_content save_filter / rename_filter / pin_filter /
    /// unpin_filter and delete_tags delete_filter edit VPB's own filter list (QuickFilterSettings),
    /// with the same arguments find_content search and list_saved_filters use.
    /// </summary>
    [Collection(VamCollection.Name)]
    public class McpSavedFilterTests : IDisposable
    {
        private readonly TempInstall _install = new TempInstall("filters");
        private readonly QuickFilterSettings _store;
        private int _refreshes;

        public McpSavedFilterTests(VamFixture vam)
        {
            _store = new QuickFilterSettings();
            _store.Filters.Clear();
            VpbMcpSavedFilters.Store = () => _store;
            VpbMcpSavedFilters.RefreshPanels = () => _refreshes++;
            VpbMcpSavedFilters.CategoryPathOf = title => title == "Hair" ? "Custom/Hair" : title == "Scenes" ? "Saves/scene" : null;
        }

        public void Dispose()
        {
            VpbMcpSavedFilters.ResetSeams();
            _install.Dispose();
        }

        private const string Full = "{\"category\":\"Hair\",\"query\":\"blonde\",\"creator\":\"Someone\",\"tags\":[\"Fav\"],"
            + "\"excludeTags\":[\"bad\"],\"hidden\":\"include\",\"loaded\":\"unloaded\",\"newestOnly\":false,\"used\":\"never\",\"by\":\"rating\"}";

        private JSONNode Save(string name, string search)
        {
            return Ok(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"save_filter\",\"filter\":\"" + name + "\",\"search\":" + search + "}");
        }

        private QuickFilterEntry Named(string name)
        {
            return _store.Filters.Find(f => f.Name == name);
        }

        [Fact]
        public void Save_filter_stores_the_search_as_a_vpb_filter()
        {
            Save("Blondes", Full);
            QuickFilterEntry f = Named("Blondes");
            Assert.NotNull(f);
            Assert.Equal("Hair", f.CategoryTitle);
            Assert.Equal("Custom/Hair", f.CategoryPath);
            Assert.Equal("blonde", f.SearchText);
            Assert.Equal("Someone", f.Creator);
            Assert.Equal(new[] { "fav" }, f.UserTags);
            Assert.Equal(new[] { "bad" }, f.ExcludedUserTags);
            Assert.Equal(1, f.BrowseHiddenMode);
            Assert.Equal(2, f.BrowseLoadedMode);
            Assert.Equal(0, f.BrowseOldVersionsMode);
            Assert.Equal(2, f.BrowseUnusedMode);
            Assert.Equal(SortType.Rating, f.SortState.Type);
            Assert.Equal(SortDirection.Descending, f.SortState.Direction);
        }

        [Fact]
        public void A_saved_filter_lists_back_as_the_search_it_was_saved_from()
        {
            JSONNode r = Save("Blondes", Full);
            JSONNode listed = VpbMcpContentSearch.FilterToSearchArgs(Named("Blondes"));
            Assert.Empty((JSONArray)listed["unmapped"]);
            Assert.True(SameKeys(JSONNode.Parse(Full.Replace("\"Fav\"", "\"fav\"")), listed["search"]), listed["search"].ToString());
            Assert.Equal(listed["search"].ToString(), r["search"].ToString());
        }

        private static bool SameKeys(JSONNode a, JSONNode b)
        {
            var ac = (JSONClass)a;
            var bc = (JSONClass)b;
            if (ac.Count != bc.Count) return false;
            foreach (System.Collections.Generic.KeyValuePair<string, JSONNode> kv in ac)
            {
                JSONNode other = bc[kv.Key];
                bool same = kv.Value is JSONArray ? other.ToString() == kv.Value.ToString() : other.Value == kv.Value.Value;
                if (!same) return false;
            }
            return true;
        }

        [Fact]
        public void Every_change_is_saved_to_vpbs_filter_file()
        {
            Save("Blondes", "{\"category\":\"Hair\"}");
            string file = Path.Combine(_install.Root, "Cache", "VPB", "quick_filters.json");
            Assert.Contains("Blondes", File.ReadAllText(file));
        }

        [Fact]
        public void Save_filter_refuses_an_existing_name()
        {
            Save("Blondes", "{\"category\":\"Hair\"}");
            VamMcpTools.Result r = Call(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"save_filter\",\"filter\":\"Blondes\",\"search\":{\"category\":\"Scenes\"}}");
            Assert.Equal("error", r.Status);
            Assert.Contains("already", r.Message);
            Assert.Single(_store.Filters);
        }

        [Theory]
        [InlineData("{\"category\":\"Hair\",\"match\":\"any\"}", "match")]
        [InlineData("{\"category\":\"Hair\",\"minRating\":3}", "minRating")]
        [InlineData("{\"category\":\"Hair\",\"by\":\"lastUsed\"}", "lastUsed")]
        [InlineData("{\"category\":\"Hair\",\"used\":\"used\"}", "used")]
        [InlineData("{\"category\":\"Hair\",\"offset\":5}", "offset")]
        [InlineData("{\"category\":\"Hair\",\"hidden\":\"sometimes\"}", "hidden")]
        [InlineData("{\"category\":\"Nowhere\"}", "Nowhere")]
        [InlineData("{\"query\":\"x\"}", "category")]
        [InlineData("{}", "category")]
        public void Save_filter_refuses_what_a_vpb_filter_cannot_hold(string search, string named)
        {
            VamMcpTools.Result r = Call(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"save_filter\",\"filter\":\"F\",\"search\":" + search + "}");
            Assert.Equal("error", r.Status);
            Assert.Contains(named, r.Message);
            Assert.Empty(_store.Filters);
        }

        [Fact]
        public void A_tags_only_filter_is_saved_without_a_tab()
        {
            Save("Tagged", "{\"tags\":[\"fav\"]}");
            Assert.Null(Named("Tagged").CategoryTitle);
        }

        [Fact]
        public void Rename_filter_renames_and_refuses_an_existing_name()
        {
            Save("A", "{\"category\":\"Hair\"}");
            Save("B", "{\"category\":\"Hair\"}");
            JSONNode r = Ok(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"rename_filter\",\"filter\":\"A\",\"newName\":\"C\"}");
            Assert.Equal("A", r["before"].Value);
            Assert.Equal("C", r["after"].Value);
            Assert.NotNull(Named("C"));
            Assert.Equal("error", Call(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"rename_filter\",\"filter\":\"C\",\"newName\":\"B\"}").Status);
            Assert.Equal("error", Call(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"rename_filter\",\"filter\":\"Gone\",\"newName\":\"D\"}").Status);
        }

        [Fact]
        public void Pin_and_unpin_set_vpbs_pinned_flag()
        {
            Save("A", "{\"category\":\"Hair\"}");
            JSONNode r = Ok(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"pin_filter\",\"filter\":\"A\"}");
            Assert.True(Named("A").Pinned);
            Assert.False(r["previous"].AsBool);
            Assert.True(r["now"].AsBool);
            Ok(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"unpin_filter\",\"filter\":\"A\"}");
            Assert.False(Named("A").Pinned);
        }

        [Fact]
        public void Delete_filter_removes_it_and_returns_what_rebuilds_it()
        {
            Save("Blondes", Full);
            string before = VpbMcpContentSearch.FilterToSearchArgs(Named("Blondes"))["search"].ToString();
            JSONNode r = Ok(VpbMcpTagTools.DeleteTool, "{\"mode\":\"delete_filter\",\"filter\":\"Blondes\"}");
            Assert.Null(Named("Blondes"));
            Assert.Equal("Blondes", r["filter"].Value);
            Assert.True(r["gone"].AsBool);
            Save("Blondes", r["search"].ToString());
            Assert.Equal(before, VpbMcpContentSearch.FilterToSearchArgs(Named("Blondes"))["search"].ToString());
        }

        [Fact]
        public void Each_change_refreshes_vpbs_open_filter_panels_once()
        {
            // Review W2 minor 13: VPB's own UI calls Refresh after every AddFilter, rename, pin and remove;
            // without it an open filter panel shows the old list.
            Save("A", "{\"category\":\"Hair\"}");
            Assert.Equal(1, _refreshes);
            Ok(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"rename_filter\",\"filter\":\"A\",\"newName\":\"B\"}");
            Assert.Equal(2, _refreshes);
            Ok(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"pin_filter\",\"filter\":\"B\"}");
            Assert.Equal(3, _refreshes);
            Ok(VpbMcpTagTools.DeleteTool, "{\"mode\":\"delete_filter\",\"filter\":\"B\"}");
            Assert.Equal(4, _refreshes);
            Assert.Equal("error", VpbMcpTagTools.Run(VpbMcpTagTools.DeleteTool,
                new VamMcpToolkit.VamMcpTools.Args((JSONClass)JSON.Parse("{\"mode\":\"delete_filter\",\"filter\":\"B\"}"))).Status);
            Assert.Equal(4, _refreshes);
        }

        [Fact]
        public void Delete_filter_refuses_a_missing_filter()
        {
            Assert.Equal("error", Call(VpbMcpTagTools.DeleteTool, "{\"mode\":\"delete_filter\",\"filter\":\"Gone\"}").Status);
        }

        private static VamMcpTools.Result Call(string tool, string json)
        {
            return VpbMcpTagTools.Run(tool, new VamMcpTools.Args((JSONClass)JSON.Parse(json)));
        }

        private static JSONNode Ok(string tool, string json)
        {
            return McpResultCheck.Ok((t, j) => Call(t, j), VpbMcpTagTools.OutputSchemaOf, tool, json);
        }
    }
}
