using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class McpContentSignalsTests
    {
        private const string Uid = "Creator.Pack.1";
        private const string Path1 = "Saves/scene/one.json";
        private const string Ref = Uid + ":/" + Path1;

        public McpContentSignalsTests(VamFixture vam) { }

        // Resolves only the refs and packages a test names; everything else is unknown to VPB.
        private sealed class Known : IDisposable
        {
            private readonly Func<string, FileEntry> _entry;
            private readonly Func<string, string> _package;
            private readonly Func<string, bool> _creator;

            public Known(string[] refs, string[] packages)
            {
                _entry = VpbMcpContentSignals.ResolveEntry;
                _package = VpbMcpContentSignals.ResolvePackagePath;
                _creator = VpbMcpContentSignals.KnownCreator;
                var r = new List<string>(refs);
                var p = new List<string>(packages);
                VpbMcpContentSignals.KnownCreator = delegate(string name)
                {
                    foreach (string s in r) if (s.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)) return true;
                    foreach (string s in p) if (s.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)) return true;
                    return false;
                };
                VpbMcpContentSignals.ResolveEntry = delegate(string itemRef)
                {
                    if (!r.Contains(itemRef)) return null;
                    int sep = itemRef.IndexOf(":/", StringComparison.Ordinal);
                    return new VarFileEntry(itemRef.Substring(0, sep), itemRef.Substring(sep + 2), DateTime.UtcNow, 1, "", "", 0);
                };
                VpbMcpContentSignals.ResolvePackagePath = delegate(string uid)
                {
                    return p.Contains(uid) ? "AddonPackages/" + uid + ".var" : null;
                };
            }

            public void Dispose()
            {
                VpbMcpContentSignals.ResolveEntry = _entry;
                VpbMcpContentSignals.ResolvePackagePath = _package;
                VpbMcpContentSignals.KnownCreator = _creator;
            }
        }

        private static VamMcpTools.Result Call(string json)
        {
            var args = JSON.Parse(json) as JSONClass;
            Assert.NotNull(args);
            return VpbMcpTagTools.Run("organise_content", new VamMcpTools.Args(args));
        }

        private static JSONNode Ok(string json)
        {
            return McpResultCheck.Ok((t, j) => Call(j), VpbMcpTagTools.OutputSchemaOf, "organise_content", json);
        }

        [Fact]
        public void Set_rating_returns_previous_and_reads_back()
        {
            using (new TempInstall("mcpsignals"))
            using (new Known(new[] { Ref }, new string[0]))
            {
                JSONNode first = Ok("{\"mode\":\"set_rating\",\"item\":\"" + Ref + "\",\"rating\":4}");
                Assert.Equal(0, first["previous"].AsInt);
                Assert.Equal(4, first["now"].AsInt);
                JSONNode second = Ok("{\"mode\":\"set_rating\",\"item\":\"" + Ref + "\",\"rating\":2}");
                Assert.Equal(4, second["previous"].AsInt);
                Assert.Equal(2, second["now"].AsInt);
                Assert.Equal(2, RatingsManager.Instance.GetRating(Ref));
            }
        }

        [Fact]
        public void Rating_on_unknown_item_is_refused()
        {
            using (new TempInstall("mcpsignals"))
            using (new Known(new string[0], new string[0]))
            {
                int before = RatingsManager.Instance.SnapshotRatings().Count;
                VamMcpTools.Result r = Call("{\"mode\":\"set_rating\",\"item\":\"" + Ref + "\",\"rating\":5}");
                Assert.Equal("error", r.Status);
                Assert.Contains("does not know", r.Message);
                Assert.Equal(before, RatingsManager.Instance.SnapshotRatings().Count);
                Assert.Equal(0, RatingsManager.Instance.GetRating(Ref));
            }
        }

        [Theory]
        [InlineData("X.Y.latest:/a.json")]
        [InlineData("Saves/scene/a.json")]
        [InlineData("X.Y.1")]
        [InlineData("X.Y.1:/")]
        [InlineData("X.1:/a.json")]
        public void Split_ref_refuses_latest_loose_and_malformed(string bad)
        {
            string uid, path;
            Assert.False(VpbMcpContentSignals.TrySplitRef(bad, out uid, out path), bad + " was accepted");
            Assert.True(VpbMcpContentSignals.TrySplitRef(Ref, out uid, out path));
            Assert.Equal(Uid, uid);
            Assert.Equal(Path1, path);
        }

        [Fact]
        public void Set_creator_rating_returns_previous_and_reads_back()
        {
            using (new TempInstall("mcpsignals"))
            using (new Known(new string[0], new[] { Uid }))
            {
                JSONNode r = Ok("{\"mode\":\"set_creator_rating\",\"creator\":\"Creator\",\"rating\":3}");
                Assert.Equal(0, r["previous"].AsInt);
                Assert.Equal(3, r["now"].AsInt);
                Assert.Equal(3, CreatorRatingsManager.Instance.GetRating("Creator"));
            }
        }

        [Fact]
        public void Creator_rating_for_a_creator_with_no_package_is_refused()
        {
            using (new TempInstall("mcpsignals"))
            using (new Known(new string[0], new[] { Uid }))
            {
                VamMcpTools.Result r = Call("{\"mode\":\"set_creator_rating\",\"creator\":\"Craetor\",\"rating\":4}");
                Assert.Equal("error", r.Status);
                Assert.Contains("no package", r.Message);
                Assert.Equal(0, CreatorRatingsManager.Instance.GetRating("Craetor"));
            }
        }

        [Fact]
        public void Hide_then_unhide_item_round_trips()
        {
            using (new TempInstall("mcpsignals"))
            using (new Known(new[] { Ref }, new string[0]))
            {
                JSONNode hid = Ok("{\"mode\":\"hide\",\"item\":\"" + Ref + "\"}");
                Assert.False(hid["previous"].AsBool);
                Assert.True(hid["now"].AsBool);
                Assert.True(VpbHideIndex.IsItemHidden(Uid, Path1));
                JSONNode shown = Ok("{\"mode\":\"unhide\",\"item\":\"" + Ref + "\"}");
                Assert.True(shown["previous"].AsBool);
                Assert.False(shown["now"].AsBool);
                Assert.False(VpbHideIndex.IsItemHidden(Uid, Path1));
            }
        }

        [Fact]
        public void Hide_package_does_not_hide_items_elsewhere()
        {
            using (new TempInstall("mcpsignals"))
            using (new Known(new string[0], new[] { Uid }))
            {
                JSONNode r = Ok("{\"mode\":\"hide\",\"package\":\"" + Uid + "\"}");
                Assert.False(r["previous"].AsBool);
                Assert.True(r["now"].AsBool);
                Assert.True(VpbHideIndex.IsPackageHidden(Uid));
                Assert.False(VpbHideIndex.IsPackageHidden("Creator.Other.1"));
                Assert.False(VpbHideIndex.PackageHasHiddenItems(Uid), "a package hide fanned out into item markers");
                JSONNode back = Ok("{\"mode\":\"unhide\",\"package\":\"" + Uid + "\"}");
                Assert.False(back["now"].AsBool);
                Assert.False(VpbHideIndex.IsPackageHidden(Uid));
            }
        }

        // Records which gallery refresh each write asks for; the open panels are Unity UI the harness lacks.
        private sealed class Refreshes : IDisposable
        {
            private readonly Func<string, FileEntry, JSONClass> _refresh = VpbMcpContentSignals.RefreshPanels;
            public readonly List<string> Kinds = new List<string>();
            public readonly List<FileEntry> Entries = new List<FileEntry>();

            public Refreshes()
            {
                VpbMcpContentSignals.RefreshPanels = (kind, entry) =>
                {
                    Kinds.Add(kind);
                    Entries.Add(entry);
                    var r = new JSONClass();
                    r["refreshedPanels"].AsInt = 0;
                    r["failedPanels"].AsInt = 0;
                    return r;
                };
            }

            public void Dispose() { VpbMcpContentSignals.RefreshPanels = _refresh; }
        }

        // VPB's own rating and hide actions repaint the grid (AfterItemRatingsMutated, the hide filter
        // plus recyclingGrid.Refresh); a tag-pane refresh left the old star and the hidden card showing.
        [Fact]
        public void Each_write_asks_for_the_gallery_refresh_vpb_itself_uses()
        {
            using (new TempInstall("mcpsignals"))
            using (new Known(new[] { Ref }, new[] { Uid }))
            using (var seen = new Refreshes())
            {
                Ok("{\"mode\":\"set_rating\",\"item\":\"" + Ref + "\",\"rating\":3}");
                Assert.Equal(VpbMcpContentSignals.ItemRatingChanged, seen.Kinds[0]);
                Assert.NotNull(seen.Entries[0]);
                Ok("{\"mode\":\"set_rating\",\"item\":\"" + Ref + "\",\"rating\":0}");
                Ok("{\"mode\":\"set_creator_rating\",\"creator\":\"Creator\",\"rating\":2}");
                Assert.Equal(VpbMcpContentSignals.CreatorRatingChanged, seen.Kinds[2]);
                Ok("{\"mode\":\"set_creator_rating\",\"creator\":\"Creator\",\"rating\":0}");
                Ok("{\"mode\":\"hide\",\"item\":\"" + Ref + "\"}");
                Assert.Equal(VpbMcpContentSignals.HiddenChanged, seen.Kinds[4]);
                Ok("{\"mode\":\"unhide\",\"item\":\"" + Ref + "\"}");
                Ok("{\"mode\":\"hide\",\"package\":\"" + Uid + "\"}");
                Assert.Equal(VpbMcpContentSignals.HiddenChanged, seen.Kinds[6]);
                Ok("{\"mode\":\"unhide\",\"package\":\"" + Uid + "\"}");
            }
        }

        // VPB's gallery hides every item of a hidden package; search's 'hidden' flag must agree.
        [Fact]
        public void Search_rows_count_an_item_of_a_hidden_package_as_hidden()
        {
            using (new TempInstall("mcpsignals"))
            using (new Known(new string[0], new[] { Uid }))
            {
                Assert.False(VpbMcpContentSources.IsHidden(Uid, Path1));
                Ok("{\"mode\":\"hide\",\"package\":\"" + Uid + "\"}");
                Assert.True(VpbMcpContentSources.IsHidden(Uid, Path1));
                Ok("{\"mode\":\"unhide\",\"package\":\"" + Uid + "\"}");
                Assert.False(VpbMcpContentSources.IsHidden(Uid, Path1));
            }
        }

        // vam-mcp turns SimpleJSON's quoted "3" / "false" back into numbers and booleans only where the
        // output schema types them.
        [Fact]
        public void Previous_and_now_are_typed_as_integer_or_boolean()
        {
            JSONNode s = JSON.Parse(VpbMcpTagTools.OutputSchemaOf("organise_content"));
            foreach (string key in new[] { "previous", "now" })
            {
                string types = s["properties"][key]["type"].ToString();
                Assert.Contains("integer", types);
                Assert.Contains("boolean", types);
            }
        }

        [Fact]
        public void Hide_of_unknown_package_is_refused()
        {
            using (new TempInstall("mcpsignals"))
            using (new Known(new string[0], new string[0]))
            {
                VamMcpTools.Result r = Call("{\"mode\":\"hide\",\"package\":\"" + Uid + "\"}");
                Assert.Equal("error", r.Status);
                Assert.False(VpbHideIndex.IsPackageHidden(Uid));
            }
        }

        [Theory]
        [InlineData("{\"mode\":\"hide\"}")]
        [InlineData("{\"mode\":\"hide\",\"item\":\"" + Ref + "\",\"package\":\"" + Uid + "\"}")]
        [InlineData("{\"mode\":\"unhide\"}")]
        public void Hide_needs_exactly_one_target(string json)
        {
            using (new TempInstall("mcpsignals"))
            using (new Known(new[] { Ref }, new[] { Uid }))
            {
                VamMcpTools.Result r = Call(json);
                Assert.Equal("error", r.Status);
                Assert.Contains("exactly one of 'item' or 'package'", r.Message);
            }
        }

        [Fact]
        public void Record_use_increments_use_count()
        {
            using (new TempInstall("mcpsignals"))
            using (new Known(new[] { Ref }, new string[0]))
            {
                JSONNode r = Ok("{\"mode\":\"record_use\",\"item\":\"" + Ref + "\"}");
                Assert.Equal(0, r["previous"].AsInt);
                Assert.Equal(1, r["now"].AsInt);
                var usage = new Dictionary<string, VpbLocalDatabase.ItemUsage>();
                Assert.True(VpbLocalDatabase.TryReadItemUsage(new[] { Ref.ToLowerInvariant() }, usage));
                Assert.Equal(1, usage[Ref.ToLowerInvariant()].UseCount);
            }
        }

        // Review B M-2: VaM resolves package entries case-insensitively and GetVarFileEntry strips a leading
        // '/', so a caller's spelling can differ from VPB's entry. VPB's own hide and use writes key by the
        // entry (SetHidden, BuildUsageKey); the MCP wrote the caller's spelling.
        private const string CanonPath = "Saves/scene/Canon.json";
        private const string CanonRef = Uid + ":/" + CanonPath;

        private sealed class Canonical : IDisposable
        {
            private readonly Func<string, FileEntry> _entry = VpbMcpContentSignals.ResolveEntry;

            public Canonical()
            {
                VpbMcpContentSignals.ResolveEntry = delegate(string itemRef)
                {
                    int sep = itemRef.IndexOf(":/", StringComparison.Ordinal);
                    string spelled = itemRef.Substring(0, sep) + ":/" + itemRef.Substring(sep + 2).TrimStart('/');
                    if (!string.Equals(spelled, CanonRef, StringComparison.OrdinalIgnoreCase)) return null;
                    return new VarFileEntry(Uid, CanonPath, DateTime.UtcNow, 1, "", "", 0);
                };
            }

            public void Dispose() { VpbMcpContentSignals.ResolveEntry = _entry; }
        }

        [Fact]
        public void Hide_writes_vpbs_own_entry_spelling_not_the_callers()
        {
            using (var install = new TempInstall("mcpsignals"))
            using (new Canonical())
            {
                JSONNode r = Ok("{\"mode\":\"hide\",\"item\":\"creator.pack.1:/saves/scene/canon.json\"}");
                Assert.True(r["now"].AsBool);
                string want = System.IO.Path.Combine(Uid, System.IO.Path.Combine("Saves", System.IO.Path.Combine("scene", "Canon.json.hide")));
                var markers = new List<string>(System.IO.Directory.GetFiles(VpbHideIndex.PrefsDirFullPath, "*.hide",
                    System.IO.SearchOption.AllDirectories));
                Assert.True(markers.Exists(m => m.EndsWith(want, StringComparison.Ordinal)), string.Join("; ", markers.ToArray()));
                Assert.Equal(CanonRef, r["item"].Value);
                Ok("{\"mode\":\"unhide\",\"item\":\"creator.pack.1:/saves/scene/canon.json\"}");
                Assert.False(VpbHideIndex.IsItemHidden(Uid, CanonPath));
            }
        }

        [Fact]
        public void Record_use_counts_under_vpbs_own_usage_key()
        {
            using (new TempInstall("mcpsignals"))
            using (new Canonical())
            {
                JSONNode r = Ok("{\"mode\":\"record_use\",\"item\":\"" + Uid + "://" + CanonPath + "\"}");
                Assert.Equal(1, r["now"].AsInt);
                string key = VpbLocalDatabase.BuildUsageKey(new VarFileEntry(Uid, CanonPath, DateTime.UtcNow, 1, "", "", 0));
                var usage = new Dictionary<string, VpbLocalDatabase.ItemUsage>();
                Assert.True(VpbLocalDatabase.TryReadItemUsage(new[] { key }, usage));
                Assert.True(usage.ContainsKey(key), "the use was counted under the caller's spelling, not " + key);
            }
        }

        [Theory]
        [InlineData("{\"mode\":\"set_rating\",\"item\":\"" + Ref + "\",\"rating\":6}", "'rating'")]
        [InlineData("{\"mode\":\"set_rating\",\"item\":\"" + Ref + "\"}", "'rating' is required")]
        [InlineData("{\"mode\":\"set_creator_rating\",\"creator\":\"\",\"rating\":1}", "'creator'")]
        public void Bad_values_are_refused(string json, string named)
        {
            using (new TempInstall("mcpsignals"))
            using (new Known(new[] { Ref }, new string[0]))
            {
                VamMcpTools.Result r = Call(json);
                Assert.Equal("error", r.Status);
                Assert.Contains(named, r.Message);
            }
        }
    }
}
