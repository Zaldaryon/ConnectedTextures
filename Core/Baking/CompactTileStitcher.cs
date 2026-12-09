using System;
using System.Collections.Generic;
using ConnectedTextures.Core.Math;
using Vintagestory.API.MathTools;

namespace ConnectedTextures.Core.Baking;

internal sealed class StitchedTileSet
{
    internal const int ReuseBaseIndex = -1;

    internal RawBitmap[] UniqueBitmaps { get; }
    internal int[] StateToUniqueIndex { get; }
    internal bool CollapsedTo16 { get; }
    internal int DeduplicatedCount { get; }

    internal StitchedTileSet(RawBitmap[] uniqueBitmaps, int[] stateToUniqueIndex, bool collapsedTo16, int deduplicatedCount)
    {
        UniqueBitmaps = uniqueBitmaps;
        StateToUniqueIndex = stateToUniqueIndex;
        CollapsedTo16 = collapsedTo16;
        DeduplicatedCount = deduplicatedCount;
    }
}

/// <summary>
/// Pure CPU quadrant stitcher for border (2x2), compact (5-tile), and overlay (2x2 or 17-tile) modes
/// with 64-bit content-hash deduplication.
/// </summary>
internal static class CompactTileStitcher
{
    internal static bool StitchBorder(
        RawBitmap? baseTile,
        RawBitmap[] overlay4,
        EnumColorBlendMode blendMode,
        bool replaceBase,
        out StitchedTileSet result,
        out string? error)
    {
        result = null!;
        error = null;

        if (overlay4 == null || overlay4.Length != 4)
        {
            error = "Border mode requires exactly 4 overlay tiles (2x2).";
            return false;
        }

        int w = overlay4[0].Width;
        int h = overlay4[0].Height;
        if ((w & 1) != 0 || (h & 1) != 0 || w <= 0 || h <= 0)
        {
            error = $"Border overlay dimensions must be positive and even (got {w}x{h}).";
            return false;
        }

        if (!replaceBase)
        {
            if (baseTile == null || baseTile.Width != w || baseTile.Height != h)
            {
                baseTile = ResampleNearestIfNeeded(baseTile, w, h);
                if (baseTile == null)
                {
                    error = "Border mode requires a valid base bitmap when replaceBase is false.";
                    return false;
                }
            }
        }

        bool collapse16 = overlay4[3].IsFullyTransparent();
        int stateCount = collapse16 ? 16 : 47;

        var unique = new List<RawBitmap>(stateCount);
        var hashMap = new Dictionary<ulong, List<int>>(stateCount);
        var stateToUnique = new int[stateCount];
        int dedupCount = 0;

        for (int state = 0; state < stateCount; state++)
        {
            byte mask = collapse16
                ? (byte)(state | 0xF0) // all diagonals treated as connected
                : MaskLookupTables.Tile47ToCanonicalMask[state];

            bool isFullInterior = collapse16 ? state == 15 : state == MaskLookupTables.FullInteriorTile47;
            if (isFullInterior && !replaceBase)
            {
                stateToUnique[state] = StitchedTileSet.ReuseBaseIndex;
                continue;
            }

            RawBitmap stitched = ComposeBorderTile(baseTile, overlay4, mask, blendMode, replaceBase, w, h);
            stateToUnique[state] = InternUnique(stitched, unique, hashMap, ref dedupCount);
        }

        result = new StitchedTileSet(unique.ToArray(), stateToUnique, collapse16, dedupCount);
        return true;
    }

    internal static bool StitchCompact(
        RawBitmap[] compact5,
        out StitchedTileSet result,
        out string? error)
    {
        result = null!;
        error = null;

        if (compact5 == null || compact5.Length != 5)
        {
            error = "Compact mode requires exactly 5 tiles.";
            return false;
        }

        int w = compact5[0].Width;
        int h = compact5[0].Height;
        if ((w & 1) != 0 || (h & 1) != 0 || w <= 0 || h <= 0)
        {
            error = $"Compact tile dimensions must be positive and even (got {w}x{h}).";
            return false;
        }

        var unique = new List<RawBitmap>(47);
        var hashMap = new Dictionary<ulong, List<int>>(47);
        var stateToUnique = new int[47];
        int dedupCount = 0;

        for (int state = 0; state < 47; state++)
        {
            byte mask = MaskLookupTables.Tile47ToCanonicalMask[state];
            RawBitmap stitched = ComposeCompactTile(compact5, mask, w, h);
            stateToUnique[state] = InternUnique(stitched, unique, hashMap, ref dedupCount);
        }

        result = new StitchedTileSet(unique.ToArray(), stateToUnique, false, dedupCount);
        return true;
    }

    internal static bool StitchOverlay(
        RawBitmap baseTile,
        RawBitmap[] overlayTiles,
        EnumColorBlendMode blendMode,
        out StitchedTileSet result,
        out string? error)
    {
        result = null!;
        error = null;

        if (baseTile == null || baseTile.Width <= 0 || baseTile.Height <= 0)
        {
            error = "Overlay mode requires a valid base tile.";
            return false;
        }

        if (overlayTiles == null || overlayTiles.Length != 4)
        {
            error = $"Overlay mode requires 4 (2x2) overlay tiles (got {overlayTiles?.Length ?? 0}).";
            return false;
        }

        int w = overlayTiles[0].Width;
        int h = overlayTiles[0].Height;
        if ((w & 1) != 0 || (h & 1) != 0 || w <= 0 || h <= 0)
        {
            error = $"Overlay tile dimensions must be positive and even (got {w}x{h}).";
            return false;
        }

        RawBitmap? alignedBase = ResampleNearestIfNeeded(baseTile, w, h);
        if (alignedBase == null)
        {
            error = "Failed to align base tile dimensions for overlay stitching.";
            return false;
        }

        RawBitmap[] overlay4 = overlayTiles;

        var unique = new List<RawBitmap>(47);
        var hashMap = new Dictionary<ulong, List<int>>(47);
        var stateToUnique = new int[47];
        int dedupCount = 0;

        // Dual mapping: state 0 = no overlaySource neighbors (ReuseBaseIndex),
        // state 26 = all 8 overlaySource neighbors; runtime looks up Mask256ToTile47[(~srcMask)&0xFF] with 0<->26 swap.
        for (int state = 0; state < 47; state++)
        {
            if (state == 0)
            {
                stateToUnique[0] = StitchedTileSet.ReuseBaseIndex;
                continue;
            }

            int dualIdx = state == MaskLookupTables.FullInteriorTile47 ? 0 : state;
            byte invMask = MaskLookupTables.Tile47ToCanonicalMask[dualIdx];
            RawBitmap stitched = ComposeBorderTile(alignedBase, overlay4, invMask, blendMode, false, w, h);
            stateToUnique[state] = InternUnique(stitched, unique, hashMap, ref dedupCount);
        }

        result = new StitchedTileSet(unique.ToArray(), stateToUnique, false, dedupCount);
        return true;
    }

    internal static bool StitchLinearOverlay(
        RawBitmap? baseTile,
        RawBitmap[] overlay4,
        EnumColorBlendMode blendMode,
        bool replaceBase,
        out StitchedTileSet result,
        out string? error)
    {
        result = default!;
        error = null;

        if (overlay4 == null || (overlay4.Length != 4 && overlay4.Length != 16))
        {
            error = $"Overlay set mode requires 4 or 16 tiles (got {overlay4?.Length ?? 0}).";
            return false;
        }

        int tileCount = overlay4.Length;
        int w = overlay4[0].Width;
        int h = overlay4[0].Height;
        if (w <= 0 || h <= 0)
        {
            error = $"Overlay tile dimensions must be positive (got {w}x{h}).";
            return false;
        }

        for (int i = 0; i < tileCount; i++)
        {
            if (overlay4[i] == null || overlay4[i].Width != w || overlay4[i].Height != h)
            {
                error = $"Overlay tile #{i} does not match expected {w}x{h} dimensions.";
                return false;
            }
        }

        RawBitmap? alignedBase = null;
        if (!replaceBase)
        {
            if (baseTile == null)
            {
                error = "Linear overlay mode requires a base tile when replaceBase is false.";
                return false;
            }
            alignedBase = ResampleNearestIfNeeded(baseTile, w, h);
            if (alignedBase == null)
            {
                error = "Failed to align base tile dimensions for linear overlay stitching.";
                return false;
            }
        }

        var unique = new List<RawBitmap>(tileCount);
        var hashMap = new Dictionary<ulong, List<int>>(tileCount);
        var stateToUnique = new int[tileCount];
        int dedupCount = 0;

        for (int i = 0; i < tileCount; i++)
        {
            if (!replaceBase && overlay4[i].IsFullyTransparent())
            {
                stateToUnique[i] = StitchedTileSet.ReuseBaseIndex;
                continue;
            }

            var pixels = new int[w * h];
            if (replaceBase)
            {
                Array.Copy(overlay4[i].Pixels, pixels, pixels.Length);
            }
            else
            {
                Array.Copy(alignedBase!.Pixels, pixels, pixels.Length);
                int[] ovPx = overlay4[i].Pixels;
                for (int p = 0; p < pixels.Length; p++)
                {
                    pixels[p] = PixelBlender.BlendPixel(pixels[p], ovPx[p], blendMode);
                }
            }

            var candidate = new RawBitmap(w, h, pixels);
            stateToUnique[i] = InternUnique(candidate, unique, hashMap, ref dedupCount);
        }

        result = new StitchedTileSet(unique.ToArray(), stateToUnique, false, dedupCount);
        return true;
    }

    internal static RawBitmap? ResampleNearestIfNeeded(RawBitmap? src, int targetW, int targetH)
    {
        if (src == null || src.Width <= 0 || src.Height <= 0) return null;
        if (src.Width == targetW && src.Height == targetH) return src;

        var dst = new int[targetW * targetH];
        for (int y = 0; y < targetH; y++)
        {
            int sy = y * src.Height / targetH;
            int srcRow = sy * src.Width;
            int dstRow = y * targetW;
            for (int x = 0; x < targetW; x++)
            {
                int sx = x * src.Width / targetW;
                dst[dstRow + x] = src.Pixels[srcRow + sx];
            }
        }
        return new RawBitmap(targetW, targetH, dst);
    }

    private static RawBitmap ComposeBorderTile(
        RawBitmap? baseTile,
        RawBitmap[] overlay4,
        byte mask,
        EnumColorBlendMode blendMode,
        bool replaceBase,
        int w,
        int h)
    {
        int[] pixels = new int[w * h];
        if (!replaceBase && baseTile != null)
        {
            Array.Copy(baseTile.Pixels, pixels, pixels.Length);
        }

        bool n = (mask & MaskLookupTables.BitN) != 0;
        bool e = (mask & MaskLookupTables.BitE) != 0;
        bool s = (mask & MaskLookupTables.BitS) != 0;
        bool wConn = (mask & MaskLookupTables.BitW) != 0;
        bool ne = (mask & MaskLookupTables.BitNE) != 0;
        bool se = (mask & MaskLookupTables.BitSE) != 0;
        bool sw = (mask & MaskLookupTables.BitSW) != 0;
        bool nw = (mask & MaskLookupTables.BitNW) != 0;

        int halfW = w >> 1;
        int halfH = h >> 1;

        // TL quadrant: (0..halfW, 0..halfH)
        int tlSrc = SelectBorderQuadrant(n, wConn, nw);
        if (tlSrc >= 0) BlendQuadrant(pixels, overlay4[tlSrc].Pixels, 0, 0, halfW, halfH, w, blendMode, replaceBase);

        // TR quadrant: (halfW..w, 0..halfH)
        int trSrc = SelectBorderQuadrant(n, e, ne);
        if (trSrc >= 0) BlendQuadrant(pixels, overlay4[trSrc].Pixels, halfW, 0, halfW, halfH, w, blendMode, replaceBase);

        // BL quadrant: (0..halfW, halfH..h)
        int blSrc = SelectBorderQuadrant(s, wConn, sw);
        if (blSrc >= 0) BlendQuadrant(pixels, overlay4[blSrc].Pixels, 0, halfH, halfW, halfH, w, blendMode, replaceBase);

        // BR quadrant: (halfW..w, halfH..h)
        int brSrc = SelectBorderQuadrant(s, e, se);
        if (brSrc >= 0) BlendQuadrant(pixels, overlay4[brSrc].Pixels, halfW, halfH, halfW, halfH, w, blendMode, replaceBase);

        return new RawBitmap(w, h, pixels);
    }

    private static RawBitmap ComposeCompactTile(RawBitmap[] compact5, byte mask, int w, int h)
    {
        int[] pixels = new int[w * h];

        bool n = (mask & MaskLookupTables.BitN) != 0;
        bool e = (mask & MaskLookupTables.BitE) != 0;
        bool s = (mask & MaskLookupTables.BitS) != 0;
        bool wConn = (mask & MaskLookupTables.BitW) != 0;
        bool ne = (mask & MaskLookupTables.BitNE) != 0;
        bool se = (mask & MaskLookupTables.BitSE) != 0;
        bool sw = (mask & MaskLookupTables.BitSW) != 0;
        bool nw = (mask & MaskLookupTables.BitNW) != 0;

        int halfW = w >> 1;
        int halfH = h >> 1;

        CopyQuadrant(pixels, compact5[SelectCompactQuadrant(n, wConn, nw)].Pixels, 0, 0, halfW, halfH, w);
        CopyQuadrant(pixels, compact5[SelectCompactQuadrant(n, e, ne)].Pixels, halfW, 0, halfW, halfH, w);
        CopyQuadrant(pixels, compact5[SelectCompactQuadrant(s, wConn, sw)].Pixels, 0, halfH, halfW, halfH, w);
        CopyQuadrant(pixels, compact5[SelectCompactQuadrant(s, e, se)].Pixels, halfW, halfH, halfW, halfH, w);

        return new RawBitmap(w, h, pixels);
    }

    private static int SelectBorderQuadrant(bool vertConn, bool horizConn, bool diagConn)
    {
        // 0=isolated, 1=horizontal (top+bottom borders), 2=vertical (left+right borders), 3=innerCorners, -1=base
        if (!vertConn && !horizConn) return 0;
        if (!vertConn && horizConn) return 1;
        if (vertConn && !horizConn) return 2;
        return diagConn ? -1 : 3;
    }

    private static int SelectCompactQuadrant(bool vertConn, bool horizConn, bool diagConn)
    {
        // Default compact order: 0=isolated, 1=horizontal, 2=vertical, 3=interior, 4=innerCorners
        if (!vertConn && !horizConn) return 0;
        if (!vertConn && horizConn) return 1;
        if (vertConn && !horizConn) return 2;
        return diagConn ? 3 : 4;
    }

    private static void CopyQuadrant(int[] dst, int[] src, int startX, int startY, int quadW, int quadH, int stride)
    {
        for (int y = startY; y < startY + quadH; y++)
        {
            int offset = y * stride + startX;
            Array.Copy(src, offset, dst, offset, quadW);
        }
    }

    private static void BlendQuadrant(
        int[] dst,
        int[] src,
        int startX,
        int startY,
        int quadW,
        int quadH,
        int stride,
        EnumColorBlendMode blendMode,
        bool replaceBase)
    {
        if (replaceBase)
        {
            CopyQuadrant(dst, src, startX, startY, quadW, quadH, stride);
            return;
        }

        for (int y = startY; y < startY + quadH; y++)
        {
            int rowStart = y * stride + startX;
            int rowEnd = rowStart + quadW;
            for (int i = rowStart; i < rowEnd; i++)
            {
                dst[i] = PixelBlender.BlendPixel(dst[i], src[i], blendMode);
            }
        }
    }

    private static int InternUnique(RawBitmap candidate, List<RawBitmap> unique, Dictionary<ulong, List<int>> hashMap, ref int dedupCount)
    {
        ulong hash = candidate.ComputeContentHash();
        if (hashMap.TryGetValue(hash, out var bucket))
        {
            for (int i = 0; i < bucket.Count; i++)
            {
                int idx = bucket[i];
                if (unique[idx].PixelsEqual(candidate))
                {
                    dedupCount++;
                    return idx;
                }
            }
            int newIdx = unique.Count;
            unique.Add(candidate);
            bucket.Add(newIdx);
            return newIdx;
        }
        else
        {
            int newIdx = unique.Count;
            unique.Add(candidate);
            hashMap[hash] = new List<int>(1) { newIdx };
            return newIdx;
        }
    }
}
