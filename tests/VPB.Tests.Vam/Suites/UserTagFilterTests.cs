using System.Collections.Generic;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class UserTagFilterTests
    {
        public UserTagFilterTests(VamFixture vam) { }

        [Fact]
        public void SidebarPreferencesOnlySaveTheirOwnFieldsWhileSettingsHaveDraftEdits()
        {
            using (new TempInstall("tag-pending-settings"))
            {
                var config = VPBConfig.Instance;
                config.GalleryHideCreatorSideButtons = false;
                config.GalleryGroupUserTagsByCategory = false;
                config.Save(false);
                config.GalleryHideCreatorSideButtons = true;
                config.SetGalleryUserTagFilterCombineMode("All", true);
                config.SetGalleryGroupUserTagsByCategory(true);
                Assert.True(config.GalleryHideCreatorSideButtons);
                VPBConfig.ReloadFromDisk();
                Assert.False(VPBConfig.Instance.GalleryHideCreatorSideButtons);
                Assert.True(VPBConfig.Instance.IsGalleryUserTagFilterIsolate());
                Assert.True(VPBConfig.Instance.GalleryGroupUserTagsByCategory);
            }
        }

        [Fact]
        public void SidebarChoicePersistsAndAnUnsavedSettingsEditDoesNotOverwriteIt()
        {
            using (new TempInstall("user-tag-combine"))
            {
                VPBConfig.Instance.SetGalleryUserTagFilterCombineMode("All", true);
                VPBConfig.ReloadFromDisk();
                Assert.True(VPBConfig.Instance.IsGalleryUserTagFilterIsolate());
                VPBConfig.Instance.SetGalleryUserTagFilterCombineMode("Any", false);
                Assert.False(VPBConfig.Instance.IsGalleryUserTagFilterIsolate());
                VPBConfig.ReloadFromDisk();
                Assert.True(VPBConfig.Instance.IsGalleryUserTagFilterIsolate());
            }
        }

        [Fact]
        public void MatchingAnyOrAllKeepsExclusionsIndependent()
        {
            using (new TempInstall("user-tag-filter"))
            {
                const string group = "Scenes", uid = "Example.Test.1", path = "Saves/scene/test.json";
                var wanted = new HashSet<string> { "warm", "portrait" };
                Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagsToRow(group, uid, path, new[] { "warm" }, out _));
                Assert.True(VpbLocalDatabase.TryGalleryRowMatchesUserTags(group, uid, path, wanted, false));
                Assert.False(VpbLocalDatabase.TryGalleryRowMatchesUserTags(group, uid, path, wanted, true));
                Assert.False(VpbLocalDatabase.TryGalleryRowHasNoneOfUserTags(group, uid, path, wanted));
                Assert.True(VpbLocalDatabase.TryAssignGalleryUserTagsToRow(group, uid, path, new[] { "portrait" }, out _));
                Assert.True(VpbLocalDatabase.TryGalleryRowMatchesUserTags(group, uid, path, wanted, true));
            }
        }
    }
}
