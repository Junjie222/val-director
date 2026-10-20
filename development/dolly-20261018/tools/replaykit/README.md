# replaykit: add a replay (and its map) to the Studio

The Studio opens more than one replay. The first owned replay (Pearl, map codename Pitt) is **built in**: its folders and
SHA-256 pins are exactly the ones the app always used, so its behaviour does not change. Every other replay, map or agent
set is a **pack**: a folder with a manifest, found under `<app>/packs/` or under any folder listed in the environment
variable `MVM_DATA_ROOTS` (`;`-separated). The app code is `desktop/DataPacks.cs`.

## One command per replay

```powershell
& "$env:LOCALAPPDATA\Programs\Python\Python312\python.exe" -B add_replay.py `
   --vrf <owned replay .vrf> --export <parser export> --probe <weapon wire probe> `
   --pass-root C:\Users\USER\Documents\Codex\2026-10-13\task-5\map-<codename>-pass `
   --map-codename Rook --map-name Corrode --map-package /Game/Maps/Rook/Rook `
   --recording 984 --recording-basis "named by the user (Skye)"
```

It runs, in order (every output folder must be new; inputs are only read):

| Step | Tool | Output |
|---|---|---|
| 1 Match data | `replay-c3c0d9b3-pass/tools/build_match_data_r2.py` | `work/<id8>/source-match` |
| 2 Abilities | `.../generated/abilities/scripts/stage_ability_data_port.py` (indices from step 1) | `work/<id8>/abilities` |
| 3 Cosmetics + weapon state | `regen_weapon_products.py` (unchanged first-match builders, real roster) | `work/<id8>/weapon-products` |
| 4 Replay pack | `stage_replay_pack.py` | `packs/replays/<id8>` |
| 5 Map stand-in | `make_placeholder_map.py`, only when no map pack of that codename exists | `packs/maps/<Codename>-placeholder` |
| 6 Agents | lists roster agents without a body/arms and prints the `stage_agent_pack.py` command | `packs/agents/...` |

Prerequisites, each an existing approved offline tool: the ValorantReplayParser CLI export (schema 8) and the weapon wire probe
(`ExportGroupDump`, as in `replay-c3c0d9b3-pass/weapons/probe-r1`). The real map comes from `tools/mapkit` (a map pack with the
same codename replaces the placeholder automatically). The app's `ValorantMvm.csproj` copies `task-5/map-*-pass/packs/**` into
`<app>/packs/` at build time, so a rebuilt app sees new packs; `MVM_DATA_ROOTS` works without a rebuild.

Then check both replays: `dev-run.ps1 -Tag <new> -Checks multi-replay -NoBuild` (`--verify-multi-replay <new-dir>`).

## Pack contracts

All file paths are relative to the manifest's folder and must stay inside it. Every file is pinned by SHA-256 and checked by
the loader that reads it. Counts in a manifest are derived by the stager from the same files and re-derived on load (a
consistency check, not independent evidence).

### `replay-manifest.json` (`mvm-replay-pack-1`)

`id`, `title`, `replay` {file, sha256, bytes} (a verified copy; the original is never modified), `replay_sha256`, `duration_ms`,
`build`, `map` {codename, name, package}, `recording_player` {character_guid or null, agent, basis}, `conventions`
{eye_offset_cm, pov_horizontal_fov, basis} (used only where the match data leaves them null; labelled inferred), `counts`
{players, rounds, kills, self_kills, events{kind:n}, track_samples, weapon_windows, shots, impacts}, `layers`:

| Layer | Files | Required |
|---|---|---|
| `match` | `source-match/match-data.json`, `player-tracks.bin`, `gunfire.json`, `manifest.json` | yes |
| `abilities` | `source-abilities/ability-data.json` (+counts objects, equipment, realms, kinds) | no |
| `cosmetics` | `source-cosmetics/cosmetic-data.json` (+counts asset_tuples, weapons, roster) | no |
| `weapon_state` | `source-weapon-state/weapon-state-data.json` (+counts weapons, reloads) | no |
| `inspections` | `source-weapon-state/weapon-inspections.json` | no |
| `movement_state` | `source-movement-state/movement-state-data.json` | no |
| `muzzle` | `source-effects/native-muzzle-profiles.json` | no |

`absent_layers` {layer: reason}: the app switches that layer off and shows the reason. Content libraries (weapon skins,
ability/VFX assets, Iso assets, muzzle materials) stay shared in the app folders.

### `map-manifest.json` (`mvm-map-pack-1`)

`codename`, `name`, `placeholder` (true = stand-in, replaced by any real pack of the codename), `note` (shown as the scene's scope note,
at most 512 characters), `scene` {file, sha256, leaves, triangle_cap}, `play_area` {min_cm, max_cm} (native cm; a recorded position outside it
is labelled off the map, e.g. an ultimate arena; no play_area = never labelled), `layers` (each optional, same file format as the built-in
Pitt file of that layer):

| Layer | Spec |
|---|---|
| `sun` | {sun:{file, sha256, outer: the sun actor's ObjectName}, sky:{file, sha256}} (UE DirectionalLight/SkyLight component JSON) |
| `fog` | {file, sha256, outer} (ExponentialHeightFogComponent JSON) |
| `ibl` | {file, sha256, face} (raw PF_FloatRGBA mip 0 of the SkyLight cubemap, 6 faces) |
| `lightmaps` | {file: lightmap-bindings.json, sha256} (atlas/UV files beside it; its SceneSha256 = the scene) |
| `volume` | {file: volume-samples.bin, sha256} |
| `mra`, `normals`, `alpha`, `textures`, `colour`, `alpha_textures` | {file: the bindings manifest, sha256, count}; `alpha` may hold `additional` {file, sha256, count}; an `mra` binding may name `MraParameter` (see `--pair-blend-mra`) |
| `lamps` | {file: lights.bin (28 floats per lamp), sha256} |
| `emissive` | {file: emissive.json, sha256} |

A map without a layer renders without it: no `sun` = flat base colour (no shadows, lightmaps, fog or IBL), and the path tracer
refuses with a clear message. Pitt-only rules stay Pitt-only (WallPanelA normal, the two AddScreen posters, the four approved
extra alpha names). `--verify-multi-replay` proves the generic route by loading a non-built-in pack that names Pitt's own files
and comparing every decoded layer with the built-in loaders.

### `agents-manifest.json` (`mvm-agent-pack-1`)

`players`: entries in the `source-players/players-manifest.json` agent format (rig, appearance bake, skeleton); `pov`: entries in
the `source-pov/pov-manifest.json` agent format (1P rig, base-colour materials, mesh info). A pack adds only agents the bundled
packs lack and only when a loaded replay's roster needs them. Base colour only: native player shaders are not reproduced.

## Tools

- `add_replay.py` — the one-command chain above.
- `stage_replay_pack.py` — writes a replay pack from already-built products.
- `regen_weapon_products.py` — cosmetics + weapon state with the unchanged builders against the real roster.
- `stage_agent_pack.py` — 3P bodies (bake GLB) + 1P arms for agents the bundled packs lack.
- `make_placeholder_map.py` — a labelled walk-footprint stand-in from recorded player roots (not map geometry).
- `make_map_pack.py` — wraps a built scene GLB (tools/mapkit `assemble` output, `<pass>/scene/`) as a map pack (hard link, pinned),
  optionally with lighting/material layers; it replaces the placeholder of the same codename. It derives `play_area` from the scene's
  mesh bounds (+10 m) and `triangle_cap` from its counted triangles (app default 3,200,000; raised to the count rounded up to 100,000;
  the app accepts at most 8,000,000). `--mapkit` takes the tools/mapkit layer handoffs (`<pass>\lighting\map-pack-layers.json`,
  `<pass>\env\map-pack-layers.json`, `<pass>\materials\map-pack-layers.json`): each `copy_into_pack` folder is hard-linked into the pack
  under its name, every listed file is checked by size and SHA-256, a handoff's `scene_sha256` must equal the wrapped scene, a layer named
  twice is refused, and the handoffs are recorded in `layer_sources`. Corrode (current pack, 12 layers, about 362 MB of hard links, no extra
  disk): `make_map_pack.py <pass>\packs\maps\Rook --scene <pass>\scene\rook-world.glb --codename Rook --name Corrode --leaves 8294
  --note "..." --mapkit <pass>\lighting\map-pack-layers.json <pass>\env\map-pack-layers.json <pass>\materials\map-pack-layers.json
  --pair-blend-mra <pass>\export` (leaves = the mapkit scene check's `WorldLeaves`). `--pair-blend-mra` fixes one exporter artefact:
  a two-layer blend MI's top-level textures are picked per channel, so `PM_Diffuse` can be layer B's colour while `PM_SpecularMasks`
  is layer A's MRA. For those bindings only (exactly one layer's `Diffuse X` is `PM_Diffuse`, its `MRA X` is not the top MRA, and the
  top MRA is another layer's), the binding is pointed at `MRA X` (found by package path under the export root and linked into the
  pack; not exported = binding dropped) and names `MraParameter`; the app accepts that only under the same rule. The pack writes
  `source-mra-bindings.paired.json` beside mapkit's manifest and lists each change in `derived_layers.mra` (Corrode: 5 ground blends;
  Pearl's built-in data has none). The pack folder must be new: move a superseded pack out of `packs\` first (the
  first Rook pack, on scene-r1 without layers, is kept at `<pass>\superseded\packs-maps-Rook-scene-r1`).
