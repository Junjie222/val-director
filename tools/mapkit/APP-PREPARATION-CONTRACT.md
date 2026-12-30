# Prepare map: what the Studio runs and what it needs

**Prepare map** on the start screen builds one map, or the agents and guns, from the installed game. It finds the game folder itself, makes the mappings file itself, starts only programs from its own `map-tools` folder, and never starts the game, reads a running process, or uses the network. A copy of Director without `map-tools` says so and starts nothing.

## The map-tools folder

`tools/Build-Exporters.ps1` builds the exporters and their libraries from pinned source. `tools/Build-MapTools.ps1` puts them together with the scripts and a small Python into one folder. That folder goes next to `Valorant-Director.exe` as `map-tools`.

```powershell
./tools/Build-Exporters.ps1 -OutputDirectory <new folder A> -Animation
./tools/Build-MapTools.ps1 -OutputDirectory <app>/map-tools -Exporters <folder A> -Python <unpacked CPython 3.12 embeddable package>
```

`-Animation` compiles the decoder for the game's animation clips and needs the Visual Studio C++ tools on the PC that builds the release.

The user needs no .NET SDK and no Python. The tools run on the .NET 10 Desktop Runtime the Studio needs anyway; `-SelfContained` adds a private copy for a self-contained release.

`map-tools/preparation-tools.json` (schema `mvm-map-preparation-tools-1`) describes the folder:

- `version`: SHA-256 over the program files. Test receipts name it.
- `python`: the bundled `python.exe`. `tools`: one relative path for each of `mappings`, `mapkit`, `package_map`, `build_scan`, `archive_sample`, `compatibility`, `export`, `guard`, `census`, `builtdata`, `environment`, `scene_check`, `texture`, `atlas_check`, `characters`, `character_export`, `animation_export`. Three more are optional: `effects`, `cosmetics` and `sounds`. `effect_export` and `sound_export` are the programs of the first and the last. `Build-MapTools.ps1` names them when the checkout has `vfxkit/prepare_effects.py`, `skinkit/prepare_cosmetics.py` or `audiokit/prepare_sounds.py`. The Studio switches a part off, with the reason, when its tool is not named.
- `dependency_root` and `renderer_root`: the exporters' libraries, and the folder AtlasCheck loads its OpenGL binding from.
- `files`: `{path, sha256, bytes}` for every file in the folder except this one. A missing, changed or added file stops the run before anything is read.
- `supported_inputs`: the tested game versions. It may be empty.

Paths the exporters rely on: the kits in `scripts` (`mapkit`, `agentkit`, `animkit`, `povkit`, `spikekit`, `vfxkit`, `skinkit`, `audiokit`) and `scripts/replaykit` stay side by side, the three version scripts stay together in `scripts`, and each exporter stays two folders below the top (`tools/<name>/<name>.exe`), because it looks for a private runtime in `../../dotnet`.

## Tested and not tested

The Studio hashes the installed program and the mappings, and looks them up in `supported_inputs`.

| Installed program | Mappings | Map | Result |
| --- | --- | --- | --- |
| listed | the listed ones | listed | "Tested with this game version." The receipt must match the tools, the hashes and the map. |
| listed | the listed ones | not listed | Runs. "This map was not tested with this game version." |
| listed | other ones | any | Refused: the mappings belong to another version. |
| not listed | any | any | Runs. "Not tested with this game version." |

The mark is shown while the map is built and when it is finished, and it is written to `request.json` and `receipt.json`. It changes no check. Every map, tested or not, is accepted or refused on what its own run shows: the census and export must finish, the geometry, lighting, environment and material checks must pass, the map's own record must name the same map, the game files must match their signed list, the pack must carry every layer with matching hashes, and the Studio's inventory must accept it for exactly the game version named in the installed program.

A row in `supported_inputs` has `executable_sha256`, `mappings_sha256`, `replay_build`, `native_packages` and `qualification_receipt`. The receipt (schema `mvm-map-tools-qualification-1`) repeats those values and the tool `version`, and names one evidence file for each of `native_dependencies`, `mapkit_all_stages`, `primary_asset_identity`, `signed_archive_sample`, `layer_preserving_package` and `studio_inventory`. A row is added only after a complete run with the graphics check:

```powershell
./tools/Record-TestedMap.ps1 -Run "<workspace>/.map-preparation/<id>" -Tested <folder T>
./tools/Build-MapTools.ps1 -OutputDirectory <new folder> -Exporters <folder A> -Python <package> -Tested <folder T>
```

The first script refuses a run that did not finish, that left out a check or that was made with other map tools than the maps already in the folder. It writes hashes, counts and step names, no game data and no local paths. The second one makes the same tools (same `version`) with the tested maps listed.

## Steps of a run

1. `Mappings.exe <program> <run>/game.usmap <run>/mappings-receipt.json`, unless the user chose a mappings file.
2. `installed_native_build_scan.py`: the game version named in the program.
3. `mapkit.py run --map <package> --out <run>/pass --display-name <name>`: census, plan, export, geometry, lighting, environment, sky and materials, each with its own check.
4. `AgentAssetExport` through `run-locked.ps1`: the map's own record (PrimaryAsset).
5. `native_archive_sample.py`: a sample of the game files against their signed list.
6. `map_compatibility_evidence.py`: which game version the map belongs to.
7. `package_generated_map.py`: the finished pack.

The pack is then checked and moved into `<workspace>/packs/maps/generated-<id>` in one step. Existing packs and open projects are not touched. `<workspace>` is `%LOCALAPPDATA%/VALORANT Movie Maker/workspace`, or the folder in `MVM_WORKSPACE_ROOT`. Everything a run writes stays in `<workspace>/.map-preparation/<id>`: `request.json`, `receipt.json`, one output and one error log per step, the exporters' `run-records`, and the pass itself. Once the map is added, the pass (the exported game files) is deleted; the lists, receipts and logs stay. A failed or stopped run adds no map and keeps its pass.

A run that was stopped (cancelled, the game was started, the PC was switched off or ran out of memory) goes on in the same folder when the same map is prepared again with the same game version, tools and choices. `attempt.json` lists the finished steps and how each start ended. Finished steps are kept; what the step under way had left is moved to `<name>.earlier-<n>` and the step runs again; `mapkit` goes on by itself. After the same failure twice in a row the next start uses a new folder. After an update of the tools a stopped map goes on in its folder as well: every step runs again, and `mapkit` keeps the parts whose programs and scripts did not change (`pass/stage-code.json`); the others, and what was built from them, are moved to `<name>.earlier-<n>` and made again. Agents, abilities, skins and sounds start in a new folder after an update. `mapkit` ends with exit code 75, and the guard with 97 or 98, when only something outside the run was in the way (the game was started, too little memory or disk space, another map tool or a render at work); that counts as stopped, not as failed.

Limits: the game must be closed the whole time; 2 GB of free memory and 15 GB of free disk space to start. During the run up to four exporters work at once below normal priority (another starts only while 2.2 GB of memory is free, otherwise one at a time), wait up to 15 minutes for 1 GB of free memory and as long for another map tool or render to finish, stop when less than 400 MB stays free for a minute (or less than 200 MB for 20 seconds) and then try that export again (three times at most), and stop below 3 GB of free disk space. All processes of a run live in one Windows job (5 GiB, 32 processes) that ends with the Studio. A render started in the Studio stops the run.

## Agents and guns

The **Agents and guns** button prepares the default third-person body, first-person arms and guns of every agent, with their animations, in one run. It uses the same service, limits, receipts and resume rules as a map. Its steps:

1. `Mappings.exe`, as above.
2. `installed_native_build_scan.py`, as above.
3. `agentkit/prepare_characters.py --out <run>/pass --pack <run>/packs/characters/candidate --build-scan <run>/build-scan.json [--effects <app>/source-vfx]`: one listing of the game's packages, the body animations (`animkit`), the guns (`povkit`), the spike (`spikekit`), then every agent (`agentkit`).

The set goes to `<workspace>/packs/characters/generated-<id>`: `body/`, `guns/`, `agents/<Code>/` and `characters-manifest.json` (schema `mvm-characters-1`), which lists every file with its size and SHA-256. It is added only when that list matches the folder exactly and Director's own readers accept each agent. An agent whose files cannot be exported is left out and named in the result; without the body animations, the guns or any agent nothing is added. The weapon sight in `guns/sights/` (`mvm-pov-sights-1`) is optional: a set without it gives the reason under `guns_left_out`, and the result names it. So is `spike/` (`mvm-prepared-spike-1`): the spike, the defuser and what empty hands hold, with their clips.

When the app folder holds an effects bundle (`source-vfx/native-vfx.json`) with the meshes of Gekko's Wingman and Thrash, the set also gets `creatures/` (`mvm-ability-creatures-1`): their animations, made for those exact mesh files. The manifest's `creatures` lists what was made and what was left out, with the reason. A copy without such a bundle draws no ability creatures, so nothing is made for it.

Director uses the newest set: the agents as agent packs, the body animations and guns where its own `source-players` and `source-pov` folders hold none, and the creature animations where `source-vfx/creatures` is missing. `MVM_PREPARED_CHARACTERS_OFF=1` ignores prepared sets. Skins, ability effects and sounds are not part of it.

## Abilities, skins and sounds

These use the same service, limits, receipts and resume rules. After the mappings and the game version there is one step:

| Word | Command | Goes to | List |
| --- | --- | --- | --- |
| `effects` | `prepare_effects.py --out <run>/pass --pack <run>/packs/effects/candidate --build-scan <run>/build-scan.json` | `packs/effects/generated-<id>` | `effects-manifest.json`, schema `mvm-effects-set-1` |
| `sounds` | `prepare_sounds.py` with the same arguments, `packs/audio/candidate` | `packs/audio/generated-<id>` | `sounds-manifest.json`, schema `mvm-sounds-1` |
| `skins` | `prepare_cosmetics.py` with the same arguments, `packs/cosmetics/candidate`, and `--tuples <run>/wanted.json` | one folder per skin: `packs/cosmetics/<key>` | `cosmetics-manifest.json`, schema `mvm-cosmetics-1` |

`wanted.json` (schema `mvm-cosmetic-tuples-1`) lists the skins a match needs: `tuples: [{key, skin, level, chroma, class_path, primary}]`, taken from `asset_tuples` in the replay's cosmetics layer. `class_path` and `primary` name the weapon the skin was on; without them it gets no magazine, silencer, scope or sight and only its own animations. A gun buddy is a row with its charm under `skin` and an empty `chroma`. Plain guns are in the list too, because their silencer or scope comes this way, unless the app has guns of its own. Skins that are already here and skins this game version could not give are not in it. A key has letters and digits only, 64 at most.

The list in the finished folder has:

- `schema`, and `game_version`: the version named in `build-scan.json`.
- `made`: the names of what was made. For skins these are the keys, and each has a folder `<key>/cosmetic-manifest.json`. An empty list means the run failed; for skins the list is still kept when `left_out` says why.
- `kit` (skins): the number of the skin kit. A list of another kit is not looked at, and a skin of another kit is made again.
- `left_out`: `[{part, reason}]`. For skins `part` is the key. The reason is one plain sentence.
- `files`: `{path, bytes, sha256}` for every file in the folder except the list itself, with forward slashes. A missing, changed or added file refuses the set.

A line `PROGRESS Exporting part 2 of 9` on the output is shown to the user and moves the bar. Exit code 75 means that something outside the run was in the way; the same command goes on later. Any other code is a failure, and the last line on the error output is shown. The variables are the ones `prepare_characters.py` reads (`MVM_PAKS`, `MVM_USMAP`, `MVM_BUNDLE`, `MVM_RUN_LOCKED`, `MVM_CHARACTER_EXPORT`, `MVM_ANIMATION_EXPORT`, `MVM_TEXTOOL`).

Skins that an earlier match brought stay as they are, unless this version of Director cannot read them; then the new one takes their place. The list of each run is kept as `packs/cosmetics/list-<id>.json`.

## Prepare this match

The button on a replay's card looks up what is missing for that match and makes it in this order: map, agents and guns, skins, abilities, sounds. Each part is an ordinary run as described above. **Pause** stops the part under way; everything finished stays, and **Resume** goes on. A part that fails does not hold up the others, and is named at the end.

Agents and guns are ready when every agent of the match is there, and the spike if the match has one; abilities when every agent of the match has them, from the match's own game version or the installed one. What the installed game could not give (`left_out` and `guns_left_out` in the finished set, `left_out` in the lists of skins) is not asked for again and again: the part says what is missing and why, and **Try again** makes it once more. On the command line that is `--try-again`.

## Running it without the window

```powershell
./Valorant-Director.exe --prepare-map <new result.json> Bind
./Valorant-Director.exe --prepare-map <new result.json> agents
./Valorant-Director.exe --prepare-map <new result.json> effects
./Valorant-Director.exe --prepare-map <new result.json> sounds
./Valorant-Director.exe --prepare-map <new result.json> skins --replay <replay.vrf>
./Valorant-Director.exe --prepare-map <new result.json> match --replay <replay.vrf>
```

`skins` and `match` need a replay that Director has read before.

This uses the same service, limits and checks as the window. `--install <folder>` and `--mappings <file>` replace the automatic choices, `--wait-minutes <n>` waits for free memory first, and `--no-graphics-check` leaves out the one check that opens a hidden OpenGL window (the run then records it as skipped), and `--keep-work-files` keeps the pass of a finished run. Progress goes to `<result.json>.log`. It is a window program: wait for the process to end before reading the result.
