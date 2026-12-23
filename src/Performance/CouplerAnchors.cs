using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// ZCouplers moves the point items hang from on every coupler in the world each frame. The points ride on their
    /// cars anyway; only a coupler's swing moves them against the car. So every frame matters only for a coupler beside
    /// the player or a moving car near them; the rest are moved a few times a second, in turn.
    /// </summary>
    internal static class CouplerAnchors
    {
        private const int Turn = 16;
        private const float Near = 60f;
        private const float Beside = 15f;

        private sealed class Anchor
        {
            public TrainCar Car;
            public bool EveryFrame;
            public int Place;
        }

        private static readonly Dictionary<MonoBehaviour, Anchor> Anchors = new Dictionary<MonoBehaviour, Anchor>();
        private static AccessTools.FieldRef<object, ChainCouplerInteraction> chain;
        private static int frame;
        private static Transform player;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var type = AccessTools.TypeByName("DvMod.ZCouplers.Visuals.GadgetAnchorFollower");
            var update = type == null ? null : AccessTools.DeclaredMethod(type, "LateUpdate", Type.EmptyTypes);
            var field = type == null ? null : AccessTools.DeclaredField(type, "chainScript");
            if (update == null || field?.FieldType != typeof(ChainCouplerInteraction) || !typeof(MonoBehaviour).IsAssignableFrom(type))
                return false;
            chain = AccessTools.FieldRefAccess<object, ChainCouplerInteraction>(field);
            new Harmony("dvperformance.coupler-anchors").Patch(update, prefix: new HarmonyMethod(typeof(CouplerAnchors), nameof(Due)));
            WorldStreamingInit.LoadingFinished += Anchors.Clear;
            return true;
        }

        private static bool Due(MonoBehaviour __instance)
        {
            if (frame != Time.frameCount)
            {
                frame = Time.frameCount;
                player = PlayerManager.PlayerTransform;
            }
            if (!Anchors.TryGetValue(__instance, out var anchor))
            {
                var car = chain(__instance)?.couplerAdapter?.coupler?.train;
                if (car == null)
                    return true;
                // Those of deleted cars stay behind; the ones in use come straight back.
                if (Anchors.Count > 2000)
                    Anchors.Clear();
                Anchors[__instance] = anchor = new Anchor { Car = car, Place = __instance.GetInstanceID() & (Turn - 1) };
                return true;
            }
            if ((frame & (Turn - 1)) != anchor.Place)
                return anchor.EveryFrame;
            var near = anchor.Car != null && !anchor.Car.isStationary ? Near : Beside;
            anchor.EveryFrame = player != null && (__instance.transform.position - player.position).sqrMagnitude < near * near;
            return true;
        }
    }
}
