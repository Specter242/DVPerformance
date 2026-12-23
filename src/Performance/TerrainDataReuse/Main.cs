using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using DV.TerrainSystem;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;
using Object = UnityEngine.Object;

namespace Performance.TerrainDataReuse
{
    public static class Main
    {
        public static bool Load(UnityModManager.ModEntry entry)
        {
            // Switching ownership while tiles are already displayed could leave mixed lifetimes.
            if (Resources.FindObjectsOfTypeAll<MicroSplatVisibilityHack>().Any(hack => hack.gameObject.scene.isLoaded))
            {
                entry.Logger.Error("Terrain already exists. Load Terrain Data Reuse at game startup.");
                return false;
            }

            var target = AccessTools.DeclaredMethod(typeof(MicroSplatVisibilityHack), "OnTerrainDataLoaded",
                new[] { typeof(TerrainData), typeof(Vector2Int) });
            var harmony = new Harmony("dvperformance.terrain-copies");
            harmony.Patch(target, transpiler: new HarmonyMethod(typeof(Main), nameof(ReuseSource)));
            TileCopies.Initialize();
            entry.Logger.Log("Terrain renderer copies are scheduled one per frame.");
            return true;
        }

        private static IEnumerable<CodeInstruction> ReuseSource(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var destroy = AccessTools.Method(typeof(Object), nameof(Object.Destroy), new[] { typeof(Object) });
            var clearLayers = AccessTools.PropertySetter(typeof(TerrainData), nameof(TerrainData.terrainLayers));

            // Single() rejects an unfamiliar game method before we change any instructions.
            var release = code.Single(instruction => instruction.Calls(destroy));
            var clone = code.Single(instruction => instruction.operand is MethodInfo method &&
                method.DeclaringType == typeof(Object) && method.Name == nameof(Object.Instantiate) &&
                method.IsGenericMethod && method.ReturnType == typeof(TerrainData) &&
                method.GetParameters().Length == 1 && method.GetParameters()[0].ParameterType == typeof(TerrainData));
            var clear = code.Single(instruction => instruction.Calls(clearLayers));

            // Keep the original source visible until this renderer gets its private copy.
            ReplaceWithOwnerCall(code, release, nameof(TileCopies.Release));
            ReplaceWithOwnerCall(code, clone, nameof(TileCopies.Borrow));
            // Stock clears a private copy's layers. Preserve the source layers and its control textures.
            clear.opcode = OpCodes.Pop;
            clear.operand = null;
            code.Insert(code.IndexOf(clear) + 1, new CodeInstruction(OpCodes.Pop));
            return code;
        }

        private static void ReplaceWithOwnerCall(List<CodeInstruction> code, CodeInstruction original, string method)
        {
            // Preserve incoming branch labels on the first instruction of the replacement.
            original.opcode = OpCodes.Ldarg_0;
            original.operand = null;
            code.Insert(code.IndexOf(original) + 1,
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(TileCopies), method)));
        }
    }
}
