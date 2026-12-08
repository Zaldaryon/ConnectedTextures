using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;

namespace ConnectedTextures.Mod.HarmonyPatches;

/// <summary>
/// Marks edge-diagonal neighbor chunks dirty (edgeOnly: true) when blocks change on chunk borders
/// or neighbor chunks load, fixing stale 8-way inner corners across chunk boundaries.
/// </summary>
internal static class DiagonalChunkDirtyPatch
{
    [ThreadStatic]
    private static List<Vec3i>? bulkDiagonalScratch;

    internal static void MarkAdjacentNeighboursDirtyPostfix(
        WorldMap ___worldmap,
        int cx,
        int cy,
        int cz,
        int lx,
        int ly,
        int lz)
    {
        if (!HasActiveDiagonalRules() || ___worldmap == null)
        {
            return;
        }

        int dx = (lx * 2 - 31) / 31;
        int dy = (ly * 2 - 31) / 31;
        int dz = (lz * 2 - 31) / 31;
        MarkDiagonalEdges(___worldmap, cx, cy, cz, dx, dy, dz, priority: true);
    }

    internal static void RedrawNeighbouringChunkPostfix(
        WorldMap ___worldmap,
        BlockPos pos,
        BlockFacing? side)
    {
        if (!HasActiveDiagonalRules() || ___worldmap == null || pos == null)
        {
            return;
        }

        int cx = pos.X / 32;
        int cy = pos.Y / 32;
        int cz = pos.Z / 32;
        int lx = pos.X % 32;
        int ly = pos.Y % 32;
        int lz = pos.Z % 32;

        if (side != null)
        {
            if (side.Axis == EnumAxis.X) ly = lz = 1;
            else if (side.Axis == EnumAxis.Y) lx = lz = 1;
            else if (side.Axis == EnumAxis.Z) lx = ly = 1;
        }

        int dx = (lx * 2 - 31) / 31;
        int dy = (ly * 2 - 31) / 31;
        int dz = (lz * 2 - 31) / 31;
        MarkDiagonalEdges(___worldmap, cx, cy, cz, dx, dy, dz, priority: true);
    }

    internal static void FastCommitPrefix(
        BlockAccessorBulkMinimalUpdate __instance,
        WorldMap ___worldmap,
        out bool __state)
    {
        __state = false;
        if (!HasActiveDiagonalRules() || ___worldmap == null || __instance.StagedBlocks == null || __instance.StagedBlocks.Count == 0)
        {
            return;
        }

        List<Vec3i> list = bulkDiagonalScratch ??= new List<Vec3i>(16);
        list.Clear();

        foreach (var kv in __instance.StagedBlocks)
        {
            BlockUpdate val = kv.Value;
            if (val.NewSolidBlockId < 0 && val.NewFluidBlockId < 0) continue;

            BlockPos key = kv.Key;
            int dx = ((key.X & 31) * 2 - 31) / 31;
            int dy = ((key.Y & 31) * 2 - 31) / 31;
            int dz = ((key.Z & 31) * 2 - 31) / 31;
            if ((dx != 0 && dy != 0) || (dx != 0 && dz != 0) || (dy != 0 && dz != 0))
            {
                int cx = key.X / 32;
                int cy = key.Y / 32;
                int cz = key.Z / 32;
                CollectDiagonalCoords(list, cx, cy, cz, dx, dy, dz);
            }
        }

        __state = list.Count > 0;
    }

    internal static void FastCommitFinalizer(WorldMap ___worldmap, bool __state)
    {
        if (!__state || bulkDiagonalScratch == null)
        {
            return;
        }

        try
        {
            if (___worldmap != null)
            {
                for (int i = 0; i < bulkDiagonalScratch.Count; i++)
                {
                    Vec3i c = bulkDiagonalScratch[i];
                    ___worldmap.MarkChunkDirty(c.X, c.Y, c.Z, priority: false, sunRelight: false, null, fireDirtyEvent: false, edgeOnly: true);
                }
            }
        }
        finally
        {
            bulkDiagonalScratch.Clear();
        }
    }

    internal static void SetChunksAroundDirtyPostfix(ClientWorldMap __instance, int cx, int cy, int cz)
    {
        if (!HasActiveDiagonalRules() || __instance == null)
        {
            return;
        }

        // Dirty the 12 edge-diagonal neighbors (same plane pairs) with edgeOnly: true
        for (int dx = -1; dx <= 1; dx += 2)
        {
            for (int dz = -1; dz <= 1; dz += 2)
            {
                MarkIfValid(__instance, cx + dx, cy, cz + dz);
            }
            for (int dy = -1; dy <= 1; dy += 2)
            {
                if (BlockAccessorMovable.ChunkCoordsInSameDimension(cy, cy + dy))
                {
                    MarkIfValid(__instance, cx + dx, cy + dy, cz);
                }
            }
        }

        for (int dy = -1; dy <= 1; dy += 2)
        {
            if (!BlockAccessorMovable.ChunkCoordsInSameDimension(cy, cy + dy)) continue;
            for (int dz = -1; dz <= 1; dz += 2)
            {
                MarkIfValid(__instance, cx, cy + dy, cz + dz);
            }
        }
    }

    private static bool HasActiveDiagonalRules()
    {
        ConnectedTexturesModSystem? mod = ConnectedTexturesModSystem.ActiveInstance;
        return mod != null && mod.CurrentSnapshot.HasDiagonalRules;
    }

    private static void MarkDiagonalEdges(WorldMap worldMap, int cx, int cy, int cz, int dx, int dy, int dz, bool priority)
    {
        if (dx != 0 && dz != 0)
        {
            worldMap.MarkChunkDirty(cx + dx, cy, cz + dz, priority: priority, sunRelight: false, null, fireDirtyEvent: true, edgeOnly: true);
        }
        if (dx != 0 && dy != 0)
        {
            worldMap.MarkChunkDirty(cx + dx, cy + dy, cz, priority: priority, sunRelight: false, null, fireDirtyEvent: true, edgeOnly: true);
        }
        if (dy != 0 && dz != 0)
        {
            worldMap.MarkChunkDirty(cx, cy + dy, cz + dz, priority: priority, sunRelight: false, null, fireDirtyEvent: true, edgeOnly: true);
        }
        if (dx != 0 && dy != 0 && dz != 0)
        {
            worldMap.MarkChunkDirty(cx + dx, cy + dy, cz + dz, priority: priority, sunRelight: false, null, fireDirtyEvent: true, edgeOnly: true);
        }
    }

    private static void CollectDiagonalCoords(List<Vec3i> list, int cx, int cy, int cz, int dx, int dy, int dz)
    {
        if (dx != 0 && dz != 0) list.Add(new Vec3i(cx + dx, cy, cz + dz));
        if (dx != 0 && dy != 0) list.Add(new Vec3i(cx + dx, cy + dy, cz));
        if (dy != 0 && dz != 0) list.Add(new Vec3i(cx, cy + dy, cz + dz));
        if (dx != 0 && dy != 0 && dz != 0) list.Add(new Vec3i(cx + dx, cy + dy, cz + dz));
    }

    private static void MarkIfValid(ClientWorldMap map, int cx, int cy, int cz)
    {
        if (map.IsValidChunkPos(cx, cy, cz))
        {
            map.MarkChunkDirty(cx, cy, cz, priority: false, sunRelight: false, null, fireEvent: false, edgeOnly: true);
        }
    }
}
