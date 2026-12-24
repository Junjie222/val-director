# Map preparation tools

These scripts and exporters turn a map from the installed game into a map pack with geometry, baked lightmaps, light volume, environment, sky and materials. No game assets are part of this repository.

`tools/Build-Exporters.ps1` builds the exporters and their libraries. `tools/Build-MapTools.ps1` puts them, the scripts and a small Python into the `map-tools` folder the Studio uses (see `APP-PREPARATION-CONTRACT.md`).

## Explicit inputs

Set `MVM_PAKS` to the installed game's Paks directory, `MVM_USMAP` to matching mappings, `MVM_BUNDLE` to an audited native dependency directory, optionally `MVM_RUN_LOCKED` and `MVM_AGENT_EXPORT` to override the included guard and built exporter. Optional overrides select MapCensus, MapBuiltData, MapEnv, SceneCheck, TexTool and AtlasCheck. Paths default relative to this package, never to a developer's account. Use a writable output directory outside the game install and dependency bundle.

Build the tools with `tools/Build-Exporters.ps1`. The single `build.ps1` files next to each tool still work for a quick rebuild; those that read game files take `-Bundle <dependency folder>`.

Run `python mapkit.py run --map /Game/Maps/Rook/Rook --out <new-directory> --display-name Corrode`. Stages are resumable and retain completed products. They cover census, plan, export, assemble, geometry verification, lighting, environment, backdrop, materials and the objects that change during a match (walls that break, doors that move). Wrap the products using `../replaykit/make_map_pack.py` with all layer receipts, sky products and explicit compatibility evidence. Map-only output does not prove replay support or native visual fidelity.

## Limits

- Engine BasicShapes come from explicit installed-asset export jobs during `run`, with census count, bounds and output-hash checks. `engine-shapes --reference` remains an optional import.
- A map is made of the levels the game always loads and that are art or lighting by their name. When the name says nothing, what the level holds decides: mostly static art with baked light, or the sun. Where no lighting level is always loaded, the only standard one is used (inferred), and if it is a lighting scenario its light data serves every level. A map of which more than 15% of the static triangles would be left out is refused.
- Native tools read unencrypted IoStore containers only.

Native readers refuse exact game processes, encrypted archives and outputs inside the game install or dependency bundle. Reparse-point paths are refused. The game must be closed. Do not launch GPU checks while the user's Studio preview is open.

## CPU checks

`python -B -m unittest discover -s tools/mapkit -p "test_*.py"`

`dotnet run --project tools/mapkit/NativeSafety.Tests -c Release`

The Python verification layer imports `tools/replaykit/make_map_pack.py`; keep both source directories together. Native input and path-safety tests do not read game archives or render images.

`powershell -NoProfile -File tools/mapkit/test-run-locked.ps1`

`tools/mapkit/AgentAssetExport/bin/Release/net10.0/AgentAssetExport.exe --self-test`

Completed verified passes can be wrapped with `python -B tools/mapkit/package_generated_map.py --pass-dir <completed-pass> --name Corrode --output-root <existing-owned-dir> --out <new-pack-dir>`. The wrapper requires all geometry/lighting/environment/material evidence and preserves multipart sky and receipts; packaging alone is not proof of native parity.
