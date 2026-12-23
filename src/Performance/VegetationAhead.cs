using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection.Emit;
using AwesomeTechnologies.Billboards;
using AwesomeTechnologies.BillboardSystem;
using AwesomeTechnologies.VegetationSystem;
using HarmonyLib;
using Unity.Jobs;
using UnityEngine;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// The game grows a patch of trees, grass or far tree pictures the moment it comes into view, all patches of that
    /// frame at once, and waits for them: 6 to 12 ms, and most of the plain game's slow frames on a run. This grows the
    /// patches about to come into view beforehand, a few kinds of plant of one patch a frame, with the game's own code. What
    /// is in view and not yet grown is still the game's to do at once, so nothing appears late.
    /// </summary>
    internal static class VegetationAhead
    {
        // How far past the distance at which the game wants them the far tree pictures are made, m.
        private const float PictureMargin = 250f;
        // The most of a frame spent on finishing the pictures of a patch, ms.
        private const float PictureTime = 0.4f;
        // The most of a frame spent on giving out the work of growing a patch ahead, ms, and with many of them waiting. The
        // work itself takes other threads several times that, and the game waits for it later in the same frame.
        private const float GrowTime = 0.35f, BusyGrowTime = 0.7f;
        private const int Busy = 60;

        private struct Patch
        {
            public VegetationCell Cell;
            public int Band;
            public float Order;
        }

        private static readonly Comparison<Patch> LastFirst = (a, b) => b.Order.CompareTo(a.Order);
        private static readonly List<Patch> Near = new List<Patch>();
        private static readonly HashSet<VegetationCell> Held = new HashSet<VegetationCell>();
        private static readonly List<VegetationCell> Around = new List<VegetationCell>();
        private static readonly Stopwatch Watch = new Stopwatch();

        private static VegetationSystemPro system;
        private static Vector3 center;
        private static float nextLook, nextPictures;
        private static VegetationCell growing;
        private static int growingBand;
        // The patch being grown a few kinds at a time, and how far along it is.
        private static VegetationCell sown;
        private static int sownPackage, sownItem;
        // The patch of far tree pictures being made, and how far along it is.
        private static BillboardCell pictures;
        private static bool grown;
        private static int package, item;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var harmony = new Harmony("dvperformance.vegetation-ahead");
            harmony.Patch(AccessTools.DeclaredMethod(typeof(VegetationSystemPro), "Update", Type.EmptyTypes),
                transpiler: new HarmonyMethod(typeof(VegetationAhead), nameof(AskWhichPart)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(PredictiveCellLoader), nameof(PredictiveCellLoader.GetCellsToLoad)),
                postfix: new HarmonyMethod(typeof(VegetationAhead), nameof(AddNext)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(PredictiveCellLoader), nameof(PredictiveCellLoader.RemoveCellsFlaggedForRemoval), Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(VegetationAhead), nameof(KeepHeld)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(VegetationSystemPro), nameof(VegetationSystemPro.LateUpdate), Type.EmptyTypes),
                postfix: new HarmonyMethod(typeof(VegetationAhead), nameof(MakePictures)));
            // Both do away with every patch there is.
            foreach (var ends in new[] { "SetupVegetationSystem", "OnDisable" })
                harmony.Patch(AccessTools.DeclaredMethod(typeof(VegetationSystemPro), ends, Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(VegetationAhead), nameof(Forget)));
            return true;
        }

        // The game grows what its (unused) list of patches to load ahead holds, grass and all. Both arguments that say how
        // much of the patch to grow are asked for here instead.
        private static IEnumerable<CodeInstruction> AskWhichPart(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var grow = AccessTools.DeclaredMethod(typeof(VegetationCellSpawner), nameof(VegetationCellSpawner.SpawnVegetationCell),
                new[] { typeof(VegetationCell), typeof(int), typeof(bool).MakeByRefType(), typeof(bool) });
            var at = code.FindIndex(c => c.Calls(grow));
            if (at < 4 || code[at - 1].opcode != OpCodes.Ldc_I4_0 || code[at - 3].opcode != OpCodes.Ldc_I4_0 || !code[at - 4].IsLdloc())
                throw new InvalidOperationException("VegetationSystemPro.Update is not the one this was written for");
            var cell = code[at - 4];
            code[at - 1] = new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(VegetationAhead), nameof(PicturesOnly)));
            code.Insert(at - 1, new CodeInstruction(cell.opcode, cell.operand));
            code[at - 3] = new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(VegetationAhead), nameof(Band)));
            code.Insert(at - 3, new CodeInstruction(cell.opcode, cell.operand));
            return code;
        }

        private static int Band(VegetationCell cell) => cell == growing ? growingBand : Held.Contains(cell) ? 1 : 0;

        private static bool PicturesOnly(VegetationCell cell) => cell != growing && Held.Contains(cell);

        private static void Reset(VegetationSystemPro now)
        {
            system = now;
            Near.Clear();
            sown = null;
            Drop();
            nextLook = nextPictures = 0f;
        }

        private static void Forget(VegetationSystemPro __instance)
        {
            if (system == __instance)
                Reset(null);
        }

        private static void Drop()
        {
            pictures = null;
            Held.Clear();
            Around.Clear();
        }

        // Called in the game's Update, where patches are grown; the game waits for them in its LateUpdate.
        private static void AddNext(VegetationSystemPro ____vegetationSystemPro, List<VegetationCell> preloadList)
        {
            if (system != ____vegetationSystemPro)
                Reset(____vegetationSystemPro);
            growing = null;
            if (preloadList.Count > 0 || !WorldStreamingInit.IsLoaded)
                return;
            VegetationStudioCamera camera = null;
            foreach (var c in system.VegetationStudioCameraList)
                if (c.Enabled && !c.RenderBillboardsOnly && c.PotentialVisibleVegetationCellList != null)
                {
                    camera = c;
                    break;
                }
            if (camera == null)
                return;

            // The game lists the patches in reach again each time the camera has moved a patch's width.
            if (camera._potentialCellsCenterPosition != center || Near.Count == 0 && Time.unscaledTime >= nextLook)
                Look(camera);
            while (Near.Count > 0)
            {
                var next = Near[Near.Count - 1];
                if (next.Cell.LoadedDistanceBand <= next.Band)
                {
                    Near.RemoveAt(Near.Count - 1);
                    continue;
                }
                if (!Sow(next))
                    return;
                Near.RemoveAt(Near.Count - 1);
                growing = next.Cell;
                growingBand = next.Band;
                preloadList.Add(next.Cell);
                return;
            }

            if (pictures != null && pictures.Loaded)
                Drop();
            if (pictures == null)
            {
                if (Time.unscaledTime < nextPictures)
                    return;
                if (!FindPictures(camera))
                {
                    nextPictures = Time.unscaledTime + 1f;
                    return;
                }
            }
            grown = true;
            foreach (var cell in Around)
                if (!Ready(cell))
                {
                    grown = false;
                    preloadList.Add(cell);
                    if (preloadList.Count == 2)
                        break;
                }
        }

        // Starts on some more kinds of plant of a patch. The game skips those it finds done when it grows the patch as a whole,
        // which is all that's left once this returns true.
        private static bool Sow(Patch patch)
        {
            var cell = patch.Cell;
            if (sown != cell)
            {
                sown = cell;
                sownPackage = sownItem = 0;
            }
            var spawner = system.VegetationCellSpawner;
            var most = Near.Count > Busy ? BusyGrowTime : GrowTime;
            var any = false;
            Watch.Restart();
            for (; sownPackage < system.VegetationPackageProList.Count; sownPackage++, sownItem = 0)
                for (var kinds = system.VegetationPackageProList[sownPackage].VegetationInfoList; sownItem < kinds.Count; sownItem++)
                {
                    if (patch.Band > kinds[sownItem].GetDistanceBand() || cell.VegetationPackageInstancesList[sownPackage].LoadStateList[sownItem] == 1)
                        continue;
                    if (any && Watch.Elapsed.TotalMilliseconds > most)
                        return false;
                    if (!any)
                    {
                        any = true;
                        // Has the game hand back the memory used for growing it, and clear the patch should it fall out of reach.
                        spawner.CompactMemoryCellList.Add(cell);
                        if (!system.LoadedVegetationCellList.Contains(cell))
                            system.LoadedVegetationCellList.Add(cell);
                    }
                    spawner.CellJobHandleList.Add(spawner.ExecuteSpawnRules(cell, cell.Rectangle, sownPackage, sownItem));
                }
            if (any)
                return false;
            sown = null;
            return true;
        }

        private static bool Ready(VegetationCell cell) => cell.LoadedDistanceBand <= 1 || cell.LoadedBillboards;

        private static Vector3 Position(VegetationStudioCamera camera) => camera.SelectedCamera.transform.position - camera._floatingOriginOffset;

        // The patches the game may want before it lists them again, those ahead first and then the nearest.
        private static void Look(VegetationStudioCamera camera)
        {
            center = camera._potentialCellsCenterPosition;
            nextLook = Time.unscaledTime + 1f;
            Near.Clear();
            var from = Position(camera);
            var ahead = camera.SelectedCamera.transform.forward;
            var grass = system.VegetationSettings.GetVegetationDistance() + system.VegetationCellSize * 2f;
            var trees = system.VegetationSettings.GetTreeDistance() + system.VegetationCellSize * 2f;
            foreach (var cell in camera.PotentialVisibleVegetationCellList)
            {
                if (cell.LoadedDistanceBand == 0 || !cell.Prepared || !cell.Enabled)
                    continue;
                var to = cell.VegetationCellBounds.center - from;
                to.y = 0f;
                var distance = to.magnitude;
                var edge = distance - cell.VegetationCellBounds.extents.magnitude;
                var band = edge < grass ? 0 : 1;
                if (edge > trees || cell.LoadedDistanceBand <= band)
                    continue;
                Near.Add(new Patch { Cell = cell, Band = band, Order = distance + (to.x * ahead.x + to.z * ahead.z < 0f ? 100000f : 0f) });
            }
            Near.Sort(LastFirst);
        }

        // The nearest patch of far tree pictures not made yet that is in reach, or soon will be, within 60° of the view.
        private static bool FindPictures(VegetationStudioCamera camera)
        {
            var from = Position(camera);
            var ahead = camera.SelectedCamera.transform.forward;
            ahead.y = 0f;
            ahead.Normalize();
            var nearest = system.VegetationSettings.GetBillboardDistance() + system.BillboardCellSize + PictureMargin;
            foreach (var cell in system.BillboardCellList)
            {
                if (cell.Loaded || !cell.Prepared)
                    continue;
                var to = cell.BilllboardCellBounds.center - from;
                to.y = 0f;
                var distance = to.magnitude;
                var edge = distance - system.BillboardCellSize * 0.71f;
                if (edge >= nearest || edge > 0f && Vector3.Dot(to, ahead) < distance * 0.5f)
                    continue;
                nearest = edge;
                pictures = cell;
            }
            if (pictures == null)
                return false;
            system.VegetationCellQuadTree.Query(pictures.Rectangle, Around);
            Around.RemoveAll(cell => !cell.Prepared);
            Held.UnionWith(Around);
            package = item = 0;
            return true;
        }

        // The game clears each frame what it grew beyond its reach; the trees being made into pictures are needed a little longer.
        private static void KeepHeld()
        {
            foreach (var cell in Held)
                cell.FlagForRemoval = false;
        }

        // VegetationSystemPro.LoadBillboardCells for one patch, a few kinds of tree a frame. It runs once the game has waited
        // for this frame's patches, and nothing else is growing.
        private static void MakePictures(VegetationSystemPro __instance)
        {
            if (pictures == null || !grown || __instance != system || !system.InitDone)
                return;
            if (pictures.Loaded || !Around.TrueForAll(Ready))
                return;
            Watch.Restart();
            var packages = pictures.VegetationPackageBillboardInstancesList;
            for (; package < packages.Count; package++, item = 0)
                for (var kinds = packages[package].BillboardInstanceList; item < kinds.Count; item++)
                {
                    var info = system.VegetationPackageProList[package].VegetationInfoList[item];
                    if (info.VegetationType != VegetationType.Tree || kinds[item].Loaded)
                        continue;
                    if (Watch.Elapsed.TotalMilliseconds > PictureTime)
                        return;
                    Make(kinds[item], info);
                }
            // The game marks the other kinds as done too. One it cleared meanwhile (new ground under it) is made again.
            package = item = 0;
            foreach (var p in packages)
                for (var i = 0; i < p.BillboardInstanceList.Count; i++)
                    if (!p.BillboardInstanceList[i].Loaded)
                    {
                        if (system.VegetationPackageProList[packages.IndexOf(p)].VegetationInfoList[i].VegetationType == VegetationType.Tree)
                            return;
                        p.BillboardInstanceList[i].InstanceCount = 0;
                        p.BillboardInstanceList[i].Loaded = true;
                    }
            pictures.Loaded = true;
            Drop();
        }

        private static void Make(BillboardInstance picture, VegetationItemInfoPro info)
        {
            var job = default(JobHandle);
            foreach (var cell in Around)
                job = new MergeCellInstancesJob
                {
                    OutputNativeList = picture.InstanceList,
                    InputNativeList = cell.VegetationPackageInstancesList[package].VegetationItemMatrixList[item],
                }.Schedule(job);
            var size = info.Bounds.extents;
            new BillboardGenerator.CreateBillboardMeshJob
            {
                InstanceList = picture.InstanceList,
                VerticeList = picture.VerticeList,
                NormalList = picture.NormalList,
                UvList = picture.UvList,
                Uv2List = picture.Uv2List,
                Uv3List = picture.Uv3List,
                IndexList = picture.IndexList,
                BoundsYExtent = size.y,
                VegetationItemSize = Mathf.Max(size.x, size.y, size.z) * 2f,
            }.Schedule(job).Complete();
            picture.InstanceCount = picture.InstanceList.Length;
            if (picture.InstanceCount > 0)
                picture.Mesh = BillboardGenerator.CreateMeshFromBillboardInstance(picture);
            picture.Loaded = true;
        }
    }
}
