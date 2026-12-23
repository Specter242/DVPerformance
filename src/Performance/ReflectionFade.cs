using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// The game fades from one picture of the surroundings to the next in what shiny things reflect, and makes all six
    /// sides of it and their smaller copies again every frame for seconds on end, for each of two such pictures. This makes
    /// it again only once the fade has moved on by a twenty-fifth.
    /// </summary>
    internal static class ReflectionFade
    {
        private const float Step = 0.04f;

        private sealed class Fade
        {
            public Cubemap From;
            public float At;
        }

        private static readonly ConditionalWeakTable<RenderTexture, Fade> Fades = new ConditionalWeakTable<RenderTexture, Fade>();

        public static bool Load(UnityModManager.ModEntry entry)
        {
            new Harmony("dvperformance.reflection-fade").Patch(AccessTools.DeclaredMethod(typeof(DynamicReflectionProbe), "BlitCubemap",
                    new[] { typeof(CommandBuffer), typeof(Cubemap), typeof(Cubemap), typeof(float), typeof(RenderTexture) }),
                prefix: new HarmonyMethod(typeof(ReflectionFade), nameof(Moved)));
            return true;
        }

        // Skipped, it leaves the list of work the caller then runs empty.
        private static bool Moved(Cubemap source, Cubemap over, float alpha, RenderTexture dest)
        {
            if (source == over || dest == null)
                return true;
            var fade = Fades.GetOrCreateValue(dest);
            if (ReferenceEquals(fade.From, source) && alpha >= fade.At && alpha - fade.At < Step && alpha < 1f && fade.At > 0f)
                return false;
            fade.From = source;
            fade.At = alpha;
            return true;
        }
    }
}
