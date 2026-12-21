# Tactical map roadmap

DynamicMaps Extended is being expanded from an artwork extension into an EFT tactical-map and squad-planning layer.

The tactical layer is deliberately separate from DynamicMaps' map loader, map selector, floor selector and live marker providers. It uses the active DynamicMaps map view and stores annotations in the same map-local coordinate space used by DynamicMaps markers. This keeps annotations aligned when the map is panned, zoomed, rotated or when the player changes artwork.

## Implemented in the current development branch

- Local tactical toolbar on the DynamicMaps map view.
- Manual Enemy/PMC, Boss, Scav, Raider, Rogue, Cultist, Sniper Scav, Danger, Attack, Defend, Loot and Rally markers.
- Configurable quick Danger ping (default **P**) at the cursor while the map is open.
- Freehand polylines, directional arrows, circular areas and a Route tool with numbered waypoints.
- Erase-nearest annotation and clear-current-floor actions.
- Per-map-definition and per-floor annotation separation.
- Local JSON persistence under `BepInEx/config/DynamicMapsExtended/TacticalPlans`.
- Enemy, Boss, Scav and Danger contact reports expire after 30 minutes.
- The artwork preference for a fresh configuration now defaults to DynamicMaps Vanilla. Existing player preferences remain in their config file.
- MapVariants is a soft/optional dependency. Without it, DME continues to work with ordinary DynamicMaps maps and artwork.
- An optional companion plugin in the same assembly activates only when Fika Core is installed. It registers a custom serializable packet on both FikaServer and FikaClient, uses the host to validate/apply/relay client operations, sends saved planning annotations to newly connected peers, and runs on a headless host without loading the visual map UI.
- Fika packet payloads are size-limited; drawing points, labels, colours, map IDs and floor values are validated before applying remote operations.

The Fika transport is **experimental and unverified**. It has been source-reviewed against Fika 2.4.3 and 2.4.7 public APIs, but this branch has not yet been compiled against the user's SPT installation or tested in a two-client raid. Do not treat it as release-ready until that test passes.

## Design rules

1. DynamicMaps remains the owner of the map viewer, map definitions, map selection, floor selection, automatic markers, minimap and map input outside tactical edit mode.
2. DME annotations are stored as map-local coordinates, never as screen pixels.
3. A saved annotation is scoped to the DynamicMaps map-definition selection ID and floor. When MapVariants exposes its API 3.3 `SelectedId`, the owner:variant identity is included as well, so different gameplay-world versions do not share plans accidentally. On older APIs or without MapVariants, DME uses the map-definition identity alone.
4. Artwork style is independent of the actual map definition and MapVariants gameplay version.
5. MapVariants is optional. When available, its API may provide variant identity for further compatibility matching, but it is not required for DME's core features.
6. Contact markers are reports from players, not automatic enemy detection or live enemy tracking.
7. Fika synchronization uses Fika's supported packet/event API. Client operations are sent to the host for validation and relay; do not use client-to-client networking or bypass host authority.

## Planned work

### Tactical interaction

- Quick ping outside the open map / HUD compass direction and distance indicators.
- A radial marker selector instead of requiring the map toolbar for every action.
- Marker details, notes, player identity and timestamps.
- Contact state: new, confirmed, lost and cleared.
- Per-layer visibility controls and marker filters.
- Undo/redo and multi-select editing.

### Squad synchronization

- Experimental Fika packet bridge, host relay, peer snapshot and server/headless endpoint are now present in this branch.
- Next: verify every operation from two clients and test late joining/reconnection.
- Add author identity, team color, update/delete permissions and stronger per-raid/map identity checks.
- Add rate limiting and snapshot batching for large saved plans.
- Keep the visual client UI disabled on headless while allowing the Fika relay endpoint to run there.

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
- Quick ping with the default P key and with the key disabled/rebound.
- Marker placement against known DynamicMaps marker positions.
- Alignment after pan, zoom, rotation and artwork switching.
- Floor switching and per-floor isolation.
- Saving/reloading plans and map-definition separation.
- Input suppression/restoration when the toolbar is opened, closed or the map screen is hidden.
- Behaviour with MapVariants installed and without it.
- Fika host with one client: marker, drawing, arrow, circle, erase, undo and clear-floor relay.
- Fika headless host with two clients.
- Late join snapshot, reconnect, transit, raid end and a new raid session.
- A client with no Fika Core installed: local tools must continue to work and Fika companion must remain unloaded.

Fika synchronization code is included as an experimental optional companion plugin. It has not been built or gameplay-tested; shared squad use remains unverified until the host/client test matrix below passes.
