using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using UnityEngine;

namespace VPB.src.util
{
    internal static class VpbRuntimeHealth
    {
        internal const string Marker = "[VPB.Health]";
        static readonly RuntimeFaultTracker Faults = new RuntimeFaultTracker();
        static bool attached;
        [ThreadStatic] static bool emitting;

        internal static void Start()
        {
            if (attached) return;
            Application.logMessageReceivedThreaded += Capture;
            attached = true;
        }

        internal static void Stop()
        {
            if (!attached) return;
            Application.logMessageReceivedThreaded -= Capture;
            attached = false;
            Faults.Clear();
        }

        static void Capture(string message, string stack, LogType type)
        {
            if (emitting || (type != LogType.Exception && type != LogType.Error && type != LogType.Assert)) return;
            if (message != null && message.IndexOf(Marker, StringComparison.Ordinal) >= 0) return;
            Faults.Capture(message, stack, type.ToString(), Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        }

        internal static void Poll()
        {
            var reports = Faults.Drain(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
            if (reports == null) return;
            emitting = true;
            try
            {
                string context = Context();
                foreach (var report in reports)
                {
                    string text = Marker + " " + report.Kind + " " + report.Identity
                        + " | occurrences=" + report.Count + " window_sec="
                        + report.Seconds.ToString("0.0", CultureInfo.InvariantCulture) + " | " + context;
                    if (report.Kind == "RECURRING_FAILURE")
                        text += " | repeated runtime failure; possible retry loop, CPU cost not measured";
                    VPBLogger.Perf.LogMessage(text, showInGame: true);
                    if (VPBLogger.Verbose && report.Stack != null)
                        VPBLogger.Perf.LogInfo(Marker + " exception context: " + report.Stack, showInGame: true);
                }
            }
            finally { emitting = false; }
        }

        static string Context()
        {
            try
            {
                var sc = SuperController.singleton;
                string phase = !LogUtil.IsStartupReadyLogged() ? "startup"
                    : sc == null ? "unavailable" : sc.isLoading ? "loading"
                    : sc.freezeAnimation ? "paused" : !Application.isFocused ? "background" : "session";
                return "phase=" + phase + " fps=" + VpbFrameRate.Current.ToString("0.0", CultureInfo.InvariantCulture);
            }
            catch { return "phase=unavailable"; }
        }
    }

    internal sealed class CallbackCostWindow
    {
        internal int Frames, SlowFrames;
        internal double TotalMs;
        internal bool Sustained { get { return Frames >= 5 && SlowFrames * 5 >= Frames * 3; } }
        internal void Add(double milliseconds, double budget)
        {
            if (milliseconds < 0 || double.IsNaN(milliseconds) || double.IsInfinity(milliseconds)) return;
            Frames++;
            TotalMs += milliseconds;
            if (milliseconds >= Math.Max(4, budget * .25)) SlowFrames++;
        }
        internal void Reset() { Frames = SlowFrames = 0; TotalMs = 0; }
    }

    internal sealed class RuntimeFaultTracker
    {
        internal const int Capacity = 128;
        internal const int MaxReports = 8;
        readonly object gate = new object();
        readonly Dictionary<string, Fault> faults = new Dictionary<string, Fault>(StringComparer.Ordinal);
        readonly List<string> expired = new List<string>();
        readonly List<Fault> due = new List<Fault>();
        long overflow;

        sealed class Fault
        {
            internal string Identity, Stack;
            internal double First, Last, ReportedAt;
            internal long Count, ReportedCount;
            internal bool Quiet;
        }

        internal sealed class Report
        {
            internal string Kind, Identity, Stack;
            internal long Count;
            internal double Seconds;
        }

        internal void Capture(string message, string stack, string severity, double now)
        {
            stack = Limit(stack, 4096);
            string origin = Origin(stack);
            string callback = Callback(stack);
            string identity = severity + " " + origin + (callback.Length == 0 ? "" : " callback=" + callback)
                + " | " + Limit(message, 1024);
            lock (gate)
            {
                Fault fault;
                if (!faults.TryGetValue(identity, out fault))
                {
                    if (faults.Count >= Capacity) { overflow++; return; }
                    fault = new Fault { Identity = identity, Stack = Limit(stack, 4096), First = now };
                    faults.Add(identity, fault);
                }
                if (fault.Quiet)
                {
                    fault.First = now;
                    fault.Count = fault.ReportedCount = 0;
                    fault.Quiet = false;
                }
                fault.Count++;
                fault.Last = now;
            }
        }

        internal List<Report> Drain(double now)
        {
            lock (gate)
            {
                if (faults.Count == 0 && overflow == 0) return null;
                var reports = new List<Report>();
                if (overflow > 0)
                {
                    reports.Add(new Report { Kind = "CAPTURE_LIMIT", Identity = "Distinct Unity failures exceeded "
                        + Capacity + " identities; inspect VaM's native log for omitted events", Count = overflow });
                    overflow = 0;
                }
                expired.Clear();
                due.Clear();
                foreach (var pair in faults)
                {
                    var f = pair.Value;
                    if (f.ReportedCount > 0 && now - f.Last >= 60) expired.Add(pair.Key);
                    if (f.ReportedCount == 0 || (!f.Quiet && now - f.Last >= 10)
                        || (f.Count > f.ReportedCount && now - f.ReportedAt >= 5))
                        due.Add(f);
                }
                due.Sort(CompareReportPriority);
                foreach (var f in due)
                {
                    if (reports.Count >= MaxReports) break;
                    string kind;
                    if (f.ReportedCount == 0) kind = "UNITY_FAILURE";
                    else if (!f.Quiet && now - f.Last >= 10) { kind = "FAULT_QUIET"; f.Quiet = true; }
                    else kind = f.Count >= 5 ? "RECURRING_FAILURE" : "FAILURE_REPEAT";
                    reports.Add(new Report { Kind = kind, Identity = f.Identity, Count = f.Count,
                        Seconds = Math.Max(0, f.Last - f.First),
                        Stack = f.ReportedCount == 0 ? f.Stack : null });
                    f.ReportedCount = f.Count;
                    f.ReportedAt = now;
                }
                foreach (string key in expired) faults.Remove(key);
                return reports.Count == 0 ? null : reports;
            }
        }

        static int CompareReportPriority(Fault a, Fault b)
        {
            int reported = (a.ReportedCount != 0).CompareTo(b.ReportedCount != 0);
            if (reported != 0) return reported;
            int time = a.ReportedAt.CompareTo(b.ReportedAt);
            return time != 0 ? time : string.CompareOrdinal(a.Identity, b.Identity);
        }

        internal void Clear()
        {
            lock (gate) { faults.Clear(); expired.Clear(); due.Clear(); overflow = 0; }
        }

        internal static string Origin(string stack)
        {
            if (string.IsNullOrEmpty(stack)) return "<no stack>";
            int start = 0;
            while (start < stack.Length)
            {
                int end = stack.IndexOf('\n', start);
                if (end < 0) end = stack.Length;
                string line = stack.Substring(start, Math.Min(end - start, 512)).Trim();
                if (line.Length != 0 && !line.StartsWith("UnityEngine.Debug", StringComparison.Ordinal))
                {
                    int suffix = line.IndexOf(" <IL", StringComparison.Ordinal);
                    if (suffix < 0) suffix = line.IndexOf(" (at ", StringComparison.Ordinal);
                    return suffix < 0 ? line : line.Substring(0, suffix);
                }
                start = end + 1;
            }
            return "<no stack>";
        }

        internal static string Callback(string stack)
        {
            if (string.IsNullOrEmpty(stack)) return "";
            if (stack.IndexOf(".FixedUpdate", StringComparison.Ordinal) >= 0
                || stack.IndexOf(":FixedUpdate", StringComparison.Ordinal) >= 0) return "FixedUpdate";
            if (stack.IndexOf(".LateUpdate", StringComparison.Ordinal) >= 0
                || stack.IndexOf(":LateUpdate", StringComparison.Ordinal) >= 0) return "LateUpdate";
            if (stack.IndexOf(".Update", StringComparison.Ordinal) >= 0
                || stack.IndexOf(":Update", StringComparison.Ordinal) >= 0) return "Update";
            return "";
        }

        static string Limit(string value, int length)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value.Length <= length ? value : value.Substring(0, length) + " [truncated]";
        }
    }
}
