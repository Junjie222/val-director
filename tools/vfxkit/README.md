# Ability effect preparation tools

Builds the effects of every agent's abilities from your own installation: particle systems, material values, pictures, meshes, ability animations and held models in first and third person, and the creatures abilities send out. It also makes what belongs to no agent: muzzle flashes, character hits and wall impacts of the default guns, and the effects of the spike and the orbs. Classes come from the installed game's own package list, never from a replay, so a set works for any replay of its game version and holds no recorded data. The tools ship no game assets. A set is game-derived data for this PC only: never distribute it.

## What a set holds

`packs/effects/generated-<id>/effects-manifest.json` (`mvm-effects-set-1`):

| Field | Meaning |
| --- | --- |
| `replay_builds` | the game version the set was made from, for example `++Ares-Core+release-13.11` |
| `game_version`, `made[]`, `files[]` | the version again, the bundles that were made, and `path`, `bytes`, `sha256` of every other file in the set |
| `agents[]` | `code`, `manifest` (`<Code>/native-vfx.json`), its `sha256` and `bytes`, `files_manifest_sha256`, `classes_in_game`, `classes_exported`, `total_bytes`, `first_person`, `third_person`, `creatures`. The last one, `_Common`, belongs to no agent and is meant for every match; it has `guns` and the paths `muzzle`, `muzzle_materials`, `hits`, `impacts` instead of the last three |
| `ability_supplements[]` | `agent`, `file`, `sha256`: the third-person file of each agent. A reader takes only the agents of its match, all of them together are large |
| `left_out[]` | `agent`, `class` (or the package), `part` (both together), `reason`: what could not be read or made |

`<Code>/` is one agent's bundle and complete in itself (a program can be pointed at one agent's folder). Identical files of two agents are one file on disk (hard links).

| Path | Content |
| --- | --- |
| `native-vfx.json` | `mvm-native-vfx-1`: `actors` (ability classes with the components they inherit), `fxc_spawns` and `hud` (what an effect container spawns in the world and on the screen), `particles`, `materials`, `meshes`, `component_classes`, `skeleton_sockets` |
| `manifest.json` | the hash of `native-vfx.json`, `replay_builds`, and `{file, sha256}` for every other file |
| `textures/`, `meshes/` | PNG and GLB files named by their hash |
| `ability-pov/` | `ability-pov.json` (`mvm-ability-pov-2`) and its clips: the first-person hands and things of each ability. A montage chosen by movement direction has `motion_directions_degrees` (0 ahead, 90 right). `mesh_missing` on an ability: it holds a thing that could not be made, so its hands must not be shown with nothing in them (also in `left_out`) |
| `ability-3p/` | `supplement.json` (`mvm-ability-pov-supplement-1`) and its clips, what other players see: `third_person` (what the body plays with an effect container, one entry per montage slot, view angle and movement direction), `third_person_bases` (held poses), `third_person_rigs` (held models with their place on the body), `third_person_equippable` (what a held model plays). A held model that sits on a point of another mesh is placed on the hand or body bone that carries that point |
| `creatures/` | `creatures.json` (`mvm-ability-creatures-1`) and its clips: every creature or machine an ability sends out, with a class-to-rig table |

`_Common/` is the same kind of bundle for the default guns, the spike, the orbs, the ropes and the armour, with three folders beside it:

| Path | Content |
| --- | --- |
| `muzzle/native-muzzle-profiles.json` | `mvm-native-muzzle-profiles-1`: `variants` (one per gun: firing states, their effect container, bullet and rate), `components` (what each container plays per view, with its spread limits), `particles`; `shots` is empty |
| `muzzle/materials-manifest.json` | `mvm-native-effect-materials-1`: one ready sprite picture per flash material, `alpha_basis` says where its opacity comes from |
| `hits/` | `native-vfx.json` and `manifest.json` of the nine non-blood hits, `confirmed-character-selector.json` (body part and outcome to system, size over distance) |
| `impacts/world-impacts.json` | `mvm-world-impacts-1`: `classes` (surface name to system and mark), `bullets` (the impact class of each of a bullet's five slots), `guns` (firing state to bullet), `physical_materials` (to surface number), `surface_names`, `curves` |

A material's `switches` are what its instances state; `switch_defaults` are what the graph uses for the others.

There are no `recorded_*` keys. A replay's own effect times, paths and owners belong to the imported match.

## How sure each part is

- **Exact**: which classes exist, their parents, components, particle modules, material values and switches, pictures, meshes, sockets, clips and montage sections; which effect, bullet and impact a gun uses, and the hit and surface tables. These are copied from the installed files.
- **Best guess**: which animation a creature plays in which state (the clips its class or animation graph names, sorted by their names; without such names the clips in its folder), which system an enemy sees where a script chooses it (the twin named `_FOE`; `foe_variants`, `enemy_by_name`), and which effect of a first-person ability belongs to which hand clip when only the folder ties them together, the same for the body, the walk and run poses of a held ability (the samples straight ahead of its movement blend) the clip a held model shows while nothing happens (by its name), and the place of an effect whose attach point the held model does not have (the model's origin). All are marked `best guess` in the files. The sprite picture of a flash material is its colour picture; where no switch says so, its opacity is the red channel.
- **Missing**: what a script decides at run time (which variant plays, timers, curves driven by code), the material graph itself (only its parameters are readable), third-person cloth and hair movements, walk and run poses that are only added on top of another pose (the held pose is then kept while walking), aim offsets, turns and the second mode of an ability, skins, sounds.

## Build

`EffectAssetExport/build.ps1 -Bundle <directory>` builds the exporter against an explicitly supplied dependency folder (`../Build-Exporters.ps1` builds both, see `../dependencies/README.md`). `EffectAssetExport <bundle> --self-test` checks the job reader without game files. The animations need the native decoder (`-Animation`). The scripts need Python 3.12 and nothing else.

## Run

Close the game. Set the map kit's variables (`MVM_PAKS`, `MVM_USMAP`, `MVM_BUNDLE`, `MVM_RUN_LOCKED`, `MVM_TASK5`) and `MVM_ANIMATION_EXPORT` and `MVM_EFFECT_EXPORT` (a packed copy of the map tools finds the last one itself), then:

```powershell
python -B tools/vfxkit/prepare_effects.py --out <work folder> --pack <new pack folder> --build-scan <build-scan.json> --agents Smonk,Hunter
```

`--agents` takes the game's folder names (the ones in a replay's class paths); without it every agent of the installed game is made. The run lists the packages once, then makes one agent at a time: its classes and all they draw, the animations it needs, its bundle; `_Common` comes last. Each export goes through the map kit's guard: one heavy job at a time, memory and time limits, never while the game runs.

A stopped run goes on with the same command: finished agents stay, an unfinished part is kept as `<name>.incomplete-<n>` and made again. A work folder of an older version of these scripts is put together again from its exports; a new exporter, or another list of what an agent needs, makes the exports again too. Exit code 75 means something outside was in the way (the game was started, too little memory). An agent that cannot be read is left out and named in `left_out`; the others are still made. An agent whose animations could not be exported is tried once more at the end; without them it is made with its other effects, `left_out` names `animations` and every ability and creature that needs one, and the next run tries it again. The pack is written only at the end.

Single steps for a developer: `build_effects.py` (plan and stage one agent), `effect_source.py <export> <package>` (print one exported package).

## Checks

`python -B -m unittest discover -s tools/vfxkit -p "test_*.py"` runs the whole kit against a made-up game with a fake exporter. It reads no game files.
