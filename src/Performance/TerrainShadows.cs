using System;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// The long shadows hills cast are worked out on the graphics card for the whole map: every frame a sixteenth of it,
    /// and again the sixteenth around the camera. They depend on nothing but where the sun (or moon) stands. This works a
    /// piece out again only once the light has moved since that piece was last done.
    /// </summary>
    internal static class TerrainShadows
    {
        private const int Chunks = 16;
        // The least the light turns for a piece to be done again, radians: 0.005 degrees. With the sun 5 degrees up, the
        // tip of a 200 m hill's shadow moves 2 m.
        private const float Still = 8.7e-5f;
        // All of it is done again this often whatever the light does, s.
        private const float Longest = 5f;

        private static readonly Vector3[] Done = new Vector3[Chunks];
        private static readonly float[] When = new float[Chunks];
        private static Vector3 nearDone;
        private static int farFrame;
        private static RenderTexture into;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var march = AccessTools.DeclaredMethod(typeof(ShadowTracer), "DispatchRaymarch");
            if (march == null || march.GetParameters().Length != 1 || Enum.GetNames(march.GetParameters()[0].ParameterType).Join(null, ",") != "Full,RoundRobinPartial,AroundCamera")
                throw new InvalidOperationException("ShadowTracer.DispatchRaymarch is not the one this was written for");
            new Harmony("dvperformance.terrain-shadows").Patch(march, prefix: new HarmonyMethod(typeof(TerrainShadows), nameof(Needed)));
            return true;
        }

        private static bool Needed(ShadowTracer __instance, int mode, ref int ___chunkRobin)
        {
            var tracer = __instance;
            if (tracer.sunLight == null || tracer.output == null || mode == 0)
                return true;
            if (into != tracer.output)
            {
                // A new picture starts empty.
                into = tracer.output;
                Array.Clear(Done, 0, Chunks);
                nearDone = Vector3.zero;
            }
            var light = tracer.sunLight.transform.forward;
            var now = Time.unscaledTime;
            var nearDue = !Same(light, nearDone);
            if (mode == 1)
            {
                // One piece a frame: while the light moves all the time, the map's and the camera's take turns.
                if (nearDue && farFrame == Time.frameCount - 1)
                    return false;
                // The piece whose turn it is; a piece that needs nothing gives its turn to the next that does.
                for (var i = 0; i < Chunks; i++)
                {
                    var chunk = (___chunkRobin + i) % Chunks;
                    if (Same(light, Done[chunk]) && now - When[chunk] < Longest)
                        continue;
                    ___chunkRobin = chunk;
                    Done[chunk] = light;
                    When[chunk] = now;
                    farFrame = Time.frameCount;
                    return true;
                }
                return false;
            }
            // Around the camera, for the light there to be right soon and not only when its piece's turn comes. Where the
            // camera goes matters nothing: once the light has stopped, the whole map is as it should be.
            if (!nearDue || farFrame == Time.frameCount)
                return false;
            nearDone = light;
            return true;
        }

        private static bool Same(Vector3 a, Vector3 b) => (a - b).sqrMagnitude <= Still * Still;
    }
}
