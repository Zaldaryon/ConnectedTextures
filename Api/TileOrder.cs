namespace ConnectedTextures.Api;

/// <summary>
/// Source sprite index ordering for multi-tile connected texture inputs.
/// </summary>
public enum TileOrder
{
    /// <summary>
    /// Native Vintage Story convention where tile 0 is always the isolated tile.
    /// </summary>
    Default,

    /// <summary>
    /// Classic CTM sprite-sheet index ordering (where tile 0 is not isolated in linear/compact sheets), remapped once at atlas load time.
    /// </summary>
    Classic
}
