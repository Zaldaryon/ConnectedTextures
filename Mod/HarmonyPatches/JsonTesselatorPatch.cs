using System;
using ConnectedTextures.Core.Runtime;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;

namespace ConnectedTextures.Mod.HarmonyPatches;

internal static class JsonTesselatorPatch
{
    internal static void Prefix(
        ref MeshData sourceMesh,
        int lodlevel,
        TCTCache vars,
        float[]? tfMatrix,
        ref IJsonTesselatorHooks? hooks,
        out ConnectedJsonHooks? __state)
    {
        __state = null;
        ConnectedTexturesModSystem? mod = ConnectedTexturesModSystem.ActiveInstance;
        if (mod == null || vars == null || vars.IsDecorOnJson)
        {
            return;
        }

        ConnectedTextureSnapshot snapshot = mod.CurrentSnapshot;
        int blockId = vars.blockId;
        CompiledBlockEntry?[] entries = snapshot.EntriesByBlockId;
        if ((uint)blockId >= (uint)entries.Length || entries[blockId] == null)
        {
            return;
        }

        CompiledBlockEntry entry = entries[blockId]!;
        ConnectedJsonHooks activeHook = ConnectedJsonHooks.Acquire(snapshot, hooks, lodlevel);

        if (vars.block != null)
        {
            Vintagestory.API.Common.Block[]? chunkBlocksExt = VintagestoryInternals.TctChunkBlocksExt(vars.tct);
            Span<FaceClipSpec> clips = stackalloc FaceClipSpec[6];
            int clipMask = 0;

            if (vars.block.FaceCullMode == Vintagestory.API.Client.EnumFaceCullMode.MergeMaterial)
            {
                int cullMask = ConnectedTextureResolver.ComputeInternalMergeCullAndClips(
                    entry,
                    vars.block,
                    chunkBlocksExt,
                    vars.extIndex3d,
                    vars.drawFaceFlags,
                    snapshot.FaceFootprints,
                    clips,
                    out clipMask);

                if (cullMask != 0)
                {
                    activeHook.ApplyDrawFaceCull(vars, cullMask);
                }
            }

            Span<FaceSplitSpec> splits = stackalloc FaceSplitSpec[6];
            int splitMask = ConnectedTextureResolver.ComputeCapHalfEdgeSplits(
                entry,
                vars.block,
                chunkBlocksExt,
                vars.extIndex3d,
                vars.drawFaceFlags,
                snapshot.FaceFootprints,
                splits);

            if ((clipMask != 0 || splitMask != 0) && tfMatrix == null && sourceMesh != null)
            {
                sourceMesh = QuadClipper.ApplyClipsAndSplitsToScratchMesh(
                    sourceMesh, clips, clipMask, splits, splitMask,
                    out FaceExtraConnection[]? extraConns, out int extraCount);
                if (extraCount > 0)
                {
                    activeHook.SetFaceExtraConnections(extraConns, extraCount);
                }
            }
        }

        hooks = activeHook;
        __state = activeHook;
    }

    internal static void Finalizer(ConnectedJsonHooks? __state)
    {
        __state?.Release();
    }
}
