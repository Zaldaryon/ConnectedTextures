using System;
using System.Threading;
using ConnectedTextures.Api;
using ConnectedTextures.Core.Runtime;
using ConnectedTextures.Mod.Commands;
using ConnectedTextures.Mod.HarmonyPatches;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;

namespace ConnectedTextures.Mod;

public class ConnectedTexturesModSystem : ModSystem
{
    internal const string HarmonyId = "zaldaryon.connectedtextures";

    private static ConnectedTexturesModSystem? activeInstance;

    private ICoreClientAPI? capi;
    private Harmony? harmony;
    private ConnectedTexturesApiImpl? apiImpl;
    private AtlasBaker? atlasBaker;
    private ConnectedTexturesConfig config = new();
    private ConnectedTextureSnapshot snapshot = ConnectedTextureSnapshot.Empty;

    internal static ConnectedTexturesModSystem? ActiveInstance => Volatile.Read(ref activeInstance);

    public IConnectedTexturesAPI Api => apiImpl ?? throw new InvalidOperationException("ConnectedTexturesModSystem is not initialized on client.");

    internal ConnectedTextureSnapshot CurrentSnapshot => Volatile.Read(ref snapshot);

    internal ConnectedTexturesConfig CurrentConfig => config;

    public override bool ShouldLoad(EnumAppSide forSide)
    {
        return forSide == EnumAppSide.Client;
    }

    public override void StartPre(ICoreAPI api)
    {
        if (api is not ICoreClientAPI clientApi)
        {
            return;
        }

        capi = clientApi;
        config = ConnectedTexturesConfig.LoadOrCreate(clientApi);
        apiImpl = new ConnectedTexturesApiImpl(this);
        atlasBaker = new AtlasBaker(clientApi, apiImpl);
        Volatile.Write(ref snapshot, ConnectedTextureSnapshot.Empty);
        Volatile.Write(ref activeInstance, this);

        harmony = new Harmony(HarmonyId);
        HarmonyPatchRegistry.PatchAll(harmony, clientApi.Logger);
    }

    public override void StartClientSide(ICoreClientAPI api)
    {
        ConnectedTexturesCommands.Register(api, this);
        api.Event.ReloadTextures += OnVanillaReloadTextures;
    }

    private void OnVanillaReloadTextures()
    {
        RebuildRuntime(reloadConfigFromDisk: true);
    }

    internal void OnBlockAtlasPopulatePostfix(BlockTextureAtlasManager atlasManager)
    {
        if (capi == null || atlasBaker == null)
        {
            return;
        }

        ConnectedTextureSnapshot built = atlasBaker.BakeDuringAtlasPopulation(atlasManager, config);
        Volatile.Write(ref snapshot, built);
    }

    internal ConnectedTextureSnapshot RebuildRuntime(bool reloadConfigFromDisk = false)
    {
        if (capi == null || atlasBaker == null)
        {
            return ConnectedTextureSnapshot.Empty;
        }

        if (reloadConfigFromDisk)
        {
            config = ConnectedTexturesConfig.LoadOrCreate(capi);
        }

        if (capi.World is not ClientMain game || game.BlockAtlasManager == null)
        {
            return CurrentSnapshot;
        }

        ConnectedTextureSnapshot built = atlasBaker.BakeRuntime(game.BlockAtlasManager, config);
        Volatile.Write(ref snapshot, built);

        // Refresh all inventory/handbook meshes to completion (vanilla pauses every 60ms)
        try
        {
            var tm = game.TesselatorManager;
            if (tm != null && game.Blocks != null)
            {
                int total = game.Blocks.Count;
                int offset = 0;
                while (offset < total)
                {
                    int next = tm.TesselateBlocksForInventory(game.Blocks, offset, total);
                    if (next <= offset)
                    {
                        break;
                    }
                    offset = next;
                }
            }
        }
        catch (Exception ex)
        {
            capi.Logger.Warning("[ConnectedTextures] Inventory mesh refresh after reload failed: {0}", ex.Message);
        }

        RefreshLoadedChunks(game);
        return built;
    }

    internal bool TryToggleConfigOption(string? optionName, out string normalizedKey, out bool newValue, out ConnectedTextureSnapshot rebuiltSnapshot)
    {
        rebuiltSnapshot = CurrentSnapshot;
        if (!config.TryToggleOption(optionName, out normalizedKey, out newValue))
        {
            return false;
        }

        if (capi != null)
        {
            ConnectedTexturesConfig.SaveSafe(capi, config);
        }

        rebuiltSnapshot = RebuildRuntime(reloadConfigFromDisk: false);
        return true;
    }

    internal void RequestRebuildOnMainThread()
    {
        capi?.Event.EnqueueMainThreadTask(() =>
        {
            RebuildRuntime();
        }, "connectedtextures-rebuild");
    }

    private static void RefreshLoadedChunks(ClientMain game)
    {
        ClientWorldMap? worldMap = game.WorldMap;
        if (worldMap == null)
        {
            return;
        }

        var chunks = VintagestoryInternals.ClientWorldMapChunks(worldMap);
        object chunksLock = VintagestoryInternals.ClientWorldMapChunksLock(worldMap);
        if (chunks == null || chunksLock == null)
        {
            return;
        }

        long[] keys;
        lock (chunksLock)
        {
            if (chunks.Count == 0)
            {
                return;
            }
            keys = new long[chunks.Count];
            chunks.Keys.CopyTo(keys, 0);
        }

        long mulX = worldMap.index3dMulX;
        long mulZ = worldMap.index3dMulZ;
        if (mulX <= 0 || mulZ <= 0)
        {
            return;
        }

        // Exact inverse of MapUtil.Index3dL(x, y, z, mulX, mulZ) = (y * mulZ + z) * mulX + x
        for (int i = 0; i < keys.Length; i++)
        {
            long key = keys[i];
            int cx = (int)(key % mulX);
            long rem = key / mulX;
            int cz = (int)(rem % mulZ);
            int cy = (int)(rem / mulZ);
            worldMap.MarkChunkDirty(cx, cy, cz, priority: false, sunRelight: false, null, fireEvent: false);
        }
    }

    public override void Dispose()
    {
        if (capi != null)
        {
            capi.Event.ReloadTextures -= OnVanillaReloadTextures;
            atlasBaker?.RestoreAllInventoryTextures(capi.World?.Blocks);
        }

        if (ReferenceEquals(Volatile.Read(ref activeInstance), this))
        {
            Volatile.Write(ref activeInstance, null);
        }

        Volatile.Write(ref snapshot, ConnectedTextureSnapshot.Empty);

        if (harmony != null)
        {
            harmony.UnpatchAll(HarmonyId);
            harmony = null;
        }

        apiImpl?.Clear();
        atlasBaker = null;
        apiImpl = null;
        capi = null;

        base.Dispose();
    }
}
