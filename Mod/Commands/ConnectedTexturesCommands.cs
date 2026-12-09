using System.Collections.Generic;
using ConnectedTextures.Core.Math;
using ConnectedTextures.Core.Runtime;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.Client.NoObf;

namespace ConnectedTextures.Mod.Commands;

internal static class ConnectedTexturesCommands
{
    internal static void Register(ICoreClientAPI capi, ConnectedTexturesModSystem modSystem)
    {
        var parsers = capi.ChatCommands.Parsers;

        capi.ChatCommands.Create("ctm")
            .WithDescription(Lang.Get("connectedtextures:cmd-desc"))
            .BeginSubCommand("reload")
                .WithDescription(Lang.Get("connectedtextures:cmd-reload-desc"))
                .HandleWith(_ => HandleReload(capi, modSystem))
            .EndSubCommand()
            .BeginSubCommand("stats")
                .WithDescription(Lang.Get("connectedtextures:cmd-stats-desc"))
                .HandleWith(_ => HandleStats(modSystem))
            .EndSubCommand()
            .BeginSubCommand("inspect")
                .WithDescription(Lang.Get("connectedtextures:cmd-inspect-desc"))
                .HandleWith(_ => HandleInspect(capi, modSystem))
            .EndSubCommand()
            .BeginSubCommand("config")
                .WithDescription(Lang.Get("connectedtextures:cmd-config-desc"))
                .HandleWith(_ => HandleConfig(modSystem))
            .EndSubCommand()
            .BeginSubCommand("toggle")
                .WithDescription(Lang.Get("connectedtextures:cmd-toggle-desc"))
                .WithArgs(parsers.OptionalWord("option"))
                .HandleWith(args => HandleToggle(modSystem, args[0] as string))
            .EndSubCommand();
    }

    private static TextCommandResult HandleReload(ICoreClientAPI capi, ConnectedTexturesModSystem modSystem)
    {
        capi.ShowChatMessage(Lang.Get("connectedtextures:cmd-reloading"));
        ConnectedTextureSnapshot snap = modSystem.RebuildRuntime(reloadConfigFromDisk: true);
        if (!modSystem.CurrentConfig.Enabled)
        {
            return TextCommandResult.Success(Lang.Get("connectedtextures:cmd-disabled"));
        }

        return TextCommandResult.Success(Lang.Get(
            "connectedtextures:cmd-reloaded",
            snap.RuleCount,
            snap.BlockCount,
            snap.BakedTileCount,
            snap.DeduplicatedTileCount,
            snap.LastBakeMs.ToString("F1")));
    }

    private static TextCommandResult HandleStats(ConnectedTexturesModSystem modSystem)
    {
        if (!modSystem.CurrentConfig.Enabled)
        {
            return TextCommandResult.Success(Lang.Get("connectedtextures:cmd-disabled"));
        }

        ConnectedTextureSnapshot snap = modSystem.CurrentSnapshot;
        return TextCommandResult.Success(Lang.Get(
            "connectedtextures:cmd-stats",
            snap.BlockCount,
            snap.RuleCount,
            snap.BakedTileCount,
            snap.DeduplicatedTileCount,
            snap.LastBakeMs.ToString("F1")));
    }

    private static TextCommandResult HandleConfig(ConnectedTexturesModSystem modSystem)
    {
        ConnectedTexturesConfig cfg = modSystem.CurrentConfig;
        cfg.EnsureValid();
        VanillaPackConfig vp = cfg.VanillaPack;
        return TextCommandResult.Success(Lang.Get(
            "connectedtextures:cmd-config-status",
            cfg.Enabled ? "ON" : "OFF",
            vp.Glass ? "ON" : "OFF",
            vp.GlassSlabs ? "ON" : "OFF",
            vp.PolishedRock ? "ON" : "OFF",
            vp.PolishedRockSlabs ? "ON" : "OFF",
            vp.RivetedMetal ? "ON" : "OFF",
            vp.ConnectDifferentGlassColors ? "ON" : "OFF",
            vp.InnerSeams ? "ON" : "OFF"));
    }

    private static TextCommandResult HandleToggle(ConnectedTexturesModSystem modSystem, string? option)
    {
        if (!modSystem.TryToggleConfigOption(option, out string key, out bool newValue, out ConnectedTextureSnapshot snap))
        {
            return TextCommandResult.Error(Lang.Get(
                "connectedtextures:cmd-toggle-unknown",
                string.Join(", ", ConnectedTexturesConfig.ValidToggleKeys)));
        }

        return TextCommandResult.Success(Lang.Get(
            "connectedtextures:cmd-toggle-updated",
            key,
            newValue ? "ON" : "OFF",
            snap.RuleCount,
            snap.BlockCount,
            snap.BakedTileCount));
    }

    private static TextCommandResult HandleInspect(ICoreClientAPI capi, ConnectedTexturesModSystem modSystem)
    {
        BlockSelection? sel = capi.World?.Player?.CurrentBlockSelection;
        if (sel == null || capi.World?.BlockAccessor == null)
        {
            return TextCommandResult.Success(Lang.Get("connectedtextures:cmd-inspect-none"));
        }

        Block block = capi.World.BlockAccessor.GetBlock(sel.Position);
        if (block?.Code == null)
        {
            return TextCommandResult.Success(Lang.Get("connectedtextures:cmd-inspect-none"));
        }

        ConnectedTextureSnapshot snap = modSystem.CurrentSnapshot;
        int blockId = block.BlockId;
        CompiledBlockEntry? entry = (uint)blockId < (uint)snap.EntriesByBlockId.Length ? snap.EntriesByBlockId[blockId] : null;
        if (entry == null || entry.Rules.Length == 0)
        {
            return TextCommandResult.Success(Lang.Get("connectedtextures:cmd-inspect-no-rules", block.Code.ToShortString()));
        }

        int uvRot = EstimateInspectUvRotation(capi, block, sel.Face.Index);

        var lines = new List<string>
        {
            Lang.Get("connectedtextures:cmd-inspect-header", block.Code.ToShortString(), sel.Face.Code, entry.Rules.Length)
        };

        for (int i = 0; i < entry.Rules.Length; i++)
        {
            CompiledFaceRule rule = entry.Rules[i];
            if (ConnectedTextureResolver.TryInspectFromAccessor(
                    snap,
                    block,
                    rule.SourceTextureSubId,
                    sel.Face.Index,
                    capi.World.BlockAccessor,
                    sel.Position,
                    out var info,
                    uvRot))
            {
                lines.Add(Lang.Get(
                    "connectedtextures:cmd-inspect-rule",
                    info.Rule.Mode.ToString(),
                    info.Rule.SourceTextureSubId,
                    info.Mask,
                    info.TileIndex,
                    info.ResolvedSubId));
            }
        }

        return TextCommandResult.Success(string.Join("\n", lines));
    }

    private static int EstimateInspectUvRotation(ICoreClientAPI capi, Block block, int worldFace)
    {
        if (block.DrawType != EnumDrawType.JSON && block.DrawType != EnumDrawType.JSONAndSnowLayer && block.DrawType != EnumDrawType.JSONAndWater)
        {
            return 0;
        }

        if (capi.World is not ClientMain game || game.TesselatorManager == null)
        {
            return 0;
        }

        MeshData? mesh = game.TesselatorManager.GetDefaultBlockMesh(block);
        return EstimateInspectUvRotationFromMesh(mesh, worldFace);
    }

    internal static int EstimateInspectUvRotationFromMesh(MeshData? mesh, int worldFace)
    {
        if (mesh == null || mesh.xyz == null || mesh.Uv == null || mesh.XyzFaces == null || mesh.XyzFacesCount <= 0)
        {
            return 0;
        }

        int vpf = mesh.VerticesPerFace;
        if (vpf < 3)
        {
            return 0;
        }

        int faceCount = System.Math.Min(mesh.XyzFacesCount, mesh.XyzFaces.Length);
        int targetFlag = worldFace + 1;
        float[]? normalScratch = null;

        for (int f = 0; f < faceCount; f++)
        {
            int meshFaceFlag = mesh.XyzFaces[f];
            bool matchesFace = meshFaceFlag == targetFlag;

            // Non-boundary and rotated faces (such as slab-down top faces or vertical glass slabs)
            // have XyzFaces[f] == 0; infer their cardinal face from packed vertex normals just like ConnectedJsonHooks.
            if (!matchesFace && meshFaceFlag == 0 && mesh.Flags != null)
            {
                int flagIdx = f * vpf;
                if ((uint)flagIdx < (uint)mesh.Flags.Length)
                {
                    normalScratch ??= new float[3];
                    VertexFlags.UnpackNormal(mesh.Flags[flagIdx], normalScratch);
                    matchesFace = InferFaceFromNormal(normalScratch[0], normalScratch[1], normalScratch[2]) == worldFace;
                }
            }

            if (matchesFace && FaceTangentTable.TryMatchUvRotationFromQuad(worldFace, mesh.xyz, mesh.Uv, f, vpf, null, out int rot))
            {
                return rot;
            }
        }

        return 0;
    }

    private static int InferFaceFromNormal(float nx, float ny, float nz)
    {
        float ax = System.Math.Abs(nx);
        float ay = System.Math.Abs(ny);
        float az = System.Math.Abs(nz);
        if (ay >= ax && ay >= az) return ny >= 0f ? Vintagestory.API.MathTools.BlockFacing.UP.Index : Vintagestory.API.MathTools.BlockFacing.DOWN.Index;
        if (ax >= az) return nx >= 0f ? Vintagestory.API.MathTools.BlockFacing.EAST.Index : Vintagestory.API.MathTools.BlockFacing.WEST.Index;
        return nz >= 0f ? Vintagestory.API.MathTools.BlockFacing.SOUTH.Index : Vintagestory.API.MathTools.BlockFacing.NORTH.Index;
    }
}
