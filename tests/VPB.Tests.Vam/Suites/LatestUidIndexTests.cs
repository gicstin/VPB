using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class LatestUidIndexTests
    {
        private static string capturedLookupSql;

        public LatestUidIndexTests(VamFixture vam) { }

        [Theory]
        [InlineData("Creator.Pack", true)]
        [InlineData("Creator.Absent", false)]
        public void LatestLookupsSearchAPrefixRangeInsteadOfScanningEveryPackage(string group, bool present)
        {
            WithReadyIndex(install =>
            {
                InsertUids(install.DatabasePath, "Creator.Pack.2", "Creator.Pack.10");
                var harmony = new Harmony("vpb.tests.latest-uid-query-plan");
                MethodInfo prepare = AccessTools.Method(typeof(VpbSqlite3.Connection), "Prepare");
                capturedLookupSql = null;
                try
                {
                    harmony.Patch(prepare, prefix: new HarmonyMethod(typeof(LatestUidIndexTests), "CaptureLookupSql"));
                    Assert.Equal(present, VpbLocalDatabase.TryResolveLatestUidFromIndex(group, out string resolved));
                    Assert.Equal(present ? "Creator.Pack.10" : null, resolved);
                    Assert.NotNull(capturedLookupSql);
                    var details = new List<string>();
                    using (var connection = new VpbSqlite3.Connection(install.DatabasePath))
                    using (var statement = connection.Prepare("EXPLAIN QUERY PLAN " + capturedLookupSql))
                    {
                        statement.BindText(1, group + ".%");
                        while (statement.Step() == VpbSqlite3.SqliteRow)
                            details.Add(statement.ColumnText(3));
                    }
                    Assert.True(details.Exists(detail => detail.StartsWith("SEARCH pkg ", StringComparison.Ordinal)
                        && detail.Contains("uid>? AND uid<?")),
                        "Resolving a latest package must search its family range rather than walk the complete library. Plan: "
                        + string.Join("; ", details.ToArray()));
                }
                finally
                {
                    harmony.Unpatch(prepare, HarmonyPatchType.Prefix, harmony.Id);
                    capturedLookupSql = null;
                }
            });
        }

        [Fact]
        public void LatestLookupPreservesLiteralNamesNumericVersionsAndCaseTies()
        {
            WithReadyIndex(install =>
            {
                InsertUids(install.DatabasePath,
                    "Creator.Pack.2", "Creator.Pack.10", "Creator.Pack.latest", "Creator.Pack.2147483648",
                    "Creator.Pack.10.extra", "creator.tie.10", "Creator.Tie.10",
                    "Creator.Number.2", "Creator.Number.02", "Creator.Zero.0",
                    "Percent%.Under_score.9", "PercentX.UnderXscore.99",
                    "Back\\Slash.Pack.3", "BackSlash.Pack.30",
                    "Äctor.Pack.4", "äctor.Pack.9");

                AssertLatest("creator.pack", "Creator.Pack.10");
                AssertLatest("Creator.Tie", "Creator.Tie.10");
                AssertLatest("Creator.Number", "Creator.Number.02");
                AssertLatest("Creator.Zero", "Creator.Zero.0");
                AssertLatest("Percent%.Under_score", "Percent%.Under_score.9");
                AssertLatest("Back\\Slash.Pack", "Back\\Slash.Pack.3");
                AssertLatest("Äctor.Pack", "Äctor.Pack.4");
                AssertLatest("Creator.Absent", null);
            });
        }

        private static void CaptureLookupSql(string sql)
        {
            if (sql.StartsWith("SELECT uid FROM pkg WHERE uid LIKE ", StringComparison.Ordinal))
                capturedLookupSql = sql;
        }

        private static void AssertLatest(string group, string expected)
        {
            bool found = VpbLocalDatabase.TryResolveLatestUidFromIndex(group, out string actual);
            Assert.Equal(expected != null, found);
            Assert.Equal(expected, actual);
        }

        private static void InsertUids(string path, params string[] uids)
        {
            using (var connection = new VpbSqlite3.Connection(path))
            using (var statement = connection.Prepare("INSERT INTO pkg(uid) VALUES(?)"))
            {
                foreach (string uid in uids)
                {
                    statement.BindText(1, uid);
                    Assert.Equal(VpbSqlite3.SqliteDone, statement.Step());
                    statement.Reset();
                }
            }
        }

        private static void WithReadyIndex(Action<TempInstall> test)
        {
            PropertyInfo inventory = AccessTools.Property(typeof(FileManager), "lastPackageRefreshTime");
            FieldInfo readyScan = AccessTools.Field(typeof(VpbLocalDatabase), "s_ReadyScanBinary");
            FieldInfo readyCategories = AccessTools.Field(typeof(VpbLocalDatabase), "s_ReadyCategoriesSig");
            object oldInventory = inventory.GetValue(null, null);
            object oldScan = readyScan.GetValue(null);
            object oldCategories = readyCategories.GetValue(null);
            try
            {
                using (var install = new TempInstall("latest-uid-index"))
                {
                    IndexLibrary library = IndexFixture.Build(install, IndexFixture.SceneVar("Index", "Seed", 1));
                    library.Rebuild();
                    inventory.SetValue(null, library.Clock, null);
                    test(install);
                }
            }
            finally
            {
                inventory.SetValue(null, oldInventory, null);
                readyScan.SetValue(null, oldScan);
                readyCategories.SetValue(null, oldCategories);
            }
        }
    }
}
