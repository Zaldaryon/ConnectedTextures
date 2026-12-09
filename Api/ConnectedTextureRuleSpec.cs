using System;
using Vintagestory.API.MathTools;

namespace ConnectedTextures.Api;

/// <summary>
/// Declarative connected texture rule shared across inline block attributes, client packs, and C# registration.
/// </summary>
public sealed class ConnectedTextureRuleSpec
{
    public string Source { get; set; } = string.Empty;

    public string[] Targets { get; set; } = Array.Empty<string>();

    public string[] Exclude { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Block texture slot code (e.g. "frame", "glass", "all", or "*" for all slots).
    /// </summary>
    public string TextureSlot { get; set; } = "*";

    public ConnectedTextureMode Mode { get; set; } = ConnectedTextureMode.Border;

    public TileOrder TileOrder { get; set; } = TileOrder.Default;

    /// <summary>
    /// Optional base texture override (primarily for border and linear overlay modes).
    /// </summary>
    public string? Base { get; set; }

    /// <summary>
    /// Optional ordered fallback list of base texture overrides (used when JSON "base" is an array).
    /// </summary>
    public string[]? BaseFallbacks { get; set; }

    /// <summary>
    /// 2x2 or 4-tile overlay texture path for border, overlay, and linear overlay modes.
    /// </summary>
    public string? Overlay { get; set; }

    /// <summary>
    /// Tile sheet or wildcard path for compact, full, simple, linear, repeat, and random modes.
    /// </summary>
    public string? Tiles { get; set; }

    /// <summary>
    /// Explicit array of tile paths (for random, repeat, or multi-file specs).
    /// </summary>
    public string[]? TileList { get; set; }

    /// <summary>
    /// Single tile path for top and fixed modes.
    /// </summary>
    public string? Tile { get; set; }

    public EnumColorBlendMode BlendMode { get; set; } = EnumColorBlendMode.Normal;

    /// <summary>
    /// When true in border mode, composites onto a transparent background instead of the block's base texture.
    /// </summary>
    public bool ReplaceBase { get; set; }

    /// <summary>
    /// When true in compositing modes (border/overlay/linear-overlay), removes opposite-edge
    /// discontinuities from the base texture at bake time via periodic-plus-smooth decomposition.
    /// </summary>
    public bool SeamlessBase { get; set; }

    /// <summary>
    /// When true in compositing modes (border/overlay), bakes per vanilla alternate texture instead of primary face only.
    /// </summary>
    public bool PreserveAlternates { get; set; }

    /// <summary>
    /// 6-bit BlockFacing mask (0 is a sentinel for Pillar mode indicating axis-derived side faces).
    /// </summary>
    public byte FaceMask { get; set; } = 0x3F;

    public ConnectPredicateSpec Connect { get; set; } = ConnectPredicateSpec.SameBlock();

    /// <summary>
    /// Optional cross-mod connection group name this target block joins automatically.
    /// </summary>
    public string? ConnectGroup { get; set; }

    /// <summary>
    /// Neighbor predicate describing the source block that spills onto targets in Overlay mode.
    /// </summary>
    public ConnectPredicateSpec? OverlaySource { get; set; }

    /// <summary>
    /// Pillar axis ("auto", "x", "y", or "z").
    /// </summary>
    public string Axis { get; set; } = "auto";

    public int RepeatWidth { get; set; }

    public int RepeatHeight { get; set; }

    public int[]? Weights { get; set; }

    /// <summary>
    /// Higher priority wins for the same (block, textureSlot, face). Defaults: inline=0, api=50, external=100.
    /// </summary>
    public int Priority { get; set; } = 50;

    /// <summary>
    /// When true, suppresses lower-priority rules for matching targets/slots/faces.
    /// </summary>
    public bool Disable { get; set; }

    /// <summary>
    /// Optional built-in pack category identifier (used only for built-in ConnectedTextures pack toggling).
    /// </summary>
    public string? PackCategory { get; set; }

    /// <summary>
    /// Optional built-in pack condition identifier (e.g. "sameGlassColor", "anyGlassColor").
    /// </summary>
    public string? PackCondition { get; set; }
}
