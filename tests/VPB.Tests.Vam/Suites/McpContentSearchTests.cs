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
