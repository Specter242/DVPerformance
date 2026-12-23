using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using DV.Audio;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;
using Pool = NAudio;

namespace Performance
{
    /// <summary>
    /// The game switches a finished one-off sound's object off when it puts it back in the pool. Unity then waits for the
    /// audio thread to let go of it: 2 to 16 ms in one frame, for every wheel joint and chuff. The sound has been stopped
    /// and reset by then and costs nothing left on, and the pool switches it on again for its next use anyway. The same goes
    /// for the loops of engines, wheels and surroundings, which are switched off each time they fall silent.
    /// </summary>
    internal static class FinishedSounds
    {
        private static readonly object Yes = new object(), No = new object();
        // Surroundings' loops left on but stopped, and whether Unity starts them itself when switched on.
        private static readonly ConditionalWeakTable<AudioSource, object> Silent = new ConditionalWeakTable<AudioSource, object>();
        // Silent loops that Unity would start by itself when their car is switched off and on. They mustn't while silent.
        private static readonly ConditionalWeakTable<AudioSource, object> StartsItself = new ConditionalWeakTable<AudioSource, object>();

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var harmony = new Harmony("dvperformance.finished-sounds");
            var loops = new HarmonyMethod(typeof(FinishedSounds), nameof(SilenceOnly));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(LayeredAudio.Layer), nameof(LayeredAudio.Layer.SetVolume)), transpiler: loops);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(LayeredAudio), nameof(LayeredAudio.Play), Type.EmptyTypes), transpiler: loops);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(LayeredAudio), nameof(LayeredAudio.Stop), Type.EmptyTypes), transpiler: loops);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Pool), nameof(Pool.ReturnAudioSourceToPool)),
                transpiler: new HarmonyMethod(typeof(FinishedSounds), nameof(LeaveOn)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(EnvironmentSoundSystem), "LateUpdate", Type.EmptyTypes),
                transpiler: new HarmonyMethod(typeof(FinishedSounds), nameof(Surroundings)));
            return true;
        }

        private static IEnumerable<CodeInstruction> LeaveOn(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var set = AccessTools.DeclaredMethod(typeof(GameObject), nameof(GameObject.SetActive));
            var at = code.FindIndex(c => c.Calls(set));
            if (at < 1 || code[at - 1].opcode != OpCodes.Ldc_I4_0 || code.FindLastIndex(c => c.Calls(set)) != at)
                throw new InvalidOperationException("NAudio.ReturnAudioSourceToPool is not the one this was written for");
            code[at].opcode = OpCodes.Pop;
            code[at].operand = null;
            code.Insert(at + 1, new CodeInstruction(OpCodes.Pop));
            return code;
        }

        private static IEnumerable<CodeInstruction> SilenceOnly(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var switches = code.Where(c => c.Calls(AccessTools.PropertySetter(typeof(Behaviour), nameof(Behaviour.enabled)))).ToList();
            if (switches.Count == 0)
                throw new InvalidOperationException("LayeredAudio is not the one this was written for");
            foreach (var c in switches)
            {
                c.opcode = OpCodes.Call;
                c.operand = AccessTools.DeclaredMethod(typeof(FinishedSounds), nameof(Switch));
            }
            return code;
        }

        // The game goes by whether these are on, so that is answered here too.
        private static IEnumerable<CodeInstruction> Surroundings(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var asks = code.Where(c => c.Calls(AccessTools.PropertyGetter(typeof(Behaviour), nameof(Behaviour.enabled)))).ToList();
            var switches = code.Where(c => c.Calls(AccessTools.PropertySetter(typeof(Behaviour), nameof(Behaviour.enabled)))).ToList();
            if (asks.Count != 4 || switches.Count != 6)
                throw new InvalidOperationException("EnvironmentSoundSystem.LateUpdate is not the one this was written for");
            foreach (var c in asks)
                c.operand = AccessTools.DeclaredMethod(typeof(FinishedSounds), nameof(IsHeard));
            foreach (var c in switches)
                c.operand = AccessTools.DeclaredMethod(typeof(FinishedSounds), nameof(SetHeard));
            foreach (var c in asks.Concat(switches))
                c.opcode = OpCodes.Call;
            return code;
        }

        private static bool IsHeard(AudioSource source) => source.enabled && !Silent.TryGetValue(source, out _);

        private static void SetHeard(AudioSource source, bool on)
        {
            if (on)
            {
                var was = Silent.TryGetValue(source, out var startsItself);
                source.enabled = true;
                if (!was)
                    return;
                Silent.Remove(source);
                if (startsItself != Yes)
                    return;
                source.playOnAwake = true;
                source.Play();
            }
            else if (IsHeard(source))
            {
                Silent.Add(source, source.playOnAwake ? Yes : No);
                source.playOnAwake = false;
                source.Stop();
            }
        }

        // The game has just stopped a source it switches off here.
        private static void Switch(AudioSource source, bool on)
        {
            if (!on)
            {
                if (source.playOnAwake)
                {
                    source.playOnAwake = false;
                    StartsItself.Remove(source);
                    StartsItself.Add(source, Yes);
                }
                return;
            }
            source.enabled = true;
            if (StartsItself.Remove(source))
                source.playOnAwake = true;
        }
    }
}
