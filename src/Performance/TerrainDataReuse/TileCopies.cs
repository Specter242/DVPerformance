using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DV.TerrainSystem;
using DV.Utils;
using HarmonyLib;
using JBooth.MicroSplat;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Performance.TerrainDataReuse
{
    internal sealed class TileCopies : MonoBehaviour
    {
        private sealed class Tile
        {
            internal Terrain Renderer;
            internal MicroSplatTerrain Shading;
            internal TerrainData PendingSource;
            internal TerrainData OwnedCopy;
            internal bool Queued;
        }

        private static readonly ConditionalWeakTable<MicroSplatVisibilityHack, Tile> Tiles =
            new ConditionalWeakTable<MicroSplatVisibilityHack, Tile>();
        private static readonly AccessTools.FieldRef<MicroSplatVisibilityHack, Terrain> Child =
            AccessTools.FieldRefAccess<MicroSplatVisibilityHack, Terrain>("childTerrain");
        private static readonly AccessTools.FieldRef<MicroSplatVisibilityHack, MicroSplatTerrain> Shading =
            AccessTools.FieldRefAccess<MicroSplatVisibilityHack, MicroSplatTerrain>("childMicroSplat");

        private static readonly int PerPixelNormal = Shader.PropertyToID("_PerPixelNormal");
        private static TileCopies worker;
        private readonly Queue<Tile> pending = new Queue<Tile>();
        private Coroutine draining;
        private int lastLoadFrame;
        private TerrainGrid grid;
        private const int MostWait = 120;

        internal static void Initialize()
        {
            var host = new GameObject("Terrain Data Reuse");
            Object.DontDestroyOnLoad(host);
            worker = host.AddComponent<TileCopies>();
        }

        internal static TerrainData Borrow(TerrainData source, MicroSplatVisibilityHack owner)
        {
            var tile = Tiles.GetValue(owner, CreateTile);
            tile.PendingSource = source;
            if (!tile.Queued)
            {
                worker.pending.Enqueue(tile);
                tile.Queued = true;
            }
            worker.lastLoadFrame = Time.frameCount;
            if (worker.draining == null)
                worker.draining = worker.StartCoroutine(worker.Drain());
            return source;
        }

        private static Tile CreateTile(MicroSplatVisibilityHack owner)
        {
            return new Tile { Renderer = Child(owner), Shading = Shading(owner) };
        }

        internal static void Release(Object previous, MicroSplatVisibilityHack owner)
        {
            if (Tiles.TryGetValue(owner, out var tile))
            {
                tile.PendingSource = null;
                if (tile.OwnedCopy && previous == tile.OwnedCopy)
                    Object.Destroy(tile.OwnedCopy);
                tile.OwnedCopy = null;
            }
        }

        private bool Laying()
        {
            if (grid == null)
                grid = SingletonBehaviour<TerrainGrid>.Instance;
            return grid != null && grid.worldUpdateCoro != null;
        }

        private IEnumerator Drain()
        {
            while (pending.Count > 0)
            {
                yield return null;
                // The game is still laying out tiles, or growing trees on them, which takes the frame up already.
                if (lastLoadFrame == Time.frameCount || Laying() && Time.frameCount - lastLoadFrame < MostWait)
                    continue;
                // Not in two frames in a row.
                yield return null;
                if (pending.Count == 0)
                    break;

                var tile = pending.Dequeue();
                tile.Queued = false;
                var source = tile.PendingSource;
                tile.PendingSource = null;
                if (!source || !tile.Renderer || !tile.Renderer.isActiveAndEnabled || tile.Renderer.terrainData != source)
                    continue;

                TerrainData copy = null;
                try
                {
                    copy = Object.Instantiate(source);
                    var oldNormal = tile.Renderer.normalmapTexture;
                    copy.terrainLayers = Array.Empty<TerrainLayer>();
                    tile.Renderer.terrainData = copy;
                    tile.OwnedCopy = copy;
                    // A full material sync would overwrite modded properties and can allocate another
                    // material on an invisible tile. Only the renderer-dependent maps have changed.
                    var material = tile.Shading.matInstance;
                    if (material && material.HasProperty(PerPixelNormal) && material.GetTexture(PerPixelNormal) == oldNormal)
                        material.SetTexture(PerPixelNormal, tile.Renderer.normalmapTexture);
                    tile.Shading.ApplyBlendMap();
                }
                catch (Exception e)
                {
                    // Restore the valid shared surface and continue servicing the other tiles.
                    tile.Renderer.terrainData = source;
                    tile.OwnedCopy = null;
                    Object.Destroy(copy);
                    Debug.LogException(e);
                }
            }
            draining = null;
        }
    }
}
