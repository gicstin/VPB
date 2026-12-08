using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using NativeDirectory = MVR.FileManagement.VarDirectoryEntry;
using VPB.src.util;

namespace VPB
{
    internal static class IncrementalMorphCatalogHook
    {
        static readonly FieldInfo Initialized = AccessTools.Field(typeof(DAZMorphBank), "wasInit");
        static readonly FieldInfo Loaded = AccessTools.Field(typeof(DAZMorphBank), "currentLoadedMorphPackageUids");
        static readonly FieldInfo Preloaded = AccessTools.Field(typeof(DAZMorphBank), "currentPreloadMorphPackageUids");
        static readonly MethodInfo ImportDirectory = AccessTools.Method(typeof(DAZMorphBank), "RuntimeImportFromDir",
            new[] { typeof(MVR.FileManagement.DirectoryEntry), typeof(bool), typeof(bool), typeof(bool) });
        static bool s_Installed;
        static readonly List<CatalogSnapshot> Snapshots = new List<CatalogSnapshot>();

        internal sealed class RefreshCallState
        {
            internal HashSet<string> Loaded;
        }

        sealed class CatalogSnapshot
        {
            internal WeakReference LoadedSet;
            internal readonly Dictionary<string, PackageStamp> Packages = new Dictionary<string, PackageStamp>(StringComparer.Ordinal);
        }

        sealed class PackageStamp
        {
            internal WeakReference Package;
            internal DateTime Written;
            internal long Size;
            internal bool Latest;

            internal bool Matches(MVR.FileManagement.VarPackage package)
            {
                return ReferenceEquals(Package.Target, package) && Written == package.LastWriteTime
                    && Size == package.Size && Latest == package.isNewestEnabledVersion && !package.IsSimulated;
            }
        }

        static CatalogSnapshot FindSnapshot(HashSet<string> loaded)
        {
            CatalogSnapshot found = null;
            for (int i = Snapshots.Count - 1; i >= 0; i--)
            {
                object key = Snapshots[i].LoadedSet.Target;
                if (key == null) Snapshots.RemoveAt(i);
                else if (ReferenceEquals(key, loaded)) found = Snapshots[i];
            }
            return found;
        }

        static void RememberCatalog(DAZMorphBank __instance, RefreshCallState __state)
        {
            if (!s_Installed || __state == null) return;
            try
            {
                var loaded = Loaded.GetValue(__instance) as HashSet<string>;
                if (loaded == null || ReferenceEquals(loaded, __state.Loaded)) return;
                CatalogSnapshot previous = FindSnapshot(__state.Loaded);
                if (previous != null) Snapshots.Remove(previous);
                var snapshot = new CatalogSnapshot { LoadedSet = new WeakReference(loaded) };
                foreach (NativeDirectory directory in MVR.FileManagement.FileManager.FindVarDirectories(__instance.autoImportFolder))
                {
                    var package = directory.Package;
                    if (package.IsSimulated || !loaded.Contains(package.Uid)) return;
                    snapshot.Packages[package.Uid] = new PackageStamp { Package = new WeakReference(package),
                        Written = package.LastWriteTime, Size = package.Size, Latest = package.isNewestEnabledVersion };
                }
                if (snapshot.Packages.Count != loaded.Count) return;
                if (Snapshots.Count >= 64) Snapshots.RemoveAt(0);
                Snapshots.Add(snapshot);
            }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogWarning("[VPB.Morph] Catalog snapshot unavailable; subsequent refresh uses native rebuild. " + ex, showInGame: true);
            }
        }
        [ThreadStatic] static RefreshScope s_Current;

        internal sealed class RefreshScope
        {
            internal RefreshScope Previous;
            internal string Reason;
            internal int IncrementalBanks;
            internal int AddedPackages;
            internal int NativeBanks;
            internal readonly Dictionary<string, int> Fallbacks = new Dictionary<string, int>();
            internal double IncrementalMs;
        }

        internal static void PatchAll(Harmony harmony)
        {
            s_Installed = false;
            try
            {
                if (Initialized == null || Loaded == null || Preloaded == null || ImportDirectory == null)
                    throw new MissingMemberException("Native morph catalog members");
                MethodInfo refresh = AccessTools.Method(typeof(DAZMorphBank), "RefreshPackageMorphs", Type.EmptyTypes);
                if (refresh == null || refresh.ReturnType != typeof(bool)) throw new MissingMethodException("Native morph bank refresh");
                var prefix = new HarmonyMethod(typeof(IncrementalMorphCatalogHook), nameof(TryIncrementalRefresh));
                prefix.priority = Priority.Last;
                harmony.Patch(refresh, prefix: prefix,
                    postfix: new HarmonyMethod(typeof(IncrementalMorphCatalogHook), nameof(RememberCatalog)));
                s_Installed = true;
                VPBLogger.Perf.LogMessage("[VPB.Morph] Incremental package morph refresh active; native character synchronization and reset retained.", showInGame: true);
            }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogWarning("[VPB.Morph] Incremental refresh unavailable; native catalog rebuild retained. " + ex, showInGame: true);
            }
        }

        internal static RefreshScope BeginRefresh(string reason)
        {
            if (!s_Installed) return null;
            var scope = new RefreshScope { Previous = s_Current, Reason = reason ?? "unknown" };
            s_Current = scope;
            return scope;
        }

        internal static void EndRefresh(RefreshScope scope)
        {
            if (scope == null) return;
            s_Current = scope.Previous;
            if (!VPBLogger.Verbose && !VpbPerfDiag.CachedEnabled) return;
            try
            {
                var reasons = new List<string>();
                foreach (KeyValuePair<string, int> pair in scope.Fallbacks) reasons.Add(pair.Key + ":" + pair.Value);
                VPBLogger.Perf.LogMessage("[VPB.Morph] catalog_refresh reason=" + scope.Reason
                    + " incremental_banks=" + scope.IncrementalBanks + " added_package_bank_pairs=" + scope.AddedPackages
                    + " native_banks=" + scope.NativeBanks + " fallback=" + string.Join(",", reasons.ToArray())
                    + " incremental_ms=" + scope.IncrementalMs.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), showInGame: true);
            }
            catch (Exception ex) { LogUtil.LogWarning("[VPB.Morph] Refresh summary failed: " + ex.Message); }
        }

        static bool UseNative(RefreshScope scope, string reason)
        {
            scope.NativeBanks++;
            int count;
            scope.Fallbacks.TryGetValue(reason, out count);
            scope.Fallbacks[reason] = count + 1;
            return true;
        }

        internal static bool CanAppend(HashSet<string> loaded, HashSet<string> preloaded,
            IList<string> currentOrder, HashSet<string> currentPreloaded, out HashSet<string> added, out string reason)
        {
            added = null;
            reason = "uninitialized";
            if (loaded == null || preloaded == null || currentOrder == null || currentPreloaded == null) return false;
            var current = new HashSet<string>(currentOrder, StringComparer.Ordinal);
            if (!loaded.IsSubsetOf(current)) { reason = "removed_packages"; return false; }
            foreach (string uid in loaded)
                if (preloaded.Contains(uid) != currentPreloaded.Contains(uid)) { reason = "preload_changed"; return false; }
            var groups = new HashSet<string>(StringComparer.Ordinal);
            foreach (string uid in loaded) groups.Add(PackageGroup(uid));
            added = new HashSet<string>(StringComparer.Ordinal);
            bool seenNew = false;
            foreach (string uid in currentOrder)
            {
                if (loaded.Contains(uid))
                {
                    if (seenNew) { reason = "directory_order_changed"; return false; }
                }
                else
                {
                    if (groups.Contains(PackageGroup(uid))) { reason = "package_version_changed"; return false; }
                    added.Add(uid);
                    seenNew = true;
                }
            }
            if (added.Count == 0) { reason = "unchanged"; return false; }
            reason = null;
            return true;
        }

        static string PackageGroup(string uid)
        {
            int dot = uid != null ? uid.LastIndexOf('.') : -1;
            return dot > 0 ? uid.Substring(0, dot) : uid;
        }

        internal static bool ExistingOrderMatches(IList<DAZMorph> morphs, IDictionary<string, int> order)
        {
            if (morphs == null) return true;
            int previous = -1;
            foreach (DAZMorph morph in morphs)
            {
                int rank;
                if (morph == null || morph.packageUid == null || !order.TryGetValue(morph.packageUid, out rank) || rank < previous) return false;
                previous = rank;
            }
            return true;
        }

        internal static bool NeedsNativeFormulaRefresh(DAZMorph morph)
        {
            return morph != null && morph.isInPackage && morph.isDemandActivated
                && morph.formulas != null && morph.formulas.Length != 0
                && (morph.active || morph.activeImmediate || morph.morphValue != morph.startValue);
        }

        internal static bool LookupNamesAreUnique(IEnumerable<DAZMorph> morphs)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var displayNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (DAZMorph morph in morphs)
            {
                if (morph == null) return false;
                if (morph.disable) continue;
                if (morph.morphName == null || !names.Add(morph.morphName)) return false;
                if (morph.resolvedDisplayName != null && !displayNames.Add(morph.resolvedDisplayName)) return false;
            }
            return true;
        }

        static IEnumerable<DAZMorph> AllMorphs(DAZMorphBank bank)
        {
            foreach (DAZMorphSubBank subBank in bank.GetComponentsInChildren<DAZMorphSubBank>())
                foreach (DAZMorph morph in subBank.combinedMorphs) yield return morph;
        }

        internal static bool TryIncrementalRefresh(DAZMorphBank __instance, ref bool __result, out RefreshCallState __state)
        {
            __state = new RefreshCallState { Loaded = Loaded != null ? Loaded.GetValue(__instance) as HashSet<string> : null };
            RefreshScope scope = s_Current;
            if (scope == null || VpbCatalogRefreshGuard.SkipPackageMorphRefresh) return true;
            HashSet<string> loaded = null, preloaded = null;
            bool mutating = false;
            try
            {
                if (!(bool)Initialized.GetValue(__instance) || string.IsNullOrEmpty(__instance.autoImportFolder))
                    return UseNative(scope, "uninitialized");
                loaded = Loaded.GetValue(__instance) as HashSet<string>;
                preloaded = Preloaded.GetValue(__instance) as HashSet<string>;
                List<NativeDirectory> directories = MVR.FileManagement.FileManager.FindVarDirectories(__instance.autoImportFolder);
                var currentOrder = new List<string>(directories.Count);
                var currentPreloaded = new HashSet<string>(StringComparer.Ordinal);
                foreach (NativeDirectory directory in directories)
                {
                    currentOrder.Add(directory.Package.Uid);
                    if (directory.Package.Group.GetCustomOption("preloadMorphs")) currentPreloaded.Add(directory.Package.Uid);
                }
                HashSet<string> added;
                string reason;
                if (!CanAppend(loaded, preloaded, currentOrder, currentPreloaded, out added, out reason))
                    return UseNative(scope, reason);
                CatalogSnapshot snapshot = FindSnapshot(loaded);
                if (snapshot == null) return UseNative(scope, "no_baseline");
                foreach (NativeDirectory directory in directories)
                {
                    if (directory.Package.IsSimulated) return UseNative(scope, "simulated_package");
                    if (!loaded.Contains(directory.Package.Uid)) continue;
                    PackageStamp stamp;
                    if (!snapshot.Packages.TryGetValue(directory.Package.Uid, out stamp) || !stamp.Matches(directory.Package))
                        return UseNative(scope, "replaced_package");
                }
                var order = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < currentOrder.Count; i++) order[currentOrder[i]] = i;
                foreach (DAZMorphSubBank subBank in __instance.GetComponentsInChildren<DAZMorphSubBank>())
                    if (!ExistingOrderMatches(subBank.packageMorphs, order)) return UseNative(scope, "morph_order_changed");

                foreach (DAZMorph morph in __instance.morphs)
                    if (NeedsNativeFormulaRefresh(morph)) return UseNative(scope, "active_package_formulas");
                if (!LookupNamesAreUnique(AllMorphs(__instance))) return UseNative(scope, "lookup_collision");

                long started = Stopwatch.GetTimestamp();
                mutating = true;
                bool changed = ImportAdded(__instance, directories, added, currentPreloaded);
                if (changed && !LookupNamesAreUnique(AllMorphs(__instance))) return UseNative(scope, "added_lookup_collision");
                Loaded.SetValue(__instance, new HashSet<string>(currentOrder, StringComparer.Ordinal));
                Preloaded.SetValue(__instance, currentPreloaded);
                __result = changed;
                scope.IncrementalBanks++;
                scope.AddedPackages += added.Count;
                scope.IncrementalMs += (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
                return false;
            }
            catch (Exception ex)
            {
                if (mutating)
                {
                    Loaded.SetValue(__instance, loaded);
                    Preloaded.SetValue(__instance, preloaded);
                }
                VPBLogger.Perf.LogWarning("[VPB.Morph] Incremental refresh failed for " + __instance.autoImportFolder
                    + "; running native rebuild. " + ex, showInGame: true);
                return UseNative(scope, "exception");
            }
        }

        static bool ImportAdded(DAZMorphBank bank, List<NativeDirectory> directories,
            HashSet<string> added, HashSet<string> preloaded)
        {
            bool changed = false;
            foreach (NativeDirectory directory in directories)
                if (added.Contains(directory.Package.Uid))
                    changed |= (bool)ImportDirectory.Invoke(bank, new object[] { directory, false, !preloaded.Contains(directory.Package.Uid), false });
            if (changed)
            {
                foreach (DAZMorphSubBank subBank in bank.GetComponentsInChildren<DAZMorphSubBank>()) subBank.CompletePackageMorphAdd();
                bank.RebuildAllLookups();
                bank.CleanDemandActivatedMorphs();
            }
            return changed;
        }
    }
}
