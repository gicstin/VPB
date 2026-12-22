// SPDX-License-Identifier: MIT
// VamMcpTools -- publish MCP tools from your VaM plugin with one file.
//
// Copyright (c) 2026 Holomancer. MIT licence: copy this file into your own plugin (add it to your
// .cslist), keep this header. https://github.com/holomancer/vam-mcp (examples/README.md is the
// author guide).
//
// WHAT IT DOES FOR YOU
//   The vam-mcp hub lets an AI agent call tools your plugin declares. It talks to your plugin
//   through four storables (the "ABI"); this class implements all four, so you only describe your
//   tools and write their code:
//     * builds the manifest (names, descriptions, argument schemas, your output schema);
//     * registers vamMcpManifest / vamMcpArgs / vamMcpInvoke / vamMcpResult, never saved into scenes;
//     * dispatches a call to your handler by tool name, checks required arguments and their types
//       (VaM's SimpleJSON carries every value as a quoted string) and refuses unknown ones;
//     * turns an exception into an error result the agent can read;
//     * echoes the hub's call id on every result;
//     * runs a multi-frame job to completion from your Update(), answering "pending" meanwhile;
//     * can also publish an argument-less tool as a Keybindings command (off unless you ask).
//
// USE IT
//   using System.Collections.Generic;
//   using VamMcpToolkit;
//   ...
//   VamMcpTools _tools;
//   public override void Init()
//   {
//       _tools = new VamMcpTools(this, "MyPlugin");          // the Keybindings namespace
//       _tools.Tool("count_atoms").Title("Count atoms").Description("Counts the atoms in the scene.")
//             .Read()
//             .Handler(delegate (VamMcpTools.Args a) { ...; return VamMcpTools.Ok(json); });
//       _tools.Register();                                    // last: builds the manifest
//   }
//   void Update() { if (_tools != null) _tools.Tick(); }       // only needed for Job tools
//   void OnDestroy() { if (_tools != null) _tools.Dispose(); }
//   // Only if a tool calls .KeybindingCommand(): Keybindings asks YOUR script for its commands.
//   public void OnBindingsListRequested(List<object> bindings) { _tools.AddBindings(bindings); }
//
// WHO CAN CALL YOUR TOOLS
//   An agent, through vam-mcp, once the user has approved your plugin. But vamMcpInvoke is an
//   ordinary VaM action: a scene trigger or another plugin in VaM can also write vamMcpArgs and fire
//   it, with no approval. (The library clears the arguments after each call, so firing it again does
//   not replay the last one.) A Keybindings command needs no approval at all. Write each tool so it
//   is safe whoever calls it.
//
// RULES VaM SETS (this file follows them; keep to them in your own code)
//   * No System.Reflection and no GetType(): VaM's plugin sandbox refuses them at load.
//   * Do not enumerate .Keys or .Values of a Dictionary: VaM's in-game compiler cannot.
//   * Do not declare an enum: VaM's script compiler crashes the whole game on one. Use int
//     constants in a static class (as ArgType below does).
//   * Everything runs on VaM's main thread. A handler that blocks freezes the whole game; anything
//     slow is a Job (one Step() per frame). The hub waits about ten seconds for a call in total.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SimpleJSON;
using UnityEngine;

namespace VamMcpToolkit
{
    public sealed class VamMcpTools
    {
        /// <summary>This file's version, recorded in the manifest as "VamMcpTools/&lt;version&gt;".</summary>
        public const string LibraryVersion = "2";

        /// <summary>How many Tick()s a Job may take before it is ended as unfinished. At 60 fps this
        /// is four seconds; the hub stops waiting for a call after about ten.</summary>
        public const int DefaultMaxSteps = 240;

        /// <summary>An argument's type. Int constants, NOT an enum: an enum declaration makes VaM's
        /// own script compiler crash the whole game (seen live, 2026-11-18).</summary>
        public static class ArgType
        {
            public const int String = 0;
            public const int Number = 1;
            public const int Integer = 2;
            public const int Boolean = 3;
            public const int Object = 4;
            public const int Array = 5;
        }

        public delegate Result Handler(Args args);
        public delegate Job JobFactory(Args args);

        /// <summary>Work that takes more than a frame. Step() runs once per Tick(); return null while
        /// still working, then Ok(...) or Error(...). A job that has not finished after MaxSteps
        /// steps is ended with an error, so a stuck job cannot keep the plugin busy for ever.</summary>
        public abstract class Job
        {
            public virtual int MaxSteps { get { return DefaultMaxSteps; } }
            public abstract Result Step();
        }

        public sealed class Result
        {
            internal readonly string Status;
            internal readonly JSONNode Content;
            internal readonly string Message;

            internal Result(string status, JSONNode content, string message)
            {
                Status = status;
                Content = content;
                Message = message;
            }
        }

        public static Result Ok(JSONNode content) { return new Result("ok", content, null); }

        public static Result Error(string message) { return new Result("error", null, message); }

        /// <summary>A call's arguments, already checked against the tool's declared ones.</summary>
        public sealed class Args
        {
            readonly JSONClass _args;

            internal Args(JSONClass args) { _args = args; }

            public bool Has(string name) { return _args != null && _args.HasKey(name); }

            public JSONNode Node(string name) { return Has(name) ? _args[name] : null; }

            public string Str(string name) { return Has(name) ? _args[name].Value : null; }

            public float Num(string name)
            {
                float f;
                return Has(name) && TryNumber(_args[name], out f) ? f : 0f;
            }

            public int Int(string name)
            {
                int i;
                return Has(name) && TryInteger(_args[name], out i) ? i : 0;
            }

            public bool Bool(string name)
            {
                bool b;
                return Has(name) && TryBoolean(_args[name], out b) && b;
            }
        }

        internal sealed class ArgSpec
        {
            public string Name;
            public int Type;
            public bool Required;
            public string Description;
        }

        public sealed class ToolBuilder
        {
            internal readonly string Name;
            internal string TitleText;
            internal string DescriptionText = "";
            internal string Permission = "destructive";
            internal readonly List<ArgSpec> ArgList = new List<ArgSpec>();
            internal string OutputSchema;
            internal Handler HandlerFn;
            internal JobFactory JobFn;
            internal Predicate<Args> InstantFn;
            internal bool Keybinding;

            internal ToolBuilder(string name) { Name = name; }

            public ToolBuilder Title(string title) { TitleText = title; return this; }

            public ToolBuilder Description(string text) { DescriptionText = text ?? ""; return this; }

            /// <summary>Declares the tool only reads. The hub still asks the user before any plugin
            /// tool runs (every plugin tool counts as destructive there): this is for the agent.</summary>
            public ToolBuilder Read() { Permission = "read"; return this; }

            public ToolBuilder Mutate() { Permission = "mutate"; return this; }

            public ToolBuilder Arg(string name, int type, bool required, string description)
            {
                var spec = new ArgSpec();
                spec.Name = name;
                spec.Type = type;
                spec.Required = required;
                spec.Description = description ?? "";
                ArgList.Add(spec);
                return this;
            }

            /// <summary>Your result's JSON Schema, as strict JSON text (an object schema). Published to
            /// the agent once the user approves your plugin; keep to simple keywords (see the guide).</summary>
            public ToolBuilder Output(string schemaJson) { OutputSchema = schemaJson; return this; }

            public ToolBuilder Handler(Handler handler) { HandlerFn = handler; return this; }

            public ToolBuilder Job(JobFactory factory) { JobFn = factory; return this; }

            /// <summary>For a Job tool some of whose calls are quick (a mode that only reads, or an
            /// undo): when this says a call is instant, its job must finish on its first step, and the
            /// call runs and answers at once, even while another job is running.</summary>
            public ToolBuilder InstantWhen(Predicate<Args> instant) { InstantFn = instant; return this; }

            /// <summary>Also publish this tool as a Keybindings command. Only for a tool with no
            /// arguments and a Handler (Keybindings carries actions only). A Keybindings command needs
            /// no approval: anyone, the agent included, can run it. Offer only what you would expose
            /// anyway.</summary>
            public ToolBuilder KeybindingCommand() { Keybinding = true; return this; }
        }

        const string ManifestParam = "vamMcpManifest";
        const string ArgsParam = "vamMcpArgs";
        const string InvokeAction = "vamMcpInvoke";
        const string ResultParam = "vamMcpResult";

        readonly JSONStorable _owner;
        readonly string _namespace;
        readonly List<ToolBuilder> _tools = new List<ToolBuilder>();
        readonly Dictionary<string, ToolBuilder> _byName = new Dictionary<string, ToolBuilder>();
        JSONStorableString _manifest;
        JSONStorableString _args;
        JSONStorableString _result;
        JSONStorableAction _invoke;
        readonly List<JSONStorableAction> _commands = new List<JSONStorableAction>();
        string _manifestText;
        bool _registered;
        bool _disposed;
        bool _announced;
        Job _job;
        string _jobCallId;
        string _jobTool;
        int _jobSteps;

        /// <summary>The host is usually your MVRScript. A BepInEx plugin passes a JSONStorable
        /// component of its own instead; Keybindings commands need an MVRScript host.</summary>
        public VamMcpTools(JSONStorable owner) : this(owner, "VamMcpTools") { }

        public VamMcpTools(JSONStorable owner, string keybindingNamespace)
        {
            if (owner == null) throw new ArgumentNullException("owner");
            _owner = owner;
            _namespace = string.IsNullOrEmpty(keybindingNamespace) ? "VamMcpTools" : keybindingNamespace;
        }

        /// <summary>The manifest Register() built (null before). The hub refuses an agent's read of
        /// vamMcpManifest, so log this to see it: SuperController.LogMessage(_tools.ManifestJson).</summary>
        public string ManifestJson { get { return _manifestText; } }

        /// <summary>Starts describing a tool. Every tool must be added before Register().</summary>
        public ToolBuilder Tool(string name)
        {
            if (_disposed) throw new InvalidOperationException("VamMcpTools: used after Dispose()");
            if (_registered) throw new InvalidOperationException(
                "VamMcpTools: tool '" + name + "' added after Register(); add every tool first");
            if (!ValidName(name)) throw new ArgumentException(
                "VamMcpTools: a tool name is 1 to 47 letters, digits, '_' or '-': '" + name + "'");
            if (_byName.ContainsKey(name)) throw new ArgumentException(
                "VamMcpTools: tool '" + name + "' is declared twice");
            var tool = new ToolBuilder(name);
            _tools.Add(tool);
            _byName[name] = tool;
            return tool;
        }

        /// <summary>Checks every tool, builds the manifest and registers the four storables. Call it
        /// once, at the end of Init().</summary>
        public void Register()
        {
            if (_disposed) throw new InvalidOperationException("VamMcpTools: used after Dispose()");
            if (_registered) throw new InvalidOperationException("VamMcpTools: Register() called twice");
            for (int i = 0; i < _tools.Count; i++) Check(_tools[i], (_owner as MVRScript) != null);
            _manifestText = BuildManifest();
            _manifest = new JSONStorableString(ManifestParam, _manifestText);
            _args = new JSONStorableString(ArgsParam, "");
            _result = new JSONStorableString(ResultParam, "");
            _manifest.isStorable = _manifest.isRestorable = false;
            _args.isStorable = _args.isRestorable = false;
            _result.isStorable = _result.isRestorable = false;
            _owner.RegisterString(_manifest);
            _owner.RegisterString(_args);
            _owner.RegisterString(_result);
            _invoke = new JSONStorableAction(InvokeAction, OnInvoke);
            _owner.RegisterAction(_invoke);
            for (int i = 0; i < _tools.Count; i++)
            {
                if (!_tools[i].Keybinding) continue;
                var tool = _tools[i];
                _commands.Add(new JSONStorableAction(tool.Name, delegate { RunCommand(tool); }));
            }
            _registered = true;
            if (_commands.Count > 0 && SuperController.singleton != null)
            {
                SuperController.singleton.BroadcastMessage("OnActionsProviderAvailable",
                    _owner, SendMessageOptions.DontRequireReceiver);
                _announced = true;
            }
        }

        /// <summary>Advances a running Job by one step. Call it from your Update().</summary>
        public void Tick()
        {
            if (_job == null) return;
            _jobSteps++;
            Result outcome;
            try { outcome = _job.Step(); }
            catch (Exception e) { outcome = Error(Failure(_jobTool, e)); }
            if (outcome == null && _jobSteps >= _job.MaxSteps)
                outcome = Error(_jobTool + ": the job did not finish within " + _job.MaxSteps
                    + " frames, so it was stopped");
            string callId = _jobCallId;
            if (outcome == null)
            {
                // Still working. Re-assert "pending" for THIS call: the single result slot may have
                // been overwritten by another writer since the last frame.
                Write(new Result("pending", null, null), callId);
                return;
            }
            string tool = _jobTool;
            _job = null;
            _jobCallId = null;
            _jobTool = null;
            WriteOutcome(outcome, callId, tool + ": the job finished but its result could not be written");
        }

        /// <summary>For your plugin's public OnBindingsListRequested(List&lt;object&gt;): adds the
        /// tools that opted in with KeybindingCommand().</summary>
        public void AddBindings(List<object> bindings)
        {
            if (bindings == null || _commands.Count == 0) return;
            var ns = new Dictionary<string, string>();
            ns["Namespace"] = _namespace;
            bindings.Add(ns);
            for (int i = 0; i < _commands.Count; i++) bindings.Add(_commands[i]);
        }

        /// <summary>Withdraws everything Register() added. Call it from OnDestroy(). The object
        /// cannot be used again afterwards.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (!_registered) return;
            _owner.DeregisterString(_manifest);
            _owner.DeregisterString(_args);
            _owner.DeregisterString(_result);
            _owner.DeregisterAction(_invoke);
            if (_announced && SuperController.singleton != null)
                SuperController.singleton.BroadcastMessage("OnActionsProviderDestroyed",
                    _owner, SendMessageOptions.DontRequireReceiver);
            _announced = false;
            _commands.Clear();
            _job = null;
            _jobCallId = null;
            _jobTool = null;
        }

        // ---------------------------------------------------------------------------- dispatch

        void OnInvoke()
        {
            string callId = null;
            string running = null;
            JSONClass args = null;
            string raw = _args.val;
            // Consumed: a trigger firing vamMcpInvoke again must not replay this call.
            _args.val = "";
            if (!string.IsNullOrEmpty(raw))
            {
                try { args = JSON.Parse(raw) as JSONClass; }
                catch (Exception) { args = null; }
            }
            if (args == null)
            {
                WriteOutcome(Error("the call's arguments are not a JSON object"), null, "error");
                return;
            }
            // The hub splices `tool` and `callId` in LAST, so these are its own, never a caller's.
            string name = args.HasKey("tool") ? args["tool"].Value : null;
            callId = args.HasKey("callId") ? args["callId"].Value : null;
            args.Remove("tool");
            args.Remove("callId");
            ToolBuilder tool;
            if (name == null || !_byName.TryGetValue(name, out tool))
            {
                WriteOutcome(Error("no tool '" + name + "' in this plugin"), callId, "error");
                return;
            }
            running = tool.Name;
            string problem = CheckArgs(tool, args);
            if (problem != null)
            {
                WriteOutcome(Error(tool.Name + ": " + problem), callId, "error");
                return;
            }
            if (tool.JobFn != null)
            {
                StartJob(tool, args, callId);
                return;
            }
            Result result;
            try { result = tool.HandlerFn(new Args(args)); }
            catch (Exception e) { result = Error(Failure(running, e)); }
            WriteOutcome(result ?? Error(tool.Name + ": the tool returned no result"), callId,
                tool.Name + ": the tool ran but its result could not be written; check its effect "
                + "before calling it again");
        }

        void StartJob(ToolBuilder tool, JSONClass args, string callId)
        {
            if (IsInstant(tool, args))
            {
                RunInstant(tool, args, callId);
                return;
            }
            if (_job != null)
            {
                WriteOutcome(Error(tool.Name + ": busy with '" + _jobTool
                    + "'; call again once it has finished"), callId, "error");
                return;
            }
            Job job;
            try { job = tool.JobFn(new Args(args)); }
            catch (Exception e)
            {
                WriteOutcome(Error(Failure(tool.Name, e)), callId, "error");
                return;
            }
            if (job == null)
            {
                WriteOutcome(Error(tool.Name + ": the tool started no work"), callId, "error");
                return;
            }
            _job = job;
            _jobCallId = callId;
            _jobTool = tool.Name;
            _jobSteps = 0;
            Write(new Result("pending", null, null), callId);
        }

        static bool IsInstant(ToolBuilder tool, JSONClass args)
        {
            if (tool.InstantFn == null) return false;
            try { return tool.InstantFn(new Args(args)); }
            catch (Exception) { return false; }
        }

        /// <summary>A call the tool says is instant: its job runs one step now and answers, beside any
        /// job already running (which keeps its slot and its call id).</summary>
        void RunInstant(ToolBuilder tool, JSONClass args, string callId)
        {
            Result result;
            try
            {
                Job job = tool.JobFn(new Args(args));
                result = job == null ? Error(tool.Name + ": the tool started no work") : job.Step();
            }
            catch (Exception e) { result = Error(Failure(tool.Name, e)); }
            WriteOutcome(result ?? Error(tool.Name + ": a call it marks instant did not finish on its first step"),
                callId, tool.Name + ": the tool ran but its result could not be written; check its effect "
                + "before calling it again");
        }

        void RunCommand(ToolBuilder tool)
        {
            try
            {
                Result result = tool.HandlerFn(new Args(new JSONClass()));
                if (result != null && result.Status == "error")
                    SuperController.LogError("VamMcpTools: " + tool.Name + ": " + result.Message);
            }
            catch (Exception e) { SuperController.LogError("VamMcpTools: " + Failure(tool.Name, e)); }
        }

        static string Failure(string tool, Exception e)
        {
            string where = tool == null ? "" : tool + ": ";
            return where + e.Message + ". Check the arguments and the scene, then try again.";
        }

        static string CheckArgs(ToolBuilder tool, JSONClass args)
        {
            for (int i = 0; i < tool.ArgList.Count; i++)
            {
                ArgSpec spec = tool.ArgList[i];
                if (!args.HasKey(spec.Name))
                {
                    if (spec.Required) return "the argument '" + spec.Name + "' is required";
                    continue;
                }
                if (!Fits(args[spec.Name], spec.Type))
                    return "the argument '" + spec.Name + "' must be " + Article(spec.Type);
            }
            foreach (object entry in args)
            {
                var kv = (KeyValuePair<string, JSONNode>)entry;
                bool known = false;
                for (int i = 0; i < tool.ArgList.Count; i++)
                    if (tool.ArgList[i].Name == kv.Key) known = true;
                if (!known) return "unknown argument '" + kv.Key + "'";
            }
            return null;
        }

        static bool Fits(JSONNode node, int type)
        {
            float f;
            int i;
            bool b;
            switch (type)
            {
                case ArgType.Number: return TryNumber(node, out f);
                case ArgType.Integer: return TryInteger(node, out i);
                case ArgType.Boolean: return TryBoolean(node, out b);
                case ArgType.Object: return node is JSONClass;
                case ArgType.Array: return node is JSONArray;
                default: return !(node is JSONClass) && !(node is JSONArray);
            }
        }

        static bool Scalar(JSONNode node)
        {
            return node != null && !(node is JSONClass) && !(node is JSONArray);
        }

        static bool TryNumber(JSONNode node, out float value)
        {
            value = 0f;
            if (!Scalar(node)) return false;
            if (!float.TryParse(node.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return false;
            // float.TryParse accepts NaN and Infinity; neither is a usable argument.
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        static bool TryInteger(JSONNode node, out int value)
        {
            value = 0;
            if (!Scalar(node)) return false;
            if (int.TryParse(node.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return true;
            // JSON Schema counts 3.0 as an integer, and Python's json writes it that way.
            double d;
            if (!double.TryParse(node.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                return false;
            if (double.IsNaN(d) || double.IsInfinity(d) || d != Math.Floor(d)) return false;
            if (d < int.MinValue || d > int.MaxValue) return false;
            value = (int)d;
            return true;
        }

        static bool TryBoolean(JSONNode node, out bool value)
        {
            value = false;
            if (!Scalar(node)) return false;
            string v = node.Value.Trim().ToLowerInvariant();
            if (v == "true") { value = true; return true; }
            return v == "false";
        }

        static string Article(int type)
        {
            switch (type)
            {
                case ArgType.Number: return "a finite number";
                case ArgType.Integer: return "a whole number";
                case ArgType.Boolean: return "true or false";
                case ArgType.Object: return "an object";
                case ArgType.Array: return "an array";
                default: return "a string";
            }
        }

        // ---------------------------------------------------------------------------- results

        /// <summary>Writes a final result; when IT cannot be written (a node that throws while
        /// serialised), writes an error saying so instead, so the slot never stays "pending".</summary>
        void WriteOutcome(Result result, string callId, string unwritable)
        {
            try { Write(result, callId); }
            catch (Exception e) { Write(Error(unwritable + " (" + e.Message + ")"), callId); }
        }

        void Write(Result result, string callId)
        {
            var sb = new StringBuilder();
            sb.Append("{\"status\":").Append(Quote(result.Status));
            if (result.Status == "ok")
            {
                sb.Append(",\"content\":");
                Serialize(result.Content, sb);
            }
            else if (result.Status == "error")
                sb.Append(",\"error\":").Append(Quote(result.Message ?? "error"));
            if (callId != null) sb.Append(",\"callId\":").Append(Quote(callId));
            sb.Append("}");
            _result.val = sb.ToString();
        }

        /// <summary>JSON for a SimpleJSON node, written here because VaM's SimpleJSON leaves most
        /// control characters unescaped (its output would not be valid JSON). Every scalar is a
        /// string, as SimpleJSON's own output is; the hub types it from your output schema.</summary>
        static void Serialize(JSONNode node, StringBuilder sb)
        {
            if (node == null)
            {
                sb.Append("null");
                return;
            }
            var obj = node as JSONClass;
            if (obj != null)
            {
                sb.Append("{");
                bool first = true;
                foreach (object entry in obj)
                {
                    var kv = (KeyValuePair<string, JSONNode>)entry;
                    if (!first) sb.Append(",");
                    first = false;
                    sb.Append(Quote(kv.Key)).Append(":");
                    Serialize(kv.Value, sb);
                }
                sb.Append("}");
                return;
            }
            var arr = node as JSONArray;
            if (arr != null)
            {
                sb.Append("[");
                bool first = true;
                foreach (JSONNode item in arr)
                {
                    if (!first) sb.Append(",");
                    first = false;
                    Serialize(item, sb);
                }
                sb.Append("]");
                return;
            }
            sb.Append(Quote(node.Value));
        }

        // ---------------------------------------------------------------------------- manifest

        static void Check(ToolBuilder tool, bool scriptHost)
        {
            if ((tool.HandlerFn == null) == (tool.JobFn == null))
                throw new InvalidOperationException(
                    "VamMcpTools: tool '" + tool.Name + "' needs exactly one of Handler() or Job()");
            if (tool.Keybinding && !scriptHost)
                throw new InvalidOperationException(
                    "VamMcpTools: tool '" + tool.Name + "' cannot be a Keybindings command: "
                    + "Keybindings finds commands on an MVRScript, and this host is not one");
            if (tool.Keybinding && (tool.ArgList.Count > 0 || tool.JobFn != null))
                throw new InvalidOperationException(
                    "VamMcpTools: tool '" + tool.Name + "' cannot be a Keybindings command: only a "
                    + "tool with no arguments and a Handler() can");
            var seen = new List<string>();
            for (int i = 0; i < tool.ArgList.Count; i++)
            {
                string arg = tool.ArgList[i].Name;
                if (!ValidName(arg) || arg == "tool" || arg == "callId")
                    throw new InvalidOperationException(
                        "VamMcpTools: tool '" + tool.Name + "' has an argument named '" + arg
                        + "': use 1 to 47 letters, digits, '_' or '-', and not 'tool' or 'callId' "
                        + "(the hub's own)");
                int type = tool.ArgList[i].Type;
                if (type < ArgType.String || type > ArgType.Array)
                    throw new InvalidOperationException(
                        "VamMcpTools: tool '" + tool.Name + "' argument '" + arg + "' has type " + type
                        + ", which is not a VamMcpTools.ArgType value");
                if (seen.Contains(arg))
                    throw new InvalidOperationException(
                        "VamMcpTools: tool '" + tool.Name + "' declares the argument '" + arg + "' twice");
                seen.Add(arg);
            }
            if (tool.OutputSchema != null && !StrictJson.IsObject(tool.OutputSchema))
                throw new InvalidOperationException(
                    "VamMcpTools: tool '" + tool.Name + "' has an Output() that is not one strict JSON "
                    + "object (quoted keys, nothing after the closing brace)");
        }

        string BuildManifest()
        {
            var sb = new StringBuilder();
            sb.Append("{\"vam_mcp_manifest\":true,\"abiVersion\":1,\"library\":")
              .Append(Quote("VamMcpTools/" + LibraryVersion)).Append(",\"tools\":[");
            for (int t = 0; t < _tools.Count; t++)
            {
                ToolBuilder tool = _tools[t];
                if (t > 0) sb.Append(",");
                sb.Append("{\"name\":").Append(Quote(tool.Name));
                sb.Append(",\"title\":").Append(Quote(tool.TitleText ?? tool.Name));
                sb.Append(",\"description\":").Append(Quote(tool.DescriptionText));
                sb.Append(",\"permissionClass\":").Append(Quote(tool.Permission));
                sb.Append(",\"inputSchema\":{\"type\":\"object\",\"properties\":{");
                var required = new List<string>();
                for (int a = 0; a < tool.ArgList.Count; a++)
                {
                    ArgSpec spec = tool.ArgList[a];
                    if (a > 0) sb.Append(",");
                    sb.Append(Quote(spec.Name)).Append(":{\"type\":").Append(Quote(SchemaType(spec.Type)))
                      .Append(",\"description\":").Append(Quote(spec.Description)).Append("}");
                    if (spec.Required) required.Add(spec.Name);
                }
                sb.Append("}");
                if (required.Count > 0)
                {
                    sb.Append(",\"required\":[");
                    for (int r = 0; r < required.Count; r++)
                    {
                        if (r > 0) sb.Append(",");
                        sb.Append(Quote(required[r]));
                    }
                    sb.Append("]");
                }
                sb.Append("}");
                // RAW, not re-serialised: VaM's SimpleJSON writes every number and bool as a quoted
                // string, which would turn {"minimum": 0} into an invalid schema.
                if (tool.OutputSchema != null) sb.Append(",\"outputSchema\":").Append(tool.OutputSchema.Trim());
                if (tool.JobFn != null) sb.Append(",\"requiresPolling\":true");
                sb.Append("}");
            }
            sb.Append("]}");
            return sb.ToString();
        }

        static string SchemaType(int type)
        {
            switch (type)
            {
                case ArgType.Number: return "number";
                case ArgType.Integer: return "integer";
                case ArgType.Boolean: return "boolean";
                case ArgType.Object: return "object";
                case ArgType.Array: return "array";
                default: return "string";
            }
        }

        static bool ValidName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 47) return false;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || c == '_' || c == '-';
                if (!ok) return false;
            }
            return true;
        }

        /// <summary>A JSON string literal: quotes, backslashes and every control character escaped.</summary>
        public static string Quote(string text)
        {
            var sb = new StringBuilder("\"");
            string s = text ?? "";
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            return sb.Append("\"").ToString();
        }

        /// <summary>A strict JSON check (RFC 8259) for the output schema the library splices into the
        /// manifest raw: VaM's SimpleJSON parser is lenient, and one bad schema would make the hub
        /// reject the whole plugin.</summary>
        static class StrictJson
        {
            public static bool IsObject(string text)
            {
                if (text == null) return false;
                int i = 0;
                Ws(text, ref i);
                if (i >= text.Length || text[i] != '{') return false;
                if (!Value(text, ref i, 0)) return false;
                Ws(text, ref i);
                return i == text.Length;
            }

            static void Ws(string s, ref int i)
            {
                while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\n' || s[i] == '\r')) i++;
            }

            static bool Value(string s, ref int i, int depth)
            {
                if (depth > 64) return false;
                Ws(s, ref i);
                if (i >= s.Length) return false;
                char c = s[i];
                if (c == '{') return Container(s, ref i, depth, '}', true);
                if (c == '[') return Container(s, ref i, depth, ']', false);
                if (c == '"') return Str(s, ref i);
                if (c == '-' || (c >= '0' && c <= '9')) return Number(s, ref i);
                return Word(s, ref i, "true") || Word(s, ref i, "false") || Word(s, ref i, "null");
            }

            static bool Container(string s, ref int i, int depth, char close, bool keyed)
            {
                i++;
                Ws(s, ref i);
                if (i < s.Length && s[i] == close) { i++; return true; }
                while (true)
                {
                    if (keyed)
                    {
                        Ws(s, ref i);
                        if (i >= s.Length || s[i] != '"' || !Str(s, ref i)) return false;
                        Ws(s, ref i);
                        if (i >= s.Length || s[i] != ':') return false;
                        i++;
                    }
                    if (!Value(s, ref i, depth + 1)) return false;
                    Ws(s, ref i);
                    if (i >= s.Length) return false;
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == close) { i++; return true; }
                    return false;
                }
            }

            static bool Str(string s, ref int i)
            {
                i++;
                while (i < s.Length)
                {
                    char c = s[i];
                    if (c == '"') { i++; return true; }
                    if (c < ' ') return false;
                    if (c == '\\')
                    {
                        i++;
                        if (i >= s.Length) return false;
                        char e = s[i];
                        if (e == 'u')
                        {
                            if (i + 4 >= s.Length) return false;
                            for (int k = 1; k <= 4; k++)
                                if (Uri.IsHexDigit(s[i + k]) == false) return false;
                            i += 4;
                        }
                        else if ("\"\\/bfnrt".IndexOf(e) < 0) return false;
                    }
                    i++;
                }
                return false;
            }

            static bool Number(string s, ref int i)
            {
                if (s[i] == '-') i++;
                if (i >= s.Length) return false;
                if (s[i] == '0') i++;
                else if (s[i] >= '1' && s[i] <= '9') { while (i < s.Length && char.IsDigit(s[i])) i++; }
                else return false;
                if (i < s.Length && s[i] == '.')
                {
                    i++;
                    int start = i;
                    while (i < s.Length && char.IsDigit(s[i])) i++;
                    if (i == start) return false;
                }
                if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
                {
                    i++;
                    if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
                    int start = i;
                    while (i < s.Length && char.IsDigit(s[i])) i++;
                    if (i == start) return false;
                }
                return i >= s.Length || s[i] == ',' || s[i] == '}' || s[i] == ']'
                    || s[i] == ' ' || s[i] == '\t' || s[i] == '\n' || s[i] == '\r';
            }

            static bool Word(string s, ref int i, string word)
            {
                if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) return false;
                i += word.Length;
                return true;
            }
        }
    }
}
