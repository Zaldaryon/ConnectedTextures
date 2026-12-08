using ConnectedTextures.Api;
using Vintagestory.API.MathTools;

namespace ConnectedTextures.Core.Runtime;

internal sealed class CompiledFaceRule
{
    internal ConnectedTextureMode Mode { get; }
    internal int SourceTextureSubId { get; }
    internal byte FaceMask { get; }
    internal bool InnerSeams { get; }
    internal int[] TileSubIds { get; }
    internal int RepeatWidth { get; }
    internal int RepeatHeight { get; }
    internal int[]? CumulativeWeights { get; }
    internal int TotalWeight { get; }
    internal ConnectMatchKind MatchKind { get; }
    internal BlockIdBitset? ConnectBitset { get; }
    internal IConnectedTexturePredicate? CustomPredicate { get; }
    internal BlockIdBitset? OverlaySourceBitset { get; }
    internal EnumAxis PillarAxis { get; }
    internal bool CollapsedTo16 { get; }

    internal CompiledFaceRule(
        ConnectedTextureMode mode,
        int sourceTextureSubId,
        byte faceMask,
        bool innerSeams,
        int[] tileSubIds,
        int repeatWidth,
        int repeatHeight,
        int[]? cumulativeWeights,
        ConnectMatchKind matchKind,
        BlockIdBitset? connectBitset,
        IConnectedTexturePredicate? customPredicate,
        BlockIdBitset? overlaySourceBitset,
        EnumAxis pillarAxis,
        bool collapsedTo16)
    {
        Mode = mode;
        SourceTextureSubId = sourceTextureSubId;
        FaceMask = faceMask;
        InnerSeams = innerSeams;
        TileSubIds = tileSubIds;
        RepeatWidth = repeatWidth;
        RepeatHeight = repeatHeight;
        CumulativeWeights = cumulativeWeights;
        TotalWeight = (cumulativeWeights != null && cumulativeWeights.Length > 0)
            ? cumulativeWeights[cumulativeWeights.Length - 1]
            : 0;
        MatchKind = matchKind;
        ConnectBitset = connectBitset;
        CustomPredicate = customPredicate;
        OverlaySourceBitset = overlaySourceBitset;
        PillarAxis = pillarAxis;
        CollapsedTo16 = collapsedTo16;
    }
}
