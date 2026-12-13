using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using VPB.src.util;

namespace VPB
{
    internal sealed class PackagePathProbeCache
    {
        sealed class GroupPaths
        {
            internal long Recorded;
            internal readonly Dictionary<string, string> Paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        readonly object sync = new object();
        readonly Dictionary<string, GroupPaths> groups = new Dictionary<string, GroupPaths>(StringComparer.OrdinalIgnoreCase);
        readonly int capacity;
        readonly long ttlTicks;
        long inventoryStamp = long.MinValue;
        static readonly string[] Roots = { "AddonPackages", "AllPackages" };
        static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

        internal PackagePathProbeCache(int capacity, long ttlTicks)
        {
            this.capacity = Math.Max(1, capacity);
            this.ttlTicks = Math.Max(0, ttlTicks);
        }

        internal string Find(string uid, long stamp, long nowTicks)
        {
            if (string.IsNullOrEmpty(uid) || uid.IndexOfAny(InvalidNameChars) >= 0) return null;
            int dot = uid.LastIndexOf('.');
            if (dot <= 0) return null;
            string group = uid.Substring(0, dot);
            lock (sync)
            {
                if (inventoryStamp != stamp)
                {
                    groups.Clear();
                    inventoryStamp = stamp;
                }
                GroupPaths cached;
                string path;
                if (groups.TryGetValue(group, out cached) && nowTicks >= cached.Recorded && nowTicks - cached.Recorded < ttlTicks)
                {
                    if (!cached.Paths.TryGetValue(uid, out path)) return null;
                    if (File.Exists(path)) return path;
                }
                groups.Remove(group);
                var scanned = new GroupPaths { Recorded = nowTicks };
                bool complete = true;
                long started = VpbPerfDiag.CachedEnabled ? Stopwatch.GetTimestamp() : 0;
                foreach (string root in Roots)
                {
                    try
                    {
                        if (!Directory.Exists(root)) continue;
                        foreach (string file in Directory.GetFiles(root, group + ".*.var", SearchOption.AllDirectories))
                        {
                            string foundUid = Path.GetFileNameWithoutExtension(file);
                            if (!scanned.Paths.ContainsKey(foundUid)) scanned.Paths.Add(foundUid, file.Replace('\\', '/'));
                        }
                    }
                    catch (Exception ex)
                    {
                        complete = false;
                        VPBLogger.Files.LogWarning("[VPB OnDemand] Package path scan failed group=" + group + " root=" + root + " | " + ex);
                    }
                }
                if (started != 0)
                    LogUtil.PerfAdd("vam_package_path_scan", (Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency, 0, !complete);
                if (complete)
                {
                    if (groups.Count >= capacity) groups.Clear();
                    groups[group] = scanned;
                }
                return scanned.Paths.TryGetValue(uid, out path) ? path : null;
            }
        }

        internal void Clear()
        {
            lock (sync) groups.Clear();
        }
    }
}
