using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using ConnectedTextures.Api;
using ConnectedTextures.Core.Baking;
using ConnectedTextures.Core.Math;
using ConnectedTextures.Core.Runtime;
using ConnectedTextures.Core.Schema;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.Client.NoObf;

namespace ConnectedTextures.Mod;

/// <summary>
/// Compiles connected texture rules and bakes CPU-stitched tiles into BlockTextureAtlasManager
/// with source-key and pixel-hash deduplication.
/// </summary>
internal sealed class AtlasBaker
{
    private static readonly Regex NaturalNumberRegex = new(@"\d+", RegexOptions.Compiled);

    private readonly ICoreClientAPI capi;
    private readonly ConnectedTexturesApiImpl apiImpl;
    private readonly List<int> allocatedCtmSubIds = new();
    private readonly Dictionary<(int blockId, string slotCode), CompositeTexture> originalInventoryTextures = new();
    private readonly Dictionary<RawBitmap, RawBitmap> seamlessCache = new();

    private RawBitmap MakeSeamlessCached(RawBitmap source)
    {
        if (!seamlessCache.TryGetValue(source, out RawBitmap? cached))
        {
            cached = SeamlessTileFilter.MakeSeamless(source);
            seamlessCache[source] = cached;
        }
        return cached;
    }

    internal AtlasBaker(ICoreClientAPI capi, ConnectedTexturesApiImpl apiImpl)
    {
        this.capi = capi;
        this.apiImpl = apiImpl;
    }

    internal ConnectedTextureSnapshot BakeDuringAtlasPopulation(BlockTextureAtlasManager atlasManager, ConnectedTexturesConfig config)
    {
        return BakeCore(atlasManager, config, startupPhase: true);
    }

    internal ConnectedTextureSnapshot BakeRuntime(BlockTextureAtlasManager atlasManager, ConnectedTexturesConfig config)
    {
        return BakeCore(atlasManager, config, startupPhase: false);
    }

    internal void RestoreAllInventoryTextures(IList<Block>? blocks)
    {
        if (originalInventoryTextures.Count == 0)
        {
            return;
        }

        if (blocks != null)
        {
            foreach (var kv in originalInventoryTextures)
            {
                int blockId = kv.Key.blockId;
                if ((uint)blockId < (uint)blocks.Count && blocks[blockId]?.TexturesInventory != null)
                {
                    blocks[blockId].TexturesInventory[kv.Key.slotCode] = kv.Value;
                }
            }
        }
        originalInventoryTextures.Clear();
    }

    private void FreeAllocatedCtmAtlasSlots(BlockTextureAtlasManager atlasManager)
    {
        if (allocatedCtmSubIds.Count == 0)
        {
            return;
        }

        for (int i = 0; i < allocatedCtmSubIds.Count; i++)
        {
            try
            {
                atlasManager.FreeTextureSpace(allocatedCtmSubIds[i]);
            }
            catch
            {
                // Ignore individual stale sub-IDs if atlas was reinitialized externally
            }
        }
        allocatedCtmSubIds.Clear();
    }

    private ConnectedTextureSnapshot BakeCore(BlockTextureAtlasManager atlasManager, ConnectedTexturesConfig config, bool startupPhase)
    {
        var sw = Stopwatch.StartNew();
        IList<Block>? blocks = capi.World?.Blocks;

        if (!startupPhase)
        {
            RestoreAllInventoryTextures(blocks);
            FreeAllocatedCtmAtlasSlots(atlasManager);
        }
        else
        {
            allocatedCtmSubIds.Clear();
            originalInventoryTextures.Clear();
        }

        config.EnsureValid();
        if (!config.Enabled)
        {
            sw.Stop();
            capi.Logger.Notification("[ConnectedTextures] Disabled via ConnectedTexturesConfig.json; 0 tiles baked.");
            return ConnectedTextureSnapshot.Empty;
        }

        if (blocks == null || blocks.Count == 0)
        {
            return ConnectedTextureSnapshot.Empty;
        }

        Action<string> warn = msg => capi.Logger.Warning(msg);

        // 1. Gather all rules: inline block attributes + external config/connectedtextures/*.json + API rules
        var allRules = new List<ConnectedTextureRuleSpec>();
        for (int i = 0; i < blocks.Count; i++)
        {
            Block? b = blocks[i];
            if (b?.Code == null) continue;
            var inline = RuleJsonParser.ParseInlineAttributes(b.Attributes, b.Code.ToString(), b.Variant, warn);
            if (inline.Count > 0)
            {
                allRules.AddRange(inline);
            }
        }

        List<IAsset> externalAssets = capi.Assets.GetMany("config/connectedtextures");
        externalAssets.Sort((a, b) => string.CompareOrdinal(a.Location.ToString(), b.Location.ToString()));
        for (int i = 0; i < externalAssets.Count; i++)
        {
            IAsset asset = externalAssets[i];
            if (!asset.Location.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            string text = asset.ToText();
            var parsed = RuleJsonParser.ParseExternalJson(text, asset.Location.ToString(), warn);
            if (parsed.Count == 0) continue;

            bool isBuiltInPack = asset.Location.Domain.Equals("connectedtextures", StringComparison.OrdinalIgnoreCase);
            if (!isBuiltInPack)
            {
                allRules.AddRange(parsed);
            }
            else
            {
                for (int r = 0; r < parsed.Count; r++)
                {
                    if (config.ShouldIncludeBuiltInRule(parsed[r], out var effective))
                    {
                        allRules.Add(effective);
                    }
                }
            }
        }

        apiImpl.SnapshotRegistrations(out var apiRules, out var predicates, out var groupMatchers);
        if (apiRules.Count > 0)
        {
            allRules.AddRange(apiRules);
        }

        if (allRules.Count == 0)
        {
            sw.Stop();
            return ConnectedTextureSnapshot.Empty;
        }

        // 2. Compile winning bindings and O(1) BlockIdBitsets
        IReadOnlyList<ResolvedBlockRuleBinding> bindings = RuleCompiler.ResolveWinningRules(
            blocks,
            allRules,
            groupMatchers,
            predicates,
            warn,
            capi.CollectibleTagRegistry);

        if (bindings.Count == 0)
        {
            sw.Stop();
            return ConnectedTextureSnapshot.Empty;
        }

        // 3. Bake tiles on CPU and insert into BlockTextureAtlasManager with shared source cache + pixel hash dedup
        var decodedBitmapCache = new Dictionary<string, RawBitmap?>(StringComparer.OrdinalIgnoreCase);
        var bakedTileSetCache = new Dictionary<string, (int[] tileSubIds, bool collapsedTo16)>(StringComparer.OrdinalIgnoreCase);
        var insertedPixelCache = new Dictionary<ulong, List<(RawBitmap bmp, int subId)>>();

        var rulesByBlockId = new Dictionary<int, List<CompiledFaceRule>>();
        int bakedTileCount = 0;
        int deduplicatedCount = 0;
        bool hasDiagonalRules = false;

        int nextStartupSubId = 0;
        int initialCounterVal = 0;
        var startupInsertedSubIds = new List<int>();
        if (startupPhase)
        {
            int curPosLen = atlasManager.TextureAtlasPositionsByTextureSubId?.Length ?? 0;
            initialCounterVal = (int)(VintagestoryInternals.AtlasTextureSubId.GetValue(atlasManager) ?? curPosLen);
            // Always start densely at curPosLen so TextureAtlasPositionsByTextureSubId never gets null holes
            nextStartupSubId = curPosLen;
        }

        int InsertBitmap(RawBitmap bmp)
        {
            ulong hash = bmp.ComputeContentHash();
            if (insertedPixelCache.TryGetValue(hash, out var bucket))
            {
                for (int i = 0; i < bucket.Count; i++)
                {
                    if (bucket[i].bmp.PixelsEqual(bmp))
                    {
                        deduplicatedCount++;
                        return bucket[i].subId;
                    }
                }
            }

            int subId;
            if (startupPhase)
            {
                subId = InsertStartupAtlasBitmap(atlasManager, bmp, ref nextStartupSubId);
                if (subId < 0) return -1;
                startupInsertedSubIds.Add(subId);
            }
            else
            {
                var bakedBmp = new BakedBitmap { Width = bmp.Width, Height = bmp.Height, TexturePixels = bmp.Pixels };
                if (!atlasManager.InsertTexture(bakedBmp, out subId, out _))
                {
                    return -1;
                }
            }

            allocatedCtmSubIds.Add(subId);
            bakedTileCount++;
            if (!insertedPixelCache.TryGetValue(hash, out bucket))
            {
                bucket = new List<(RawBitmap, int)>(1);
                insertedPixelCache[hash] = bucket;
            }
            bucket.Add((bmp, subId));
            return subId;
        }

        foreach (ResolvedBlockRuleBinding binding in bindings)
        {
            Block block = binding.Block;
            ConnectedTextureRuleSpec rule = binding.Rule;

            var targetSlots = ResolveBlockTextureSlots(block, binding.TextureSlot);
            if (targetSlots.Count == 0)
            {
                continue;
            }

            foreach (var (slotCode, compositeTex) in targetSlots)
            {
                int baseSubId = compositeTex.Baked?.TextureSubId ?? -1;
                if (baseSubId < 0) continue;

                // Collect primary subId plus ALL BakedVariants and BakedTiles so alternating/tiled blocks
                // always match their face's sourceTextureSubId during tessellation.
                bool hasExplicitBase = HasExplicitBase(rule);
                AssetLocation? primaryBaseLoc = rule.Base != null
                    ? new AssetLocation(rule.Base)
                    : (compositeTex.Baked?.BakedName ?? compositeTex.Base);
                bool primaryUsesCompositeLoader = !hasExplicitBase && compositeTex.Baked?.BakedName != null;

                var sourceVariants = new List<(int subId, AssetLocation? baseAsset, bool useCompositeLoader)>
                {
                    (baseSubId, primaryBaseLoc, primaryUsesCompositeLoader)
                };
                var seenSubIds = new HashSet<int> { baseSubId };

                bool preservePerVariantBase = !hasExplicitBase
                    && rule.PreserveAlternates
                    && (rule.Mode == ConnectedTextureMode.Border || rule.Mode == ConnectedTextureMode.Overlay);

                void AddBakedSubTextures(BakedCompositeTexture[]? list)
                {
                    if (list == null) return;
                    for (int v = 0; v < list.Length; v++)
                    {
                        int vSubId = list[v].TextureSubId;
                        if (vSubId >= 0 && seenSubIds.Add(vSubId))
                        {
                            AssetLocation? vBase = preservePerVariantBase && list[v].BakedName != null
                                ? list[v].BakedName
                                : primaryBaseLoc;
                            bool vUseComposite = preservePerVariantBase
                                ? list[v].BakedName != null
                                : primaryUsesCompositeLoader;
                            sourceVariants.Add((vSubId, vBase, vUseComposite));
                        }
                    }
                }

                AddBakedSubTextures(compositeTex.Baked?.BakedVariants);
                AddBakedSubTextures(compositeTex.Baked?.BakedTiles);

                bool updatedInventoryForSlot = false;

                foreach (var (srcSubId, baseAssetLoc, useCompositeLoader) in sourceVariants)
                {
                    string cacheKey = BuildTileSetCacheKey(rule, baseAssetLoc, srcSubId);
                    if (!bakedTileSetCache.TryGetValue(cacheKey, out var bakedSet))
                    {
                        if (!TryBakeTileSet(rule, baseAssetLoc, useCompositeLoader, srcSubId, decodedBitmapCache, InsertBitmap, warn, out var tileSubIds, out bool collapsedTo16, out int localDedup))
                        {
                            continue;
                        }
                        deduplicatedCount += localDedup;
                        bakedSet = (tileSubIds!, collapsedTo16);
                        bakedTileSetCache[cacheKey] = bakedSet;
                    }

                    int[]? cumulativeWeights = BuildCumulativeWeights(rule.Mode, rule.Weights, bakedSet.tileSubIds.Length);
                    var compiled = new CompiledFaceRule(
                        rule.Mode,
                        srcSubId,
                        binding.FaceMask,
                        rule.Connect.InnerSeams,
                        bakedSet.tileSubIds,
                        rule.RepeatWidth,
                        rule.RepeatHeight,
                        cumulativeWeights,
                        binding.MatchKind,
                        binding.ConnectBitset,
                        binding.CustomPredicate,
                        binding.OverlaySourceBitset,
                        binding.PillarAxis,
                        bakedSet.collapsedTo16);

                    if (!rulesByBlockId.TryGetValue(block.BlockId, out var list))
                    {
                        list = new List<CompiledFaceRule>(2);
                        rulesByBlockId[block.BlockId] = list;
                    }
                    list.Add(compiled);

                    if (RuleCompiler.ModeNeedsDiagonalDirty(rule.Mode, bakedSet.collapsedTo16))
                    {
                        hasDiagonalRules = true;
                    }

                    // Update TexturesInventory with a cloned CompositeTexture using isolated tile (index 0)
                    // without ever mutating block.Textures or shared basicTexturesCache entries.
                    if (!updatedInventoryForSlot && ShouldSubstituteInventoryTexture(rule.Mode) && bakedSet.tileSubIds.Length > 0)
                    {
                        SubstituteInventoryTexture(block, slotCode, bakedSet.tileSubIds[0]);
                        updatedInventoryForSlot = true;
                    }
                }
            }
        }

        // Resize TextureAtlasPositionsByTextureSubId & textureSubId counter if we inserted startup tiles
        if (startupPhase && startupInsertedSubIds.Count > 0)
        {
            if (atlasManager.TextureAtlasPositionsByTextureSubId != null
                && atlasManager.TextureAtlasPositionsByTextureSubId.Length < nextStartupSubId)
            {
                Array.Resize(ref atlasManager.TextureAtlasPositionsByTextureSubId, nextStartupSubId);
            }
            VintagestoryInternals.AtlasTextureSubId.SetValue(atlasManager, System.Math.Max(initialCounterVal, nextStartupSubId));
        }

        int maxBlockId = 0;
        for (int i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] != null && blocks[i].BlockId > maxBlockId)
            {
                maxBlockId = blocks[i].BlockId;
            }
        }

        var entriesByBlockId = new CompiledBlockEntry?[maxBlockId + 1];
        int compiledRuleTotal = 0;
        foreach (var kv in rulesByBlockId)
        {
            var arr = kv.Value.ToArray();
            bool blockDiag = false;
            for (int i = 0; i < arr.Length; i++)
            {
                if (RuleCompiler.ModeNeedsDiagonalDirty(arr[i].Mode, arr[i].CollapsedTo16))
                {
                    blockDiag = true;
                    break;
                }
            }
            entriesByBlockId[kv.Key] = new CompiledBlockEntry(arr, blockDiag);
            compiledRuleTotal += arr.Length;
        }

        uint[] faceFootprints = BlockFaceFootprint.BuildTable(blocks, entriesByBlockId.Length);
        seamlessCache.Clear();

        sw.Stop();
        capi.Logger.Notification(
            "[ConnectedTextures] Compiled {0} rules across {1} blocks ({2} baked tiles, {3} deduplicated) in {4:F1} ms.",
            compiledRuleTotal, rulesByBlockId.Count, bakedTileCount, deduplicatedCount, sw.Elapsed.TotalMilliseconds);

        return new ConnectedTextureSnapshot(
            entriesByBlockId,
            rulesByBlockId.Count,
            compiledRuleTotal,
            bakedTileCount,
            deduplicatedCount,
            sw.Elapsed.TotalMilliseconds,
            hasDiagonalRules,
            faceFootprints);
    }

    private int InsertStartupAtlasBitmap(BlockTextureAtlasManager atlasManager, RawBitmap bmp, ref int nextSubId)
    {
        TextureAtlas? currentAtlas = VintagestoryInternals.AtlasCurrentAtlas.GetValue(atlasManager) as TextureAtlas;
        if (currentAtlas == null)
        {
            return -1;
        }

        int subId = nextSubId;
        if (!currentAtlas.InsertTexture(subId, bmp.Width, bmp.Height, bmp.Pixels))
        {
            currentAtlas = atlasManager.CreateNewAtlas("blocks");
            if (!currentAtlas.InsertTexture(subId, bmp.Width, bmp.Height, bmp.Pixels))
            {
                capi.Logger.Warning("[ConnectedTextures] Failed to insert {0}x{1} tile into block texture atlas.", bmp.Width, bmp.Height);
                return -1;
            }
        }

        nextSubId++;
        return subId;
    }

    private bool TryBakeTileSet(
        ConnectedTextureRuleSpec rule,
        AssetLocation? baseAssetLoc,
        bool useCompositeLoader,
        int baseSubId,
        Dictionary<string, RawBitmap?> bitmapCache,
        System.Func<RawBitmap, int> insertBitmap,
        Action<string> warn,
        out int[]? tileSubIds,
        out bool collapsedTo16,
        out int localDedup)
    {
        tileSubIds = null;
        collapsedTo16 = false;
        localDedup = 0;

        switch (rule.Mode)
        {
            case ConnectedTextureMode.Border:
            {
                if (!TryLoadSourceTiles(rule.Overlay, null, ConnectedTextureMode.Border, rule.TileOrder, 0, 0, bitmapCache, warn, rule.Source, out var overlay4))
                {
                    return false;
                }

                RawBitmap? baseBmp = rule.ReplaceBase ? null : LoadBaseTexture(baseAssetLoc, rule.BaseFallbacks, useCompositeLoader, bitmapCache, warn, rule.Source);
                if (baseBmp != null && rule.SeamlessBase)
                {
                    baseBmp = MakeSeamlessCached(baseBmp);
                }
                if (!CompactTileStitcher.StitchBorder(baseBmp, overlay4!, rule.BlendMode, rule.ReplaceBase, out var stitched, out var err))
                {
                    warn($"[ConnectedTextures] Rule '{rule.Source}': {err}");
                    return false;
                }

                RawBitmap? explicitBaseOverride = (!rule.ReplaceBase && (HasExplicitBase(rule) || rule.SeamlessBase))
                    ? CompactTileStitcher.ResampleNearestIfNeeded(baseBmp, overlay4![0].Width, overlay4[0].Height)
                    : null;
                return UploadStitchedSet(stitched, baseSubId, explicitBaseOverride, insertBitmap, warn, rule.Source, out tileSubIds, out collapsedTo16, out localDedup);
            }

            case ConnectedTextureMode.Compact:
            {
                if (!TryLoadSourceTiles(rule.Tiles, rule.TileList, ConnectedTextureMode.Compact, rule.TileOrder, 0, 0, bitmapCache, warn, rule.Source, out var compact5))
                {
                    return false;
                }

                if (!CompactTileStitcher.StitchCompact(compact5!, out var stitched, out var err))
                {
                    warn($"[ConnectedTextures] Rule '{rule.Source}': {err}");
                    return false;
                }

                return UploadStitchedSet(stitched, baseSubId, null, insertBitmap, warn, rule.Source, out tileSubIds, out collapsedTo16, out localDedup);
            }

            case ConnectedTextureMode.Overlay:
            {
                if (!TryLoadSourceTiles(rule.Overlay, null, ConnectedTextureMode.Overlay, rule.TileOrder, 0, 0, bitmapCache, warn, rule.Source, out var ovTiles))
                {
                    return false;
                }

                RawBitmap? baseBmp = LoadBaseTexture(baseAssetLoc, rule.BaseFallbacks, useCompositeLoader, bitmapCache, warn, rule.Source);
                if (baseBmp == null) return false;
                if (rule.SeamlessBase)
                {
                    baseBmp = MakeSeamlessCached(baseBmp);
                }

                if (!CompactTileStitcher.StitchOverlay(baseBmp, ovTiles!, rule.BlendMode, out var stitched, out var err))
                {
                    warn($"[ConnectedTextures] Rule '{rule.Source}': {err}");
                    return false;
                }

                RawBitmap? explicitBaseOverride = (HasExplicitBase(rule) || rule.SeamlessBase)
                    ? CompactTileStitcher.ResampleNearestIfNeeded(baseBmp, ovTiles![0].Width, ovTiles[0].Height)
                    : null;
                return UploadStitchedSet(stitched, baseSubId, explicitBaseOverride, insertBitmap, warn, rule.Source, out tileSubIds, out collapsedTo16, out localDedup);
            }

            case ConnectedTextureMode.Simple:
            case ConnectedTextureMode.Horizontal:
            case ConnectedTextureMode.Vertical:
            case ConnectedTextureMode.Pillar:
            {
                if (!string.IsNullOrWhiteSpace(rule.Overlay))
                {
                    if (!TryLoadSourceTiles(rule.Overlay, null, rule.Mode, rule.TileOrder, 0, 0, bitmapCache, warn, rule.Source, out var overlay4))
                    {
                        return false;
                    }

                    RawBitmap? baseBmp = rule.ReplaceBase ? null : LoadBaseTexture(baseAssetLoc, rule.BaseFallbacks, useCompositeLoader, bitmapCache, warn, rule.Source);
                    if (baseBmp != null && rule.SeamlessBase)
                    {
                        baseBmp = SeamlessTileFilter.MakeSeamless(baseBmp);
                    }
                    if (!CompactTileStitcher.StitchLinearOverlay(baseBmp, overlay4!, rule.BlendMode, rule.ReplaceBase, out var stitched, out var err))
                    {
                        warn($"[ConnectedTextures] Rule '{rule.Source}': {err}");
                        return false;
                    }

                    RawBitmap? explicitBaseOverride = (!rule.ReplaceBase && (HasExplicitBase(rule) || rule.SeamlessBase))
                        ? CompactTileStitcher.ResampleNearestIfNeeded(baseBmp, overlay4![0].Width, overlay4[0].Height)
                        : null;
                    return UploadStitchedSet(stitched, baseSubId, explicitBaseOverride, insertBitmap, warn, rule.Source, out tileSubIds, out collapsedTo16, out localDedup);
                }

                goto default;
            }

            case ConnectedTextureMode.Top:
            case ConnectedTextureMode.Fixed:
            {
                RawBitmap? bmp;
                if (rule.Mode == ConnectedTextureMode.Fixed && string.IsNullOrWhiteSpace(rule.Tile) && rule.SeamlessBase)
                {
                    bmp = LoadBaseTexture(baseAssetLoc, rule.BaseFallbacks, useCompositeLoader, bitmapCache, warn, rule.Source);
                    if (bmp != null)
                    {
                        bmp = MakeSeamlessCached(bmp);
                    }
                }
                else
                {
                    bmp = LoadSingleTexture(rule.Tile != null ? new AssetLocation(rule.Tile) : null, bitmapCache, warn, rule.Source);
                    if (bmp != null && rule.SeamlessBase)
                    {
                        bmp = MakeSeamlessCached(bmp);
                    }
                }
                if (bmp == null) return false;

                if (!SpriteSheetSlicer.ValidateAndOrderMultiFile(new[] { bmp }, 1, rule.TileOrder, rule.Mode, out var ordered, out var err))
                {
                    warn($"[ConnectedTextures] Rule '{rule.Source}': {err}");
                    return false;
                }

                int subId = insertBitmap(ordered![0]);
                if (subId < 0) return false;
                tileSubIds = new[] { subId };
                return true;
            }

            default:
            {
                if (!TryLoadSourceTiles(rule.Tiles, rule.TileList, rule.Mode, rule.TileOrder, rule.RepeatWidth, rule.RepeatHeight, bitmapCache, warn, rule.Source, out var tiles))
                {
                    return false;
                }

                var subIds = new int[tiles!.Length];
                for (int i = 0; i < tiles.Length; i++)
                {
                    int id = insertBitmap(tiles[i]);
                    if (id < 0)
                    {
                        warn($"[ConnectedTextures] Rule '{rule.Source}': atlas full while inserting tile {i}.");
                        return false;
                    }
                    subIds[i] = id;
                }

                tileSubIds = subIds;
                return true;
            }
        }
    }

    internal static bool UploadStitchedSet(
        StitchedTileSet stitched,
        int baseSubId,
        RawBitmap? explicitBaseOverride,
        System.Func<RawBitmap, int> insertBitmap,
        Action<string> warn,
        string source,
        out int[]? tileSubIds,
        out bool collapsedTo16,
        out int localDedup)
    {
        tileSubIds = null;
        collapsedTo16 = stitched.CollapsedTo16;
        localDedup = stitched.DeduplicatedCount;

        var uniqueSubIds = new int[stitched.UniqueBitmaps.Length];
        for (int i = 0; i < stitched.UniqueBitmaps.Length; i++)
        {
            int id = insertBitmap(stitched.UniqueBitmaps[i]);
            if (id < 0)
            {
                warn($"[ConnectedTextures] Rule '{source}': atlas allocation failed during stitch upload.");
                return false;
            }
            uniqueSubIds[i] = id;
        }

        int resolvedBaseReuseSubId = baseSubId;
        bool uploadedBaseOverride = false;

        var result = new int[stitched.StateToUniqueIndex.Length];
        for (int i = 0; i < result.Length; i++)
        {
            int uIdx = stitched.StateToUniqueIndex[i];
            if (uIdx == StitchedTileSet.ReuseBaseIndex)
            {
                if (explicitBaseOverride != null && !uploadedBaseOverride)
                {
                    int cleanId = insertBitmap(explicitBaseOverride);
                    if (cleanId < 0)
                    {
                        warn($"[ConnectedTextures] Rule '{source}': atlas allocation failed while uploading clean base override.");
                        return false;
                    }
                    resolvedBaseReuseSubId = cleanId;
                    uploadedBaseOverride = true;
                }
                result[i] = resolvedBaseReuseSubId;
            }
            else
            {
                result[i] = uniqueSubIds[uIdx];
            }
        }

        tileSubIds = result;
        return true;
    }

    private bool TryLoadSourceTiles(
        string? pathSpec,
        string[]? explicitList,
        ConnectedTextureMode mode,
        TileOrder order,
        int repeatW,
        int repeatH,
        Dictionary<string, RawBitmap?> bitmapCache,
        Action<string> warn,
        string source,
        out RawBitmap[]? tiles)
    {
        tiles = null;

        if (explicitList != null && explicitList.Length > 0)
        {
            var loaded = new List<RawBitmap>(explicitList.Length);
            for (int i = 0; i < explicitList.Length; i++)
            {
                RawBitmap? bmp = LoadSingleTexture(new AssetLocation(explicitList[i]), bitmapCache, warn, source);
                if (bmp == null) return false;
                loaded.Add(bmp);
            }

            int expected = ExpectedTileCount(mode, repeatW, repeatH);
            if (!SpriteSheetSlicer.ValidateAndOrderMultiFile(loaded.ToArray(), expected, order, mode, out tiles, out var err))
            {
                warn($"[ConnectedTextures] Rule '{source}': {err}");
                return false;
            }
            return true;
        }

        if (string.IsNullOrWhiteSpace(pathSpec))
        {
            warn($"[ConnectedTextures] Rule '{source}': missing texture path.");
            return false;
        }

        // Wildcard multi-file mode (e.g. "mymod:block/glass/ctm/*" or "mymod:block/glass/*.png")
        if (pathSpec.Contains('*'))
        {
            var loc = NormalizeTextureLocation(new AssetLocation(pathSpec), withExtension: false);
            string pattern = loc.Path;
            int starIdx = pattern.IndexOf('*');
            int lastSlashBeforeStar = starIdx > 0 ? pattern.LastIndexOf('/', starIdx - 1) : -1;
            string parentPrefix = lastSlashBeforeStar >= 0 ? pattern.Substring(0, lastSlashBeforeStar + 1) : "textures/";
            string matchPattern = pattern.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? pattern : pattern + ".png";

            List<IAsset> assets = capi.Assets.GetMany(parentPrefix, loc.Domain);
            var pngAssets = new List<IAsset>();
            for (int i = 0; i < assets.Count; i++)
            {
                string assetPath = assets[i].Location.Path;
                if (assetPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                    && WildcardUtil.Match(matchPattern, assetPath))
                {
                    pngAssets.Add(assets[i]);
                }
            }

            pngAssets.Sort((a, b) => NaturalCompare(a.Location.Path, b.Location.Path));
            var loaded = new RawBitmap[pngAssets.Count];
            for (int i = 0; i < pngAssets.Count; i++)
            {
                RawBitmap? bmp = DecodeAsset(pngAssets[i], bitmapCache, warn, source);
                if (bmp == null) return false;
                loaded[i] = bmp;
            }

            int expected = ExpectedTileCount(mode, repeatW, repeatH);
            if (!SpriteSheetSlicer.ValidateAndOrderMultiFile(loaded, expected, order, mode, out tiles, out var err))
            {
                warn($"[ConnectedTextures] Rule '{source}': {err}");
                return false;
            }
            return true;
        }

        // Single spritesheet PNG
        RawBitmap? sheet = LoadSingleTexture(new AssetLocation(pathSpec), bitmapCache, warn, source);
        if (sheet == null) return false;

        if (!SpriteSheetSlicer.TryInferGridDimensions(sheet, mode, repeatW, repeatH, out int cols, out int rows, out int count))
        {
            warn($"[ConnectedTextures] Rule '{source}': cannot infer grid layout for mode {mode} from '{pathSpec}'.");
            return false;
        }

        if (!SpriteSheetSlicer.SliceGrid(sheet, cols, rows, count, order, mode, out tiles, out var sliceErr))
        {
            warn($"[ConnectedTextures] Rule '{source}': {sliceErr}");
            return false;
        }
        return true;
    }

    private RawBitmap? LoadBaseTexture(
        AssetLocation? rawLoc,
        string[]? baseFallbacks,
        bool useCompositeLoader,
        Dictionary<string, RawBitmap?> cache,
        Action<string> warn,
        string source)
    {
        if (baseFallbacks != null && baseFallbacks.Length > 0)
        {
            for (int i = 0; i < baseFallbacks.Length; i++)
            {
                AssetLocation candLoc = NormalizeTextureLocation(new AssetLocation(baseFallbacks[i]), withExtension: true);
                string key = candLoc.ToString();
                if (cache.TryGetValue(key, out var cached))
                {
                    if (cached != null) return cached;
                    continue;
                }

                IAsset? asset = capi.Assets.TryGet(candLoc);
                if (asset != null)
                {
                    RawBitmap? decoded = DecodeAsset(asset, cache, warn, source);
                    if (decoded != null) return decoded;
                }
                else
                {
                    cache[key] = null;
                }
            }

            warn($"[ConnectedTextures] Rule '{source}': none of the base texture candidates [{string.Join(", ", baseFallbacks)}] were found.");
            return null;
        }

        if (rawLoc == null)
        {
            warn($"[ConnectedTextures] Rule '{source}': base texture location is null.");
            return null;
        }

        if (useCompositeLoader && capi.World is ClientMain game)
        {
            string key = "composite:" + rawLoc;
            if (cache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            try
            {
                BakedBitmap baked = TextureAtlasManager.LoadCompositeBitmap(game, new AssetLocationAndSource(rawLoc));
                if (baked?.TexturePixels != null && baked.Width > 0 && baked.Height > 0)
                {
                    var copy = new int[baked.TexturePixels.Length];
                    Array.Copy(baked.TexturePixels, copy, copy.Length);
                    var raw = new RawBitmap(baked.Width, baked.Height, copy);
                    cache[key] = raw;
                    return raw;
                }
            }
            catch (Exception ex)
            {
                warn($"[ConnectedTextures] Rule '{source}': composite base load failed for '{rawLoc}': {ex.Message}");
            }
        }

        return LoadSingleTexture(rawLoc, cache, warn, source);
    }

    private RawBitmap? LoadSingleTexture(AssetLocation? rawLoc, Dictionary<string, RawBitmap?> cache, Action<string> warn, string source)
    {
        if (rawLoc == null)
        {
            warn($"[ConnectedTextures] Rule '{source}': texture location is null.");
            return null;
        }

        AssetLocation pngLoc = NormalizeTextureLocation(rawLoc, withExtension: true);
        string key = pngLoc.ToString();
        if (cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        IAsset? asset = capi.Assets.TryGet(pngLoc);
        if (asset == null)
        {
            warn($"[ConnectedTextures] Rule '{source}': texture asset '{pngLoc}' not found.");
            cache[key] = null;
            return null;
        }

        return DecodeAsset(asset, cache, warn, source);
    }

    private RawBitmap? DecodeAsset(IAsset asset, Dictionary<string, RawBitmap?> cache, Action<string> warn, string source)
    {
        string key = asset.Location.ToString();
        if (cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        try
        {
            using BitmapRef bmp = asset.ToBitmap(capi);
            if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0)
            {
                warn($"[ConnectedTextures] Rule '{source}': failed to decode bitmap '{key}'.");
                cache[key] = null;
                return null;
            }

            int[] src = bmp.Pixels;
            var copy = new int[src.Length];
            Array.Copy(src, copy, src.Length);
            var raw = new RawBitmap(bmp.Width, bmp.Height, copy);
            cache[key] = raw;
            return raw;
        }
        catch (Exception ex)
        {
            warn($"[ConnectedTextures] Rule '{source}': exception decoding '{key}': {ex.Message}");
            cache[key] = null;
            return null;
        }
    }

    private static AssetLocation NormalizeTextureLocation(AssetLocation raw, bool withExtension)
    {
        string path = raw.Path;
        if (!path.StartsWith("textures/", StringComparison.OrdinalIgnoreCase))
        {
            path = "textures/" + path;
        }
        if (withExtension && !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            path += ".png";
        }
        return new AssetLocation(raw.Domain, path);
    }

    private static int ExpectedTileCount(ConnectedTextureMode mode, int repeatW, int repeatH)
    {
        return mode switch
        {
            ConnectedTextureMode.Border => 4,
            ConnectedTextureMode.Compact => 5,
            ConnectedTextureMode.Full => 47,
            ConnectedTextureMode.Simple => 16,
            ConnectedTextureMode.Horizontal => 4,
            ConnectedTextureMode.Vertical => 4,
            ConnectedTextureMode.Pillar => 4,
            ConnectedTextureMode.HorizontalVertical => 7,
            ConnectedTextureMode.VerticalHorizontal => 7,
            ConnectedTextureMode.Top => 1,
            ConnectedTextureMode.Fixed => 1,
            ConnectedTextureMode.Repeat => repeatW * repeatH,
            ConnectedTextureMode.Random => 0,
            ConnectedTextureMode.Overlay => 4,
            _ => 0
        };
    }

    private static List<(string slotCode, CompositeTexture tex)> ResolveBlockTextureSlots(Block block, string requestedSlot)
    {
        var list = new List<(string, CompositeTexture)>();
        if (block.Textures == null || block.Textures.Count == 0)
        {
            return list;
        }

        if (requestedSlot == "*")
        {
            foreach (var kv in block.Textures)
            {
                if (kv.Value != null)
                {
                    list.Add((kv.Key, kv.Value));
                }
            }
            return list;
        }

        if (block.Textures.TryGetValue(requestedSlot, out var exact) && exact != null)
        {
            list.Add((requestedSlot, exact));
            return list;
        }

        if (requestedSlot.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var kv in block.Textures)
            {
                if (kv.Value != null)
                {
                    list.Add((kv.Key, kv.Value));
                }
            }
        }

        return list;
    }

    private static bool ShouldSubstituteInventoryTexture(ConnectedTextureMode mode)
    {
        return mode != ConnectedTextureMode.Top
            && mode != ConnectedTextureMode.Repeat
            && mode != ConnectedTextureMode.Random
            && mode != ConnectedTextureMode.Overlay;
    }

    private void SubstituteInventoryTexture(Block block, string slotCode, int isolatedSubId)
    {
        if (block.TexturesInventory == null || isolatedSubId < 0)
        {
            return;
        }

        if (!block.TexturesInventory.TryGetValue(slotCode, out var invTex) || invTex?.Baked == null)
        {
            return;
        }

        var key = (block.BlockId, slotCode);
        if (!originalInventoryTextures.ContainsKey(key))
        {
            originalInventoryTextures[key] = invTex;
        }

        // Clone both CompositeTexture and BakedCompositeTexture so block.Textures and basicTexturesCache
        // remain completely untouched (never mutate shared BakedCompositeTexture.TextureSubId in place).
        CompositeTexture cloned = invTex.Clone();
        BakedCompositeTexture origBaked = invTex.Baked;
        cloned.Baked = new BakedCompositeTexture
        {
            BakedName = origBaked.BakedName,
            TextureSubId = isolatedSubId,
            BakedVariants = origBaked.BakedVariants,
            BakedTiles = origBaked.BakedTiles,
            TilesWidth = origBaked.TilesWidth
        };
        block.TexturesInventory[slotCode] = cloned;
    }

    private static int[]? BuildCumulativeWeights(ConnectedTextureMode mode, int[]? weights, int tileCount)
    {
        if (mode != ConnectedTextureMode.Random || weights == null || weights.Length != tileCount || tileCount == 0)
        {
            return null;
        }

        long total = 0;
        for (int i = 0; i < tileCount; i++)
        {
            total += System.Math.Max(0, weights[i]);
        }
        if (total <= 0)
        {
            return null;
        }

        var cum = new int[tileCount];
        long running = 0;
        bool scaleDown = total > int.MaxValue;
        for (int i = 0; i < tileCount; i++)
        {
            running += System.Math.Max(0, weights[i]);
            cum[i] = scaleDown
                ? (int)System.Math.Clamp((running * (double)int.MaxValue) / total, 1, int.MaxValue)
                : (int)running;
        }
        return cum;
    }

    internal static bool HasExplicitBase(ConnectedTextureRuleSpec rule)
    {
        return rule.Base != null || (rule.BaseFallbacks != null && rule.BaseFallbacks.Length > 0);
    }

    internal static string BuildTileSetCacheKey(ConnectedTextureRuleSpec rule, AssetLocation? baseLoc, int baseSubId)
    {
        bool usesLinearOverlay = !string.IsNullOrWhiteSpace(rule.Overlay)
            && (rule.Mode == ConnectedTextureMode.Simple
                || rule.Mode == ConnectedTextureMode.Horizontal
                || rule.Mode == ConnectedTextureMode.Vertical
                || rule.Mode == ConnectedTextureMode.Pillar);
        bool usesBase = rule.Mode == ConnectedTextureMode.Border
            || rule.Mode == ConnectedTextureMode.Overlay
            || usesLinearOverlay
            || (rule.Mode == ConnectedTextureMode.Fixed && string.IsNullOrWhiteSpace(rule.Tile) && rule.SeamlessBase);

        string basePart;
        if (!usesBase)
        {
            basePart = "nobase";
        }
        else if (rule.ReplaceBase)
        {
            basePart = "transparent";
        }
        else if (rule.BaseFallbacks != null && rule.BaseFallbacks.Length > 0)
        {
            basePart = "fallbacks:" + string.Join("|", rule.BaseFallbacks);
        }
        else if (rule.Base != null)
        {
            basePart = "override:" + rule.Base;
        }
        else
        {
            basePart = $"{baseLoc}@{baseSubId}";
        }

        string tilesPart = usesBase
            ? (rule.Overlay ?? rule.Tiles ?? rule.Tile ?? "")
            : (rule.TileList != null ? string.Join(",", rule.TileList) : (rule.Tiles ?? rule.Overlay ?? rule.Tile ?? ""));
        return $"{rule.Mode}|{rule.TileOrder}|{rule.BlendMode}|{rule.ReplaceBase}|{rule.SeamlessBase}|{rule.RepeatWidth}x{rule.RepeatHeight}|{basePart}|{tilesPart}";
    }

    private static int NaturalCompare(string a, string b)
    {
        string pa = NaturalNumberRegex.Replace(a, m => m.Value.PadLeft(10, '0'));
        string pb = NaturalNumberRegex.Replace(b, m => m.Value.PadLeft(10, '0'));
        return string.CompareOrdinal(pa, pb);
    }
}
