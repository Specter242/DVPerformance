using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Obi;
using UnityEngine;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// The game builds every hose's and cable's mesh again each frame, seen or not. This builds one only if a particle of
    /// it has moved against the rope since it was last built, or on the frame it comes into view. A change to the rope
    /// itself (its thickness, say) builds it at once, as in the game: only the call made every frame is looked at here.
    /// </summary>
    internal static class RopeSkip
    {
        // The most a particle may be off from where it is drawn, m.
        private const float Tolerance = 0.0002f;
        // The longest one that moved out of view stays as it was drawn, s: where it was may be out of view and where it is not.
        private const float Longest = 0.25f;

        private sealed class Drawn
        {
            public Mesh Mesh;
            public Vector3[] Points;
            public float Length, At;
            public MeshRenderer Shown;
            public Hung Start, End;
        }

        // What hangs on an end of a rope (a whistle cord's knot), as it lay against the rope when that was last drawn. It
        // belongs to no car: in the game only drawing the rope carries it along.
        private struct Hung
        {
            private GameObject thing;
            private Vector3 position;
            private Quaternion rotation;

            public void Note(GameObject now, Transform rope)
            {
                thing = now;
                if (now == null)
                    return;
                position = rope.InverseTransformPoint(now.transform.position);
                rotation = Quaternion.Inverse(rope.rotation) * now.transform.rotation;
            }

            public bool Follow(GameObject now, Transform rope)
            {
                if (!ReferenceEquals(now, thing))
                    return false;
                if (now != null)
                    now.transform.SetPositionAndRotation(rope.TransformPoint(position), rope.rotation * rotation);
                return true;
            }
        }

        private static readonly ConditionalWeakTable<ObiRope, Drawn> Last = new ConditionalWeakTable<ObiRope, Drawn>();

        public static bool Load(UnityModManager.ModEntry entry)
        {
            new Harmony("dvperformance.ropes").Patch(AccessTools.DeclaredMethod(typeof(ObiRope), nameof(ObiRope.OnSolverFrameEnd), Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(RopeSkip), nameof(NeedsDrawing)), postfix: new HarmonyMethod(typeof(RopeSkip), nameof(Hang)));
            return true;
        }

        private static bool NeedsDrawing(ObiRope __instance)
        {
            var rope = __instance;
            // A rope that can tear or is drawn some other way changes without its particles moving.
            if (rope.tearable || rope.renderMode != ObiRope.RenderingMode.ProceduralRope || rope.ropeMesh == null || !rope.InSolver)
                return true;
            var drawn = Last.GetOrCreateValue(rope);
            var hangs = rope.startPrefabInstance != null || rope.endPrefabInstance != null;
            // Never drawn, or something else hangs on it now.
            if (hangs && (drawn.Points == null || !drawn.Start.Follow(rope.startPrefabInstance, rope.transform) || !drawn.End.Follow(rope.endPrefabInstance, rope.transform)))
                return Note(rope, drawn);
            // Worked out for this frame just before the ropes are drawn (ObiSolver.EndFrame). Left as it was drawn last:
            // nothing of it is in view.
            if (!rope.Solver.IsVisible)
                return false;
            var particles = rope.particleIndices;
            var at = rope.Solver.renderablePositions;
            var toLocal = rope.transform.worldToLocalMatrix;
            var points = drawn.Points;
            if (drawn.Mesh != rope.ropeMesh || points == null || points.Length != particles.Length || drawn.Length != rope.RestLength)
                return Note(rope, drawn);
            for (var i = 0; i < particles.Length; i++)
                if ((toLocal.MultiplyPoint3x4(at[particles[i]]) - points[i]).sqrMagnitude > Tolerance * Tolerance)
                    // It moved. Nothing of it, nor of its shadow, was in the last picture: it can wait until it is.
                    return drawn.Shown != null && !drawn.Shown.isVisible && Time.unscaledTime < drawn.At ? false : Note(rope, drawn);
            return false;
        }

        // The rope is about to be drawn as it is now.
        private static bool Note(ObiRope rope, Drawn drawn)
        {
            var particles = rope.particleIndices;
            if (drawn.Points == null || drawn.Points.Length != particles.Length)
                drawn.Points = new Vector3[particles.Length];
            if (drawn.Shown == null)
                drawn.Shown = rope.GetComponent<MeshRenderer>();
            drawn.Mesh = rope.ropeMesh;
            drawn.Length = rope.RestLength;
            // Not all of a train's on the same frame.
            drawn.At = Time.unscaledTime + Longest * (1f + (rope.GetInstanceID() & 15) / 16f);
            var at = rope.Solver.renderablePositions;
            var toLocal = rope.transform.worldToLocalMatrix;
            for (var i = 0; i < particles.Length; i++)
                drawn.Points[i] = toLocal.MultiplyPoint3x4(at[particles[i]]);
            return true;
        }

        private static void Hang(ObiRope __instance, bool __runOriginal)
        {
            var rope = __instance;
            if (!__runOriginal || rope.startPrefabInstance == null && rope.endPrefabInstance == null || !Last.TryGetValue(rope, out var drawn))
                return;
            drawn.Start.Note(rope.startPrefabInstance, rope.transform);
            drawn.End.Note(rope.endPrefabInstance, rope.transform);
        }
    }
}
