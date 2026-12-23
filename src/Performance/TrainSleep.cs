using System;
using DV.Optimizers;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// The game looks over every car each frame for trains to put to sleep or wake. Nothing it reads changes between
    /// physics steps, so this lets it look once after each.
    /// </summary>
    internal static class TrainSleep
    {
        private static float last = -1f;
        private static int skipped;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            new Harmony("dvperformance.train-sleep").Patch(AccessTools.DeclaredMethod(typeof(TrainsOptimizer), "Update", Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(TrainSleep), nameof(Due)));
            return true;
        }

        private static bool Due()
        {
            var step = Time.fixedTime;
            // Now and then even without a step, for a car changed while the game is paused.
            if (step == last && ++skipped < 60)
                return false;
            last = step;
            skipped = 0;
            return true;
        }
    }
}
