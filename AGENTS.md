# Deathborn — Agent Guide

## Shared combat / protocol data (single source of truth)

Authoritative JSON lives under [`shared/`](shared/):

| File | Purpose |
|------|---------|
| `shared/abilities.json` | Damage, hitRange, heal, HoT — used by **server** and **client** |
| `shared/protocol.json` | Wire protocol version gates |

**Do not** duplicate combat numbers in `Config.cs` or a second abilities file. Edit `shared/abilities.json` only.

- **Client:** embeds `shared/abilities.json` via `Deathborn.Client.csproj`; read through `SharedAbilities` / `Config.*Damage` / `Config.*Range` wrappers.
- **Server:** Go `//go:embed` cannot use `..` paths, so `scripts/sync_shared_embeds.py` copies into `server/internal/game/abilities/` and `server/internal/protocol/`. Run `task sync:shared` (also a dependency of `task build` / `task dev:server`). A unit test fails if the embed copy is stale.

Client-only presentation (cooldowns, names, VFX timing) may stay in `AbilityCatalog` / `Config` consts.

---

## Zones, resource nodes, mob loot (server-authoritative)

- **Zones:** `shared/zones.json` lists the safe towns (`kind`, `safe`, tile centre or `"anchor": "spawn"`, half size in tiles). Sync with `py -3 scripts/sync_shared_embeds.py`; `TestZonesEmbedMatchesShared` fails when the copy is stale. The server sends zones in `welcome`. Client towns come from `WorldZones.SetServerZones`. `worldmap/foliage.go` (`townExclusions`) keeps its own copy of the towns so no trees or rocks grow there; `TestFoliageTownsMatchZones` fails when the two differ or a town is not on land. Move a town in both places.
- **Resource nodes:** one node per tree (`worldmap.Map.TreePositions()`), then one per ore rock (`OrePositions()`), built in `game.NewWorld`. Tree ids come first so they do not shift when rocks change. Gather with `gather {nodeId}`; the server checks reach (64 px), level, depletion, and bag space, and broadcasts a `chop` / `mine` player action. The client keeps node interactables invisible and within 60 px; `WorldFoliage.ApplyResourceNodes` links nodes to sprites, so depleted trees draw as stumps and depleted rocks as bare rock.
- **Mob and boss loot:** `npcDef.drops` and the shared `bossLoot` table in `game/loot_tables.go`. Loot rolls on the killing blow in `net/mob_loot.go` and lands as ground drops. Item ids must exist in `ItemCatalog.cs` (materials use `ItemKind.Produce`).
- **Respawn:** killed mobs return 90 s later at their spawn point (`mobRespawn` in `npcs.go`). Bosses do not respawn here.

## UI kit (Farm RPG chrome)

All windows, menus, toasts and tooltips use `Rendering/FarmRpgUi.cs`, cut from the Farm RPG UI sheets in `Content/Ui/FarmRpg/` and drawn at whole-pixel scale.

- **Panels:** `DrawWindowPanel` (full window, 2x frame), `DrawCompactPanel` (tooltips, toasts, menus, buff cards), `DrawInsetPanel` (recessed wells for lists and logs).
- **Titles and rules:** `DrawTitlePlate` (pill on a window's top edge), `DrawSectionHeader` (label plus rule), `DrawDivider` (ornamental rule).
- **Controls:** `DrawButton` (tan, or rose for danger; `ButtonHeight` = 32), `DrawIconButton` / `DrawCloseButton`, `DrawToggle` (checkbox), `DrawSlider`, `DrawBar`, `DrawScrollbar`.
- **Spacing:** use `Gap`, `SectionGap` and `ButtonHeight` rather than new magic numbers. Windows get 20px side padding from `UiWindow`.
- **Text:** draw through `Rendering/UiText.cs` (`Draw`, `DrawRight`, `DrawCentered`, `Wrap`, `Truncate`, `Number`). It filters characters the font lacks, and `Number` formats with the invariant culture (OS-locale separators crashed the font before). Wrap or truncate anything that can be long; never let text run past a panel.
- **Windows:** subclass `Ui/UiWindow.cs`. Override `MeasureContentHeight` to size the window to its content, and `DrawOverlay` for hover tooltips (`Ui/UiTooltip.cs`).
- **Toasts:** `GameNotificationOverlay.Push` merges repeats of the same title and subtitle into one card with a count, so pushing on every event is fine.
- **Zone banner:** `WorldScreen.UpdateZonePresence` only switches zones after `ZoneSettleSeconds` and announces a zone at most once per `ZoneRepeatCooldownSeconds`.

### Previewing UI without a server

Set `DEATHBORN_UI_PREVIEW` to a folder and run a Debug build. The client draws every window and overlay with sample data into PNGs and exits (`Dev/UiPreview.cs`):

```bash
cd client/Deathborn.Client && dotnet build -c Debug
cd bin/Debug/net8.0 && DEATHBORN_UI_PREVIEW="C:/temp/ui" DEATHBORN_SKIP_UPDATE=1 dotnet Deathborn.Client.dll
```

Add a scene there when you add a window or overlay.

### Material icons

`scripts/install_farm_rpg_materials.py` crops icons for logs, ores, bars and mob loot into `Content/Icons/materials/` and registers them; `Rendering/MaterialIconAtlas.cs` loads them. Add new material item ids to both.

## Asset drop zone (`import/`)

Repo-root [`import/`](import/) is the **staging inbox** for raw drops: sound effects, music, sprites, tiles, fonts, UI art, etc.

### Workflow

1. You (or the user) drop files/folders into `import/` — pack layout and vendor names are fine here.
2. When the user says to use / install something from `import/`, the agent **moves or copies** it into the correct runtime tree under `client/Deathborn.Client/Content/`.
3. **Sort and categorize** into child dirs matching existing conventions (do not dump everything flat).
4. **Strip pack / company / shop names** from destination folder and file names. Runtime paths must be Deathborn-owned (role + category), not vendor branding.
5. Register new loadable assets in `Content.mgcb` when required; wire code/loaders if needed.
6. Keep a short license note next to the installed asset when the drop includes one (e.g. `*.LICENSE` beside fonts).
7. After a successful install, remove the processed items from `import/` (leave unrelated drops alone).

`import/` contents are **gitignored** (except `import/README.md`) — staging only. Committed runtime assets live under `Content/`.

### Naming rules (destinations)

| Bad (do not use) | Good |
|------------------|------|
| `…/FarmRpg/…`, `…/Farm RPG - Tiny Asset Pack…` | `Characters/Enemies/slimes/`, `Tiles/grass/`, `Decorations/trees/` |
| `…/TinyRpg/…`, `…/Rpg/` as pack label | `Characters/Npcs/`, role-based folders |
| `font_Pix3M_ccby/alagard.ttf` | `Fonts/alagard.ttf` (optional `Fonts/pixel/` if grouping) |
| Pack-prefixed filenames (`farmrpg_grass.png`) | Descriptive names (`grass_elev1.png`, `sword-swing-sfx.mp3`) |

Existing legacy paths that still contain `FarmRpg` / vendor folders are historical; **new installs from `import/` must not add pack names**. Prefer matching the cleanest nearby convention, or a role-based folder if none fits.

### Where things go

| Kind | Destination under `Content/` | Notes |
|------|------------------------------|--------|
| Sound effects | `Audio/Sfx/<Category>/` | Categories today: `Battle`, `Farming`, `Fishing`, `Heal`, `World`. Add a new category folder only when none fit. Prefer `*-sfx.mp3` (or match neighbors). |
| Music | `Audio/Songs/` | Full tracks / loops. |
| Fonts | `Fonts/` | `.ttf` / `.otf` + license file; SpriteFont defs as `.spritefont` when needed. |
| Player / NPC / enemy sprites | `Characters/…` | By role: layers, enemies, buildings, npcs — **no pack name in path**. |
| Tiles / terrain | `Tiles/…` | Group by set or biome (`grass`, `water`, `house`, …). |
| Props / foliage | `Decorations/…` | Trees, bushes, rocks, etc. |
| UI chrome | `Ui/…` | Panels, HUD, inventory frames. |
| Logos / marketing art | `Images/…` | e.g. `Images/Logos/`. |
| Icon atlases | `Icons/` | Ability / cosmetic sheets. |
| Cursors | `Cursors/` | |
| Tiled maps | `Maps/…` | Follow existing dungeon / overworld layout. |
| Weather | `Weather/` | Rain overlays, etc. |

If unsure which category: inspect siblings under `Content/`, then ask only when the choice would be ambiguous or overwrite existing assets.

### Install checklist (agents)

When the user points at `import/…`:

1. List what was dropped and infer type(s).
2. Choose destination dirs using the table above; create child folders as needed.
3. Rename paths/files to strip company/pack/shop/author branding (keep descriptive asset names and license attribution files).
4. Copy/move into `Content/…`, update `Content.mgcb`, and update loaders/code if paths changed.
5. Delete the processed drop from `import/`.
6. Summarize what landed where.

---

## Player character sprites (Farm RPG)

**Active player pipeline** — modular Farm RPG layers only. Legacy Swordsman V1/V2 systems have been removed.

Authoritative manifest: [`client/Deathborn.Client/Content/Characters/FarmRpg/manifest.json`](client/Deathborn.Client/Content/Characters/FarmRpg/manifest.json)

### Quick facts

- **Body type id:** `farm_rpg` (`CharacterAnimationCatalog.FarmRpg`)
- **Source pack:** `Content/Characters/Farm RPG - Tiny Asset Pack - (All in One)/` (vendor art — not loaded at runtime)
- **Runtime layers:** `Content/Characters/FarmRpg/layers/<layer-id>/<clip>.png`
- **Cell size:** 32×32 px; 4 directions × N frames in one horizontal strip per layer
- **Direction order:** down, up, right, left (`FacingDirection` / `FarmRpgAnimationSpecs.DirectionIndex`)
- **Facing:** diagonals snap to the dominant axis (4 directions only)

### Clips

| Clip file | Game clip |
|-----------|-----------|
| `idle` | Idle, Cast |
| `walk` | Walk |
| `run` | Run, Roll |
| `attack` | Attack |
| `hurt` | Hurt |
| `death` | Death |

### Install / refresh layers

```bash
python scripts/install_farm_rpg_player.py
```

Copies modular layers from the vendor pack into `FarmRpg/layers/` and registers PNGs in `Content.mgcb`.

### Client code map

| File | Role |
|------|------|
| `Rendering/Characters/FarmRpgCharacterSprites.cs` | Loads skin/eyes/equipment layer sheets |
| `Rendering/Characters/FarmRpgAnimationSpecs.cs` | Frame counts, durations, direction mapping |
| `Rendering/Characters/CharacterRenderer.cs` | Layer compositor |
| `Rendering/Characters/SpriteAssembler.cs` | Resolves layer stack per clip |
| `Rendering/Characters/CharacterLayerCatalog.cs` | Equipment item id → Farm layer mapping |
| `Rendering/Facing.cs` | 4-way cardinal facing (down, up, right, left) |

**Draw order (bottom → top):** Body (skin) → Eyes → Chest → Hair → Weapon.

**Appearance:** `CharacterAppearance` selects skin/eye/hair layer ids; `CharacterEquipment` selects outfit and weapon ids (`farm-*` prefix in catalog).

### When adding a new layer

1. Add the layer to `scripts/install_farm_rpg_player.py` `LAYERS` dict (or copy manually from vendor pack).
2. Run `python scripts/install_farm_rpg_player.py`.
3. Add item id to `CharacterLayerCatalog.cs` and `FarmRpg/manifest.json` if new equipment slot.

Missing layer PNGs are skipped gracefully — partial fallback until art is installed.

### World NPCs (Tiny RPG)

**Active NPC pipeline** — horizontal-strip sprites from the Tiny RPG Character pack.

NPC sprites live under `Content/Characters/Rpg/` and load via `TinyRpgCharacterSprites.cs` — separate from the player Farm RPG system.

### Farm RPG slimes

Hostile slimes use Farm RPG enemy art (`Content/Characters/FarmRpg/Enemies/slimes/`).

- **Sprite ids:** `slime_{color}_{size}` — colors `blue|black|golden|green|pink|purple`, sizes `small|normal|big`
- **Install:** `python scripts/install_farm_rpg_slimes.py`
- **Client:** `Rendering/FarmRpgSlimeSprites.cs`; size drives display scale / hit metrics
- **Server:** `forest_slime` spawns roll a random color×size variant (HP/radius/damage scale with size)

### Farm RPG player house

Homestead exterior uses the **2nd bottom** Tiny House example (orange cottage) plus a wooden fence yard.

- **House install:** `python scripts/install_farm_rpg_tiny_house.py`
- **Fence install:** `python scripts/install_farm_rpg_fence.py`
- **Interior tiles:** `python scripts/install_farm_rpg_house_tileset.py`
- **Furniture:** `python scripts/install_farm_rpg_furniture.py` crops beds, sofas, shelves, curtains etc. into `Content/Furniture/`. Placeable ids must match server `furnitureTypes` (`game/housing.go`) and `FurnitureSprites.PlaceableTypes`.
- **Runtime:** `tiny_house_orange.png`, `fence_wood.png`, `tileset_house.png`
- **Client:** `FarmRpgHouseSprites`, `FarmRpgFenceSprites`, `FarmRpgHouseInteriorTiles`, `HouseInteriorRenderer`, `FurnitureSprites`, `HousingCollision`
- **Enter:** press E in the door approach, or click the door plate when in range. Walking into the door does not enter (it was too easy to trigger by accident)
- **Interior layout:** 26 x 15 tiles, bedroom | hall | kitchen, defined twice and kept in sync: server `game/interior_layout.go` and client `Gameplay/HouseInteriorLayout.cs` (walls, doorways, exit gap)
- **Decorate:** H inside your own house; Tab / wheel picks a piece, left click places (snapped to 8 px), right click removes (`remove_furniture`)
- **Collision:** cottage body blocks movement except door approach; interior walls come from the layout above
- **Depth:** the cottage and each fence cell are Y-sorted with players outside, and the cottage fades while the local player is behind it; furniture is Y-sorted with players inside
- **Preview:** `DEATHBORN_UI_PREVIEW=<folder>` renders `9-interior.png` and `10-yard.png` without a server
- **Safe haven:** house plot bounds disable PvP; monsters cannot enter the plot

### Homestead farming (Stardew-style)

Players till, plant, water, and harvest on their **fenced homestead yard**, and keep a few farm animals. Art is from the Tiny Farm RPG pack, installed without vendor path names.

- **Install:** `python scripts/install_farm_rpg_farming.py`
- **Runtime:** `Content/Crops/`, `Content/Tiles/farm/`, `Content/Characters/Animals/farm/`, `Content/Icons/farm/`
- **Loop:** hoe tills grass in the plot → plant seeds on tilled soil → watering can wets the tile (~90s) → crops grow only while wet → harvest when ready (some crops regrow)
- **Animals:** place chicken/cow/sheep/pig from inventory; wander in the yard; feed; collect eggs/milk/wool
- **Starter kit:** granted with the homestead (hoe, watering can, seeds, chicken, cow, sheep, feed)
- **Server:** `internal/game/farm.go`, `farm_world.go`; house `farm` JSONB (`migrations/0011_house_farm.sql`)
- **Client:** `FarmCatalog`, `FarmRenderer`, `FarmCropSprites`, `FarmAnimalSprites`, `FarmIconAtlas`
- **Wire:** `farm_action` (till/water/plant/harvest/place_animal/feed/collect/pet)

Keep crop stage counts and item ids in sync between `FarmCatalog.cs` and `server/internal/game/farm.go`.

### Shoreline fishing (Stardew-style)

Cast from land into adjacent water with a **fishing rod**. The existing minigame lands a real fish; art is from the Tiny Farm RPG pack (icons, splash, wait/reel clips).

- **Install:** `python scripts/install_farm_rpg_fishing.py` and `python scripts/install_farm_rpg_player.py` (adds `fish_wait` / `fish_reel` layers)
- **Runtime:** `Content/Icons/fish/`, `Content/Props/water/splash.png`, `Characters/FarmRpg/layers/*/fish_*.png`
- **Loop:** select fishing rod → click water from the shore → wait for a bite → keep the fish in the green bar → catch grants fish + Fishing XP. Worm bait is consumed on a successful catch and improves rares.
- **Water:** inland lakes vs ocean (water connected to the map border) use different fish tables
- **Starter:** fishing rod + worm bait on new characters; existing characters get the kit on next login if they have bag space
- **Server:** `internal/game/fishing.go`, `fishing_world.go`; wire `fish_action` (`start` / `catch` / `cancel`)
- **Client:** `FishCatalog`, `FishIconAtlas`, `FishingFx`, fishing poses on `CharacterClip.FishWait` / `FishReel`

Keep fish item ids in sync between `FishCatalog.cs` and `server/internal/game/fishing.go`.

### Mining and the town forge

Ore rocks grow in veins and a public furnace and anvil stand in Starter Town. Art is from the Tiny Farm RPG pack.

- **Install:** `python scripts/install_farm_rpg_mining.py` (ore rocks, furnace, anvil), `python scripts/install_farm_rpg_materials.py` (sword icons), `python scripts/install_farm_rpg_player.py` (`chop` clip, `tool-axe` and `tool-pickaxe` layers)
- **Runtime:** `Content/Decorations/rocks/ore_rocks.png`, `Content/Decorations/workbenches/`, `Content/Icons/materials/*_sword.png`
- **Veins:** `worldmap/ore_rocks.go` picks a few 24-tile regions and scatters rocks in them, clear of trees and towns. Iron only appears 220+ tiles from spawn (through PvP land); copper starts about 80 tiles out. Rocks are solid props in the foliage index; the client draws and collides them from the node list (`large` picks the double boulder), so only the collider numbers are mirrored in `WorldFoliage.cs`.
- **Forge:** `worldmap/forge.go` places the furnace and anvil north of spawn (sent as `stations` in `welcome`). The furnace smelts ore into bars (the same recipes a homestead kitchen runs); the anvil forges bars into swords. Wire: `smith_action {station, itemId, slot}` → `smith_result`. The client uses the selected item, or else the best ore or bars in the bag.
- **Swords:** copper sword (2 copper bars, smithing 1, +2) and iron sword (3 iron bars, smithing 20, +4). The bonus is added to `slash` hits on the server for the best forged sword in the bag (`World.SwordStrikeBonus`), so losing the bag on death loses it.
- **Server:** `internal/game/forge.go`; **Client:** `WorldScreen.TrySmithAtStation`, `WorldFoliage` (`FoliageKind.Ore`, `FoliageKind.Station`)

Keep forge recipes in sync between `game/forge.go` (`forgeRecipes`) and `WorldScreen.ForgeRecipes`.

### Homestead cooking

Cook meals at a **kitchen pot** (starter furniture in the east kitchen room) or a placed **fireplace**. Art is from the Tiny Farm RPG pack (pot strip + food icons).

- **Install:** `python scripts/install_farm_rpg_cooking.py`
- **Runtime:** `Content/Furniture/kitchen.png`, `Content/Icons/cook/`
- **Loop:** enter the cottage → select an egg, crop, or fish on the hotbar → click the pot (or E while in range) → meal + Cooking XP. Eat meals from the hotbar like potions (HP / stamina).
- **Recipes:** fried egg (chicken egg), parsnip soup, baked potato, pumpkin pie, bread (wheat), jam (strawberry), baked fish (any fish)
- **Server:** `internal/game/cooking.go`, `cooking_world.go`; wire `cook_action`
- **Client:** `CookCatalog`, `CookIconAtlas`, `FurnitureSprites`

Keep recipe result ids in sync between `CookCatalog.cs` and `server/internal/game/cooking.go`.

---

## Farm RPG terrain (elevated land & water)

Authoritative reference: [`.tile_debug/farmrpg_guide.json`](.tile_debug/farmrpg_guide.json)

### Quick facts

- **Tile size:** 16×16 px art and **16 px** world collision cells; renderer draws at native size.
- **Vendor pack:** `Content/Characters/Farm RPG - Tiny Asset Pack - (All in One)/Tileset/`
- **Runtime tiles:** `Content/Tiles/FarmRpg/` (installed via `scripts/install_farm_rpg_terrain.py`)
- **Elevation levels:** Tiled authoring uses `ground_N` / `water_N` (N≥1); import writes elevation **N** for both (water stays non-walkable). Empty cells → `-1`. Legacy autotile/generators may still use `0` shoreline.
- **Grass autotile origin:** column 5, row 1; plain fill cell (9, 2). Do **not** use (4, 14) — that is tilled soil.
- **Shoreline:** grass↔water transitions from `grass_water.png` land origin (4, 8).
- **Water fill:** solid `water_fill.png` (16×16 cyan tile).

### Render layer order (bottom → top)

1. Water autotile + animated open-water frames
2. For each elevation `0 … max`:
   - Shadows under tier (elevation ≥ 1, offset one tile south)
   - Grass tops (autotiled; shoreline uses grass-water sheet on elev 0)
   - South-facing cliff lips + bases (cols 16–19, rows 17–18 on grass sheet)
3. Props / foliage (Y-sorted)

### Autotile mask (4-neighbour)

`mask = (N_same << 3) | (E_same << 2) | (S_same << 1) | W_same`

- **Same** = neighbor elevation ≥ cell elevation (plateaus) or adjacent land/water for shoreline tiles.

### World data files

| File | Purpose |
|------|---------|
| `shared/world/swarovia_mainland_collision.bin` | Land/water walkability (`REAL` v1) |
| `shared/world/swarovia_mainland_elevation.bin` | Per-cell elevation (`ELEV` v2) |

Regenerate:

```bash
python scripts/generate_world_collision.py
python scripts/generate_world_elevation.py
```

### Client code map

| File | Role |
|------|------|
| `Rendering/FarmRpgTerrain.cs` | Multi-elevation draw (grass, cliffs, shadows) |
| `Rendering/WaterTiles.cs` | Water fill + animated open water |
| `Rendering/TerrainLandTiles.cs` | Flat fallback when no elevation data |
| `Game/WorldMap.cs` | Loads collision + elevation, orchestrates draw passes |
| `Rendering/WorldFoliage.cs` | Farm RPG trees, bushes, rocks on elevation ≥ 1 land |

### Foliage (Farm RPG)

Runtime copies under `Content/Decorations/FarmRpg/` — pine/maple trees, deep-forest bushes, seasonal stones, water props.

Install / refresh:

```bash
python scripts/install_farm_rpg_terrain.py
```

### When editing terrain

1. Read `.tile_debug/farmrpg_guide.json` for autotile origins and cliff rows.
2. Keep south drops to **one** elevation step for land-to-land.
3. After changing vendor art or elevation data, rerun the install script and rebuild content.

---

## Performance pitfalls (FPS / movement)

Dev log: `client/Deathborn.Client/bin/Debug/net8.0/logs/fps-dips.log` (phase marks: `poll`, `move`, `clouds`, …).

### Never full-scan the 2048×2048 elevation / ramp grid on the move hot path

**Bug (fixed):** `RampTreadAtWorld`, `RampEngagedAtWorld`, and `RampTreadCellId` (client `Game/WorldMap.cs`; server `server/internal/worldmap/elevation.go`) used to iterate **every** ramp/elevation cell. Walking called them several times per `ResolveMove` → ~55–75ms `move=` dips and ~15 FPS while idle frames were ~3ms.

**Rule:** Stair/ramp queries must be **O(1)** or a tiny neighborhood (±2 tiles around the feet). A tread belongs only to the cell underfoot or the ramp one tile south — never `for` over `TileWidth × TileHeight`.

Keep client and server ramp logic in sync when changing engagement rules.

### Other move-path gotchas already hit

| Mistake | Symptom | Fix location |
|---------|---------|--------------|
| `File.GetLastWriteTimeUtc` every `SwaroviaMainland` access | Update stalls | `WorldMap` — cache after load; use `ReloadFromDisk()` for manual reload |
| Mix a scaled tiled-overworld RT with live shoreline tiles | Blue seams while moving | `TiledOverworldRenderer` — draw water and ground using the same live, pixel-snapped tile rects |
| Sync `AutoFlush` / IDE-watched FPS log on game thread | Hitch storms from logging itself | `DevPerfLog` — async queue writer |

### Ellipse vs tiles / props (corners)

Player collider is an **upward ellipse** (rx=6, ry=8), not a circle. F12: red = land/water tile edges; green = player ellipse + prop stems.

**Do not** use 5-point axial samples for terrain walkability — diagonal body can sit past a convex red corner while center ± tips stay on land. Test **ellipse vs each blocked tile AABB** in the ellipse’s tile neighborhood (`EllipseClearOfBlockedTiles` / server `ellipseClearOfBlockedTiles`).

**Do not** use Euclidean clamp for `EllipseOverlapsRect` when `rx ≠ ry` — transform into unit-circle space first (`÷ rx/ry`, then closest-point). Wrong tests cause tree-stem corner clips and inconsistent push-out.

**ResolveMove:** try **both** axis slide orders (X→Y and Y→X), pick farther result; if still jammed, binary-clamp along the intended path. Keep client (`WorldMap` / `WorldFoliage`) and server (`map.go` / `foliage.go`) in sync.

**Thin foliage stems (trees):** Never accept a move or axis slide from endpoint clearance alone. A thin green stem AABB is shorter than one frame of run speed — `from` north of the trunk and `to` south both look free → player teleports past the tree. Always **sweep the path** (~2px steps) / binary-clamp to first contact (`PathClear` / `pathClear`). Soft depenetrate must be distance-capped and must **not** shift the destination by the same delta.

---

## Tiled maps (dungeons + Swarovia mainland authoring)

Authoritative manifest: [`client/Deathborn.Client/Content/Maps/manifest.json`](client/Deathborn.Client/Content/Maps/manifest.json)

### Swarovia mainland in Tiled (painted tiles — WYSIWYG)

The overworld is drawn from `Maps/overworld/swarovia_mainland.tmx` at runtime. What you paint in Tiled is what appears in-game — **no elevation autotile**.

**Prerequisite:** Farm RPG terrain tiles must be installed:

```bash
python scripts/install_farm_rpg_terrain.py
```

**One-time export (seeds Sea + Land from current collision bins):**

```bash
python scripts/export_realik_to_tiled.py
# or: task world:export-tiled
```

Opens: `client/Deathborn.Client/Content/Maps/overworld/swarovia_mainland.tmx` (2048×2048, 16 px cells). Layer data is stored as **base64+gzip** (Tiled’s native format for large maps).

#### Layer classes (gameplay height)

Layer **names** are free (`Sea`, `Land`, …). Import and rendering key off the Tiled **class**:

| Class | Meaning |
|-------|---------|
| `ground_1` | Base land (main continent height) |
| `water_1` | Water at the same height as `ground_1` (open sea) |
| `ground_2` | One elevation tier above `ground_1` |
| `water_2` | Water at that higher tier (e.g. lake on a plateau) |
| `ground_N` / `water_N` | Same pattern for higher tiers |

Export seeds locked **Sea** (`water_1`) + **Land** (`ground_1`) with uniform plain grass / water. Pass `--reference` only if you want the art overlay with town icons for tracing.

Paint land on `ground_*` layers; put open water / lakes on `water_*`. Add new tile layers in Tiled and set **Class** to `ground_2`, `water_2`, etc. when you need higher land or elevated water (swimming / fishing later).

**Import rules (per cell):**

1. Among painted `ground_N` / `water_N` tiles, the **highest N** wins.
2. At the same N, **ground beats water**.
3. `ground_N` → walkable (unless the tile’s `walkable` prop is false, e.g. cliffs) and elevation **N**.
4. `water_N` → non-walkable, elevation **N** (height preserved for future water gameplay).
5. Empty cells → non-walkable ocean, elevation **-1**.

**Optional tile properties** (still used on `ground_*` for cliffs / blockers):

| Property | Type | Meaning |
|----------|------|---------|
| `walkable` | bool | Whether players can stand here (cliffs = false) |

**After editing in Tiled:**

```bash
python scripts/import_tiled_overworld.py
# or: task world:import-tiled
# or: task world:generate
```

This writes `shared/world/swarovia_mainland_collision.bin` + `swarovia_mainland_elevation.bin` from layer classes and syncs server copies. **Restart the client** to reload the map.
`task world:generate` also runs automatically before server/client builds; the minimap and M world map consume these same runtime binaries.

### Dungeons / instanced rooms

- **Editor:** [Tiled Map Editor](https://www.mapeditor.org/) (`.tmx` + `.tsx` + tileset `.png`)
- **Runtime:** MonoGame.Extended 6.x loads `.tmx` at runtime via `TiledTmxParser` (no MGCB rebuild when editing maps)
- **Tile size:** 16×16 px world cells for new dungeon maps (match `Config.WorldTileSize`)
- **Starter map:** `Content/Maps/dungeons/starter_room.tmx`

### Layer conventions

| Layer / object | Purpose |
|----------------|---------|
| `Ground`, `Walls`, … | Tile layers (draw order = Tiled layer order) |
| `Collision` | Object layer — rectangles block movement |
| `Objects` | Point/object markers — name `Spawn` or class `spawn` for player spawn |

Optional map property: `collision_radius` (float, default 12).

### Add or update a map

1. Create/edit `.tmx` under `Content/Maps/` in Tiled (keep relative paths to `.tsx` and `.png`).
2. Register in the manifest:
   ```bash
   python scripts/register_tiled_maps.py
   # or one map:
   python scripts/register_tiled_maps.py --map Maps/dungeons/my_room.tmx --id my_room --title "My Room"
   ```
3. Restart the client (maps are loaded from `Content/Maps/` on disk).
4. In-game dev preview: press **F11** in the world to toggle the active Tiled map centered on your character.

### File layout

Copy `.tmx`, `.tsx`, and referenced tileset `.png` files under `Content/Maps/` (keep relative paths). The client copies `.tmx`/`.tsx` to the output folder automatically; tileset PNGs already in `Content/Tiles/` are resolved via relative paths in the `.tsx`.

### Optional: MGCB content pipeline

`MonoGame.Extended.Content.Pipeline` is included for future baked maps. It requires aligning MonoGame to 3.8.4+ and adding the pipeline DLL reference in MGCB. **Runtime loading is the default workflow today.**

### Client code map

| File | Role |
|------|------|
| `Maps/TiledMapCatalog.cs` | Loads maps from manifest via runtime `TiledTmxParser` |
| `Maps/TiledMapInstance.cs` | Renderer wrapper + collision helpers |
| `Maps/TiledMapMetadata.cs` | Parses `Collision` / `Objects` layers |
| `Maps/TiledOverworldRenderer.cs` | Draws Swarovia mainland from Tiled (`water_*` live, `ground_*` cached) |
| `Maps/TiledMapPreview.cs` | F11 dev overlay |
| `Game/WorldBackgroundRenderer.cs` | Overworld background — Tiled map or autotile fallback |
| `scripts/export_realik_to_tiled.py` | Export overworld bins → Sea (`water_1`) + Land (`ground_1`) |
| `scripts/import_tiled_overworld.py` | Import `ground_N` / `water_N` classes → walkability + elevation bins |
| `scripts/register_tiled_maps.py` | Adds dungeon map entries to manifest |

### Overworld vs Tiled

| | Swarovia mainland | Tiled instanced maps |
|--|-------------------|----------------------|
| Authoring | **Tiled** `Maps/overworld/swarovia_mainland.tmx` (export/import) or legacy `realik_reference.png` | Tiled editor |
| Data | `swarovia_mainland_*.bin` (walkability) + `swarovia_mainland.tmx` (visuals) | `.tmx` only |
| Rendering | **Painted tiles** from `swarovia_mainland.tmx` (autotile fallback if map missing) | Painted tiles |
| Use for | Continent terrain tiers | Dungeons, house layouts, arenas |
