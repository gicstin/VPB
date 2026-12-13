using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.XR;
using VPB.src.util;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace VPB
{
    // Real frame rate from frames counted over a wall-clock window (Time.realtimeSinceStartup).
    static class VpbFrameRate
    {
        public static float Current { get; private set; }

        const float WindowSeconds = 0.5f;
        static int _frames;
        static float _windowStart;
        static bool _inited;
        static readonly FrameWindow _diagnostics = new FrameWindow();
        static long _lastFrame;
        static long _reportStarted;
        static string _phase;
        static double _budgetMs;
        static bool _diagnosticFailed;

        public static void Tick()
        {
            try { TickDiagnostics(); }
            catch (Exception ex)
            {
                _diagnosticFailed = true;
                try { VPBLogger.Perf.LogWarning("[VPB.Perf] frame diagnostics stopped for this diagnostic session: " + ex, showInGame: true); }
                catch { }
            }
            float now = Time.realtimeSinceStartup;
            if (!_inited)
            {
                _inited = true;
                _windowStart = now;
                _frames = 0;
                return;
            }

            _frames++;
            float elapsed = now - _windowStart;
            if (elapsed >= WindowSeconds)
            {
                Current = _frames / elapsed;
                _frames = 0;
                _windowStart = now;
            }
        }

        static void TickDiagnostics()
        {
            if (!VpbPerfDiag.CachedEnabled)
            {
                if (_lastFrame == 0 && !_diagnosticFailed) return;
                _lastFrame = 0;
                _diagnostics.Reset();
                _diagnosticFailed = false;
                return;
            }
            if (_diagnosticFailed) return;
            long now = Stopwatch.GetTimestamp();
            string phase = !LogUtil.IsStartupReadyLogged() ? "startup" : LogUtil.IsSceneLoading() ? "loading" : "session";
            if (_lastFrame == 0)
            {
                _lastFrame = _reportStarted = now;
                _phase = phase;
                VPBLogger.Perf.LogMessage("[VPB.Perf] environment unity=" + Application.unityVersion
                    + " cpu=" + SystemInfo.processorType + " logical_cores=" + SystemInfo.processorCount
                    + " ram_mb=" + SystemInfo.systemMemorySize + " gpu=" + SystemInfo.graphicsDeviceName
                    + " vram_mb=" + SystemInfo.graphicsMemorySize + " vsync=" + QualitySettings.vSyncCount
                    + " target_fps=" + Application.targetFrameRate, showInGame: true);
                UpdateVrBudget();
                return;
            }
            _diagnostics.Add((now - _lastFrame) * 1000d / Stopwatch.Frequency, _budgetMs);
            _lastFrame = now;
            if (_diagnostics.Count == 0 || (phase == _phase && now - _reportStarted < Stopwatch.Frequency * 5 && !_diagnostics.Full)) return;
            bool vr = XrUtils.IsVrActive();
            string gpuMs = "n/a";
            string dropped = "n/a";
            string hz = "n/a";
            try
            {
                if (vr)
                {
                    float gpu;
                    if (XRStats.TryGetGPUTimeLastFrame(out gpu) && gpu >= 0 && !float.IsInfinity(gpu))
                        gpuMs = (gpu * 1000d).ToString("0.00", CultureInfo.InvariantCulture);
                    int count;
                    if (XRStats.TryGetDroppedFrameCount(out count))
                        dropped = count.ToString(CultureInfo.InvariantCulture);
                    if (_budgetMs > 0) hz = (1000d / _budgetMs).ToString("0.0", CultureInfo.InvariantCulture);
                }
            }
            catch { }
            VPBLogger.Perf.LogMessage(string.Format(CultureInfo.InvariantCulture,
                "[VPB.Perf] frames phase={0} mode={1} samples={2} wall_fps={3:0.0} mean_ms={4:0.00} p95_ms={5:0.00} p99_ms={6:0.00} max_ms={7:0.00} over33={8} over50={9} over100={10} vr_hz={11} over_vr_budget={12} gpu_last_ms={13} xr_dropped_last={14}; frame intervals include waits; XR readings are snapshots",
                _phase, vr ? "VR" : "desktop", _diagnostics.Count, 1000d * _diagnostics.Count / _diagnostics.TotalMs,
                _diagnostics.TotalMs / _diagnostics.Count, _diagnostics.Percentile(0.95), _diagnostics.Percentile(0.99),
                _diagnostics.MaxMs, _diagnostics.Over33, _diagnostics.Over50, _diagnostics.Over100, hz,
                _budgetMs > 0 ? _diagnostics.OverBudget.ToString(CultureInfo.InvariantCulture) : "n/a", gpuMs, dropped), showInGame: true);
            _diagnostics.Reset();
            _reportStarted = now;
            _phase = phase;
            UpdateVrBudget();
        }

        static void UpdateVrBudget()
        {
            _budgetMs = 0;
            try
            {
                if (!XrUtils.IsVrActive()) return;
                float hz = XRDevice.refreshRate;
                if (hz > 0) _budgetMs = 1000d / hz;
            }
            catch { }
        }

        internal sealed class FrameWindow
        {
            readonly double[] samples = new double[8192];
            internal int Count;
            internal double TotalMs;
            internal double MaxMs;
            internal int Over33, Over50, Over100, OverBudget;
            internal bool Full { get { return Count == samples.Length; } }

            internal void Add(double ms, double budgetMs)
            {
                if (Full || ms <= 0 || double.IsNaN(ms) || double.IsInfinity(ms)) return;
                samples[Count++] = ms;
                TotalMs += ms;
                MaxMs = Math.Max(MaxMs, ms);
                if (ms > 33) Over33++;
                if (ms > 50) Over50++;
                if (ms > 100) Over100++;
                if (budgetMs > 0 && ms > budgetMs) OverBudget++;
            }

            internal double Percentile(double fraction)
            {
                if (Count == 0) return 0;
                Array.Sort(samples, 0, Count);
                return samples[Math.Max(0, Math.Min(Count - 1, (int)Math.Ceiling(Count * fraction) - 1))];
            }

            internal void Reset()
            {
                Count = Over33 = Over50 = Over100 = OverBudget = 0;
                TotalMs = MaxMs = 0;
            }
        }
    }
}
