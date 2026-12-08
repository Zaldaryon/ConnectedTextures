using System;
using System.Collections.Generic;
using ConnectedTextures.Api;
using ConnectedTextures.Core.Runtime;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ConnectedTextures.Mod;

internal sealed class ConnectedTexturesApiImpl : IConnectedTexturesAPI
{
    private readonly ConnectedTexturesModSystem modSystem;
    private readonly object syncLock = new();
    private readonly List<ConnectedTextureRuleSpec> registeredRules = new();
    private readonly Dictionary<string, IConnectedTexturePredicate> predicates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<System.Func<Block, bool>>> groupMatchers = new(StringComparer.OrdinalIgnoreCase);

    internal ConnectedTexturesApiImpl(ConnectedTexturesModSystem modSystem)
    {
        this.modSystem = modSystem;
    }

    public void RegisterRule(ConnectedTextureRuleSpec rule)
    {
        if (rule == null) throw new ArgumentNullException(nameof(rule));
        lock (syncLock)
        {
            registeredRules.Add(rule);
        }
    }

    public void RegisterPredicate(string predicateId, IConnectedTexturePredicate predicate)
    {
        if (string.IsNullOrWhiteSpace(predicateId)) throw new ArgumentException("Predicate id must be non-empty.", nameof(predicateId));
        if (predicate == null) throw new ArgumentNullException(nameof(predicate));
        lock (syncLock)
        {
            predicates[predicateId] = predicate;
        }
    }

    public void RegisterConnectionGroup(string groupId, System.Func<Block, bool> matcher)
    {
        if (string.IsNullOrWhiteSpace(groupId)) throw new ArgumentException("Group id must be non-empty.", nameof(groupId));
        if (matcher == null) throw new ArgumentNullException(nameof(matcher));
        lock (syncLock)
        {
            if (!groupMatchers.TryGetValue(groupId, out var list))
            {
                list = new List<System.Func<Block, bool>>(1);
                groupMatchers[groupId] = list;
            }
            list.Add(matcher);
        }
    }

    public bool TryResolveTextureSubId(
        Block block,
        int sourceTextureSubId,
        BlockFacing worldFace,
        IBlockAccessor blockAccessor,
        BlockPos pos,
        int uvRotationSteps,
        out int resolvedTextureSubId)
    {
        resolvedTextureSubId = sourceTextureSubId;
        if (block == null || worldFace == null || blockAccessor == null || pos == null)
        {
            return false;
        }

        return ConnectedTextureResolver.TryResolveFromAccessor(
            modSystem.CurrentSnapshot,
            block,
            sourceTextureSubId,
            worldFace.Index,
            blockAccessor,
            pos,
            uvRotationSteps,
            out resolvedTextureSubId);
    }

    public bool TryResolveTextureSubId(
        Block block,
        int sourceTextureSubId,
        BlockFacing worldFace,
        Block[] chunkBlocksExt,
        int extIndex3d,
        int posX,
        int posY,
        int posZ,
        int uvRotationSteps,
        out int resolvedTextureSubId)
    {
        resolvedTextureSubId = sourceTextureSubId;
        if (block == null || worldFace == null || chunkBlocksExt == null)
        {
            return false;
        }

        return ConnectedTextureResolver.TryResolveFromExt(
            modSystem.CurrentSnapshot,
            block,
            sourceTextureSubId,
            worldFace.Index,
            chunkBlocksExt,
            extIndex3d,
            posX,
            posY,
            posZ,
            uvRotationSteps,
            out resolvedTextureSubId);
    }

    public void RequestRebuild()
    {
        modSystem.RequestRebuildOnMainThread();
    }

    internal void SnapshotRegistrations(
        out List<ConnectedTextureRuleSpec> rulesOut,
        out Dictionary<string, IConnectedTexturePredicate> predicatesOut,
        out Dictionary<string, System.Func<Block, bool>> groupsOut)
    {
        lock (syncLock)
        {
            rulesOut = new List<ConnectedTextureRuleSpec>(registeredRules);
            predicatesOut = new Dictionary<string, IConnectedTexturePredicate>(predicates, StringComparer.OrdinalIgnoreCase);
            groupsOut = new Dictionary<string, System.Func<Block, bool>>(groupMatchers.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in groupMatchers)
            {
                var snapshotList = kv.Value.ToArray();
                groupsOut[kv.Key] = snapshotList.Length == 1
                    ? snapshotList[0]
                    : block =>
                    {
                        for (int i = 0; i < snapshotList.Length; i++)
                        {
                            if (snapshotList[i](block)) return true;
                        }
                        return false;
                    };
            }
        }
    }

    internal void Clear()
    {
        lock (syncLock)
        {
            registeredRules.Clear();
            predicates.Clear();
            groupMatchers.Clear();
        }
    }
}
