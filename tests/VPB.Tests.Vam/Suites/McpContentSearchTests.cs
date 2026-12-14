using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class McpContentSearchTests
    {
        public McpContentSearchTests(VamFixture vam) { }

        // Swaps the live row source for a fixed list (or a refusal) for one test.
        private sealed class FakeRows : IDisposable
        {
            private readonly Func<ContentQuery, ContentSourceResult> _previous;
            public ContentQuery Seen;

            public FakeRows(List<ContentRow> rows) : this(rows, null) { }

            public FakeRows(List<ContentRow> rows, string rejectReason)
            {
                _previous = VpbMcpContentSources.Rows;
                VpbMcpContentSources.Rows = delegate(ContentQuery q)
                {
                    Seen = q;
                    var r = new ContentSourceResult();
                    r.Ok = rejectReason == null;
                    r.RejectReason = rejectReason;
                    r.Rows = rows ?? new List<ContentRow>();
                    return r;
                };
            }

            public void Dispose() { VpbMcpContentSources.Rows = _previous; }
        }

        // Final review (pre-existing, same class as B M-2): VaM resolves a package entry case-insensitively, so
        // the item row (its ratings join and hide lookup) uses VPB's own spelling, not the caller's.
        [Fact]
        public void An_item_looked_up_in_another_case_carries_vpbs_own_address()
        {
            const string pkg = "Creator.Pack.1", path = "Saves/scene/Canon.json";
            Func<string, VarFileEntry> previous = VpbMcpContentSources.ItemEntry;
            VpbMcpContentSources.ItemEntry = r => string.Equals(r.Replace("://", ":/"), pkg + ":/" + path,
                StringComparison.OrdinalIgnoreCase) ? new VarFileEntry(pkg, path, DateTime.UtcNow, 1, "", "", 0) : null;
            try
            {
                ContentRow row = VpbMcpContentSources.LiveItem("creator.pack.1:/saves/scene/canon.json");
                Assert.NotNull(row);
                Assert.Equal(pkg + ":/" + path, row.Ref);
                Assert.Equal("Canon.json", row.Name);
                Assert.Equal("Creator", row.Creator);
            }
            finally { VpbMcpContentSources.ItemEntry = previous; }
        }

        private static ContentRow Row(string reference, int rating = 0, bool hidden = false, int uses = 0,
            long lastUsed = 0, long date = 0, bool loaded = true, params string[] tags)
        {
            var r = new ContentRow();
            r.Ref = reference;
            r.Category = "Scenes";
            r.Creator = reference.Substring(0, reference.IndexOf('.'));
            r.Name = reference.Substring(reference.LastIndexOf('/') + 1);
            r.Rating = rating;
            r.Hidden = hidden;
            r.UseCount = uses;
            r.LastUsedTicks = lastUsed;
            r.DateTicks = date;
            r.Loaded = loaded;
            r.Tags = new List<string>(tags);
            return r;
        }

        private static List<ContentRow> Six()
        {
            DateTime t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return new List<ContentRow>
            {
                Row("Alice.A.1:/Saves/scene/a.json", 5, false, 3, t.AddDays(1).ToBinary(), 10, true, "red"),
                Row("Alice.B.1:/Saves/scene/b.json", 2, false, 0, 0, 20, false, "red", "blue"),
                Row("Bob.C.1:/Saves/scene/c.json", 4, true, 1, t.AddDays(2).ToBinary(), 30, true),
                Row("Bob.D.1:/Saves/scene/d.json", 0, false, 7, t.AddDays(3).ToBinary(), 40, true, "blue"),
                Row("Carol.E.1:/Saves/scene/e.json", 3, false, 0, 0, 50, true),
                Row("Carol.F.1:/Saves/scene/f.json", 1, true, 0, 0, 60, false, "red"),
            };
        }

        private static VamMcpTools.Result Call(string tool, string json)
        {
            var args = JSON.Parse(json) as JSONClass;
            Assert.NotNull(args);
            return VpbMcpTagTools.Run(tool, new VamMcpTools.Args(args));
        }

        private static JSONNode Search(string extra)
        {
            string json = "{\"mode\":\"search\",\"category\":\"Scenes\"" + (extra.Length > 0 ? "," + extra : "") + "}";
            return McpResultCheck.Ok(Call, VpbMcpTagTools.OutputSchemaOf, "find_content", json);
        }

        private static List<string> Refs(JSONNode result)
        {
            var list = new List<string>();
            foreach (JSONNode n in result["items"].AsArray) list.Add(n["ref"].Value);
            return list;
        }

        private static List<string> Letters(JSONNode result)
        {
            var list = new List<string>();
            foreach (string r in Refs(result)) list.Add(r.Substring(r.LastIndexOf('/') + 1, 1));
            return list;
        }

        // Records which rows the Hub overlay was read for, and gives each a hubType.
        private sealed class CountingOverlay : IDisposable
        {
            private readonly Action<ContentRow> _previous;
            public readonly List<string> Asked = new List<string>();

            public CountingOverlay()
            {
                _previous = VpbMcpContentSources.HubOverlay;
                VpbMcpContentSources.HubOverlay = delegate(ContentRow r)
                {
                    Asked.Add(r.Ref);
                    if (r.DataPack == null) r.DataPack = new JSONClass();
                    r.DataPack["hubType"] = "Looks";
                };
            }

            public void Dispose() { VpbMcpContentSources.HubOverlay = _previous; }
        }

        private static List<ContentRow> Forty()
        {
            var rows = new List<ContentRow>();
            for (int i = 0; i < 40; i++) rows.Add(Row("Pkg.P" + i + ".1:/Saves/scene/s.json", 0, false, i, i + 1, i + 1));
            return rows;
        }

        // The overlay costs a SQLite connection per package: reading it for every candidate row froze
        // VaM for ~5 s on a large library. Only the rows a call returns may pay for it.
        [Fact]
        public void Search_reads_the_hub_overlay_only_for_the_rows_it_returns()
        {
            using (new FakeRows(Forty()))
            using (var overlay = new CountingOverlay())
            {
                JSONNode res = Search("\"limit\":5");
                Assert.Equal(Refs(res), overlay.Asked);
                Assert.Equal(5, overlay.Asked.Count);
                foreach (JSONNode n in res["items"].AsArray) Assert.Equal("Looks", n["hub"]["hubType"].Value);
            }
        }

        [Fact]
        public void History_reads_the_hub_overlay_only_for_the_rows_it_returns()
        {
            Func<GalleryHistoryFilterMode, ContentSourceResult> previous = VpbMcpContentSources.History;
            VpbMcpContentSources.History = delegate(GalleryHistoryFilterMode m)
            {
                var r = new ContentSourceResult();
                r.Ok = true;
                r.Rows = Forty();
                return r;
            };
            try
            {
                using (var overlay = new CountingOverlay())
                {
                    JSONNode res = McpResultCheck.Ok(Call, VpbMcpTagTools.OutputSchemaOf, "find_content",
                        "{\"mode\":\"history\",\"kind\":\"recent\",\"limit\":3}");
                    Assert.Equal(Refs(res), overlay.Asked);
                    Assert.Equal(3, overlay.Asked.Count);
                }
            }
            finally { VpbMcpContentSources.History = previous; }
        }

        [Fact]
        public void Search_filters_by_min_rating_hidden_used_and_creator()
        {
            using (new FakeRows(Six()))
            {
                // hidden defaults to exclude: c and f are hidden.
                Assert.Equal(new List<string> { "a", "b", "d", "e" }, Letters(Search("\"by\":\"name\"")));
                Assert.Equal(new List<string> { "c", "f" }, Letters(Search("\"by\":\"name\",\"hidden\":\"only\"")));
                Assert.Equal(6, Search("\"hidden\":\"include\"")["total"].AsInt);
                Assert.Equal(new List<string> { "a", "e" }, Letters(Search("\"by\":\"name\",\"minRating\":3")));
                Assert.Equal(new List<string> { "a", "d" }, Letters(Search("\"by\":\"name\",\"used\":\"used\"")));
                Assert.Equal(new List<string> { "b", "e" }, Letters(Search("\"by\":\"name\",\"used\":\"never\"")));
                Assert.Equal(new List<string> { "a", "b" }, Letters(Search("\"by\":\"name\",\"creator\":\"alice\"")));
                Assert.Equal(new List<string> { "b" }, Letters(Search("\"by\":\"name\",\"loaded\":\"unloaded\"")));
                Assert.Equal(new List<string> { "a", "b" }, Letters(Search("\"by\":\"name\",\"tags\":[\"red\"]")));
                Assert.Equal(new List<string> { "b" }, Letters(Search("\"by\":\"name\",\"tags\":[\"red\",\"blue\"]")));
                Assert.Equal(new List<string> { "a", "b", "d" },
                    Letters(Search("\"by\":\"name\",\"tags\":[\"red\",\"blue\"],\"match\":\"any\"")));
                Assert.Equal(new List<string> { "d", "e" }, Letters(Search("\"by\":\"name\",\"excludeTags\":[\"red\"]")));
                // combined: rated 2+, used, by Alice or Bob, not hidden
                Assert.Equal(new List<string> { "a" },
                    Letters(Search("\"by\":\"name\",\"minRating\":2,\"used\":\"used\",\"creator\":\"Alice\"")));
            }
        }

        [Fact]
        public void Search_sorts_by_each_key()
        {
            using (new FakeRows(Six()))
            {
                const string all = "\"hidden\":\"include\",";
                Assert.Equal(new List<string> { "a", "c", "e", "b", "f", "d" }, Letters(Search(all + "\"by\":\"rating\"")));
                Assert.Equal(new List<string> { "d", "a", "c", "b", "e", "f" }, Letters(Search(all + "\"by\":\"useCount\"")));
                Assert.Equal(new List<string> { "d", "c", "a", "b", "e", "f" }, Letters(Search(all + "\"by\":\"lastUsed\"")));
                Assert.Equal(new List<string> { "f", "e", "d", "c", "b", "a" }, Letters(Search(all + "\"by\":\"date\"")));
                Assert.Equal(new List<string> { "a", "b", "c", "d", "e", "f" }, Letters(Search(all + "\"by\":\"name\"")));
                // date is the default
                Assert.Equal(new List<string> { "f", "e", "d", "c", "b", "a" }, Letters(Search(all.TrimEnd(','))));
            }
        }

        [Fact]
        public void Search_pages_do_not_overlap_when_sort_keys_tie()
        {
            var rows = new List<ContentRow>();
            // Inserted out of Ref order on purpose; every rating is equal.
            foreach (int i in new[] { 7, 2, 11, 0, 9, 4, 1, 10, 3, 8, 5, 6 })
                rows.Add(Row("Same.P" + i.ToString("00") + ".1:/Saves/scene/x.json", 3));
            using (new FakeRows(rows))
            {
                var seen = new List<string>();
                foreach (int offset in new[] { 0, 5, 10 })
                {
                    JSONNode page = Search("\"by\":\"rating\",\"limit\":5,\"offset\":" + offset);
                    Assert.Equal(12, page["total"].AsInt);
                    seen.AddRange(Refs(page));
                }
                Assert.Equal(12, seen.Count);
                Assert.Equal(12, new HashSet<string>(seen).Count);
                var sorted = new List<string>(seen);
                sorted.Sort(StringComparer.Ordinal);
                Assert.Equal(sorted, seen);
            }
        }

        // Review B M-6: a tags-only search lists an item once per tab it is tagged in, so two rows can share
        // a Ref; the order (and so each page) must not depend on the order the rows came in.
        [Fact]
        public void One_item_tagged_in_two_tabs_sorts_the_same_whatever_order_its_rows_come_in()
        {
            const string reference = "Same.Pack.1:/Saves/scene/x.json";
            var orders = new List<string>();
            foreach (string[] tabs in new[] { new[] { "Scenes", "EVERYTHING" }, new[] { "EVERYTHING", "Scenes" } })
            {
                var rows = new List<ContentRow>();
                foreach (string tab in tabs)
                {
                    ContentRow r = Row(reference, 0, false, 0, 0, 0, true, "red");
                    r.Category = tab;
                    rows.Add(r);
                }
                using (new FakeRows(rows))
                {
                    JSONNode first = McpResultCheck.Ok(Call, VpbMcpTagTools.OutputSchemaOf, "find_content",
                        "{\"mode\":\"search\",\"tags\":[\"red\"],\"limit\":1}");
                    JSONNode second = McpResultCheck.Ok(Call, VpbMcpTagTools.OutputSchemaOf, "find_content",
                        "{\"mode\":\"search\",\"tags\":[\"red\"],\"limit\":1,\"offset\":1}");
                    Assert.NotEqual(first["items"][0]["category"].Value, second["items"][0]["category"].Value);
                    orders.Add(first["items"][0]["category"].Value);
                }
            }
            Assert.Equal(orders[0], orders[1]);
        }

        // Review B M-11: a history row's 'category' was the history view's name (Recent, MostUsed), not a
        // gallery tab, and a loose row's ref is its lowercased usage key, which the rating (keyed by the
        // path in its own case) never matched.
        [Fact]
        public void Live_history_rows_name_no_view_as_a_tab_and_loose_rows_keep_their_rating()
        {
            using (new TempInstall("mcphistory"))
            {
                VpbLocalDatabase.TryRecordItemUse("saves/scene/loose.json", "scene");
                RatingsManager.Instance.SetRating("Saves/scene/Loose.json", 4);
                ContentSourceResult res = VpbMcpContentSources.History(GalleryHistoryFilterMode.Recent);
                Assert.True(res.Ok, res.RejectReason);
                ContentRow row = res.Rows.Find(r => r.Ref == "saves/scene/loose.json");
                Assert.NotNull(row);
                Assert.Equal("", row.Category);
                Assert.Equal(4, row.Rating);
            }
        }

        // The cap is taken before filtering and sorting: a cap below the category's size makes a
        // rating, tag or "newest" search cover an arbitrary part of it. The user's Scenes tab is ~9,700.
        [Fact]
        public void A_whole_large_category_is_kept_before_filtering()
        {
            var raw = new List<VpbLocalDatabase.Row>();
            for (int i = 0; i < 12000; i++)
            {
                var r = new VpbLocalDatabase.Row();
                r.PackageUid = "C.P" + i + ".1";
                r.InternalPath = "Saves/scene/s.json";
                raw.Add(r);
            }
            var res = new ContentSourceResult();
            VpbMcpContentSources.AddIndexRows(res, "Scenes", raw, new Dictionary<string, HashSet<string>>());
            Assert.Equal(12000, res.Rows.Count);
            Assert.False(res.Truncated);
        }

        [Fact]
        public void Search_index_fallback_that_dropped_the_filters_is_a_rejection()
        {
            // VPB's SQL retries a bind/placeholder mismatch as a category-only query and still returns
            // true: the rows then ignore query, creator and newest-only. Seen live on query:"dress".
            Assert.StartsWith("filters_dropped", VpbMcpContentSources.RejectionOf(true,
                "bind_retry_category_only:sqlite_bind_mismatch placeholders=1 binds=6"));
            Assert.Null(VpbMcpContentSources.RejectionOf(true, null));
            Assert.Null(VpbMcpContentSources.RejectionOf(true, ""));
            Assert.Equal("rebuild_running", VpbMcpContentSources.RejectionOf(false, "rebuild_running"));
            Assert.Equal("query_false", VpbMcpContentSources.RejectionOf(false, null));
        }

        [Fact]
        public void Search_with_dropped_filters_says_so_instead_of_listing_rows()
        {
            using (new FakeRows(null, "filters_dropped:bind_retry_category_only:sqlite_bind_mismatch"))
            {
                VamMcpTools.Result r = Call("find_content", "{\"mode\":\"search\",\"category\":\"Scenes\",\"query\":\"dress\"}");
                Assert.Equal("error", r.Status);
                Assert.Contains("could not apply this search's filters", r.Message);
                Assert.DoesNotContain("retry in a few seconds", r.Message);
            }
        }

        [Fact]
        public void Search_index_not_ready_is_an_error_not_an_empty_list()
        {
            using (new FakeRows(null, "rebuild_running"))
            {
                VamMcpTools.Result r = Call("find_content", "{\"mode\":\"search\",\"category\":\"Scenes\"}");
                Assert.Equal("error", r.Status);
                Assert.Contains("rebuild_running", r.Message);
                Assert.Contains("retry", r.Message);
            }
            using (new FakeRows(null, "index_stale_or_empty_sig readyScan=1 scanBin=2 sigEmpty=0"))
            {
                VamMcpTools.Result r = Call("find_content", "{\"mode\":\"search\",\"category\":\"Scenes\"}");
                Assert.Equal("error", r.Status);
                Assert.Contains("retry", r.Message);
            }
        }

        [Fact]
        public void Search_permanent_reject_has_no_retry_hint()
        {
            using (new FakeRows(null, "category_not_found"))
            {
                VamMcpTools.Result r = Call("find_content", "{\"mode\":\"search\",\"category\":\"Scenes\"}");
                Assert.Equal("error", r.Status);
                Assert.Contains("category_not_found", r.Message);
                Assert.DoesNotContain("retry", r.Message);
            }
        }

        [Fact]
        public void Usage_bulk_read_matches_single_records()
        {
            using (new TempInstall("mcpsearch"))
            {
                string[] keys = { "creator.a.1:/saves/scene/a.json", "creator.b.1:/saves/scene/b.json", "creator.c.1:/saves/scene/c.json" };
                foreach (string k in keys) VpbLocalDatabase.TryRecordItemUse(k, "scene");
                var into = new Dictionary<string, VpbLocalDatabase.ItemUsage>();
                var ask = new List<string>(keys);
                ask.Add("creator.d.1:/saves/scene/d.json");
                Assert.True(VpbLocalDatabase.TryReadItemUsage(ask, into));
                Assert.Equal(3, into.Count);
                foreach (string k in keys)
                {
                    Assert.Equal(1, into[k].UseCount);
                    Assert.NotEqual(0L, into[k].LastUsedBinary);
                }
                Assert.False(into.ContainsKey("creator.d.1:/saves/scene/d.json"));
            }
        }

        [Fact]
        public void Search_reports_data_pack_off()
        {
            using (new FakeRows(Six()))
            {
                JSONNode r = Search("");
                Assert.Equal("off", r["dataPack"].Value);
                foreach (JSONNode row in r["items"].AsArray)
                    Assert.False(((JSONClass)row).HasKey("hub"),"a row carries hub fields while the data pack is off");
            }
            var on = Six();
            var hub = new JSONClass();
            hub["rating"].AsFloat = 4.5f;
            hub["downloads"].AsInt = 1200;
            on[0].DataPack = hub;
            using (new FakeRows(on))
            {
                JSONNode r = Search("\"by\":\"hubDownloads\"");
                Assert.Equal("on", r["dataPack"].Value);
                Assert.Equal("Alice.A.1:/Saves/scene/a.json", r["items"][0]["ref"].Value);
                Assert.Equal(1200, r["items"][0]["hub"]["downloads"].AsInt);
            }
        }

        [Fact]
        public void Search_result_matches_its_output_schema()
        {
            using (new FakeRows(Six()))
            {
                JSONNode r = Search("\"hidden\":\"include\"");
                Assert.Equal(6, r["items"].Count);
                JSONNode a = r["items"][5];
                Assert.Equal("Alice.A.1:/Saves/scene/a.json", a["ref"].Value);
                Assert.Equal("Alice", a["creator"].Value);
                Assert.Equal(5, a["rating"].AsInt);
                Assert.Equal(3, a["useCount"].AsInt);
                Assert.StartsWith("2026-01-02T", a["lastUsed"].Value);
                // VaM's SimpleJSON has no null: a never-used item omits lastUsed.
                Assert.False(((JSONClass)r["items"][1]).HasKey("lastUsed"), "an unused item carries a lastUsed");
                Assert.False(r["truncated"].AsBool);
            }
        }

        // ---- get_item ----

        private sealed class Swap<T> : IDisposable where T : class
        {
            private readonly Action<T> _set;
            private readonly T _previous;

            public Swap(T previous, T next, Action<T> set)
            {
                _previous = previous;
                _set = set;
                set(next);
            }

            public void Dispose() { _set(_previous); }
        }

        private static Swap<Func<List<string>>> Tabs(params string[] names)
        {
            return new Swap<Func<List<string>>>(VpbMcpTagStore.CategoryNamesSource,
                delegate { return new List<string>(names); }, f => VpbMcpTagStore.CategoryNamesSource = f);
        }

        private static Swap<Func<string, ContentRow>> Item(Func<string, ContentRow> item)
        {
            return new Swap<Func<string, ContentRow>>(VpbMcpContentSources.Item, item, f => VpbMcpContentSources.Item = f);
        }

        private static JSONNode Find(string json)
        {
            return McpResultCheck.Ok(Call, VpbMcpTagTools.OutputSchemaOf, "find_content", json);
        }

        [Fact]
        public void Get_item_keeps_the_old_tag_fields_and_adds_signals()
        {
            const string reference = "Alice.A.1:/Saves/scene/a.json";
            using (new TempInstall("mcpsearch"))
            using (Tabs("Scenes"))
            using (Item(r => r == reference ? Row(reference, 4, false, 2, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc).ToBinary()) : null))
            {
                McpResultCheck.Ok(Call, VpbMcpTagTools.OutputSchemaOf, "organise_content",
                    "{\"mode\":\"add_tags\",\"item\":\"" + reference + "\",\"category\":\"Scenes\",\"tags\":[\"red\"]}");
                JSONNode r = Find("{\"mode\":\"get_item\",\"item\":\"" + reference + "\"}");
                Assert.Equal(reference, r["item"].Value);
                Assert.Equal("Alice.A.1", r["package"].Value);
                Assert.Equal("Saves/scene/a.json", r["path"].Value);
                Assert.Equal("red", r["tagged"][0]["tags"][0].Value);
                Assert.Equal(reference, r["ref"].Value);
                Assert.Equal(4, r["rating"].AsInt);
                Assert.Equal(2, r["useCount"].AsInt);
                Assert.StartsWith("2026-02-01T", r["lastUsed"].Value);
                Assert.True(r["installed"].AsBool);
            }
        }

        [Fact]
        public void Get_item_unknown_ref_is_an_error()
        {
            using (new TempInstall("mcpsearch"))
            using (Tabs("Scenes"))
            using (Item(r => null))
            {
                VamMcpTools.Result r = Call("find_content", "{\"mode\":\"get_item\",\"item\":\"Nobody.Nothing.1:/Saves/scene/x.json\"}");
                Assert.Equal("error", r.Status);
                Assert.Contains("does not know", r.Message);
            }
        }

        [Fact]
        public void Get_item_of_a_tagged_item_whose_package_is_gone_still_reads_its_tags()
        {
            const string reference = "Gone.Pack.1:/Saves/scene/g.json";
            using (new TempInstall("mcpsearch"))
            using (Tabs("Scenes"))
            using (Item(r => null))
            {
                McpResultCheck.Ok(Call, VpbMcpTagTools.OutputSchemaOf, "organise_content",
                    "{\"mode\":\"add_tags\",\"item\":\"" + reference + "\",\"category\":\"Scenes\",\"tags\":[\"red\"]}");
                JSONNode r = Find("{\"mode\":\"get_item\",\"item\":\"" + reference + "\"}");
                Assert.False(r["installed"].AsBool);
                Assert.Equal("red", r["tagged"][0]["tags"][0].Value);
            }
        }

        // ---- list_saved_filters ----

        private static Swap<Func<List<QuickFilterEntry>>> Filters(params QuickFilterEntry[] entries)
        {
            return new Swap<Func<List<QuickFilterEntry>>>(VpbMcpContentSources.SavedFilters,
                delegate { return new List<QuickFilterEntry>(entries); }, f => VpbMcpContentSources.SavedFilters = f);
        }

        private static QuickFilterEntry Filter(string name, string creator, params string[] tags)
        {
            var f = new QuickFilterEntry();
            f.Name = name;
            f.CategoryTitle = "Scenes";
            f.Creator = creator;
            f.UserTags = new List<string>(tags);
            return f;
        }

        private static Swap<Func<bool>> RequireAll(bool all)
        {
            return new Swap<Func<bool>>(VpbMcpContentSearch.UserTagsRequireAll, () => all,
                f => VpbMcpContentSearch.UserTagsRequireAll = f);
        }

        // Review B I-1: VPB has no per-filter AND/OR. Its grid combines a filter's user tags by one global
        // setting (Compound = any, its default; Isolate = all), while search defaults to all.
        [Theory]
        [InlineData(false, "any", "a,b,d")]
        [InlineData(true, "all", "b")]
        public void Saved_filter_with_two_tags_lists_vpbs_global_tag_match(bool isolate, string match, string expected)
        {
            using (RequireAll(isolate))
            {
                JSONClass args = VpbMcpContentSearch.FilterToSearchArgs(Filter("reds and blues", null, "red", "blue"));
                Assert.Equal(match, args["search"]["match"].Value);
                using (new FakeRows(Six()))
                {
                    ContentQuery q = VpbMcpContentSearch.FromArgs(new VamMcpTools.Args((JSONClass)args["search"]));
                    q.By = "name";
                    Assert.Equal(expected, string.Join(",", Letters(VpbMcpContentSearch.Search(q).Content).ToArray()));
                }
                JSONClass one = VpbMcpContentSearch.FilterToSearchArgs(Filter("reds", null, "red"));
                Assert.False(one["search"].AsObject.HasKey("match"), "one tag needs no match");
            }
        }

        private static List<string> Unmapped(JSONClass args)
        {
            var list = new List<string>();
            foreach (JSONNode n in args["unmapped"].AsArray) list.Add(n.Value);
            return list;
        }

        // Review B I-2: VPB's four tag modes (UserTagAvailMode). Untagged-only (2) and tagged-only (3) are
        // exclusive presence browses that ignore the include/exclude tags (IsUserTagIncludeExcludeFilterArmed).
        [Theory]
        [InlineData(0, null)]
        [InlineData(1, null)]
        [InlineData(2, "untagged items only")]
        [InlineData(3, "tagged items only")]
        public void Saved_filter_tag_modes_map_or_are_named(int mode, string named)
        {
            QuickFilterEntry f = Filter("m", null, "red");
            f.ExcludedUserTags = new List<string> { "blue" };
            f.UserTagAvailFilterMode = mode;
            JSONClass args = VpbMcpContentSearch.FilterToSearchArgs(f);
            JSONClass search = args["search"].AsObject;
            List<string> unmapped = Unmapped(args);
            if (named == null)
            {
                Assert.Equal("red", search["tags"][0].Value);
                Assert.Equal("blue", search["excludeTags"][0].Value);
                Assert.Empty(unmapped);
                return;
            }
            Assert.False(search.HasKey("tags"), "VPB ignores the tags in this mode, so search must not filter by them");
            Assert.False(search.HasKey("excludeTags"), "VPB ignores the excluded tags in this mode");
            Assert.Contains(named, unmapped);
            Assert.Contains(unmapped, u => u.Contains("red") && u.Contains("blue") && u.Contains("ignore"));
        }

        // Review B M-4: VPB restores a filter's tab only when it has one (GalleryPanel.QuickFilter); a filter
        // without one runs in whichever tab is open, while search reads every tab's tagged items.
        [Fact]
        public void Saved_filter_without_a_tab_says_vpb_runs_it_in_the_open_tab()
        {
            QuickFilterEntry f = Filter("reds", null, "red");
            f.CategoryTitle = null;
            Assert.Contains(Unmapped(VpbMcpContentSearch.FilterToSearchArgs(f)), u => u.Contains("tab that is open"));
            Assert.Empty(Unmapped(VpbMcpContentSearch.FilterToSearchArgs(Filter("reds in scenes", null, "red"))));
        }

        [Fact]
        public void The_tag_match_seam_reads_vpbs_own_setting()
        {
            string was = VPBConfig.Instance.GalleryUserTagFilterCombineMode;
            try
            {
                VPBConfig.Instance.GalleryUserTagFilterCombineMode = "Isolate";
                Assert.True(VpbMcpContentSearch.UserTagsRequireAll());
                VPBConfig.Instance.GalleryUserTagFilterCombineMode = "Compound";
                Assert.False(VpbMcpContentSearch.UserTagsRequireAll());
            }
            finally { VPBConfig.Instance.GalleryUserTagFilterCombineMode = was; }
        }

        [Fact]
        public void Saved_filter_search_args_are_typed_so_newest_only_stays_a_boolean()
        {
            JSONNode schema = JSON.Parse(VpbMcpTagTools.OutputSchemaOf("find_content"));
            JSONNode search = schema["properties"]["filters"]["items"]["properties"]["search"];
            Assert.Equal("boolean", search["properties"]["newestOnly"]["type"].Value);
            Assert.Equal("array", search["properties"]["tags"]["type"].Value);
            Assert.Equal("string", search["properties"]["query"]["type"].Value);
        }

        [Fact]
        public void Saved_filter_text_without_a_tab_is_named_unmapped_not_left_to_be_refused()
        {
            QuickFilterEntry f = Filter("reds anywhere", null, "red");
            f.CategoryTitle = null;
            f.SearchText = "dress";
            JSONClass args = VpbMcpContentSearch.FilterToSearchArgs(f);
            Assert.False(args["search"].AsObject.HasKey("query"));
            Assert.Contains("dress", args["unmapped"][0].Value);
            using (new FakeRows(Six()))
                Assert.Equal("ok", VpbMcpContentSearch.Search(
                    VpbMcpContentSearch.FromArgs(new VamMcpTools.Args((JSONClass)args["search"]))).Status);

            QuickFilterEntry bare = Filter("everything", null);
            bare.CategoryTitle = null;
            JSONClass none = VpbMcpContentSearch.FilterToSearchArgs(bare);
            Assert.Contains("gallery tab", none["unmapped"][0].Value);
        }

        [Fact]
        public void Get_item_says_when_the_hub_data_pack_is_off()
        {
            const string reference = "Alice.A.1:/Saves/scene/a.json";
            using (new TempInstall("mcpsearch"))
            using (Tabs("Scenes"))
            using (Item(r => r == reference ? Row(reference) : null))
            using (new Swap<Func<bool>>(VpbMcpContentSources.DataPackOn, () => false, f => VpbMcpContentSources.DataPackOn = f))
            {
                JSONNode r = Find("{\"mode\":\"get_item\",\"item\":\"" + reference + "\"}");
                Assert.Equal("off", r["dataPack"].Value);
            }
        }

        [Fact]
        public void Tags_only_search_sorts_by_name_and_says_versions_and_dates_do_not_apply()
        {
            using (new FakeRows(Six()))
            {
                JSONNode r = McpResultCheck.Ok(Call, VpbMcpTagTools.OutputSchemaOf, "find_content",
                    "{\"mode\":\"search\",\"tags\":[\"red\"],\"hidden\":\"include\"}");
                Assert.Equal(new List<string> { "a", "b", "f" }, Letters(r));
                Assert.Contains("newestOnly", r["note"].Value);
            }
        }

        [Fact]
        public void Search_before_vpb_has_built_its_gallery_says_retry()
        {
            using (new FakeRows(null, "gallery_singleton_null"))
                Assert.Contains("retry", Call("find_content", "{\"mode\":\"search\",\"category\":\"Scenes\"}").Message);
        }

        [Fact]
        public void Search_in_a_tab_vpb_lacks_points_to_list_tags()
        {
            using (new FakeRows(null, "category_not_found"))
                Assert.Contains("list_tags", Call("find_content", "{\"mode\":\"search\",\"category\":\"Scenes\"}").Message);
        }

        [Fact]
        public void Saved_filter_turns_into_runnable_search_args()
        {
            QuickFilterEntry f = Filter("Alice reds", "Alice", "red");
            f.BrowseHiddenMode = 1;
            f.BrowseLoadedMode = 1;
            JSONClass args = VpbMcpContentSearch.FilterToSearchArgs(f);
            Assert.Equal("Scenes", args["search"]["category"].Value);
            Assert.Equal("Alice", args["search"]["creator"].Value);
            Assert.Equal("red", args["search"]["tags"][0].Value);
            Assert.Equal("include", args["search"]["hidden"].Value);
            Assert.Equal("loaded", args["search"]["loaded"].Value);
            Assert.Equal(0, args["unmapped"].Count);

            using (new FakeRows(Six()))
            {
                ContentQuery q = VpbMcpContentSearch.FromArgs(new VamMcpTools.Args((JSONClass)args["search"]));
                q.By = "name";
                VamMcpTools.Result r = VpbMcpContentSearch.Search(q);
                Assert.Equal("ok", r.Status);
                // a (Alice, red, loaded); b is unloaded.
                Assert.Equal(new List<string> { "a" }, Letters(r.Content));
            }
        }

        [Fact]
        public void Saved_filter_names_what_search_cannot_express()
        {
            QuickFilterEntry f = Filter("odd", null);
            f.LicenseFilter = "CC BY";
            f.BrowseOldVersionsMode = 2;
            JSONClass args = VpbMcpContentSearch.FilterToSearchArgs(f);
            var unmapped = new List<string>();
            foreach (JSONNode n in args["unmapped"].AsArray) unmapped.Add(n.Value);
            Assert.Contains(unmapped, u => u.Contains("license"));
            Assert.Contains(unmapped, u => u.Contains("old versions"));
        }

        [Fact]
        public void Merged_saved_filter_lists_its_parts()
        {
            QuickFilterEntry merged = Filter("both", null);
            merged.MergeMembers = new List<QuickFilterEntry> { Filter("one", "Alice", "red"), Filter("two", "Bob") };
            using (Filters(Filter("plain", "Carol"), merged))
            {
                JSONNode r = Find("{\"mode\":\"list_saved_filters\"}");
                Assert.Equal(2, r["filters"].Count);
                Assert.Equal("plain", r["filters"][0]["name"].Value);
                Assert.Equal("Carol", r["filters"][0]["search"]["creator"].Value);
                JSONNode both = r["filters"][1];
                Assert.Equal("both", both["name"].Value);
                Assert.False(((JSONClass)both).HasKey("search"), "a merged filter is an OR of its parts, not one search");
                Assert.Equal(2, both["parts"].Count);
                Assert.Equal("Bob", both["parts"][1]["search"]["creator"].Value);
            }
        }

        // ---- history ----

        private sealed class FakeHistory : IDisposable
        {
            private readonly Func<GalleryHistoryFilterMode, ContentSourceResult> _previous;
            public readonly List<GalleryHistoryFilterMode> Seen = new List<GalleryHistoryFilterMode>();

            public FakeHistory(List<ContentRow> rows)
            {
                _previous = VpbMcpContentSources.History;
                VpbMcpContentSources.History = delegate(GalleryHistoryFilterMode m)
                {
                    Seen.Add(m);
                    var r = new ContentSourceResult();
                    r.Ok = true;
                    r.Rows = new List<ContentRow>(rows);
                    return r;
                };
            }

            public void Dispose() { VpbMcpContentSources.History = _previous; }
        }

        [Fact]
        public void History_maps_kind_and_category_to_vpb_modes()
        {
            using (var h = new FakeHistory(Six()))
            {
                JSONNode recent = Find("{\"mode\":\"history\",\"kind\":\"recent\"}");
                JSONNode most = Find("{\"mode\":\"history\",\"kind\":\"most_used\"}");
                Find("{\"mode\":\"history\",\"kind\":\"recent\",\"category\":\"Clothing\"}");
                JSONNode scenesByCount = Find("{\"mode\":\"history\",\"kind\":\"most_used\",\"category\":\"Scenes\"}");
                Assert.Equal(new List<GalleryHistoryFilterMode>
                {
                    GalleryHistoryFilterMode.Recent, GalleryHistoryFilterMode.MostUsed,
                    GalleryHistoryFilterMode.Clothing, GalleryHistoryFilterMode.Scenes,
                }, h.Seen);
                Assert.Equal("d", Letters(recent)[0]);
                Assert.Equal("d", Letters(most)[0]);
                Assert.Equal(new List<string> { "d", "a", "c", "b", "e", "f" }, Letters(scenesByCount));
            }
        }

        [Theory]
        [InlineData("{\"mode\":\"history\",\"kind\":\"never_used\"}", "'kind'")]
        [InlineData("{\"mode\":\"history\",\"kind\":\"recent\",\"category\":\"Looks\"}", "'category'")]
        [InlineData("{\"mode\":\"history\"}", "'kind' is required")]
        public void History_bad_kind_or_category_refused(string json, string named)
        {
            using (new FakeHistory(Six()))
            {
                VamMcpTools.Result r = Call("find_content", json);
                Assert.Equal("error", r.Status);
                Assert.Contains(named, r.Message);
            }
        }

        [Fact]
        public void History_limit_applies()
        {
            using (new FakeHistory(Six()))
            {
                JSONNode r = Find("{\"mode\":\"history\",\"kind\":\"recent\",\"limit\":2}");
                Assert.Equal(2, r["items"].Count);
                Assert.Equal(6, r["total"].AsInt);
            }
        }

        [Theory]
        [InlineData("\"minRating\":6", "'minRating'")]
        [InlineData("\"hidden\":\"maybe\"", "'hidden'")]
        [InlineData("\"by\":\"size\"", "'by'")]
        [InlineData("\"limit\":101", "'limit'")]
        [InlineData("\"loaded\":\"yes\"", "'loaded'")]
        [InlineData("\"used\":\"often\"", "'used'")]
        public void Search_rejects_bad_values(string extra, string named)
        {
            using (new FakeRows(Six()))
            {
                VamMcpTools.Result r = Call("find_content", "{\"mode\":\"search\",\"category\":\"Scenes\"," + extra + "}");
                Assert.Equal("error", r.Status);
                Assert.Contains(named, r.Message);
            }
        }
    }
}
