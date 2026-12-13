using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class DetailStripCacheTests
    {
        private const string Category = "Scenes";
        private const string Package = "Creator.Pack.1";
        private const string Item = "Saves/scene/a.json";
        private static int tagQueries;
        private static VpbSqlite3.Statement failingStatement;
        private static int rowsBeforeFailure = -1;

        public DetailStripCacheTests(VamFixture vam) { }

        private sealed class Entry : FileEntry
        {
            internal Entry(string path) : base(path) { }
            public override FileEntryStream OpenStream() { throw new NotSupportedException(); }
            public override FileEntryStreamReader OpenStreamReader() { throw new NotSupportedException(); }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void UnchangedNavigationDoesNotRescanEveryGalleryRow(bool present)
        {
            var rows = new List<FileEntry>();
            for (int i = 0; i < 2048; i++) rows.Add(new Entry("item-" + i));
            int identityReads = 0;
            var cache = new GalleryPanel.DetailStripNavigationCache((file, history) =>
            {
                identityReads++;
                return file.Path;
            });
            string key = present ? "item-2047" : "missing";
            int expected = present ? 2047 : -1;
            Assert.Equal(expected, cache.Find(rows, key, false, -1));
            int firstReads = identityReads;
            for (int i = 0; i < 5; i++) Assert.Equal(expected, cache.Find(rows, key, false, -1));
            Assert.InRange(identityReads - firstReads, 0, 5);
        }

        [Fact]
        public void NavigationTracksInPlaceReplacementReorderingAndNewLists()
        {
            var rows = new List<FileEntry> { new Entry("a"), new Entry("b"), new Entry("c") };
            var cache = new GalleryPanel.DetailStripNavigationCache((file, history) => file.Path);
            Assert.Equal(2, cache.Find(rows, "c", false, -1));
            rows.Reverse();
            Assert.Equal(0, cache.Find(rows, "c", false, -1));
            Assert.Equal(-1, cache.Find(rows, "missing", false, -1));
            rows[1] = new Entry("missing");
            Assert.Equal(1, cache.Find(rows, "missing", false, -1));
            rows[1] = new Entry("other");
            Assert.Equal(-1, cache.Find(rows, "missing", false, -1));
            Assert.Equal(2, cache.Find(new List<FileEntry> { rows[1], rows[2], rows[0] }, "c", false, -1));
        }

        [Fact]
        public void NavigationIncludesSelectionHistoryModeAndScrubPreference()
        {
            var rows = new List<FileEntry> { new Entry("a"), new Entry("b"), new Entry("b") };
            var cache = new GalleryPanel.DetailStripNavigationCache(
                (file, history) => history ? "history:" + file.Path : file.Path);
            Assert.Equal(1, cache.Find(rows, "b", false, -1));
            Assert.Equal(2, cache.Find(rows, "b", false, 2));
            Assert.Equal(0, cache.Find(rows, "a", false, 2));
            Assert.Equal(-1, cache.Find(rows, "a", true, 2));
            Assert.Equal(0, cache.Find(rows, "history:a", true, 2));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void UnchangedDetailTagsDoNotQuerySqliteAgain(bool tagged)
        {
            using (new TempInstall("detail-tags-hit"))
            {
                Assign(Category, Package, tagged ? Item : "other.json", "warm");
                var cache = new GalleryPanel.DetailStripTagFingerprintCache();
                WithTagQueryProbe(() =>
                {
                    string expected = tagged ? "warm" : "-";
                    Assert.Equal(expected, cache.Get(Category, Package, Item));
                    Assert.True(tagQueries > 0);
                    int firstQueries = tagQueries;
                    for (int i = 0; i < 5; i++) Assert.Equal(expected, cache.Get(Category, Package, Item));
                    Assert.Equal(firstQueries, tagQueries);
                });
            }
        }

        [Theory]
        [InlineData("assign", "bright,warm")]
        [InlineData("remove", "-")]
        [InlineData("assign-many", "bright,warm")]
        [InlineData("remove-many", "-")]
        [InlineData("rename", "cool")]
        [InlineData("merge", "cool")]
        [InlineData("purge", "-")]
        [InlineData("import", "bright,warm")]
        public void CommittedTagEditsRefreshEveryOpenDetailStrip(string operation, string expected)
        {
            using (new TempInstall("detail-tags-edit"))
            {
                Assign(Category, Package, Item, "warm");
                var first = new GalleryPanel.DetailStripTagFingerprintCache();
                var second = new GalleryPanel.DetailStripTagFingerprintCache();
                Assert.Equal("warm", first.Get(Category, Package, Item));
                Assert.Equal("warm", second.Get(Category, Package, Item));
                var rows = new List<VpbLocalDatabase.GalleryUserTagRowKey>
                {
                    new VpbLocalDatabase.GalleryUserTagRowKey { Category = Category, PkgUid = Package, InternalPath = Item }
                };
                switch (operation)
                {
                    case "assign":
                        Assign(Category, Package, Item, "bright");
                        break;
                    case "remove":
                        Assert.True(VpbLocalDatabase.TryRemoveGalleryUserTagsFromRow(Category, Package, Item, new[] { "warm" }, out _));
                        break;
                    case "assign-many":
                        Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagsToManyRows(rows, new[] { "bright" }, out _));
                        break;
                    case "remove-many":
                        Assert.True(VpbLocalDatabase.TryRemoveGalleryUserTagsFromManyRows(rows, new[] { "warm" }, out _));
                        break;
                    case "rename":
                        Assert.True(VpbLocalDatabase.TryRenameGalleryUserTagPrefixWithChildren("warm", "cool", out _, out _));
                        break;
                    case "merge":
                        Assert.True(VpbLocalDatabase.TryMergeGalleryUserTagsInto(new[] { "warm" }, "cool", out _, out _));
                        break;
                    case "purge":
                        Assert.True(VpbLocalDatabase.TryPurgeGalleryUserTagGlobally("warm", out _));
                        break;
                    case "import":
                        Assert.True(VpbLocalDatabase.BulkMergeGalleryUserTags(new[]
                        {
                            new VpbLocalDatabase.GalleryUserTagImportRow
                            {
                                Category = Category, PkgUid = Package, InternalPath = Item, Tags = new[] { "bright" }
                            }
                        }));
                        break;
                    default:
                        throw new ArgumentException(operation);
                }
                Assert.Equal(expected, first.Get(Category, Package, Item));
                Assert.Equal(expected, second.Get(Category, Package, Item));
            }
        }

        [Fact]
        public void TagCacheSeparatesCategoryPackagePathAndAllVarFallback()
        {
            using (new TempInstall("detail-tags-keys"))
            {
                Assign(Category, Package, Item, "warm");
                Assign("Clothing", Package, Item, "cloth");
                Assign(Category, Package, "other.json", "other");
                Assign(Category, "Other.Pack.1", Item, "second");
                var cache = new GalleryPanel.DetailStripTagFingerprintCache();
                Assert.Equal("warm", cache.Get(Category, Package, Item));
                Assert.Equal("cloth", cache.Get("Clothing", Package, Item));
                Assert.Equal("other", cache.Get(Category, Package, "other.json"));
                Assert.Equal("second", cache.Get(Category, "Other.Pack.1", Item));
                Assert.Equal("cloth,other,warm", cache.Get("ALL VAR", Package, "meta.json"));
                Assert.Equal("-", cache.Get(Category, Package, "meta.json"));
                Assign(Category, Package, "meta.json", "package");
                Assert.Equal("package", cache.Get("ALL VAR", Package, "meta.json"));
            }
        }

        [Fact]
        public void SwitchingDatabaseDoesNotReuseAnotherInstallsTags()
        {
            var cache = new GalleryPanel.DetailStripTagFingerprintCache();
            using (new TempInstall("detail-tags-first-db"))
            {
                Assign(Category, Package, Item, "warm");
                using (new TempInstall("detail-tags-second-db"))
                {
                    Assign(Category, Package, Item, "cool");
                    Assert.Equal("cool", cache.Get(Category, Package, Item));
                }
                Assert.Equal("warm", cache.Get(Category, Package, Item));
            }
        }

        [Theory]
        [InlineData(false, 0)]
        [InlineData(false, 1)]
        [InlineData(true, 0)]
        [InlineData(true, 1)]
        public void FailedOrPartialSqliteReadsAreRetried(bool wholePackage, int successfulRows)
        {
            using (new TempInstall("detail-tags-read-error"))
            {
                Assign(Category, Package, Item, "bright", "warm");
                var cache = new GalleryPanel.DetailStripTagFingerprintCache();
                WithTagQueryProbe(() =>
                {
                    rowsBeforeFailure = successfulRows;
                    string category = wholePackage ? "" : Category;
                    cache.Get(category, Package, Item);
                    int failedQueries = tagQueries;
                    Assert.Equal("bright,warm", cache.Get(category, Package, Item));
                    Assert.True(tagQueries > failedQueries,
                        "A failed tag query must be retried so the selected item's tags recover.");
                });
            }
        }

        [Fact]
        public void RolledBackAssignmentKeepsCachedTagsAndAutocommitRemovalInvalidatesThem()
        {
            using (new TempInstall("detail-tags-partial-edit"))
            {
                Assign(Category, Package, Item, "bright", "warm");
                var cache = new GalleryPanel.DetailStripTagFingerprintCache();
                WithTagQueryProbe(() =>
                {
                    Assert.Equal("bright,warm", cache.Get(Category, Package, Item));
                    Assert.False(VpbLocalDatabase.TryAssignGalleryUserTagsToRow(
                        Category, Package, Item, OneTagThenThrow("cool"), out _));
                    int queriesAfterRollback = tagQueries;
                    Assert.Equal("bright,warm", cache.Get(Category, Package, Item));
                    Assert.Equal(queriesAfterRollback, tagQueries);
                    Assert.False(VpbLocalDatabase.TryRemoveGalleryUserTagsFromRow(
                        Category, Package, Item, OneTagThenThrow("warm"), out _));
                    Assert.Equal("bright", cache.Get(Category, Package, Item));
                });
            }
        }

        [Fact]
        public void UidRepairInvalidatesBothOldAndNewPackageTagSnapshots()
        {
            using (var install = new TempInstall("detail-tags-uid-repair"))
            {
                string exactUid = "Creator .Pack.1";
                Assign(Category, Package, Item, "warm");
                var oldCache = new GalleryPanel.DetailStripTagFingerprintCache();
                var newCache = new GalleryPanel.DetailStripTagFingerprintCache();
                Assert.Equal("warm", oldCache.Get(Category, Package, Item));
                Assert.Equal("-", newCache.Get(Category, exactUid, Item));
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    conn.ExecUtf8("INSERT INTO pkg(uid) VALUES('Creator.Pack.1');");
                    Assert.Equal(1, VpbUidWhitespaceIdentityRepair.Apply(conn, new[]
                    {
                        new VpbUidWhitespaceIdentityRepair.Candidate(Package, exactUid, 1L)
                    }));
                }
                Assert.Equal("-", oldCache.Get(Category, Package, Item));
                Assert.Equal("warm", newCache.Get(Category, exactUid, Item));
            }
        }

        private static IEnumerable<string> OneTagThenThrow(string tag)
        {
            yield return tag;
            throw new InvalidOperationException("Interrupted tag edit.");
        }

        private static void Assign(string category, string package, string path, params string[] tags)
        {
            Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagsToRow(category, package, path, tags, out _));
        }

        private static bool IsTagNameQuery(string sql)
        {
            return sql.StartsWith("SELECT gt.name FROM gallery_item_user_tag ", StringComparison.Ordinal)
                || sql.StartsWith("SELECT DISTINCT gt.name FROM gallery_item_user_tag ", StringComparison.Ordinal);
        }

        private static void CaptureTagQuery(string sql, VpbSqlite3.Statement __result)
        {
            if (!IsTagNameQuery(sql)) return;
            tagQueries++;
            if (rowsBeforeFailure >= 0 && failingStatement == null) failingStatement = __result;
        }

        private static bool FailTagRead(VpbSqlite3.Statement __instance, ref int __result)
        {
            if (!ReferenceEquals(__instance, failingStatement)) return true;
            if (rowsBeforeFailure-- > 0) return true;
            failingStatement = null;
            rowsBeforeFailure = -1;
            __result = 5;
            return false;
        }

        private static void WithTagQueryProbe(Action action)
        {
            var harmony = new Harmony("vpb.tests.detail-strip-tag-queries");
            MethodInfo prepare = AccessTools.Method(typeof(VpbSqlite3.Connection), "Prepare");
            MethodInfo step = AccessTools.Method(typeof(VpbSqlite3.Statement), "Step");
            tagQueries = 0;
            failingStatement = null;
            rowsBeforeFailure = -1;
            try
            {
                harmony.Patch(prepare, postfix: new HarmonyMethod(typeof(DetailStripCacheTests), "CaptureTagQuery"));
                harmony.Patch(step, prefix: new HarmonyMethod(typeof(DetailStripCacheTests), "FailTagRead"));
                action();
            }
            finally
            {
                harmony.Unpatch(prepare, HarmonyPatchType.Postfix, harmony.Id);
                harmony.Unpatch(step, HarmonyPatchType.Prefix, harmony.Id);
                failingStatement = null;
                rowsBeforeFailure = -1;
            }
        }
    }
}
