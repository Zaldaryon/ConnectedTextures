# ConnectedTextures

Connected textures library and rendering engine for Vintage Story 1.22.0+ (.NET 10).

ConnectedTextures runs strictly on the client (`requiredOnServer: false`), works on vanilla multiplayer servers, and leaves saves completely untouched. You can add it to or remove it from an existing world at any time without affecting blocks or world data. Connected tiles are baked on the CPU once during block atlas loading and resolved with zero hot-path allocations. Every connected face stays a single quad with native mipmaps, ambient occlusion, shaders, and full compatibility with vanilla 1.22 texture bleeding.

`v0.1.0` ships as a pure library and API with no vanilla block overrides enabled by default. Installing it on its own will not change vanilla blocks until you also add a mod or texture pack that defines connected texture rules. A built-in, toggleable vanilla pack (framed glass and other connectable vanilla blocks) is planned for `v0.2.0`.

## Installation

Download `ConnectedTextures-0.1.0.zip` from Releases and place it in your Vintage Story `Mods` folder. Server installation is not required, and uninstalling the mod simply restores vanilla block textures.

## Quick start for mod and pack authors

You can configure connected textures in two ways: inline inside a mod's `blocktypes/*.json` (soft dependency), or externally in a client-side texture pack under `assets/<domain>/config/connectedtextures/*.json`.

### Option 1: Inline inside `blocktypes/*.json` (no hard dependency)

Vanilla Vintage Story syncs `block.Attributes` from server to client, so content mods can declare connected textures directly inside their block JSON with no C# code and no server requirement. Players without ConnectedTextures installed simply see the block's normal `base` texture.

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

Variant placeholders such as `{rock}` or `{color}` are expanded automatically in texture paths. For multi-texture JSON shapes (such as framed glass or panes), target only the material slot that should connect (for example `"frame"` or `"glass"`). All other texture slots on the same shape remain untouched.

### Option 2: External client packs (`assets/<domain>/config/connectedtextures/*.json`)

Texture pack authors and compatibility mods can attach rules to vanilla or modded blocks without patching `blocktypes`:

```text
my-ctm-pack/
├── modinfo.json
└── assets/
    └── mypack/
        ├── config/
        │   └── connectedtextures/
        │       └── glass.json
        └── textures/
            └── block/
                └── glass/
                    └── frame-2x2.png
```

Example `assets/mypack/config/connectedtextures/glass.json`:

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

Higher `priority` values win per `(block, texture, face)`. Default priorities are `0` for inline attributes, `50` for C# API registrations, and `100` for external JSON packs. Set `"disable": true` on a higher-priority rule to turn off lower-priority rules for specific blocks, texture slots, or faces.

### Drawing a `2x2` texture (`border` and `overlay` modes)

The `border` and `overlay` modes use a single square `2x2` transparent PNG divided into 4 equal tiles (each tile must have even width and height, such as `32x32` per tile on a `64x64` sheet):

```text
+-------------------+-------------------+
| 0: isolated       | 1: horizontal     |
| (all 4 outer      | (top + bottom     |
|  edges)           |  edges only)      |
+-------------------+-------------------+
| 2: vertical       | 3: inner corners  |
| (left + right     | (4 small inner    |
|  edges only)      |  corner dots)     |
+-------------------+-------------------+
```

If tile `3` (inner corners) is completely transparent in `border` mode, ConnectedTextures detects it automatically and collapses the 47 states down to 16 atlas tiles. When `replaceBase` is `false`, fully surrounded interior faces reuse the block's original texture at zero extra atlas cost.

## Supported modes

All modes use tile `0` as the isolated tile by default (`"tileOrder": "default"`). Set `"tileOrder": "optifine"` on `compact`, `horizontal`, `vertical`, `pillar`, `horizontal+vertical`, or `vertical+horizontal` to load legacy OptiFine or Continuity sheets with zero runtime overhead.

The `tiles` property accepts a single spritesheet PNG, a wildcard folder path (for example `"mypack:block/glass/ctm/*"`), or an explicit JSON array of tile paths.

| Mode | Required texture field | Layout and behavior |
| --- | --- | --- |
| `border` | `overlay`: 1 `2x2` transparent PNG | Composites onto the block's base texture with `blendMode` (`Normal`, `Overlay`, `Multiply`, etc.) or onto transparency (`replaceBase: true`). Collapses 47 states to 16 when tile 3 is empty. |
| `compact` | `tiles`: `5x1`, `1x5`, `3x2` sheet, or 5 files | `[0: isolated, 1: horizontal, 2: vertical, 3: interior, 4: inner corners]`. CPU-stitched into full single-quad tiles with no 4-subquad mipmap seams. |
| `full` | `tiles`: `12x4` sheet or 47 files | Full 47-tile 8-way connected textures. |
| `simple` | `tiles`: `4x4` sheet or 16 files | 4-way cardinal connected textures (`N=1, E=2, S=4, W=8`). |
| `horizontal` | `tiles`: `4x1`, `2x2`, or 4 files | `[0: isolated, 1: leftEnd, 2: middle, 3: rightEnd]`. |
| `vertical` | `tiles`: `4x1`, `1x4`, `2x2`, or 4 files | `[0: isolated, 1: topEnd, 2: middle, 3: bottomEnd]`. |
| `pillar` | `tiles`: `4x1`, `1x4`, `2x2`, or 4 files | Follows block axis (`axis`: `"auto"`, `"x"`, `"y"`, or `"z"`) and leaves end-caps untouched when `faces` is omitted. |
| `horizontal+vertical` | `tiles`: `7x1` or 7 files | Horizontal joins take precedence; falls back to vertical. |
| `vertical+horizontal` | `tiles`: `7x1` or 7 files | Vertical joins take precedence; falls back to horizontal. |
| `top` | `tile`: 1 PNG | Replaces horizontal sides (`faces` defaults to `"sides"`) when the block directly above matches `connect`. |
| `repeat` | `tiles` + `width` + `height` | World-coordinate repeating mural on both cubes and JSON shapes. |
| `random` | `tiles` + optional `weights` | Deterministic `MurmurHash3(x, y, z)` weighted variant selection. |
| `fixed` | `tile`: 1 PNG | Static face or texture slot replacement for client packs. |
| `overlay` | `overlay` (`2x2` PNG) + `overlaySource` | Single-quad CPU-baked neighbor spill overlay; composes before vanilla 1.22 texture bleeding. |

## Rule JSON reference

| Field | Default | Description |
| --- | --- | --- |
| `targets` | Block code (inline) | Wildcard block code or array of codes (for example `["game:glass-*"]`). Required in external packs. |
| `exclude` | `[]` | Wildcard block codes excluded from `targets`. |
| `texture` | `"*"` | Target texture slot name (for example `"frame"`, `"up"`, or `"*"` for all slots). |
| `mode` | Required | One of the 14 modes listed above (unless `disable: true`). |
| `overlay`, `tiles`, `tile` | Mode-dependent | Texture asset path, wildcard path, or array of paths. Paths omit `textures/` and `.png` by default. |
| `base` | Block's own texture | Optional base texture override for `border` mode. |
| `blendMode` | `"Normal"` | Vintage Story `EnumColorBlendMode` used when compositing `border` or `overlay` (`Normal`, `Overlay`, `Multiply`, `Screen`, etc.). |
| `replaceBase` | `false` | In `border` mode, draws onto a transparent canvas instead of compositing over the block's base texture. |
| `preserveAlternates` | `false` | In `border` and `overlay` modes, bakes connected variants separately for each vanilla alternate texture on the block. |
| `tileOrder` | `"default"` | `"default"` (`0 = isolated`) or `"optifine"` (remaps OptiFine/Continuity indices at load time). |
| `faces` | `"all"` (`"sides"` for `top`) | Face filter: `"all"`, `"sides"`, `"horizontal"`, `"vertical"`, or any combination of `"north"`, `"east"`, `"south"`, `"west"`, `"up"`, `"down"`. |
| `connect` | `"sameBlock"` | Connection predicate (string shorthand or predicate object). |
| `connectGroup` | None | Cross-mod group name that matching target blocks automatically join. |
| `overlaySource` | Required for `overlay` | Predicate describing which neighbor blocks spill onto `targets`. |
| `axis` | `"auto"` | Pillar orientation for `pillar` mode: `"auto"`, `"x"`, `"y"`, or `"z"`. |
| `width`, `height` | Required for `repeat` | Grid dimensions of the repeating mural. |
| `weights` | Equal weights | Optional integer weight array for `random` mode. |
| `priority` | `0` inline / `50` API / `100` external | Higher values override lower values for the same `(block, texture, face)`. |
| `disable` | `false` | Suppresses lower-priority rules for matching targets, texture slots, and faces. |

## Connection predicates

`connect` (and `overlaySource`) accept a string shorthand (`"sameBlock"`, `"sameBaseCode"`, `"sameMaterial"`) or an object combining any of:

- `match`: wildcard block codes (for example `["game:glass-*", "mymod:window-*"]`)
- `exclude`: wildcard exclusions
- `group`: cross-mod connection group name (blocks join via `connectGroup` on a rule, `block.Attributes["connectedTextureGroup"]`, or `IConnectedTexturesAPI.RegisterConnectionGroup`)
- `tag`: Vintage Story collectible tag name
- `attribute` and optional `value`: matches `block.Attributes`
- `predicate`: custom C# predicate ID registered via `IConnectedTexturesAPI.RegisterPredicate` (supported on `connect`)
- `innerSeams`: when `true`, breaks connections to a neighbor if the block directly in front of that neighbor also matches `connect` (useful for recessed glass and concave corners)

All JSON predicates compile once during texture loading into dense `BlockId` bitsets for O(1) neighbor checks.

### Cross-mod connection example

Two unrelated mods can connect their glass blocks without depending on each other by sharing a `connectGroup` string (or setting `"connectedTextureGroup": "framed-glass"` in `block.Attributes`):

```json
{
  "targets": ["mymod:window-*"],
  "texture": "frame",
  "mode": "border",
  "overlay": "mymod:block/window/frame-2x2",
  "replaceBase": true,
  "connectGroup": "framed-glass",
  "connect": {
    "group": "framed-glass",
    "innerSeams": true
  }
}
```

## C# API (`ConnectedTextures.Api`)

Acquire the client API from `ConnectedTexturesModSystem` inside `StartClientSide`:

```csharp
var ctmApi = capi.ModLoader.GetModSystem<ConnectedTexturesModSystem>()?.Api;
if (ctmApi != null)
{
    ctmApi.RegisterConnectionGroup("framed-glass", block => block.Code?.Path.StartsWith("myglass-") == true);
}
```

`IConnectedTexturesAPI` exposes:

- `RegisterRule(ConnectedTextureRuleSpec rule)`
- `RegisterPredicate(string predicateId, IConnectedTexturePredicate predicate)`
- `RegisterConnectionGroup(string groupId, Func<Block, bool> matcher)`
- `TryResolveTextureSubId(..., IBlockAccessor blockAccessor, BlockPos pos, ...)` for `BlockEntity.OnTesselation`
- `TryResolveTextureSubId(..., Block[] chunkBlocksExt, int extIndex3d, ...)` for `Block.OnJsonTesselation`
- `RequestRebuild()`

## Client commands

While authoring packs, you can edit JSON or PNG assets and reload live in-game without restarting Vintage Story:

- `.ctm reload`: reloads rules, bakes atlas tiles, refreshes inventory meshes, and redraws loaded chunks.
- `.ctm inspect`: shows active rules, bitmask, tile index, and resolved texture sub-ID for the block under your crosshair.
- `.ctm stats`: prints compiled block count, rule count, baked tiles, deduplicated tiles, and last bake duration.

Vanilla `/reload textures` is also hooked automatically and rebuilds connected tiles cleanly.

## Building from source

Set `VINTAGE_STORY` to your Vintage Story 1.22+ installation directory (or install to a standard OS path), then run:

```bash
dotnet build -c Release
```

This outputs the packaged mod archive at `bin/ConnectedTextures-<version>.zip`. To also copy the archive into your Vintage Story `Mods` folder, pass `-p:DeployMod=true`.

## License

MIT. See [LICENSE](LICENSE).
