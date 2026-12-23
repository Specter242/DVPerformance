using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using DV.Simulation.Cars;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// The game works out every locomotive around the player in full each frame: boiler, engine, electrics. For one that
    /// stands still well away from the player this does it every few frames instead, with the time that has passed, as the
    /// game itself would at 20 frames a second. The one the player is in, by or driving is never touched.
    /// </summary>
    internal static class ParkedLocos
    {
        // The longest time worked out in one go, s.
        private const float Longest = 0.05f;
        // Nearer than this to the player's eyes it runs every frame, m.
        private const float Near = 60f;

        private sealed class Waiting
        {
            public TrainCar Car;
            public float Time;
        }

        private static readonly ConditionalWeakTable<SimController, Waiting> All = new ConditionalWeakTable<SimController, Waiting>();
        private static float delta;
        // This frame, how many are parked and how many of those have run; and how many were parked the frame before.
        private static int frameNow, parked, ran, parkedBefore;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            new Harmony("dvperformance.parked-locos").Patch(AccessTools.DeclaredMethod(typeof(SimController), "Update", Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(ParkedLocos), nameof(Due)),
                transpiler: new HarmonyMethod(typeof(ParkedLocos), nameof(AskTime)));
            return true;
        }

        private static IEnumerable<CodeInstruction> AskTime(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var asked = AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime));
            if (code.Count(c => c.Calls(asked)) != 3)
                throw new InvalidOperationException("SimController.Update is not the one this was written for");
            foreach (var c in code.Where(c => c.Calls(asked)))
            {
                c.opcode = OpCodes.Ldsfld;
                c.operand = AccessTools.DeclaredField(typeof(ParkedLocos), nameof(delta));
            }
            return code;
        }

        private static bool Due(SimController __instance)
        {
            var frame = Time.deltaTime;
            delta = frame;
            var waiting = All.GetValue(__instance, c => new Waiting { Car = c.GetComponent<TrainCar>() });
            // Time does not pass while the game is paused; the game's own checks see to that.
            if (frame <= 0f)
                return true;
            var passed = waiting.Time + frame;
            var still = Parked(waiting.Car);
            if (frameNow != Time.frameCount)
            {
                frameNow = Time.frameCount;
                parkedBefore = parked;
                parked = ran = 0;
            }
            if (still)
                parked++;
            // Some run a little early, so that they don't all come due in the same frame.
            if (!still || passed + frame > Longest || passed >= Longest * 0.5f && ran < Mathf.CeilToInt(parkedBefore * frame / Longest))
            {
                if (still)
                    ran++;
                waiting.Time = 0f;
                delta = passed;
                return true;
            }
            waiting.Time = passed;
            return false;
        }

        private static bool Parked(TrainCar car)
        {
            if (car == null || !car.isStationary || car.derailed)
                return false;
            var at = PlayerManager.Car;
            if (at != null && at.trainset == car.trainset)
                return false;
            var eyes = PlayerManager.ActiveCamera;
            return eyes != null && (eyes.transform.position - car.transform.position).sqrMagnitude > Near * Near;
        }
    }
}
