using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using AwesomeTechnologies.VegetationSystem;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityModManagerNet;

namespace Performance
{
    /// <summary>
    /// Each frame, for every kind of plant, the game has the graphics card copy all patches in view into one list, sort
    /// out which plants of it are in view, and draw them. This keeps the list while the same patches are in view, leaves
    /// out the counts of pictures that aren't drawn (missing levels of detail, shadows of kinds without any) and sets
    /// what doesn't change once. Three in four of the game's draws are of levels of detail no plant is near or far enough
    /// for: those are left out. What is drawn, and how, is the same.
    /// </summary>
    internal static class VegetationDraw
    {
        private const int Slots = 15;
        // How far the camera goes before the levels in use are worked out again, m.
        private const float Slack = 2f;

        // What the list of one kind of plant for one camera was made from, and what its drawing needs.
        private sealed class Kind
        {
            public ComputeBuffer List;
            public readonly List<ComputeBuffer> Patches = new List<ComputeBuffer>();
            public int Count;
            // The levels of detail any of the plants can be drawn at from about there, as bits.
            public int Levels;
            public Vector3 From;
            public PlantPlaces.Rule Rule;
            public readonly int[] Parts = new int[4];
            // Seen and shadow-casting plants for each level of detail; only for kinds that don't sample the wind.
            public readonly MaterialPropertyBlock[] Blocks = new MaterialPropertyBlock[8];
            public readonly ComputeBuffer[] Bound = new ComputeBuffer[8];
        }

        private static readonly ConditionalWeakTable<CameraComputeBuffers, Kind> Kinds = new ConditionalWeakTable<CameraComputeBuffers, Kind>();
        private static readonly List<ComputeBuffer> Now = new List<ComputeBuffer>();
        private static readonly List<int> Sizes = new List<int>();
        private static readonly List<VegetationPackageInstances> Holders = new List<VegetationPackageInstances>();
        private static readonly List<VegetationCell> Cells = new List<VegetationCell>();
        private static readonly List<int> Bands = new List<int>();
        private static readonly List<VegetationPackageInstances> Grown = new List<VegetationPackageInstances>();

        public static bool Load(UnityModManager.ModEntry entry)
        {
            drawKind = AccessTools.DeclaredMethod(typeof(VegetationSystemPro), "RenderVegetationItemLODIndirect") ?? throw new MissingMethodException("RenderVegetationItemLODIndirect");
            new Harmony("dvperformance.vegetation-draw").Patch(AccessTools.DeclaredMethod(typeof(VegetationSystemPro), "DrawCellsIndirectComputeShader", Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(VegetationDraw), nameof(Draw)));
            return true;
        }

        private static MethodBase drawKind;
        // Whether another mod (Dynamic Seasons) changes how a kind of plant is drawn: then the game's own method draws it.
        private static bool changed;
        private static float nextLook;

        private static bool Draw(VegetationSystemPro __instance)
        {
            var s = __instance;
            if (Time.unscaledTime >= nextLook)
            {
                // Such a mod comes and goes with its seasons.
                nextLook = Time.unscaledTime + 1f;
                var patches = Harmony.GetPatchInfo(drawKind);
                changed = patches != null && patches.Prefixes.Count + patches.Postfixes.Count + patches.Transpilers.Count + patches.Finalizers.Count > 0;
            }
            if (s.VegetationRenderSettings.EnableSinglePassInstancedVR)
                return true;
            var settings = s.VegetationSettings;
            var sun = s.SunDirectionalLight;
            var lit = sun != null;
            var shader = s.FrusumMatrixShader;
            var kernel = s.FrustumKernelHandle;
            var bounds = s.VegetationSystemBounds;

            for (var c = 0; c < s.VegetationStudioCameraList.Count; c++)
            {
                var camera = s.VegetationStudioCameraList[c];
                if (!camera.Enabled || camera.RenderBillboardsOnly)
                    continue;
                s.SetFrustumCullingPlanes(camera.SelectedCamera);
                shader.SetVector(s._floatingOriginOffsetID, s.FloatingOriginOffset);
                shader.SetBool(s._useLodsID, true);
                shader.SetBool(s._noFrustumCullingID, camera.CameraCullingMode == CameraCullingMode.Complete360);
                shader.SetVector(s._lightDirection, lit ? sun.transform.forward : Vector3.zero);
                shader.SetVector(s._planeOrigin, new Vector3(0f, bounds.center.y - bounds.extents.y, 0f));
                var bias = QualitySettings.lodBias * settings.LODDistanceFactor;
                shader.SetFloat(s._lodBias, bias);
                var drawTo = camera.RenderDirectToCamera ? camera.SelectedCamera : null;
                var eyes = camera.SelectedCamera.transform.position;
                // As the plants' positions are kept.
                var here = eyes - s.FloatingOriginOffset;

                Cells.Clear();
                Bands.Clear();
                var visible = camera.JobCullingGroup.VisibleCellIndexList;
                for (int i = 0, n = visible.Length; i < n; i++)
                {
                    var index = visible[i];
                    Cells.Add(camera.PotentialVisibleVegetationCellList[index]);
                    Bands.Add(camera.GetBoundingSphereInfo(index).CurrentDistanceBand);
                }

                for (var p = 0; p < s.VegetationPackageProList.Count; p++)
                {
                    Grown.Clear();
                    foreach (var cell in Cells)
                        Grown.Add(cell.VegetationPackageInstancesList[p]);
                    var infos = s.VegetationPackageProList[p].VegetationInfoList;
                    var models = s.VegetationPackageProModelsList[p].VegetationItemModelList;
                    for (var k = 0; k < infos.Count; k++)
                    {
                        var info = infos[k];
                        if (info.VegetationRenderMode != VegetationRenderMode.InstancedIndirect)
                            continue;
                        var model = models[k];
                        var count = Gather(k, model.DistanceBand);
                        if (count == 0)
                            continue;
                        var buffers = model.CameraComputeBufferList[c];
                        if (count > buffers.MergeBuffer.count)
                            buffers.UpdateComputeBufferSize(count + 5000);
                        var kind = Kinds.GetOrCreateValue(buffers);
                        var others = kind.Count != count || !Same(kind.Patches);
                        if (others)
                        {
                            kind.List = null;
                            kind.Count = count;
                            kind.Patches.Clear();
                            kind.Patches.AddRange(Now);
                        }

                        var type = model.VegetationItemInfo.VegetationType;
                        var range = (type != VegetationType.Tree && type != VegetationType.LargeObjects ? settings.GetVegetationDistance() : settings.GetTreeDistance())
                            * (settings.DisableRenderDistanceFactor ? 1f : model.VegetationItemInfo.RenderDistanceFactor);
                        var shadows = info.DisableShadows ? ShadowCastingMode.Off : settings.GetShadowCastingMode(info.VegetationType);

                        var fade = model.VegetationItemInfo.EnableCrossFade ? s.VegetationRenderSettings.CrossFadeDistance : 0f;
                        var rule = PlantPlaces.Rule.Of(model, range, info.LODFactor, bias, fade);
                        if (others || !rule.Same(kind.Rule) || (here - kind.From).sqrMagnitude > Slack * Slack)
                        {
                            kind.Rule = rule;
                            kind.From = here;
                            kind.Levels = 0;
                            // A little further than the camera goes, for rounding.
                            foreach (var holder in Holders)
                                kind.Levels = PlantPlaces.Of(holder, k).Add(kind.Levels, rule, here, Slack + 0.1f);
                        }
                        if (kind.Levels == 0)
                            continue;
                        if (kind.List != buffers.MergeBuffer)
                            Merge(s, kind, buffers, model);

                        buffers.VisibleBufferLOD0.SetCounterValue(0u);
                        buffers.VisibleBufferLOD1.SetCounterValue(0u);
                        buffers.VisibleBufferLOD2.SetCounterValue(0u);
                        buffers.VisibleBufferLOD3.SetCounterValue(0u);
                        buffers.ShadowBufferLOD0.SetCounterValue(0u);
                        buffers.ShadowBufferLOD1.SetCounterValue(0u);
                        buffers.ShadowBufferLOD2.SetCounterValue(0u);
                        buffers.ShadowBufferLOD3.SetCounterValue(0u);
                        shader.SetBuffer(kernel, s._sourceBufferID, buffers.MergeBuffer);
                        shader.SetBuffer(kernel, s._visibleBufferLod0ID, buffers.VisibleBufferLOD0);
                        shader.SetBuffer(kernel, s._visibleBufferLod1ID, buffers.VisibleBufferLOD1);
                        shader.SetBuffer(kernel, s._visibleBufferLod2ID, buffers.VisibleBufferLOD2);
                        shader.SetBuffer(kernel, s._visibleBufferLod3ID, buffers.VisibleBufferLOD3);
                        shader.SetBuffer(kernel, s._shadowBufferLod0ID, buffers.ShadowBufferLOD0);
                        shader.SetBuffer(kernel, s._shadowBufferLod1ID, buffers.ShadowBufferLOD1);
                        shader.SetBuffer(kernel, s._shadowBufferLod2ID, buffers.ShadowBufferLOD2);
                        shader.SetBuffer(kernel, s._shadowBufferLod3ID, buffers.ShadowBufferLOD3);
                        shader.SetFloat(s._cullFarStartID, range);
                        shader.SetInt(s._instanceCountID, count);
                        shader.SetBool(s._shadowCullingID, lit && shadows == ShadowCastingMode.On && model.DistanceBand == 1);
                        shader.SetFloat(s._boundingSphereRadiusID, model.BoundingSphereRadius);
                        shader.SetFloat(s._lod1Distance, model.LOD1Distance);
                        shader.SetFloat(s._lod2Distance, model.LOD2Distance);
                        shader.SetFloat(s._lod3Distance, model.LOD3Distance);
                        shader.SetVector(s._boundsSize, model.VegetationItemInfo.Bounds.size);
                        shader.SetFloat(s._lodFactor, info.LODFactor);
                        shader.SetFloat(s._lodFadeDistance, fade);
                        shader.SetInt(s._lodCount, model.LODCount);
                        shader.Dispatch(kernel, (count + 31) / 32, 1, 1);

                        var size = range * 2f + model.BoundingSphereRadius;
                        var around = new Bounds(eyes, new Vector3(size, size, size));
                        var layer = settings.GetLayer(info.VegetationType);
                        for (var level = 0; level < rule.Levels; level++)
                        {
                            if ((kind.Levels & 1 << level) == 0)
                                continue;
                            Level(s, kind, model, around, level, c, drawTo, shadows, layer, false);
                            if (shadows == ShadowCastingMode.On)
                                Level(s, kind, model, around, level, c, drawTo, ShadowCastingMode.ShadowsOnly, layer, true);
                        }
                    }
                }
            }
            Cells.Clear();
            Grown.Clear();
            Now.Clear();
            Holders.Clear();
            return false;
        }

        // The patches in view holding this kind of plant, and how many plants they hold.
        private static int Gather(int k, int band)
        {
            Now.Clear();
            Sizes.Clear();
            Holders.Clear();
            var count = 0;
            for (var i = 0; i < Grown.Count; i++)
            {
                if (Bands[i] > band)
                    continue;
                var made = Grown[i].VegetationItemComputeBufferList[k];
                if (!made.Created)
                    continue;
                var size = Grown[i].VegetationItemMatrixList[k].Length;
                if (size == 0)
                    continue;
                Now.Add(made.ComputeBuffer);
                Holders.Add(Grown[i]);
                Sizes.Add(size);
                count += size;
            }
            return count;
        }

        // A patch grown again gets a new buffer, so the same buffers hold the same plants.
        private static bool Same(List<ComputeBuffer> patches)
        {
            if (patches.Count != Now.Count)
                return false;
            for (var i = 0; i < patches.Count; i++)
                if (!ReferenceEquals(patches[i], Now[i]))
                    return false;
            return true;
        }

        private static int[] buffer, size;

        private static void Merge(VegetationSystemPro s, Kind kind, CameraComputeBuffers buffers, VegetationItemModelInfo model)
        {
            if (buffer == null)
            {
                buffer = new int[Slots];
                size = new int[Slots];
                for (var i = 0; i < Slots; i++)
                {
                    buffer[i] = Shader.PropertyToID("MergeSourceBuffer" + i);
                    size[i] = Shader.PropertyToID("MergeSourceBufferCount" + i);
                }
            }
            kind.List = buffers.MergeBuffer;
            for (var level = 0; level < 4; level++)
                kind.Parts[level] = model.GetLODMesh(level).subMeshCount;

            var shader = s.MergeBufferShader;
            var kernel = s.MergeBufferKernelHandle;
            buffers.MergeBuffer.SetCounterValue(0u);
            shader.SetBuffer(kernel, s._mergeBufferID, buffers.MergeBuffer);
            for (var first = 0; first < Now.Count; first += Slots)
            {
                var most = 0;
                for (var i = 0; i < Slots; i++)
                {
                    var has = first + i < Now.Count;
                    var plants = has ? Sizes[first + i] : 0;
                    shader.SetBuffer(kernel, buffer[i], has ? Now[first + i] : s._dummyComputeBuffer);
                    shader.SetInt(size[i], plants);
                    most = Mathf.Max(most, plants);
                }
                shader.Dispatch(kernel, (most + 31) / 32, 1, 1);
            }
        }

        private static void Level(VegetationSystemPro s, Kind kind, VegetationItemModelInfo model, Bounds around, int level, int camera, Camera drawTo,
            ShadowCastingMode mode, int layer, bool shadows)
        {
            var plants = model.GetLODVisibleBuffer(level, camera, shadows);
            var counts = model.GetLODArgsBufferList(level, camera, shadows);
            var parts = kind.Parts[level];
            for (var i = 0; i < parts; i++)
                ComputeBuffer.CopyCount(plants, counts[i], 4);
            if (changed)
            {
                s.RenderVegetationItemLODIndirect(model, around, level, camera, drawTo, mode, layer, shadows);
                return;
            }

            MaterialPropertyBlock block;
            if (model.ShaderControler != null && model.ShaderControler.Settings.SampleWind)
            {
                block = model.GetLODMaterialPropertyBlock(level);
                block.Clear();
                var wind = model.WindSamplerMeshRendererList[camera];
                if (wind)
                    wind.GetPropertyBlock(block);
                block.SetBuffer(s._visibleShaderDataBufferID, plants);
                block.SetBuffer(s._indirectShaderDataBufferID, plants);
            }
            else
            {
                var at = level * 2 + (shadows ? 1 : 0);
                block = kind.Blocks[at] ?? (kind.Blocks[at] = new MaterialPropertyBlock());
                if (!ReferenceEquals(kind.Bound[at], plants))
                {
                    kind.Bound[at] = plants;
                    block.SetBuffer(s._visibleShaderDataBufferID, plants);
                    block.SetBuffer(s._indirectShaderDataBufferID, plants);
                }
            }
            var mesh = model.GetLODMesh(level);
            var materials = model.GetLODMaterials(level);
            for (var i = 0; i < parts && i < materials.Length; i++)
                Graphics.DrawMeshInstancedIndirect(mesh, i, materials[i], around, counts[i], 0, block, mode, true, layer, drawTo, LightProbeUsage.Off);
        }
    }
}
