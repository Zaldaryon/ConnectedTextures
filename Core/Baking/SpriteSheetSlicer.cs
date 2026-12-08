using System;
using ConnectedTextures.Api;
using ConnectedTextures.Core.Math;

namespace ConnectedTextures.Core.Baking;

internal static class SpriteSheetSlicer
{
    internal const int MaxTileDimension = 2048;

    internal static bool SliceGrid(
        RawBitmap sheet,
        int cols,
        int rows,
        int expectedCount,
        TileOrder order,
        ConnectedTextureMode mode,
        out RawBitmap[]? tiles,
        out string? error)
    {
        tiles = null;
        error = null;

        if (sheet == null || sheet.Width <= 0 || sheet.Height <= 0 || sheet.Pixels.Length < sheet.Width * sheet.Height)
        {
            error = "Invalid or empty spritesheet bitmap.";
            return false;
        }

        if (cols <= 0 || rows <= 0 || expectedCount <= 0 || expectedCount > cols * rows)
        {
            error = $"Invalid grid specification ({cols}x{rows} for {expectedCount} tiles).";
            return false;
        }

        if (sheet.Width % cols != 0 || sheet.Height % rows != 0)
        {
            error = $"Spritesheet size {sheet.Width}x{sheet.Height} is not evenly divisible by {cols}x{rows}.";
            return false;
        }

        int tileW = sheet.Width / cols;
        int tileH = sheet.Height / rows;

        if (!ValidateTileDimensions(tileW, tileH, mode, out error))
        {
            return false;
        }

        var rawTiles = new RawBitmap[expectedCount];
        for (int i = 0; i < expectedCount; i++)
        {
            int col = i % cols;
            int row = i / cols;
            int srcX = col * tileW;
            int srcY = row * tileH;

            var tilePixels = new int[tileW * tileH];
            for (int y = 0; y < tileH; y++)
            {
                Array.Copy(sheet.Pixels, (srcY + y) * sheet.Width + srcX, tilePixels, y * tileW, tileW);
            }
            rawTiles[i] = new RawBitmap(tileW, tileH, tilePixels);
        }

        tiles = ApplyTileOrder(rawTiles, order, mode);
        return true;
    }

    internal static bool ValidateAndOrderMultiFile(
        RawBitmap[] rawTiles,
        int expectedCount,
        TileOrder order,
        ConnectedTextureMode mode,
        out RawBitmap[]? tiles,
        out string? error)
    {
        tiles = null;
        error = null;

        if (rawTiles == null || rawTiles.Length == 0)
        {
            error = "No tile bitmaps provided.";
            return false;
        }

        if (expectedCount > 0 && rawTiles.Length != expectedCount)
        {
            error = $"Expected {expectedCount} tiles for mode {mode}, got {rawTiles.Length}.";
            return false;
        }

        int tileW = rawTiles[0].Width;
        int tileH = rawTiles[0].Height;
        if (!ValidateTileDimensions(tileW, tileH, mode, out error))
        {
            return false;
        }

        for (int i = 0; i < rawTiles.Length; i++)
        {
            RawBitmap t = rawTiles[i];
            if (t == null || t.Width != tileW || t.Height != tileH || t.Pixels.Length < tileW * tileH)
            {
                error = $"Tile #{i} dimensions ({t?.Width}x{t?.Height}) do not match first tile ({tileW}x{tileH}).";
                return false;
            }
        }

        tiles = ApplyTileOrder(rawTiles, order, mode);
        return true;
    }

    internal static bool TryInferGridDimensions(RawBitmap sheet, ConnectedTextureMode mode, int repeatW, int repeatH, out int cols, out int rows, out int expectedCount)
    {
        cols = 0;
        rows = 0;
        expectedCount = 0;

        switch (mode)
        {
            case ConnectedTextureMode.Border:
                cols = 2; rows = 2; expectedCount = 4;
                return true;

            case ConnectedTextureMode.Compact:
                if (sheet.Width == sheet.Height * 5) { cols = 5; rows = 1; expectedCount = 5; return true; }
                if (sheet.Height == sheet.Width * 5) { cols = 1; rows = 5; expectedCount = 5; return true; }
                if (sheet.Width * 2 == sheet.Height * 3) { cols = 3; rows = 2; expectedCount = 5; return true; }
                cols = 5; rows = 1; expectedCount = 5;
                return true;

            case ConnectedTextureMode.Full:
                cols = 12; rows = 4; expectedCount = 47;
                return true;

            case ConnectedTextureMode.Simple:
                cols = 4; rows = 4; expectedCount = 16;
                return true;

            case ConnectedTextureMode.Horizontal:
                if (sheet.Width == sheet.Height) { cols = 2; rows = 2; expectedCount = 4; return true; }
                cols = 4; rows = 1; expectedCount = 4;
                return true;

            case ConnectedTextureMode.Vertical:
            case ConnectedTextureMode.Pillar:
                if (sheet.Width == sheet.Height) { cols = 2; rows = 2; expectedCount = 4; return true; }
                if (sheet.Height == sheet.Width * 4) { cols = 1; rows = 4; expectedCount = 4; return true; }
                cols = 4; rows = 1; expectedCount = 4;
                return true;

            case ConnectedTextureMode.HorizontalVertical:
            case ConnectedTextureMode.VerticalHorizontal:
                cols = 7; rows = 1; expectedCount = 7;
                return true;

            case ConnectedTextureMode.Top:
            case ConnectedTextureMode.Fixed:
                cols = 1; rows = 1; expectedCount = 1;
                return true;

            case ConnectedTextureMode.Repeat:
                if (repeatW <= 0 || repeatH <= 0) return false;
                cols = repeatW; rows = repeatH; expectedCount = repeatW * repeatH;
                return true;

            case ConnectedTextureMode.Overlay:
                if (sheet.Width == sheet.Height) { cols = 2; rows = 2; expectedCount = 4; return true; }
                if (sheet.Width == sheet.Height * 17) { cols = 17; rows = 1; expectedCount = 17; return true; }
                cols = 2; rows = 2; expectedCount = 4;
                return true;

            default:
                return false;
        }
    }

    internal static bool RequiresEvenDimensions(ConnectedTextureMode mode)
    {
        return mode == ConnectedTextureMode.Border
            || mode == ConnectedTextureMode.Compact
            || mode == ConnectedTextureMode.Overlay;
    }

    private static bool ValidateTileDimensions(int width, int height, ConnectedTextureMode mode, out string? error)
    {
        error = null;
        if (width <= 0 || height <= 0)
        {
            error = $"Tile dimensions must be positive (got {width}x{height}).";
            return false;
        }

        if (width > MaxTileDimension || height > MaxTileDimension)
        {
            error = $"Tile dimensions {width}x{height} exceed maximum allowed {MaxTileDimension}px.";
            return false;
        }

        if (RequiresEvenDimensions(mode) && ((width & 1) != 0 || (height & 1) != 0))
        {
            error = $"Mode {mode} requires even tile dimensions for quadrant stitching (got {width}x{height}).";
            return false;
        }

        return true;
    }

    private static RawBitmap[] ApplyTileOrder(RawBitmap[] rawTiles, TileOrder order, ConnectedTextureMode mode)
    {
        if (order != TileOrder.Optifine)
        {
            return rawTiles;
        }

        int[]? map = MaskLookupTables.GetOptifineRemap(mode);
        if (map == null || map.Length != rawTiles.Length)
        {
            return rawTiles;
        }

        var remapped = new RawBitmap[rawTiles.Length];
        for (int i = 0; i < map.Length; i++)
        {
            remapped[i] = rawTiles[map[i]];
        }
        return remapped;
    }
}
