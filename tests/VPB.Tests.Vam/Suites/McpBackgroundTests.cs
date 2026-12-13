using System;
using System.Collections.Generic;
using Xunit;

namespace VPB.Tests
{
    /// <summary>VpbMcpBackground: a slow read on a worker, kept while its key holds and for maxAgeMs.</summary>
    [Collection(VamCollection.Name)]
    public class McpBackgroundTests : IDisposable
    {
        private readonly List<Action> _held = new List<Action>();
        private long _now = 1000000;
        private int _reads;

        public McpBackgroundTests(VamFixture vam)
        {
            VpbMcpWorker.Start = work => _held.Add(work);
            VpbMcpWorker.Clock = () => _now;
        }

        public void Dispose()
        {
            VpbMcpWorker.Start = VpbMcpWorker.Pool;
            VpbMcpWorker.Clock = VpbMcpWorker.Monotonic;
        }

        private VpbMcpBackground<string, string> Make(long maxAgeMs)
        {
            return new VpbMcpBackground<string, string>("test", () => "read" + (++_reads), r => r, () => 1, maxAgeMs);
        }

        private string Poll(VpbMcpBackground<string, string> b)
        {
            string error;
            string r = b.Poll(out error);
            Assert.Null(error);
            return r;
        }

        [Fact]
        public void A_worker_started_before_a_reset_never_publishes_its_result()
        {
            // Review W2 minor 12: the old worker must not see the new Poll's running flag as its own.
            var b = Make(0);
            Assert.Null(Poll(b));
            Action stale = _held[0];
            b.Reset();
            Assert.Null(Poll(b));
            Action fresh = _held[1];
            stale();
            Assert.Null(Poll(b));
            fresh();
            Assert.Equal("read2", Poll(b));
        }

        [Fact]
        public void The_age_of_the_kept_result_is_reported_in_seconds()
        {
            var b = Make(600000);
            Poll(b);
            _held[0]();
            Assert.Equal("read1", Poll(b));
            _now += 65000;
            Assert.Equal("read1", Poll(b));
            Assert.Equal(65, b.AgeSec);
        }

        [Fact]
        public void A_result_older_than_its_max_age_is_read_again()
        {
            var b = Make(600000);
            Poll(b);
            _held[0]();
            Poll(b);
            _now += 600001;
            Assert.Null(Poll(b));
            Assert.Equal(2, _held.Count);
            _held[1]();
            Assert.Equal("read2", Poll(b));
        }
    }
}
