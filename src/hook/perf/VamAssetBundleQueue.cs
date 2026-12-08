using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MeshVR;
using UnityEngine;
using VPB.src.util;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace VPB
{
    internal static class VamAssetBundleQueue
    {
        internal static bool Enabled = true;
        internal static bool IsPatched;
        internal static int MaxConcurrent = 3;
        internal const long BundleMemoryBudgetBytes = 512L * 1024L * 1024L;
        static long s_ReservedBytes;

        internal static long Served;
        internal static long Deduped;
        internal static long AlreadyLoaded;
        internal static long Started;
        internal static long Completed;
        internal static long Failures;
        internal static long Recovered;

        internal sealed class CompletionBudget
        {
            readonly long limitTicks;
            int frame = -1;
            long spentTicks;

            internal CompletionBudget(long limitTicks) { this.limitTicks = Math.Max(1, limitTicks); }

            internal bool CanRun(int currentFrame)
            {
                if (frame != currentFrame)
                {
                    frame = currentFrame;
                    spentTicks = 0;
                }
                return spentTicks < limitTicks;
            }

            internal void Charge(long ticks) { spentTicks += Math.Max(0, ticks); }
        }

        static readonly CompletionBudget s_CompletionBudget = new CompletionBudget(Stopwatch.Frequency / 500);

        sealed class Delivery
        {
            public AssetLoader.AssetBundleFromFileRequest Request;
            public AssetLoader Owner;
            public AssetBundle Bundle;
            public AssetBundleRequest Prefetch;
            public bool PrefetchStarted;
            public long PrefetchWaitStarted;
            public long HeadWaitStarted;
            public bool HeadWaitWarned;
            public bool Ready;
            public bool Canceled;
        }

        sealed class Entry
        {
            public string Path;
            public long EstimatedBytes;
            public List<Delivery> Waiters;
            public Worker Worker;
        }

        sealed class Worker
        {
            public string Path;
            public Entry Owner;
            public int LastDriverTick;
            public float LastTickRealtime;
            public bool Disowned;
            public long ReservedBytes;
        }

        sealed class LoadResult
        {
            public AssetBundle Bundle;
        }

        static readonly Dictionary<string, Entry> s_InFlight = new Dictionary<string, Entry>(StringComparer.Ordinal);
        static readonly List<string> s_Pending = new List<string>();
        static readonly Dictionary<string, int> s_PackageBusy = new Dictionary<string, int>(StringComparer.Ordinal);
        static readonly List<Delivery> s_Delivery = new List<Delivery>();
        static readonly List<Worker> s_Active = new List<Worker>();
        static readonly List<string> s_OrphanScratch = new List<string>();
        static int s_DeliveryHead;
        static bool s_Draining;
        static bool s_Pumping;
        static bool s_PumpAgain;
        static bool s_DriverRunning;
        static int s_DriverTick;
        static int s_DriverEpoch;
        static float s_DriverTickRealtime;
        static AssetLoader s_DriverLoader;
        static float s_LastProgressRealtime;

        const float StallSeconds = 60f;
        const float DriverStallSeconds = 10f;
        const int WorkerStallTicks = 240;
        const int DeliveryCompactThreshold = 64;

        static FieldInfo s_SingletonField;
        static FieldInfo s_RefCountsField;
        static FieldInfo s_PathToBundleField;
        static bool s_ReflectionReady;

        public static void PatchAll(Harmony harmony)
        {
            IsPatched = false;
            if (harmony == null) return;
            try
            {
                if (!EnsureReflection())
                {
                    VPBLogger.Perf.LogWarning("[VPB.Perf] AssetLoader internals not found; parallel bundle queue disabled", showInGame: true);
                    Enabled = false;
                    return;
                }
                var m = AccessTools.Method(typeof(AssetLoader), "QueueLoadAssetBundleFromFile",
                    new Type[] { typeof(AssetLoader.AssetBundleFromFileRequest) });
                if (m == null)
                {
                    VPBLogger.Perf.LogWarning("[VPB.Perf] AssetLoader.QueueLoadAssetBundleFromFile not found; parallel bundle queue disabled", showInGame: true);
                    Enabled = false;
                    return;
                }
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(VamAssetBundleQueue), nameof(PreQueueLoadAssetBundleFromFile)));
                IsPatched = true;
                VPBLogger.Perf.LogMessage("[VPB.Perf] AssetLoader queue hook installed: enabled=" + Enabled
                    + " workers=" + MaxConcurrent + " callback_budget_ms=2", showInGame: true);
            }
            catch (Exception ex)
            {
                IsPatched = false;
                Enabled = false;
                VPBLogger.Perf.LogWarning("[VPB.Perf] parallel bundle queue patch failed: " + ex, showInGame: true);
            }
        }

        static bool EnsureReflection()
        {
            if (s_ReflectionReady) return true;
            s_SingletonField = AccessTools.Field(typeof(AssetLoader), "singleton");
            s_RefCountsField = AccessTools.Field(typeof(AssetLoader), "assetBundleReferenceCounts");
            s_PathToBundleField = AccessTools.Field(typeof(AssetLoader), "pathToAssetBundle");
            s_ReflectionReady = s_SingletonField != null && s_RefCountsField != null && s_PathToBundleField != null;
            return s_ReflectionReady;
        }

        static AssetLoader Singleton()
        {
            return s_SingletonField != null ? s_SingletonField.GetValue(null) as AssetLoader : null;
        }

        static Dictionary<string, int> RefCounts(AssetLoader loader)
        {
            var d = s_RefCountsField.GetValue(loader) as Dictionary<string, int>;
            if (d == null)
            {
                d = new Dictionary<string, int>();
                s_RefCountsField.SetValue(loader, d);
            }
            return d;
        }

        static Dictionary<string, AssetBundle> PathToBundle(AssetLoader loader)
        {
            var d = s_PathToBundleField.GetValue(loader) as Dictionary<string, AssetBundle>;
            if (d == null)
            {
                d = new Dictionary<string, AssetBundle>();
                s_PathToBundleField.SetValue(loader, d);
            }
            return d;
        }

        static void AddRef(AssetLoader loader, string path)
        {
            var counts = RefCounts(loader);
            int n;
            counts[path] = counts.TryGetValue(path, out n) ? n + 1 : 1;
        }

        static void ReleaseRef(AssetLoader loader, string path)
        {
            try
            {
                var counts = RefCounts(loader);
                int n;
                if (!counts.TryGetValue(path, out n)) return;
                if (n <= 1) counts.Remove(path);
                else counts[path] = n - 1;
            }
            catch { }
        }

        public static bool PreQueueLoadAssetBundleFromFile(AssetLoader.AssetBundleFromFileRequest abffr)
        {
            if (!Enabled) return true;
            if (abffr == null || string.IsNullOrEmpty(abffr.path)) return true;

            AssetLoader loader = Singleton();
            if (loader == null) return true;
            // VaM's read thread outlives its coroutine; keep workers on the persistent host.
            if (Messager.singleton == null || !Messager.singleton.gameObject.activeInHierarchy) return true;

            string path = abffr.path;
            bool refAdded = false;
            Delivery created = null;

            try
            {
                AddRef(loader, path);
                refAdded = true;
                Served++;

                created = new Delivery { Request = abffr, Owner = loader };
                s_Delivery.Add(created);
                EnsureDriver(loader);

                AssetBundle existing;
                if (PathToBundle(loader).TryGetValue(path, out existing))
                {
                    AlreadyLoaded++;
                    PrepareDelivery(created, existing);
                    return false;
                }

                Entry e;
                if (s_InFlight.TryGetValue(path, out e))
                {
                    Deduped++;
                    e.Waiters.Add(created);
                    return false;
                }

                e = new Entry { Path = path, EstimatedBytes = EstimateBundleBytes(path), Waiters = new List<Delivery>(2) { created } };
                s_InFlight[path] = e;
                s_Pending.Add(path);
                MarkProgress();
                Pump(loader);
                return false;
            }
            catch (Exception ex)
            {
                Failures++;
                if (refAdded) ReleaseRef(loader, path);
                if (created != null)
                {
                    created.Request = null;
                    created.Ready = true;
                }
                VPBLogger.Perf.LogWarning("[VPB.Perf] bundle queue fell back to VaM loader: " + ex, showInGame: true);
                return true;
            }
        }

        static void Pump(AssetLoader loader)
        {
            if (loader == null) return;
            if (s_Pumping)
            {
                s_PumpAgain = true;
                return;
            }
            s_Pumping = true;
            try
            {
                do
                {
                    s_PumpAgain = false;
                    PumpOnce(loader);
                }
                while (s_PumpAgain);
            }
            finally
            {
                s_Pumping = false;
            }
        }

        static void PumpOnce(AssetLoader loader)
        {
            if (Messager.singleton == null || !Messager.singleton.gameObject.activeInHierarchy) return;
            while (s_Active.Count < MaxConcurrent && s_Pending.Count > 0)
            {
                if (loader == null || !ReferenceEquals(Singleton(), loader)) return;
                string next = null;
                int nextIndex = -1;
                for (int i = 0; i < s_Pending.Count; i++)
                {
                    string candidate = s_Pending[i];
                    if (IsPackageBusy(candidate)) continue;
                    Entry candidateOwner;
                    if (s_InFlight.TryGetValue(candidate, out candidateOwner) && candidateOwner != null
                        && !CanAdmitBundleBytes(candidateOwner.EstimatedBytes, s_ReservedBytes, s_Active.Count)) continue;
                    next = candidate;
                    nextIndex = i;
                    break;
                }
                if (next == null) return;

                s_Pending.RemoveAt(nextIndex);

                Entry owner;
                if (!s_InFlight.TryGetValue(next, out owner) || owner == null) continue;

                Worker worker = new Worker
                {
                    Path = next,
                    Owner = owner,
                    ReservedBytes = owner.EstimatedBytes,
                    LastDriverTick = s_DriverTick,
                    LastTickRealtime = Time.realtimeSinceStartup
                };
                owner.Worker = worker;
                s_Active.Add(worker);
                s_ReservedBytes += worker.ReservedBytes;
                MarkPackageBusy(next, 1);
                Started++;
                MarkProgress();
                try { Messager.singleton.StartCoroutine(RunGuarded(loader, worker)); }
                catch (Exception ex)
                {
                    VPBLogger.Perf.LogWarning("[VPB.Perf] bundle worker start failed for " + next + ": " + ex, showInGame: true);
                    Finish(loader, worker, null);
                }
            }
        }

        internal static bool CanAdmitBundleBytes(long bytes, long reservedBytes, int activeWorkers)
        {
            if (bytes <= 0 || reservedBytes < 0 || activeWorkers < 0) return false;
            // An oversized bundle must make progress, but never overlap another reservation.
            if (activeWorkers == 0) return reservedBytes == 0;
            return bytes <= BundleMemoryBudgetBytes && reservedBytes <= BundleMemoryBudgetBytes - bytes;
        }

        static long EstimateBundleBytes(string path)
        {
            try
            {
                MVR.FileManagement.FileEntry entry = MVR.FileManagement.FileManager.GetFileEntry(path);
                long bytes = entry != null ? entry.Size : 0;
                if (bytes > 0) return bytes <= long.MaxValue / 2 ? bytes * 2 : long.MaxValue;
            }
            catch (Exception ex) { VPBLogger.Perf.LogWarning("[VPB.Perf] bundle size unavailable for " + path + ": " + ex, showInGame: true); }
            return BundleMemoryBudgetBytes;
        }

        static string PackageKeyOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            int i = path.IndexOf(":/", StringComparison.Ordinal);
            if (i <= 0) i = path.IndexOf(":\\", StringComparison.Ordinal);
            return i > 0 ? path.Substring(0, i) : string.Empty;
        }

        static bool IsPackageBusy(string path)
        {
            string key = PackageKeyOf(path);
            if (key.Length == 0) return false;
            int n;
            return s_PackageBusy.TryGetValue(key, out n) && n > 0;
        }

        static void MarkPackageBusy(string path, int delta)
        {
            string key = PackageKeyOf(path);
            if (key.Length == 0) return;
            int n;
            s_PackageBusy.TryGetValue(key, out n);
            n += delta;
            if (n <= 0) s_PackageBusy.Remove(key);
            else s_PackageBusy[key] = n;
        }

        static void MarkProgress()
        {
            s_LastProgressRealtime = Time.realtimeSinceStartup;
        }

        static void Heartbeat(Worker worker)
        {
            worker.LastDriverTick = s_DriverTick;
            worker.LastTickRealtime = Time.realtimeSinceStartup;
        }

        static IEnumerator RunGuarded(AssetLoader loader, Worker worker)
        {
            LoadResult result = new LoadResult();
            List<IEnumerator> stack = new List<IEnumerator>(2);
            stack.Add(LoadOne(worker.Path, result));

            while (stack.Count > 0)
            {
                Heartbeat(worker);

                IEnumerator top = stack[stack.Count - 1];
                object current = null;
                bool moved = false;
                bool failed = false;
                try
                {
                    moved = top.MoveNext();
                    if (moved) current = top.Current;
                }
                catch (Exception ex)
                {
                    failed = true;
                    VPBLogger.Perf.LogWarning("[VPB.Perf] bundle load threw for " + worker.Path + ": " + ex, showInGame: true);
                }

                if (failed)
                {
                    result.Bundle = null;
                    break;
                }
                if (!moved)
                {
                    stack.RemoveAt(stack.Count - 1);
                    continue;
                }

                IEnumerator nested = current as IEnumerator;
                if (nested != null)
                {
                    stack.Add(nested);
                    continue;
                }

                AsyncOperation op = current as AsyncOperation;
                if (op != null)
                {
                    while (!op.isDone)
                    {
                        Heartbeat(worker);
                        yield return null;
                    }
                    continue;
                }

                yield return current;
            }

            Finish(loader, worker, result.Bundle);
        }

        static IEnumerator LoadOne(string path, LoadResult result)
        {
            AssetBundleCreateRequest abcr = null;
            byte[] bytes = null;

            MVR.FileManagement.VarFileEntry vfe = null;
            try { vfe = VamOnDemandLoader.TryResolveNativeVarFileEntryForImmediateRead(path); }
            catch (Exception ex) { VPBLogger.Perf.LogWarning("[VPB.Perf] GetVarFileEntry failed for " + path + ": " + ex, showInGame: true); }

            if (vfe != null && vfe.Simulated && vfe.Package != null)
            {
                string onDisk = vfe.Package.Path + "\\" + vfe.InternalPath;
                try { abcr = AssetBundle.LoadFromFileAsync(onDisk); }
                catch (Exception ex) { VPBLogger.Perf.LogWarning("[VPB.Perf] LoadFromFileAsync failed for " + onDisk + ": " + ex, showInGame: true); }
            }
            else if (vfe != null)
            {
                bytes = new byte[vfe.Size];
                yield return MVR.FileManagement.FileManager.ReadAllBytesCoroutine(vfe, bytes);
                try { abcr = AssetBundle.LoadFromMemoryAsync(bytes); }
                catch (Exception ex) { VPBLogger.Perf.LogWarning("[VPB.Perf] LoadFromMemoryAsync failed for " + path + ": " + ex, showInGame: true); }
                bytes = null;
            }
            else if (!VamOnDemandLoader.LooksLikePackageEntryPath(path))
            {
                try { abcr = AssetBundle.LoadFromFileAsync(path); }
                catch (Exception ex) { VPBLogger.Perf.LogWarning("[VPB.Perf] LoadFromFileAsync failed for " + path + ": " + ex, showInGame: true); }
            }
            else
            {
                VPBLogger.Perf.LogWarning("[VPB.Perf] assetbundle path is in a VAR but native FileEntry is missing: " + path, showInGame: true);
            }

            if (abcr != null)
            {
                yield return abcr;
                try { result.Bundle = abcr.assetBundle; }
                catch (Exception ex) { VPBLogger.Perf.LogWarning("[VPB.Perf] assetBundle fetch failed for " + path + ": " + ex, showInGame: true); }
            }
        }

        static AssetBundle PublishOrUnload(AssetLoader loader, string path, AssetBundle bundle)
        {
            if (bundle == null) return null;

            if (loader == null || !ReferenceEquals(Singleton(), loader))
            {
                try { bundle.Unload(false); } catch { }
                return null;
            }

            var map = PathToBundle(loader);
            AssetBundle published;
            if (!map.TryGetValue(path, out published))
            {
                map.Add(path, bundle);
                return bundle;
            }
            if (!ReferenceEquals(published, bundle))
            {
                try { bundle.Unload(false); } catch { }
            }
            return published;
        }

        static void ResolveWaiters(Entry e, AssetBundle bundle)
        {
            if (e == null || e.Waiters == null) return;
            for (int i = 0; i < e.Waiters.Count; i++)
            {
                Delivery d = e.Waiters[i];
                if (d == null || d.Ready) continue;
                PrepareDelivery(d, bundle);
            }
            e.Waiters.Clear();
        }

        static void PrepareDelivery(Delivery delivery, AssetBundle bundle)
        {
            delivery.Bundle = bundle;
            delivery.Ready = true;
        }

        internal static bool CancelRequest(AssetLoader.AssetBundleFromFileRequest request)
        {
            if (request == null) return false;
            for (int i = s_DeliveryHead; i < s_Delivery.Count; i++)
            {
                Delivery delivery = s_Delivery[i];
                if (delivery != null && ReferenceEquals(delivery.Request, request))
                {
                    delivery.Canceled = true;
                    return true;
                }
            }
            return false;
        }

        static void Finish(AssetLoader loader, Worker worker, AssetBundle bundle)
        {
            int workerIndex = s_Active.IndexOf(worker);
            if (workerIndex < 0) return;
            bool disowned = worker.Disowned;
            try
            {
                if (!disowned && (loader == null || !ReferenceEquals(Singleton(), loader)))
                {
                    DisownWorker(workerIndex, "AssetLoader replaced before completion");
                    disowned = true;
                }
                if (disowned)
                {
                    PublishOrUnload(loader, worker.Path, bundle);
                }
                else
                {
                    Entry cur;
                    if (s_InFlight.TryGetValue(worker.Path, out cur) && ReferenceEquals(cur, worker.Owner))
                        s_InFlight.Remove(worker.Path);

                    bundle = PublishOrUnload(loader, worker.Path, bundle);

                    if (bundle == null)
                    {
                        Failures++;
                        VPBLogger.Perf.LogError("[VPB.Perf] AssetBundle load completed without a valid bundle: path=" + worker.Path, showInGame: true);
                    }
                    else
                    {
                        Completed++;
                    }

                    ResolveWaiters(worker.Owner, bundle);
                }
            }
            catch (Exception ex)
            {
                Failures++;
                VPBLogger.Perf.LogWarning("[VPB.Perf] bundle finish failed for " + worker.Path + ": " + ex, showInGame: true);
            }
            finally
            {
                if (s_Active.Remove(worker))
                {
                    s_ReservedBytes -= worker.ReservedBytes;
                    MarkPackageBusy(worker.Path, -1);
                    MarkProgress();
                }
                worker.Owner = null;
                try
                {
                    AssetLoader currentLoader = Singleton();
                    if (currentLoader != null)
                    {
                        EnsureDriver(currentLoader);
                        Pump(currentLoader);
                    }
                }
                catch (Exception ex) { VPBLogger.Perf.LogWarning("[VPB.Perf] bundle pump failed: " + ex, showInGame: true); }
                try { Drain(); }
                catch (Exception ex) { VPBLogger.Perf.LogWarning("[VPB.Perf] bundle drain failed: " + ex, showInGame: true); }
            }
        }

        static void Drain()
        {
            if (s_Draining) return;
            s_Draining = true;
            try
            {
                while (s_DeliveryHead < s_Delivery.Count)
                {
                    Delivery d = s_Delivery[s_DeliveryHead];
                    if (d == null) { s_DeliveryHead++; continue; }
                    if (!d.Ready) { NoteHeadWait(d, "bundle read"); break; }
                    bool currentOwner = ReferenceEquals(d.Owner, Singleton());
                    bool canceled = d.Canceled || !currentOwner || CustomUnityAssetOptimization.IsObsolete(d.Request);
                    if (!canceled && !s_CompletionBudget.CanRun(Time.frameCount))
                    {
                        NoteHeadWait(d, "completion budget");
                        break;
                    }
                    if (!canceled && !d.PrefetchStarted)
                    {
                        d.PrefetchStarted = true;
                        d.Prefetch = CustomUnityAssetOptimization.Prefetch(d.Request, d.Bundle);
                        if (d.Prefetch != null) d.PrefetchWaitStarted = Stopwatch.GetTimestamp();
                    }
                    if (d.Prefetch != null && !d.Prefetch.isDone) { NoteHeadWait(d, "prefab prefetch"); break; }

                    s_DeliveryHead++;
                    var req = d.Request;
                    AssetBundle ready = d.Bundle;
                    AssetBundleRequest prefetch = d.Prefetch;
                    RecordDeliveryWait(d, canceled);
                    d.Request = null;
                    d.Bundle = null;
                    d.Prefetch = null;
                    d.Owner = null;
                    if (req == null) continue;
                    if (canceled)
                    {
                        long releaseStarted = VpbPerfDiag.CachedEnabled ? Stopwatch.GetTimestamp() : 0;
                        bool releaseFailed = false;
                        try { if (currentOwner) AssetLoader.DoneWithAssetBundleFromFile(req.path); }
                        catch (Exception ex)
                        {
                            releaseFailed = true;
                            VPBLogger.Perf.LogError("[VPB.Perf] Canceled bundle reference release failed: "
                                + CustomUnityAssetOptimization.DescribeRequest(req) + " exception=" + ex, showInGame: true);
                            throw;
                        }
                        finally
                        {
                            if (releaseStarted != 0)
                                LogUtil.PerfAdd("vam_bundle_cancellation", (Stopwatch.GetTimestamp() - releaseStarted) * 1000.0 / Stopwatch.Frequency, 0, releaseFailed);
                        }
                        continue;
                    }

                    req.assetBundle = ready;
                    long callbackStart = Stopwatch.GetTimestamp();
                    bool callbackFailed = false;
                    try { if (req.callback != null) req.callback(req); }
                    catch (Exception ex)
                    {
                        callbackFailed = true;
                        VPBLogger.Perf.LogError("[VPB.Perf] Bundle completion callback failed: "
                            + CustomUnityAssetOptimization.DescribeRequest(req) + " exception=" + ex, showInGame: true);
                    }
                    finally
                    {
                        long callbackTicks = Stopwatch.GetTimestamp() - callbackStart;
                        s_CompletionBudget.Charge(callbackTicks);
                        if (VpbPerfDiag.CachedEnabled)
                            LogUtil.PerfAdd("vam_bundle_callback", callbackTicks * 1000.0 / Stopwatch.Frequency, 0, callbackFailed);
                        GC.KeepAlive(prefetch);
                    }
                }

                if (s_DeliveryHead >= s_Delivery.Count)
                {
                    s_Delivery.Clear();
                    s_DeliveryHead = 0;
                }
                else if (s_DeliveryHead >= DeliveryCompactThreshold)
                {
                    s_Delivery.RemoveRange(0, s_DeliveryHead);
                    s_DeliveryHead = 0;
                }
            }
            finally
            {
                s_Draining = false;
            }
        }

        static void RecordDeliveryWait(Delivery delivery, bool canceled)
        {
            try
            {
                bool prefetchFailed = delivery.Prefetch != null && !canceled && delivery.Prefetch.asset == null;
                if (prefetchFailed)
                    VPBLogger.Perf.LogWarning("[VPB.Perf] Prefab prefetch completed without an asset: "
                        + CustomUnityAssetOptimization.DescribeRequest(delivery.Request), showInGame: true);
                if (!VpbPerfDiag.CachedEnabled) return;
                long now = Stopwatch.GetTimestamp();
                if (delivery.PrefetchWaitStarted != 0)
                    LogUtil.PerfAdd("vam_cua_prefetch_wait", (now - delivery.PrefetchWaitStarted) * 1000.0 / Stopwatch.Frequency, 0, prefetchFailed);
                if (delivery.HeadWaitStarted != 0)
                    LogUtil.PerfAdd("vam_bundle_head_wait", (now - delivery.HeadWaitStarted) * 1000.0 / Stopwatch.Frequency, 0);
            }
            catch { }
        }

        static void EnsureDriver(AssetLoader loader)
        {
            if (loader == null) return;

            if (!ReferenceEquals(s_DriverLoader, loader))
            {
                AdoptLoader(loader);
            }
            else if (s_DriverRunning)
            {
                if (Time.realtimeSinceStartup - s_DriverTickRealtime < DriverStallSeconds) return;
                Recovered++;
                VPBLogger.Perf.LogWarning("[VPB.Perf] bundle driver unresponsive; restarting", showInGame: true);
            }

            StartDriver(loader);
        }

        static void NoteHeadWait(Delivery delivery, string phase)
        {
            long now = Stopwatch.GetTimestamp();
            if (delivery.HeadWaitStarted == 0) delivery.HeadWaitStarted = now;
            if (delivery.HeadWaitWarned || (now - delivery.HeadWaitStarted) / (double)Stopwatch.Frequency < StallSeconds) return;
            delivery.HeadWaitWarned = true;
            VPBLogger.Perf.LogWarning("[VPB.Perf] Bundle queue head waiting at least " + StallSeconds
                + " seconds: phase=" + phase + " canceled=" + delivery.Canceled + " "
                + CustomUnityAssetOptimization.DescribeRequest(delivery.Request), showInGame: true);
        }

        static void AdoptLoader(AssetLoader loader)
        {
            if ((object)s_DriverLoader != null)
            {
                for (int i = s_Active.Count - 1; i >= 0; i--)
                    DisownWorker(i, "AssetLoader replaced");
                // Admission occurs after EnsureDriver, so pending entries all belong to the old loader.
                for (int i = 0; i < s_Pending.Count; i++)
                {
                    Entry entry;
                    if (!s_InFlight.TryGetValue(s_Pending[i], out entry)) continue;
                    s_InFlight.Remove(s_Pending[i]);
                    ResolveWaiters(entry, null);
                }
                s_Pending.Clear();
            }
            s_DriverLoader = loader;
        }

        static void StartDriver(AssetLoader loader)
        {
            s_DriverLoader = loader;
            s_DriverRunning = true;
            s_DriverEpoch++;
            s_DriverTickRealtime = Time.realtimeSinceStartup;
            MarkProgress();
            loader.StartCoroutine(DriverCo(loader, s_DriverEpoch));
        }

        static IEnumerator DriverCo(AssetLoader loader, int epoch)
        {
            while (true)
            {
                yield return null;
                if (epoch != s_DriverEpoch) yield break;

                bool idle = false;
                try
                {
                    s_DriverTick++;
                    s_DriverTickRealtime = Time.realtimeSinceStartup;
                    Drain();
                    Pump(loader);
                    Watchdog(loader);
                    idle = s_DeliveryHead >= s_Delivery.Count
                        && s_InFlight.Count == 0
                        && s_Pending.Count == 0
                        && s_Active.Count == 0;
                }
                catch (Exception ex)
                {
                    VPBLogger.Perf.LogWarning("[VPB.Perf] bundle driver tick failed: " + ex, showInGame: true);
                }

                if (idle) break;
            }
            if (epoch == s_DriverEpoch) s_DriverRunning = false;
        }

        static void DisownWorker(int index, string reason)
        {
            Worker w = s_Active[index];
            if (w == null || w.Disowned) return;

            w.Disowned = true;
            Recovered++;
            Failures++;
            VPBLogger.Perf.LogWarning("[VPB.Perf] bundle worker abandoned for " + w.Path + " (" + reason + ")", showInGame: true);

            Entry e = w.Owner;
            Entry cur;
            if (e != null && s_InFlight.TryGetValue(w.Path, out cur) && ReferenceEquals(cur, e))
                s_InFlight.Remove(w.Path);
            ResolveWaiters(e, null);
            MarkProgress();
        }

        static void ReclaimDeadWorkers()
        {
            if (s_Active.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            for (int i = s_Active.Count - 1; i >= 0; i--)
            {
                Worker w = s_Active[i];
                if (w == null) { s_Active.RemoveAt(i); continue; }
                if (w.Disowned) continue;
                if (s_DriverTick - w.LastDriverTick < WorkerStallTicks) continue;
                if (now - w.LastTickRealtime < StallSeconds) continue;
                DisownWorker(i, "no coroutine tick for " + StallSeconds + "s");
            }
        }

        static void ReleaseOrphanEntries()
        {
            s_OrphanScratch.Clear();
            foreach (var kv in s_InFlight) s_OrphanScratch.Add(kv.Key);

            for (int i = 0; i < s_OrphanScratch.Count; i++)
            {
                Entry e;
                if (!s_InFlight.TryGetValue(s_OrphanScratch[i], out e)) continue;
                s_InFlight.Remove(s_OrphanScratch[i]);
                Recovered++;
                Failures++;
                VPBLogger.Perf.LogWarning("[VPB.Perf] bundle entry orphaned for " + s_OrphanScratch[i] + "; releasing waiters", showInGame: true);
                ResolveWaiters(e, null);
            }
            s_OrphanScratch.Clear();
            MarkProgress();
        }

        static void Watchdog(AssetLoader loader)
        {
            ReclaimDeadWorkers();

            if (s_Active.Count > 0) return;

            if (s_PackageBusy.Count > 0) s_PackageBusy.Clear();

            if (s_Pending.Count > 0)
            {
                Pump(loader);
                return;
            }

            if (s_InFlight.Count > 0)
            {
                ReleaseOrphanEntries();
                Drain();
                return;
            }

            if (s_DeliveryHead < s_Delivery.Count)
            {
                Delivery head = s_Delivery[s_DeliveryHead];
                if (head != null && !head.Ready)
                {
                    Recovered++;
                    head.Ready = true;
                    VPBLogger.Perf.LogWarning("[VPB.Perf] bundle delivery orphaned for "
                        + (head.Request != null ? head.Request.path : "?") + "; releasing queue", showInGame: true);
                    Drain();
                }
            }
        }

        static long s_WindowServed;
        static long s_WindowDeduped;
        static long s_WindowAlreadyLoaded;
        static long s_WindowStarted;
        static long s_WindowCompleted;
        static long s_WindowFailures;
        static long s_WindowRecovered;

        public static void BeginLoadWindow()
        {
            s_WindowServed = Served;
            s_WindowDeduped = Deduped;
            s_WindowAlreadyLoaded = AlreadyLoaded;
            s_WindowStarted = Started;
            s_WindowCompleted = Completed;
            s_WindowFailures = Failures;
            s_WindowRecovered = Recovered;
        }

        public static string Status()
        {
            return "[VPB.Perf] bundleQueue load: served=" + (Served - s_WindowServed)
                + " started=" + (Started - s_WindowStarted)
                + " dedup=" + (Deduped - s_WindowDeduped)
                + " cached=" + (AlreadyLoaded - s_WindowAlreadyLoaded)
                + " done=" + (Completed - s_WindowCompleted)
                + " fail=" + (Failures - s_WindowFailures)
                + " recovered=" + (Recovered - s_WindowRecovered)
                + " | session: served=" + Served
                + " started=" + Started
                + " dedup=" + Deduped
                + " cached=" + AlreadyLoaded
                + " done=" + Completed
                + " fail=" + Failures
                + " recovered=" + Recovered
                + " | inflight=" + (s_Delivery.Count - s_DeliveryHead)
                + " active=" + s_Active.Count
                + " pending=" + s_Pending.Count
                + " reservedBytes=" + s_ReservedBytes
                + " budgetBytes=" + BundleMemoryBudgetBytes
                + " maxConcurrent=" + MaxConcurrent;
        }
    }
}
