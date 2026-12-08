using Vintagestory.API.Common;

namespace ConnectedTextures.Mod;

public class ConnectedTexturesModSystem : ModSystem
{
    public override bool ShouldLoad(EnumAppSide forSide)
    {
        return forSide == EnumAppSide.Client;
    }
}
