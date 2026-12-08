using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;

namespace ConnectedTextures.Mod.HarmonyPatches;

/// <summary>
/// Central registry of explicit-parameter-type Harmony patch targets for ConnectedTextures.
/// </summary>
internal static class HarmonyPatchRegistry
{
    internal static IReadOnlyList<(string Name, MethodInfo? Method)> GetAllTargetMethods()
    {
        return new (string, MethodInfo?)[]
        {
            ("TextureAtlasManager.PopulateTextureAtlassesFromTextures",
                AccessTools.Method(typeof(TextureAtlasManager), nameof(TextureAtlasManager.PopulateTextureAtlassesFromTextures), Type.EmptyTypes)),

            ("CubeTesselator.Tesselate",
                AccessTools.Method(typeof(CubeTesselator), nameof(CubeTesselator.Tesselate), new[] { typeof(TCTCache) })),

            ("BleedingCubeTesselator.Tesselate",
                AccessTools.Method(typeof(BleedingCubeTesselator), nameof(BleedingCubeTesselator.Tesselate), new[] { typeof(TCTCache) })),

            ("JsonTesselator.AddJsonModelDataToMesh",
                AccessTools.Method(typeof(JsonTesselator), nameof(JsonTesselator.AddJsonModelDataToMesh), new[]
                {
                    typeof(MeshData),
                    typeof(int),
                    typeof(TCTCache),
                    typeof(IMeshPoolSupplier),
                    typeof(float[]),
                    typeof(IJsonTesselatorHooks),
                    typeof(int)
                })),

            ("BlockAccessorBase.MarkAdjacentNeighboursDirty",
                AccessTools.Method(typeof(BlockAccessorBase), "MarkAdjacentNeighboursDirty", new[]
                {
                    typeof(int), typeof(int), typeof(int),
                    typeof(int), typeof(int), typeof(int),
                    typeof(BlockPos)
                })),

            ("BlockAccessorReadLockfree.RedrawNeighbouringChunk",
                AccessTools.Method(typeof(BlockAccessorReadLockfree), nameof(BlockAccessorReadLockfree.RedrawNeighbouringChunk), new[]
                {
                    typeof(BlockPos), typeof(BlockFacing)
                })),

            ("BlockAccessorBulkMinimalUpdate.FastCommit",
                AccessTools.Method(typeof(BlockAccessorBulkMinimalUpdate), nameof(BlockAccessorBulkMinimalUpdate.FastCommit), Type.EmptyTypes)),

            ("ClientWorldMap.SetChunksAroundDirty",
                AccessTools.Method(typeof(ClientWorldMap), nameof(ClientWorldMap.SetChunksAroundDirty), new[]
                {
                    typeof(int), typeof(int), typeof(int)
                }))
        };
    }

    internal static void PatchAll(Harmony harmony, ILogger logger)
    {
        PatchMethod(harmony, logger,
            "TextureAtlasManager.PopulateTextureAtlassesFromTextures",
            AccessTools.Method(typeof(TextureAtlasManager), nameof(TextureAtlasManager.PopulateTextureAtlassesFromTextures), Type.EmptyTypes),
            postfix: new HarmonyMethod(typeof(AtlasPopulationPatch), nameof(AtlasPopulationPatch.Postfix)));

        PatchMethod(harmony, logger,
            "CubeTesselator.Tesselate",
            AccessTools.Method(typeof(CubeTesselator), nameof(CubeTesselator.Tesselate), new[] { typeof(TCTCache) }),
            prefix: new HarmonyMethod(typeof(CubeTesselatorPatch), nameof(CubeTesselatorPatch.CubePrefix)));

        PatchMethod(harmony, logger,
            "BleedingCubeTesselator.Tesselate",
            AccessTools.Method(typeof(BleedingCubeTesselator), nameof(BleedingCubeTesselator.Tesselate), new[] { typeof(TCTCache) }),
            prefix: new HarmonyMethod(typeof(CubeTesselatorPatch), nameof(CubeTesselatorPatch.BleedingCubePrefix)));

        PatchMethod(harmony, logger,
            "JsonTesselator.AddJsonModelDataToMesh",
            AccessTools.Method(typeof(JsonTesselator), nameof(JsonTesselator.AddJsonModelDataToMesh), new[]
            {
                typeof(MeshData), typeof(int), typeof(TCTCache), typeof(IMeshPoolSupplier),
                typeof(float[]), typeof(IJsonTesselatorHooks), typeof(int)
            }),
            prefix: new HarmonyMethod(typeof(JsonTesselatorPatch), nameof(JsonTesselatorPatch.Prefix)),
            finalizer: new HarmonyMethod(typeof(JsonTesselatorPatch), nameof(JsonTesselatorPatch.Finalizer)));

        PatchMethod(harmony, logger,
            "BlockAccessorBase.MarkAdjacentNeighboursDirty",
            AccessTools.Method(typeof(BlockAccessorBase), "MarkAdjacentNeighboursDirty", new[]
            {
                typeof(int), typeof(int), typeof(int),
                typeof(int), typeof(int), typeof(int),
                typeof(BlockPos)
            }),
            postfix: new HarmonyMethod(typeof(DiagonalChunkDirtyPatch), nameof(DiagonalChunkDirtyPatch.MarkAdjacentNeighboursDirtyPostfix)));

        PatchMethod(harmony, logger,
            "BlockAccessorReadLockfree.RedrawNeighbouringChunk",
            AccessTools.Method(typeof(BlockAccessorReadLockfree), nameof(BlockAccessorReadLockfree.RedrawNeighbouringChunk), new[]
            {
                typeof(BlockPos), typeof(BlockFacing)
            }),
            postfix: new HarmonyMethod(typeof(DiagonalChunkDirtyPatch), nameof(DiagonalChunkDirtyPatch.RedrawNeighbouringChunkPostfix)));

        PatchMethod(harmony, logger,
            "BlockAccessorBulkMinimalUpdate.FastCommit",
            AccessTools.Method(typeof(BlockAccessorBulkMinimalUpdate), nameof(BlockAccessorBulkMinimalUpdate.FastCommit), Type.EmptyTypes),
            prefix: new HarmonyMethod(typeof(DiagonalChunkDirtyPatch), nameof(DiagonalChunkDirtyPatch.FastCommitPrefix)),
            finalizer: new HarmonyMethod(typeof(DiagonalChunkDirtyPatch), nameof(DiagonalChunkDirtyPatch.FastCommitFinalizer)));

        PatchMethod(harmony, logger,
            "ClientWorldMap.SetChunksAroundDirty",
            AccessTools.Method(typeof(ClientWorldMap), nameof(ClientWorldMap.SetChunksAroundDirty), new[]
            {
                typeof(int), typeof(int), typeof(int)
            }),
            postfix: new HarmonyMethod(typeof(DiagonalChunkDirtyPatch), nameof(DiagonalChunkDirtyPatch.SetChunksAroundDirtyPostfix)));
    }

    private static void PatchMethod(
        Harmony harmony,
        ILogger logger,
        string name,
        MethodInfo? target,
        HarmonyMethod? prefix = null,
        HarmonyMethod? postfix = null,
        HarmonyMethod? finalizer = null)
    {
        if (target == null)
        {
            logger.Warning("[ConnectedTextures] Harmony target '{0}' not found; skipping patch.", name);
            return;
        }

        try
        {
            harmony.Patch(target, prefix: prefix, postfix: postfix, finalizer: finalizer);
        }
        catch (Exception ex)
        {
            logger.Error("[ConnectedTextures] Failed to patch '{0}': {1}", name, ex.Message);
        }
    }
}
