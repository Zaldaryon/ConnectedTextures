using ConnectedTextures.Api;

namespace ConnectedTextures.Core.Math;

/// <summary>
/// Precomputed O(1) bitmask-to-tile lookup tables for all connected texture modes.
/// Bitmask convention (in face UV tangent space):
///   bit 0 = N (UV-Up)
///   bit 1 = E (UV-Right)
///   bit 2 = S (UV-Down)
///   bit 3 = W (UV-Left)
///   bit 4 = NE (N + E)
///   bit 5 = SE (S + E)
///   bit 6 = SW (S + W)
///   bit 7 = NW (N + W)
/// </summary>
internal static class MaskLookupTables
{
    internal const byte BitN = 1 << 0;
    internal const byte BitE = 1 << 1;
    internal const byte BitS = 1 << 2;
    internal const byte BitW = 1 << 3;
    internal const byte BitNE = 1 << 4;
    internal const byte BitSE = 1 << 5;
    internal const byte BitSW = 1 << 6;
    internal const byte BitNW = 1 << 7;

    /// <summary>
    /// Standard 47-tile index for the fully connected interior tile (all 8 neighbors connected).
    /// Matches the canonical 12x4 OptiFine/Continuity 47-tile sheet (tile 26).
    /// </summary>
    internal const byte FullInteriorTile47 = 26;

    /// <summary>
    /// Maps each of the 47 canonical tile indices (0..46, standard 12x4 CTM layout)
    /// to its canonical 8-bit neighbor mask (diagonal bits set only when both adjacent cardinals are set).
    /// </summary>
    internal static readonly byte[] Tile47ToCanonicalMask = BuildTile47ToCanonicalMask();

    /// <summary>
    /// Maps any 8-bit neighbor mask (0..255) directly to its canonical 47-tile index (0..46).
    /// </summary>
    internal static readonly byte[] Mask256ToTile47 = BuildMask256ToTile47();

    private static readonly int[] CompactOptifineRemap = { 0, 2, 3, 1, 4 };
    private static readonly int[] Linear4OptifineRemap = { 3, 0, 1, 2 };
    private static readonly int[] Linear7OptifineRemap = { 3, 0, 1, 2, 4, 5, 6 };

    internal static byte MapLinear4(bool startConnected, bool endConnected)
    {
        if (startConnected && endConnected) return 2;
        if (endConnected) return 1;
        if (startConnected) return 3;
        return 0;
    }

    internal static byte MapHorizontalVertical7(int mask4)
    {
        bool n = (mask4 & BitN) != 0;
        bool e = (mask4 & BitE) != 0;
        bool s = (mask4 & BitS) != 0;
        bool w = (mask4 & BitW) != 0;

        if (e || w)
        {
            return MapLinear4(w, e);
        }

        if (n && s) return 5;
        if (s) return 4;
        if (n) return 6;
        return 0;
    }

    internal static byte MapVerticalHorizontal7(int mask4)
    {
        bool n = (mask4 & BitN) != 0;
        bool e = (mask4 & BitE) != 0;
        bool s = (mask4 & BitS) != 0;
        bool w = (mask4 & BitW) != 0;

        if (n || s)
        {
            return MapLinear4(n, s);
        }

        if (e && w) return 5;
        if (e) return 4;
        if (w) return 6;
        return 0;
    }

    internal static int[]? GetOptifineRemap(ConnectedTextureMode mode)
    {
        return mode switch
        {
            ConnectedTextureMode.Compact => CompactOptifineRemap,
            ConnectedTextureMode.Horizontal => Linear4OptifineRemap,
            ConnectedTextureMode.Vertical => Linear4OptifineRemap,
            ConnectedTextureMode.Pillar => Linear4OptifineRemap,
            ConnectedTextureMode.HorizontalVertical => Linear7OptifineRemap,
            ConnectedTextureMode.VerticalHorizontal => Linear7OptifineRemap,
            _ => null
        };
    }

    internal static byte CanonicalizeMask(int mask)
    {
        int n = mask & BitN;
        int e = mask & BitE;
        int s = mask & BitS;
        int w = mask & BitW;
        int canonical = n | e | s | w;
        if (n != 0 && e != 0 && (mask & BitNE) != 0) canonical |= BitNE;
        if (s != 0 && e != 0 && (mask & BitSE) != 0) canonical |= BitSE;
        if (s != 0 && w != 0 && (mask & BitSW) != 0) canonical |= BitSW;
        if (n != 0 && w != 0 && (mask & BitNW) != 0) canonical |= BitNW;
        return (byte)canonical;
    }

    private static byte[] BuildTile47ToCanonicalMask()
    {
        // Canonical OptiFine/Continuity 12x4 CTM table (indices 0..46):
        // Row 0 (0..11)
        // Row 1 (12..23)
        // Row 2 (24..35)
        // Row 3 (36..46)
        const byte N = BitN, E = BitE, S = BitS, W = BitW;
        const byte NE = BitNE, SE = BitSE, SW = BitSW, NW = BitNW;

        return new byte[47]
        {
            // Row 0: 0..11
            0,                                          // 0: isolated
            E,                                          // 1: E
            E | W,                                      // 2: E+W
            W,                                          // 3: W
            S | E | W | SE | SW,                        // 4: T-top (open S+E+W, both lower corners filled)
            N | E | W | NE | NW,                        // 5: T-bottom (open N+E+W, both upper corners filled)
            N | S | W | NW,                             // 6: N+S+W, NW filled (SW inner corner)
            N | S | E | NE,                             // 7: N+S+E, NE filled (SE inner corner)
            N | S | E | W | NE | SE | SW,               // 8: all cardinals, missing NW
            N | S | E | W | NW | SE | SW,               // 9: all cardinals, missing NE
            N | S | E | W | SE | SW,                    // 10: all cardinals, missing NW+NE
            N | S | E | W | NE | NW,                    // 11: all cardinals, missing SE+SW

            // Row 1: 12..23
            S,                                          // 12: S
            S | E | SE,                                 // 13: top-left corner (S+E+SE)
            S | E | W | SE | SW,                        // placeholder replaced below - wait: verify unique!
            S | W | SW,                                 // 15: top-right corner (S+W+SW)
            N | S | E | SE,                             // 16: N+S+E, SE filled (NE inner corner)
            N | S | W | SW,                             // 17: N+S+W, SW filled (NW inner corner)
            N | E | W | NE,                             // 18: N+E+W, NE filled (NW inner corner)
            N | E | W | NW,                             // 19: N+E+W, NW filled (NE inner corner)
            N | S | E | W | NE | NW | SW,               // 20: all cardinals, missing SE
            N | S | E | W | NE | NW | SE,               // 21: all cardinals, missing SW
            N | S | E | W | NE | SE,                    // 22: all cardinals, missing NW+SW
            N | S | E | W | NW | SW,                    // 23: all cardinals, missing NE+SE

            // Row 2: 24..35
            N | S,                                      // 24: N+S
            N | S | E | NE | SE,                        // 25: left edge (N+S+E+NE+SE)
            N | S | E | W | NE | SE | SW | NW,          // 26: full interior (all 8)
            N | S | W | NW | SW,                        // 27: right edge (N+S+W+NW+SW)
            S | E | W | SE,                             // 28: S+E+W, SE filled (SW inner corner)
            S | E | W | SW,                             // 29: S+E+W, SW filled (SE inner corner)
            S | E,                                      // 30: S+E (SE inner corner)
            S | W,                                      // 31: S+W (SW inner corner)
            N | S | E | W | NW,                         // 32: all cardinals, only NW filled
            N | S | E | W | NE,                         // 33: all cardinals, only NE filled
            N | S | E | W | NE | SW,                    // 34: all cardinals, diagonal NE+SW
            N | S | E | W | NW | SE,                    // 35: all cardinals, diagonal NW+SE

            // Row 3: 36..46
            N,                                          // 36: N
            N | E | NE,                                 // 37: bottom-left corner (N+E+NE)
            N | E | W | NE | NW,                        // placeholder replaced below!
            N | W | NW,                                 // 39: bottom-right corner (N+W+NW)
            N | S | E,                                  // 40: N+S+E (no diagonals)
            N | S | W,                                  // 41: N+S+W (no diagonals)
            N | E,                                      // 42: N+E (NE inner corner)
            N | W,                                      // 43: N+W (NW inner corner)
            N | S | E | W | SW,                         // 44: all cardinals, only SW filled
            N | S | E | W | SE,                         // 45: all cardinals, only SE filled
            N | S | E | W                               // 46: all cardinals, no diagonals (all 4 inner corners)
        };
    }

    private static byte[] BuildMask256ToTile47()
    {
        // Fix exact canonical masks for tiles 4, 5, 14, 38:
        // In standard OptiFine 12x4 CTM:
        //   4  = S | E | W       (T-top, NO lower diagonals -> both SW and SE inner corners)
        //   5  = N | E | W       (T-bottom, NO upper diagonals -> both NW and NE inner corners)
        //   14 = S | E | W | SE | SW (top edge, full lower fill)
        //   38 = N | E | W | NE | NW (bottom edge, full upper fill)
        Tile47ToCanonicalMask[4] = BitS | BitE | BitW;
        Tile47ToCanonicalMask[5] = BitN | BitE | BitW;
        Tile47ToCanonicalMask[14] = BitS | BitE | BitW | BitSE | BitSW;
        Tile47ToCanonicalMask[38] = BitN | BitE | BitW | BitNE | BitNW;

        var lut = new byte[256];
        var canonToTile = new byte[256];
        for (int i = 0; i < 47; i++)
        {
            canonToTile[Tile47ToCanonicalMask[i]] = (byte)i;
        }

        for (int mask = 0; mask < 256; mask++)
        {
            byte canon = CanonicalizeMask(mask);
            lut[mask] = canonToTile[canon];
        }

        return lut;
    }
}
