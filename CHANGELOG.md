# Changelog

## 0.2.1

- Preserved existing `ConnectedTexturesConfig.json` files that deserialize to `null` (empty or `null` JSON) with a warning instead of overwriting them on startup.
- Fixed `.ctm inspect` UV rotation estimation for non-boundary and rotated JSON faces (such as `slab-down` top faces and vertical glass slabs) by falling back to packed vertex normals when `XyzFaces` is `0`.
- Reloaded `ConnectedTexturesConfig.json` from disk on vanilla `/reload textures` events as well as `.ctm reload`.
- Made explicit `BaseFallbacks` handling and linear overlay cache keys consistent for C# API callers.

## 0.2.0

### Built-in vanilla connected textures pack

Added a configurable, client-only vanilla pack at `priority: 25` (automatically overridden by any third-party texture pack at default `priority: 100` or `"disable": true`), backed by 5 transparent `32x32`-per-tile overlays with zero duplicated vanilla base textures:

- `glass`: connects all 11 full glass blocks (`plain`, `quartz`, and 9 colored glass variants) on `#frame` with `innerSeams: true`.
- `glassSlabs`: connects all 121 glass slab variants across matching color and slab orientation (`free` and `snow`) on wide `#frame2` faces and narrow `#frame` edges.
- `polishedRock`: connects all vanilla polished rock blocks on the 6 outer faces (`north..down`) using each rock's live `{rock}-inside` texture, leaving chisel `inside-*` slots untouched.
- `polishedRockSlabs`: connects vanilla polished rock slabs across wide faces and horizontal narrow slab edges.
- `rivetedMetal`: connects all 23 new riveted metal blocks using vanilla plain metal sheets and plates as base textures.

### Configuration and commands

- Added `ModConfig/ConnectedTexturesConfig.json` with a master `Enabled` switch and per-category `VanillaPack` toggles (`Glass`, `GlassSlabs`, `PolishedRock`, `PolishedRockSlabs`, `RivetedMetal`, `ConnectDifferentGlassColors`, `InnerSeams`).
- Added `.ctm config` and `.ctm toggle <option>` client commands for live toggling and atlas/chunk rebuilds without restarting the game.
- Updated `.ctm reload` to re-read `ConnectedTexturesConfig.json` from disk.
- Improved `.ctm inspect` to derive actual JSON quad `uvRot` for rotated shapes and slabs.
- Added translations for all new command strings across all 34 supported languages.

### Engine and rule schema extensions

- `"texture"` now accepts a JSON array of texture slot names (for example `["north", "east", "south", "west", "up", "down"]`).
- `"base"` now accepts an ordered fallback array of texture paths.
- `horizontal`, `vertical`, and `pillar` modes now support `"overlay"` compositing over `"base"` (or `"replaceBase": true`).
- `{variant}` placeholders now expand inside `connect` and `overlaySource` predicates (`match`, `exclude`, `group`) as well as `base` fallback arrays.
- Explicit `"base"` overrides in `border` and linear overlay modes now upload the clean override base for fully surrounded interior faces instead of reusing the block's bordered source texture.
- Renamed the alternative tile ordering option to `"tileOrder": "classic"` (`TileOrder.Classic`, also accepting `"legacy"`) for a generic, Vintage Story native schema.

## 0.1.0

- Initial client-only library release targeting Vintage Story 1.22.0+ (`.NET 10`).
- Implemented all 14 connected texture modes, startup CPU atlas baking with 64-bit pixel-hash deduplication, zero-allocation O(1) `BlockIdBitset` evaluation, 1:1 partial-UV preservation on JSON models, vanilla 1.22 texture bleeding composition, diagonal chunk edge dirtying, `/reload textures` support, frozen v1 `ConnectedTextures.Api`, `.ctm` client commands, and 34-language localization.
