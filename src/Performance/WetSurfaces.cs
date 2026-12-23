using System;
using HarmonyLib;
using PlaceholderSoftware.WetStuff;
using UnityEngine;
using UnityEngine.Rendering;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// Making the ground look wet, and the ripples of rain on it, take several copies of the whole picture every frame,
    /// in dry weather too, when they change nothing. This leaves them out while nothing is wet.
    /// </summary>
    internal static class WetSurfaces
    {
        // Less than a picture of 8 bits a color can show.
        private const float Dry = 0.001f;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var harmony = new Harmony("dvperformance.wet-surfaces");
            harmony.Patch(AccessTools.DeclaredMethod(typeof(WetStuff), "OnPreRender", Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(WetSurfaces), nameof(AnythingWet)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(RainRipples), "OnPreRender", Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(WetSurfaces), nameof(Raining)));
            return true;
        }

        private static bool AnythingWet(WetStuff __instance)
        {
            if (!__instance._initialized || Wet(__instance._decalRenderer))
                return true;
            if (__instance._cmd.sizeInBytes > 0)
                __instance._cmd.Clear();
            return false;
        }

        private static bool Wet(WetDecalRenderer renderer)
        {
            foreach (var batch in renderer._batches)
            {
                // The others only dry what these made wet.
                if (batch.Batch.Permutation.Mode != WetDecalMode.Wet)
                    continue;
                var decals = batch.Batch.Decals;
                if (decals.Count == 0)
                    continue;
                // As the game does before it draws them: those in view, near and far.
                batch._culling.Update();
                for (var band = 0; band < 2; band++)
                {
                    var seen = batch._culling.Cull(band);
                    for (var i = 0; i < seen.Count; i++)
                        if (decals[seen.Array[seen.Offset + i]].Decal.Settings.Saturation > Dry)
                            return true;
                }
            }
            return false;
        }

        private static bool Raining(RainRipples __instance)
        {
            if (RainRipples.rainAmount > Dry || RainRipples.wetness > Dry)
                return true;
            // What other shaders may read is set as ever.
            __instance.UpdateRaymarchingMatrices(__instance.camera);
            __instance.UpdateShaderVariables();
            if (__instance.wetnessBuffer != null && __instance.wetnessBuffer.sizeInBytes > 0)
                __instance.wetnessBuffer.Clear();
            return false;
        }
    }
}
