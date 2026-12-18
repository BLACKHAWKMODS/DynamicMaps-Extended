# DynamicMaps 1.3.1 compatibility boundary

## Feature ownership

DynamicMaps remains the owner of the map system:

- Map viewer and map-selection UI.
- MapDef loading, addon discovery and selection preferences.
- Main map, minimap and peek modes.
- Floor selection and map-level handling, including the 16 Icebreaker decks defined by its addon MapDef.
- Player, bot, quest, extract, loot, container, corpse, airdrop, BTR, transit and other dynamic marker providers.

DynamicMaps Extended adds only its own capabilities:

- Recommended, DynamicMaps Vanilla, Satellite and Abstract artwork choices.
- Per-map artwork preferences and live artwork switching.
- High-resolution raster previews, adjacent tile packs and asynchronous texture loading.
- Artwork calibration and view-bound refresh when a selected art style changes the world bounds.
- Optional alternative map artwork/geometry supplied as native DynamicMaps addon MapDefs.
- Faction marker colours and Fika Headless client-side safeguards.

Extended must not create another map loader, map-selection menu, minimap, floor selector or dynamic-marker system. The former Icebreaker slider overrides and generic floor guard have been removed; DynamicMaps derives selectable levels from each MapDef's layers.

## Native addon migration

DynamicMaps 1.3.1 scans `Addons/<addon>/<map folder>/` and loads definitions through its own `MapDef` loader. This branch packages these definitions under `Addons/DynamicMapsExtended/` inside the detected DynamicMaps plugin folder:

| Extended map data | Native EFT location ID |
|---|---|
| Interchange (Manimal backport) | `Interchange` |
| Labs backport | `Laboratory` |
| Factory Classic | `factory4_day`, `factory4_night` |
| Reserve Satellite | `RezervBase` |
| Icebreaker | `icebreaker` |

The build step rewrites each addon MapDef's image paths relative to its map folder. For Interchange, Labs and Reserve it copies the native definition's labels and static markers where present, preserving DynamicMaps' existing map presentation. Factory Classic keeps its own map labels and static markers. Labyrinth fallback data is not exported because DynamicMaps 1.3.1 has its own native Labyrinth definition.

Users choose alternate definitions through DynamicMaps' native map-selection preferences. Extended does not patch the DynamicMaps dropdown, private map-definition dictionaries, or internal map-name filter.

Raster assets copied into the addon folder are recognised as Extended-owned assets. Their adjacent `.tiles` packs continue to use Extended's asynchronous raster/tile pipeline. Style overlays and other artwork remain in the standalone Extended plugin folder.

## Upstream load blocker

The current upstream DynamicMaps source still declares:

```csharp
[BepInIncompatibility("com.blackhawk.dynamicmapsextended")]
```

Source: [DynamicMaps Plugin.cs](https://github.com/acidphantasm/SPT-DynamicMaps/blob/main/Plugin/Plugin.cs).

That declaration prevents the current DynamicMaps and Extended plugins from loading together. This branch deliberately does **not** change Extended's plugin GUID or bypass the upstream guard. The upstream maintainer must review and remove/replace that incompatibility declaration before the plugins can be tested or released together.

## Validation status

This branch has been updated against the DynamicMaps 1.3.1 source/API design, but it has not yet been built against a local SPT 4.1.x installation or tested in-game. A successful build, addon discovery, map choice, artwork switch, marker alignment and Fika client/headless check are still required before release.
