using System;
using HarmonyLib;
using UnityEngine.Rendering;
using UnityModManagerNet;

namespace Performance.ReflectionProbePacing
{
    /// <summary>
    /// On ReflectionQualityIndex = 4 (VERY_HIGH), stock ReflectionProbeScheduler sets
    /// FullEnvironmentProbe to ReflectionProbeTimeSlicingMode.NoTimeSlicing at 512x512,
    /// putting DynamicReflectionProbe into IsFullRate (RefreshMode.EveryFrame) so all 6
    /// cubemap faces render synchronously every frame.
    ///
    /// Rewriting NoTimeSlicing to IndividualFaces for ProbeType.FullEnvironment keeps the
    /// full 512x512 resolution and Reflection_Probe_Only culling mask while pacing updates
    /// to 1 face per frame with crossfade (matching stock HIGH's update cadence).
    ///
    /// Intentionally does not support hot-unload: stock DynamicReflectionProbe leaves
    /// renderId >= 0 if switched from paced back to full-rate mid-render, which stalls
    /// ReflectionProbeScheduler. Require a game restart to toggle.
    /// </summary>
    public static class Main
    {
        private static Harmony harmony;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            harmony = new Harmony("dvperformance.probe-pacing");

            harmony.Patch(AccessTools.DeclaredMethod(typeof(DynamicReflectionProbe), nameof(DynamicReflectionProbe.SetOptions),
                    new[] { typeof(ReflectionProbeClearFlags), typeof(int), typeof(int), typeof(ReflectionProbeTimeSlicingMode) }),
                prefix: new HarmonyMethod(typeof(Main), nameof(SetOptionsPrefix)));
            return true;
        }

        private static void SetOptionsPrefix(DynamicReflectionProbe __instance, ref ReflectionProbeTimeSlicingMode mode)
        {
            if (__instance != null &&
                __instance.probeType == DynamicReflectionProbe.ProbeType.FullEnvironment &&
                mode == ReflectionProbeTimeSlicingMode.NoTimeSlicing)
            {
                mode = ReflectionProbeTimeSlicingMode.IndividualFaces;
            }
        }
    }
}
