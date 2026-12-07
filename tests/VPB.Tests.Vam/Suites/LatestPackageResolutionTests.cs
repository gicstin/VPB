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

        static bool SkipIndex(out string resolvedUid, ref bool __result)
        {
            resolvedUid = indexedUid;
            __result = indexedUid != null;
            return false;
        }
    }
}
