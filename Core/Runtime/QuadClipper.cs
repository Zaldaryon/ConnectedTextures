using System;
using Vintagestory.API.Client;

namespace ConnectedTextures.Core.Runtime;

internal struct FaceClipSpec
{
    internal int Axis;      // 0 = X, 1 = Y, 2 = Z
    internal float KeepMin; // [0..1]
    internal float KeepMax; // [0..1]
}

internal struct FaceSplitSpec
{
    internal int Axis;        // 0 = X, 1 = Y, 2 = Z
    internal float OverlapMin;
    internal float OverlapMax;
    internal float ExposedMin;
    internal float ExposedMax;
    internal sbyte DirDx;     // World tangent step toward the partially-overlapping neighbor
    internal sbyte DirDy;
    internal sbyte DirDz;
}

internal readonly struct FaceExtraConnection
{
    internal readonly bool HasExtra;
    internal readonly sbyte Dx;
    internal readonly sbyte Dy;
    internal readonly sbyte Dz;

    internal FaceExtraConnection(sbyte dx, sbyte dy, sbyte dz)
    {
        HasExtra = true;
        Dx = dx;
        Dy = dy;
        Dz = dz;
    }
}

/// <summary>
/// Zero-allocation 1-axis quad clipper and half-edge L-corner splitter using reusable thread-local
/// scratch buffers. Runs strictly on the cold branch when BlockFaceFootprint detects a partial
/// MergeMaterial occlusion or a half-edge slab cap junction.
/// </summary>
internal static class QuadClipper
{
    [ThreadStatic]
    private static MeshData? threadScratchMesh;

    [ThreadStatic]
    private static FaceExtraConnection[]? threadExtraConnections;

    internal static MeshData ApplyClipsAndSplitsToScratchMesh(
        MeshData sourceMesh,
        ReadOnlySpan<FaceClipSpec> clips,
        int clipMask,
        ReadOnlySpan<FaceSplitSpec> splits,
        int splitMask,
        out FaceExtraConnection[]? extraConnections,
        out int extraConnectionCount)
    {
        extraConnections = null;
        extraConnectionCount = 0;

        int extraFacesNeeded = 0;
        if (splitMask != 0 && sourceMesh.VerticesPerFace == 4 && sourceMesh.XyzFaces != null)
        {
            for (int f = 0; f < sourceMesh.XyzFacesCount; f++)
            {
                int face = sourceMesh.XyzFaces[f] - 1;
                if ((uint)face < 6u && (splitMask & (1 << face)) != 0)
                {
                    extraFacesNeeded++;
                }
            }
        }

        MeshData scratch = PrepareScratch(sourceMesh, extraFacesNeeded);

        if (clipMask != 0)
        {
            ApplyClipsInPlace(scratch, clips, clipMask);
        }

        if (extraFacesNeeded > 0)
        {
            ApplySplitsInPlace(scratch, splits, splitMask, out extraConnections, out extraConnectionCount);
        }

        return scratch;
    }

    internal static void ApplyClipsInPlace(
        MeshData mesh,
        ReadOnlySpan<FaceClipSpec> clips,
        int clipMask)
    {
        if (clipMask == 0 || mesh.VerticesPerFace != 4 || mesh.XyzFaces == null || mesh.xyz == null || mesh.Uv == null)
        {
            return;
        }

        int faceCount = mesh.XyzFacesCount;
        byte[] xyzFaces = mesh.XyzFaces;
        float[] xyz = mesh.xyz;
        float[] uv = mesh.Uv;

        for (int f = 0; f < faceCount; f++)
        {
            int face = xyzFaces[f] - 1;
            if ((uint)face >= 6u || (clipMask & (1 << face)) == 0)
            {
                continue;
            }

            int vBase = f * 4;
            if ((vBase + 3) * 3 + 2 >= xyz.Length || (vBase + 3) * 2 + 1 >= uv.Length)
            {
                continue;
            }

            FaceClipSpec clip = clips[face];
            ClipQuad1D(xyz, uv, vBase, clip.Axis, clip.KeepMin, clip.KeepMax);
        }
    }

    private static void ApplySplitsInPlace(
        MeshData mesh,
        ReadOnlySpan<FaceSplitSpec> splits,
        int splitMask,
        out FaceExtraConnection[] extraConnections,
        out int extraConnectionCount)
    {
        int origFaces = mesh.XyzFacesCount;
        int maxFaces = origFaces;
        for (int f = 0; f < origFaces; f++)
        {
            int face = mesh.XyzFaces[f] - 1;
            if ((uint)face < 6u && (splitMask & (1 << face)) != 0)
            {
                maxFaces++;
            }
        }

        FaceExtraConnection[]? extras = threadExtraConnections;
        if (extras == null || extras.Length < maxFaces)
        {
            extras = new FaceExtraConnection[System.Math.Max(maxFaces, 64)];
            threadExtraConnections = extras;
        }
        Array.Clear(extras, 0, maxFaces);

        int idxPerFace = mesh.IndicesPerFace > 0 ? mesh.IndicesPerFace : 6;
        int curFaceCount = origFaces;
        int curVertCount = mesh.VerticesCount;
        int curIdxCount = mesh.IndicesCount;

        for (int f = 0; f < origFaces; f++)
        {
            int face = mesh.XyzFaces[f] - 1;
            if ((uint)face >= 6u || (splitMask & (1 << face)) == 0)
            {
                continue;
            }

            FaceSplitSpec sp = splits[face];
            int vBaseA = f * 4;
            int vBaseB = curVertCount;

            // Duplicate vertices and UVs of quad f into quad B before clipping
            Array.Copy(mesh.xyz, vBaseA * 3, mesh.xyz, vBaseB * 3, 12);
            Array.Copy(mesh.Uv, vBaseA * 2, mesh.Uv, vBaseB * 2, 8);

            // Try clipping quad B to exposed half first; if quad isn't a clean axis-aligned rectangle, abort split
            if (!ClipQuad1D(mesh.xyz, mesh.Uv, vBaseB, sp.Axis, sp.ExposedMin, sp.ExposedMax))
            {
                continue;
            }

            // Clip quad A to overlapping half
            if (!ClipQuad1D(mesh.xyz, mesh.Uv, vBaseA, sp.Axis, sp.OverlapMin, sp.OverlapMax))
            {
                continue;
            }

            // Commit appended face B metadata
            int fB = curFaceCount;
            mesh.XyzFaces[fB] = mesh.XyzFaces[f];
            if (mesh.TextureIndices != null && fB < mesh.TextureIndices.Length)
            {
                mesh.TextureIndices[fB] = mesh.TextureIndices[f];
            }
            if (mesh.RenderPassesAndExtraBits != null && fB < mesh.RenderPassesAndExtraBits.Length)
            {
                mesh.RenderPassesAndExtraBits[fB] = mesh.RenderPassesAndExtraBits[f];
            }
            if (mesh.SeasonColorMapIds != null && fB < mesh.SeasonColorMapIds.Length)
            {
                mesh.SeasonColorMapIds[fB] = mesh.SeasonColorMapIds[f];
            }
            if (mesh.ClimateColorMapIds != null && fB < mesh.ClimateColorMapIds.Length)
            {
                mesh.ClimateColorMapIds[fB] = mesh.ClimateColorMapIds[f];
            }
            if (mesh.FrostableBits != null && fB < mesh.FrostableBits.Length)
            {
                mesh.FrostableBits[fB] = mesh.FrostableBits[f];
            }
            if (mesh.Flags != null && vBaseB + 4 <= mesh.Flags.Length)
            {
                Array.Copy(mesh.Flags, vBaseA, mesh.Flags, vBaseB, 4);
            }
            if (mesh.Rgba != null && (vBaseB + 4) * 4 <= mesh.Rgba.Length)
            {
                Array.Copy(mesh.Rgba, vBaseA * 4, mesh.Rgba, vBaseB * 4, 16);
            }
            if (mesh.Indices != null && curIdxCount + idxPerFace <= mesh.Indices.Length)
            {
                int iBaseA = f * idxPerFace;
                int vDelta = vBaseB - vBaseA;
                for (int k = 0; k < idxPerFace; k++)
                {
                    mesh.Indices[curIdxCount + k] = mesh.Indices[iBaseA + k] + vDelta;
                }
            }

            // Overlapping half (face f) gets the extra connected direction toward the perpendicular slab
            extras[f] = new FaceExtraConnection(sp.DirDx, sp.DirDy, sp.DirDz);

            curFaceCount++;
            curVertCount += 4;
            curIdxCount += idxPerFace;
        }

        mesh.XyzFacesCount = curFaceCount;
        mesh.VerticesCount = curVertCount;
        mesh.IndicesCount = curIdxCount;
        mesh.TextureIndicesCount = curFaceCount;

        extraConnections = extras;
        extraConnectionCount = curFaceCount;
    }

    internal static bool ClipQuad1D(float[] xyz, float[] uv, int vBase, int axis, float keepMin, float keepMax)
    {
        if (keepMax - keepMin < 1e-4f)
        {
            return false;
        }

        float c0 = xyz[(vBase + 0) * 3 + axis];
        float c1 = xyz[(vBase + 1) * 3 + axis];
        float c2 = xyz[(vBase + 2) * 3 + axis];
        float c3 = xyz[(vBase + 3) * 3 + axis];

        float qMin = c0;
        if (c1 < qMin) qMin = c1;
        if (c2 < qMin) qMin = c2;
        if (c3 < qMin) qMin = c3;

        float qMax = c0;
        if (c1 > qMax) qMax = c1;
        if (c2 > qMax) qMax = c2;
        if (c3 > qMax) qMax = c3;

        float span = qMax - qMin;
        if (span < 1e-4f)
        {
            return false;
        }

        bool clipLow = qMin < keepMin - 1e-4f && qMax > keepMin + 1e-4f;
        bool clipHigh = qMax > keepMax + 1e-4f && qMin < keepMax - 1e-4f;
        if (!clipLow && !clipHigh)
        {
            return false;
        }

        // Guard: require a clean axis-aligned rectangle (2 vertices at qMin, 2 at qMax)
        int lowA = -1, lowB = -1, highA = -1, highB = -1;
        for (int i = 0; i < 4; i++)
        {
            float c = xyz[(vBase + i) * 3 + axis];
            if (MathF.Abs(c - qMin) <= 1e-3f)
            {
                if (lowA < 0) lowA = i;
                else if (lowB < 0) lowB = i;
                else return false;
            }
            else if (MathF.Abs(c - qMax) <= 1e-3f)
            {
                if (highA < 0) highA = i;
                else if (highB < 0) highB = i;
                else return false;
            }
            else
            {
                return false;
            }
        }

        if (lowA < 0 || lowB < 0 || highA < 0 || highB < 0)
        {
            return false;
        }

        int a1 = (axis + 1) % 3;
        int a2 = (axis + 2) % 3;

        float dAA = DistSq2(xyz, vBase + lowA, vBase + highA, a1, a2);
        float dAB = DistSq2(xyz, vBase + lowA, vBase + highB, a1, a2);
        int pairLowA = dAA <= dAB ? highA : highB;
        int pairLowB = dAA <= dAB ? highB : highA;

        float uLA = uv[(vBase + lowA) * 2], vLA = uv[(vBase + lowA) * 2 + 1];
        float uLB = uv[(vBase + lowB) * 2], vLB = uv[(vBase + lowB) * 2 + 1];
        float uHA = uv[(vBase + pairLowA) * 2], vHA = uv[(vBase + pairLowA) * 2 + 1];
        float uHB = uv[(vBase + pairLowB) * 2], vHB = uv[(vBase + pairLowB) * 2 + 1];

        if (clipLow)
        {
            float t = (keepMin - qMin) / span;
            xyz[(vBase + lowA) * 3 + axis] = keepMin;
            xyz[(vBase + lowB) * 3 + axis] = keepMin;
            uv[(vBase + lowA) * 2] = uLA + (uHA - uLA) * t;
            uv[(vBase + lowA) * 2 + 1] = vLA + (vHA - vLA) * t;
            uv[(vBase + lowB) * 2] = uLB + (uHB - uLB) * t;
            uv[(vBase + lowB) * 2 + 1] = vLB + (vHB - vLB) * t;
        }

        if (clipHigh)
        {
            float t = (keepMax - qMin) / span;
            xyz[(vBase + pairLowA) * 3 + axis] = keepMax;
            xyz[(vBase + pairLowB) * 3 + axis] = keepMax;
            uv[(vBase + pairLowA) * 2] = uLA + (uHA - uLA) * t;
            uv[(vBase + pairLowA) * 2 + 1] = vLA + (vHA - vLA) * t;
            uv[(vBase + pairLowB) * 2] = uLB + (uHB - uLB) * t;
            uv[(vBase + pairLowB) * 2 + 1] = vLB + (vHB - vLB) * t;
        }

        return true;
    }

    private static float DistSq2(float[] xyz, int idx0, int idx1, int a1, int a2)
    {
        float d1 = xyz[idx0 * 3 + a1] - xyz[idx1 * 3 + a1];
        float d2 = xyz[idx0 * 3 + a2] - xyz[idx1 * 3 + a2];
        return d1 * d1 + d2 * d2;
    }

    private static MeshData PrepareScratch(MeshData src, int extraFaces)
    {
        MeshData? scratch = threadScratchMesh;
        if (scratch == null)
        {
            scratch = new MeshData(false);
            threadScratchMesh = scratch;
        }

        int totalVerts = src.VerticesCount + extraFaces * 4;
        int xyzLen = totalVerts * 3;
        if (scratch.xyz == null || scratch.xyz.Length < xyzLen)
        {
            scratch.xyz = new float[System.Math.Max(xyzLen, 256 * 3)];
        }
        Array.Copy(src.xyz, scratch.xyz, src.VerticesCount * 3);

        int uvLen = totalVerts * 2;
        if (scratch.Uv == null || scratch.Uv.Length < uvLen)
        {
            scratch.Uv = new float[System.Math.Max(uvLen, 256 * 2)];
        }
        Array.Copy(src.Uv, scratch.Uv, src.VerticesCount * 2);

        scratch.VerticesCount = src.VerticesCount;
        scratch.VerticesPerFace = src.VerticesPerFace;
        scratch.IndicesCount = src.IndicesCount;
        scratch.IndicesPerFace = src.IndicesPerFace;
        scratch.XyzFacesCount = src.XyzFacesCount;
        scratch.TextureIndicesCount = src.TextureIndicesCount;
        scratch.TextureIds = src.TextureIds;
        scratch.CustomInts = src.CustomInts;
        scratch.CustomFloats = src.CustomFloats;
        scratch.CustomShorts = src.CustomShorts;
        scratch.CustomBytes = src.CustomBytes;
        scratch.Normals = src.Normals;

        if (extraFaces == 0)
        {
            scratch.Indices = src.Indices;
            scratch.XyzFaces = src.XyzFaces;
            scratch.TextureIndices = src.TextureIndices;
            scratch.RenderPassesAndExtraBits = src.RenderPassesAndExtraBits;
            scratch.Flags = src.Flags;
            scratch.SeasonColorMapIds = src.SeasonColorMapIds;
            scratch.ClimateColorMapIds = src.ClimateColorMapIds;
            scratch.FrostableBits = src.FrostableBits;
            scratch.Rgba = src.Rgba;
            return scratch;
        }

        int totalFaces = src.XyzFacesCount + extraFaces;
        int idxPerFace = src.IndicesPerFace > 0 ? src.IndicesPerFace : 6;
        int totalIndices = src.IndicesCount + extraFaces * idxPerFace;

        scratch.Indices = EnsureAndCopy(scratch.Indices, src.Indices, src.IndicesCount, totalIndices);
        scratch.XyzFaces = EnsureAndCopy(scratch.XyzFaces, src.XyzFaces, src.XyzFacesCount, totalFaces);
        scratch.TextureIndices = EnsureAndCopy(scratch.TextureIndices, src.TextureIndices, src.XyzFacesCount, totalFaces);
        scratch.RenderPassesAndExtraBits = EnsureAndCopy(scratch.RenderPassesAndExtraBits, src.RenderPassesAndExtraBits, src.XyzFacesCount, totalFaces);
        scratch.Flags = EnsureAndCopy(scratch.Flags, src.Flags, src.VerticesCount, totalVerts);
        scratch.SeasonColorMapIds = EnsureAndCopy(scratch.SeasonColorMapIds, src.SeasonColorMapIds, src.XyzFacesCount, totalFaces);
        scratch.ClimateColorMapIds = EnsureAndCopy(scratch.ClimateColorMapIds, src.ClimateColorMapIds, src.XyzFacesCount, totalFaces);
        scratch.FrostableBits = EnsureAndCopy(scratch.FrostableBits, src.FrostableBits, src.XyzFacesCount, totalFaces);
        scratch.Rgba = EnsureAndCopy(scratch.Rgba, src.Rgba, src.VerticesCount * 4, totalVerts * 4);

        return scratch;
    }

    private static T[]? EnsureAndCopy<T>(T[]? existing, T[]? src, int srcCount, int neededCapacity)
    {
        if (src == null) return null;
        int copyLen = System.Math.Min(srcCount, src.Length);
        T[] dst = existing != null && existing.Length >= neededCapacity && !ReferenceEquals(existing, src)
            ? existing
            : new T[System.Math.Max(neededCapacity, 64)];
        Array.Copy(src, dst, copyLen);
        return dst;
    }
}
