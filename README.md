# ConnectedTextures

Connected textures library and rendering engine for Vintage Story 1.22.0+ (.NET 10).

ConnectedTextures runs strictly on the client (`requiredOnServer: false`), works on vanilla multiplayer servers, bakes connected tiles on the CPU once during block texture atlas loading, and evaluates neighbor connections with zero hot-path allocations. Every connected face remains a single quad with native mipmaps, ambient occlusion, shaders, and full compatibility with vanilla 1.22 texture bleeding.

`v0.1.0` ships as a pure library and API with no vanilla block overrides enabled by default. Built-in vanilla packs (such as framed glass) are planned for `v0.2.0`.

## Installation

Drop `ConnectedTextures-0.1.0.zip` into your client `Mods` folder. Servers do not need this mod installed.

## Quick start for mod authors

### Inline inside `blocktypes/*.json` (soft dependency)

Vanilla Vintage Story syncs `block.Attributes` from server to client, so content mods can declare connected textures directly inside their block JSON with no C# code and no hard dependency. Players without ConnectedTextures installed simply see the block's normal `base` texture.

```json
{
  "code": "polishedstone",
  "textures": {
    "all": { "base": "mymod:block/stone/polished/{rock}" }
  },
  "attributes": {
    "connectedTextures": {
      "all": {
        "mode": "border",
        "overlay": "mymod:block/stone/polished/border-2x2",
        "blendMode": "Overlay",
        "connect": "sameBlock"
      }
    }
  }
}
```

For multi-texture JSON shapes (such as framed glass or panes), target only the material slot that should connect (for example `"frame"` or `"glass"`). Other slots on the same shape stay untouched.

### External client packs (`assets/<domain>/config/connectedtextures/*.json`)

Texture pack authors and compatibility mods can add rules without patching server blocktypes:

```json
[
  {
    "targets": ["game:glass-*"],
    "exclude": ["game:glass-quartz"],
    "texture": "frame",
    "mode": "border",
    "overlay": "mypack:block/glass/frame-2x2",
    "replaceBase": true,
    "connect": "sameBlock",
    "priority": 100
  }
]
```

Higher `priority` values win per `(block, textureSlot, face)`. Defaults are `0` for inline attributes, `50` for C# API registrations, and `100` for external JSON packs. Set `"disable": true` on a higher-priority rule to suppress lower-priority rules for specific blocks.

## Supported modes

All modes use tile `0` as the isolated tile by default (`"tileOrder": "default"`). Set `"tileOrder": "optifine"` on `compact`, `horizontal`, `vertical`, `pillar`, `horizontal+vertical`, or `vertical+horizontal` to load legacy OptiFine/Continuity sheets with zero runtime overhead.

| Mode | Artist input | Notes |
| --- | --- | --- |
| `border` | `overlay`: 1 `2x2` transparent PNG (`[0: isolated, 1: horizontal, 2: vertical, 3: inner corners]`) | Composites onto `base` with `blendMode` (`Normal`, `Overlay`, `Multiply`, etc.) or transparent (`replaceBase: true`). Collapses 47 states to 16 if tile 3 is empty. |
| `compact` | `tiles`: `5x1` strip or `0..4` (`[isolated, horizontal, vertical, interior, inner corners]`) | CPU-stitched into full single-quad tiles (no 4-subquad mipmap seams). |
| `full` | `tiles`: `12x4` sheet or `0..46` | Full 47-tile 8-way CTM. |
| `simple` | `tiles`: `4x4` sheet or `0..15` | 4-way cardinal CTM (`N=1, E=2, S=4, W=8`). |
| `horizontal` | `tiles`: `4x1`, `2x2`, or `0..3` | `[isolated, leftEnd, middle, rightEnd]`. |
| `vertical` | `tiles`: `4x1`, `1x4`, `2x2`, or `0..3` | `[isolated, topEnd, middle, bottomEnd]`. |
| `pillar` | `tiles`: `4x1`, `1x4`, `2x2`, or `0..3` | Follows block axis (`axis: "auto"|"x"|"y"|"z"`) and leaves end-caps untouched when `faces` is omitted. |
| `horizontal+vertical` | `tiles`: `7x1` or `0..6` | Horizontal joins take precedence; falls back to vertical. |
| `vertical+horizontal` | `tiles`: `7x1` or `0..6` | Vertical joins take precedence; falls back to horizontal. |
| `top` | `tile`: 1 PNG | Replaces horizontal sides (`faces` defaults to `"sides"`) when the block directly above matches `connect`. |
| `repeat` | `tiles` + `width` + `height` | World-coordinate repeating mural on both cubes and JSON shapes. |
| `random` | `tiles` + optional `weights` | Deterministic `MurmurHash3(x, y, z)` weighted variant selection. |
| `fixed` | `tile`: 1 PNG | Static face or texture slot replacement for client packs. |
| `overlay` | `overlay` (`2x2` transparent PNG) + `overlaySource` | Single-quad CPU-baked neighbor spill overlay; composes before vanilla 1.22 texture bleeding. |

## Connection predicates

`connect` accepts a string shorthand (`"sameBlock"`, `"sameBaseCode"`, `"sameMaterial"`) or an object combining any of:

- `match`: wildcard block codes (for example `["game:glass-*", "mymod:window-*"]`)
- `exclude`: wildcard exclusions
- `group`: cross-mod connection group name (blocks join via `connectGroup` on a rule, `block.Attributes["connectedTextureGroup"]`, or `IConnectedTexturesAPI.RegisterConnectionGroup`)
- `tag`: Vintage Story collectible tag name
- `attribute` and optional `value`: matches `block.Attributes`
- `predicate`: custom C# predicate ID registered via `IConnectedTexturesAPI.RegisterPredicate`
- `innerSeams`: when `true`, breaks connections to a neighbor if the block directly in front of that neighbor also matches `connect`

All JSON predicates compile once at texture load into dense `BlockId` bitsets.

## C# API (`ConnectedTextures.Api`)

Acquire the client API from `ConnectedTexturesModSystem`:

```csharp
var ctmApi = capi.ModLoader.GetModSystem<ConnectedTexturesModSystem>()?.Api;
```

`IConnectedTexturesAPI` exposes:

- `RegisterRule(ConnectedTextureRuleSpec rule)`
- `RegisterPredicate(string predicateId, IConnectedTexturePredicate predicate)`
- `RegisterConnectionGroup(string groupId, Func<Block, bool> matcher)`
- `TryResolveTextureSubId(..., IBlockAccessor blockAccessor, BlockPos pos, ...)` for `BlockEntity.OnTesselation`
- `TryResolveTextureSubId(..., Block[] chunkBlocksExt, int extIndex3d, ...)` for `Block.OnJsonTesselation`
- `RequestRebuild()`

## Client commands

- `.ctm reload`: reloads rules, bakes atlas tiles, refreshes inventory meshes, and marks nearby chunks dirty.
- `.ctm inspect`: shows active rules, bitmask, tile index, and resolved texture sub-ID for the block under your crosshair.
- `.ctm stats`: prints compiled block count, rule count, baked tiles, deduplicated tiles, and last bake duration.

## Building from source

Set `VINTAGE_STORY` to your Vintage Story 1.22+ installation directory (or install to a standard OS path), then run:

```bash
dotnet build -c Release
```

This outputs the packaged mod archive at `bin/ConnectedTextures-<version>.zip`. To also copy the archive into your Vintage Story `Mods` folder, pass `-p:DeployMod=true`.

## License

MIT. See [LICENSE](LICENSE).
