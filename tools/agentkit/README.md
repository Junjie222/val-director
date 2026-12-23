# Agent preparation tools

Builds an agent pack from your own installation: the agent's default third-person body and first-person arms, their skeletons and source base-colour textures, plus declared third-person normal maps, with an `agents-manifest.json` (`mvm-agent-pack-1`) that pins every file. Studio loads packs from a `packs` folder next to the app or from a folder listed in `MVM_DATA_ROOTS`.

`prepare_characters.py` runs this kit for every agent together with the animation and gun kits; it is what **Agents and guns** in Director's Prepare window starts (see `../mapkit/APP-PREPARATION-CONTRACT.md`). `agentkit.py` makes one agent by hand. The kit ships no game assets and no native reader dependencies. Packs are game-derived data for local use only: never distribute them.

## What it covers

- One agent per run, named by its native folder under `ShooterGame/Content/Characters` (for example `Wraith`, `Phoenix`, `Killjoy`).
- The two default meshes, at fixed paths: `Characters/<Code>/S0/3P/Models/TP_<Code>_S0_Skelmesh` and `Characters/<Code>/S0/1P/Models/FP_<Code>_S0_Skelmesh`, plus the agent's display metadata.
- Not covered: animation clips, weapons, skins and abilities. The gun and footstep sounds come from `../audiokit`. Third-person motion comes from the shared animation library sampled by bone name, which this kit does not generate.

## Build

`CharacterAssetExport/build.ps1 -Bundle <directory>` builds the exporter against an explicitly supplied dependency folder holding CUE4Parse, CUE4Parse-Conversion, OffiUtils and Newtonsoft.Json (the same folder the map kit's exporters use; `../Build-Exporters.ps1` builds it, see `../dependencies/README.md`). The build records hashes in `BUILD-INFO.json`.

## Run

Close the game. Set `MVM_PAKS` to the installed game's Paks folder, `MVM_USMAP` to mappings for that exact build and `MVM_BUNDLE` to the dependency folder, then:

```powershell
python -m pip install -r tools/agentkit/requirements.txt
python -B tools/agentkit/agentkit.py run Phoenix --out <new-folder>
```

The run writes two explicit jobs, exports each mesh through the map kit's guard (`../mapkit/run-locked.ps1`: one native job at a time, memory and time budgets), and stages `<new-folder>/pack`. Nothing is written inside the installation, and an existing output folder is never reused. Add `--sibling-skeleton` when an export reports that a mesh does not reference its skeleton; the skeleton is then read from the mesh's sibling `_Skeleton` package and every bone and parent is checked against the mesh.

`python -B tools/agentkit/agentkit.py jobs <Code> <new-folder>` only writes the two job files.

The exporter refuses while the game runs, refuses encrypted archives and reads only the packages a job names.

Third-person normals come only from the material's declared `Normal`/`PM_Normals` texture and a verified export. The raw decoded PNG is converted from DirectX to glTF normal orientation by inverting green; the decoder's blue/Z is retained. The source hash and conversion are recorded in the pack manifest. First-person arms still carry base colour only. Native `MRAE`/`PM_SpecularMasks` layouts are reported as unhandled rather than assumed to be glTF ORM; the native character shader's full appearance is not reproduced.

For a reconstructed PBR material, the standalone stager accepts `--packed-mask-layout cue-mra`. This explicit option uses CUE4Parse's convention for named `MRA`/`MRAE` maps: source R is metallic, G roughness and B ambient occlusion, reordered into glTF ORM. Source alpha is unused. It requires a successful export record for the declared texture and records its hash, interpretation and limitations. This is an inferred material transport, not verified reproduction of the proprietary Ares character shader. The default workflow does not enable this interpretation.

## Checks

`python -B -m unittest discover -s tools/agentkit -p "test_*.py"` covers the job writer, argument handling and material-channel staging. It reads no game files.

`tests/AgentPack` loads a staged pack through the app's own readers without opening a window: build it, then run `AgentPack.exe <app folder> <pack folder> <new-report.json>`. It passes when the manifest is accepted, both rigs load with geometry, and their skeletons carry the bones the shared animation libraries drive. How the agent looks in a frame is a separate check.

Status 2026-11-11: one complete `run` (Phoenix, on a 13.10 install) produced a pack whose two meshes are byte-identical to an earlier hand-run export of the same agent, and that pack passes `tests/AgentPack` (body 2 parts and 117 joints, arms 1 part and 104 joints; 104 of the 121 body library bones and all 104 arm bones present).
