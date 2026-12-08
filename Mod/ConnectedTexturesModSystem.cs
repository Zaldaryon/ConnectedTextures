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
    private ConnectedTextureSnapshot snapshot = ConnectedTextureSnapshot.Empty;

    internal static ConnectedTexturesModSystem? ActiveInstance => Volatile.Read(ref activeInstance);

    public IConnectedTexturesAPI Api => apiImpl ?? throw new InvalidOperationException("ConnectedTexturesModSystem is not initialized on client.");

    internal ConnectedTextureSnapshot CurrentSnapshot => Volatile.Read(ref snapshot);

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
    }

    internal void OnBlockAtlasPopulatePostfix(BlockTextureAtlasManager atlasManager)
    {
        if (capi == null || atlasBaker == null)
        {
            return;
        }

        ConnectedTextureSnapshot built = atlasBaker.BakeDuringAtlasPopulation(atlasManager);
        Volatile.Write(ref snapshot, built);
    }

    internal ConnectedTextureSnapshot RebuildRuntime()
    {
        if (capi == null || atlasBaker == null)
        {
            return ConnectedTextureSnapshot.Empty;
        }

        if (capi.World is not ClientMain game || game.BlockAtlasManager == null)
        {
            return CurrentSnapshot;
        }

        ConnectedTextureSnapshot built = atlasBaker.BakeRuntime(game.BlockAtlasManager);
        Volatile.Write(ref snapshot, built);

        // Refresh inventory/handbook meshes and visible nearby chunks cleanly on the main thread
        try
        {
            game.TesselatorManager?.TesselateBlocksForInventory(game.Blocks, 0, game.Blocks.Count);
        }
        catch (Exception ex)
        {
            capi.Logger.Warning("[ConnectedTextures] Inventory mesh refresh after reload failed: {0}", ex.Message);
        }

        RefreshLoadedChunks(game);
        return built;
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
        if (game.player?.Entity == null)
        {
            return;
        }

        int pcx = (int)game.player.Entity.Pos.X / 32;
        int pcy = (int)game.player.Entity.Pos.Y / 32;
        int pcz = (int)game.player.Entity.Pos.Z / 32;
        int radius = System.Math.Max(2, ClientSettings.ViewDistance / 32);

        for (int dx = -radius; dx <= radius; dx++)
        {
            for (int dz = -radius; dz <= radius; dz++)
            {
                for (int dy = -2; dy <= 2; dy++)
                {
                    int cx = pcx + dx;
                    int cy = pcy + dy;
                    int cz = pcz + dz;
                    if (game.WorldMap.IsValidChunkPosFast(cx, cy, cz))
                    {
                        game.WorldMap.MarkChunkDirty(cx, cy, cz, priority: System.Math.Abs(dx) <= 1 && System.Math.Abs(dz) <= 1);
                    }
                }
            }
        }
    }

    public override void Dispose()
    {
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
