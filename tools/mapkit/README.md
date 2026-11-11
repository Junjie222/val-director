# Map preparation tools

This source pipeline preserves geometry, baked lightmaps, light volume, environment, sky and material layers. It is not yet an automatic clean-install workflow and ships no game assets or native dependency bundle.

## Explicit inputs

Set `MVM_PAKS` to the installed game's Paks directory, `MVM_USMAP` to matching mappings, `MVM_BUNDLE` to an audited native dependency directory, optionally `MVM_RUN_LOCKED` and `MVM_AGENT_EXPORT` to override the included guard and built exporter. Optional overrides select MapCensus, MapBuiltData, MapEnv, SceneCheck, TexTool and AtlasCheck. Paths default relative to this package, never to a developer's account. Use a writable output directory outside the game install and dependency bundle.

Build AgentAssetExport, MapCensus, MapBuiltData and MapEnv with their `build.ps1 -Bundle <directory>`. These still use external CUE4Parse/OffiUtils/Newtonsoft DLL references; source provenance and redistribution licensing must be resolved before bundling them. Builds record hashes in BUILD-INFO.json; a hash is not a license clearance. AtlasCheck requires `-AppBin <matching Studio build>`. SceneCheck uses pinned SharpGLTF 1.0.6 from nuget.org; TexTool uses Windows WPF.

Run `python mapkit.py run --map /Game/Maps/Rook/Rook --out <new-directory> --display-name Corrode`. Stages are resumable and retain completed products. They cover census, plan, export, assemble, geometry verification, lighting, environment, backdrop and materials. Wrap the products using `../replaykit/make_map_pack.py` with all layer receipts, sky products and explicit compatibility evidence. Map-only output does not prove replay support or native visual fidelity.

## Remaining bootstrap requirements

- AgentAssetExport source and the guarded runner are included; the exporter compiles against the existing local dependency set and passes no-asset self-tests. A reproducible upstream dependency build and archive integration validation remain required. See `AgentAssetExport/DEPENDENCIES.md`.
- Engine BasicShapes now use explicit installed-asset export jobs by default during `run`, with census count/bounds and output-hash checks. Raw GLBs retain native UV channels. This orchestration is covered by synthetic CPU tests but still needs installed-asset validation. `engine-shapes --reference` remains an optional legacy import, not a bootstrap requirement.
- Native tools currently read explicitly named unencrypted IoStore containers. Container coverage across builds needs verification.
- Runtime orchestration, mappings discovery and automatic map/agent generation are separate from this command-line source pipeline.

Native readers refuse exact game processes, encrypted archives and outputs inside the game install or dependency bundle. Reparse-point paths are refused. The game must be closed. Do not launch GPU checks while the user's Studio preview is open.

## CPU checks

`python -B -m unittest discover -s tools/mapkit -p "test_*.py"`

`dotnet run --project tools/mapkit/NativeSafety.Tests -c Release`

The Python verification layer imports `tools/replaykit/make_map_pack.py`; keep both source directories together. Native input and path-safety tests do not read game archives or render images.

`powershell -NoProfile -File tools/mapkit/test-run-locked.ps1`

`tools/mapkit/AgentAssetExport/bin/Release/net10.0/AgentAssetExport.exe --self-test`

Completed verified passes can be wrapped with `python -B tools/mapkit/package_generated_map.py --pass-dir <completed-pass> --name Corrode --output-root <existing-owned-dir> --out <new-pack-dir>`. The wrapper requires all geometry/lighting/environment/material evidence and preserves multipart sky and receipts; packaging alone is not proof of native parity. See `AgentAssetExport/CODECS.md` for the managed default codec path and remaining qualification.
