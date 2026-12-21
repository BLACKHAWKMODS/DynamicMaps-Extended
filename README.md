# DynamicMaps Extended

An addon for **DynamicMaps 1.3.1+ on SPT 4.1.6 and 4.1.7** that adds alternate map artwork, support for backported maps, and custom faction marker colours.

[Download the latest release](https://github.com/black-hawk95/DynamicMaps-Extended/releases/latest) · [Release history](https://github.com/black-hawk95/DynamicMaps-Extended/releases)

## New in 2.5.2

- **Labyrinth map alignment fixed:** the Satellite artwork for the Labyrinth was drawn 180° out of phase with the map's coordinate rotation, which put the player arrow and every extract, lever and locked-door marker on the wrong rooms. The artwork is now rotated to match the layout. Native DynamicMaps artwork was never affected.

## New in 2.5.1

These updates supersede the older Black Division colour and outline information below.

- **Brighter Black Division markers:** default grey is now `#777777`. The extra outline and its F12 control have been removed; the original DynamicMaps border remains. Previous defaults upgrade once, while other custom colours are preserved.
- **Fika faction colours:** recognises remote AI bots for faction colours and existing UNTAR leader/officer boss stars.
- **ISB and White Tusks:** separate colour groups, defaulting to teal (`#1ABC9C`) and off-white (`#E8E8F0`).
- **Automatic discovery:** custom roles registered through MoreBotsAPI receive colour controls at startup. Known roles are grouped automatically; unfamiliar roles get their own colour entry.
- **Optional grouping:** leave **Group with** on **Automatic** for normal use. Select another group to share its colour, or **DynamicMaps default** to use native colours. This changes colours only—not teams, hostility, spawning or boss icons.
- **Tidier F12 settings:** Enable faction colours comes first and Debug is last.
- Faction mods must be installed separately. Restart after adding new mods. Automatic discovery cannot distinguish mods that reuse vanilla bot identities without separate registered roles.

For this release, download **DynamicMaps-Extended-2.5.2-SPT4.1.zip**. A clean install is preferred when using the full ZIP. The small Update ZIP requires an existing complete installation; keep its artwork folders.

If F12 displays an older version after updating, close the game and remove `BepInEx/cache/chainloader_typeloader.dat`, then restart to rebuild BepInEx's plugin cache.

## Features

### Map artwork and styles

- Choose **DynamicMaps Vanilla**, **Recommended**, **Satellite**, or **Abstract**, where available.
- Fresh configurations start with **DynamicMaps Vanilla** so installing Extended preserves the original map appearance. Existing saved preferences are preserved.
- Set a global preference or choose a different style for each map in **F12 → DynamicMaps Extended**.
- Change artwork during a raid or in the Character → Map screen.
- Style switching preserves the current floor, zoom, position, markers and player trail.
- Floors without the selected artwork fall back to an available style.
- High-resolution Satellite artwork uses local detail tiles for close-up viewing.
- Woods, Factory and Streets Abstract artwork uses SVG rendering for sharp lines when zooming.
- All prepared artwork is bundled in the release ZIP. No first-launch artwork downloads or separate map downloads are required.

### Map and floor support

- **Factory Classic:** separate artwork for the classic layout.
- **Manimal Interchange:** support for the backported layout and its floors.
- **Manimal Labs / LabsBoiler:** support for the expanded layout, with prepared detail levels to improve clarity while moving and zooming the map.
- **Icebreaker:** Original Satellite and RE3MR artwork options with aligned deck layers. Its 16 mapped decks use DynamicMaps' native floor selector.
- **Optional MapVariants-aware artwork support:** Extended can prepare the correct artwork for supported variants when MapVariants is installed. MapDef selection remains in DynamicMaps' native map-selection settings.
- Additional artwork for supported standard maps, including Customs, Ground Zero, Factory, Woods, Interchange, The Lab, Reserve, Shoreline, Streets and Labyrinth. Style availability differs by map and floor.
- Lighthouse uses the available DynamicMaps Vanilla artwork.

The relevant map mods must be installed separately. Extended supplies map-display support; it does not install playable locations.

### Tactical map planning

- A compact toolbar is available on the DynamicMaps map screen when **F12 → DynamicMaps Extended → Tactical Map → EnableTacticalTools** is enabled.
- Add manual Enemy/PMC, Boss, Scav, Raider, Rogue, Cultist, Sniper Scav, Danger, Attack, Defend, Loot and Rally markers.
- Draw a **Route** with numbered waypoints, or use freehand paths, directional arrows and circular areas.
- Press **P** by default (configurable in F12) to place a temporary Danger ping at the cursor without entering drawing mode.
- Erase individual annotations, undo the last change or clear the current floor.
- Tactical annotations use DynamicMaps map-local coordinates, so they follow the map when it is panned, zoomed or rotated. Annotations are isolated by DynamicMaps map definition and floor, and by MapVariants' exact owner/variant identity when its API provides one.
- Planning annotations are saved locally under the BepInEx configuration folder. Enemy, Boss, Scav and Danger reports expire after 30 minutes to prevent stale contact reports from carrying into later sessions.
- An optional Fika Sync companion plugin relays tactical annotations through the raid host and sends saved planning annotations to late joiners. This transport is experimental and still needs a successful build and multi-client raid test.
- Quick-ping HUD/compass indicators, a radial marker wheel, marker notes/status, route editing/presets and pre-raid plan management are not implemented yet.

### Faction marker colours

Recognised addon bots share a faction colour across soldiers, leaders and followers. Change the colours in **F12 → DynamicMaps Extended → Faction Colours**.

| Faction | Default colour |
|---|---|
| Black Division | Grey — `#555555` |
| UNTAR | Cyan-blue — `#00BFFF` |
| RUAF | Olive green — `#899B45` |
| Remnant role from RUAF Come Home | Olive green — `#899B45` |

- Black Division markers have an adjustable light outline for visibility on dark artwork.
- UNTAR leaders and officers use DynamicMaps' boss-star icons and native boss visibility handling. UNTAR followers keep arrows.
- Other factions retain their native marker classification and shapes.
- Colour changes apply to existing faction markers. Disabling faction colours restores native colours.
- Existing custom colours are preserved during updates. Unchanged older defaults migrate to the new palette once.
- Unsupported roles retain their native colours. Faction mods are optional and are not bundled.

### DynamicMaps integration

DynamicMaps owns the map viewer, map-loading and map-selection UI, native addon discovery, main map/minimap/peek modes, floor selection and all dynamic marker providers. Extended does not patch DynamicMaps' map loader or dropdown.

Extended supplies its alternate map definitions through DynamicMaps' native `Addons/DynamicMapsExtended` folder. Choose a backport or alternate geometry in DynamicMaps' own **Map Selection** settings. Artwork styles, high-resolution loading, calibration and faction colours remain Extended features.

Extended remains separate from the original DynamicMaps installation. Its optional Fika Sync companion uses Fika's public packet and event API for tactical annotations only; it does not replace or patch Fika's player/gameplay synchronization. The visual DME plugin disables itself on Fika Headless, while the separate Fika Sync companion can run there as the tactical relay endpoint.

### Performance and diagnostics

- Prepared local artwork, asynchronous raster loading and bounded detail-tile caches.
- Reuse of loaded artwork to reduce temporary blur when quickly peeking at the map.
- Map and corner-minimap refresh handling when switching artwork.
- Optional debug logging for artwork loading, map selection, frame timing, faction recognition and errors.

Initial artwork loading or switching can still cause a brief hitch; performance depends on the map, hardware and other installed mods.

## Requirements

- **SPT 4.1.6 or 4.1.7**
- [DynamicMaps 1.3.1 or newer](https://github.com/acidphantasm/SPT-DynamicMaps)
- [MapVariants](https://github.com/LennoxP90/SPT-MapVariants) — optional; required only for MapVariants-aware map-variant integration.
- [Fika Core](https://github.com/project-fika/Fika-Plugin) — optional; required only for shared tactical annotations in Fika raids. For squad sync, install the DME package on every client and on the Fika host/headless server so the relay plugin registers the packet. The visual DME plugin disables itself on headless; the Fika relay remains active.

Install Factory Classic, Manimal map mods and faction mods separately if you want their corresponding features.

**Compatibility test:** current upstream DynamicMaps marks the old GUID `com.blackhawk.dynamicmapsextended` as incompatible. The `test/guid-com-blkhawk-dynamicmapsextended` branch uses `com.blkhawk.dynamicmapsextended` to avoid that exact BepInEx metadata check. This is only a coexistence test; it is not upstream approval and does not prove runtime compatibility. Test DynamicMaps and its addons one by one before treating the combination as compatible. See [the compatibility notes](docs/DYNAMICMAPS-1.3.1-COMPATIBILITY.md).

**SPT version support:** this is one shared client build for SPT 4.1.6 and 4.1.7, not separate DLLs. The official 4.1.7 modding notes say its game assembly is the same as 4.1.6; this mod does not use the client APIs called out as changed there. Both versions still need in-game testing with the new DynamicMaps addon integration.

## Installation and updates

**A clean install is preferred.**

1. Close the game.
2. If updating, remove the old `BepInEx/plugins/DynamicMaps-Extended` folder. Keep your dependency mods installed.
3. Download the full `DynamicMaps-Extended-2.5.2-SPT4.1.zip` from Releases, rather than GitHub's automatically generated source-code ZIP.
4. Extract its `BepInEx` folder into your SPT game folder.
5. Keep the included `Maps`, `Assets` and `AssetCache` folders alongside `DynamicMaps.Extended.dll`.
6. The ZIP also places `Addons/DynamicMapsExtended` inside the detected DynamicMaps plugin folder. Keep that folder there.
7. Launch the game. Configure artwork, faction colours and tactical tools in Extended's F12 settings; choose alternate MapDefs in DynamicMaps' native Map Selection settings.
8. For Fika squad sharing, install the same DME package on the Fika host/headless server as well as every player client. The headless server loads only the optional Fika relay plugin, not the visual map UI.

Your F12 configuration is stored in `BepInEx/config/com.blkhawk.dynamicmapsextended.cfg`. On first launch, the test build copies `com.blackhawk.dynamicmapsextended.cfg` to the new filename when the new file does not already exist. The original config is kept as a backup.

To uninstall, delete `BepInEx/plugins/DynamicMaps-Extended`. The original DynamicMaps installation remains separate.

## Reporting problems

Enable **Debug → EnableDebugLogging** in DynamicMaps Extended before reproducing the problem. Include:

- Mod version, map, floor and selected artwork style.
- What happened and the steps to reproduce it.
- A screenshot where useful.
- `BepInEx/LogOutput.log` from that session.

Disable detailed logging again after testing. Report issues through [GitHub Issues](https://github.com/black-hawk95/DynamicMaps-Extended/issues).

## Building from source

Install a .NET SDK that supports the project, make sure the prepared artwork cache is present in your SPT installation, and run one command:

```powershell
.\build.ps1 -SptRoot "C:\SPT 4.1"
```

The script compiles the plugin, stages the base package, validates and copies the prepared artwork, and creates the complete installation ZIP under `artifacts\release`. You no longer need to run `tools\bundle-maps.ps1` separately. The build does not install the mod into SPT or publish a GitHub release. See [bundling details](docs/BUNDLED-MAPS.md).

## Credits and licences

Project code is MIT licensed. Third-party artwork retains its original licences and attribution. See [THIRD-PARTY.md](THIRD-PARTY.md), [LICENSING-STATUS.md](LICENSING-STATUS.md), and the attribution/licence files included with Icebreaker artwork.

For version-specific changes, see the [release notes](https://github.com/black-hawk95/DynamicMaps-Extended/releases).


---

### Support / Donations

If you'd like to support my work, you can [buy me a coffee](https://ko-fi.com/its_blackhawk) ☕

**Solana (SOL)**  
`RtkZyhpCD7rAmcsocf3RWPizCCzEdGNuUAX7sBcD1pF`

**Bitcoin (BTC)**  
`bc1qj983ved6kp4uz6r6t285j0r5tyf5h6jph9eajl`

**Ethereum (ETH)**  
`0xEaA910a5A779C85Fb9F07CA22bd2d2847a5969A5`

Please double-check the address and network before sending.
