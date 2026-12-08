using BepInEx.Configuration;
using BepInEx.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace VPB.src.util
{
    public enum VPBModule
    {
        Main = 0,
        Config,
        Files,
        Gallery,
        Hub,
        Zstd,
        Hooks,
        Perf,
        Custom,
    }

    public class VPBLogger
    {
        public static readonly LogLevel GlobalLogLevels = LogLevel.Fatal | LogLevel.Error | LogLevel.Warning | LogLevel.Message | LogLevel.Info;

        private static Dictionary<VPBModule, VPBLogSource> _instances = new Dictionary<VPBModule, VPBLogSource>();

        public static VPBLogSource Main = GetInstance(VPBModule.Main);
        public static VPBLogSource Config = GetInstance(VPBModule.Config);
        public static VPBLogSource Files = GetInstance(VPBModule.Files);
        public static VPBLogSource Gallery = GetInstance(VPBModule.Gallery);
        public static VPBLogSource Hub = GetInstance(VPBModule.Hub);
        public static VPBLogSource Zstd = GetInstance(VPBModule.Zstd);
        public static VPBLogSource Hooks = GetInstance(VPBModule.Hooks);
        public static VPBLogSource Perf = GetInstance(VPBModule.Perf);
        private static VPBLogSource _oneShotInstance = GetInstance(VPBModule.Custom);

        public static VPBLogSource GetInstance(VPBModule module, bool defaultShowInGame = true)
        {
            if (!_instances.TryGetValue(module, out VPBLogSource instance))
            {
                instance = new VPBLogSource(module, defaultShowInGame);
                Logger.Sources.Add(instance);
                _instances[module] = instance;
            }
            return instance;
        }

        public static VPBLogSource OneShot(string name, bool showInGame = true)
        {
            _oneShotInstance.OverrideSourceName = name;
            return _oneShotInstance;
        }

        private static VPBInGameLogListener _inGameLogger = new VPBInGameLogListener();

        private static string _sessionDirectory;

        public static string SessionDirectory
        {
            get
            {
                if (_sessionDirectory == null)
                {
                    try { _sessionDirectory = Path.Combine(BepInEx.Paths.BepInExRootPath, "VPB/logs"); }
                    catch { _sessionDirectory = ""; }
                }
                return _sessionDirectory;
            }
        }

        public static string SessionFileName
        {
            get
            {
                string path = SessionFilePath;
                if (string.IsNullOrEmpty(path)) return "";
                try { return Path.GetFileName(path); }
                catch { return ""; }
            }
        }

        public static string SessionFilePath
        {
            get
            {
                var session = _session;
                if (session == null || string.IsNullOrEmpty(session.FilePath)) return "";
                return session.FilePath;
            }
        }

        private static bool _IsInit = false;
        private static readonly VpbLogRepeatGovernor Repeats = new VpbLogRepeatGovernor();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly string SessionName = VpbSessionLog.NewSessionName();
        private static volatile VpbSessionLog _session;
        private static double _nextPoll;
        private static double _nextStatistics;
        public static volatile bool Verbose;

        internal static void Dispatch(VPBLogEventArgs args)
        {
            // Fatal and explicit verbose output must never be hidden by repeat suppression.
            if (!Verbose && (args.Level & LogLevel.Fatal) == 0)
            {
                var key = new VpbLogRepeatGovernor.Key
                {
                    Source = args.DisplaySourceName, Message = args.Data == null ? "" : args.Data.ToString(),
                    Level = (int)args.Level, ShowInGame = args.ShowInGame
                };
                long summary;
                bool emit = Repeats.Accept(key, Clock.Elapsed.TotalSeconds, out summary);
                if (summary != 0) EmitRepeatSummary(key, summary);
                if (!emit) return;
            }
            args.Source.Emit(args);
        }

        private static void EmitRepeatSummary(VpbLogRepeatGovernor.Key key, long count)
        {
            string text = count < 0 ? "REPEAT suppressing further copies for 30s: "
                : "REPEAT suppressed=" + count + ": ";
            Main.Emit(new VPBLogEventArgs(text + key.Message, (LogLevel)key.Level, Main, false, key.Source));
        }

        internal static void Poll()
        {
            _inGameLogger.Drain();
            double now = Clock.Elapsed.TotalSeconds;
            if (now < _nextPoll) return;
            _nextPoll = now + 1;
            RefreshOptions();
            VpbRuntimeHealth.Poll();
            if (now >= _nextStatistics)
            {
                _nextStatistics = now + 30;
                LogUtil.LogPerfSummary("periodic");
            }
            foreach (var entry in Repeats.Flush(now, false))
                EmitRepeatSummary(entry.Key, entry.Count - VpbLogRepeatGovernor.Copies);
            var session = _session;
            string error = session == null ? null : session.TakeError();
            if (error != null) Main.LogWarning(error, false);
        }

        internal static void RefreshOptions()
        {
            var entry = Settings.Instance.VerboseLogging;
            Verbose = entry != null && entry.Value;
        }

        internal static void Flush()
        {
            foreach (var entry in Repeats.Flush(Clock.Elapsed.TotalSeconds, true))
                EmitRepeatSummary(entry.Key, entry.Count - VpbLogRepeatGovernor.Copies);
            _inGameLogger.Drain(true);
            var session = _session;
            if (session != null) session.Flush();
        }

        internal static void WriteSession(VPBLogEventArgs args)
        {
            var session = _session;
            if (session != null)
                session.Write(args.ToString(), (args.Level & (LogLevel.Fatal | LogLevel.Error)) != 0);
        }

        public static void Init()
        {
            if (_IsInit) return;
            _inGameLogger.SetMainThread();
            _IsInit = true;
            _session = new VpbSessionLog(SessionDirectory, SessionName);
            foreach (var logger in _instances.Values)
                if (!Logger.Sources.Contains(logger)) Logger.Sources.Add(logger);
            Main.LogInfo("Setting up VPB loggers");
            Logger.Listeners.Add(_inGameLogger);
            VpbRuntimeHealth.Start();
        }

        public static void Destroy()
        {
            VpbRuntimeHealth.Stop();
            _IsInit = false;
            Main.LogInfo("Cleaning up VPB loggers");
            LogUtil.LogPerfSummary("teardown");
            Flush();
            var session = _session;
            if (session != null) session.Dispose();
            _session = null;
            Logger.Listeners.Remove(_inGameLogger);
            if (_oneShotInstance != null) Logger.Sources.Remove(_oneShotInstance);
            foreach (var logger in _instances.Values)
            {
                Logger.Sources.Remove(logger);
            }
        }
    }

    public class VPBLogSource : ILogSource, IDisposable
    {
        public string SourceName { get; }

        public string OverrideSourceName = null;

        public bool ShowInGame;

        public event EventHandler<LogEventArgs> LogEvent;

        public LogLevel OverrideLogLevels = LogLevel.None;

        public VPBLogSource(VPBModule module, bool showInGame = true)
        {
            SourceName = module == VPBModule.Main ? "VPB" : ("VPB." + module.ToString());
            ShowInGame = showInGame;
        }

        public VPBLogSource(string name, bool showInGame = true)
        {
            SourceName = name;
            ShowInGame = showInGame;
        }

        public void Log(LogLevel level, object data, bool showInGame)
        {
            if ((level & (VPBLogger.GlobalLogLevels | OverrideLogLevels)) == LogLevel.None) return;
            var args = new VPBLogEventArgs(data, level, this, showInGame);
            VPBLogger.Dispatch(args);
        }

        internal void Emit(VPBLogEventArgs args)
        {
            VPBLogger.WriteSession(args);
            this.LogEvent?.Invoke(this, args);
        }

        public void LogFatal(object data, bool showInGame = true)
        {
            Log(LogLevel.Fatal, data, showInGame);
        }

        public void LogError(object data, bool showInGame = true)
        {
            Log(LogLevel.Error, data, showInGame);
        }

        public void LogWarning(object data, bool showInGame = true)
        {
            Log(LogLevel.Warning, data, showInGame);
        }

        public void LogMessage(object data, bool showInGame = true)
        {
            Log(LogLevel.Message, data, showInGame);
        }

        public void LogInfo(object data, bool showInGame = false)
        {
            Log(LogLevel.Info, data, showInGame);
        }

        /// <summary>Log a message for debugging</summary>
        public void LogDebug(object data, bool showInGame = false)
        {
            Log(LogLevel.Debug, data, showInGame);
        }

        public void Dispose()
        {
        }
    }

    public class VPBInGameLogListener : ILogListener, IDisposable
    {
        public static LogLevel LogToErrorLog = LogLevel.Fatal | LogLevel.Error;
        internal const int PendingCapacity = 256;
        private readonly object gate = new object();
        private readonly Queue<VPBLogEventArgs> pending = new Queue<VPBLogEventArgs>();
        private readonly Func<bool> ready;
        private readonly Action<VPBLogEventArgs, bool> display;
        private readonly Action<long> reportOverflow;
        private volatile int mainThreadId = -1;
        private long omitted;
        private bool draining;

        public VPBInGameLogListener() : this(IsGameReady, Display, null) { }

        internal VPBInGameLogListener(Func<bool> ready, Action<VPBLogEventArgs, bool> display, Action<long> reportOverflow)
        {
            this.ready = ready;
            this.display = display;
            this.reportOverflow = reportOverflow ?? ReportOverflow;
        }

        internal void SetMainThread()
        {
            mainThreadId = Thread.CurrentThread.ManagedThreadId;
        }

        public void LogEvent(object sender, LogEventArgs eventArgs)
        {
            var entry = eventArgs as VPBLogEventArgs;
            if (entry == null || !entry.ShowInGame) return;
            lock (gate)
            {
                if (pending.Count < PendingCapacity) pending.Enqueue(entry);
                else omitted++;
            }
            Drain();
        }

        internal void Drain(bool all = false)
        {
            if (Thread.CurrentThread.ManagedThreadId != mainThreadId || draining || !ready()) return;
            draining = true;
            try
            {
                int count;
                lock (gate) count = all ? pending.Count : Math.Min(32, pending.Count);
                for (int i = 0; i < count && ready(); i++)
                {
                    VPBLogEventArgs entry;
                    lock (gate) entry = pending.Dequeue();
                    bool splash = entry.Source.SourceName != "VPB.Perf"
                        || (entry.Level & (LogLevel.Warning | LogLevel.Error | LogLevel.Fatal)) != LogLevel.None;
                    display(entry, splash);
                }
                if (!ready()) return;
                long countOmitted;
                lock (gate)
                {
                    countOmitted = omitted;
                    omitted = 0;
                }
                if (countOmitted != 0) reportOverflow(countOmitted);
            }
            finally { draining = false; }
        }

        private static bool IsGameReady()
        {
            return SuperController.singleton != null;
        }

        private static void Display(VPBLogEventArgs entry, bool splash)
        {
            if ((entry.Level & LogToErrorLog) != LogLevel.None)
                SuperController.singleton.Error(entry.ToString(), logToFile: false, splash: splash);
            else
                SuperController.singleton.Message(entry.ToString(), logToFile: false, splash: splash);
        }

        private void ReportOverflow(long count)
        {
            string message = "In-game log backlog omitted " + count + " entries; full messages were also sent to the VPB session log.";
            var notice = new VPBLogEventArgs(message, LogLevel.Warning, VPBLogger.Main, false);
            VPBLogger.Main.Emit(notice);
            display(notice, false);
        }

        public void Dispose()
        {
            Drain(true);
        }
    }

    public class VPBLogEventArgs : LogEventArgs
    {
        public new VPBLogSource Source { get; protected set; }
        public bool ShowInGame { get; }
        internal string DisplaySourceName { get; }
        private readonly DateTime timestamp = DateTime.UtcNow;
        public VPBLogEventArgs(object data, LogLevel level, VPBLogSource source, bool showInGame, string displaySourceName = null) : base(data, level, source)
        {
            Source = source;
            ShowInGame = showInGame;
            DisplaySourceName = displaySourceName ?? source.OverrideSourceName ?? source.SourceName;
        }

        public override string ToString()
        {
            return $"[{Level,-7}:{DisplaySourceName,10}] {timestamp.ToString("o")} {Data}";
        }
    }
}
