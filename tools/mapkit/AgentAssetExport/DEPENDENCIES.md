# AgentAssetExport

Exports explicitly listed static meshes, materials and textures from the installed game's files. It compiles against the dependency folder described in `tools/dependencies/README.md`; `tools/Build-Exporters.ps1` builds both.

`AgentAssetExport <dependency folder> <paks> <mappings.usmap> <job.json> <new output> <output root>`

- Run it through `../run-locked.ps1` with the game closed.
- The output must be a new folder below the output root, outside the game install and the dependency folder, with no linked folders on the way.
- It refuses encrypted containers, records the archive files before and after, and converts one object at a time.
- Large meshes are moved to their own origin first, so far-away geometry keeps its precision.
- `AgentAssetExport --self-test` checks the program without game files.
