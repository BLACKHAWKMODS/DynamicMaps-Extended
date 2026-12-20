# Tactical map roadmap

DynamicMaps Extended is being expanded from an artwork extension into an EFT tactical-map and squad-planning layer.

The tactical layer is deliberately separate from DynamicMaps' map loader, map selector, floor selector and live marker providers. It uses the active DynamicMaps map view and stores annotations in the same map-local coordinate space used by DynamicMaps markers. This keeps annotations aligned when the map is panned, zoomed, rotated or when the player changes artwork.

## Implemented in the current development branch

- Local tactical toolbar on the DynamicMaps map view.
- Manual Enemy, Boss, Scav, Danger, Attack, Defend, Loot and Rally markers.
- Freehand polylines, directional arrows and circular areas.
- Erase-nearest annotation and clear-current-floor actions.
- Per-map-definition and per-floor annotation separation.
- Local JSON persistence under `BepInEx/config/DynamicMapsExtended/TacticalPlans`.
- Enemy, Boss, Scav and Danger contact reports expire after 30 minutes.
- The artwork preference for a fresh configuration now defaults to DynamicMaps Vanilla. Existing player preferences remain in their config file.
- MapVariants is a soft/optional dependency. Without it, DME continues to work with ordinary DynamicMaps maps and artwork.

This first implementation is **local-only**. The toolbar and annotation model do not yet synchronize between Fika players.

## Design rules

1. DynamicMaps remains the owner of the map viewer, map definitions, map selection, floor selection, automatic markers, minimap and map input outside tactical edit mode.
2. DME annotations are stored as map-local coordinates, never as screen pixels.
3. A saved annotation is scoped to the DynamicMaps map-definition selection ID and floor. Different map definitions do not share tactical plans accidentally.
4. Artwork style is independent of the actual map definition and MapVariants gameplay version.
5. MapVariants is optional. When available, its API may provide variant identity for further compatibility matching, but it is not required for DME's core features.
6. Contact markers are reports from players, not automatic enemy detection or live enemy tracking.
7. Fika synchronization must use Fika's supported packet/event API and must work on both client and host/headless server. Do not treat client-only broadcast as complete squad synchronization.

## Planned work

### Tactical interaction

- Quick ping and configurable hotkeys.
- A radial marker selector instead of requiring the map toolbar for every action.
- Marker details, notes, player identity and timestamps.
- Contact state: new, confirmed, lost and cleared.
- Per-layer visibility controls and marker filters.
- Undo/redo and multi-select editing.

### Squad synchronization

- Optional Fika integration, separate from the local planning layer.
- Host-authoritative marker/drawing changes, validation and relay to all clients.
- Snapshot/state sync for clients who join or reconnect after annotations were created.
- Author identity, team color, update/delete permissions and raid/map identity checks.
- Server/headless support; DME's visual client UI must remain disabled on headless, but its networking endpoint must be able to run there.
- Bounded packet sizes, rate limits, point-count limits and expiry handling.

### Pre-raid planning

- Named plans per map definition and variant.
- Save/load/duplicate/rename plans.
- Objectives, rally points, staged routes and alternative extraction routes.
- Import/export and shareable plan files.
- Clear separation between persistent planning annotations and temporary raid-contact reports.

### EFT-specific tools

- Room/building clearing states.
- Multi-floor route planning for buildings, bunkers and ships.
- Quest objectives and key/locked-door notes.
- Extract and transit planning.
- Boss, Raider, Rogue, Cultist, Sniper Scav and regular Scav report presets.
- Squad-role assignments and zone ownership.

## Validation still required

The current branch has not been compiled against the user's SPT installation or tested in-game. Before calling the local tactical layer ready, test:

- Toolbar visibility and input on the Character > Map screen and in-raid map.
- Marker placement against known DynamicMaps marker positions.
- Alignment after pan, zoom, rotation and artwork switching.
- Floor switching and per-floor isolation.
- Saving/reloading plans and map-definition separation.
- Input suppression/restoration when the toolbar is opened, closed or the map screen is hidden.
- Behaviour with MapVariants installed and without it.

Fika synchronization is a later milestone and is not included in this local-only implementation.
