using ConnectedTextures.Core.Runtime;
using Vintagestory.API.Client;
using Vintagestory.API.Client.Tesselation;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace ConnectedTextures.Mod.HarmonyPatches;

internal static class CubeTesselatorPatch
{
    internal static bool CubePrefix(TCTCache vars, float ___blockHeight)
    {
        ConnectedTexturesModSystem? mod = ConnectedTexturesModSystem.ActiveInstance;
        if (mod == null) return true;

        ConnectedTextureSnapshot snapshot = mod.CurrentSnapshot;
        int blockId = vars.blockId;
        CompiledBlockEntry?[] entries = snapshot.EntriesByBlockId;
        if ((uint)blockId >= (uint)entries.Length || entries[blockId] == null)
        {
            return true;
        }

        TesselateCubeWithCtm(vars, snapshot, ___blockHeight, withBleeding: false);
        return false;
    }

    internal static bool BleedingCubePrefix(TCTCache vars, float ___blockHeight)
    {
        ConnectedTexturesModSystem? mod = ConnectedTexturesModSystem.ActiveInstance;
        if (mod == null) return true;

        ConnectedTextureSnapshot snapshot = mod.CurrentSnapshot;
        int blockId = vars.blockId;
        CompiledBlockEntry?[] entries = snapshot.EntriesByBlockId;
        if ((uint)blockId >= (uint)entries.Length || entries[blockId] == null)
        {
            return true;
        }

        TesselateCubeWithCtm(vars, snapshot, ___blockHeight, withBleeding: true);
        return false;
    }

    private static void TesselateCubeWithCtm(TCTCache vars, ConnectedTextureSnapshot snapshot, float blockHeight, bool withBleeding)
    {
        ClientMain game = VintagestoryInternals.TctGame(vars.tct);
        TextureAtlasPosition[] positions = withBleeding
            ? game.BlockAtlasManager.TextureAtlasPositionsByTextureSubId
            : vars.textureAtlasPositionsByTextureSubId;
        int[] fastSubIdsByFace = vars.fastBlockTextureSubidsByFace;
        bool hasAlternates = vars.block.HasAlternates;
        bool hasTiles = vars.block.HasTiles;
        int colorMapValue = vars.ColorMapData.Value;
        int drawFaceFlags = vars.drawFaceFlags;
        int extIndex3d = vars.extIndex3d;
        int vertexFlags = vars.VertexFlags;
        FastVec3f[][] blockFaceVertices = vars.blockFaceVertices;
        BakedCompositeTexture[][]? variants = (hasAlternates || hasTiles) ? vars.block.FastTextureVariants : null;
        int hash = (hasAlternates || hasTiles) ? GameMath.MurmurHash3(vars.posX, vars.posY, vars.posZ) : 0;
        MeshData[] poolForPass = vars.tct.GetPoolForPass(vars.RenderPass, 1);
        int[] moveIndex = TileSideEnum.MoveIndex;
        Block[] extBlocks = VintagestoryInternals.TctChunkBlocksExt(vars.tct);

        for (int face = 0; face < moveIndex.Length; face++)
        {
            if ((drawFaceFlags & (1 << face)) == 0)
            {
                continue;
            }

            VintagestoryInternals.CalcBlockFaceLight(vars, face, extIndex3d + moveIndex[face]);

            int baseSubId = ResolveVanillaFaceSubId(vars, face, fastSubIdsByFace, variants, hasTiles, hasAlternates, hash);
            if (ConnectedTextureResolver.TryResolveFromExt(
                    snapshot, vars.block, baseSubId, face, extBlocks, extIndex3d,
                    vars.posX, vars.posY, vars.posZ, 0, out int ctmSubId)
                && (uint)ctmSubId < (uint)positions.Length && positions[ctmSubId] != null)
            {
                baseSubId = ctmSubId;
            }

            int finalSubId = baseSubId;
            if (withBleeding && vars.block.CanReceiveBleed)
            {
                BleedTextureResult bleed = BleedingTextureHelper.ComputeBleedForFace(vars, baseSubId, face, -1);
                if (bleed.HasBleed && BleedingTextureHelper.IsValidTextureSubId(positions, bleed.BlendedTextureSubId))
                {
                    finalSubId = bleed.BlendedTextureSubId;
                }
            }

            if ((uint)finalSubId >= (uint)positions.Length || positions[finalSubId] == null)
            {
                if (positions.Length == 0 || positions[0] == null) continue;
                finalSubId = 0;
            }

            TextureAtlasPosition texPos = positions[finalSubId];
            if ((uint)texPos.atlasNumber >= (uint)poolForPass.Length)
            {
                throw new RetryTesselationException("ConnectedTextures tile atlas not yet registered in chunk pool");
            }

            CubeTesselator.DrawBlockFace(
                vars,
                face,
                blockFaceVertices[face],
                texPos,
                vertexFlags | BlockFacing.ALLFACES[face].NormalPackedFlags,
                colorMapValue,
                poolForPass,
                blockHeight);
        }
    }

    private static int ResolveVanillaFaceSubId(
        TCTCache vars,
        int face,
        int[] fastSubIdsByFace,
        BakedCompositeTexture[][]? variants,
        bool hasTiles,
        bool hasAlternates,
        int hash)
    {
        if (variants != null && face < variants.Length)
        {
            BakedCompositeTexture[]? faceVariants = variants[face];
            if (faceVariants != null)
            {
                if (hasTiles)
                {
                    int sel = BakedCompositeTexture.GetTiledTexturesSelector(faceVariants, face, vars.posX, vars.posY, vars.posZ);
                    return faceVariants[GameMath.Mod(sel, faceVariants.Length)].TextureSubId;
                }
                if (hasAlternates)
                {
                    return faceVariants[GameMath.Mod(hash, faceVariants.Length)].TextureSubId;
                }
            }
        }
        return fastSubIdsByFace[face];
    }
}
