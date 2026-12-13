using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using VPB.src.util;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace VPB
{
    internal static class MorphEvaluationHook
    {
        internal struct ConvergenceState
        {
            internal bool FirstPass;
            internal bool FormulaChanged;
            internal long Started;
            internal int Passes;
            internal bool Pruned;
            internal string LastFormula;
        }

        [ThreadStatic] private static ConvergenceState state;

        internal static void PatchAll(Harmony harmony)
        {
            try
            {
                if (HasNativeMorphEvaluator(typeof(DAZMorphBank).Assembly.GetType("NativeLibrary.Linked", false)))
                {
                    VPBLogger.Perf.LogMessage("[VPB.VaM] morph hook skipped: CPU patch native morph evaluator detected; native evaluation retained", showInGame: true);
                    return;
                }
                var method = AccessTools.Method(typeof(DAZMorphBank), "ApplyMorphsThreadedFast",
                    new[] { typeof(Vector3[]), typeof(Vector3[]), typeof(DAZBones) });
                if (method == null) throw new MissingMethodException("DAZMorphBank", "ApplyMorphsThreadedFast");
                harmony.Patch(method,
                    prefix: new HarmonyMethod(typeof(MorphEvaluationHook), nameof(Enter)),
                    transpiler: new HarmonyMethod(typeof(MorphEvaluationHook), nameof(TrackConvergence)),
                    finalizer: new HarmonyMethod(typeof(MorphEvaluationHook), nameof(Exit)));
                VPBLogger.Perf.LogMessage("[VPB.VaM] morph hook active: DAZMorphBank.ApplyMorphsThreadedFast; Full log detail reports CPU timings and convergence counts", showInGame: true);
            }
            catch (Exception ex)
            {
                VPBLogger.Perf.LogWarning("[VPB.VaM] morph patch unavailable; native evaluation retained: " + ex, showInGame: true);
            }
        }

        internal static bool HasNativeMorphEvaluator(Type nativeType)
        {
            if (nativeType == null) return false;
            foreach (MethodInfo method in nativeType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                if (method.Name.StartsWith("ApplyMorphsNative", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        internal static void Enter(out ConvergenceState __state)
        {
            __state = state;
            state = new ConvergenceState { FirstPass = true, Started = VpbPerfDiag.CachedEnabled ? Stopwatch.GetTimestamp() : 0 };
        }

        internal static Exception Exit(Exception __exception, ConvergenceState __state, DAZMorphBank __instance = null)
        {
            ConvergenceState completed = state;
            state = __state;
            try
            {
                long elapsed = completed.Started != 0 ? Stopwatch.GetTimestamp() - completed.Started : 0;
                if (__exception != null)
                    VPBLogger.Perf.LogError("[VPB.VaM] DAZMorphBank.ApplyMorphsThreadedFast failed"
                        + " geometry=" + (ReferenceEquals(__instance, null) ? "<unknown>" : __instance.geometryId)
                        + " last_formula=" + (completed.LastFormula ?? "<none>")
                        + "; original exception preserved | " + __exception, showInGame: true);
                if (completed.Started != 0)
                {
                    LogUtil.PerfAddMorphEvaluation(elapsed * 1000d / Stopwatch.Frequency,
                        completed.Passes, completed.Pruned, __exception != null);
                }
            }
            catch { }
            return __exception;
        }

        internal static bool Continue(bool nativeRequested)
        {
            bool repeat = nativeRequested && (state.FirstPass || state.FormulaChanged);
            if (state.Started != 0)
            {
                if (repeat) state.Passes++;
                else if (nativeRequested) state.Pruned = true;
            }
            state.FirstPass = false;
            state.FormulaChanged = false;
            return repeat;
        }

        internal static bool SetFormulaValue(DAZMorph morph, float value)
        {
            state.LastFormula = morph.uid;
            bool changed = morph.SetValueThreadSafe(value);
            if (changed) state.FormulaChanged = true;
            return changed;
        }

        internal static bool ReadZeroState(DAZMorph morph)
        {
            bool zeroed = morph.wasZeroedKeepChildValues;
            if (zeroed) state.FormulaChanged = true;
            return zeroed;
        }

        internal static IEnumerable<CodeInstruction> TrackConvergence(IEnumerable<CodeInstruction> instructions)
        {
            var body = new List<CodeInstruction>(instructions);
            var setter = AccessTools.Method(typeof(DAZMorph), "SetValueThreadSafe", new[] { typeof(float) });
            var trackedSetter = AccessTools.Method(typeof(MorphEvaluationHook), nameof(SetFormulaValue));
            var continueMethod = AccessTools.Method(typeof(MorphEvaluationHook), nameof(Continue));
            var zeroGetter = AccessTools.PropertyGetter(typeof(DAZMorph), "wasZeroedKeepChildValues");
            var trackedZero = AccessTools.Method(typeof(MorphEvaluationHook), nameof(ReadZeroState));
            int zeroReads = 0;
            int setters = 0;
            int conditions = 0;
            if (body.Count < 2 || body[0].opcode != OpCodes.Ldc_I4_1 || body[1].opcode != OpCodes.Stloc_0)
                throw new InvalidOperationException("Unexpected morph convergence variable");
            for (int i = 0; i < body.Count; i++)
            {
                if ((body[i].opcode == OpCodes.Callvirt || body[i].opcode == OpCodes.Call)
                    && Equals(body[i].operand, setter)) setters++;
                if ((body[i].opcode == OpCodes.Callvirt || body[i].opcode == OpCodes.Call)
                    && Equals(body[i].operand, zeroGetter)) zeroReads++;
                if (i > 0 && body[i - 1].opcode == OpCodes.Ldloc_0
                    && (body[i].opcode == OpCodes.Brtrue || body[i].opcode == OpCodes.Brtrue_S)) conditions++;
            }
            if (setters != 3 || conditions != 1 || zeroReads != 1)
                throw new InvalidOperationException("Unexpected morph convergence layout: " + setters + "/" + conditions);

            var result = new List<CodeInstruction>(body.Count + 1);
            for (int i = 0; i < body.Count; i++)
            {
                CodeInstruction instruction = body[i];
                if ((instruction.opcode == OpCodes.Callvirt || instruction.opcode == OpCodes.Call)
                    && Equals(instruction.operand, setter))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = trackedSetter;
                }
                if ((instruction.opcode == OpCodes.Callvirt || instruction.opcode == OpCodes.Call)
                    && Equals(instruction.operand, zeroGetter))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = trackedZero;
                }
                if (i > 0 && body[i - 1].opcode == OpCodes.Ldloc_0
                    && (instruction.opcode == OpCodes.Brtrue || instruction.opcode == OpCodes.Brtrue_S))
                {
                    var check = new CodeInstruction(OpCodes.Call, continueMethod);
                    check.labels.AddRange(instruction.labels);
                    instruction.labels.Clear();
                    result.Add(check);
                }
                result.Add(instruction);
            }
            return result;
        }
    }
}
