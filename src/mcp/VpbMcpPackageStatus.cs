using System;
using System.Collections.Generic;
using SimpleJSON;

namespace VPB
{
    /// <summary>Where one package is and what VaM and VPB make of it.</summary>
    internal sealed class PackageStatus
    {
        public string Package;
        /// <summary>addon (AddonPackages, VaM scans it), library (AllPackages, loaded on demand) or missing.</summary>
        public string Location;
        public bool ScanExcluded;
        public bool RegisteredInVam;
        public bool OnDemand;
        public bool RecentFailure;
        public bool Locked;
        public bool Hidden;
        public int Dependents;
        public List<string> MissingDependencies = new List<string>();
    }

    /// <summary>
    /// check_packages' sources, each injectable so the shaping is tested without a library, and its
    /// shaping. Every default wraps VPB's own call.
    /// </summary>
    internal static class VpbMcpPackageStatus
    {
        internal static Func<string, PackageStatus> Status = LiveStatus;

        /// <summary>Every package a scene needs, its own included; null when VPB has no such scene.</summary>
        internal static Func<string, List<string>> SceneClosure = LiveSceneClosure;

        /// <summary>The packages that need this one, directly or not; null when VPB knows none.</summary>
        internal static Func<string, HashSet<string>> Dependents = LiveDependents;

        /// <summary>The library's missing dependencies, as VPB's own Hub "missing" panel lists them.</summary>
        internal static Func<List<string>> MissingNames = LiveMissingNames;

        /// <summary>Each installed package group with its newest installed version, by name.</summary>
        internal static Func<List<KeyValuePair<string, int>>> InstalledGroups = LiveInstalledGroups;

        internal static Func<bool> HubOn = () => HubBrowse.singleton != null && HubBrowse.singleton.HubEnabled;

        /// <summary>VPB's batched Hub findPackages; calls back once with what the Hub knows.</summary>
        internal static Action<List<string>, Action<Dictionary<string, JSONClass>>> HubFind = delegate(
            List<string> names, Action<Dictionary<string, JSONClass>> done)
        {
            HubBrowse.singleton.FindPackages(names, done, err => done(null));
        };

        private static PackageStatus LiveStatus(string uid)
        {
            var s = new PackageStatus();
            s.Package = uid;
            VarPackage p = FileManager.GetPackage(uid, false);
            string path = p == null ? null : (p.Path ?? "").Replace('\\', '/');
            s.Location = p == null ? "missing"
                : path.StartsWith("AddonPackages/", StringComparison.OrdinalIgnoreCase) ? "addon" : "library";
            try { s.ScanExcluded = p != null && ScanWhitelistManager.Instance.IsPackageScanExcluded(uid, path); } catch { }
            s.RegisteredInVam = VamOnDemandLoader.IsUidAlreadyRegisteredInVam(uid);
            OnDemandSnapshot snap = VamOnDemandLoader.SnapshotState();
            s.OnDemand = snap.RegisteredOnDemand.Contains(uid);
            long failed;
            if (snap.LastFailedTicks.TryGetValue(uid, out failed))
            {
                long ms = (DateTime.UtcNow.Ticks - failed) / TimeSpan.TicksPerMillisecond;
                s.RecentFailure = ms >= 0 && ms < VamOnDemandLoader.FailedRetryCooldownMs;
            }
            try { s.Locked = LockedPackagesManager.Instance != null && LockedPackagesManager.Instance.IsLocked(uid); } catch { }
            try { s.Hidden = VpbHideIndex.IsPackageHidden(uid); } catch { }
            HashSet<string> deps = LiveDependents(uid);
            s.Dependents = deps == null ? 0 : deps.Count;
            if (p != null && p.RecursivePackageDependencies != null)
            {
                foreach (string dep in p.RecursivePackageDependencies)
                    if (!string.IsNullOrEmpty(dep) && !FileManager.IsDependencySatisfiedByInstalled(dep, p))
                        s.MissingDependencies.Add(dep);
            }
            return s;
        }

        /// <summary>VPB's recursive dependency read. NOTE: it clears the set it is given first.</summary>
        internal static Func<string, HashSet<string>, bool> ReadDependencies = VpbLocalDatabase.TryReadRecursiveDependencyUids;

        /// <summary>Adds the package and its recursive dependencies to <paramref name="into"/>.</summary>
        internal static void AddWithDependencies(string uid, HashSet<string> into)
        {
            into.Add(uid);
            var deps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { if (ReadDependencies(uid, deps)) into.UnionWith(deps); } catch { }
        }

        private static List<string> LiveSceneClosure(string sceneRef)
        {
            FileEntry entry = FileManager.GetFileEntry(sceneRef, true);
            if (entry == null) return null;
            var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> direct = SceneLoadingUtils.CollectReferencedPackageUids(entry); // includes the host package
            var owner = entry as VarFileEntry;
            if (direct != null) foreach (string uid in direct) AddWithDependencies(uid, all);
            if (owner != null && owner.Package != null) AddWithDependencies(owner.Package.Uid, all);
            return new List<string>(all);
        }

        private static HashSet<string> LiveDependents(string uid)
        {
            HashSet<string> d;
            return DependencyGraph.TryGetTransitiveDependents(uid, out d) ? d : null;
        }

        private static List<string> LiveMissingNames()
        {
            return FileManager.singleton == null ? new List<string>() : FileManager.singleton.GetMissingDependenciesNames();
        }

        private static List<KeyValuePair<string, int>> LiveInstalledGroups()
        {
            var list = new List<KeyValuePair<string, int>>();
            foreach (VarPackageGroup g in FileManager.GetPackageGroups())
                list.Add(new KeyValuePair<string, int>(g.Name, g.NewestVersion));
            return list;
        }

        internal static JSONClass StatusJson(PackageStatus s)
        {
            var o = new JSONClass();
            o["package"] = s.Package ?? "";
            o["location"] = s.Location ?? "missing";
            o["scanExcluded"].AsBool = s.ScanExcluded;
            o["registeredInVam"].AsBool = s.RegisteredInVam;
            o["onDemand"].AsBool = s.OnDemand;
            o["recentFailure"].AsBool = s.RecentFailure;
            o["locked"].AsBool = s.Locked;
            o["hidden"].AsBool = s.Hidden;
            o["dependents"].AsInt = s.Dependents;
            var missing = new JSONArray();
            if (s.MissingDependencies != null) foreach (string m in s.MissingDependencies) missing.Add(m);
            o["missingDependencies"] = missing;
            return o;
        }

        /// <summary>The version a findPackages row names: latest_version, then version, then the filename's.</summary>
        internal static int HubVersion(JSONClass row)
        {
            if (row == null) return -1;
            int v;
            foreach (string key in new[] { "latest_version", "version" })
            {
                string s = row[key].Value;
                if (!string.IsNullOrEmpty(s) && s != "null" && int.TryParse(s, out v)) return v;
            }
            string fn = row["filename"].Value;
            if (!string.IsNullOrEmpty(fn) && fn.EndsWith(".var", StringComparison.OrdinalIgnoreCase))
            {
                string stem = fn.Substring(0, fn.Length - 4);
                int dot = stem.LastIndexOf('.');
                if (dot >= 0 && int.TryParse(stem.Substring(dot + 1), out v)) return v;
            }
            return -1;
        }
    }
}
