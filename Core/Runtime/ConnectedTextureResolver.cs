using System.Runtime.CompilerServices;
using ConnectedTextures.Api;
using ConnectedTextures.Core.Math;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ConnectedTextures.Core.Runtime;

internal readonly struct FaceInspectionResult
{
    internal readonly CompiledFaceRule Rule;
    internal readonly byte Mask;
    internal readonly int TileIndex;
    internal readonly int ResolvedSubId;

    internal FaceInspectionResult(CompiledFaceRule rule, byte mask, int tileIndex, int resolvedSubId)
    {
        Rule = rule;
        Mask = mask;
        TileIndex = tileIndex;
        ResolvedSubId = resolvedSubId;
    }
}

/// <summary>
/// Zero-allocation runtime evaluator for all 14 connected texture modes.
/// </summary>
internal static class ConnectedTextureResolver
{
    [System.ThreadStatic]
    private static BlockPos? scratchPos;

    private static BlockPos GetScratchPos(int dim)
    {
        BlockPos? p = scratchPos;
        if (p == null)
        {
            p = new BlockPos(dim);
            scratchPos = p;
        }
        else
        {
            p.dimension = dim;
        }
        return p;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryResolveFromExt(
        ConnectedTextureSnapshot snapshot,
        Block block,
        int sourceTextureSubId,
        int worldFace,
        Block[] chunkBlocksExt,
        int extIndex3d,
        int posX,
        int posY,
        int posZ,
        int uvRotationSteps,
        out int resolvedSubId)
    {
        resolvedSubId = sourceTextureSubId;
        int blockId = block.BlockId;
        CompiledBlockEntry?[] entries = snapshot.EntriesByBlockId;
        if ((uint)blockId >= (uint)entries.Length)
        {
            return false;
        }

        CompiledBlockEntry? entry = entries[blockId];
        if (entry == null)
        {
            return false;
        }

        CompiledFaceRule? rule = FindMatchingRule(entry.Rules, sourceTextureSubId, worldFace);
        if (rule == null)
        {
            return false;
        }

        return EvaluateExt(rule, block, worldFace, chunkBlocksExt, extIndex3d, posX, posY, posZ, uvRotationSteps, out resolvedSubId, out _, out _);
    }

    internal static bool TryResolveFromAccessor(
        ConnectedTextureSnapshot snapshot,
        Block block,
        int sourceTextureSubId,
        int worldFace,
        IBlockAccessor accessor,
        BlockPos pos,
        int uvRotationSteps,
        out int resolvedSubId)
    {
        resolvedSubId = sourceTextureSubId;
        int blockId = block.BlockId;
        CompiledBlockEntry?[] entries = snapshot.EntriesByBlockId;
        if ((uint)blockId >= (uint)entries.Length)
        {
            return false;
        }

        CompiledBlockEntry? entry = entries[blockId];
        if (entry == null)
        {
            return false;
        }

        CompiledFaceRule? rule = FindMatchingRule(entry.Rules, sourceTextureSubId, worldFace);
        if (rule == null)
        {
            return false;
        }

        return EvaluateAccessor(rule, block, worldFace, accessor, pos.X, pos.Y, pos.Z, pos.dimension, uvRotationSteps, out resolvedSubId, out _, out _);
    }

    internal static bool TryInspectFromAccessor(
        ConnectedTextureSnapshot snapshot,
        Block block,
        int sourceTextureSubId,
        int worldFace,
        IBlockAccessor accessor,
        BlockPos pos,
        out FaceInspectionResult result,
        int uvRotationSteps = 0)
    {
        result = default;
        int blockId = block.BlockId;
        CompiledBlockEntry?[] entries = snapshot.EntriesByBlockId;
        if ((uint)blockId >= (uint)entries.Length)
        {
            return false;
        }

        CompiledBlockEntry? entry = entries[blockId];
        if (entry == null)
        {
            return false;
        }

        CompiledFaceRule? rule = FindMatchingRule(entry.Rules, sourceTextureSubId, worldFace);
        if (rule == null)
        {
            return false;
        }

        if (EvaluateAccessor(rule, block, worldFace, accessor, pos.X, pos.Y, pos.Z, pos.dimension, uvRotationSteps, out int subId, out byte mask, out int tileIdx))
        {
            result = new FaceInspectionResult(rule, mask, tileIdx, subId);
            return true;
        }

        result = new FaceInspectionResult(rule, mask, -1, sourceTextureSubId);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static CompiledFaceRule? FindMatchingRule(CompiledFaceRule[] rules, int sourceTextureSubId, int worldFace)
    {
        byte faceFlag = (byte)(1 << worldFace);
        CompiledFaceRule? wildcardFallback = null;
        for (int i = 0; i < rules.Length; i++)
        {
            CompiledFaceRule r = rules[i];
            if ((r.FaceMask & faceFlag) == 0)
            {
                continue;
            }
            if (r.SourceTextureSubId == sourceTextureSubId)
            {
                return r;
            }
            if (r.SourceTextureSubId < 0 && wildcardFallback == null)
            {
                wildcardFallback = r;
            }
        }
        return wildcardFallback;
    }

    private static bool EvaluateExt(
        CompiledFaceRule rule,
        Block self,
        int worldFace,
        Block[] ext,
        int extIdx,
        int posX,
        int posY,
        int posZ,
        int uvRot,
        out int resolvedSubId,
        out byte maskOut,
        out int tileIndexOut)
    {
        resolvedSubId = 0;
        maskOut = 0;
        tileIndexOut = 0;
        int[] tiles = rule.TileSubIds;
        if (tiles.Length == 0) return false;

        switch (rule.Mode)
        {
            case ConnectedTextureMode.Fixed:
                resolvedSubId = tiles[0];
                return true;

            case ConnectedTextureMode.Random:
                tileIndexOut = SelectRandomTile(rule, posX, posY, posZ);
                resolvedSubId = tiles[tileIndexOut];
                return true;

            case ConnectedTextureMode.Repeat:
                tileIndexOut = SelectRepeatTile(rule, worldFace, posX, posY, posZ);
                resolvedSubId = tiles[tileIndexOut];
                return true;

            case ConnectedTextureMode.Top:
            {
                int upIdx = extIdx + FaceTangentTable.ExtMoveY;
                if ((uint)upIdx >= (uint)ext.Length) return false;
                Block above = ext[upIdx];
                if (above != null && MatchesPredicate(rule, self, above, BlockFacing.UP))
                {
                    maskOut = MaskLookupTables.BitN;
                    tileIndexOut = 0;
                    resolvedSubId = tiles[0];
                    return true;
                }
                return false;
            }

            case ConnectedTextureMode.Horizontal:
            {
                int[] offs = FaceTangentTable.GetNeighborExtOffsets(worldFace, uvRot);
                int front = FaceTangentTable.GetFrontExtOffset(worldFace);
                bool e = CheckNeighborExt(rule, self, worldFace, ext, extIdx, offs[1], front, false);
                bool w = CheckNeighborExt(rule, self, worldFace, ext, extIdx, offs[3], front, false);
                maskOut = (byte)((e ? MaskLookupTables.BitE : 0) | (w ? MaskLookupTables.BitW : 0));
                tileIndexOut = MaskLookupTables.MapLinear4(w, e);
                resolvedSubId = tiles[tileIndexOut];
                return true;
            }

            case ConnectedTextureMode.Vertical:
            {
                int[] offs = FaceTangentTable.GetNeighborExtOffsets(worldFace, uvRot);
                int front = FaceTangentTable.GetFrontExtOffset(worldFace);
                bool n = CheckNeighborExt(rule, self, worldFace, ext, extIdx, offs[0], front, false);
                bool s = CheckNeighborExt(rule, self, worldFace, ext, extIdx, offs[2], front, false);
                maskOut = (byte)((n ? MaskLookupTables.BitN : 0) | (s ? MaskLookupTables.BitS : 0));
                tileIndexOut = MaskLookupTables.MapLinear4(n, s);
                resolvedSubId = tiles[tileIndexOut];
                return true;
            }

            case ConnectedTextureMode.Pillar:
            {
                int axisRot = (uvRot + FaceTangentTable.GetPillarAxisUvRotation(worldFace, rule.PillarAxis)) & 3;
                int[] offs = FaceTangentTable.GetNeighborExtOffsets(worldFace, axisRot);
                int front = FaceTangentTable.GetFrontExtOffset(worldFace);
                bool n = CheckNeighborExt(rule, self, worldFace, ext, extIdx, offs[0], front, false);
                bool s = CheckNeighborExt(rule, self, worldFace, ext, extIdx, offs[2], front, false);
                maskOut = (byte)((n ? MaskLookupTables.BitN : 0) | (s ? MaskLookupTables.BitS : 0));
                tileIndexOut = MaskLookupTables.MapLinear4(n, s);
                resolvedSubId = tiles[tileIndexOut];
                return true;
            }

            case ConnectedTextureMode.Simple:
            case ConnectedTextureMode.HorizontalVertical:
            case ConnectedTextureMode.VerticalHorizontal:
            {
                int[] offs = FaceTangentTable.GetNeighborExtOffsets(worldFace, uvRot);
                int front = FaceTangentTable.GetFrontExtOffset(worldFace);
                int m4 = ComputeCardinalMaskExt(rule, self, worldFace, ext, extIdx, offs, front, false);
                maskOut = (byte)m4;
                tileIndexOut = rule.Mode switch
                {
                    ConnectedTextureMode.Simple => m4,
                    ConnectedTextureMode.HorizontalVertical => MaskLookupTables.MapHorizontalVertical7(m4),
                    _ => MaskLookupTables.MapVerticalHorizontal7(m4)
                };
                resolvedSubId = tiles[tileIndexOut];
                return true;
            }

            case ConnectedTextureMode.Border:
            case ConnectedTextureMode.Compact:
            case ConnectedTextureMode.Full:
            {
                int[] offs = FaceTangentTable.GetNeighborExtOffsets(worldFace, uvRot);
                int front = FaceTangentTable.GetFrontExtOffset(worldFace);
                if (rule.CollapsedTo16)
                {
                    int m4 = ComputeCardinalMaskExt(rule, self, worldFace, ext, extIdx, offs, front, false);
                    maskOut = (byte)m4;
                    tileIndexOut = m4;
                    resolvedSubId = tiles[tileIndexOut];
                    return true;
                }
                int m8 = ComputeFullMaskExt(rule, self, worldFace, ext, extIdx, offs, front, false);
                maskOut = (byte)m8;
                tileIndexOut = MaskLookupTables.Mask256ToTile47[m8];
                resolvedSubId = tiles[tileIndexOut];
                return true;
            }

            case ConnectedTextureMode.Overlay:
            {
                int[] offs = FaceTangentTable.GetNeighborExtOffsets(worldFace, uvRot);
                int front = FaceTangentTable.GetFrontExtOffset(worldFace);
                int srcMask = ComputeOverlaySourceMaskExt(rule, ext, extIdx, offs, front);
                maskOut = (byte)srcMask;
                byte dualIdx = MaskLookupTables.Mask256ToTile47[(~srcMask) & 0xFF];
                tileIndexOut = dualIdx == MaskLookupTables.FullInteriorTile47 ? 0 : (dualIdx == 0 ? MaskLookupTables.FullInteriorTile47 : dualIdx);
                resolvedSubId = tiles[tileIndexOut];
                return true;
            }

            default:
                return false;
        }
    }

    private static bool EvaluateAccessor(
        CompiledFaceRule rule,
        Block self,
        int worldFace,
        IBlockAccessor accessor,
        int posX,
        int posY,
        int posZ,
        int dim,
        int uvRot,
        out int resolvedSubId,
        out byte maskOut,
        out int tileIndexOut)
    {
        resolvedSubId = 0;
        maskOut = 0;
        tileIndexOut = 0;
        int[] tiles = rule.TileSubIds;
        if (tiles.Length == 0) return false;
        BlockPos tmp = GetScratchPos(dim);

        switch (rule.Mode)
        {
            case ConnectedTextureMode.Fixed:
                resolvedSubId = tiles[0];
                return true;

            case ConnectedTextureMode.Random:
                tileIndexOut = SelectRandomTile(rule, posX, posY, posZ);
                resolvedSubId = tiles[tileIndexOut];
                return true;

            case ConnectedTextureMode.Repeat:
                tileIndexOut = SelectRepeatTile(rule, worldFace, posX, posY, posZ);
                resolvedSubId = tiles[tileIndexOut];
                return true;

            case ConnectedTextureMode.Top:
            {
                tmp.Set(posX, posY + 1, posZ);
                Block above = accessor.GetBlock(tmp);
                if (above != null && MatchesPredicate(rule, self, above, BlockFacing.UP))
                {
                    maskOut = MaskLookupTables.BitN;
                    tileIndexOut = 0;
                    resolvedSubId = tiles[0];
                    return true;
                }
                return false;
            }

            case ConnectedTextureMode.Horizontal:
            {
                bool e = CheckNeighborAccessor(rule, self, worldFace, uvRot, 1, accessor, tmp, posX, posY, posZ, false);
                bool w = CheckNeighborAccessor(rule, self, worldFace, uvRot, 3, accessor, tmp, posX, posY, posZ, false);
                maskOut = (byte)((e ? MaskLookupTables.BitE : 0) | (w ? MaskLookupTables.BitW : 0));
                tileIndexOut = MaskLookupTables.MapLinear4(w, e);
                resolvedSubId = tiles[tileIndexOut];
                return true;
            }

            case ConnectedTextureMode.Vertical:
            {
                bool n = CheckNeighborAccessor(rule, self, worldFace, uvRot, 0, accessor, tmp, posX, posY, posZ, false);
                bool s = CheckNeighborAccessor(rule, self, worldFace, uvRot, 2, accessor, tmp, posX, posY, posZ, false);
                maskOut = (byte)((n ? MaskLookupTables.BitN : 0) | (s ? MaskLookupTables.BitS : 0));
                tileIndexOut = MaskLookupTables.MapLinear4(n, s);
                resolvedSubId = tiles[tileIndexOut];
                return true;
            }

            case ConnectedTextureMode.Pillar:
            {
                int axisRot = (uvRot + FaceTangentTable.GetPillarAxisUvRotation(worldFace, rule.PillarAxis)) & 3;
                bool n = CheckNeighborAccessor(rule, self, worldFace, axisRot, 0, accessor, tmp, posX, posY, posZ, false);
                bool s = CheckNeighborAccessor(rule, self, worldFace, axisRot, 2, accessor, tmp, posX, posY, posZ, false);
                maskOut = (byte)((n ? MaskLookupTables.BitN : 0) | (s ? MaskLookupTables.BitS : 0));
                tileIndexOut = MaskLookupTables.MapLinear4(n, s);
                resolvedSubId = tiles[tileIndexOut];
                return true;
            }

            case ConnectedTextureMode.Simple:
            case ConnectedTextureMode.HorizontalVertical:
            case ConnectedTextureMode.VerticalHorizontal:
            {
                int m4 = ComputeCardinalMaskAccessor(rule, self, worldFace, uvRot, accessor, tmp, posX, posY, posZ, false);
                maskOut = (byte)m4;
                tileIndexOut = rule.Mode switch
                {
                    ConnectedTextureMode.Simple => m4,
                    ConnectedTextureMode.HorizontalVertical => MaskLookupTables.MapHorizontalVertical7(m4),
                    _ => MaskLookupTables.MapVerticalHorizontal7(m4)
                };
                resolvedSubId = tiles[tileIndexOut];
                return true;
            }

            case ConnectedTextureMode.Border:
            case ConnectedTextureMode.Compact:
            case ConnectedTextureMode.Full:
            {
                if (rule.CollapsedTo16)
                {
                    int m4 = ComputeCardinalMaskAccessor(rule, self, worldFace, uvRot, accessor, tmp, posX, posY, posZ, false);
                    maskOut = (byte)m4;
                    tileIndexOut = m4;
                    resolvedSubId = tiles[tileIndexOut];
                    return true;
                }
                int m8 = ComputeFullMaskAccessor(rule, self, worldFace, uvRot, accessor, tmp, posX, posY, posZ, false);
                maskOut = (byte)m8;
                tileIndexOut = MaskLookupTables.Mask256ToTile47[m8];
                resolvedSubId = tiles[tileIndexOut];
                return true;
            }

            case ConnectedTextureMode.Overlay:
            {
                int srcMask = ComputeFullMaskAccessor(rule, self, worldFace, uvRot, accessor, tmp, posX, posY, posZ, true);
                maskOut = (byte)srcMask;
                byte dualIdx = MaskLookupTables.Mask256ToTile47[(~srcMask) & 0xFF];
                tileIndexOut = dualIdx == MaskLookupTables.FullInteriorTile47 ? 0 : (dualIdx == 0 ? MaskLookupTables.FullInteriorTile47 : dualIdx);
                resolvedSubId = tiles[tileIndexOut];
                return true;
            }

            default:
                return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ComputeCardinalMaskExt(CompiledFaceRule rule, Block self, int face, Block[] ext, int extIdx, int[] offs, int front, bool overlay)
    {
        int m = 0;
        if (CheckNeighborExt(rule, self, face, ext, extIdx, offs[0], front, overlay)) m |= MaskLookupTables.BitN;
        if (CheckNeighborExt(rule, self, face, ext, extIdx, offs[1], front, overlay)) m |= MaskLookupTables.BitE;
        if (CheckNeighborExt(rule, self, face, ext, extIdx, offs[2], front, overlay)) m |= MaskLookupTables.BitS;
        if (CheckNeighborExt(rule, self, face, ext, extIdx, offs[3], front, overlay)) m |= MaskLookupTables.BitW;
        return m;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ComputeFullMaskExt(CompiledFaceRule rule, Block self, int face, Block[] ext, int extIdx, int[] offs, int front, bool overlay)
    {
        int m = ComputeCardinalMaskExt(rule, self, face, ext, extIdx, offs, front, overlay);
        if ((m & (MaskLookupTables.BitN | MaskLookupTables.BitE)) == (MaskLookupTables.BitN | MaskLookupTables.BitE)
            && CheckNeighborExt(rule, self, face, ext, extIdx, offs[4], front, overlay)) m |= MaskLookupTables.BitNE;
        if ((m & (MaskLookupTables.BitS | MaskLookupTables.BitE)) == (MaskLookupTables.BitS | MaskLookupTables.BitE)
            && CheckNeighborExt(rule, self, face, ext, extIdx, offs[5], front, overlay)) m |= MaskLookupTables.BitSE;
        if ((m & (MaskLookupTables.BitS | MaskLookupTables.BitW)) == (MaskLookupTables.BitS | MaskLookupTables.BitW)
            && CheckNeighborExt(rule, self, face, ext, extIdx, offs[6], front, overlay)) m |= MaskLookupTables.BitSW;
        if ((m & (MaskLookupTables.BitN | MaskLookupTables.BitW)) == (MaskLookupTables.BitN | MaskLookupTables.BitW)
            && CheckNeighborExt(rule, self, face, ext, extIdx, offs[7], front, overlay)) m |= MaskLookupTables.BitNW;
        return m;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ComputeOverlaySourceMaskExt(CompiledFaceRule rule, Block[] ext, int extIdx, int[] offs, int front)
    {
        BlockIdBitset? srcBits = rule.OverlaySourceBitset;
        if (srcBits == null) return 0;

        int m = 0;
        for (int i = 0; i < 8; i++)
        {
            int nIdx = extIdx + offs[i];
            if ((uint)nIdx < (uint)ext.Length)
            {
                Block nBlock = ext[nIdx];
                if (nBlock != null && srcBits.Contains(nBlock.BlockId))
                {
                    if (!rule.InnerSeams || !FrontMatchesBitsetExt(srcBits, ext, nIdx + front))
                    {
                        m |= 1 << i;
                    }
                }
            }
        }
        return m;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool FrontMatchesBitsetExt(BlockIdBitset bits, Block[] ext, int frontIdx)
    {
        if ((uint)frontIdx >= (uint)ext.Length) return false;
        Block fb = ext[frontIdx];
        return fb != null && bits.Contains(fb.BlockId);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CheckNeighborExt(CompiledFaceRule rule, Block self, int face, Block[] ext, int extIdx, int offset, int frontOffset, bool overlay)
    {
        int nIdx = extIdx + offset;
        if ((uint)nIdx >= (uint)ext.Length) return false;
        Block neighbor = ext[nIdx];
        if (neighbor == null) return false;

        if (overlay)
        {
            BlockIdBitset? srcBits = rule.OverlaySourceBitset;
            if (srcBits == null || !srcBits.Contains(neighbor.BlockId)) return false;
            return !rule.InnerSeams || !FrontMatchesBitsetExt(srcBits, ext, nIdx + frontOffset);
        }

        BlockFacing facing = BlockFacing.ALLFACES[face];
        if (!MatchesPredicate(rule, self, neighbor, facing)) return false;

        if (rule.InnerSeams)
        {
            int fIdx = nIdx + frontOffset;
            if ((uint)fIdx < (uint)ext.Length)
            {
                Block frontBlock = ext[fIdx];
                if (frontBlock != null && MatchesPredicate(rule, self, frontBlock, facing))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static int ComputeCardinalMaskAccessor(CompiledFaceRule rule, Block self, int face, int uvRot, IBlockAccessor accessor, BlockPos tmp, int px, int py, int pz, bool overlay)
    {
        int m = 0;
        if (CheckNeighborAccessor(rule, self, face, uvRot, 0, accessor, tmp, px, py, pz, overlay)) m |= MaskLookupTables.BitN;
        if (CheckNeighborAccessor(rule, self, face, uvRot, 1, accessor, tmp, px, py, pz, overlay)) m |= MaskLookupTables.BitE;
        if (CheckNeighborAccessor(rule, self, face, uvRot, 2, accessor, tmp, px, py, pz, overlay)) m |= MaskLookupTables.BitS;
        if (CheckNeighborAccessor(rule, self, face, uvRot, 3, accessor, tmp, px, py, pz, overlay)) m |= MaskLookupTables.BitW;
        return m;
    }

    private static int ComputeFullMaskAccessor(CompiledFaceRule rule, Block self, int face, int uvRot, IBlockAccessor accessor, BlockPos tmp, int px, int py, int pz, bool overlay)
    {
        int m = ComputeCardinalMaskAccessor(rule, self, face, uvRot, accessor, tmp, px, py, pz, overlay);
        if (overlay)
        {
            if (CheckNeighborAccessor(rule, self, face, uvRot, 4, accessor, tmp, px, py, pz, true)) m |= MaskLookupTables.BitNE;
            if (CheckNeighborAccessor(rule, self, face, uvRot, 5, accessor, tmp, px, py, pz, true)) m |= MaskLookupTables.BitSE;
            if (CheckNeighborAccessor(rule, self, face, uvRot, 6, accessor, tmp, px, py, pz, true)) m |= MaskLookupTables.BitSW;
            if (CheckNeighborAccessor(rule, self, face, uvRot, 7, accessor, tmp, px, py, pz, true)) m |= MaskLookupTables.BitNW;
            return m;
        }

        if ((m & (MaskLookupTables.BitN | MaskLookupTables.BitE)) == (MaskLookupTables.BitN | MaskLookupTables.BitE)
            && CheckNeighborAccessor(rule, self, face, uvRot, 4, accessor, tmp, px, py, pz, false)) m |= MaskLookupTables.BitNE;
        if ((m & (MaskLookupTables.BitS | MaskLookupTables.BitE)) == (MaskLookupTables.BitS | MaskLookupTables.BitE)
            && CheckNeighborAccessor(rule, self, face, uvRot, 5, accessor, tmp, px, py, pz, false)) m |= MaskLookupTables.BitSE;
        if ((m & (MaskLookupTables.BitS | MaskLookupTables.BitW)) == (MaskLookupTables.BitS | MaskLookupTables.BitW)
            && CheckNeighborAccessor(rule, self, face, uvRot, 6, accessor, tmp, px, py, pz, false)) m |= MaskLookupTables.BitSW;
        if ((m & (MaskLookupTables.BitN | MaskLookupTables.BitW)) == (MaskLookupTables.BitN | MaskLookupTables.BitW)
            && CheckNeighborAccessor(rule, self, face, uvRot, 7, accessor, tmp, px, py, pz, false)) m |= MaskLookupTables.BitNW;
        return m;
    }

    private static bool CheckNeighborAccessor(CompiledFaceRule rule, Block self, int face, int uvRot, int dirIdx, IBlockAccessor accessor, BlockPos tmp, int px, int py, int pz, bool overlay)
    {
        FaceTangentTable.GetNeighborDelta(face, uvRot, dirIdx, out int dx, out int dy, out int dz);
        int nx = px + dx;
        int ny = py + dy;
        int nz = pz + dz;
        tmp.Set(nx, ny, nz);
        Block neighbor = accessor.GetBlock(tmp);
        if (neighbor == null) return false;

        BlockFacing facing = BlockFacing.ALLFACES[face];
        if (overlay)
        {
            BlockIdBitset? srcBits = rule.OverlaySourceBitset;
            if (srcBits == null || !srcBits.Contains(neighbor.BlockId)) return false;
            if (rule.InnerSeams)
            {
                Vec3i fn = facing.Normali;
                tmp.Set(nx + fn.X, ny + fn.Y, nz + fn.Z);
                Block front = accessor.GetBlock(tmp);
                if (front != null && srcBits.Contains(front.BlockId)) return false;
            }
            return true;
        }

        if (!MatchesPredicate(rule, self, neighbor, facing)) return false;

        if (rule.InnerSeams)
        {
            Vec3i fn = facing.Normali;
            tmp.Set(nx + fn.X, ny + fn.Y, nz + fn.Z);
            Block front = accessor.GetBlock(tmp);
            if (front != null && MatchesPredicate(rule, self, front, facing))
            {
                return false;
            }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool MatchesPredicate(CompiledFaceRule rule, Block self, Block neighbor, BlockFacing worldFace)
    {
        return rule.MatchKind switch
        {
            ConnectMatchKind.SameBlock => neighbor.BlockId == self.BlockId,
            ConnectMatchKind.SameMaterial => neighbor.BlockMaterial == self.BlockMaterial,
            ConnectMatchKind.Composite or ConnectMatchKind.SameBaseCode => rule.ConnectBitset != null && rule.ConnectBitset.Contains(neighbor.BlockId),
            ConnectMatchKind.CustomPredicate => rule.CustomPredicate != null && rule.CustomPredicate.CanConnect(self, neighbor, worldFace),
            _ => neighbor.BlockId == self.BlockId
        };
    }

    private static int SelectRepeatTile(CompiledFaceRule rule, int worldFace, int posX, int posY, int posZ)
    {
        int w = rule.RepeatWidth > 0 ? rule.RepeatWidth : 1;
        int h = rule.RepeatHeight > 0 ? rule.RepeatHeight : 1;
        int u, v;
        switch (worldFace)
        {
            case 0: u = -posX; v = -posY; break; // NORTH
            case 1: u = -posZ; v = -posY; break; // EAST
            case 2: u = posX; v = -posY; break;  // SOUTH
            case 3: u = posZ; v = -posY; break;  // WEST
            case 4: u = -posX; v = -posZ; break; // UP
            default: u = -posX; v = posZ; break; // DOWN
        }
        int idx = GameMath.Mod(v, h) * w + GameMath.Mod(u, w);
        return GameMath.Mod(idx, rule.TileSubIds.Length);
    }

    private static int SelectRandomTile(CompiledFaceRule rule, int posX, int posY, int posZ)
    {
        int hash = GameMath.MurmurHash3(posX, posY, posZ);
        int[]? cum = rule.CumulativeWeights;
        if (cum == null || rule.TotalWeight <= 0)
        {
            return GameMath.Mod(hash, rule.TileSubIds.Length);
        }

        int pick = GameMath.Mod(hash, rule.TotalWeight);
        for (int i = 0; i < cum.Length; i++)
        {
            if (pick < cum[i])
            {
                return i;
            }
        }
        return cum.Length - 1;
    }
}
