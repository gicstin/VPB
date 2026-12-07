using System.Collections.Generic;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class SceneTargetRefreshScheduleTests
    {
        public SceneTargetRefreshScheduleTests(VamFixture vam) { }

        [Fact]
        public void AtomBurstsShareOneBoundedRefreshSequence()
        {
            var schedule = new SceneTargetRefreshSchedule();
            for (int i = 0; i < 100; i++)
            {
                schedule.Request();
                Assert.False(schedule.Tick(true), "Targets refreshed before the scene finished loading.");
            }

            var refreshedFrames = new List<int>();
            for (int frame = 1; frame <= 30; frame++)
                if (schedule.Tick(false)) refreshedFrames.Add(frame);

            Assert.Equal(new[] { 5, 8, 11, 14 }, refreshedFrames);
            Assert.False(schedule.HasPending, "A completed scene kept scheduling target rebuilds.");
        }

        [Fact]
        public void LongLoadsNeverReleaseIntermediateTargetRefreshes()
        {
            var schedule = new SceneTargetRefreshSchedule();
            schedule.Request();
            for (int i = 0; i < 10000; i++)
                Assert.False(schedule.Tick(true), "A long load rebuilt targets from an incomplete scene.");

            Assert.True(schedule.HasPending, "Waiting for a long load lost its final target refresh.");
            for (int i = 0; i < 4; i++) Assert.False(schedule.Tick(false));
            Assert.True(schedule.Tick(false), "Targets did not refresh after loading ended.");
        }

        [Fact]
        public void LateAtomRequestsExtendOnePendingSequence()
        {
            var schedule = new SceneTargetRefreshSchedule();
            schedule.Request();
            for (int i = 0; i < 4; i++) Assert.False(schedule.Tick(false));
            Assert.True(schedule.Tick(false));
            schedule.Request();
            schedule.Request();

            int refreshes = 0;
            for (int i = 0; i < 30; i++)
                if (schedule.Tick(false)) refreshes++;

            Assert.Equal(4, refreshes);
            Assert.False(schedule.HasPending, "Late atoms left duplicate refresh sequences running.");
        }

        [Fact]
        public void AnotherLoadPausesPendingRetriesAndOrdinaryAddsCanRestart()
        {
            var schedule = new SceneTargetRefreshSchedule();
            schedule.Request();
            for (int i = 0; i < 5; i++) schedule.Tick(false);
            for (int i = 0; i < 100; i++) Assert.False(schedule.Tick(true));
            schedule.Request();
            for (int i = 0; i < 4; i++) Assert.False(schedule.Tick(false));
            Assert.True(schedule.Tick(false));
            for (int i = 0; i < 20; i++) schedule.Tick(false);
            Assert.False(schedule.HasPending);

            schedule.Request();
            for (int i = 0; i < 4; i++) Assert.False(schedule.Tick(false));
            Assert.True(schedule.Tick(false), "Adding an atom after a completed load failed to refresh targets.");
        }
    }
}
