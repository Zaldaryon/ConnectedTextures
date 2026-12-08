using System;
using System.Collections.Generic;
using Vintagestory.API.MathTools;

namespace ConnectedTextures.Core.Math;

/// <summary>
/// Precomputed planar 8-neighbor offsets in Vintage Story's 34x34x34 extended chunk space,
/// aligned to CubeFaceVertices / CubeTesselator UV tangent orientation for all 6 faces x 4 UV rotations.
/// </summary>
internal static class FaceTangentTable
{
    internal const int ExtChunkSize = 34;
    internal const int ExtMoveY = ExtChunkSize * ExtChunkSize; // 1156

    // Base UV-Up (N) and UV-Right (E) world deltas verified against CubeFaceVertices.cs & CubeTesselator.DrawBlockFace:
    // Face indices match BlockFacing.ALLFACES: 0=N(0,0,-1), 1=E(1,0,0), 2=S(0,0,1), 3=W(-1,0,0), 4=U(0,1,0), 5=D(0,-1,0)
    private static readonly (int x, int y, int z)[] BaseUp =
    {
        (0, 1, 0),   // 0: NORTH
        (0, 1, 0),   // 1: EAST
        (0, 1, 0),   // 2: SOUTH
        (0, 1, 0),   // 3: WEST
        (0, 0, 1),   // 4: UP    (CubeFaceVertices[4]: [4]=(1,1,1), [6]=(1,1,-1) -> y1 is +Z)
        (0, 0, -1)   // 5: DOWN  (CubeFaceVertices[5]: [4]=(1,-1,-1), [6]=(1,-1,1) -> y1 is -Z)
    };

    private static readonly (int x, int y, int z)[] BaseRight =
    {
        (-1, 0, 0),  // 0: NORTH ([4]=(1,1,-1), [5]=(-1,1,-1) -> x2 is -X)
        (0, 0, -1),  // 1: EAST  ([4]=(1,1,1),  [5]=(1,1,-1)  -> x2 is -Z)
        (1, 0, 0),   // 2: SOUTH ([4]=(-1,1,1), [5]=(1,1,1)   -> x2 is +X)
        (0, 0, 1),   // 3: WEST  ([4]=(-1,1,-1),[5]=(-1,1,1)  -> x2 is +Z)
        (-1, 0, 0),  // 4: UP    ([4]=(1,1,1),  [5]=(-1,1,1)  -> x2 is -X)
        (-1, 0, 0)   // 5: DOWN  ([4]=(1,-1,-1),[5]=(-1,-1,-1)-> x2 is -X)
    };

    private static readonly int[] FrontExtOffsets =
    {
        -ExtChunkSize,  // 0: NORTH (0, 0, -1)
        1,              // 1: EAST  (1, 0, 0)
        ExtChunkSize,   // 2: SOUTH (0, 0, 1)
        -1,             // 3: WEST  (-1, 0, 0)
        ExtMoveY,       // 4: UP    (0, 1, 0)
        -ExtMoveY       // 5: DOWN  (0, -1, 0)
    };

    private static readonly (int x, int y, int z)[][][] NeighborDeltas = BuildNeighborDeltas();
    private static readonly int[][][] NeighborExtOffsets = BuildNeighborExtOffsets();

    internal static int[] GetNeighborExtOffsets(int worldFace, int uvRotationSteps)
    {
        return NeighborExtOffsets[worldFace][uvRotationSteps & 3];
    }

    internal static int GetFrontExtOffset(int worldFace)
    {
        return FrontExtOffsets[worldFace];
    }

    internal static void GetNeighborDelta(int worldFace, int uvRotationSteps, int dirIndex, out int dx, out int dy, out int dz)
    {
        var d = NeighborDeltas[worldFace][uvRotationSteps & 3][dirIndex];
        dx = d.x;
        dy = d.y;
        dz = d.z;
    }

    internal static int DeriveUvRotationSteps(int worldFace, int shapeRotationSteps, float[]? tfMatrix)
    {
        // Horizontal side faces keep world +Y as UV-Up under Y-axis rotation; only UP/DOWN rotate their planar UVs.
        if (worldFace < 4)
        {
            return 0;
        }

        int rot = shapeRotationSteps & 3;
        if (rot == 0 && tfMatrix != null && tfMatrix.Length >= 9)
        {
            float m00 = tfMatrix[0];
            float m02 = tfMatrix[8];
            if (m00 > 0.5f) rot = 0;
            else if (m00 < -0.5f) rot = 2;
            else if (m02 > 0.5f) rot = 1;
            else rot = 3;
        }

        return worldFace == BlockFacing.UP.Index ? ((4 - rot) & 3) : rot;
    }

    /// <summary>
    /// Computes exact world-space UV tangents (dPos/dU = Texture East, -dPos/dV = Texture North)
    /// directly from a JSON quad's vertex positions and UV coordinates (transformed by tfMatrix if present),
    /// matching them against FaceTangentTable to obtain the exact uvRotationSteps for all 6 faces regardless
    /// of ShapeTesselator UV flips, per-face rotation, element rotation, BakedAlternates, or tfMatrix.
    /// Zero heap allocations.
    /// </summary>
    internal static bool TryMatchUvRotationFromQuad(
        int worldFace,
        float[]? xyz,
        float[]? uv,
        int faceIndex,
        int verticesPerFace,
        float[]? tfMatrix,
        out int uvRotationSteps)
    {
        uvRotationSteps = 0;
        if ((uint)worldFace >= 6 || xyz == null || uv == null || verticesPerFace < 3)
        {
            return false;
        }

        int vStart = faceIndex * verticesPerFace;
        int xyzBase = vStart * 3;
        int uvBase = vStart * 2;
        if (xyzBase + verticesPerFace * 3 > xyz.Length || uvBase + verticesPerFace * 2 > uv.Length)
        {
            return false;
        }

        float x0 = xyz[xyzBase];
        float y0 = xyz[xyzBase + 1];
        float z0 = xyz[xyzBase + 2];
        float u0 = uv[uvBase];
        float v0 = uv[uvBase + 1];

        float x1 = xyz[xyzBase + 3];
        float y1 = xyz[xyzBase + 4];
        float z1 = xyz[xyzBase + 5];
        float u1 = uv[uvBase + 2];
        float v1 = uv[uvBase + 3];

        float x2 = xyz[xyzBase + 6];
        float y2 = xyz[xyzBase + 7];
        float z2 = xyz[xyzBase + 8];
        float u2 = uv[uvBase + 4];
        float v2 = uv[uvBase + 5];

        float du1 = u1 - u0;
        float dv1 = v1 - v0;
        float du2 = u2 - u0;
        float dv2 = v2 - v0;
        float det = du1 * dv2 - du2 * dv1;

        if (System.Math.Abs(det) < 1e-12f && verticesPerFace >= 4)
        {
            x2 = xyz[xyzBase + 9];
            y2 = xyz[xyzBase + 10];
            z2 = xyz[xyzBase + 11];
            u2 = uv[uvBase + 6];
            v2 = uv[uvBase + 7];
            du2 = u2 - u0;
            dv2 = v2 - v0;
            det = du1 * dv2 - du2 * dv1;
        }

        if (System.Math.Abs(det) < 1e-12f)
        {
            return false;
        }

        float dp1x = x1 - x0;
        float dp1y = y1 - y0;
        float dp1z = z1 - z0;
        float dp2x = x2 - x0;
        float dp2y = y2 - y0;
        float dp2z = z2 - z0;

        float invDet = 1f / det;
        // Texture East (+dPos/dU)
        float ex = (dp1x * dv2 - dp2x * dv1) * invDet;
        float ey = (dp1y * dv2 - dp2y * dv1) * invDet;
        float ez = (dp1z * dv2 - dp2z * dv1) * invDet;

        // Texture North (-dPos/dV, because v increases downward from y1 to y2)
        float nx = -(dp2x * du1 - dp1x * du2) * invDet;
        float ny = -(dp2y * du1 - dp1y * du2) * invDet;
        float nz = -(dp2z * du1 - dp1z * du2) * invDet;

        if (tfMatrix != null && tfMatrix.Length >= 11)
        {
            float tex = tfMatrix[0] * ex + tfMatrix[4] * ey + tfMatrix[8] * ez;
            float tey = tfMatrix[1] * ex + tfMatrix[5] * ey + tfMatrix[9] * ez;
            float tez = tfMatrix[2] * ex + tfMatrix[6] * ey + tfMatrix[10] * ez;
            ex = tex; ey = tey; ez = tez;

            float tnx = tfMatrix[0] * nx + tfMatrix[4] * ny + tfMatrix[8] * nz;
            float tny = tfMatrix[1] * nx + tfMatrix[5] * ny + tfMatrix[9] * nz;
            float tnz = tfMatrix[2] * nx + tfMatrix[6] * ny + tfMatrix[10] * nz;
            nx = tnx; ny = tny; nz = tnz;
        }

        // Normalize for dot-product comparison
        float nLen = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
        float eLen = MathF.Sqrt(ex * ex + ey * ey + ez * ez);
        if (nLen < 1e-6f || eLen < 1e-6f)
        {
            return false;
        }
        nx /= nLen; ny /= nLen; nz /= nLen;
        ex /= eLen; ey /= eLen; ez /= eLen;

        int bestRot = 0;
        float bestScore = float.NegativeInfinity;
        var deltasForFace = NeighborDeltas[worldFace];
        for (int rot = 0; rot < 4; rot++)
        {
            var dn = deltasForFace[rot][0];
            var de = deltasForFace[rot][1];
            float score = (nx * dn.x + ny * dn.y + nz * dn.z) + (ex * de.x + ey * de.y + ez * de.z);
            if (score > bestScore)
            {
                bestScore = score;
                bestRot = rot;
            }
        }

        if (bestScore < 1.0f)
        {
            return false;
        }

        uvRotationSteps = bestRot;
        return true;
    }

    internal static EnumAxis InferPillarAxis(string? axisSpec, string? blockCode, IDictionary<string, string>? variant)
    {
        if (!string.IsNullOrWhiteSpace(axisSpec))
        {
            switch (axisSpec.Trim().ToLowerInvariant())
            {
                case "x":
                case "we":
                case "ew":
                    return EnumAxis.X;
                case "y":
                case "ud":
                    return EnumAxis.Y;
                case "z":
                case "ns":
                    return EnumAxis.Z;
            }
        }

        if (variant != null)
        {
            string[] keys = { "rotation", "orientation", "axis", "side" };
            foreach (string key in keys)
            {
                if (variant.TryGetValue(key, out string? v) && TryParseAxisToken(v, out var parsed))
                {
                    return parsed;
                }
            }
        }

        if (!string.IsNullOrEmpty(blockCode))
        {
            int dash = blockCode.LastIndexOf('-');
            if (dash >= 0 && dash + 1 < blockCode.Length)
            {
                string suffix = blockCode.Substring(dash + 1);
                if (TryParseAxisToken(suffix, out var parsed))
                {
                    return parsed;
                }
            }
        }

        return EnumAxis.Y;
    }

    internal static byte GetPillarSideFaceMask(EnumAxis axis)
    {
        return axis switch
        {
            EnumAxis.X => (byte)(BlockFacing.NORTH.Flag | BlockFacing.SOUTH.Flag | BlockFacing.UP.Flag | BlockFacing.DOWN.Flag),
            EnumAxis.Z => (byte)(BlockFacing.EAST.Flag | BlockFacing.WEST.Flag | BlockFacing.UP.Flag | BlockFacing.DOWN.Flag),
            _ => (byte)(BlockFacing.NORTH.Flag | BlockFacing.EAST.Flag | BlockFacing.SOUTH.Flag | BlockFacing.WEST.Flag)
        };
    }

    internal static int GetPillarAxisUvRotation(int worldFace, EnumAxis axis)
    {
        // Returns the uvRotationSteps so that dir 0 (N) and dir 2 (S) run along the pillar axis.
        // For Y-axis pillars on side faces (0..3), BaseUp is already +Y -> rot 0.
        if (axis == EnumAxis.Y) return 0;

        // For X-axis pillars: on N/S/U/D faces, BaseRight is +-X -> rotate 90 deg so N/S is +-X.
        if (axis == EnumAxis.X) return 1;

        // For Z-axis pillars: on E/W faces BaseRight is +-Z (rot 1); on U/D faces BaseUp is +-Z (rot 0).
        return worldFace >= 4 ? 0 : 1;
    }

    private static bool TryParseAxisToken(string? token, out EnumAxis axis)
    {
        axis = EnumAxis.Y;
        if (string.IsNullOrWhiteSpace(token)) return false;

        switch (token.Trim().ToLowerInvariant())
        {
            case "x":
            case "we":
            case "ew":
            case "east":
            case "west":
                axis = EnumAxis.X;
                return true;
            case "y":
            case "ud":
            case "up":
            case "down":
                axis = EnumAxis.Y;
                return true;
            case "z":
            case "ns":
            case "north":
            case "south":
                axis = EnumAxis.Z;
                return true;
            default:
                return false;
        }
    }

    private static (int x, int y, int z)[][][] BuildNeighborDeltas()
    {
        var table = new (int x, int y, int z)[6][][];
        for (int face = 0; face < 6; face++)
        {
            table[face] = new (int x, int y, int z)[4][];
            var u0 = BaseUp[face];
            var r0 = BaseRight[face];

            for (int rot = 0; rot < 4; rot++)
            {
                // Rotate (N, E) clockwise in UV space by rot * 90 deg
                (int x, int y, int z) n, e;
                switch (rot)
                {
                    case 0:
                        n = u0;
                        e = r0;
                        break;
                    case 1:
                        n = r0;
                        e = (-u0.x, -u0.y, -u0.z);
                        break;
                    case 2:
                        n = (-u0.x, -u0.y, -u0.z);
                        e = (-r0.x, -r0.y, -r0.z);
                        break;
                    default:
                        n = (-r0.x, -r0.y, -r0.z);
                        e = u0;
                        break;
                }

                (int x, int y, int z) s = (-n.x, -n.y, -n.z);
                (int x, int y, int z) w = (-e.x, -e.y, -e.z);

                table[face][rot] = new (int x, int y, int z)[8]
                {
                    n,
                    e,
                    s,
                    w,
                    (n.x + e.x, n.y + e.y, n.z + e.z), // NE
                    (s.x + e.x, s.y + e.y, s.z + e.z), // SE
                    (s.x + w.x, s.y + w.y, s.z + w.z), // SW
                    (n.x + w.x, n.y + w.y, n.z + w.z)  // NW
                };
            }
        }
        return table;
    }

    private static int[][][] BuildNeighborExtOffsets()
    {
        var table = new int[6][][];
        for (int face = 0; face < 6; face++)
        {
            table[face] = new int[4][];
            for (int rot = 0; rot < 4; rot++)
            {
                table[face][rot] = new int[8];
                for (int d = 0; d < 8; d++)
                {
                    var delta = NeighborDeltas[face][rot][d];
                    table[face][rot][d] = delta.y * ExtMoveY + delta.z * ExtChunkSize + delta.x;
                }
            }
        }
        return table;
    }
}
