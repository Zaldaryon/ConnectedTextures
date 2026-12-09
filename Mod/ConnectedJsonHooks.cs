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
    private int currentLodLevel = 1;
    private bool prevFaceRedirectedAtlas;
    private TCTCache? savedDrawFaceVars;
    private int savedDrawFaceFlags;
    private FaceExtraConnection[]? faceExtraConnections;
    private int faceExtraConnectionCount;
    private readonly float[] normalScratch = new float[3];
    private readonly TextureAtlasPosition identityAtlasPos = new() { x1 = 0f, x2 = 1f, y1 = 0f, y2 = 1f };

    internal static ConnectedJsonHooks Acquire(ConnectedTextureSnapshot currentSnapshot, IJsonTesselatorHooks? existingHooks, int lodLevel)
    {
        ConnectedJsonHooks? inst = threadInstance;
        if (inst == null)
        {
            inst = new ConnectedJsonHooks();
            threadInstance = inst;
        }
        inst.snapshot = currentSnapshot;
        inst.innerHooks = existingHooks;
        inst.currentLodLevel = lodLevel;
        inst.prevFaceRedirectedAtlas = false;
        inst.savedDrawFaceVars = null;
        inst.faceExtraConnections = null;
        inst.faceExtraConnectionCount = 0;
        return inst;
    }

    internal void SetFaceExtraConnections(FaceExtraConnection[]? connections, int count)
    {
        faceExtraConnections = connections;
        faceExtraConnectionCount = count;
    }

    internal void ApplyDrawFaceCull(TCTCache vars, int cullMask)
    {
        savedDrawFaceVars = vars;
        savedDrawFaceFlags = vars.drawFaceFlags;
        vars.drawFaceFlags &= ~cullMask;
    }

    internal void Release()
    {
        if (savedDrawFaceVars != null)
        {
            savedDrawFaceVars.drawFaceFlags = savedDrawFaceFlags;
            savedDrawFaceVars = null;
        }
        snapshot = ConnectedTextureSnapshot.Empty;
        innerHooks = null;
        prevFaceRedirectedAtlas = false;
        faceExtraConnections = null;
        faceExtraConnectionCount = 0;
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

        BlockTextureAtlasManager atlasManager = VintagestoryInternals.TctGame(vars.tct).BlockAtlasManager;
        TextureAtlasPosition[] positions = atlasManager.TextureAtlasPositionsByTextureSubId;

        int resolvedWorldFace = worldFace;
        if (resolvedWorldFace < 0 || resolvedWorldFace >= 6)
        {
            resolvedWorldFace = InferWorldFaceFromNormal(sourceMesh, faceIndex, tfMatrix);
            if (resolvedWorldFace < 0)
            {
                return FallbackToInnerOrRestoreAtlas(vars, localFace, worldFace, tfMatrix, sourceMesh, faceIndex, shapeRotationSteps, atlasManager, null, out result);
            }
        }

        if (!TryIdentifySourceTexturePosition(vars.block, sourceMesh, faceIndex, positions, out int sourceSubId, out TextureAtlasPosition? srcPos))
        {
            return FallbackToInnerOrRestoreAtlas(vars, localFace, worldFace, tfMatrix, sourceMesh, faceIndex, shapeRotationSteps, atlasManager, null, out result);
        }

        // Derive exact UV orientation from actual quad vertices + UVs (handles ShapeTesselator UP flip,
        // per-face rotation, element rotation, BakedAlternates, and tfMatrix).
        if (!FaceTangentTable.TryMatchUvRotationFromQuad(
                resolvedWorldFace,
                sourceMesh.xyz,
                sourceMesh.Uv,
                faceIndex,
                sourceMesh.VerticesPerFace,
                tfMatrix,
                out int uvRot))
        {
            uvRot = FaceTangentTable.DeriveUvRotationSteps(resolvedWorldFace, shapeRotationSteps, tfMatrix);
        }

        FaceExtraConnection extraConn = (faceExtraConnections != null && (uint)faceIndex < (uint)faceExtraConnectionCount)
            ? faceExtraConnections[faceIndex]
            : default;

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
            out int resolvedSubId,
            extraConn);

        if (!ctmHit)
        {
            return FallbackToInnerOrRestoreAtlas(vars, localFace, worldFace, tfMatrix, sourceMesh, faceIndex, shapeRotationSteps, atlasManager, srcPos, out result);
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
            return FallbackToInnerOrRestoreAtlas(vars, localFace, worldFace, tfMatrix, sourceMesh, faceIndex, shapeRotationSteps, atlasManager, srcPos, out result);
        }

        TextureAtlasPosition dstPos = positions[finalSubId];

        // Trigger chunk pool resize via RetryTesselationException if CTM tile lives in a newly created overflow atlas
        EnumChunkRenderPass facePass = ResolveFaceRenderPass(vars, sourceMesh, faceIndex);
        MeshData[] poolForPass = vars.tct.GetPoolForPass(facePass, currentLodLevel);
        if (poolForPass == null || (uint)dstPos.atlasNumber >= (uint)poolForPass.Length)
        {
            throw new RetryTesselationException("ConnectedTextures JSON tile atlas not yet registered in chunk pool");
        }

        prevFaceRedirectedAtlas = dstPos.atlasNumber != srcPos!.atlasNumber;

        // Normalize UVs relative to the SOURCE TextureAtlasPosition rectangle so partial-UV faces
        // (slabs, stairs, inset glass panes) preserve exact 1:1 texel density!
        result = new CustomTextureResult
        {
            TexturePosition = dstPos,
            AtlasNumber = dstPos.atlasNumber,
            OrigMinU = srcPos.x1,
            OrigMaxU = srcPos.x2,
            OrigMinV = srcPos.y1,
            OrigMaxV = srcPos.y2
        };
        return true;
    }

    private bool FallbackToInnerOrRestoreAtlas(
        TCTCache vars,
        int localFace,
        int worldFace,
        float[] tfMatrix,
        MeshData sourceMesh,
        int faceIndex,
        int shapeRotationSteps,
        BlockTextureAtlasManager atlasManager,
        TextureAtlasPosition? knownSrcPos,
        out CustomTextureResult result)
    {
        result = default;
        if (innerHooks != null && innerHooks.TryGetCustomTexture(vars, localFace, worldFace, tfMatrix, sourceMesh, faceIndex, shapeRotationSteps, out result))
        {
            int srcAtlas = knownSrcPos != null ? knownSrcPos.atlasNumber : FindSourceAtlasNumber(atlasManager, sourceMesh, faceIndex);
            prevFaceRedirectedAtlas = srcAtlas >= 0 && result.AtlasNumber != srcAtlas;
            return true;
        }

        // Workaround for VS 1.22.7 JsonTesselator.AddJsonModelDataToMesh pool-switch guard:
        // If the preceding face redirected meshData to another atlas page, returning false leaves
        // meshData bound to the overflow atlas when the source atlasTextureId did not change.
        // Emit an exact identity UV passthrough targeting the source atlas so JsonTesselator restores poolForPass[srcAtlas].
        if (prevFaceRedirectedAtlas)
        {
            int srcAtlas = knownSrcPos != null ? knownSrcPos.atlasNumber : FindSourceAtlasNumber(atlasManager, sourceMesh, faceIndex);
            if (srcAtlas >= 0)
            {
                identityAtlasPos.atlasNumber = (byte)srcAtlas;
                result = new CustomTextureResult
                {
                    TexturePosition = identityAtlasPos,
                    AtlasNumber = srcAtlas,
                    OrigMinU = 0f,
                    OrigMaxU = 1f,
                    OrigMinV = 0f,
                    OrigMaxV = 1f
                };
                prevFaceRedirectedAtlas = false;
                return true;
            }
        }

        return false;
    }

    private static EnumChunkRenderPass ResolveFaceRenderPass(TCTCache vars, MeshData sourceMesh, int faceIndex)
    {
        if (sourceMesh.RenderPassesAndExtraBits != null && (uint)faceIndex < (uint)sourceMesh.RenderPassesAndExtraBits.Length)
        {
            short raw = sourceMesh.RenderPassesAndExtraBits[faceIndex];
            int passVal = raw & 0xFF;
            if (raw >= 0 && passVal < 8)
            {
                return (EnumChunkRenderPass)passVal;
            }
        }
        return vars.RenderPass;
    }

    private static int FindSourceAtlasNumber(BlockTextureAtlasManager atlasManager, MeshData sourceMesh, int faceIndex)
    {
        if (sourceMesh.TextureIndices == null || sourceMesh.TextureIds == null || (uint)faceIndex >= (uint)sourceMesh.TextureIndices.Length)
        {
            return -1;
        }
        int texIdx = sourceMesh.TextureIndices[faceIndex];
        if ((uint)texIdx >= (uint)sourceMesh.TextureIds.Length)
        {
            return -1;
        }
        int atlasTexId = sourceMesh.TextureIds[texIdx];
        var atlasTextures = atlasManager.AtlasTextures;
        if (atlasTextures == null) return -1;
        for (int i = 0; i < atlasTextures.Count; i++)
        {
            if (atlasTextures[i] != null && atlasTextures[i].TextureId == atlasTexId)
            {
                return i;
            }
        }
        return -1;
    }

    private int InferWorldFaceFromNormal(MeshData sourceMesh, int faceIndex, float[]? tfMatrix)
    {
        if (sourceMesh.Flags == null) return -1;
        int flagIdx = faceIndex * sourceMesh.VerticesPerFace;
        if ((uint)flagIdx >= (uint)sourceMesh.FlagsCount) return -1;

        VertexFlags.UnpackNormal(sourceMesh.Flags[flagIdx], normalScratch);
        float nx = normalScratch[0];
        float ny = normalScratch[1];
        float nz = normalScratch[2];

        if (tfMatrix != null && tfMatrix.Length >= 11)
        {
            float tnx = tfMatrix[0] * nx + tfMatrix[4] * ny + tfMatrix[8] * nz;
            float tny = tfMatrix[1] * nx + tfMatrix[5] * ny + tfMatrix[9] * nz;
            float tnz = tfMatrix[2] * nx + tfMatrix[6] * ny + tfMatrix[10] * nz;
            nx = tnx;
            ny = tny;
            nz = tnz;
        }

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

        int texIdIndex = sourceMesh.TextureIndices[texIdxPos];
        if ((uint)texIdIndex >= (uint)sourceMesh.TextureIds.Length)
        {
            return false;
        }

        int atlasTexId = sourceMesh.TextureIds[texIdIndex];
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

            if (baked.BakedTiles != null)
            {
                for (int i = 0; i < baked.BakedTiles.Length; i++)
                {
                    int tSubId = baked.BakedTiles[i].TextureSubId;
                    if (MatchesSubId(tSubId, atlasTexId, centerU, centerV, positions, out srcPos))
                    {
                        sourceSubId = tSubId;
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
