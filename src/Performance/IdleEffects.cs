using System;
using System.Collections.Generic;
using DV.Highlighting;
using HarmonyLib;
using SCPE;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// The outline drawn around what the player points at, and the sun's shafts, each take full-screen passes every frame,
    /// with nothing outlined and with the sun behind the camera too, when they add nothing. This leaves them out then.
    /// </summary>
    internal static class IdleEffects
    {
        private static Delegate looked;
        private static Highlight[] outlines = new Highlight[0];
        private static AccessTools.FieldRef<Highlight, Dictionary<Renderer, int>> outlined;
        private static System.Reflection.FieldInfo listeners;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            outlined = AccessTools.FieldRefAccess<Highlight, Dictionary<Renderer, int>>("renderers");
            listeners = AccessTools.DeclaredField(typeof(HighlightEffectRenderer), "RenderEffects") ?? throw new MissingFieldException("HighlightEffectRenderer.RenderEffects");
            if (AccessTools.DeclaredMethod(typeof(HighlightEffect), "IsEnabledAndSupported") != null)
                throw new InvalidOperationException("HighlightEffect is not the one this was written for");
            var harmony = new Harmony("dvperformance.idle-effects");
            harmony.Patch(AccessTools.DeclaredMethod(typeof(PostProcessEffectSettings), nameof(PostProcessEffectSettings.IsEnabledAndSupported)),
                postfix: new HarmonyMethod(typeof(IdleEffects), nameof(OutlineNeeded)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Sunshafts), nameof(Sunshafts.IsEnabledAndSupported)),
                postfix: new HarmonyMethod(typeof(IdleEffects), nameof(ShaftsNeeded)));
            return true;
        }

        private static void OutlineNeeded(PostProcessEffectSettings __instance, ref bool __result)
        {
            if (__result && __instance is HighlightEffect)
                __result = Outlined();
        }

        private static bool Outlined()
        {
            var now = (Delegate)listeners.GetValue(null);
            if (now != looked)
            {
                looked = now;
                var all = now?.GetInvocationList() ?? new Delegate[0];
                var known = new List<Highlight>();
                foreach (var one in all)
                    if (one.Target is Highlight outline)
                        known.Add(outline);
                // Someone else draws here: leave the pass in.
                outlines = known.Count == all.Length ? known.ToArray() : null;
            }
            if (outlines == null)
                return true;
            foreach (var outline in outlines)
                if (outlined(outline).Count > 0)
                    return true;
            return false;
        }

        // The game itself draws them with no strength once the sun is behind the camera.
        private static void ShaftsNeeded(PostProcessRenderContext context, ref bool __result)
        {
            if (!__result || context.stereoActive)
                return;
            var eyes = context.camera.transform;
            if (Vector3.Dot(eyes.forward, Sunshafts.sunPosition - eyes.position) < 0f)
                __result = false;
        }
    }
}
