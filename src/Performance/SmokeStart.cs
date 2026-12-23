using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using DV.VFX;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// When an industry comes into range, the game works out the last 5 to 10 seconds of its smoke and steam at once, so
    /// that it's there already: about 30 ms. This does it a piece a frame, over some 20 frames.
    /// </summary>
    internal static class SmokeStart
    {
        // Worked out at a time, s, and the most of a frame spent on it, ms.
        private const float Piece = 0.25f;
        private const float Budget = 1.5f;

        // Those waiting, once each, and how much of it is left to work out, s.
        private static readonly Queue<ParticleSystem> Queue = new Queue<ParticleSystem>();
        private static readonly Dictionary<ParticleSystem, float> Left = new Dictionary<ParticleSystem, float>();
        // Those worked out before.
        private static readonly HashSet<ParticleSystem> Up = new HashSet<ParticleSystem>();
        private static readonly Stopwatch Watch = new Stopwatch();
        private static Runner runner;

        private sealed class Runner : MonoBehaviour
        {
            private void Awake() => useGUILayout = false;
        }

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var step = typeof(IndustryScheduledVisuals.ScheduleEntry).GetNestedTypes(BindingFlags.NonPublic).Single(t => t.Name.StartsWith("<SetParticleSystemEmissions>", StringComparison.Ordinal));
            var host = new GameObject("DVPerformance smoke");
            UnityEngine.Object.DontDestroyOnLoad(host);
            runner = host.AddComponent<Runner>();
            new Harmony("dvperformance.smoke-start").Patch(AccessTools.DeclaredMethod(step, "MoveNext", Type.EmptyTypes), transpiler: new HarmonyMethod(typeof(SmokeStart), nameof(InPieces)));
            return true;
        }

        private static IEnumerable<CodeInstruction> InPieces(IEnumerable<CodeInstruction> instructions)
        {
            var whole = AccessTools.Method(typeof(ParticleSystem), nameof(ParticleSystem.Simulate), new[] { typeof(float) });
            var found = 0;
            foreach (var i in instructions)
            {
                if (i.Calls(whole))
                {
                    i.opcode = OpCodes.Call;
                    i.operand = AccessTools.Method(typeof(SmokeStart), nameof(Simulate));
                    found++;
                }
                yield return i;
            }
            if (found != 1)
                throw new InvalidOperationException($"{found} places start smoke");
        }

        private static void Simulate(ParticleSystem smoke, float time)
        {
            // The game does this again whenever its clock jumps, on every step of the editor's sliders too. Smoke that's
            // up stays.
            if (Left.ContainsKey(smoke) || Up.Contains(smoke) && smoke.isPlaying && smoke.particleCount > 0)
                return;
            // Behind a loading screen it may take its time.
            if (!WorldStreamingInit.IsLoaded || LoadingScreenManager.IsLoading)
            {
                smoke.Simulate(time);
                Up.Add(smoke);
                return;
            }
            if (Queue.Count == 0)
                Up.RemoveWhere(s => s == null);
            smoke.Simulate(0f);
            Left[smoke] = time;
            Queue.Enqueue(smoke);
            if (Queue.Count == 1)
                runner.StartCoroutine(Work());
        }

        private static IEnumerator Work()
        {
            while (Queue.Count > 0)
            {
                yield return null;
                Watch.Restart();
                while (Queue.Count > 0 && Watch.Elapsed.TotalMilliseconds < Budget)
                {
                    // In turn, so that all of an industry's grow alike.
                    var smoke = Queue.Dequeue();
                    var left = Left[smoke];
                    Left.Remove(smoke);
                    if (smoke == null || !smoke.emission.enabled || !smoke.gameObject.activeInHierarchy)
                        continue;
                    smoke.Simulate(Mathf.Min(Piece, left), true, false);
                    smoke.Play();
                    if (left <= Piece)
                    {
                        Up.Add(smoke);
                        continue;
                    }
                    Left[smoke] = left - Piece;
                    Queue.Enqueue(smoke);
                }
            }
        }
    }
}
