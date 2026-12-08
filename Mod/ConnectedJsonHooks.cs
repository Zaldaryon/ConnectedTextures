using System;
using ConnectedTextures.Core.Math;
using ConnectedTextures.Core.Runtime;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace ConnectedTextures.Mod;

/// <summary>
/// Zero-allocation IJsonTesselatorHooks implementation that resolves connected textures per JSON face
/// and texture slot using source-rectangle UV remapping, composing cleanly with vanilla BleedingJsonTesselator.
/// </summary>
internal sealed class ConnectedJsonHooks : IJsonTesselatorHooks
{
    [ThreadStatic]
    private static ConnectedJsonHooks? threadInstance;

    private ConnectedTextureSnapshot snapshot = ConnectedTextureSnapshot.Empty;
    private IJsonTesselatorHooks? innerHooks;
    private readonly float[] normalScratch = new float[3];

    internal static ConnectedJsonHooks Acquire(ConnectedTextureSnapshot currentSnapshot, IJsonTesselatorHooks? existingHooks)
    {
        ConnectedJsonHooks? inst = threadInstance;
        if (inst == null)
        {
            inst = new ConnectedJsonHooks();
            threadInstance = inst;
        }
        inst.snapshot = currentSnapshot;
        inst.innerHooks = existingHooks;
        return inst;
    }

    internal void Release()
    {
        snapshot = ConnectedTextureSnapshot.Empty;
        innerHooks = null;
    }

    public bool TryGetCustomTexture(
        TCTCache vars,
        int localFace,
        int worldFace,
        float[] tfMatrix,
        MeshData sourceMesh,
        int faceIndex,
        int shapeRotationSteps,
        out CustomTextureResult result)
    {
        result = default;

        int resolvedWorldFace = worldFace;
        if (resolvedWorldFace < 0 || resolvedWorldFace >= 6)
        {
            resolvedWorldFace = InferWorldFaceFromNormal(sourceMesh, faceIndex);
            if (resolvedWorldFace < 0)
            {
                return innerHooks != null && innerHooks.TryGetCustomTexture(vars, localFace, worldFace, tfMatrix, sourceMesh, faceIndex, shapeRotationSteps, out result);
            }
        }

        BlockTextureAtlasManager atlasManager = VintagestoryInternals.TctGame(vars.tct).BlockAtlasManager;
        TextureAtlasPosition[] positions = atlasManager.TextureAtlasPositionsByTextureSubId;

        if (!TryIdentifySourceTexturePosition(vars.block, sourceMesh, faceIndex, positions, out int sourceSubId, out TextureAtlasPosition? srcPos))
        {
            return innerHooks != null && innerHooks.TryGetCustomTexture(vars, localFace, worldFace, tfMatrix, sourceMesh, faceIndex, shapeRotationSteps, out result);
        }

        int uvRot = FaceTangentTable.DeriveUvRotationSteps(resolvedWorldFace, shapeRotationSteps, tfMatrix);
        bool ctmHit = ConnectedTextureResolver.TryResolveFromExt(
            snapshot,
            vars.block,
            sourceSubId,
            resolvedWorldFace,
            VintagestoryInternals.TctChunkBlocksExt(vars.tct),
            vars.extIndex3d,
            vars.posX,
            vars.posY,
            vars.posZ,
            uvRot,
            out int resolvedSubId);

        if (!ctmHit)
        {
            return innerHooks != null && innerHooks.TryGetCustomTexture(vars, localFace, worldFace, tfMatrix, sourceMesh, faceIndex, shapeRotationSteps, out result);
        }

        // Compose cleanly with vanilla 1.22 Bleeding on top face when block can receive bleed
        int finalSubId = resolvedSubId;
        if (vars.block.CanReceiveBleed && resolvedWorldFace == BlockFacing.UP.Index)
        {
            BleedTextureResult bleed = BleedingTextureHelper.ComputeBleedForFace(vars, resolvedSubId, resolvedWorldFace, uvRot);
            if (bleed.HasBleed && BleedingTextureHelper.IsValidTextureSubId(positions, bleed.BlendedTextureSubId))
            {
                finalSubId = bleed.BlendedTextureSubId;
            }
        }

        if ((uint)finalSubId >= (uint)positions.Length || positions[finalSubId] == null)
        {
            return false;
        }

        TextureAtlasPosition dstPos = positions[finalSubId];

        // Normalize UVs relative to the SOURCE TextureAtlasPosition rectangle so partial-UV faces
        // (slabs, stairs, inset glass panes) preserve exact 1:1 texel density!
        result = new CustomTextureResult
        {
            TexturePosition = dstPos,
            AtlasNumber = dstPos.atlasNumber,
            OrigMinU = srcPos!.x1,
            OrigMaxU = srcPos.x2,
            OrigMinV = srcPos.y1,
            OrigMaxV = srcPos.y2
        };
        return true;
    }

    private int InferWorldFaceFromNormal(MeshData sourceMesh, int faceIndex)
    {
        if (sourceMesh.Flags == null) return -1;
        int flagIdx = faceIndex * sourceMesh.VerticesPerFace;
        if ((uint)flagIdx >= (uint)sourceMesh.FlagsCount) return -1;

        VertexFlags.UnpackNormal(sourceMesh.Flags[flagIdx], normalScratch);
        float nx = normalScratch[0];
        float ny = normalScratch[1];
        float nz = normalScratch[2];
        float ax = System.Math.Abs(nx);
        float ay = System.Math.Abs(ny);
        float az = System.Math.Abs(nz);

        if (ay >= ax && ay >= az) return ny >= 0f ? BlockFacing.UP.Index : BlockFacing.DOWN.Index;
        if (ax >= az) return nx >= 0f ? BlockFacing.EAST.Index : BlockFacing.WEST.Index;
        return nz >= 0f ? BlockFacing.SOUTH.Index : BlockFacing.NORTH.Index;
    }

    private static bool TryIdentifySourceTexturePosition(
        Block block,
        MeshData sourceMesh,
        int faceIndex,
        TextureAtlasPosition[] positions,
        out int sourceSubId,
        out TextureAtlasPosition? srcPos)
    {
        sourceSubId = -1;
        srcPos = null;

        if (block.Textures == null || block.Textures.Count == 0 || sourceMesh.Uv == null || sourceMesh.TextureIds == null || sourceMesh.TextureIndices == null)
        {
            return false;
        }

        int texIdxPos = faceIndex;
        if ((uint)texIdxPos >= (uint)sourceMesh.TextureIndices.Length)
        {
            return false;
        }

        int atlasTexId = sourceMesh.TextureIds[sourceMesh.TextureIndices[texIdxPos]];
        int uvStart = faceIndex * sourceMesh.VerticesPerFace * 2;
        if (uvStart + sourceMesh.VerticesPerFace * 2 > sourceMesh.Uv.Length)
        {
            return false;
        }

        // Compute quad UV centroid to uniquely identify which block.Textures slot owns this face
        float sumU = 0f;
        float sumV = 0f;
        int vpf = sourceMesh.VerticesPerFace;
        for (int i = 0; i < vpf; i++)
        {
            sumU += sourceMesh.Uv[uvStart + i * 2];
            sumV += sourceMesh.Uv[uvStart + i * 2 + 1];
        }
        float centerU = sumU / vpf;
        float centerV = sumV / vpf;

        foreach (var kv in block.Textures)
        {
            BakedCompositeTexture? baked = kv.Value?.Baked;
            if (baked == null) continue;

            if (MatchesSubId(baked.TextureSubId, atlasTexId, centerU, centerV, positions, out srcPos))
            {
                sourceSubId = baked.TextureSubId;
                return true;
            }

            if (baked.BakedVariants != null)
            {
                for (int i = 0; i < baked.BakedVariants.Length; i++)
                {
                    int vSubId = baked.BakedVariants[i].TextureSubId;
                    if (MatchesSubId(vSubId, atlasTexId, centerU, centerV, positions, out srcPos))
                    {
                        sourceSubId = vSubId;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool MatchesSubId(
        int subId,
        int atlasTexId,
        float u,
        float v,
        TextureAtlasPosition[] positions,
        out TextureAtlasPosition? pos)
    {
        pos = null;
        if ((uint)subId >= (uint)positions.Length) return false;
        TextureAtlasPosition? candidate = positions[subId];
        if (candidate == null || candidate.atlasTextureId != atlasTexId) return false;

        const float eps = 0.0001f;
        if (u >= candidate.x1 - eps && u <= candidate.x2 + eps && v >= candidate.y1 - eps && v <= candidate.y2 + eps)
        {
            pos = candidate;
            return true;
        }
        return false;
    }
}
