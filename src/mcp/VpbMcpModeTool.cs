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
            /// <summary>Set for a mode that takes more than a frame (network, a file move); Run is then null.</summary>
            public readonly Func<VamMcpTools.Args, VamMcpTools.Job> Start;

            public Mode(string name, string[] required, string[] optional, Func<VamMcpTools.Args, VamMcpTools.Result> run)
            {
                Name = name;
                Required = required ?? None;
                Optional = optional ?? None;
                Run = run;
            }

            public Mode(string name, string[] required, string[] optional, Func<VamMcpTools.Args, VamMcpTools.Job> start)
            {
                Name = name;
                Required = required ?? None;
                Optional = optional ?? None;
                Start = start;
            }
        }

        /// <summary>A finished result handed back on the job's first step.</summary>
        internal sealed class DoneJob : VamMcpTools.Job
        {
            private readonly VamMcpTools.Result m_Result;
            public DoneJob(VamMcpTools.Result result) { m_Result = result; }
            public override VamMcpTools.Result Step() { return m_Result; }
        }

        /// <summary>Runs a mode's job and labels its error the way an instant mode's is labelled.</summary>
        private sealed class LabelledJob : VamMcpTools.Job
        {
            private readonly VamMcpTools.Job m_Inner;
            private readonly string m_Label;
            public LabelledJob(VamMcpTools.Job inner, string label) { m_Inner = inner; m_Label = label; }
            public override int MaxSteps { get { return m_Inner.MaxSteps; } }
            public override VamMcpTools.Result Step()
            {
                VamMcpTools.Result r;
                try { r = m_Inner.Step(); }
                catch (Exception e) { return VamMcpTools.Error(m_Label + ": VPB threw: " + e.Message); }
                if (r != null && r.Status == "error") return VamMcpTools.Error(m_Label + ": " + r.Message);
                return r;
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
            bool anyJob = false;
            foreach (Mode m in m_Modes) if (m.Start != null) anyJob = true;
            // The toolkit takes a Handler or a Job per tool, not both: a tool with any slow mode is a
            // Job, and its instant modes finish on the first step.
            // Its instant modes (a reader, an undo, any refusal) answer at once even while another VPB job
            // runs; only a slow mode waits for the toolkit's one job slot.
            if (anyJob)
                tool.Job(delegate(VamMcpTools.Args a) { return StartJob(a); })
                    .InstantWhen(delegate(VamMcpTools.Args a)
                    {
                        Mode spec = Find(a.Str("mode"));
                        return spec == null || spec.Start == null;
                    });
            else tool.Handler(delegate(VamMcpTools.Args a) { return Run(a); });
        }

        /// <summary>The job for one call: a slow mode's own, or an instant mode's result on step one.</summary>
        internal VamMcpTools.Job StartJob(VamMcpTools.Args a)
        {
            string mode = a.Str("mode");
            Mode spec = Find(mode);
            if (spec == null || spec.Start == null) return new DoneJob(Run(a));
            string label = Name + " (mode '" + mode + "')";
            string problem = Validate(spec, a);
            if (problem != null) return new DoneJob(VamMcpTools.Error(label + ": " + problem));
            VamMcpTools.Job job;
            try { job = spec.Start(a); }
            catch (Exception e) { return new DoneJob(VamMcpTools.Error(label + ": VPB threw: " + e.Message)); }
            if (job == null) return new DoneJob(VamMcpTools.Error(label + ": the mode started no work"));
            return new LabelledJob(job, label);
        }

        /// <summary>Steps a call's job to its end, as the toolkit's Tick() would (tests and callers off the frame loop).</summary>
        internal VamMcpTools.Result RunToEnd(VamMcpTools.Args a)
        {
            VamMcpTools.Job job = StartJob(a);
            for (int step = 1; ; step++)
            {
                VamMcpTools.Result r = job.Step();
                if (r != null) return r;
                if (step >= job.MaxSteps)
                    return VamMcpTools.Error(Name + ": the job did not finish within " + job.MaxSteps + " frames, so it was stopped");
            }
        }

        private Mode Find(string mode)
        {
            foreach (Mode m in m_Modes) if (string.Equals(m.Name, mode, StringComparison.Ordinal)) return m;
            return null;
        }

        internal VamMcpTools.Result Run(VamMcpTools.Args a)
        {
            string mode = a.Str("mode");
            Mode spec = Find(mode);
            if (spec == null)
                return VamMcpTools.Error(Name + ": 'mode' must be one of: " + ModeNames() + " (got '" + mode + "')");

            string label = Name + " (mode '" + mode + "')";
            string problem = Validate(spec, a);
            if (problem != null) return VamMcpTools.Error(label + ": " + problem);

            if (spec.Start != null) return RunToEnd(a);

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
