using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class LatestPackageResolutionTests
    {
        static string indexedUid;

        public LatestPackageResolutionTests(VamFixture vam) { }

        [Fact]
        public void MissingGroupsShareTheCooldownAcrossCaseVariantsAndExpire()
        {
            var cache = new VamOnDemandLoader.LatestUidMissCache(2, 30);
            int generation;
            Assert.False(cache.Contains("Creator.Absent", 1, 100, out generation));
            cache.Remember("Creator.Absent", 1, generation, 100);
            Assert.True(cache.Contains("creator.absent", 1, 129, out generation),
                "Repeated missing .latest references must not walk the package library again during the cooldown.");
            Assert.False(cache.Contains("Creator.Absent", 1, 130, out generation),
                "Packages copied outside VPB must become discoverable when the miss expires.");
        }

        [Fact]
        public void ANewInventoryAndClockRollbackInvalidateMisses()
        {
            var cache = new VamOnDemandLoader.LatestUidMissCache(2, 30);
            int generation;
            cache.Contains("Creator.Absent", 1, 100, out generation);
            cache.Remember("Creator.Absent", 1, generation, 100);
            Assert.False(cache.Contains("Creator.Absent", 2, 101, out generation),
                "A package found by a new inventory scan must not remain hidden by an earlier miss.");
            cache.Remember("Creator.Absent", 2, generation, 101);
            Assert.False(cache.Contains("Creator.Absent", 2, 100, out generation));
        }

        [Fact]
        public void AScanFinishingAfterInvalidationCannotRestoreItsOldMiss()
        {
            var cache = new VamOnDemandLoader.LatestUidMissCache(2, 30);
            int generation;
            cache.Contains("Creator.Absent", 1, 100, out generation);
            cache.Clear();
            cache.Remember("Creator.Absent", 1, generation, 101);
            Assert.False(cache.Contains("Creator.Absent", 1, 102, out generation),
                "A concurrent scan started before a native refresh must not hide newly installed packages.");
        }

        [Fact]
        public void ManyMissingGroupsKeepOnlyTheBoundedNewestMisses()
        {
            var cache = new VamOnDemandLoader.LatestUidMissCache(2, 30);
            int generation;
            for (int i = 0; i < 3; i++)
            {
                cache.Contains("Creator.Absent" + i, 1, 100 + i, out generation);
                cache.Remember("Creator.Absent" + i, 1, generation, 100 + i);
            }
            Assert.False(cache.Contains("Creator.Absent0", 1, 103, out generation));
            Assert.True(cache.Contains("Creator.Absent1", 1, 103, out generation));
            Assert.True(cache.Contains("Creator.Absent2", 1, 103, out generation));
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void LatestFallbackCallersCacheOnlyCompletedMissesAndHonorInventoryChanges(bool nativeRefresh, bool deferred)
        {
            using (var install = new TempInstall("latest-resolution"))
            {
                var harmony = new Harmony("vpb.tests.latest-resolution");
                MethodInfo lookup = AccessTools.Method(typeof(VpbLocalDatabase), "TryResolveLatestUidFromIndex");
                FieldInfo ready = AccessTools.Field(typeof(VamScanFilter), "s_HasVamRefreshedAtLeastOnce");
                FieldInfo refreshing = AccessTools.Field(typeof(VamScanFilter), "s_VamRefreshInProgressCount");
                PropertyInfo inventory = AccessTools.Property(typeof(FileManager), "lastPackageRefreshTime");
                object oldReady = ready.GetValue(null);
                object oldRefreshing = refreshing.GetValue(null);
                object oldInventory = inventory.GetValue(null, null);
                try
                {
                    harmony.Patch(lookup, prefix: new HarmonyMethod(typeof(LatestPackageResolutionTests), "SkipIndex"));
                    ready.SetValue(null, 1);
                    refreshing.SetValue(null, deferred ? 1 : 0);
                    indexedUid = null;
                    VamOnDemandLoader.ClearCache();
                    Assert.Null(VamOnDemandLoader.TryGetNewestInstalledUid("Creator.Absent.latest"));

                    string nested = Path.Combine(install.Root, "AddonPackages/nested");
                    Directory.CreateDirectory(nested);
                    File.WriteAllText(Path.Combine(nested, "Creator.Absent.3.var"), "");
                    if (deferred)
                    {
                        refreshing.SetValue(null, 0);
                        Assert.Equal("Creator.Absent.3", VamOnDemandLoader.TryGetNewestInstalledUid("Creator.Absent.latest"));
                        return;
                    }
                    Assert.Null(VamOnDemandLoader.TryRewriteLatestEntryPath("Creator.Absent.latest:/scene.json", false));
                    Assert.Null(VamOnDemandLoader.TryRewriteBestAvailableEntryPath("Creator.Absent.latest:/scene.json", false));

                    indexedUid = "Creator.Absent.3";
                    Assert.Equal(indexedUid, VamOnDemandLoader.TryGetNewestInstalledUid("Creator.Absent.latest"));
                    indexedUid = null;

                    if (nativeRefresh) VamOnDemandLoader.NotifyNativeCatalogRefreshed();
                    else inventory.SetValue(null, ((DateTime)oldInventory).AddTicks(1), null);

                    Assert.Equal("Creator.Absent.3", VamOnDemandLoader.TryGetNewestInstalledUid("Creator.Absent.latest"));
                }
                finally
                {
                    indexedUid = null;
                    harmony.Unpatch(lookup, HarmonyPatchType.Prefix, harmony.Id);
                    ready.SetValue(null, oldReady);
                    refreshing.SetValue(null, oldRefreshing);
                    inventory.SetValue(null, oldInventory, null);
                    VamOnDemandLoader.ClearCache();
                }
            }
        }

        [Fact]
        public void PackagePathProbeCacheExpiresAndRecoversMovedFiles()
        {
            using (var install = new TempInstall("path-probe-expiry"))
            {
                var cache = new PackagePathProbeCache(2, 30);
                Directory.CreateDirectory("AddonPackages/nested");
                Directory.CreateDirectory("AllPackages/nested");
                Assert.Null(cache.Find("Creator.Pack.3", 1, 100));
                File.WriteAllText("AddonPackages/nested/Creator.Pack.3.var", "");
                Assert.Null(cache.Find("Creator.Pack.3", 1, 129));
                Assert.Equal("AddonPackages/nested/Creator.Pack.3.var", cache.Find("Creator.Pack.3", 1, 130));
                File.Move("AddonPackages/nested/Creator.Pack.3.var", "AllPackages/nested/Creator.Pack.3.var");
                Assert.Equal("AllPackages/nested/Creator.Pack.3.var", cache.Find("Creator.Pack.3", 1, 131));
                File.WriteAllText("AddonPackages/nested/Creator.Pack.4.var", "");
                Assert.Null(cache.Find("Creator.Pack.4", 1, 132));
                Assert.Equal("AddonPackages/nested/Creator.Pack.4.var", cache.Find("Creator.Pack.4", 2, 132));
                File.WriteAllText("AddonPackages/nested/Creator.Pack.5.var", "");
                Assert.Equal("AddonPackages/nested/Creator.Pack.5.var", cache.Find("Creator.Pack.5", 2, 100));
            }
        }

        [Fact]
        public void PackagePathProbeCacheIsBoundedAndPrefersAddonPackages()
        {
            using (var install = new TempInstall("path-probe-bound"))
            {
                var cache = new PackagePathProbeCache(1, 30);
                Directory.CreateDirectory("AddonPackages/nested");
                Directory.CreateDirectory("AllPackages/nested");
                Assert.Null(cache.Find("Creator.One.1", 1, 100));
                Assert.Null(cache.Find("Creator.Two.1", 1, 100));
                File.WriteAllText("AddonPackages/nested/Creator.One.1.var", "");
                File.WriteAllText("AllPackages/nested/Creator.One.1.var", "");
                Assert.Equal("AddonPackages/nested/Creator.One.1.var", cache.Find("Creator.One.1", 1, 101));
                Assert.Null(cache.Find("Creator.One.10", 1, 101));
                Assert.Null(cache.Find("../Creator.One.1", 1, 101));
                Assert.Null(cache.Find("Creator.*.1", 1, 101));
                cache.Clear();
                File.WriteAllText("AllPackages/nested/Creator.One.10.var", "");
                Assert.Equal("AllPackages/nested/Creator.One.10.var", cache.Find("Creator.One.10", 1, 101));
            }
        }

        static int recursiveProbes;

        [Fact]
        public void MissingVersionBurstSharesOneRecursiveScanAndRefreshFindsNewFiles()
        {
            using (var install = new TempInstall("version-probes"))
            {
                var harmony = new Harmony("vpb.tests.version-probes");
                var list = AccessTools.Method(typeof(Directory), "GetFiles", new[] { typeof(string), typeof(string), typeof(SearchOption) });
                var resolve = AccessTools.Method(typeof(VamOnDemandLoader), "TryFindVarPathForUid");
                var ready = AccessTools.Field(typeof(VamScanFilter), "s_HasVamRefreshedAtLeastOnce");
                var refreshing = AccessTools.Field(typeof(VamScanFilter), "s_VamRefreshInProgressCount");
                object oldReady = ready.GetValue(null);
                object oldRefreshing = refreshing.GetValue(null);
                try
                {
                    Directory.CreateDirectory("AddonPackages/nested");
                    Directory.CreateDirectory("AllPackages/nested");
                    File.WriteAllText("AddonPackages/nested/Creator.Stocking.3.var", "");
                    ready.SetValue(null, 1);
                    refreshing.SetValue(null, 0);
                    VamOnDemandLoader.ClearCache();
                    harmony.Patch(list, prefix: new HarmonyMethod(typeof(LatestPackageResolutionTests), nameof(CountRecursiveProbes)));
                    recursiveProbes = 0;
                    for (int v = 99; v > 3; v--)
                        Assert.Null(resolve.Invoke(null, new object[] { "Creator.Stocking." + v }));
                    Assert.Equal("AddonPackages/nested/Creator.Stocking.3.var", resolve.Invoke(null, new object[] { "Creator.Stocking.3" }));
                    Assert.Equal(2, recursiveProbes);
                    File.WriteAllText("AllPackages/nested/Creator.Stocking.4.var", "");
                    VamOnDemandLoader.NotifyNativeCatalogRefreshed();
                    Assert.Equal("AllPackages/nested/Creator.Stocking.4.var", resolve.Invoke(null, new object[] { "Creator.Stocking.4" }));
                    Assert.Equal(4, recursiveProbes);
                }
                finally
                {
                    harmony.Unpatch(list, HarmonyPatchType.Prefix, harmony.Id);
                    ready.SetValue(null, oldReady);
                    refreshing.SetValue(null, oldRefreshing);
                    VamOnDemandLoader.ClearCache();
                }
            }
        }

        static void CountRecursiveProbes(string path, SearchOption searchOption)
        {
            if (searchOption == SearchOption.AllDirectories && (path == "AddonPackages" || path == "AllPackages"))
                recursiveProbes++;
        }

        static bool SkipIndex(out string resolvedUid, ref bool __result)
        {
            resolvedUid = indexedUid;
            __result = indexedUid != null;
            return false;
        }
    }
}
