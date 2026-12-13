using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>
    /// VPB settings (wave 2 part 5): check_settings and change_settings over an allow-list of settings a user
    /// changes, each read and written the way VPB's own settings panel does (the same field, the same clamp,
    /// the same save). Not a generic editor: key bindings, the startup scene, dependency forcing, VaM-internals
    /// patches and the setting that decides whether compression deletes files stay in VPB's panel.
    /// </summary>
    internal static class VpbMcpSettings
    {
        internal const string CheckTool = "check_settings";
        internal const string ChangeTool = "change_settings";

        internal static Func<VPBConfig> Config;
        internal static Func<Settings> Bep;

        static VpbMcpSettings() { ResetSeams(); }

        internal static void ResetSeams()
        {
            Config = () => VPBConfig.Instance;
            Bep = () => Settings.Instance;
        }

        private sealed class Setting
        {
            internal string Key, Type, Effect, About;
            internal int Min, Max;
            internal string[] Options;
            /// <summary>The value as a canonical string, or null when VPB has not loaded it.</summary>
            internal Func<string> Get;
            internal Func<string> Default;
            /// <summary>Writes a validated canonical value and saves as VPB's panel does.</summary>
            internal Action<string> Set;
            /// <summary>VPB's own clamp for an int, or null.</summary>
            internal Func<int, int> Clamp;
        }

        private static string B(bool v) { return v ? "true" : "false"; }

        private static Setting Cfg(string key, string effect, string about, Func<VPBConfig, bool> get, Action<VPBConfig, bool> set, bool notify)
        {
            return new Setting
            {
                Key = key, Type = "bool", Effect = effect, About = about,
                Get = () => { VPBConfig c = Config(); return c == null ? null : B(get(c)); },
                Default = () => B(get(new VPBConfig())),
                Set = v => { VPBConfig c = Config(); set(c, v == "true"); c.Save(notify); },
            };
        }

        private static Setting Bool(string key, string effect, string about, Func<Settings, ConfigEntry<bool>> entry)
        {
            return new Setting
            {
                Key = key, Type = "bool", Effect = effect, About = about,
                Get = () => { ConfigEntry<bool> e = Entry(entry); return e == null ? null : B(e.Value); },
                Default = () => { ConfigEntry<bool> e = Entry(entry); return e == null ? null : B((bool)e.DefaultValue); },
                Set = v => { Entry(entry).Value = v == "true"; Settings.SaveConfig(); },
            };
        }

        private static ConfigEntry<T> Entry<T>(Func<Settings, ConfigEntry<T>> entry)
        {
            Settings s = Bep();
            return s == null ? null : entry(s);
        }

        private static readonly string[] Strictness = { "Exact swap", "What it hides", "Anything in the way" };
        private static readonly string[] BlockMessages = { "Off", "VR Only", "Desktop Only", "Both" };

        private static readonly Setting[] Table =
        {
            Bool("textureCompression", "next use", "VPB writes a compressed (Zstd) copy of each texture to its cache and loads that next time.", s => s.EnableZstdCompression),
            new Setting
            {
                Key = "compressionLevel", Type = "int", Min = 1, Max = 22, Effect = "next use",
                About = "Zstd level for VPB's compressed textures: higher packs smaller but compresses slower (1 to 22).",
                Get = () => { ConfigEntry<int> e = Entry(s => s.ZstdCompressionLevel); return e == null ? null : e.Value.ToString(); },
                Default = () => { ConfigEntry<int> e = Entry(s => s.ZstdCompressionLevel); return e == null ? null : ((int)e.DefaultValue).ToString(); },
                Set = v => { Entry(s => s.ZstdCompressionLevel).Value = int.Parse(v); Settings.SaveConfig(); },
            },
            Bool("downscale8kTextures", "next use", "Shrink 8K textures to 4K before VPB caches them (less memory, less detail).", s => s.Downscale8kTo4kBeforeZstdCache),
            Bool("autoPage", "now", "The gallery turns pages as you scroll.", s => s.AutoPageEnabled),
            Bool("hairSwapKeepVisible", "next use", "When VPB replaces hair, the old hair stays until the new hair has loaded.", s => s.HairSwapKeepVisibleUntilLoaded),
            Bool("returnToSceneViewOnStartup", "next start", "VaM starts in the scene view, skipping its main menu (ignored when VPB has a startup scene).", s => s.ReturnToSceneViewOnStartup),
            Bool("pluginConsolidateCslist", "next use", "The Plugins tab shows a multi-file plugin as one row (its .cslist).", s => s.PluginConsolidateCslist),
            Bool("syncRefreshOnPresetLoad", "next use", "Before applying a preset from the gallery, VPB refreshes VaM's file list so the preset finds new content.", s => s.SyncRefreshOnPresetLoad),
            Cfg("replaceByFit", "next use", "Replace (gallery right-click or drag) takes off worn items that share the new item's place on the body.", c => c.ClothingReplaceUseGeometry, (c, v) => c.ClothingReplaceUseGeometry = v, true),
            new Setting
            {
                Key = "replaceStrictness", Type = "choice", Options = Strictness, Effect = "next use",
                About = "With replaceByFit, what Replace takes off: 'Anything in the way' (default), 'What it hides', or 'Exact swap' (only a matching item).",
                Get = () => { VPBConfig c = Config(); return c == null ? null : StrictnessName(c.ClothingReplaceStrictness); },
                Default = () => StrictnessName(new VPBConfig().ClothingReplaceStrictness),
                Set = v => { VPBConfig c = Config(); c.ClothingReplaceStrictness = Array.IndexOf(Strictness, v); c.Save(true); },
            },
            new Setting
            {
                Key = "sceneImportCacheMb", Type = "int", Min = VPBConfig.SceneImportCacheLimitMbMin, Max = VPBConfig.SceneImportCacheLimitMbMax, Effect = "now",
                About = "Memory VPB may use to keep donor scenes it read for import, in MB.",
                Clamp = VPBConfig.ClampSceneImportCacheLimitMb,
                Get = () => { VPBConfig c = Config(); return c == null ? null : VPBConfig.ClampSceneImportCacheLimitMb(c.SceneImportCacheLimitMb).ToString(); },
                Default = () => VPBConfig.SceneImportCacheLimitMbDefault.ToString(),
                Set = v => { VPBConfig c = Config(); c.SceneImportCacheLimitMb = int.Parse(v); c.Save(false); },
            },
            new Setting
            {
                Key = "blockInGameMessages", Type = "choice", Options = BlockMessages, Effect = "now",
                About = "Hide VaM's in-game error and warning popups: Off, VR Only, Desktop Only or Both.",
                Get = () => { VPBConfig c = Config(); return c == null ? null : (c.BlockInGameMessages ?? "Off"); },
                Default = () => new VPBConfig().BlockInGameMessages,
                Set = v => { VPBConfig c = Config(); c.BlockInGameMessages = v; c.Save(false); },
            },
            Cfg("hideMissingDependencyLogs", "now", "Leave VaM's 'Missing addon package ... depends on ...' lines out of its error log.", c => c.HideMissingDependencyLogs, (c, v) => c.HideMissingDependencyLogs = v, false),
            Cfg("clearInGameLogsOnSceneLaunch", "next scene load", "Clear VaM's in-game error log when a scene is launched from the gallery.", c => c.ClearInGameLogsOnSceneLaunch, (c, v) => c.ClearInGameLogsOnSceneLaunch = v, false),
            Cfg("autoGenderFilter", "now", "The gallery shows only looks and clothing for the selected person's gender.", c => c.GalleryAutoGenderFilter, (c, v) => c.GalleryAutoGenderFilter = v, true),
            Cfg("collapseOnSceneLaunch", "next scene load", "The gallery folds away when a scene is launched from it.", c => c.GalleryCollapseOnSceneLaunch, (c, v) => c.GalleryCollapseOnSceneLaunch = v, true),
            Cfg("manualRefreshOnly", "now", "The gallery refreshes its lists only when asked, not on every change.", c => c.GalleryManualRefreshOnly, (c, v) => c.GalleryManualRefreshOnly = v, true),
        };

        internal static readonly string[] Keys = KeysOf();

        private static string[] KeysOf()
        {
            var k = new string[Table.Length];
            for (int i = 0; i < Table.Length; i++) k[i] = Table[i].Key;
            return k;
        }

        private static string StrictnessName(int v)
        {
            return v <= 0 ? Strictness[0] : v >= 2 ? Strictness[2] : Strictness[1];
        }

        private static Setting Find(string key)
        {
            foreach (Setting s in Table) if (s.Key == key) return s;
            return null;
        }

        private static string Unknown(string key)
        {
            return "'" + key + "' is not one of the settings these tools change (" + string.Join(", ", Keys)
                + "); the rest stay in VPB's settings panel";
        }

        /// <summary>A choice goes under its own string key (name -> "choice", "before" -> "beforeChoice"):
        /// vam-mcp types a quoted value only where the schema allows numbers or booleans and not strings.</summary>
        private static void Put(JSONClass c, string name, Setting s, string v)
        {
            if (v == null) return;
            if (s.Type == "bool") c[name].AsBool = v == "true";
            else if (s.Type == "int") c[name].AsInt = int.Parse(v);
            else c[name == "value" ? "choice" : name + "Choice"] = v;
        }

        private static JSONClass Describe(Setting s)
        {
            var c = new JSONClass();
            c["key"] = s.Key;
            c["type"] = s.Type;
            if (s.Type == "int") { c["min"].AsInt = s.Min; c["max"].AsInt = s.Max; }
            if (s.Options != null) { var o = new JSONArray(); foreach (string x in s.Options) o.Add(x); c["options"] = o; }
            c["effect"] = s.Effect;
            c["about"] = s.About;
            string v = s.Get();
            if (v == null) c["unavailable"] = "VPB has not loaded this setting (VPB not started yet)";
            Put(c, "value", s, v);
            Put(c, "default", s, s.Default());
            return c;
        }

        /// <summary>A canonical value for s from a JSON value, or null with problem set.</summary>
        private static string Parse(Setting s, JSONNode n, out string problem, out string note)
        {
            problem = null;
            note = null;
            string raw = n == null ? null : n.Value;
            if (n == null || n is JSONClass || n is JSONArray) raw = null;
            if (s.Type == "bool")
            {
                if (raw == "true" || raw == "false") return raw;
                problem = "'" + s.Key + "' must be true or false";
                return null;
            }
            if (s.Type == "int")
            {
                int v;
                if (raw == null || !int.TryParse(raw, out v)) { problem = "'" + s.Key + "' must be a whole number, " + s.Min + " to " + s.Max; return null; }
                int c = s.Clamp != null ? s.Clamp(v) : Math.Max(s.Min, Math.Min(s.Max, v));
                if (c != v) note = "clamped to " + c + " (VPB's range is " + s.Min + " to " + s.Max + ")";
                return c.ToString();
            }
            if (raw != null && Array.IndexOf(s.Options, raw) >= 0) return raw;
            problem = "'" + s.Key + "' must be one of: " + string.Join(", ", s.Options);
            return null;
        }

        private static VamMcpTools.Result Get(VamMcpTools.Args a, bool all)
        {
            var list = new JSONArray();
            if (all) foreach (Setting s in Table) list.Add(Describe(s));
            else
                foreach (JSONNode k in (JSONArray)a.Node("keys"))
                {
                    Setting s = Find(k.Value);
                    if (s == null) return VamMcpTools.Error(Unknown(k.Value));
                    list.Add(Describe(s));
                }
            var c = new JSONClass();
            c["settings"] = list;
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result Apply(List<KeyValuePair<Setting, string>> wanted, Dictionary<Setting, string> notes)
        {
            foreach (KeyValuePair<Setting, string> w in wanted)
                if (w.Key.Get() == null)
                    return VamMcpTools.Error("VPB has not loaded '" + w.Key.Key + "' yet (it loads its settings when it starts); nothing was changed");
            var changed = new JSONArray();
            var unchanged = new JSONArray();
            var notApplied = new JSONArray();
            foreach (KeyValuePair<Setting, string> w in wanted)
            {
                Setting s = w.Key;
                string before = s.Get();
                if (before == w.Value) { unchanged.Add(s.Key); continue; }
                s.Set(w.Value);
                string after = s.Get();
                var row = new JSONClass();
                row["key"] = s.Key;
                Put(row, "before", s, before);
                Put(row, "after", s, after);
                row["effect"] = s.Effect;
                string note;
                if (notes.TryGetValue(s, out note)) row["note"] = note;
                if (after != w.Value)
                {
                    row["reason"] = "VPB holds a different value after the change";
                    notApplied.Add(row);
                }
                else changed.Add(row);
            }
            var c = new JSONClass();
            c["changed"] = changed;
            c["unchanged"] = unchanged;
            if (notApplied.Count > 0) c["notApplied"] = notApplied;
            return VamMcpTools.Ok(c);
        }

        private static VamMcpTools.Result SetValues(VamMcpTools.Args a)
        {
            var wanted = new List<KeyValuePair<Setting, string>>();
            var notes = new Dictionary<Setting, string>();
            foreach (KeyValuePair<string, JSONNode> kv in (JSONClass)a.Node("values"))
            {
                Setting s = Find(kv.Key);
                if (s == null) return VamMcpTools.Error(Unknown(kv.Key) + "; nothing was changed");
                string problem, note;
                string v = Parse(s, kv.Value, out problem, out note);
                if (v == null) return VamMcpTools.Error(problem + "; nothing was changed");
                if (note != null) notes[s] = note;
                wanted.Add(new KeyValuePair<Setting, string>(s, v));
            }
            return Apply(wanted, notes);
        }

        private static VamMcpTools.Result Reset(VamMcpTools.Args a)
        {
            var wanted = new List<KeyValuePair<Setting, string>>();
            foreach (JSONNode k in (JSONArray)a.Node("keys"))
            {
                Setting s = Find(k.Value);
                if (s == null) return VamMcpTools.Error(Unknown(k.Value) + "; nothing was changed");
                string d = s.Default();
                if (d == null) return VamMcpTools.Error("VPB has not loaded '" + s.Key + "' yet; nothing was changed");
                wanted.Add(new KeyValuePair<Setting, string>(s, d));
            }
            return Apply(wanted, new Dictionary<Setting, string>());
        }

        // ---- Declarations ----

        private static readonly string[] None = new string[0];

        private static readonly VpbMcpModeTool Check = new VpbMcpModeTool(CheckTool, new[]
        {
            new VpbMcpModeTool.Mode("list", None, None, a => Get(a, true)),
            new VpbMcpModeTool.Mode("get", new[] { "keys" }, None, a => Get(a, false)),
        }, new[] { "keys" }, ValueProblem);

        private static readonly VpbMcpModeTool Change = new VpbMcpModeTool(ChangeTool, new[]
        {
            new VpbMcpModeTool.Mode("set", new[] { "values" }, None, SetValues),
            new VpbMcpModeTool.Mode("reset", new[] { "keys" }, None, Reset),
        }, new[] { "values", "keys" }, ValueProblem);

        internal static VamMcpTools.Result RunCheck(VamMcpTools.Args a) { return Check.Run(a); }
        internal static VamMcpTools.Result RunChange(VamMcpTools.Args a) { return Change.Run(a); }

        private static string ValueProblem(string arg, VamMcpTools.Args a)
        {
            if (arg == "values")
            {
                JSONClass v = a.Node(arg) as JSONClass;
                return v == null || v.Count < 1 ? "'values' must be an object of 1 or more settings, e.g. {\"autoPage\": true}" : null;
            }
            JSONArray list = a.Node(arg) as JSONArray;
            if (list == null || list.Count < 1 || list.Count > Table.Length) return "'keys' must hold 1 to " + Table.Length + " setting keys";
            foreach (JSONNode n in list)
                if (n == null || n is JSONClass || n is JSONArray || string.IsNullOrEmpty(n.Value))
                    return "'keys' must hold only non-empty strings";
            return null;
        }

        private static int ArgType(string arg)
        {
            return arg == "values" ? VamMcpTools.ArgType.Object : VamMcpTools.ArgType.Array;
        }

        private static string ArgDescription(string arg)
        {
            return arg == "values"
                ? "set: an object of setting key to new value, e.g. {\"autoPage\": true, \"replaceStrictness\": \"Exact swap\"}."
                : "Setting keys as check_settings list gives them.";
        }

        internal static void Declare(Func<string, VamMcpTools.ToolBuilder> tool)
        {
            Check.Declare(tool(CheckTool)
                .Title("Check VPB's settings")
                .Description(
                    "Read VPB's settings that these tools can change; nothing is changed. list: every one, with its "
                    + "type, range or options, VPB's default, the value now (a choice's under choice), and when a change takes effect (now, "
                    + "next use, next scene load, next start). get: the given keys. The other VPB settings (key "
                    + "bindings, the startup scene, dependency forcing, loader patches, compression deleting files) "
                    + "stay in VPB's own settings panel.")
                .Read(), ArgType, ArgDescription, OutputSchemaOf(CheckTool));
            Change.Declare(tool(ChangeTool)
                .Title("Change VPB's settings")
                .Description(
                    "Change VPB's settings as its own settings panel does, saved to VPB's config at once. set: "
                    + "the given keys to new values (check_settings list gives keys, types and options); a number "
                    + "outside VPB's range is clamped to it, with a note. reset: the given keys back to VPB's "
                    + "default. Any wrong key or value refuses the whole call, changing nothing. Returns each "
                    + "change with before, after (read back from VPB) and when it takes effect.")
                .Mutate(), ArgType, ArgDescription, OutputSchemaOf(ChangeTool));
        }

        internal static string OutputSchemaOf(string tool)
        {
            const string S = VpbMcpTagTools.SchemaString, I = VpbMcpTagTools.SchemaInteger, A = VpbMcpTagTools.IntOrBool;
            if (tool == CheckTool)
                return VpbMcpTagTools.Obj("settings", VpbMcpTagTools.Arr(VpbMcpTagTools.Obj(
                    "key", S, "type", S, "min", I, "max", I, "options", VpbMcpTagTools.StringList, "effect", S,
                    "about", S, "value", A, "default", A, "choice", S, "defaultChoice", S, "unavailable", S)));
            string row = VpbMcpTagTools.Obj("key", S, "before", A, "after", A, "beforeChoice", S, "afterChoice", S,
                "effect", S, "note", S, "reason", S);
            return VpbMcpTagTools.Obj("changed", VpbMcpTagTools.Arr(row), "unchanged", VpbMcpTagTools.StringList,
                "notApplied", VpbMcpTagTools.Arr(row));
        }
    }
}
