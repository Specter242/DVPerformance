using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// Persistent Jobs puts the cars in stations far from the player away, for over 12 ms of each frame until they are
    /// gone: some ten slow frames in a row on leaving a yard. This has it stop after 3 ms a frame, two cars or so.
    /// </summary>
    internal static class CarsPutAway
    {
        private const sbyte Was = 12, Now = 3;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var steps = AccessTools.TypeByName("PersistentJobsMod.Optimization.FarCarOpt")?.GetNestedTypes(BindingFlags.NonPublic).Where(t => t.Name.StartsWith("<SuspendCars>", StringComparison.Ordinal)).ToList();
            var step = steps?.Count == 1 ? AccessTools.DeclaredMethod(steps[0], "MoveNext", Type.EmptyTypes) : null;
            if (step == null || Limits(PatchProcessor.GetOriginalInstructions(step).ToList()).Count != 1)
                return false;
            new Harmony("dvperformance.cars-put-away").Patch(step, transpiler: new HarmonyMethod(typeof(CarsPutAway), nameof(Sooner)));
            return true;
        }

        // Where the time gone by is held against the limit.
        private static List<CodeInstruction> Limits(List<CodeInstruction> code)
        {
            var asked = AccessTools.PropertyGetter(typeof(Stopwatch), nameof(Stopwatch.ElapsedMilliseconds));
            return Enumerable.Range(1, Math.Max(0, code.Count - 2))
                .Where(i => code[i - 1].Calls(asked) && code[i].opcode == OpCodes.Ldc_I4_S && Convert.ToInt32(code[i].operand) == Was && code[i + 1].opcode == OpCodes.Conv_I8)
                .Select(i => code[i]).ToList();
        }

        private static IEnumerable<CodeInstruction> Sooner(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            foreach (var limit in Limits(code))
                limit.operand = Now;
            return code;
        }
    }
}
