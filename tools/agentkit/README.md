# Agent preparation tools

Builds an agent pack from your own installation: the agent's default third-person body and first-person arms, their skeletons and source base-colour textures, with an `agents-manifest.json` (`mvm-agent-pack-1`) that pins every file. Studio loads packs from a `packs` folder next to the app or from a folder listed in `MVM_DATA_ROOTS`.

This is a source pipeline, not yet an automatic workflow in the app. It ships no game assets and no native reader dependencies. Packs are game-derived data for local use only: never distribute them.

## What it covers

- One agent per run, named by its native folder under `ShooterGame/Content/Characters` (for example `Wraith`, `Phoenix`, `Killjoy`).
- The two default meshes, at fixed paths: `Characters/<Code>/S0/3P/Models/TP_<Code>_S0_Skelmesh` and `Characters/<Code>/S0/1P/Models/FP_<Code>_S0_Skelmesh`, plus the agent's display metadata.
- Not covered: animation clips, weapons, skins, abilities and audio. Third-person motion comes from the shared animation library sampled by bone name, which this kit does not generate.

## Build

`CharacterAssetExport/build.ps1 -Bundle <directory>` builds the exporter against an explicitly supplied dependency folder holding CUE4Parse, CUE4Parse-Conversion, OffiUtils and Newtonsoft.Json (the same folder the map kit's exporters use; see `../mapkit/AgentAssetExport/DEPENDENCIES.md`). The build records hashes in `BUILD-INFO.json`.

## Run

Close the game. Set `MVM_PAKS` to the installed game's Paks folder, `MVM_USMAP` to mappings for that exact build and `MVM_BUNDLE` to the dependency folder, then:

```powershell
python -B tools/agentkit/agentkit.py run Phoenix --out <new-folder>
```

The run writes two explicit jobs, exports each mesh through the map kit's guard (`../mapkit/run-locked.ps1`: one native job at a time, memory and time budgets), and stages `<new-folder>/pack`. Nothing is written inside the installation, and an existing output folder is never reused. Add `--sibling-skeleton` when an export reports that a mesh does not reference its skeleton; the skeleton is then read from the mesh's sibling `_Skeleton` package and every bone and parent is checked against the mesh.

`python -B tools/agentkit/agentkit.py jobs <Code> <new-folder>` only writes the two job files.

The exporter refuses while the game runs, refuses encrypted archives and reads only the packages a job names.

## Checks

`python -B -m unittest discover -s tools/agentkit -p "test_*.py"` covers the job writer and argument handling. It reads no game files.

`tests/AgentPack` loads a staged pack through the app's own readers without opening a window: build it, then run `AgentPack.exe <app folder> <pack folder> <new-report.json>`. It passes when the manifest is accepted, both rigs load with geometry, and their skeletons carry the bones the shared animation libraries drive. How the agent looks in a frame is a separate check.

Status 2026-11-11: one complete `run` (Phoenix, on a 13.10 install) produced a pack whose two meshes are byte-identical to an earlier hand-run export of the same agent, and that pack passes `tests/AgentPack` (body 2 parts and 117 joints, arms 1 part and 104 joints; 104 of the 121 body library bones and all 104 arm bones present).
