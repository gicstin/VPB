using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;
using VPB.src.util;

namespace VPB
{
    internal static class VamFrameAttributionProfiler
    {
        internal static bool Enabled;
        internal static int ReportFrameMs = 250;
        internal static int MaxPatchedMethods = 6000;

        internal static int PatchedCount;
        internal static int PatchFailures;
        internal static int NativeCallSkips;
        internal static int IteratorSkips;
        internal static int EmptyBodySkips;
        internal static int LargeBodySkips;
        internal static int MaxInstrumentIlBytes = 12000;
        internal static long PatchBudgetMsPerFrame = 6;

        const int TopPerFrame = 6;
        const int TopPerLoad = 12;

        static readonly List<string> s_SlotNames = new List<string>(1024);
        static long[] s_SlotTicks = new long[1024];
        static long[] s_SlotCalls = new long[1024];
        static long[] s_SlotFailures = new long[1024];
        static int s_Epoch;
        static bool s_Session;
        static long s_NextSession, s_SessionStarted, s_NextAssemblyScan;
        static double s_SessionBudget;
        static readonly HashSet<Assembly> s_SeenAssemblies = new HashSet<Assembly>();
        static readonly List<CallbackCostWindow> s_SessionCosts = new List<CallbackCostWindow>();

        static long[] s_FrameBaseline = new long[1024];
        static readonly Dictionary<MethodBase, int> s_SlotOf = new Dictionary<MethodBase, int>();

        static long s_GetTypesTicks;
        static long s_LookupTicks;
        static long s_NativeScanTicks;
        static long s_PatchTicks;
        static int s_FastScanFallbacks;
        static readonly Dictionary<string, PatchCost> s_AssemblyCosts = new Dictionary<string, PatchCost>();
        static readonly List<PatchCandidateInfo> s_Pending = new List<PatchCandidateInfo>();
        static readonly HashSet<MethodBase> s_Queued = new HashSet<MethodBase>();
        static readonly List<string> s_LargeSkips = new List<string>();
        static int s_PendingNext;
        static int s_PumpFrames;
        static long s_PumpStartedAt;
        static Harmony s_Harmony;

        internal sealed class PatchCandidateInfo
        {
            public MethodInfo Method;
            public string Label;
            public int IlLength;
            public string AssemblyName;
            public int AssemblyRank;
        }
        static readonly List<PatchCost> s_SlowestPatches = new List<PatchCost>();
        const int SlowestPatchesShown = 8;

        sealed class PatchCost
        {
            public string Label;
            public long Ticks;
            public int Count;
        }

        static bool s_Armed;
        static long s_FrameStart;
        static readonly StringBuilder s_Sb = new StringBuilder(256);

        public static void Apply(Harmony harmony)
        {
            if (harmony == null || !Enabled) return;
            s_Harmony = harmony;
            var sw = Stopwatch.StartNew();
            try
            {
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!IsCandidateAssembly(asm)) continue;
                    s_SeenAssemblies.Add(asm);
                    CollectAssembly(asm);
                    if (PatchedCount + PendingCount >= MaxPatchedMethods) break;
                }
            }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogWarning("Frame attribution scan aborted: " + ex, showInGame: true);
            }
            s_Pending.Sort(ComparePatchOrder);
            sw.Stop();
            VPBLogger.Perf.LogMessage("[VPB.Perf] frame attribution queued: candidates=" + s_Pending.Count
                + " skipped_native_calls=" + NativeCallSkips + " skipped_iterators=" + IteratorSkips
                + " skipped_empty=" + EmptyBodySkips + " skipped_large=" + LargeBodySkips
                + " in " + sw.ElapsedMilliseconds + "ms | patching runs " + PatchBudgetMsPerFrame
                + "ms per frame after startup, paused during scene loads" + LargeSkipList(), showInGame: true);
        }

        internal static int PendingCount { get { return s_Pending.Count - s_PendingNext; } }
        internal static bool Initialized { get { return s_Harmony != null; } }
        internal static bool Recording { get { return Enabled && s_Armed; } }

        public static void PumpPendingPatches()
        {
            if (!Enabled || s_Harmony == null) return;
            if (!LogUtil.IsStartupReadyLogged() || LogUtil.IsSceneLoading()) return;

            long now = Stopwatch.GetTimestamp();
            if (!s_Armed && now >= s_NextAssemblyScan && PatchedCount < MaxPatchedMethods)
            {
                s_NextAssemblyScan = now + Stopwatch.Frequency * 30;
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    if (IsCandidateAssembly(assembly) && s_SeenAssemblies.Add(assembly)) CollectAssembly(assembly);
            }
            if (s_PendingNext >= s_Pending.Count) return;
            s_NextSession = now + Stopwatch.Frequency * 5;

            if (s_PumpStartedAt == 0L) s_PumpStartedAt = Stopwatch.GetTimestamp();
            s_PumpFrames++;
            long frameStarted = Stopwatch.GetTimestamp();
            long budgetTicks = PatchBudgetMsPerFrame * Stopwatch.Frequency / 1000L;
            do
            {
                PatchCandidate(s_Harmony, s_Pending[s_PendingNext++]);
            }
            while (s_PendingNext < s_Pending.Count && Stopwatch.GetTimestamp() - frameStarted < budgetTicks);

            if (s_PendingNext < s_Pending.Count) return;
            long wallTicks = Stopwatch.GetTimestamp() - s_PumpStartedAt;
            VPBLogger.Perf.LogMessage("[VPB.Perf] frame attribution patching complete: patched=" + PatchedCount
                + " failed=" + PatchFailures + " frames=" + s_PumpFrames
                + " wall=" + TicksToMs(wallTicks) + "ms | " + PhaseBreakdown(), showInGame: true);
            s_Pending.Clear();
            s_PendingNext = 0;
        }

        internal static int ComparePatchOrder(PatchCandidateInfo a, PatchCandidateInfo b)
        {
            int byAssembly = a.AssemblyRank.CompareTo(b.AssemblyRank);
            if (byAssembly != 0) return byAssembly;
            return a.IlLength.CompareTo(b.IlLength);
        }

        internal static int AssemblyRank(string name)
        {
            if (name == "Assembly-CSharp") return 0;
            if (name == "VPB") return 2;
            return 1;
        }

        static string LargeSkipList()
        {
            if (s_LargeSkips.Count == 0) return "";
            var sb = new StringBuilder(128);
            sb.Append(" | skipped_large_methods=");
            for (int i = 0; i < s_LargeSkips.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(s_LargeSkips[i]);
            }
            return sb.ToString();
        }

        static string PhaseBreakdown()
        {
            var sb = new StringBuilder(256);
            sb.Append("get_types=").Append(TicksToMs(s_GetTypesTicks))
                .Append("ms;method_lookup=").Append(TicksToMs(s_LookupTicks))
                .Append("ms;native_scan=").Append(TicksToMs(s_NativeScanTicks))
                .Append("ms;harmony_patch=").Append(TicksToMs(s_PatchTicks))
                .Append("ms;native_scan_slow_fallbacks=").Append(s_FastScanFallbacks)
                .Append(" | assemblies=").Append(s_AssemblyCosts.Count).Append(" top_assemblies=");
            var costs = new List<PatchCost>(s_AssemblyCosts.Values);
            costs.Sort((a, b) => b.Ticks.CompareTo(a.Ticks));
            int shown = Math.Min(5, costs.Count);
            for (int i = 0; i < shown; i++)
            {
                if (i > 0) sb.Append(',');
                PatchCost cost = costs[i];
                sb.Append(cost.Label).Append('=').Append(TicksToMs(cost.Ticks)).Append("ms/").Append(cost.Count)
                    .Append(" avg=").Append(cost.Count > 0 ? (cost.Ticks * 1000.0 / Stopwatch.Frequency / cost.Count).ToString("0.0") : "0").Append("ms");
            }
            sb.Append(" | slowest_patches=");
            for (int i = 0; i < s_SlowestPatches.Count; i++)
            {
                if (i > 0) sb.Append(',');
                PatchCost cost = s_SlowestPatches[i];
                sb.Append(cost.Label).Append('=').Append(TicksToMs(cost.Ticks)).Append("ms/il").Append(cost.Count);
            }
            return sb.ToString();
        }

        static void RecordSlowPatch(string label, long ticks, int ilBytes)
        {
            if (s_SlowestPatches.Count >= SlowestPatchesShown && ticks <= s_SlowestPatches[s_SlowestPatches.Count - 1].Ticks) return;
            int at = s_SlowestPatches.Count;
            while (at > 0 && s_SlowestPatches[at - 1].Ticks < ticks) at--;
            s_SlowestPatches.Insert(at, new PatchCost { Label = label, Ticks = ticks, Count = ilBytes });
            if (s_SlowestPatches.Count > SlowestPatchesShown) s_SlowestPatches.RemoveAt(s_SlowestPatches.Count - 1);
        }

        static void RecordAssemblyPatch(string assembly, long ticks)
        {
            PatchCost cost;
            if (!s_AssemblyCosts.TryGetValue(assembly, out cost))
            {
                cost = new PatchCost { Label = assembly };
                s_AssemblyCosts[assembly] = cost;
            }
            cost.Ticks += ticks;
            cost.Count++;
        }

        static long TicksToMs(long ticks)
        {
            return ticks * 1000L / Stopwatch.Frequency;
        }

        static string AssemblyName(Assembly asm)
        {
            try { return asm.GetName().Name; }
            catch { return "?"; }
        }

        static bool IsCandidateAssembly(Assembly asm)
        {
            string n;
            try { n = asm.GetName().Name; }
            catch { return false; }
            if (string.IsNullOrEmpty(n)) return false;
            if (n.StartsWith("UnityEngine", StringComparison.Ordinal)) return false;
            if (n.StartsWith("System", StringComparison.Ordinal)) return false;
            if (n.StartsWith("Mono.", StringComparison.Ordinal)) return false;
            if (n.StartsWith("0Harmony", StringComparison.Ordinal)) return false;
            if (n.StartsWith("BepInEx", StringComparison.Ordinal)) return false;
            if (n == "mscorlib" || n == "netstandard") return false;
            return true;
        }

        static void CollectAssembly(Assembly asm)
        {
            Type[] types;
            long typesStarted = Stopwatch.GetTimestamp();
            try { types = asm.GetTypes(); }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogWarning("Frame attribution type scan failed for " + AssemblyName(asm) + ": " + ex, showInGame: true);
                return;
            }
            finally { s_GetTypesTicks += Stopwatch.GetTimestamp() - typesStarted; }

            string assemblyName = AssemblyName(asm);
            int rank = AssemblyRank(assemblyName);
            for (int i = 0; i < types.Length; i++)
            {
                if (PatchedCount + PendingCount >= MaxPatchedMethods) return;
                Type t = types[i];
                if (t == null || t.IsInterface || t.IsGenericTypeDefinition) continue;
                if (t == typeof(VamFrameAttributionProfiler)) continue;

                bool isBehaviour = !t.IsValueType && typeof(MonoBehaviour).IsAssignableFrom(t);
                bool isEnumerator = !t.IsValueType && typeof(IEnumerator).IsAssignableFrom(t);
                if (!isBehaviour && !isEnumerator) continue;
                if (isEnumerator && !isBehaviour && IsSynchronousIterator(t))
                {
                    IteratorSkips++;
                    continue;
                }

                if (isBehaviour)
                {
                    Enqueue(t, "Update", assemblyName, rank);
                    Enqueue(t, "LateUpdate", assemblyName, rank);
                    Enqueue(t, "FixedUpdate", assemblyName, rank);
                }
                if (isEnumerator)
                {
                    Enqueue(t, "MoveNext", assemblyName, rank);
                }
            }
        }

        static void Enqueue(Type t, string name, string assemblyName, int rank)
        {
            PatchCandidateInfo candidate = TryCreateCandidate(t, name);
            if (candidate == null || !s_Queued.Add(candidate.Method)) return;
            if (candidate.IlLength > MaxInstrumentIlBytes)
            {
                LargeBodySkips++;
                s_LargeSkips.Add(candidate.Label + "/il" + candidate.IlLength);
                return;
            }
            candidate.AssemblyName = assemblyName;
            candidate.AssemblyRank = rank;
            s_Pending.Add(candidate);
        }

        internal static bool IsSynchronousIterator(Type t)
        {
            return t != null && typeof(IEnumerator).IsAssignableFrom(t) && typeof(IEnumerable).IsAssignableFrom(t);
        }

        static PatchCandidateInfo TryCreateCandidate(Type t, string name)
        {
            try
            {
                long lookupStarted = Stopwatch.GetTimestamp();
                MethodInfo m = t.GetMethod(name,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                    null, Type.EmptyTypes, null);
                s_LookupTicks += Stopwatch.GetTimestamp() - lookupStarted;
                if (m == null || m.IsAbstract || m.ContainsGenericParameters) return null;
                if (s_SlotOf.ContainsKey(m)) return null;
                long scanStarted = Stopwatch.GetTimestamp();
                byte[] il = IlBytes(m);
                bool callsNative = CallsGameNativeMethod(m, il);
                s_NativeScanTicks += Stopwatch.GetTimestamp() - scanStarted;
                if (callsNative)
                {
                    NativeCallSkips++;
                    return null;
                }
                if (il != null && il.Length <= 1)
                {
                    EmptyBodySkips++;
                    return null;
                }
                return new PatchCandidateInfo
                {
                    Method = m,
                    Label = Label(t, name),
                    IlLength = il != null ? il.Length : -1,
                    AssemblyName = AssemblyName(t.Assembly)
                };
            }
            catch (Exception ex)
            {
                PatchFailures++;
                VPBLogger.Perf.LogWarning("Frame attribution inspection failed for " + t.FullName + "." + name + ": " + ex, showInGame: true);
                return null;
            }
        }

        internal static void TryPatch(Harmony harmony, Type t, string name)
        {
            PatchCandidateInfo candidate = TryCreateCandidate(t, name);
            if (candidate != null) PatchCandidate(harmony, candidate);
        }

        static void PatchCandidate(Harmony harmony, PatchCandidateInfo candidate)
        {
            if (s_SlotOf.ContainsKey(candidate.Method)) return;
            int slot = NewSlot(candidate.Label);
            s_SlotOf[candidate.Method] = slot;
            long patchStarted = Stopwatch.GetTimestamp();
            try
            {
                harmony.Patch(candidate.Method,
                    prefix: new HarmonyMethod(typeof(VamFrameAttributionProfiler), nameof(BeforeCall)),
                    finalizer: new HarmonyMethod(typeof(VamFrameAttributionProfiler), nameof(AfterCall)));
                PatchedCount++;
            }
            catch (Exception ex)
            {
                PatchFailures++;
                VPBLogger.Perf.LogWarning("Frame attribution patch failed for " + candidate.Label + ": " + ex, showInGame: true);
            }
            finally
            {
                long patchTicks = Stopwatch.GetTimestamp() - patchStarted;
                s_PatchTicks += patchTicks;
                RecordSlowPatch(candidate.Label, patchTicks, candidate.IlLength);
                RecordAssemblyPatch(candidate.AssemblyName ?? "?", patchTicks);
            }
        }

        internal static byte[] IlBytes(MethodBase method)
        {
            try
            {
                MethodBody body = method.GetMethodBody();
                return body != null ? body.GetILAsByteArray() : null;
            }
            catch { return null; }
        }

        internal static bool CallsGameNativeMethod(MethodBase method)
        {
            return CallsGameNativeMethod(method, IlBytes(method));
        }

        internal static bool CallsGameNativeMethod(MethodBase method, byte[] il)
        {
            bool callsNative;
            if (il != null && VamIlCallScanner.TryScan(method, il, IsGameNativeCallee, out callsNative))
                return callsNative;
            s_FastScanFallbacks++;
            return CallsGameNativeMethodSlow(method);
        }

        static bool IsGameNativeCallee(MethodBase callee)
        {
            bool native;
            try
            {
                native = (callee.Attributes & MethodAttributes.PinvokeImpl) != 0
                    || (callee.GetMethodImplementationFlags() & MethodImplAttributes.InternalCall) != 0;
            }
            catch { native = true; }
            if (!native) return false;
            Type owner = callee.DeclaringType;
            return owner == null || IsCandidateAssembly(owner.Assembly);
        }

        internal static bool CallsGameNativeMethodSlow(MethodBase method)
        {
            List<CodeInstruction> body;
            try { body = PatchProcessor.GetOriginalInstructions(method); }
            catch { return true; }
            if (body == null) return true;
            for (int i = 0; i < body.Count; i++)
            {
                MethodBase callee = body[i].operand as MethodBase;
                if (callee != null && IsGameNativeCallee(callee)) return true;
            }
            return false;
        }

        static string Label(Type t, string method)
        {
            string typeName = t.Name;
            if (typeName.Length > 0 && typeName[0] == '<' && t.DeclaringType != null)
            {
                int close = typeName.IndexOf('>');
                string inner = close > 1 ? typeName.Substring(1, close - 1) : typeName;
                return t.DeclaringType.FullName + "." + inner + "() [" + AssemblyName(t.Assembly) + "]";
            }
            return (t.FullName ?? typeName) + "." + method + " [" + AssemblyName(t.Assembly) + "]";
        }

        static int NewSlot(string label)
        {
            int slot = s_SlotNames.Count;
            s_SlotNames.Add(label);
            s_SessionCosts.Add(new CallbackCostWindow());
            if (slot >= s_SlotTicks.Length)
            {
                int cap = s_SlotTicks.Length * 2;
                Array.Resize(ref s_SlotTicks, cap);
                Array.Resize(ref s_SlotCalls, cap);
                Array.Resize(ref s_SlotFailures, cap);
                Array.Resize(ref s_FrameBaseline, cap);
            }
            return slot;
        }

        internal static long CallsRecordedFor(MethodBase method)
        {
            int slot;
            return method != null && s_SlotOf.TryGetValue(method, out slot) ? s_SlotCalls[slot] : -1L;
        }

        public static long Enter()
        {
            return Enabled && s_Armed ? Stopwatch.GetTimestamp() : 0L;
        }

        internal struct CallState
        {
            internal long Started;
            internal int Slot, Epoch;
        }

        internal static void BeforeCall(MethodBase __originalMethod, out CallState __state)
        {
            __state = new CallState();
            if (!Recording) return;
            int slot;
            if (!s_SlotOf.TryGetValue(__originalMethod, out slot)) return;
            __state.Slot = slot;
            __state.Epoch = s_Epoch;
            __state.Started = Stopwatch.GetTimestamp();
        }

        internal static Exception AfterCall(Exception __exception, CallState __state)
        {
            if (__state.Started != 0 && __state.Epoch == s_Epoch)
            {
                s_SlotTicks[__state.Slot] += Stopwatch.GetTimestamp() - __state.Started;
                s_SlotCalls[__state.Slot]++;
                if (__exception != null) s_SlotFailures[__state.Slot]++;
            }
            return __exception;
        }

        internal static long FailuresRecordedFor(MethodBase method)
        {
            int slot;
            return method != null && s_SlotOf.TryGetValue(method, out slot) ? s_SlotFailures[slot] : -1L;
        }

        public static void BeginLoad()
        {
            if (!Enabled) return;
            s_Session = false;
            s_Epoch++;
            for (int i = 0; i < s_SlotTicks.Length; i++) { s_SlotTicks[i] = 0; s_SlotCalls[i] = 0; s_SlotFailures[i] = 0; s_FrameBaseline[i] = 0; }
            s_FrameStart = Stopwatch.GetTimestamp();
            s_Armed = true;
        }

        public static void TickSession()
        {
            if (!Enabled || !Initialized)
            {
                if (s_Session) CancelLoad();
                return;
            }
            var sc = SuperController.singleton;
            bool eligible = LogUtil.IsStartupReadyLogged()
                && sc != null && !sc.isLoading && !sc.freezeAnimation && Application.isFocused
                && PendingCount == 0;
            long now = Stopwatch.GetTimestamp();
            if (!eligible)
            {
                if (s_Session) CancelLoad();
                s_NextSession = now + Stopwatch.Frequency * 5;
                return;
            }
            if (!s_Session)
            {
                if (s_Armed || now < s_NextSession) return;
                BeginLoad();
                s_Session = true;
                s_SessionStarted = now;
                s_SessionBudget = SessionBudget();
                foreach (var cost in s_SessionCosts) cost.Reset();
                return;
            }
            for (int i = 0; i < s_SlotNames.Count; i++)
            {
                s_SessionCosts[i].Add((s_SlotTicks[i] - s_FrameBaseline[i]) * 1000d / Stopwatch.Frequency,
                    s_SessionBudget);
                s_FrameBaseline[i] = s_SlotTicks[i];
            }
            if (now - s_SessionStarted < Stopwatch.Frequency * 5) return;
            s_Armed = s_Session = false;
            s_NextSession = now + Stopwatch.Frequency * 30;
            for (int rank = 0; rank < TopPerFrame; rank++)
            {
                int i = -1;
                for (int slot = 0; slot < s_SessionCosts.Count; slot++)
                {
                    var candidate = s_SessionCosts[slot];
                    if (!candidate.Sustained || (i >= 0 && candidate.TotalMs <= s_SessionCosts[i].TotalMs)) continue;
                    bool taken = false;
                    for (int previous = 0; previous < rank; previous++)
                        if (s_PickBuf[previous] == slot) { taken = true; break; }
                    if (!taken) i = slot;
                }
                if (i < 0) break;
                s_PickBuf[rank] = i;
                var cost = s_SessionCosts[i];
                VPBLogger.Perf.LogMessage("[VPB.Health] SUSTAINED_CALLBACK_COST " + s_SlotNames[i]
                    + " mean_ms_per_frame=" + (cost.TotalMs / cost.Frames).ToString("0.00")
                    + " slow_frames=" + cost.SlowFrames + "/" + cost.Frames
                    + " calls=" + s_SlotCalls[i] + " failures=" + s_SlotFailures[i]
                    + " | inclusive across instances; nested methods overlap; CPU cost is not GPU time",
                    showInGame: true);
            }
        }

        static double SessionBudget()
        {
            try
            {
                if (XrUtils.IsVrActive() && UnityEngine.XR.XRDevice.refreshRate > 0)
                    return 1000d / UnityEngine.XR.XRDevice.refreshRate;
                int target = Application.targetFrameRate;
                if (QualitySettings.vSyncCount > 0 && Screen.currentResolution.refreshRate > 0)
                {
                    int syncTarget = Screen.currentResolution.refreshRate / QualitySettings.vSyncCount;
                    target = target > 0 ? Math.Min(target, syncTarget) : syncTarget;
                }
                return target > 0 ? 1000d / target : 1000d / 60;
            }
            catch { return 1000d / 60; }
        }

        public static void Tick()
        {
            if (!Enabled) { CancelLoad(); return; }
            if (!s_Armed) return;
            long now = Stopwatch.GetTimestamp();
            double frameMs = (now - s_FrameStart) * 1000.0 / Stopwatch.Frequency;
            s_FrameStart = now;

            if (frameMs >= ReportFrameMs) ReportFrame(frameMs);

            int n = s_SlotNames.Count;
            for (int i = 0; i < n; i++) s_FrameBaseline[i] = s_SlotTicks[i];
        }

        static void ReportFrame(double frameMs)
        {
            try
            {
                s_Sb.Length = 0;
                s_Sb.Append("[VPB.Perf] SLOW_FRAME ");
                s_Sb.Append(frameMs.ToString("0"));
                s_Sb.Append("ms | ");

                double inclusiveMs = 0.0;
                int n = s_SlotNames.Count;
                for (int i = 0; i < n; i++)
                    inclusiveMs += (s_SlotTicks[i] - s_FrameBaseline[i]) * 1000.0 / Stopwatch.Frequency;

                s_Sb.Append("inclusive_method_sum=");
                s_Sb.Append(inclusiveMs.ToString("0"));
                s_Sb.Append("ms (nested calls overlap; not a wall-time breakdown) | top_inclusive=");
                AppendTop(s_Sb, TopPerFrame, true);
                VPBLogger.Perf.LogMessage(s_Sb.ToString(), showInGame: true);
            }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogWarning("Slow-frame profile output failed: " + ex, showInGame: true);
            }
        }

        internal static void CancelLoad()
        {
            s_Armed = s_Session = false;
        }

        public static void EndLoad()
        {
            if (!s_Armed) return;
            s_Armed = false;
            try
            {
                s_Sb.Length = 0;
                s_Sb.Append("[VPB.Perf] LOAD_ATTRIBUTION patched=");
                s_Sb.Append(PatchedCount);
                if (PendingCount > 0)
                {
                    s_Sb.Append(" not_yet_patched=");
                    s_Sb.Append(PendingCount);
                }
                s_Sb.Append(" | top_inclusive (nested calls overlap)=");
                for (int i = 0; i < s_SlotNames.Count; i++) s_FrameBaseline[i] = 0;
                AppendTop(s_Sb, TopPerLoad, false);
                VPBLogger.Perf.LogMessage(s_Sb.ToString(), showInGame: true);
            }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogWarning("Load attribution output failed: " + ex, showInGame: true);
            }
        }

        static void AppendTop(StringBuilder sb, int count, bool frameDelta)
        {
            int n = s_SlotNames.Count;
            for (int rank = 0; rank < count; rank++)
            {
                int best = -1;
                long bestTicks = 0;
                for (int i = 0; i < n; i++)
                {
                    long ticks = frameDelta ? s_SlotTicks[i] - s_FrameBaseline[i] : s_SlotTicks[i];
                    if (ticks <= bestTicks) continue;
                    bool taken = false;
                    for (int k = 0; k < rank; k++) if (s_PickBuf[k] == i) { taken = true; break; }
                    if (taken) continue;
                    bestTicks = ticks;
                    best = i;
                }
                if (best < 0) break;
                s_PickBuf[rank] = best;

                double ms = bestTicks * 1000.0 / Stopwatch.Frequency;
                if (ms < 1.0) break;
                if (rank > 0) sb.Append(", ");
                sb.Append(s_SlotNames[best]);
                sb.Append('=');
                sb.Append(ms.ToString("0"));
                sb.Append("ms");
                if (s_SlotFailures[best] > 0) sb.Append(" failures_since_load_start=").Append(s_SlotFailures[best]);
                if (!frameDelta)
                {
                    sb.Append('/');
                    sb.Append(s_SlotCalls[best]);
                }
            }
        }

        static readonly int[] s_PickBuf = new int[TopPerLoad + 1];
    }
}
