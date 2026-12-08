using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ConnectedTextures.Api;

/// <summary>
/// Custom thread-safe, zero-allocation neighbor predicate invoked during chunk tessellation.
/// </summary>
public interface IConnectedTexturePredicate
{
    bool CanConnect(Block self, Block neighbor, BlockFacing worldFace);
}
