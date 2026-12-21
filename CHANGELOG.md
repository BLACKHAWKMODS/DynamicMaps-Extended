# DynamicMaps Extended 2.5.0

## Unreleased — Tactical map foundation

- Added local tactical markers for Enemy/PMC, Boss, Scav, Raider, Rogue, Cultist, Sniper Scav, Danger, Attack, Defend, Loot and Rally.
- Added coordinate-based freehand drawings, arrows, circles, numbered routes, erasing, undo and clear-floor controls.
- Added a configurable quick Danger ping (default P) while the map is open.
- Saved annotations by DynamicMaps map definition and floor; temporary contact reports expire after 30 minutes.
- Added an optional Fika Sync companion plugin with host-relayed tactical operations and persistent-plan snapshots for late joiners. This transport is experimental and still requires a successful build and multi-client raid test.
- Made MapVariants optional for the main DME plugin; variant-aware artwork matching remains available when MapVariants is installed.
- New configurations now default to DynamicMaps Vanilla artwork. Existing saved artwork preferences are preserved.

## Unreleased — DynamicMaps 1.3.1 compatibility work

- Removed Extended's custom map-definition injection and dropdown-filter patches. DynamicMaps now owns map loading, addon discovery and map selection.
- Alternate definitions for Manimal Interchange, Labs, Factory Classic, Reserve Satellite and Icebreaker are packaged through DynamicMaps' native `Addons` system using real EFT location IDs.
- The build stages map images relative to each addon MapDef and carries adjacent `.tiles` files so Extended's raster/tile pipeline remains available.
- The standard `build.ps1` command now compiles the plugin and automatically runs the offline artwork bundler to produce the complete installation ZIP in one pass.
- Artwork-bound refresh now uses DynamicMaps 1.3.1's viewport/controller resize path rather than obsolete map-view properties.
- Removed Extended's floor-selection and Icebreaker scrollbar patches; DynamicMaps builds the floor list from MapDef layers, including Icebreaker's 16 decks.
- Test branch changes the plugin and Harmony GUID to `com.blkhawk.dynamicmapsextended`, bypassing only upstream's exact metadata guard against the old GUID. This is not proof of runtime compatibility and still requires in-game testing.
- Existing settings are copied once from `com.blackhawk.dynamicmapsextended.cfg` to the new config filename when needed; the old file is preserved.
- The test package targets both SPT 4.1.6 and 4.1.7 with one shared DLL; the 4.1.7 client assembly is unchanged from 4.1.6. Runtime compatibility with the new addon integration remains unverified.

- Added faction colours: Black Division grey, UNTAR cyan-blue, and RUAF/Remnant olive green. Change them in F12.
- UNTAR leaders and officers now use boss stars and DynamicMaps boss visibility settings. Followers keep arrows.
- Black Division markers have a light outline for visibility on dark maps.
- Improved map clarity, including Labs, and reduced temporary blur when quickly peeking at the map.
- Fixed map/minimap refresh problems when switching artwork.
- Includes updated Icebreaker artwork options and alignment from the preceding test releases.
- Added debug logging to help investigate problems.

## Installation
A clean install is preferred. Close the game, remove the old DynamicMaps-Extended plugin folder, then extract BepInEx into your SPT game folder. Keep your required dependency mods installed.
All map artwork is bundled; no separate artwork downloads are needed.
Requires DynamicMaps. MapVariants is optional for variant-aware artwork. Fika Core is optional for shared tactical annotations. Icebreaker requires Manimal Icebreaker. Faction mods are optional and are not included.

Existing custom faction colours are preserved. Unchanged old default colours automatically move to the new palette once. RUAF/Remnant use #899B45, UNTAR #00BFFF and Black Division #555555.
Only UNTAR leader/officer boss classification is extended. Other factions retain their native marker shapes and visibility rules.

For bug reports, enable Debug / EnableDebugLogging in F12, reproduce the issue and include BepInEx/LogOutput.log with the map, floor, artwork style and a screenshot.
Artwork credits and licences are included.

---

# Changelog

## 2.5.2

- Fixed Labyrinth Satellite artwork being drawn 180 degrees out of phase with the map's coordinate rotation. Player, extract, lever and locked-door markers now line up with the rooms instead of the opposite side of the map.
- Native DynamicMaps artwork was never affected; only the Satellite style was misaligned.
- The correction is applied to the artwork layer only, so markers, zoom, floor selection and the high-resolution tile overlay are unchanged. Switching back to native artwork restores the original orientation.

## 2.1.0

- Bundle all 42 prepared raster layers in the complete installation ZIP.
- Remove runtime downloading, asset generation, download progress UI and F12 download settings.
- Restore sharp Woods, Factory and Streets Abstract SVG rendering while reusing cached sprites instead of repeatedly refreshing them.
- Preserve full-map/minimap zoom, viewed coordinate and live markers when changing artwork, including during an interrupted zoom animation.
- Restore native artwork when switching away from Extended styles, including Interchange variants.
- Bound tile selection and decoded texture caches; reuse tile rendering objects and skip unchanged calibration writes.
- Retain high-resolution Satellite content and original artwork alignment.
- Add optional frame/viewport diagnostics and clean obsolete code, experimental artwork copies and release documentation.

## 2.0.0

Major architecture and feature release for SPT 4.1.x.

- Added built-in C# first-run raster preparation with in-game progress.
- Added pinned Tarkov.dev structural verification and frozen exact valid tile coordinates.
- Added local `NVTILES2` high-resolution raster packs, bounded asynchronous tile decoding, and warm-atlas loading.
- Added one-folder persistent cache under `DynamicMaps-Extended/AssetCache/`.
- Added automatic migration from the temporary sibling cache used by pre-release 1.5 test builds.
- Added seam-free preview/warm-atlas compositing.
- Fixed repeated asset-completion refreshes/cache clears.
- Removed repeated invalid `MapDef.Name` reflection lookup warnings.
- Added Fika Headless guard before patching/workers/asset preparation.
- Added Icebreaker map-definition support for its 16 mapped decks.
- Preserved meaningful per-map artwork choices and runtime map-variant integration.
- Release archives no longer bundle Tarkov.dev raster downloads; they are prepared locally.

## 1.0.0

Initial public release.