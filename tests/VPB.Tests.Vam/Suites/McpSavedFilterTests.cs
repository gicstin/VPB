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
        private readonly Func<bool> _requireAll = VpbMcpContentSearch.UserTagsRequireAll;
        private int _refreshes;

        public McpSavedFilterTests(VamFixture vam)
        {
            VpbMcpContentSearch.UserTagsRequireAll = () => false;
            _store = new QuickFilterSettings();
            _store.Filters.Clear();
            VpbMcpSavedFilters.Store = () => _store;
            VpbMcpSavedFilters.RefreshPanels = () => _refreshes++;
            VpbMcpSavedFilters.CategoryPathOf = title => title == "Hair" ? "Custom/Hair" : title == "Scenes" ? "Saves/scene" : null;
        }

        public void Dispose()
        {
            VpbMcpContentSearch.UserTagsRequireAll = _requireAll;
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
            JSONNode unmapped = listed["unmapped"];
            McpResultCheck.NoItems(unmapped);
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
        [InlineData("{\"category\":\"Hair\",\"match\":\"some\"}", "match")]
        [InlineData("{\"category\":\"Hair\",\"minRating\":3}", "minRating")]
        [InlineData("{\"category\":\"Hair\",\"by\":\"lastUsed\"}", "lastUsed")]
        [InlineData("{\"category\":\"Hair\",\"used\":\"used\"}", "used")]
        [InlineData("{\"category\":\"Hair\",\"offset\":5}", "offset")]
        [InlineData("{\"category\":\"Hair\",\"hidden\":\"sometimes\"}", "hidden")]
        [InlineData("{\"category\":\"Nowhere\"}", "Nowhere")]
        [InlineData("{\"query\":\"x\"}", "category")]
        [InlineData("{}", "category")]
        // Review B M-5: the nested search bypassed the tool's own checks, so these saved with no tags.
        [InlineData("{\"category\":\"Hair\",\"tags\":\"red\"}", "'tags'")]
        [InlineData("{\"category\":\"Hair\",\"tags\":[{}]}", "'tags'")]
        [InlineData("{\"category\":\"Hair\",\"excludeTags\":[\"\"]}", "'excludeTags'")]
        [InlineData("{\"category\":\"Hair\",\"tags\":[\"1\",\"2\",\"3\",\"4\",\"5\",\"6\",\"7\",\"8\",\"9\"]}", "'tags'")]
        public void Save_filter_refuses_what_a_vpb_filter_cannot_hold(string search, string named)
        {
            VamMcpTools.Result r = Call(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"save_filter\",\"filter\":\"F\",\"search\":" + search + "}");
            Assert.Equal("error", r.Status);
            Assert.Contains(named, r.Message);
            Assert.Empty(_store.Filters);
        }

        // Review B I-1: a VPB filter holds no AND/OR; its grid combines a filter's tags by one global setting.
        [Theory]
        [InlineData(false, "any", true)]
        [InlineData(false, "all", false)]
        [InlineData(true, "all", true)]
        [InlineData(true, "any", false)]
        public void Save_filter_takes_match_only_as_vpbs_global_tag_setting(bool isolate, string match, bool accepted)
        {
            VpbMcpContentSearch.UserTagsRequireAll = () => isolate;
            VamMcpTools.Result r = Call(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"save_filter\",\"filter\":\"F\",\"search\":"
                + "{\"category\":\"Hair\",\"tags\":[\"a\",\"b\"],\"match\":\"" + match + "\"}}");
            Assert.Equal(accepted ? "ok" : "error", r.Status);
            if (accepted)
                Assert.Equal(match, VpbMcpContentSearch.FilterToSearchArgs(Named("F"))["search"]["match"].Value);
            else
            {
                Assert.Contains("global", r.Message);
                Assert.Empty(_store.Filters);
            }
        }

        // Final review N1: find_content's search reads an omitted match as 'all'; so does save_filter.
        [Theory]
        [InlineData(true, true)]
        [InlineData(false, false)]
        public void A_two_tag_search_with_no_match_saves_only_when_vpb_combines_by_all(bool isolate, bool accepted)
        {
            VpbMcpContentSearch.UserTagsRequireAll = () => isolate;
            VamMcpTools.Result r = Call(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"save_filter\",\"filter\":\"F\",\"search\":"
                + "{\"category\":\"Hair\",\"tags\":[\"a\",\"b\"]}}");
            Assert.Equal(accepted ? "ok" : "error", r.Status);
            if (!accepted)
            {
                Assert.Contains("'all' (find_content's default)", r.Message);
                Assert.Contains("match 'any'", r.Message);
                Assert.Empty(_store.Filters);
            }
        }

        [Fact]
        public void Match_with_one_tag_is_moot_and_saves()
        {
            Save("F", "{\"category\":\"Hair\",\"tags\":[\"a\"],\"match\":\"all\"}");
            Assert.NotNull(Named("F"));
        }

        [Fact]
        public void A_two_tag_filter_lists_back_and_saves_again_unchanged()
        {
            Save("F", "{\"category\":\"Hair\",\"tags\":[\"a\",\"b\"],\"match\":\"any\"}");
            JSONNode listed = VpbMcpContentSearch.FilterToSearchArgs(Named("F"))["search"];
            Assert.Equal("any", listed["match"].Value);
            Save("G", listed.ToString());
            Assert.Equal(listed.ToString(), VpbMcpContentSearch.FilterToSearchArgs(Named("G"))["search"].ToString());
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

        private JSONNode Merge(string args)
        {
            return Ok(VpbMcpTagTools.OrganiseTool, "{\"mode\":\"merge_filters\"," + args + "}");
        }

        private static VamMcpTools.Result MergeCall(string args)
        {
            return VpbMcpTagTools.Run(VpbMcpTagTools.OrganiseTool,
                new VamMcpTools.Args((JSONClass)JSON.Parse("{\"mode\":\"merge_filters\"," + args + "}")));
        }

        private QuickFilterEntry Stored(string name)
        {
            foreach (QuickFilterEntry f in _store.Filters) if (f.Name == name) return f;
            return null;
        }

        [Fact]
        public void Merge_filters_makes_one_vpb_merged_filter_from_saved_ones_and_keeps_them()
        {
            Save("Blonde hair", "{\"category\":\"Hair\",\"query\":\"blonde\"}");
            Save("Top scenes", "{\"category\":\"Scenes\",\"by\":\"rating\"}");
            JSONNode r = Merge("\"filters\":[\"Blonde hair\",\"Top scenes\"],\"filter\":\"Mix\"");
            Assert.Equal("Mix", r["filter"].Value);
            Assert.Equal(2, r["parts"].Count);
            QuickFilterEntry m = Stored("Mix");
            Assert.True(m.IsMerged);
            Assert.Equal(2, m.MergeMembers.Count);
            Assert.Equal("Custom/Hair", m.CategoryPath);   // seeded from the first member, as VPB's panel does
            Assert.NotNull(Stored("Blonde hair"));
            Assert.NotNull(Stored("Top scenes"));
            Assert.Equal(3, _store.Filters.Count);
        }

        [Fact]
        public void Deleting_a_merged_filter_says_merge_filters_rebuilds_it()
        {
            Save("A", "{\"category\":\"Hair\"}");
            Save("B", "{\"category\":\"Scenes\"}");
            Merge("\"filters\":[\"A\",\"B\"]");
            JSONNode r = Ok(VpbMcpTagTools.DeleteTool, "{\"mode\":\"delete_filter\",\"filter\":\"A + B\"}");
            Assert.Contains("merge_filters", r["unmapped"][0].Value);
            // Review B M-8: the merged entry's own tab is its first member's; as a 'search' it would
            // rebuild a plain one-tab filter.
            Assert.False(((JSONClass)r).HasKey("search"), "a merged filter is its parts, not one search");
            Assert.Equal(2, r["parts"].Count);
        }

        [Fact]
        public void Merge_filters_names_the_merge_as_vpbs_panel_does()
        {
            Save("A", "{\"category\":\"Hair\"}");
            Save("B", "{\"category\":\"Scenes\"}");
            Assert.Equal("A + B", Merge("\"filters\":[\"A\",\"B\"]")["filter"].Value);
            Assert.True(Stored("A + B").IsMerged);
        }

        [Fact]
        public void Merge_filters_flattens_a_merged_source_up_to_vpbs_six()
        {
            for (int i = 1; i <= 6; i++) Save("F" + i, "{\"category\":\"Hair\"}");
            Merge("\"filters\":[\"F1\",\"F2\",\"F3\"],\"filter\":\"Three\"");
            Merge("\"filters\":[\"Three\",\"F4\",\"F5\",\"F6\"],\"filter\":\"All\"");
            Assert.Equal(6, Stored("All").MergeMembers.Count);
            foreach (QuickFilterEntry leaf in Stored("All").MergeMembers) Assert.False(leaf.IsMerged);
        }

        // Review B I-5: VPB's panel refuses the selection past its member limit ("Merge limit is 6
        // filters"); the merge must not save a filter named after members it left out.
        [Fact]
        public void Merge_filters_refuses_more_than_vpbs_six_members_and_saves_nothing()
        {
            for (int i = 1; i <= 7; i++) Save("F" + i, "{\"category\":\"Hair\"}");
            Merge("\"filters\":[\"F1\",\"F2\",\"F3\"],\"filter\":\"Three\"");
            int before = _store.Filters.Count;
            VamMcpTools.Result r = MergeCall("\"filters\":[\"Three\",\"F4\",\"F5\",\"F6\",\"F7\"]");
            Assert.Equal("error", r.Status);
            Assert.Contains("7", r.Message);
            Assert.Contains("6", r.Message);
            Assert.Contains("Three", r.Message);
            Assert.Equal(before, _store.Filters.Count);
            Assert.Null(Stored("Three + F4 + F5 + F6 + F7"));
        }

        [Fact]
        public void Merge_filters_refuses_fewer_than_two_a_missing_one_or_a_taken_name()
        {
            Save("A", "{\"category\":\"Hair\"}");
            Save("B", "{\"category\":\"Scenes\"}");
            Assert.Equal("error", MergeCall("\"filters\":[\"A\"]").Status);
            Assert.Equal("error", MergeCall("\"filters\":[\"A\",\"A\"]").Status);
            VamMcpTools.Result missing = MergeCall("\"filters\":[\"A\",\"Nope\"]");
            Assert.Equal("error", missing.Status);
            Assert.Contains("Nope", missing.Message);
            Assert.Equal("error", MergeCall("\"filters\":[\"A\",\"B\"],\"filter\":\"A\"").Status);
            Assert.Equal(2, _store.Filters.Count);
            Assert.Equal(2, _refreshes);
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

        // Review B M-1: QuickFilterSettings.Save swallows a failed database write, so VPB's panel (its
        // in-memory list) and its database can differ; list_saved_filters must show what the panel shows.
        [Fact]
        public void List_saved_filters_shows_vpbs_own_list()
        {
            var f = new QuickFilterEntry();
            f.Name = "Unsaved";
            f.CategoryTitle = "Hair";
            _store.Filters.Add(f); // in VPB's list, not in its database
            JSONNode r = Ok(VpbMcpTagTools.FindTool, "{\"mode\":\"list_saved_filters\"}");
            Assert.Equal(1, r["filters"].Count);
            Assert.Equal("Unsaved", r["filters"][0]["name"].Value);
        }

        // Review B M-1: each change reads back what VPB would load at its next start.
        [Theory]
        [InlineData("{\"mode\":\"save_filter\",\"filter\":\"N\",\"search\":{\"category\":\"Hair\"}}")]
        [InlineData("{\"mode\":\"rename_filter\",\"filter\":\"A\",\"newName\":\"N\"}")]
        [InlineData("{\"mode\":\"pin_filter\",\"filter\":\"A\"}")]
        [InlineData("{\"mode\":\"merge_filters\",\"filters\":[\"A\",\"B\"]}")]
        public void A_change_vpbs_saved_copy_lacks_is_an_error(string json)
        {
            Save("A", "{\"category\":\"Hair\"}");
            Save("B", "{\"category\":\"Scenes\"}");
            VpbMcpSavedFilters.Persisted = () => new System.Collections.Generic.List<QuickFilterEntry>();
            VamMcpTools.Result r = Call(VpbMcpTagTools.OrganiseTool, json);
            Assert.Equal("error", r.Status);
            Assert.Contains("restart", r.Message);
        }

        [Fact]
        public void A_delete_vpbs_saved_copy_still_holds_is_an_error()
        {
            Save("A", "{\"category\":\"Hair\"}");
            var kept = new QuickFilterEntry();
            kept.Name = "A";
            VpbMcpSavedFilters.Persisted = () => new System.Collections.Generic.List<QuickFilterEntry> { kept };
            VamMcpTools.Result r = Call(VpbMcpTagTools.DeleteTool, "{\"mode\":\"delete_filter\",\"filter\":\"A\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("restart", r.Message);
        }

        [Fact]
        public void The_saved_copy_seam_reads_what_vpb_loads_at_start()
        {
            Save("A", "{\"category\":\"Hair\"}");
            Assert.Contains(VpbMcpSavedFilters.Persisted(), f => f.Name == "A");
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
