using System;
using System.IO;
using ConnectedTextures.Api;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace ConnectedTextures.Mod;

public sealed class ConnectedTexturesConfig
{
    public const string FileName = "ConnectedTexturesConfig.json";

    public static readonly string[] ValidToggleKeys =
    {
        "all",
        "glass",
        "glassSlabs",
        "polishedRock",
        "polishedRockSlabs",
        "rivetedMetal",
        "connectDifferentGlassColors",
        "innerSeams"
    };

    public bool Enabled { get; set; } = true;

    public VanillaPackConfig VanillaPack { get; set; } = new();

    public void EnsureValid()
    {
        VanillaPack ??= new VanillaPackConfig();
    }

    internal static ConnectedTexturesConfig LoadOrCreate(ICoreClientAPI capi)
    {
        string fullPath = Path.Combine(GamePaths.ModConfig, FileName);
        try
        {
            ConnectedTexturesConfig? loaded = capi.LoadModConfig<ConnectedTexturesConfig>(FileName);
            ConnectedTexturesConfig resolved = ResolveLoadedConfig(
                loaded,
                File.Exists(fullPath),
                msg => capi.Logger.Warning(msg),
                out bool shouldCreateFile);

            if (shouldCreateFile)
            {
                SaveSafe(capi, resolved);
            }
            return resolved;
        }
        catch (Exception ex)
        {
            // Never overwrite a user's malformed config file; log and run with safe defaults in memory.
            capi.Logger.Warning("[ConnectedTextures] Failed to load {0}: {1}. Using default settings without overwriting the file.", FileName, ex.Message);
            return new ConnectedTexturesConfig();
        }
    }

    internal static ConnectedTexturesConfig ResolveLoadedConfig(
        ConnectedTexturesConfig? loaded,
        bool fileExistsOnDisk,
        Action<string> warn,
        out bool shouldCreateFile)
    {
        if (loaded != null)
        {
            loaded.EnsureValid();
            shouldCreateFile = false;
            return loaded;
        }

        if (fileExistsOnDisk)
        {
            warn($"[ConnectedTextures] {FileName} exists on disk but deserialized to null (empty or null JSON). Using default settings without overwriting the file.");
            shouldCreateFile = false;
            return new ConnectedTexturesConfig();
        }

        shouldCreateFile = true;
        return new ConnectedTexturesConfig();
    }

    internal static void SaveSafe(ICoreClientAPI capi, ConnectedTexturesConfig config)
    {
        try
        {
            config.EnsureValid();
            capi.StoreModConfig(config, FileName);
        }
        catch (Exception ex)
        {
            capi.Logger.Warning("[ConnectedTextures] Failed to save {0}: {1}", FileName, ex.Message);
        }
    }

    public bool TryToggleOption(string? optionName, out string normalizedKey, out bool newValue)
    {
        EnsureValid();
        normalizedKey = string.Empty;
        newValue = false;
        if (string.IsNullOrWhiteSpace(optionName))
        {
            return false;
        }

        switch (optionName.Trim().ToLowerInvariant())
        {
            case "all":
            case "enabled":
                Enabled = !Enabled;
                normalizedKey = "all";
                newValue = Enabled;
                return true;

            case "glass":
                VanillaPack.Glass = !VanillaPack.Glass;
                normalizedKey = "glass";
                newValue = VanillaPack.Glass;
                return true;

            case "glassslabs":
            case "glass-slabs":
                VanillaPack.GlassSlabs = !VanillaPack.GlassSlabs;
                normalizedKey = "glassSlabs";
                newValue = VanillaPack.GlassSlabs;
                return true;

            case "polishedrock":
            case "polished-rock":
                VanillaPack.PolishedRock = !VanillaPack.PolishedRock;
                normalizedKey = "polishedRock";
                newValue = VanillaPack.PolishedRock;
                return true;

            case "polishedrockslabs":
            case "polished-rock-slabs":
                VanillaPack.PolishedRockSlabs = !VanillaPack.PolishedRockSlabs;
                normalizedKey = "polishedRockSlabs";
                newValue = VanillaPack.PolishedRockSlabs;
                return true;

            case "rivetedmetal":
            case "riveted-metal":
                VanillaPack.RivetedMetal = !VanillaPack.RivetedMetal;
                normalizedKey = "rivetedMetal";
                newValue = VanillaPack.RivetedMetal;
                return true;

            case "connectdifferentglasscolors":
            case "differentglasscolors":
            case "glasscolors":
                VanillaPack.ConnectDifferentGlassColors = !VanillaPack.ConnectDifferentGlassColors;
                normalizedKey = "connectDifferentGlassColors";
                newValue = VanillaPack.ConnectDifferentGlassColors;
                return true;

            case "innerseams":
            case "inner-seams":
                VanillaPack.InnerSeams = !VanillaPack.InnerSeams;
                normalizedKey = "innerSeams";
                newValue = VanillaPack.InnerSeams;
                return true;

            default:
                return false;
        }
    }

    public bool ShouldIncludeBuiltInRule(ConnectedTextureRuleSpec rule, out ConnectedTextureRuleSpec effectiveRule)
    {
        EnsureValid();
        effectiveRule = rule;

        if (!Enabled)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(rule.PackCategory))
        {
            bool categoryEnabled = rule.PackCategory.Trim().ToLowerInvariant() switch
            {
                "glass" => VanillaPack.Glass,
                "glassslabs" => VanillaPack.GlassSlabs,
                "polishedrock" => VanillaPack.PolishedRock,
                "polishedrockslabs" => VanillaPack.PolishedRockSlabs,
                "rivetedmetal" => VanillaPack.RivetedMetal,
                _ => true
            };
            if (!categoryEnabled)
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(rule.PackCondition))
        {
            bool condMatched = rule.PackCondition.Trim().ToLowerInvariant() switch
            {
                "sameglasscolor" => !VanillaPack.ConnectDifferentGlassColors,
                "anyglasscolor" => VanillaPack.ConnectDifferentGlassColors,
                _ => true
            };
            if (!condMatched)
            {
                return false;
            }
        }

        // Apply VanillaPack.InnerSeams toggle without mutating the source rule spec
        if (!VanillaPack.InnerSeams && rule.Connect != null && rule.Connect.InnerSeams)
        {
            effectiveRule = CloneWithInnerSeamsDisabled(rule);
        }

        return true;
    }

    private static ConnectedTextureRuleSpec CloneWithInnerSeamsDisabled(ConnectedTextureRuleSpec rule)
    {
        return new ConnectedTextureRuleSpec
        {
            Source = rule.Source,
            Targets = rule.Targets,
            Exclude = rule.Exclude,
            TextureSlot = rule.TextureSlot,
            Mode = rule.Mode,
            TileOrder = rule.TileOrder,
            Base = rule.Base,
            BaseFallbacks = rule.BaseFallbacks,
            Overlay = rule.Overlay,
            Tiles = rule.Tiles,
            TileList = rule.TileList,
            Tile = rule.Tile,
            BlendMode = rule.BlendMode,
            ReplaceBase = rule.ReplaceBase,
            SeamlessBase = rule.SeamlessBase,
            PreserveAlternates = rule.PreserveAlternates,
            FaceMask = rule.FaceMask,
            Connect = new ConnectPredicateSpec
            {
                Kind = rule.Connect.Kind,
                Match = rule.Connect.Match,
                Exclude = rule.Connect.Exclude,
                Group = rule.Connect.Group,
                Tag = rule.Connect.Tag,
                AttributeKey = rule.Connect.AttributeKey,
                AttributeValue = rule.Connect.AttributeValue,
                PredicateId = rule.Connect.PredicateId,
                InnerSeams = false
            },
            ConnectGroup = rule.ConnectGroup,
            OverlaySource = rule.OverlaySource,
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
}

public sealed class VanillaPackConfig
{
    public bool Glass { get; set; } = true;

    public bool GlassSlabs { get; set; } = true;

    public bool PolishedRock { get; set; } = true;

    public bool PolishedRockSlabs { get; set; } = true;

    public bool RivetedMetal { get; set; } = true;

    public bool ConnectDifferentGlassColors { get; set; } = false;

    public bool InnerSeams { get; set; } = false;
}
