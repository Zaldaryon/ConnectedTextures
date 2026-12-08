using Vintagestory.Client.NoObf;

namespace ConnectedTextures.Mod.HarmonyPatches;

internal static class AtlasPopulationPatch
{
    internal static void Postfix(TextureAtlasManager __instance)
    {
        if (__instance is not BlockTextureAtlasManager blockAtlas)
        {
            return;
        }

        ConnectedTexturesModSystem.ActiveInstance?.OnBlockAtlasPopulatePostfix(blockAtlas);
    }
}
