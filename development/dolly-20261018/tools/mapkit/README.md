# mapkit: map geometry for any VALORANT map

mapkit builds the Studio's static world scene for a map from the map package alone. It is map-agnostic: the only
input is the map's package path. Corrode (`/Game/Maps/Rook/Rook`) was the first run. Pearl (`/Game/Maps/Pitt/Pitt`)
is the validation case, because the app already ships a hand-built Pearl scene.

Everything is offline and read-only. Two approved tools read the installed archives, both under
`bodies-pass-20261018\run-locked.ps1` (the machine-wide mutex shared with the GPU checks; it refuses while VALORANT
runs). The Python is stdlib-only Python 3.12. Outputs go only under the `--out` folder (`task-5\map-<code>-pass`),
never into the repo, the install, existing passes or packages.

## One command per map

Run from PowerShell, not Git Bash: Git Bash rewrites `/Game/...` into a Windows path.

```powershell
$py="$env:LOCALAPPDATA\Programs\Python\Python312\python.exe"
& .\MapCensus\build.ps1                                   # once: builds MapCensus.exe (offline, approved bundle DLLs)
& $py -B .\mapkit.py run --map /Game/Maps/Rook/Rook --out C:\Users\USER\Documents\Codex\2026-10-13\task-5\map-rook-pass --display-name Corrode
```

`run` chains the stages below. Each stage keeps finished products and skips them, so after an interruption you rerun
the same command. Interrupted export folders are renamed `<job>.incomplete-<n>` and the job runs again. If a
VALORANT process is running, the export stops so you can resume later.

| Stage | What it does | Product |
|---|---|---|
| `census` | `MapCensus.exe`: the persistent level, every `LevelStreaming` reference (class, flags, transform), every StaticMesh / ISM / HISM component (owner actor and class, scalar flags such as `bHidden`, `bHiddenInGame` and `DetailMode`, mesh, override materials, absolute UE transform, per-instance matrices, LOD `MapBuildDataId`s), every referenced mesh (`LightMapCoordinateIndex`, UV count, slots, LOD0 sections with material index and triangles) and the package-store closure | `census/census.json` |
| `plan` | Classifies levels and components (rules below), builds variants (mesh plus effective per-slot materials) and writes AgentAssetExport jobs. Job names carry a content hash (`map-rook-mesh-003-d1bbfc48`), so a recomposed batch never reuses a finished folder | `plan/levels.json`, `placements.json`, `variants.json`, `summary.json`, `jobs/*.json` |
| `export` | Runs each job with `agent-vfx-pass-20261019\AgentAssetExport\bin-plus` under run-locked. Meshes are exported as geometry only, and each material once (its parameter JSON, parent chain and textures). A job is skipped when every item is already exported | `export/<job>/` |
| `assemble` | Writes the world GLB in the Pearl app scene's format, the lightmap-UV sidecar and the evidence. Builds the sky dome as a separate GLB | `scene/<code>-world.glb`, `.lightmap-uv.bin/.json`, `.evidence.json`, `scene/<code>-sky.glb`, `scene-manifest.json` |
| `verify` | Re-reads the GLB on its own and checks it against the census, the plan and the app importer's limits. `--probe-census` cross-checks an earlier, independent census | `scene/verification.json` |
| `clean-cache` | Deletes the resized-image cache once the GLB exists (the images are embedded) | |

## Validating on a map the app already has (Pearl)

These stages need no full re-export:

```powershell
$ref='C:\Users\USER\Documents\Codex\2026-10-13\task-5\native-vfx-pass-20261019\build\desktop\bin\Release\net10.0-windows\playback-data\B Site Replay Slice.glb'
& $py -B .\mapkit.py census  --map /Game/Maps/Pitt/Pitt --out ...\map-pitt-pass
& $py -B .\mapkit.py plan    --map /Game/Maps/Pitt/Pitt --out ...\map-pitt-pass
& $py -B .\mapkit.py sample  --out ...\map-pitt-pass --reference $ref   # re-exports ~32 varied placements only
& $py -B .\mapkit.py compare --out ...\map-pitt-pass --reference $ref
```

`compare` matches every reference node that carries `mvmSource*` extras to the census by (map, owner, component,
instance). It compares transforms, LOD0 section triangle counts and per-section material names, and lists coverage
differences by class. `sample` assembles a mini scene from fresh exports. `compare` then checks that mini scene against
the reference, triangle by triangle, on world positions, UV0 and material names.

## Scene format (what the app consumes)

The world GLB follows the world part of the Pearl app scene (`B Site Replay Slice.glb`):

- one self-contained GLB 2.0 with a flat list of root nodes, one per placement;
- each node has a column-major `matrix` (UE cm Z-up converted to glTF m Y-up by the (x, z, y) swap and /100) and
  extras `mvmSourceMap / mvmSourceOwner / mvmSourceComponent / mvmInstanceIndex / mvmVariantId`. These are the keys
  the Pearl lightmap join (`lightmap-pass-20261017/build_lightmap_data.py`) used;
- each primitive is one LOD0 section, with `POSITION`, unit `NORMAL`, `TEXCOORD_0` and uint32 indices. There are no
  vertex colours, skins, morphs, animation or texture transforms;
- materials are base-colour PBR: an embedded PNG, `doubleSided`, and one repeat/linear sampler;
- `asset.extras.mvmScopeNote` is at most 512 characters, as `GltfScene.ReadScopeNote` requires. The file has no
  replay bolt or camera-relative nodes; those are replay-specific and belong to the app.

The app builds one leaf for each node × primitive. `scene/<code>-world.evidence.json` → `summary.leaves` is the exact
number that replaces the Pearl-only `9271` check in `GpuWorldRenderer`. Culling and shadow cells are built at run
time from leaf bounds, so no file is needed for them.

**Lightmap sidecar.** `<code>-world.lightmap-uv.bin/.json` holds the UVs of each mesh's `LightMapCoordinateIndex`
channel. They are in source vertex order, keyed by glTF (mesh, primitive), in the `SourceLightmaps` `Uv` + `Meshes`
layout. `evidence.placements[*]` carries each node's `MapBuildDataId`s for the BuiltData join. Atlas, Nodes and
Coefficients come from the lighting stage.

**Material policy (approximation; recorded per material in the evidence).**

- Base colour: `PM_Diffuse`, then `Diffuse`, `Albedo` or `BaseColor`, times `DiffuseColor`. An untextured material
  uses its colour parameter, or labelled neutral grey.
- The native blend mode comes from the exported parent chain:
  - `Masked` becomes `MASK` at the recovered clip value, but only when the texture has alpha below 255;
  - `Translucent` becomes `BLEND`, using the `Opacity` scalar;
  - `Additive` / `Modulate` and non-surface domains (decals) are skipped;
  - `MSM_Unlit` becomes `KHR_materials_unlit`.
- Diffuse is capped at `--texture-cap` (default 384 px), lowered automatically to fit the app's 64 M decoded-pixel
  budget. The budget is charged per material, as GltfScene does. Resizing uses Windows' own WIC codecs
  (`resize_png.ps1`).
- Native shaders, MRA/normal/emissive maps, lightmaps, sky and fog are not applied here.

## Classification rules (`mk_plan.py`)

Levels are classified by name with the map prefix removed. The first rule that matches wins. Art rules require
`LevelStreamingAlwaysLoaded` (or the persistent level).

| Level name | Class | In the world scene |
|---|---|---|
| (persistent) | persistent | yes, component rules apply |
| `Art_VFX*` | vfx | no (particles/cards; no static meaning) |
| `Art_CharacterScale`, `Art_KeyArtCameras`, `Art_Cameras` | reference | no |
| `Art_*`, `Ground*`, `Env*`, `Shell*`, `Vista*`, `Geo*`, `Static*` | art | yes |
| `Lighting` | lighting | visible meshes only (lamp fixtures and props); blockers excluded |
| `Lighting_*` | lighting-aux | no |
| gameplay, modes, BV, kill/callout volumes, navmesh, lanes, activations, live story/updates, truck sequences, audio, design/blockout/greybox, cameras, spawn points, esports, auxiliary zones | non-art | no |
| anything else | unclassified | no; listed in `plan/summary.json → excluded_levels`; add a rule after inspection |

Components inside included levels are excluded, in this order:

1. census error;
2. mesh not resolved to a UStaticMesh with sections (blueprint template meshes);
3. owner actor `bHidden`, `bHiddenInGame` or `bVisible=false` (recorded flags);
4. sky dome/box (kept for the sky GLB);
5. `SM_Glow_*` / light-shaft cards;
6. blocker by name, or a basic shape or `bCastHiddenShadow` mesh in the lighting level (inferred);
7. gameplay/volume actor classes;
8. ISM with zero instances;
9. engine packages. AgentAssetExport accepts `ShooterGame/Content` only, so `Engine/Content/BasicShapes` cannot be
   exported.

`DetailMode` (Medium/High) components are included, which matches the game at its highest detail setting.

## Adding the next map

1. `run --map /Game/Maps/<Code>/<Code>` into `task-5\map-<code>-pass`.
2. Open `plan/summary.json` and check `excluded_levels`. An `unclassified` level needs a rule in `LEVEL_RULES`.
   Rerun `plan` after deleting `plan/`; finished exports stay valid.
3. Check `scene/verification.json`. A failed triangle check means the scene needs the app's per-scene triangle cap
   raised to the reported value.
4. The app side needs a per-map data root for the GLB and its leaf count. Lighting, materials and sky are separate
   stages.

## Files

- `mapkit.py`: entry point.
- `mk_common.py`: paths, which `MVM_*` environment variables can override, and run-locked.
- `mk_plan.py`, `mk_export.py`, `mk_assemble.py`, `mk_verify.py`, `mk_glb.py`: the stages, plus a stdlib GLB
  reader/writer and the UE↔glTF transforms.
- `resize_png.ps1`: WIC downscale.
- `MapCensus/`: C# census tool. It copies AgentAssetExport's provider and safety code: it refuses while VALORANT runs,
  mounts only unencrypted TOCs, uses no keys or network, and checks TOC hashes before and after. It builds offline
  against `approved-fmodel\bundle`.
