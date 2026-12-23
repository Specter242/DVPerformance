using System;
using System.Collections;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace Performance.StationaryAutosave
{
    public static class Main
    {
        private const float GraceSeconds = 60f;
        private const float StoppedMetersPerSecond = 0.1f;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var timer = AccessTools.DeclaredMethod(typeof(SaveGameManager), "AutoSaveCoro");
            new Harmony("dvperformance.stationary-autosave").Patch(timer,
                postfix: new HarmonyMethod(typeof(Main), nameof(WaitForStop)));
            return true;
        }

        private static IEnumerator WaitForStop(IEnumerator __result, SaveGameManager __instance)
        {
            var checkAgain = new WaitForSecondsRealtime(0.25f);
            try
            {
                while (__result.MoveNext())
                {
                    // The stock timer supplies the user's regular autosave interval.
                    yield return __result.Current;
                    var deadline = Time.realtimeSinceStartup + GraceSeconds;
                    while (__instance && !__instance.disableAutosave && PlayerManager.Car &&
                           PlayerManager.Car.GetAbsSpeed() > StoppedMetersPerSecond &&
                           Time.realtimeSinceStartup < deadline)
                        yield return checkAgain;
                    // Resuming the stock iterator runs its normal save eligibility checks.
                }
            }
            finally
            {
                (__result as IDisposable)?.Dispose();
            }
        }
    }
}
