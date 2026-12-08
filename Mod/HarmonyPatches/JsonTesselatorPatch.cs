using ConnectedTextures.Core.Runtime;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;

namespace ConnectedTextures.Mod.HarmonyPatches;

internal static class JsonTesselatorPatch
{
    internal static void Prefix(
        TCTCache vars,
        ref IJsonTesselatorHooks? hooks,
        out ConnectedJsonHooks? __state)
    {
        __state = null;
        ConnectedTexturesModSystem? mod = ConnectedTexturesModSystem.ActiveInstance;
        if (mod == null || vars == null || vars.IsDecorOnJson)
        {
            return;
        }

        ConnectedTextureSnapshot snapshot = mod.CurrentSnapshot;
        int blockId = vars.blockId;
        CompiledBlockEntry?[] entries = snapshot.EntriesByBlockId;
        if ((uint)blockId >= (uint)entries.Length || entries[blockId] == null)
        {
            return;
        }

        ConnectedJsonHooks activeHook = ConnectedJsonHooks.Acquire(snapshot, hooks);
        hooks = activeHook;
        __state = activeHook;
    }

    internal static void Finalizer(ConnectedJsonHooks? __state)
    {
        __state?.Release();
    }
}
