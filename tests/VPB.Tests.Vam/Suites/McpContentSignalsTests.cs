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

            public Known(string[] refs, string[] packages)
            {
                _entry = VpbMcpContentSignals.ResolveEntry;
                _package = VpbMcpContentSignals.ResolvePackagePath;
                var r = new List<string>(refs);
                var p = new List<string>(packages);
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
            {
                JSONNode r = Ok("{\"mode\":\"set_creator_rating\",\"creator\":\"Creator\",\"rating\":3}");
                Assert.Equal(0, r["previous"].AsInt);
                Assert.Equal(3, r["now"].AsInt);
                Assert.Equal(3, CreatorRatingsManager.Instance.GetRating("Creator"));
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
