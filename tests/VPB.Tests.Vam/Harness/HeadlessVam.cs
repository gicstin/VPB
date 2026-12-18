using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using VPB.src.util;

namespace VPB.Tests
{
    public static class HeadlessVam
    {
        public const string EcallMarker = "ECall methods must be packaged into a system module";

        private static readonly object Gate = new object();
        private static Harmony _harmony;
        private static readonly List<string> Captured = new List<string>();
        private static readonly List<string> Unresolved = new List<string>();

        public static IEnumerable<string> LogLines
        {
            get { lock (Gate) return Captured.ToArray(); }
        }

        public static IEnumerable<string> UnresolvedSeams
        {
            get { lock (Gate) return Unresolved.ToArray(); }
        }

        public static void Install()
        {
            lock (Gate)
            {
                if (_harmony != null) return;
                _harmony = new Harmony("vpb.tests.headless");

                PatchPrefix(typeof(VPBLogSource), "Log", new[] { typeof(LogLevel), typeof(object), typeof(bool) }, nameof(CaptureLogPrefix));
                // Unity's ColorUtility.TryParseHtmlString is a native (ECall) Harmony cannot patch; VPB's saved
                // filters parse their colours through this wrapper of it.
                PatchPrefix(typeof(QuickFilterEntry), "HexToColor", new[] { typeof(string) }, nameof(HexToColorPrefix));
                // Unity's JsonUtility is native (ECall) and Harmony cannot patch it; VPB writes AutoInstall.txt
                // through this wrapper of it, so headless the write always failed (logged) and no file existed.
                PatchPrefix(typeof(FileEntry), "SetAutoInstallKey", new[] { typeof(string), typeof(bool) }, nameof(SetAutoInstallKeyPrefix));

                VpbSqlite3.SetGameInstallRootForNativeDll(TestEnvironment.VaMPath);
            }
        }

        private static BepInEx.Configuration.ConfigFile _settingsFile;

        public static BepInEx.Configuration.ConfigEntry<T> OverrideSetting<T>(string fieldName, T value)
        {
            lock (Gate)
            {
                if (_settingsFile == null)
                {
                    string path = Path.Combine(
                        Path.GetTempPath(), "vpbtest_settings_" + Guid.NewGuid().ToString("N") + ".cfg");
                    _settingsFile = new BepInEx.Configuration.ConfigFile(path, true);
                }

                FieldInfo field = typeof(Settings).GetField(fieldName,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (field == null)
                    throw new InvalidOperationException(
                        "Settings." + fieldName + " does not exist. OverrideSetting assigns a bound ConfigEntry " +
                        "onto Settings.Instance so a test can pin plugin behaviour that reads it.");

                var entry = _settingsFile.Bind("Tests", fieldName + "_" + Guid.NewGuid().ToString("N"), value, "test override");
                field.SetValue(Settings.Instance, entry);
                return entry;
            }
        }

        private static bool _vamAssembliesLoaded;

        public static void EnsureVamAssembliesLoaded()
        {
            lock (Gate)
            {
                if (_vamAssembliesLoaded) return;
                _vamAssembliesLoaded = true;

                string dir;
                try { dir = Path.GetDirectoryName(new Uri(typeof(HeadlessVam).Assembly.CodeBase).LocalPath); }
                catch { return; }
                if (string.IsNullOrEmpty(dir)) return;

                foreach (string path in Directory.GetFiles(dir, "*.dll"))
                {
                    string name = Path.GetFileNameWithoutExtension(path);
                    if (name.StartsWith("xunit", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.StartsWith("NuGet.", StringComparison.OrdinalIgnoreCase)) continue;

                    try { Assembly.LoadFrom(path); }
                    catch { }
                }
            }
        }

        public static void ClearLog()
        {
            lock (Gate) Captured.Clear();
        }

        public static string LogDump()
        {
            lock (Gate)
            {
                if (Captured.Count == 0) return "(no VPB log output captured)";
                return string.Join(Environment.NewLine, Captured.ToArray());
            }
        }

        public static bool SawEcall()
        {
            lock (Gate)
            {
                for (int i = 0; i < Captured.Count; i++)
                    if (Captured[i].IndexOf(EcallMarker, StringComparison.Ordinal) >= 0) return true;
                return false;
            }
        }

        public static void NeutralizeStaticConstructor(Type type)
        {
            ConstructorInfo cctor = null;
            foreach (ConstructorInfo c in type.GetConstructors(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
            {
                if (c.IsStatic) { cctor = c; break; }
            }

            if (cctor == null)
            {
                Unresolved.Add(type.FullName + "..cctor");
                return;
            }

            MethodInfo prefix = AccessTools.Method(typeof(HeadlessVam), nameof(SkipVoidPrefix));
            _harmony.Patch(cctor, prefix: new HarmonyMethod(prefix));
        }

        public static void PatchPrefix(Type declaringType, string methodName, Type[] argumentTypes, string prefixName)
        {
            MethodBase target = argumentTypes != null
                ? AccessTools.Method(declaringType, methodName, argumentTypes)
                : AccessTools.Method(declaringType, methodName);

            if (target == null)
            {
                Unresolved.Add(Describe(declaringType, methodName, argumentTypes));
                return;
            }

            MethodInfo prefix = AccessTools.Method(typeof(HeadlessVam), prefixName);
            if (prefix == null) throw new InvalidOperationException("HeadlessVam prefix not found: " + prefixName);
            _harmony.Patch(target, prefix: new HarmonyMethod(prefix));
        }

        private static string Describe(Type t, string name, Type[] args)
        {
            string a = "(any)";
            if (args != null)
            {
                var names = new string[args.Length];
                for (int i = 0; i < args.Length; i++) names[i] = args[i].Name;
                a = "(" + string.Join(", ", names) + ")";
            }
            return (t == null ? "<null>" : t.FullName) + "." + name + a;
        }

        public static bool CaptureLogPrefix(LogLevel level, object data)
        {
            lock (Gate) Captured.Add(level + " | " + data);
            return false;
        }

        /// <summary>#RRGGBB or #RRGGBBAA, what VPB writes (ColorUtility.ToHtmlStringRGBA); else white, as VPB.</summary>
        public static bool HexToColorPrefix(string hex, ref UnityEngine.Color __result)
        {
            __result = UnityEngine.Color.white;
            string h = hex ?? "";
            if (h.Length != 7 && h.Length != 9 || h[0] != '#') return false;
            var v = new float[4] { 1f, 1f, 1f, 1f };
            for (int i = 0; i < (h.Length - 1) / 2; i++)
            {
                int b;
                if (!int.TryParse(h.Substring(1 + 2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b)) return false;
                v[i] = b / 255f;
            }
            __result = new UnityEngine.Color(v[0], v[1], v[2], v[3]);
            return false;
        }

        /// <summary>
        /// FileEntry.SetAutoInstallKey with Unity's JsonUtility.ToJson swapped for the same {"names":[...]}
        /// text: the lookup changes, then the whole list is written (a write that fails still throws).
        /// </summary>
        public static bool SetAutoInstallKeyPrefix(string key, bool b)
        {
            if (b) FileEntry.AutoInstallLookup.Add(key);
            else FileEntry.AutoInstallLookup.Remove(key);
            GlobalInfo.EnsurePluginDataInitialized();
            var arr = new SimpleJSON.JSONArray();
            foreach (string n in FileEntry.AutoInstallLookup) arr.Add(n);
            var o = new SimpleJSON.JSONClass();
            o["names"] = arr;
            File.WriteAllText(GlobalInfo.AutoInstallPath, o.ToString());
            return false;
        }

        public static bool ReturnFalsePrefix(ref bool __result)
        {
            __result = false;
            return false;
        }

        public static bool SkipVoidPrefix()
        {
            return false;
        }

        public static string DescribeUnwrapped(Exception ex)
        {
            Exception e = ex;
            while (e is TargetInvocationException && e.InnerException != null) e = e.InnerException;
            while (e is TypeInitializationException && e.InnerException != null) e = e.InnerException;
            return e.GetType().Name + ": " + e.Message;
        }

        public static bool IsEcall(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
                if (e.Message != null && e.Message.IndexOf(EcallMarker, StringComparison.Ordinal) >= 0) return true;
            return false;
        }
    }
}
