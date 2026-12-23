using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwesomeTechnologies.VegetationSystem;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Performance
{
    /// <summary>
    /// Where the plants of one kind in one patch stand, as boxes around those in each of 8 by 8 squares, and from it which
    /// levels of detail any of them can be drawn at. The graphics card sorts the plants by the same rule, one by one.
    /// </summary>
    internal sealed class PlantPlaces
    {
        private const int Across = 8;

        /// <summary>What the rule goes by: how far away each level ends, m, and past which nothing is drawn.</summary>
        internal struct Rule
        {
            public float End0, End1, End2, Range, Fade;
            public int Levels;

            public bool Same(in Rule o) => End0 == o.End0 && End1 == o.End1 && End2 == o.End2 && Range == o.Range && Fade == o.Fade && Levels == o.Levels;

            public static Rule Of(VegetationItemModelInfo model, float range, float factor, float bias, float fade) => new Rule
            {
                End0 = Mathf.Clamp(model.LOD1Distance * factor * bias, 0f, range),
                End1 = Mathf.Clamp(model.LOD2Distance * factor * bias, 0f, range),
                End2 = Mathf.Clamp(model.LOD3Distance * factor * bias, 0f, range),
                Range = range,
                Fade = fade,
                Levels = Mathf.Clamp(model.LODCount, 1, 4),
            };

            // The levels at which something between these distances can be drawn, as bits. The last level a plant has goes on to where the plant ends.
            private int Between(float near, float far)
            {
                var levels = 0;
                if (Levels == 1 || near <= End0 + Fade) levels |= 1;
                if (Levels > 1 && far > End0 && (Levels == 2 || near <= End1 + Fade)) levels |= 2;
                if (Levels > 2 && far > End1 && (Levels == 3 || near <= End2 + Fade)) levels |= 4;
                if (Levels > 3 && far > End2) levels |= 8;
                return levels;
            }

            public int At(Vector3 eyes, float slack, float falloff, float x0, float y0, float z0, float x1, float y1, float z1)
            {
                float a = x0 - eyes.x, b = eyes.x - x1, c = y0 - eyes.y, d = eyes.y - y1, e = z0 - eyes.z, f = eyes.z - z1;
                float nx = Math.Max(0f, Math.Max(a, b)), ny = Math.Max(0f, Math.Max(c, d)), nz = Math.Max(0f, Math.Max(e, f));
                var near = Mathf.Sqrt(nx * nx + ny * ny + nz * nz) - slack;
                var end = Range * falloff + Fade;
                if (near >= end)
                    return 0;
                float fx = Math.Max(-a, -b), fy = Math.Max(-c, -d), fz = Math.Max(-e, -f);
                return Between(near, Math.Min(end, Mathf.Sqrt(fx * fx + fy * fy + fz * fz) + slack));
            }
        }

        private static readonly ConditionalWeakTable<VegetationPackageInstances, PlantPlaces[]> Known = new ConditionalWeakTable<VegetationPackageInstances, PlantPlaces[]>();
        private static readonly float[] Boxes = new float[Across * Across * 6];

        private readonly ComputeBuffer of;
        // Lowest and highest corner of each square's plants, and of all.
        private readonly float[] squares;
        private Vector3 low, high;
        private readonly float falloff;

        /// <summary>The places of one kind in a patch. A patch grown again has a new buffer, and is looked at again.</summary>
        public static PlantPlaces Of(VegetationPackageInstances grown, int kind)
        {
            var kinds = Known.GetValue(grown, g => new PlantPlaces[g.VegetationItemMatrixList.Count]);
            var buffer = grown.VegetationItemComputeBufferList[kind].ComputeBuffer;
            var places = kinds[kind];
            if (places == null || !ReferenceEquals(places.of, buffer))
                kinds[kind] = places = new PlantPlaces(buffer, grown.VegetationItemMatrixList[kind]);
            return places;
        }

        private unsafe PlantPlaces(ComputeBuffer buffer, NativeList<MatrixInstance> plants)
        {
            of = buffer;
            var count = plants.Length;
            var first = (MatrixInstance*)plants.GetUnsafeReadOnlyPtr();
            float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue, most = 0f;
            var p = first;
            for (var i = 0; i < count; i++, p++)
            {
                float x = p->Matrix.m03, y = p->Matrix.m13, z = p->Matrix.m23;
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                if (y > y1) y1 = y;
                if (z < z0) z0 = z;
                if (z > z1) z1 = z;
                if (p->DistanceFalloff > most) most = p->DistanceFalloff;
            }
            low = new Vector3(x0, y0, z0);
            high = new Vector3(x1, y1, z1);
            falloff = most;

            var boxes = Boxes;
            for (var i = 0; i < boxes.Length; i += 6)
            {
                boxes[i] = boxes[i + 1] = boxes[i + 2] = float.MaxValue;
                boxes[i + 3] = boxes[i + 4] = boxes[i + 5] = float.MinValue;
            }
            float sx = Across / Math.Max(x1 - x0, 1f), sz = Across / Math.Max(z1 - z0, 1f);
            var used = 0;
            p = first;
            for (var i = 0; i < count; i++, p++)
            {
                float x = p->Matrix.m03, y = p->Matrix.m13, z = p->Matrix.m23;
                var at = (Math.Min(Across - 1, (int)((x - x0) * sx)) * Across + Math.Min(Across - 1, (int)((z - z0) * sz))) * 6;
                if (boxes[at] == float.MaxValue) used++;
                if (x < boxes[at]) boxes[at] = x;
                if (y < boxes[at + 1]) boxes[at + 1] = y;
                if (z < boxes[at + 2]) boxes[at + 2] = z;
                if (x > boxes[at + 3]) boxes[at + 3] = x;
                if (y > boxes[at + 4]) boxes[at + 4] = y;
                if (z > boxes[at + 5]) boxes[at + 5] = z;
            }
            squares = new float[used * 6];
            for (int i = 0, to = 0; i < boxes.Length; i += 6)
                if (boxes[i] != float.MaxValue)
                {
                    Array.Copy(boxes, i, squares, to, 6);
                    to += 6;
                }
        }

        /// <summary>Adds the levels these plants can be drawn at, seen from there or anywhere within the slack of it.</summary>
        public int Add(int levels, in Rule rule, Vector3 eyes, float slack)
        {
            var all = rule.At(eyes, slack, falloff, low.x, low.y, low.z, high.x, high.y, high.z);
            if ((all & ~levels) == 0)
                return levels;
            var s = squares;
            for (var i = 0; i < s.Length && (all & ~levels) != 0; i += 6)
                levels |= rule.At(eyes, slack, falloff, s[i], s[i + 1], s[i + 2], s[i + 3], s[i + 4], s[i + 5]);
            return levels;
        }
    }
}
