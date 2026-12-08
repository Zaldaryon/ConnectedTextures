using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ConnectedTextures.Api;

/// <summary>
/// Public v1 client API for programmatic ConnectedTextures integration.
/// </summary>
public interface IConnectedTexturesAPI
{
    /// <summary>
    /// Registers a connected texture rule programmatically. Persists across texture reloads.
    /// </summary>
    void RegisterRule(ConnectedTextureRuleSpec rule);

    /// <summary>
    /// Registers a named custom neighbor predicate usable from JSON via connect.predicate.
    /// </summary>
    void RegisterPredicate(string predicateId, IConnectedTexturePredicate predicate);

    /// <summary>
    /// Registers a block matcher for a named cross-mod connection group.
    /// </summary>
    void RegisterConnectionGroup(string groupId, System.Func<Block, bool> matcher);

    /// <summary>
    /// Resolves the connected texture sub-id for a block face using an IBlockAccessor (suitable for BlockEntity.OnTesselation).
    /// </summary>
    bool TryResolveTextureSubId(
        Block block,
        int sourceTextureSubId,
        BlockFacing worldFace,
        IBlockAccessor blockAccessor,
        BlockPos pos,
        int uvRotationSteps,
        out int resolvedTextureSubId);

    /// <summary>
    /// Fast zero-allocation resolution using the chunk tessellator's 34x34x34 extended block array (suitable for Block.OnJsonTesselation).
    /// </summary>
    bool TryResolveTextureSubId(
        Block block,
        int sourceTextureSubId,
        BlockFacing worldFace,
        Block[] chunkBlocksExt,
        int extIndex3d,
        int posX,
        int posY,
        int posZ,
        int uvRotationSteps,
        out int resolvedTextureSubId);

    /// <summary>
    /// Schedules rule recompilation, atlas baking, and chunk refresh on the main thread.
    /// </summary>
    void RequestRebuild();
}
