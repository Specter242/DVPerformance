using System;
using System.Collections;
using System.Collections.Generic;
using AwesomeTechnologies.VegetationSystem;
using DV.TerrainSystem;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// Crossing into the next terrain tile, the game puts away a whole edge of tiles and shows the opposite one in a
    /// single frame (18 to 23 ms). This does one tile a frame. The game's distant terrain is switched on under a tile
    /// before it goes, so there is never a gap; a load or a teleport, which has a screen over it, still goes at once.
    /// </summary>
    internal static class TerrainSpread
    {
        private static readonly AccessTools.FieldRef<TerrainGrid, Action> AboutToMove = AccessTools.FieldRefAccess<TerrainGrid, Action>("TerrainsAboutToBeMoved");
        private static readonly AccessTools.FieldRef<TerrainGrid, Action> Moved = AccessTools.FieldRefAccess<TerrainGrid, Action>("TerrainsMoved");
        private static readonly AccessTools.FieldRef<TerrainDataLoadedStateChangedDelegate> Loaded =
            AccessTools.StaticFieldRefAccess<TerrainDataLoadedStateChangedDelegate>(AccessTools.Field(typeof(TerrainGrid), "TerrainDataLoaded"));
        private static readonly AccessTools.FieldRef<TerrainDataLoadedStateChangedDelegate> Unloading =
            AccessTools.StaticFieldRefAccess<TerrainDataLoadedStateChangedDelegate>(AccessTools.Field(typeof(TerrainGrid), "TerrainDataAboutToBeUnloaded"));

        private static MeshTerrain far;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var target = AccessTools.DeclaredMethod(typeof(TerrainGrid), "UpdateWorld", Type.EmptyTypes);
            // Last, so a map mod that brings its own way of doing this keeps it.
            new Harmony("dvperformance.terrain-spread").Patch(target, prefix: new HarmonyMethod(typeof(TerrainSpread), nameof(Replace), new[] { typeof(TerrainGrid), typeof(IEnumerator).MakeByRefType(), typeof(bool) }) { priority = Priority.Last });
            // Looking for it among everything in the world takes 60 ms, so it's noted when it starts, behind the loading screen.
            new Harmony("dvperformance.terrain-spread").Patch(AccessTools.DeclaredMethod(typeof(MeshTerrain), "Start"), postfix: new HarmonyMethod(typeof(TerrainSpread), nameof(Note)));
            return true;
        }

        private static void Note(MeshTerrain __instance) => far = __instance;

        private static bool Replace(TerrainGrid __instance, ref IEnumerator __result, bool __runOriginal)
        {
            if (!__runOriginal || !__instance.currentCoord.HasValue || !WorldStreamingInit.IsLoaded || __instance.trackingReference == null)
                return __runOriginal;
            if (!__instance.IsValidCoord(__instance.targetCoord.Value))
                return true;
            // Under the player there must be ground all along: a jump past the tiles shown is done at once.
            if (__instance.grid[__instance.ToIndex(__instance.targetCoord.Value)].GetStatus() != TerrainGrid.LoadingStatus.Displayed)
                return true;
            __result = Spread(__instance);
            return false;
        }

        // TerrainGrid.UpdateWorld, with a frame between tiles.
        private static IEnumerator Spread(TerrainGrid grid)
        {
            if (grid.queue.Count != 0 || grid.inProgress.Count != 0)
                throw new InvalidOperationException("Only call this when loading is not in progress");
            var target = grid.targetCoord.Value;
            var cells = new HashSet<TerrainGrid.GridCell>();
            grid.GetActiveCellsOutsideRegion(target, cells);
            foreach (var cell in cells)
            {
                if (cell.GetStatus() != TerrainGrid.LoadingStatus.Displayed)
                    continue;
                var vegetation = cell.terrain.GetComponent<UnityTerrain>();
                if (!vegetation)
                    continue;
                vegetation.enabled = false;
                for (var i = 0; i < grid.vegetationReloadWaitFrames; i++)
                    yield return null;
            }
            AboutToMove(grid)?.Invoke();
            // Whatever rests on a tile about to go has to be held still first. The game does that once the tiles have moved,
            // which here is frames later; its distant terrain goes by the tiles shown and waits for then.
            foreach (var told in Moved(grid)?.GetInvocationList() ?? new Delegate[0])
                if (told.Target is WorldStreamingInit || told.Target is BufferStop)
                    ((Action)told)();
            foreach (var cell in cells)
            {
                var status = cell.GetStatus();
                if (status == TerrainGrid.LoadingStatus.Loaded || status == TerrainGrid.LoadingStatus.Displayed)
                    Unloading()?.Invoke(cell.terrainInfo.terrainData, cell.coord);
                if (status == TerrainGrid.LoadingStatus.Displayed)
                    Far(cell.coord, true);
                cell.Unload();
                if (status == TerrainGrid.LoadingStatus.Displayed)
                    yield return null;
            }
            cells.Clear();
            grid.GetCellsInRegion(target, cells);
            foreach (var cell in cells)
            {
                if (cell.GetStatus() == TerrainGrid.LoadingStatus.Displayed)
                    continue;
                cell.DisplayTerrain(grid.ToWorldPosition(cell.coord));
                Loaded()?.Invoke(cell.terrainInfo.terrainData, cell.coord);
                Far(cell.coord, false);
                yield return null;
            }
            // The game waits for this pass to end before it takes a new target, so this is still the one.
            grid.currentCoord = target;
            Moved(grid)?.Invoke();
            foreach (var cell in cells)
            {
                var vegetation = cell.terrain != null ? cell.terrain.GetComponent<UnityTerrain>() : null;
                if (!vegetation)
                    continue;
                // The tiles that stayed are as they were: the stock pass sets these again, to no effect, two frames each.
                vegetation.TerrainPosition = vegetation.transform.localPosition;
                if (vegetation.enabled)
                    continue;
                vegetation.enabled = true;
                for (var i = 0; i < grid.vegetationReloadWaitFrames; i++)
                    yield return null;
            }
            grid.worldUpdateCoro = null;
        }

        // MeshTerrain.ToggleMeshes' index for a tile. Its own pass, on TerrainsMoved, ends with the same tiles shown.
        private static void Far(Vector2Int coord, bool on)
        {
            if (far == null || coord.x < 0 || coord.y < 0 || coord.x >= far.tilesPerAxisTotal || coord.y >= far.tilesPerAxisTotal)
                return;
            var index = coord.y + coord.x * far.tilesPerAxisTotal;
            if (index < far.transform.childCount)
                far.transform.GetChild(index).gameObject.SetActive(on);
        }
    }
}
