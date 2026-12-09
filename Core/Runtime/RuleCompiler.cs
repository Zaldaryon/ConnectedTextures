using System;
using System.Collections.Generic;
using ConnectedTextures.Api;
using ConnectedTextures.Core.Math;
using ConnectedTextures.Core.Schema;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

namespace ConnectedTextures.Core.Runtime;

internal sealed class ResolvedBlockRuleBinding
{
    internal Block Block { get; }
    internal ConnectedTextureRuleSpec Rule { get; }
    internal string TextureSlot { get; }
    internal byte FaceMask { get; }
    internal EnumAxis PillarAxis { get; }
    internal ConnectMatchKind MatchKind { get; }
    internal BlockIdBitset? ConnectBitset { get; }
    internal IConnectedTexturePredicate? CustomPredicate { get; }
    internal BlockIdBitset? OverlaySourceBitset { get; }

    internal ResolvedBlockRuleBinding(
        Block block,
        ConnectedTextureRuleSpec rule,
        string textureSlot,
        byte faceMask,
        EnumAxis pillarAxis,
        ConnectMatchKind matchKind,
        BlockIdBitset? connectBitset,
        IConnectedTexturePredicate? customPredicate,
        BlockIdBitset? overlaySourceBitset)
    {
        Block = block;
        Rule = rule;
        TextureSlot = textureSlot;
        FaceMask = faceMask;
        PillarAxis = pillarAxis;
        MatchKind = matchKind;
        ConnectBitset = connectBitset;
        CustomPredicate = customPredicate;
        OverlaySourceBitset = overlaySourceBitset;
    }
}

/// <summary>
/// Compiles raw declarative rules into per-block winning bindings and dense O(1) BlockIdBitsets.
/// </summary>
internal static class RuleCompiler
{
    internal static IReadOnlyList<ResolvedBlockRuleBinding> ResolveWinningRules(
        IList<Block> blocks,
        IReadOnlyList<ConnectedTextureRuleSpec> allRules,
        IReadOnlyDictionary<string, System.Func<Block, bool>> apiGroupMatchers,
        IReadOnlyDictionary<string, IConnectedTexturePredicate> customPredicates,
        Action<string> logWarning,
        ITagRegistry<TagSet>? tagRegistry = null)
    {
        if (blocks.Count == 0 || allRules.Count == 0)
        {
            return Array.Empty<ResolvedBlockRuleBinding>();
        }

        int maxBlockId = 0;
        for (int i = 0; i < blocks.Count; i++)
        {
            Block? b = blocks[i];
            if (b != null && b.BlockId > maxBlockId)
            {
                maxBlockId = b.BlockId;
            }
        }
        int blockCapacity = maxBlockId + 1;

        // 1. Sort rules deterministically by Priority ascending (later/higher priority wins)
        var indexed = new List<(ConnectedTextureRuleSpec rule, int order)>(allRules.Count);
        for (int i = 0; i < allRules.Count; i++)
        {
            if (allRules[i] != null)
            {
                indexed.Add((allRules[i], i));
            }
        }
        indexed.Sort((a, b) =>
        {
            int cmp = a.rule.Priority.CompareTo(b.rule.Priority);
            return cmp != 0 ? cmp : a.order.CompareTo(b.order);
        });

        // 2. Build cross-mod connection group bitsets from:
        //    (a) block.Attributes["connectedTextureGroup"]
        //    (b) rule.ConnectGroup for rules matching a block
        //    (c) API RegisterConnectionGroup matchers
        var groupBitsets = new Dictionary<string, BlockIdBitset>(StringComparer.OrdinalIgnoreCase);

        BlockIdBitset GetOrCreateGroup(string groupName)
        {
            if (!groupBitsets.TryGetValue(groupName, out var bs))
            {
                bs = new BlockIdBitset(blockCapacity);
                groupBitsets[groupName] = bs;
            }
            return bs;
        }

        for (int i = 0; i < blocks.Count; i++)
        {
            Block? b = blocks[i];
            if (b?.Code == null) continue;

            string? attrGroup = b.Attributes?["connectedTextureGroup"]?.AsString();
            if (!string.IsNullOrWhiteSpace(attrGroup))
            {
                GetOrCreateGroup(attrGroup).Set(b.BlockId);
            }
        }

        foreach (var kv in apiGroupMatchers)
        {
            var bs = GetOrCreateGroup(kv.Key);
            for (int i = 0; i < blocks.Count; i++)
            {
                Block? b = blocks[i];
                if (b?.Code != null && kv.Value(b))
                {
                    bs.Set(b.BlockId);
                }
            }
        }

        // 3. Resolve winning rule per (blockId, concreteTextureSlot, faceIndex 0..5).
        // Wildcard slots ("*" or "all") expand across the block's actual texture slot keys so that
        // higher-priority slot-specific rules or "disable": true overrides cleanly suppress wildcard rules.
        var winnersByBlockSlotFace = new Dictionary<(int blockId, string slot), ConnectedTextureRuleSpec?[]>();
        var slotKeysScratch = new List<string>(8);

        foreach (var (rule, _) in indexed)
        {
            for (int i = 0; i < blocks.Count; i++)
            {
                Block? block = blocks[i];
                if (block?.Code == null) continue;
                if (!MatchesBlockPatterns(block.Code, rule.Targets, rule.Exclude)) continue;

                if (!string.IsNullOrWhiteSpace(rule.ConnectGroup))
                {
                    GetOrCreateGroup(rule.ConnectGroup!).Set(block.BlockId);
                }

                EnumAxis axis = rule.Mode == ConnectedTextureMode.Pillar
                    ? FaceTangentTable.InferPillarAxis(rule.Axis, block.Code.ToShortString(), block.Variant)
                    : EnumAxis.Y;

                byte faceMask = (rule.Mode == ConnectedTextureMode.Pillar && rule.FaceMask == 0)
                    ? FaceTangentTable.GetPillarSideFaceMask(axis)
                    : (rule.FaceMask == 0 ? RuleJsonParser.AllFacesMask : rule.FaceMask);

                ResolveTargetSlotKeys(block, rule.TextureSlot, slotKeysScratch);
                for (int s = 0; s < slotKeysScratch.Count; s++)
                {
                    var key = (block.BlockId, slotKeysScratch[s]);
                    if (!winnersByBlockSlotFace.TryGetValue(key, out var faceWinners))
                    {
                        faceWinners = new ConnectedTextureRuleSpec?[6];
                        winnersByBlockSlotFace[key] = faceWinners;
                    }

                    for (int f = 0; f < 6; f++)
                    {
                        if ((faceMask & (1 << f)) != 0)
                        {
                            faceWinners[f] = rule.Disable ? null : rule;
                        }
                    }
                }
            }
        }

        // 4. Materialize deduplicated bindings (group faces sharing the same winning rule on the same block+slot)
        var blockById = new Block?[blockCapacity];
        for (int i = 0; i < blocks.Count; i++)
        {
            Block? b = blocks[i];
            if (b != null && (uint)b.BlockId < (uint)blockCapacity)
            {
                blockById[b.BlockId] = b;
            }
        }

        var results = new List<ResolvedBlockRuleBinding>();
        var baseCodeCache = new Dictionary<string, BlockIdBitset>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in winnersByBlockSlotFace)
        {
            Block? block = blockById[kv.Key.blockId];
            if (block?.Code == null) continue;

            var ruleFaceMasks = new Dictionary<ConnectedTextureRuleSpec, byte>();
            for (int f = 0; f < 6; f++)
            {
                ConnectedTextureRuleSpec? r = kv.Value[f];
                if (r == null) continue;
                ruleFaceMasks.TryGetValue(r, out byte existing);
                ruleFaceMasks[r] = (byte)(existing | (1 << f));
            }

            foreach (var rkv in ruleFaceMasks)
            {
                ConnectedTextureRuleSpec expanded = ExpandRuleForBlock(rkv.Key, block);
                EnumAxis axis = expanded.Mode == ConnectedTextureMode.Pillar
                    ? FaceTangentTable.InferPillarAxis(expanded.Axis, block.Code.ToShortString(), block.Variant)
                    : EnumAxis.Y;

                CompilePredicate(
                    expanded.Connect,
                    block,
                    blocks,
                    blockCapacity,
                    groupBitsets,
                    baseCodeCache,
                    customPredicates,
                    tagRegistry,
                    expanded.Source,
                    logWarning,
                    out var matchKind,
                    out var connectBits,
                    out var customPred);

                BlockIdBitset? overlaySourceBits = null;
                if (expanded.Mode == ConnectedTextureMode.Overlay && expanded.OverlaySource != null)
                {
                    CompilePredicate(
                        expanded.OverlaySource,
                        block,
                        blocks,
                        blockCapacity,
                        groupBitsets,
                        baseCodeCache,
                        customPredicates,
                        tagRegistry,
                        expanded.Source,
                        logWarning,
                        out var ovKind,
                        out overlaySourceBits,
                        out var ovCustomPred);

                    if (ovCustomPred != null)
                    {
                        logWarning($"[ConnectedTextures] Rule '{expanded.Source}': custom predicate is not supported in overlaySource; use match/group/tag/attribute/sameBaseCode/sameMaterial.");
                    }

                    if (overlaySourceBits == null)
                    {
                        overlaySourceBits = MaterializeSimplePredicateBitset(ovKind, block, blocks, blockCapacity);
                    }
                }

                results.Add(new ResolvedBlockRuleBinding(
                    block,
                    expanded,
                    kv.Key.slot,
                    rkv.Value,
                    axis,
                    matchKind,
                    connectBits,
                    customPred,
                    overlaySourceBits));
            }
        }

        return results;
    }

    internal static bool ModeNeedsDiagonalDirty(ConnectedTextureMode mode, bool collapsedTo16)
    {
        if (collapsedTo16) return false;
        return mode == ConnectedTextureMode.Border
            || mode == ConnectedTextureMode.Compact
            || mode == ConnectedTextureMode.Full
            || mode == ConnectedTextureMode.Overlay;
    }

    private static ConnectedTextureRuleSpec ExpandRuleForBlock(ConnectedTextureRuleSpec rule, Block block)
    {
        var variant = block.Variant;
        if (variant == null || variant.Count == 0)
        {
            return rule;
        }

        bool needsExpand = HasPlaceholder(rule.Overlay)
            || HasPlaceholder(rule.Tiles)
            || HasPlaceholder(rule.Tile)
            || HasPlaceholder(rule.Base)
            || HasPlaceholder(rule.ConnectGroup)
            || HasPlaceholderInArray(rule.BaseFallbacks)
            || HasPlaceholderInArray(rule.TileList)
            || HasPlaceholderInPredicate(rule.Connect)
            || HasPlaceholderInPredicate(rule.OverlaySource);
        if (!needsExpand)
        {
            return rule;
        }

        return new ConnectedTextureRuleSpec
        {
            Source = rule.Source,
            Targets = rule.Targets,
            Exclude = rule.Exclude,
            TextureSlot = rule.TextureSlot,
            Mode = rule.Mode,
            TileOrder = rule.TileOrder,
            Base = rule.Base != null ? RuleJsonParser.ExpandPlaceholders(rule.Base, variant) : null,
            BaseFallbacks = ExpandArray(rule.BaseFallbacks, variant),
            Overlay = rule.Overlay != null ? RuleJsonParser.ExpandPlaceholders(rule.Overlay, variant) : null,
            Tiles = rule.Tiles != null ? RuleJsonParser.ExpandPlaceholders(rule.Tiles, variant) : null,
            TileList = ExpandArray(rule.TileList, variant),
            Tile = rule.Tile != null ? RuleJsonParser.ExpandPlaceholders(rule.Tile, variant) : null,
            BlendMode = rule.BlendMode,
            ReplaceBase = rule.ReplaceBase,
            SeamlessBase = rule.SeamlessBase,
            PreserveAlternates = rule.PreserveAlternates,
            FaceMask = rule.FaceMask,
            Connect = ExpandPredicate(rule.Connect, variant)!,
            ConnectGroup = rule.ConnectGroup != null ? RuleJsonParser.ExpandPlaceholders(rule.ConnectGroup, variant) : null,
            OverlaySource = ExpandPredicate(rule.OverlaySource, variant),
            Axis = rule.Axis,
            RepeatWidth = rule.RepeatWidth,
            RepeatHeight = rule.RepeatHeight,
            Weights = rule.Weights,
            Priority = rule.Priority,
            Disable = rule.Disable,
            PackCategory = rule.PackCategory,
            PackCondition = rule.PackCondition
        };
    }

    private static bool HasPlaceholder(string? value)
    {
        return !string.IsNullOrEmpty(value) && value.IndexOf('{') >= 0;
    }

    private static bool HasPlaceholderInArray(string[]? values)
    {
        if (values == null) return false;
        for (int i = 0; i < values.Length; i++)
        {
            if (HasPlaceholder(values[i])) return true;
        }
        return false;
    }

    private static bool HasPlaceholderInPredicate(ConnectPredicateSpec? spec)
    {
        if (spec == null) return false;
        return HasPlaceholder(spec.Group)
            || HasPlaceholderInArray(spec.Match)
            || HasPlaceholderInArray(spec.Exclude);
    }

    private static string[]? ExpandArray(string[]? values, IDictionary<string, string> variant)
    {
        if (values == null) return null;
        if (!HasPlaceholderInArray(values)) return values;
        var expanded = new string[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            expanded[i] = RuleJsonParser.ExpandPlaceholders(values[i], variant);
        }
        return expanded;
    }

    private static ConnectPredicateSpec? ExpandPredicate(ConnectPredicateSpec? spec, IDictionary<string, string> variant)
    {
        if (spec == null || !HasPlaceholderInPredicate(spec))
        {
            return spec;
        }

        return new ConnectPredicateSpec
        {
            Kind = spec.Kind,
            Match = ExpandArray(spec.Match, variant) ?? Array.Empty<string>(),
            Exclude = ExpandArray(spec.Exclude, variant) ?? Array.Empty<string>(),
            Group = spec.Group != null ? RuleJsonParser.ExpandPlaceholders(spec.Group, variant) : null,
            Tag = spec.Tag,
            AttributeKey = spec.AttributeKey,
            AttributeValue = spec.AttributeValue,
            PredicateId = spec.PredicateId,
            InnerSeams = spec.InnerSeams
        };
    }

    private static void CompilePredicate(
        ConnectPredicateSpec spec,
        Block self,
        IList<Block> blocks,
        int blockCapacity,
        Dictionary<string, BlockIdBitset> groupBitsets,
        Dictionary<string, BlockIdBitset> baseCodeCache,
        IReadOnlyDictionary<string, IConnectedTexturePredicate> customPredicates,
        ITagRegistry<TagSet>? tagRegistry,
        string source,
        Action<string> logWarning,
        out ConnectMatchKind matchKind,
        out BlockIdBitset? bitset,
        out IConnectedTexturePredicate? customPredicate)
    {
        matchKind = spec.Kind;
        bitset = null;
        customPredicate = null;

        switch (spec.Kind)
        {
            case ConnectMatchKind.SameBlock:
            case ConnectMatchKind.SameMaterial:
                return;

            case ConnectMatchKind.SameBaseCode:
            {
                string prefix = $"{self.Code.Domain}:{self.FirstCodePart()}";
                if (!baseCodeCache.TryGetValue(prefix, out var cached))
                {
                    cached = new BlockIdBitset(blockCapacity);
                    for (int i = 0; i < blocks.Count; i++)
                    {
                        Block? b = blocks[i];
                        if (b?.Code != null && b.Code.Domain == self.Code.Domain && b.FirstCodePart() == self.FirstCodePart())
                        {
                            cached.Set(b.BlockId);
                        }
                    }
                    baseCodeCache[prefix] = cached;
                }
                bitset = cached;
                return;
            }

            case ConnectMatchKind.CustomPredicate:
            {
                if (!string.IsNullOrWhiteSpace(spec.PredicateId) && customPredicates.TryGetValue(spec.PredicateId!, out var pred))
                {
                    customPredicate = pred;
                }
                else
                {
                    logWarning($"[ConnectedTextures] Rule '{source}' references unregistered predicate '{spec.PredicateId}'; falling back to sameBlock.");
                    matchKind = ConnectMatchKind.SameBlock;
                }
                return;
            }

            case ConnectMatchKind.Composite:
            {
                var bits = new BlockIdBitset(blockCapacity);

                bool hasGroup = !string.IsNullOrWhiteSpace(spec.Group);
                BlockIdBitset? groupBits = null;
                if (hasGroup)
                {
                    groupBitsets.TryGetValue(spec.Group!, out groupBits);
                }

                bool hasResolvedTag = false;
                TagSet resolvedTagSet = TagSet.Empty;
                if (!string.IsNullOrWhiteSpace(spec.Tag) && tagRegistry != null)
                {
                    if (tagRegistry.TryCreateTagSet(out TagSet ts, new[] { spec.Tag! }) == TagRegistryError.None)
                    {
                        resolvedTagSet = ts;
                        hasResolvedTag = true;
                    }
                }

                bool hasMatch = spec.Match != null && spec.Match.Length > 0;
                bool hasAttr = !string.IsNullOrWhiteSpace(spec.AttributeKey);

                for (int i = 0; i < blocks.Count; i++)
                {
                    Block? b = blocks[i];
                    if (b?.Code == null) continue;

                    bool included = false;
                    if (hasMatch && MatchesAnyPattern(b.Code, spec.Match!))
                    {
                        included = true;
                    }
                    if (!included && groupBits != null && groupBits.Contains(b.BlockId))
                    {
                        included = true;
                    }
                    if (!included && hasResolvedTag && b.Tags.Overlaps(in resolvedTagSet))
                    {
                        included = true;
                    }
                    if (!included && hasAttr && b.Attributes != null && b.Attributes.KeyExists(spec.AttributeKey!))
                    {
                        if (string.IsNullOrEmpty(spec.AttributeValue))
                        {
                            included = true;
                        }
                        else
                        {
                            string? val = b.Attributes[spec.AttributeKey!]?.AsString();
                            if (string.Equals(val, spec.AttributeValue, StringComparison.OrdinalIgnoreCase))
                            {
                                included = true;
                            }
                        }
                    }

                    if (included && (spec.Exclude == null || spec.Exclude.Length == 0 || !MatchesAnyPattern(b.Code, spec.Exclude)))
                    {
                        bits.Set(b.BlockId);
                    }
                }

                bitset = bits;
                return;
            }
        }
    }

    private static void ResolveTargetSlotKeys(Block block, string requestedSlot, List<string> output)
    {
        output.Clear();
        bool isWildcard = string.IsNullOrWhiteSpace(requestedSlot)
            || requestedSlot == "*"
            || requestedSlot.Equals("all", StringComparison.OrdinalIgnoreCase);

        if (block.Textures != null && block.Textures.Count > 0)
        {
            if (isWildcard)
            {
                foreach (var kv in block.Textures)
                {
                    if (kv.Value != null)
                    {
                        output.Add(kv.Key);
                    }
                }
                return;
            }

            if (block.Textures.ContainsKey(requestedSlot))
            {
                output.Add(requestedSlot);
                return;
            }

            foreach (var kv in block.Textures)
            {
                if (kv.Key.Equals(requestedSlot, StringComparison.OrdinalIgnoreCase))
                {
                    output.Add(kv.Key);
                    return;
                }
            }
            return;
        }

        // Fallback when block.Textures is not populated (e.g. lightweight unit tests)
        output.Add(isWildcard ? "*" : requestedSlot);
    }

    private static BlockIdBitset MaterializeSimplePredicateBitset(ConnectMatchKind kind, Block self, IList<Block> blocks, int blockCapacity)
    {
        var bits = new BlockIdBitset(blockCapacity);
        if (kind == ConnectMatchKind.SameBlock)
        {
            bits.Set(self.BlockId);
        }
        else if (kind == ConnectMatchKind.SameMaterial)
        {
            for (int i = 0; i < blocks.Count; i++)
            {
                Block? b = blocks[i];
                if (b != null && b.BlockMaterial == self.BlockMaterial)
                {
                    bits.Set(b.BlockId);
                }
            }
        }
        else if (kind == ConnectMatchKind.SameBaseCode && self.Code != null)
        {
            string domain = self.Code.Domain;
            string firstPart = self.FirstCodePart();
            for (int i = 0; i < blocks.Count; i++)
            {
                Block? b = blocks[i];
                if (b?.Code != null && b.Code.Domain == domain && b.FirstCodePart() == firstPart)
                {
                    bits.Set(b.BlockId);
                }
            }
        }
        return bits;
    }

    internal static bool MatchesBlockPatterns(AssetLocation blockCode, string[] targets, string[] exclude)
    {
        if (!MatchesAnyPattern(blockCode, targets))
        {
            return false;
        }
        if (exclude != null && exclude.Length > 0 && MatchesAnyPattern(blockCode, exclude))
        {
            return false;
        }
        return true;
    }

    private static bool MatchesAnyPattern(AssetLocation blockCode, string[] patterns)
    {
        for (int i = 0; i < patterns.Length; i++)
        {
            string pattern = patterns[i];
            if (string.IsNullOrWhiteSpace(pattern)) continue;
            var loc = new AssetLocation(pattern);
            if (WildcardUtil.Match(loc, blockCode))
            {
                return true;
            }
        }
        return false;
    }
}
