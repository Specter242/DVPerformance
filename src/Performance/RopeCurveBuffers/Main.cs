using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Obi;
using UnityEngine;
using UnityModManagerNet;

namespace Performance.RopeCurveBuffers
{
    public static class Main
    {
        // Each private curve lives until the renderer rebuilds that section of this rope.
        private sealed class Section
        {
            public Vector4[] Particles;
            public Vector4[] Smoothed;
        }

        private static readonly ConditionalWeakTable<ObiRope, List<Section>> Buffers =
            new ConditionalWeakTable<ObiRope, List<Section>>();
        private static readonly AccessTools.FieldRef<ObiRope, List<Vector4[]>> Curves =
            AccessTools.FieldRefAccess<ObiRope, List<Vector4[]>>("curves");

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var harmony = new Harmony("dvperformance.rope-buffers");
            try
            {
                foreach (var method in new[] { "SmoothCurvesFromParticles", "ChaikinSmoothing" })
                {
                    harmony.Patch(AccessTools.DeclaredMethod(typeof(ObiRope), method),
                        transpiler: new HarmonyMethod(typeof(Main), nameof(ReplaceArray)));
                }
            }
            catch
            {
                harmony.UnpatchAll(harmony.Id);
                throw;
            }
            return true;
        }

        private static IEnumerable<CodeInstruction> ReplaceArray(IEnumerable<CodeInstruction> original, MethodBase __originalMethod)
        {
            var body = original.ToList();
            var site = body.Single(i => i.opcode == OpCodes.Newarr && Equals(i.operand, typeof(Vector4)));
            var smoothed = __originalMethod.Name == "ChaikinSmoothing";
            var index = body.IndexOf(site);
            // The stock length is on the stack. Keep its branch target on the first replacement instruction.
            site.opcode = OpCodes.Ldarg_0;
            site.operand = null;
            body.Insert(index + 1, new CodeInstruction(smoothed ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
            body.Insert(index + 2, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Main), nameof(ForSection))));
            return body;
        }

        private static Vector4[] ForSection(int length, ObiRope rope, bool smoothed)
        {
            // The stock loop clears curves before processing sections and appends one result per section.
            var index = Curves(rope).Count;
            var slots = Buffers.GetOrCreateValue(rope);
            while (slots.Count <= index)
                slots.Add(new Section());
            var section = slots[index];
            ref var array = ref (smoothed ? ref section.Smoothed : ref section.Particles);
            if (array == null || array.Length != length)
                array = new Vector4[length];
            return array;
        }
    }
}
