using System.Collections.Generic;
using ConnectedTextures.Core.Runtime;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace ConnectedTextures.Mod.Commands;

internal static class ConnectedTexturesCommands
{
    internal static void Register(ICoreClientAPI capi, ConnectedTexturesModSystem modSystem)
    {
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
            .EndSubCommand();
    }

    private static TextCommandResult HandleReload(ICoreClientAPI capi, ConnectedTexturesModSystem modSystem)
    {
        capi.ShowChatMessage(Lang.Get("connectedtextures:cmd-reloading"));
        ConnectedTextureSnapshot snap = modSystem.RebuildRuntime();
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
        ConnectedTextureSnapshot snap = modSystem.CurrentSnapshot;
        return TextCommandResult.Success(Lang.Get(
            "connectedtextures:cmd-stats",
            snap.BlockCount,
            snap.RuleCount,
            snap.BakedTileCount,
            snap.DeduplicatedTileCount,
            snap.LastBakeMs.ToString("F1")));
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

        var lines = new List<string>
        {
            Lang.Get("connectedtextures:cmd-inspect-header", block.Code.ToShortString(), sel.Face.Code, entry.Rules.Length)
        };

        for (int i = 0; i < entry.Rules.Length; i++)
        {
            CompiledFaceRule rule = entry.Rules[i];
            if (ConnectedTextureResolver.TryInspectFromAccessor(snap, block, rule.SourceTextureSubId, sel.Face.Index, capi.World.BlockAccessor, sel.Position, out var info))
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
}
