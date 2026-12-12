using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>
    /// One VPB tool made of modes: the 'mode' argument picks one, each mode takes only its own
    /// arguments, and every error names the tool and the mode. Every VPB tool declares through this
    /// so the rules (and their wording) are the same everywhere.
    /// </summary>
    internal sealed class VpbMcpModeTool
    {
        internal sealed class Mode
        {
            public readonly string Name;
            public readonly string[] Required;
            public readonly string[] Optional;
            public readonly Func<VamMcpTools.Args, VamMcpTools.Result> Run;

            public Mode(string name, string[] required, string[] optional, Func<VamMcpTools.Args, VamMcpTools.Result> run)
            {
                Name = name;
                Required = required ?? None;
                Optional = optional ?? None;
                Run = run;
            }
        }

        internal static readonly string[] None = new string[0];

        internal readonly string Name;
        private readonly Mode[] m_Modes;
        private readonly string[] m_Args;
        private readonly Func<string, VamMcpTools.Args, string> m_ValueProblem;

        internal VpbMcpModeTool(string toolName, Mode[] modes, string[] args, Func<string, VamMcpTools.Args, string> valueProblem)
        {
            Name = toolName;
            m_Modes = modes;
            m_Args = args ?? None;
            m_ValueProblem = valueProblem;
        }

        internal string ModeNames()
        {
            var names = new List<string>();
            foreach (Mode m in m_Modes) names.Add(m.Name);
            return string.Join(", ", names.ToArray());
        }

        internal void Declare(VamMcpTools.ToolBuilder tool, Func<string, int> argType, Func<string, string> argDescription, string outputSchema)
        {
            tool.Arg("mode", VamMcpTools.ArgType.String, true, "What to do: one of " + ModeNames()
                + ". Each mode takes only its own arguments and refuses any other.");
            foreach (string arg in m_Args) tool.Arg(arg, argType(arg), false, argDescription(arg));
            if (outputSchema != null) tool.Output(outputSchema);
            tool.Handler(delegate(VamMcpTools.Args a) { return Run(a); });
        }

        internal VamMcpTools.Result Run(VamMcpTools.Args a)
        {
            string mode = a.Str("mode");
            Mode spec = null;
            foreach (Mode m in m_Modes) if (string.Equals(m.Name, mode, StringComparison.Ordinal)) spec = m;
            if (spec == null)
                return VamMcpTools.Error(Name + ": 'mode' must be one of: " + ModeNames() + " (got '" + mode + "')");

            string label = Name + " (mode '" + mode + "')";
            string problem = Validate(spec, a);
            if (problem != null) return VamMcpTools.Error(label + ": " + problem);

            VamMcpTools.Result result;
            try
            {
                result = spec.Run(a);
            }
            catch (InvalidOperationException e)
            {
                return VamMcpTools.Error(label + ": " + e.Message);
            }
            catch (Exception e)
            {
                return VamMcpTools.Error(label + ": VPB threw: " + e.Message);
            }
            if (result == null) return VamMcpTools.Error(label + ": the mode returned no result");
            if (result.Status == "error") return VamMcpTools.Error(label + ": " + result.Message);
            return result;
        }

        private string Validate(Mode spec, VamMcpTools.Args a)
        {
            foreach (string arg in m_Args)
            {
                if (!a.Has(arg)) continue;
                if (Array.IndexOf(spec.Required, arg) >= 0 || Array.IndexOf(spec.Optional, arg) >= 0) continue;
                return "'" + arg + "' is not an argument of this mode; it takes " + TakenArguments(spec);
            }
            foreach (string arg in spec.Required)
                if (!a.Has(arg)) return "'" + arg + "' is required";
            if (m_ValueProblem == null) return null;
            foreach (string arg in m_Args)
            {
                if (!a.Has(arg)) continue;
                string bad = m_ValueProblem(arg, a);
                if (bad != null) return bad;
            }
            return null;
        }

        private static string TakenArguments(Mode spec)
        {
            var parts = new List<string>();
            foreach (string r in spec.Required) parts.Add(r);
            foreach (string o in spec.Optional) parts.Add(o + " (optional)");
            return parts.Count == 0 ? "no arguments besides 'mode'" : string.Join(", ", parts.ToArray());
        }
    }
}
