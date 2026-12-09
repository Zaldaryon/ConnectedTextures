using System;

namespace ConnectedTextures.Core.Runtime;

/// <summary>
/// Immutable compiled rule snapshot published atomically on the main thread and read lock-free on the tessellation thread.
/// </summary>
internal sealed class ConnectedTextureSnapshot
{
    internal static readonly ConnectedTextureSnapshot Empty = new(
        Array.Empty<CompiledBlockEntry?>(),
        0, 0, 0, 0, 0.0, false);

    internal CompiledBlockEntry?[] EntriesByBlockId { get; }
    internal int BlockCount { get; }
    internal int RuleCount { get; }
    internal int BakedTileCount { get; }
    internal int DeduplicatedTileCount { get; }
    internal double LastBakeMs { get; }
    internal bool HasDiagonalRules { get; }
    internal uint[]? FaceFootprints { get; }

    internal ConnectedTextureSnapshot(
        CompiledBlockEntry?[] entriesByBlockId,
        int blockCount,
        int ruleCount,
        int bakedTileCount,
        int deduplicatedTileCount,
        double lastBakeMs,
        bool hasDiagonalRules,
        uint[]? faceFootprints = null)
    {
        EntriesByBlockId = entriesByBlockId;
        BlockCount = blockCount;
        RuleCount = ruleCount;
        BakedTileCount = bakedTileCount;
        DeduplicatedTileCount = deduplicatedTileCount;
        LastBakeMs = lastBakeMs;
        HasDiagonalRules = hasDiagonalRules;
        FaceFootprints = faceFootprints;
    }
}
