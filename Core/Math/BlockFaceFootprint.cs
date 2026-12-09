using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ConnectedTextures.Core.Math;

/// <summary>
/// Bit-packed 32-bit face geometry footprint (quantized to 1/16 voxel) per (blockId, BlockFacing).
/// Enables O(1), zero-allocation coplanar face-connection checks and internal MergeMaterial face culling
/// across full blocks, slabs, vertical slabs, stairs, and arbitrary partial shapes.
/// </summary>
internal static class BlockFaceFootprint
{
    private const uint PlaneMask = 0x1Fu;
    private const uint ValidBit = 1u << 25;
    internal const uint FullFaceBit = 1u << 26;

    internal static uint[] BuildTable(IList<Block> blocks, int blockCapacity)
    {
        uint[] table = new uint[blockCapacity * 6];
        for (int i = 0; i < blocks.Count; i++)
        {
            Block? block = blocks[i];
            if (block == null || (uint)block.BlockId >= (uint)blockCapacity)
            {
                continue;
            }
            ComputeForBlock(block, table, block.BlockId * 6);
        }
        return table;
    }

    internal static void ComputeForBlock(Block block, uint[] dest, int baseOffset)
    {
        Cuboidf[]? boxes = block.CollisionBoxes;
        if (boxes == null || boxes.Length == 0)
        {
            boxes = block.SelectionBoxes;
        }

        if (boxes == null || boxes.Length == 0)
        {
            if (block.DrawType == EnumDrawType.Cube || block.SideSolid.All)
            {
                FillFullCube(dest, baseOffset);
            }
            return;
        }

        for (int face = 0; face < 6; face++)
        {
            dest[baseOffset + face] = ComputeFace(boxes, face);
        }
    }

    private static void FillFullCube(uint[] dest, int baseOffset)
    {
        for (int face = 0; face < 6; face++)
        {
            int plane = IsPositiveFace(face) ? 16 : 0;
            dest[baseOffset + face] = Pack(plane, 0, 16, 0, 16, face);
        }
    }

    private static uint ComputeFace(Cuboidf[] boxes, int face)
    {
        bool positive = IsPositiveFace(face);
        int extremePlane = positive ? -1 : 17;

        for (int i = 0; i < boxes.Length; i++)
        {
            Cuboidf? b = boxes[i];
            if (b == null) continue;
            int p = QuantizePlane(b, face);
            if (positive)
            {
                if (p > extremePlane) extremePlane = p;
            }
            else
            {
                if (p < extremePlane) extremePlane = p;
            }
        }

        if (extremePlane < 0 || extremePlane > 16)
        {
            return 0u;
        }

        int uMin = 16;
        int uMax = 0;
        int vMin = 16;
        int vMax = 0;

        for (int i = 0; i < boxes.Length; i++)
        {
            Cuboidf? b = boxes[i];
            if (b == null) continue;
            if (QuantizePlane(b, face) != extremePlane) continue;

            GetCanonicalUv(b, face, out int bu0, out int bu1, out int bv0, out int bv1);
            if (bu0 < uMin) uMin = bu0;
            if (bu1 > uMax) uMax = bu1;
            if (bv0 < vMin) vMin = bv0;
            if (bv1 > vMax) vMax = bv1;
        }

        if (uMin >= uMax || vMin >= vMax)
        {
            return 0u;
        }

        return Pack(extremePlane, uMin, uMax, vMin, vMax, face);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Pack(int plane, int uMin, int uMax, int vMin, int vMax, int face)
    {
        uint fp = ((uint)plane & 0x1Fu)
            | (((uint)uMin & 0x1Fu) << 5)
            | (((uint)uMax & 0x1Fu) << 10)
            | (((uint)vMin & 0x1Fu) << 15)
            | (((uint)vMax & 0x1Fu) << 20)
            | ValidBit;

        int flushPlane = IsPositiveFace(face) ? 16 : 0;
        if (plane == flushPlane && uMin == 0 && uMax == 16 && vMin == 0 && vMax == 16)
        {
            fp |= FullFaceBit;
        }

        return fp;
    }

    /// <summary>
    /// Checks whether self's face and neighbor's face (at tangent step dx, dy, dz) are coplanar,
    /// physically touching across the shared boundary, and (for cardinal steps) neighbor covers
    /// self's entire shared edge so removing self's border never exposes a floating seam.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool AreCoplanar(uint selfFp, uint neighborFp, int face, int dx, int dy, int dz)
    {
        if (((selfFp & neighborFp) & FullFaceBit) != 0)
        {
            return true;
        }

        if (((selfFp & neighborFp) & ValidBit) == 0)
        {
            return false;
        }

        // Must lie on the exact same plane along the face normal
        if ((selfFp & PlaneMask) != (neighborFp & PlaneMask))
        {
            return false;
        }

        int du, dv;
        switch (face)
        {
            case 0: // NORTH (-Z): U=X, V=Y
            case 2: // SOUTH (+Z): U=X, V=Y
                du = dx;
                dv = dy;
                break;
            case 1: // EAST (+X): U=Z, V=Y
            case 3: // WEST (-X): U=Z, V=Y
                du = dz;
                dv = dy;
                break;
            default: // UP (+Y), DOWN (-Y): U=X, V=Z
                du = dx;
                dv = dz;
                break;
        }

        int sU0 = (int)((selfFp >> 5) & 0x1Fu);
        int sU1 = (int)((selfFp >> 10) & 0x1Fu);
        int sV0 = (int)((selfFp >> 15) & 0x1Fu);
        int sV1 = (int)((selfFp >> 20) & 0x1Fu);

        int nU0 = (int)((neighborFp >> 5) & 0x1Fu);
        int nU1 = (int)((neighborFp >> 10) & 0x1Fu);
        int nV0 = (int)((neighborFp >> 15) & 0x1Fu);
        int nV1 = (int)((neighborFp >> 20) & 0x1Fu);

        if (du != 0 && dv == 0)
        {
            bool touching = du > 0 ? (sU1 == 16 && nU0 == 0) : (sU0 == 0 && nU1 == 16);
            return touching && nV0 <= sV0 && nV1 >= sV1;
        }

        if (dv != 0 && du == 0)
        {
            bool touching = dv > 0 ? (sV1 == 16 && nV0 == 0) : (sV0 == 0 && nV1 == 16);
            return touching && nU0 <= sU0 && nU1 >= sU1;
        }

        if (du != 0 && dv != 0)
        {
            bool touchU = du > 0 ? (sU1 == 16 && nU0 == 0) : (sU0 == 0 && nU1 == 16);
            bool touchV = dv > 0 ? (sV1 == 16 && nV0 == 0) : (sV0 == 0 && nV1 == 16);
            return touchU && touchV;
        }

        return false;
    }

    /// <summary>
    /// Checks whether neighbor's opposite face is flush with self's face and completely covers
    /// self's face footprint, allowing safe internal face culling on MergeMaterial blocks.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool DoesNeighborCoverInternalFace(uint selfFp, uint neighborOppFp, int face)
    {
        if (((selfFp & neighborOppFp) & FullFaceBit) != 0)
        {
            return true;
        }

        if (((selfFp & neighborOppFp) & ValidBit) == 0)
        {
            return false;
        }

        int expectedSelfPlane = IsPositiveFace(face) ? 16 : 0;
        int expectedNeighborPlane = 16 - expectedSelfPlane;
        if ((int)(selfFp & PlaneMask) != expectedSelfPlane || (int)(neighborOppFp & PlaneMask) != expectedNeighborPlane)
        {
            return false;
        }

        int sU0 = (int)((selfFp >> 5) & 0x1Fu);
        int sU1 = (int)((selfFp >> 10) & 0x1Fu);
        int sV0 = (int)((selfFp >> 15) & 0x1Fu);
        int sV1 = (int)((selfFp >> 20) & 0x1Fu);

        int nU0 = (int)((neighborOppFp >> 5) & 0x1Fu);
        int nU1 = (int)((neighborOppFp >> 10) & 0x1Fu);
        int nV0 = (int)((neighborOppFp >> 15) & 0x1Fu);
        int nV1 = (int)((neighborOppFp >> 20) & 0x1Fu);

        return nU0 <= sU0 && nU1 >= sU1 && nV0 <= sV0 && nV1 >= sV1;
    }

    /// <summary>
    /// Computes a 1-axis rectangular clip when neighbor's opposite face is flush with self's face,
    /// covers 100% of self along one tangent axis, and covers a strict prefix or suffix along the
    /// other tangent axis (such as a glass slab T-junction). Outputs the remaining exposed span.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryComputePartialFaceClip(
        uint selfFp,
        uint neighborOppFp,
        int face,
        out int clipAxis,
        out float keepMin,
        out float keepMax)
    {
        clipAxis = 0;
        keepMin = 0f;
        keepMax = 1f;

        if (((selfFp & neighborOppFp) & ValidBit) == 0)
        {
            return false;
        }

        int expectedSelfPlane = IsPositiveFace(face) ? 16 : 0;
        int expectedNeighborPlane = 16 - expectedSelfPlane;
        if ((int)(selfFp & PlaneMask) != expectedSelfPlane || (int)(neighborOppFp & PlaneMask) != expectedNeighborPlane)
        {
            return false;
        }

        int sU0 = (int)((selfFp >> 5) & 0x1Fu);
        int sU1 = (int)((selfFp >> 10) & 0x1Fu);
        int sV0 = (int)((selfFp >> 15) & 0x1Fu);
        int sV1 = (int)((selfFp >> 20) & 0x1Fu);

        int nU0 = (int)((neighborOppFp >> 5) & 0x1Fu);
        int nU1 = (int)((neighborOppFp >> 10) & 0x1Fu);
        int nV0 = (int)((neighborOppFp >> 15) & 0x1Fu);
        int nV1 = (int)((neighborOppFp >> 20) & 0x1Fu);

        // Full coverage along V, partial prefix/suffix along U
        if (nV0 <= sV0 && nV1 >= sV1)
        {
            if (nU0 <= sU0 && nU1 > sU0 && nU1 < sU1)
            {
                clipAxis = GetCanonicalAxis(face, isU: true);
                keepMin = nU1 / 16f;
                keepMax = sU1 / 16f;
                return (keepMax - keepMin) >= (1f / 32f);
            }
            if (nU1 >= sU1 && nU0 > sU0 && nU0 < sU1)
            {
                clipAxis = GetCanonicalAxis(face, isU: true);
                keepMin = sU0 / 16f;
                keepMax = nU0 / 16f;
                return (keepMax - keepMin) >= (1f / 32f);
            }
        }

        // Full coverage along U, partial prefix/suffix along V
        if (nU0 <= sU0 && nU1 >= sU1)
        {
            if (nV0 <= sV0 && nV1 > sV0 && nV1 < sV1)
            {
                clipAxis = GetCanonicalAxis(face, isU: false);
                keepMin = nV1 / 16f;
                keepMax = sV1 / 16f;
                return (keepMax - keepMin) >= (1f / 32f);
            }
            if (nV1 >= sV1 && nV0 > sV0 && nV0 < sV1)
            {
                clipAxis = GetCanonicalAxis(face, isU: false);
                keepMin = sV0 / 16f;
                keepMax = nV0 / 16f;
                return (keepMax - keepMin) >= (1f / 32f);
            }
        }

        return false;
    }

    /// <summary>
    /// Detects a coplanar prefix/suffix partial edge overlap between two touching faces (such as two
    /// perpendicular standing slabs meeting at an L-corner on UP/DOWN). Outputs the split axis and
    /// the overlapping vs exposed spans so the face can be split into two sub-quads.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryComputePartialEdgeOverlap(
        uint selfFp,
        uint neighborFp,
        int face,
        int dx,
        int dy,
        int dz,
        out int splitAxis,
        out float overlapMin,
        out float overlapMax,
        out float exposedMin,
        out float exposedMax)
    {
        splitAxis = 0;
        overlapMin = 0f;
        overlapMax = 0f;
        exposedMin = 0f;
        exposedMax = 0f;

        if (((selfFp & neighborFp) & ValidBit) == 0 || (selfFp & PlaneMask) != (neighborFp & PlaneMask))
        {
            return false;
        }

        int du, dv;
        switch (face)
        {
            case 0:
            case 2:
                du = dx; dv = dy;
                break;
            case 1:
            case 3:
                du = dz; dv = dy;
                break;
            default:
                du = dx; dv = dz;
                break;
        }

        int sU0 = (int)((selfFp >> 5) & 0x1Fu);
        int sU1 = (int)((selfFp >> 10) & 0x1Fu);
        int sV0 = (int)((selfFp >> 15) & 0x1Fu);
        int sV1 = (int)((selfFp >> 20) & 0x1Fu);

        int nU0 = (int)((neighborFp >> 5) & 0x1Fu);
        int nU1 = (int)((neighborFp >> 10) & 0x1Fu);
        int nV0 = (int)((neighborFp >> 15) & 0x1Fu);
        int nV1 = (int)((neighborFp >> 20) & 0x1Fu);

        if (du != 0 && dv == 0)
        {
            bool touching = du > 0 ? (sU1 == 16 && nU0 == 0) : (sU0 == 0 && nU1 == 16);
            if (!touching) return false;

            // Strict prefix or suffix overlap along V
            if (nV0 <= sV0 && nV1 > sV0 && nV1 < sV1)
            {
                splitAxis = GetCanonicalAxis(face, isU: false);
                overlapMin = sV0 / 16f;
                overlapMax = nV1 / 16f;
                exposedMin = nV1 / 16f;
                exposedMax = sV1 / 16f;
                return true;
            }
            if (nV1 >= sV1 && nV0 > sV0 && nV0 < sV1)
            {
                splitAxis = GetCanonicalAxis(face, isU: false);
                overlapMin = nV0 / 16f;
                overlapMax = sV1 / 16f;
                exposedMin = sV0 / 16f;
                exposedMax = nV0 / 16f;
                return true;
            }
            return false;
        }

        if (dv != 0 && du == 0)
        {
            bool touching = dv > 0 ? (sV1 == 16 && nV0 == 0) : (sV0 == 0 && nV1 == 16);
            if (!touching) return false;

            // Strict prefix or suffix overlap along U
            if (nU0 <= sU0 && nU1 > sU0 && nU1 < sU1)
            {
                splitAxis = GetCanonicalAxis(face, isU: true);
                overlapMin = sU0 / 16f;
                overlapMax = nU1 / 16f;
                exposedMin = nU1 / 16f;
                exposedMax = sU1 / 16f;
                return true;
            }
            if (nU1 >= sU1 && nU0 > sU0 && nU0 < sU1)
            {
                splitAxis = GetCanonicalAxis(face, isU: true);
                overlapMin = nU0 / 16f;
                overlapMax = sU1 / 16f;
                exposedMin = sU0 / 16f;
                exposedMax = nU0 / 16f;
                return true;
            }
            return false;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetCanonicalAxis(int face, bool isU)
    {
        return face switch
        {
            0 or 2 => isU ? 0 : 1, // NORTH/SOUTH: U=X(0), V=Y(1)
            1 or 3 => isU ? 2 : 1, // EAST/WEST:   U=Z(2), V=Y(1)
            _ => isU ? 0 : 2       // UP/DOWN:     U=X(0), V=Z(2)
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsPositiveFace(int face)
    {
        // NORTH=0 (-Z), EAST=1 (+X), SOUTH=2 (+Z), WEST=3 (-X), UP=4 (+Y), DOWN=5 (-Y)
        return face == 1 || face == 2 || face == 4;
    }

    private static int QuantizePlane(Cuboidf b, int face)
    {
        float raw = face switch
        {
            0 => b.Z1, // NORTH (-Z)
            1 => b.X2, // EAST (+X)
            2 => b.Z2, // SOUTH (+Z)
            3 => b.X1, // WEST (-X)
            4 => b.Y2, // UP (+Y)
            _ => b.Y1  // DOWN (-Y)
        };
        return Quantize16(raw);
    }

    private static void GetCanonicalUv(Cuboidf b, int face, out int u0, out int u1, out int v0, out int v1)
    {
        switch (face)
        {
            case 0: // NORTH: U=X, V=Y
            case 2: // SOUTH: U=X, V=Y
                u0 = Quantize16(b.X1);
                u1 = Quantize16(b.X2);
                v0 = Quantize16(b.Y1);
                v1 = Quantize16(b.Y2);
                break;
            case 1: // EAST: U=Z, V=Y
            case 3: // WEST: U=Z, V=Y
                u0 = Quantize16(b.Z1);
                u1 = Quantize16(b.Z2);
                v0 = Quantize16(b.Y1);
                v1 = Quantize16(b.Y2);
                break;
            default: // UP, DOWN: U=X, V=Z
                u0 = Quantize16(b.X1);
                u1 = Quantize16(b.X2);
                v0 = Quantize16(b.Z1);
                v1 = Quantize16(b.Z2);
                break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Quantize16(float value)
    {
        int q = (int)System.Math.Round(value * 16f);
        if (q < 0) return 0;
        if (q > 16) return 16;
        return q;
    }
}
