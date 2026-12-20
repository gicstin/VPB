using System;
using System.Diagnostics;
using VamMcpToolkit;
using VPB.src.util;

namespace VPB
{
    /// <summary>
    /// A read too slow for one MCP call (VPB does it on the main thread behind a progress overlay; an MCP
    /// call may wait seconds, and vam-mcp quarantines a plugin that stalls VaM). The slow half runs on a
    /// worker, the main-thread half when the result is first asked for, and the result is kept while its
    /// key (e.g. VaM's package refresh time) is unchanged. Poll is called from the main thread only.
    /// </summary>
    internal sealed class VpbMcpBackground<TWork, TResult> where TWork : class where TResult : class
    {
        private readonly string m_Name;
        private readonly Func<TWork> m_Work;
        private readonly Func<TWork, TResult> m_Finish;
        private readonly Func<long> m_Key;
        private readonly object m_Lock = new object();
        private bool m_Running;
        private long m_StartKey;
        private TWork m_Done;
        private string m_Error;
        private TResult m_Result;
        private long m_ResultKey;
        private Stopwatch m_Watch;

        private readonly long m_MaxAgeMs;
        private long m_ResultAtMs;
        private bool m_HasResultAt;
        // Bumped by Reset: a worker started before it never publishes.
        private int m_Generation;

        /// <param name="maxAgeMs">0: kept while the key holds; otherwise also redone once older than this.</param>
        internal VpbMcpBackground(string name, Func<TWork> work, Func<TWork, TResult> finish, Func<long> key, long maxAgeMs = 0)
        {
            m_Name = name;
            m_Work = work;
            m_Finish = finish;
            m_Key = key;
            m_MaxAgeMs = maxAgeMs;
        }

        private bool Fresh { get { return m_MaxAgeMs <= 0 || (m_HasResultAt && VpbMcpWorker.Clock() - m_ResultAtMs < m_MaxAgeMs); } }

        /// <summary>Seconds since the kept result was made (0 when there is none).</summary>
        internal int AgeSec { get { lock (m_Lock) return m_HasResultAt ? (int)((VpbMcpWorker.Clock() - m_ResultAtMs) / 1000) : 0; } }

        /// <summary>A worker is queued or running (it may not have started its work yet).</summary>
        internal bool Running { get { lock (m_Lock) return m_Running; } }

        /// <summary>The kept result, if any (a caller may edit it, e.g. drop what it moved).</summary>
        internal TResult Kept { get { lock (m_Lock) return m_Result; } }

        /// <summary>Forget everything (tests; a running worker's result is then dropped as stale).</summary>
        internal void Reset()
        {
            lock (m_Lock)
            {
                m_Running = false;
                m_Done = null;
                m_Error = null;
                m_Result = null;
                m_StartKey = long.MinValue;
                m_ResultKey = long.MinValue;
                m_HasResultAt = false;
                m_Generation++;
            }
        }

        /// <summary>
        /// The current result, or null while one is being made (one is started when none is current).
        /// error is set once when the worker threw.
        /// </summary>
        internal TResult Poll(out string error)
        {
            long now = m_Key();
            int generation;
            lock (m_Lock)
            {
                TResult ready = TakeFinished(now, out error);
                if (ready != null || error != null) return ready;
                if (m_Running) return null;
                generation = m_Generation;
                m_Running = true;
                m_StartKey = now;
                m_Watch = Stopwatch.StartNew();
            }
            VpbMcpWorker.Start(() =>
            {
                TWork done = null;
                string err = null;
                try { done = m_Work(); }
                catch (Exception ex) { err = ex.Message; }
                lock (m_Lock)
                {
                    if (!m_Running || generation != m_Generation) return; // Reset while it ran
                    m_Done = done;
                    m_Error = err;
                    m_Running = false;
                }
            });
            lock (m_Lock) return TakeFinished(now, out error);
        }

        /// <summary>Under m_Lock: the kept result if current, else a finished worker's, finished here.</summary>
        private TResult TakeFinished(long now, out string error)
        {
            error = null;
            if (m_Result != null && m_ResultKey == now && Fresh) return m_Result;
            if (m_Error != null)
            {
                error = m_Error;
                m_Error = null;
                m_Done = null;
                return null;
            }
            if (m_Done == null || m_Running) return null;
            TWork done = m_Done;
            m_Done = null;
            if (m_StartKey != now) return null; // the key changed while it ran: the caller starts another
            m_Result = m_Finish(done);
            m_ResultKey = now;
            m_ResultAtMs = VpbMcpWorker.Clock();
            m_HasResultAt = true;
            VPBLogger.Perf.LogInfo("[VPB] MCP " + m_Name + " done in " + (m_Watch != null ? m_Watch.ElapsedMilliseconds : 0)
                + " ms (off the main thread)");
            return m_Result;
        }
    }

    /// <summary>The worker seam shared by every VpbMcpBackground (tests run work at once).</summary>
    internal static class VpbMcpWorker
    {
        internal static readonly Action<Action> Pool = work => System.Threading.ThreadPool.QueueUserWorkItem(_ => work());
        internal static Action<Action> Start = Pool;
        /// <summary>Milliseconds on a monotonic clock (a seam: tests move it).</summary>
        internal static readonly Func<long> Monotonic = () => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;
        internal static Func<long> Clock = Monotonic;
    }

    /// <summary>A job that polls a background read until it is ready or WaitMs passes, then answers pending.</summary>
    internal sealed class VpbMcpPollJob<T> : VamMcpTools.Job where T : class
    {
        internal delegate T PollFn(out string error);

        private readonly PollFn m_Poll;
        private readonly Func<T, VamMcpTools.Result> m_Done;
        private readonly string m_What;
        private readonly string m_PendingNote;
        private readonly int m_WaitMs;
        private readonly Action<SimpleJSON.JSONClass> m_AddToPending;
        private Stopwatch m_Watch;

        /// <param name="addToPending">Adds live state (read each call, never kept) to a pending answer.</param>
        internal VpbMcpPollJob(PollFn poll, Func<T, VamMcpTools.Result> done, string what, string pendingNote, int waitMs,
            Action<SimpleJSON.JSONClass> addToPending = null)
        {
            m_AddToPending = addToPending;
            m_Poll = poll;
            m_Done = done;
            m_What = what;
            m_PendingNote = pendingNote;
            m_WaitMs = waitMs;
        }

        /// <summary>Bounded by WaitMs, not by frames.</summary>
        public override int MaxSteps { get { return int.MaxValue; } }

        public override VamMcpTools.Result Step()
        {
            if (m_Watch == null) m_Watch = Stopwatch.StartNew();
            string error;
            T ready = m_Poll(out error);
            if (error != null) return VamMcpTools.Error(m_What + " failed: " + error);
            if (ready != null) return m_Done(ready);
            if (m_Watch.ElapsedMilliseconds < m_WaitMs) return null;
            var c = new SimpleJSON.JSONClass();
            c["pending"].AsBool = true;
            c["note"] = m_PendingNote;
            if (m_AddToPending != null) m_AddToPending(c);
            return VamMcpTools.Ok(c);
        }
    }
}
