# mapkit: map geometry and baked lighting for any VALORANT map

mapkit builds the Studio's static world scene, its baked lightmaps and its light volume for a map from the map package
alone. It is map-agnostic: the only
input is the map's package path. Corrode (`/Game/Maps/Rook/Rook`) was the first run. Pearl (`/Game/Maps/Pitt/Pitt`)
is the validation case, because the app already ships a hand-built Pearl scene.

Everything is offline and read-only. Three tools read the installed archives (the approved AgentAssetExport and
mapkit's own MapCensus and MapBuiltData, which copy its provider and safety code), all under
`bodies-pass-20261018\run-locked.ps1` (the machine-wide mutex shared with the GPU checks; it refuses while VALORANT
runs). The Python is stdlib-only Python 3.12. Outputs go only under the `--out` folder (`task-5\map-<code>-pass`),
never into the repo, the install, existing passes or packages.

## One command per map

Run from PowerShell, not Git Bash: Git Bash rewrites `/Game/...` into a Windows path.

```powershell
$py="$env:LOCALAPPDATA\Programs\Python\Python312\python.exe"
& .\MapCensus\build.ps1                                   # once: builds MapCensus.exe (offline, approved bundle DLLs)
& .\SceneCheck\build.ps1                                  # once: builds SceneCheck.exe (SharpGLTF 1.0.6 from the local NuGet cache)
& .\MapBuiltData\build.ps1                                # once: builds MapBuiltData.exe (offline, approved bundle DLLs)
& $py -B .\mapkit.py run --map /Game/Maps/Rook/Rook --out C:\Users\USER\Documents\Codex\2026-10-13\task-5\map-rook-pass --display-name Corrode
```

`run` chains `census`, `plan`, `export`, `assemble`, `verify` and then the lighting stages `builtdata`, `lightmaps`,
`volume` and `lighting-verify` (`lighting` runs just those four). Each stage keeps finished products and skips them, so
after an interruption you rerun the same command. Interrupted export folders are renamed `<job>.incomplete-<n>` and
the job runs again. The exporter refuses while any process name contains `VALORANT`. If the game itself is running,
the stage stops so you can resume later. If only the Studio app (`VALORANT-MVM-*.exe`) is running under another
stream's checks, the stage waits for it to exit and retries.

| Stage | What it does | Product |
|---|---|---|
| `census` | `MapCensus.exe` reads the persistent level and every `LevelStreaming` reference (class, flags, transform). It records every StaticMesh / ISM / HISM component (see below), every referenced mesh (`LightMapCoordinateIndex`, UV count, slots, LOD0 sections with material index and triangles) and the package-store closure | `census/census.json` |
| `plan` | Classifies levels and components (rules below), builds variants (mesh plus effective per-slot materials) and writes AgentAssetExport jobs. Job names carry a content hash (`map-rook-mesh-003-d1bbfc48`), so a recomposed batch never reuses a finished folder | `plan/levels.json`, `placements.json`, `variants.json`, `summary.json`, `jobs/*.json` |
| `export` | Runs each job with `agent-vfx-pass-20261019\AgentAssetExport\bin-plus` under run-locked. Meshes are exported as geometry only, and each material once (its parameter JSON, parent chain and textures). A job is skipped when every item is already exported | `export/<job>/` |
| `assemble` | Writes the world GLB in the Pearl app scene's format, the lightmap-UV sidecar and the evidence. Builds the sky dome as a separate GLB | `scene/<code>-world.glb`, `.lightmap-uv.bin/.json`, `.evidence.json`, `scene/<code>-sky.glb`, `scene-manifest.json` |
| `verify` | Re-reads the GLB on its own and checks it against the census, the plan and the app importer's limits. It then runs SceneCheck on the world and sky GLBs. `--probe-census` cross-checks an earlier, independent census | `scene/verification.json`, `scene/scenecheck-*.json` |
| `builtdata` | `MapBuiltData.exe` dumps every census level's `<level>_BuiltData` package: the `MapBuildDataRegistry` as JSON, the raw serialized mips of every BuiltData texture (nothing decoded), and the level's light components | `builtdata/builtdata.json`, `registry/`, `textures/`, `lights/` |
| `lightmaps` | Joins each scene node to its LOD0 `MapBuildDataId` → `MeshBuildData`, packs the used DXT5 lightmaps block for block into one atlas and writes the app's `SourceLightmaps` format (see "Lighting") | `lighting/source-lightmaps/`, `lighting/lightmap-evidence.json` |
| `volume` | Concatenates the precomputed light volume's HQ SH3 samples of every level the scene includes, in the app's `source-volume` format | `lighting/source-volume/` |
| `lighting-verify` | Re-reads both products against the app loader's rules, the dumped sources (every atlas tile at every level byte for byte) and the scene; writes a raw-block preview PNG | `lighting/verification.json`, `lighting/atlas-level4-dxt5-rgb.png` |
| `lighting-compare` | Validation map only: regenerates the app's existing lightmaps and volume from the new dump and compares them byte for byte | `lighting-compare/lighting-compare.json` |
| `engine-shapes` | Once, on Pearl: copies the engine BasicShapes meshes out of the app's Pearl scene, checked against the census (below) | `map-pitt-pass/engine-shapes/` |
| `clean-cache` | Deletes the resized-image cache once a GLB exists (the images are embedded) | |

For each component, the census records the owner actor and its class, and scalar flags such as `bHidden`,
`bHiddenInGame` and `DetailMode`. It also records the mesh and how it was bound (`MeshBinding`: through the package
store or the resolved path), the override materials, the absolute UE transform with four basis points, per-instance
matrices and LOD `MapBuildDataId`s.

## Results

### Corrode (`map-rook-pass`, first run, 2026-10-20)

- **Census.** 54 levels, 7,217 mesh components, 9,621 placements and 1,224 meshes. For its art and ground levels
  (excluding VFX), the census equals the earlier independent map-probe census exactly: 26 levels, 4,665 components,
  7,037 placements, 1,141 meshes and 1,414 variants. The probe's definition counts only package-store mesh bindings to
  a real UStaticMesh. Eight `Art_Crystals` components bind a material, `MI_RockSalt_02`, instead of a mesh.
- **Plan.** 28 levels are included and 26 are excluded (see `plan/summary.json`; no level is unclassified). 7,067 art
  placements are included, 14 of them on engine BasicShapes. 1,138 meshes and 406 materials are exported in 20 jobs.
  The export is 313 MB, and every item passed.
- **World scene** (`scene/rook-world.glb`, SHA-256 `a84bef58e834b4caf206e45bfe352263ff5239b43168cef5725ebc0def78c690`):
  - 82.3 MB, with 7,065 nodes and 8,294 leaves;
  - 4,235,017 placed triangles (4,235,001 survive the app's degenerate-face test);
  - 405 materials and 244 embedded images at 384 px, which decode to 42.3 M pixels;
  - 12 placements use engine-shape geometry: puddles, flat-black void planes, glass and a dark cube.
- **Skipped placements.** Two of the 7,067 are skipped: leak "mesh decal" cubes whose material is additive, which is an
  effect.
- **Sky** (`scene/rook-sky.glb`, `220bf36d…`): 1 node, 2,112 triangles, with the unlit `Skybox_0_M0_MI_2`.
- **Verify** passes 24 of 25 checks (`scene/verification.json`).
  - Node matrices equal the census transforms to 3e-11 cm on 1 m basis points. The census transforms themselves match
    the census's own recorded basis points to within 0.0124 cm (float32 precision at 6 km).
  - SceneCheck (SharpGLTF Strict plus the GltfScene rules) reports no refusal for the world or the sky, and counts
    exactly 8,294 world leaves.
  - 2,210 of the 2,217 primitives carry lightmap UVs. The other 7 are the engine-shape primitives.
  - The one failure: the scene exceeds the app's 3.2 M triangle cap (see "App side").

### Pearl validation (`map-pitt-pass`), with no full re-export

`census`, `plan`, `compare` and `sample` were run against the app's pinned Pearl scene (`B Site Replay Slice.glb`,
`222fe971…`).

- **Matching.** Every one of the 7,888 reference nodes that carry `mvmSource*` extras is found in the regenerated
  census. The plan includes 7,887 of them. It excludes one, which has the recorded `bHiddenInGame` flag.
- **Transforms and meshes.** Transforms differ by at most 7.3e-12 cm. Per-section triangle counts are equal for all
  7,888. Per-section material names are equal for 7,882; the other 6 differ only by package-versus-object name (case or a
  numeric suffix).
- **Leaf listing.** From the census, the plan predicts **9,271 leaves** for those placements. That is exactly the
  app's Pearl leaf pin (`WorldModels==9271`). SceneCheck counts 9,271 on the app scene too.
- **Sample.** 30 placements, of mixed kinds (overrides, multi-section, instanced, mirrored), were exported again and
  assembled into `scene/pitt-sample.glb`. World positions, UV0 and material names are equal to the app scene: maximum
  difference 0.0 cm and 0.0 UV.
- **What the plan adds.** The plan includes 291 Pearl placements that the app scene lacks:
  - 259 visible `Lighting`-level fixtures (sconces, tubes, lamps and a few props);
  - 32 blueprint-actor trees and bushes (bougainvillea, jacaranda, arborvitae, conifer, bush C). These are not
    duplicates: the nearest node with the same mesh is at least 1.5 m away.

### Install update during the run

The client updated on 2026-10-20 at 03:14 UTC: the TOC hashes of pakchunk0, 1 and 10 changed from `80f74f62…`,
`8a140ef7…` and `0061e6e3…` (the install the Corrode replay and all Pearl stages used) to `2b1dd959…`, `3d4710ad…`
and `df14608c…`. Mesh batches 008–014 were exported after the update; every other batch was exported before it. The
evidence that this mix is consistent:

- A second census after the update is equal to the first. Only timing, the archive identity and the new `MeshBinding`
  field differ (`census-r2/`).
- 28 items from the earlier batches were exported again after the update (`crosspatch/crosspatch-check-r1.json`). All
  96 output files are byte-identical.

## App side (handoff)

- **Map pack.** The Studio reads the scene as a map pack (`map-manifest.json`, `mvm-map-pack-1`). Wrap it with the app
  stream's `tools/replaykit/make_map_pack.py <new-pack-dir> --scene <out>\scene\rook-world.glb --codename Rook --name
  Corrode --leaves 8294`. `packs/maps/Rook` in `map-rook-pass` currently pins the first assembly (`scene-r1`, `2653c17e…`,
  8,282 leaves). It predates the engine-shape library.
- **Triangle cap.** Corrode needs a triangle cap of at least **4,235,017**. GltfScene's cap is 3.2 M in four places
  (`TriangleCount>3_200_000` and the parallel budgets). Pearl is 2.95 M, so a per-scene cap taken from the manifest
  leaves Pearl unchanged. The meshes are single-LOD (1,188 of 1,224), so there is no LOD route to a smaller scene. Only
  dropping content would fit 3.2 M; the four vista levels hold 1.23 M triangles.
- **Leaf pin.** `scene/<code>-world.evidence.json` → `summary.leaves` is the scene's leaf pin. It replaces the
  Pearl-only `9271`. Culling and shadow cells are built at run time from leaf bounds.
- **Positions.** World placements reach 6.4 km (the salt-flat vista cards). The sky dome reaches 8.96 km per vertex.
  Both are inside the importer's ±1e6 cm bound.

## Validating on a map the app already has (Pearl)

```powershell
$ref='C:\Users\USER\Documents\Codex\2026-10-13\task-5\native-vfx-pass-20261019\build\desktop\bin\Release\net10.0-windows\playback-data\B Site Replay Slice.glb'
& $py -B .\mapkit.py census        --map /Game/Maps/Pitt/Pitt --out ...\map-pitt-pass
& $py -B .\mapkit.py plan          --map /Game/Maps/Pitt/Pitt --out ...\map-pitt-pass
& $py -B .\mapkit.py sample        --out ...\map-pitt-pass --reference $ref   # re-exports ~32 varied placements only
& $py -B .\mapkit.py compare       --out ...\map-pitt-pass --reference $ref
& $py -B .\mapkit.py engine-shapes --out ...\map-pitt-pass --reference $ref   # engine BasicShapes library for every map
$app='C:\Users\USER\Documents\Codex\2026-10-13\task-5\native-vfx-pass-20261019\build\desktop\bin\Release\net10.0-windows'
$old='C:\Users\USER\Documents\Codex\2026-10-13\task-5\lightmap-pass-20261017'
& $py -B .\mapkit.py volume        --out ...\map-pitt-pass                     # the generalized volume rule, for the comparison
& $py -B .\mapkit.py lighting-compare --out ...\map-pitt-pass --reference $ref --reference-lightmaps "$app\source-lightmaps" `
      --reference-volume "$app\source-volume" --reference-builtdata "$old\builtdata-metadata" "$old\builtdata-metadata-2" "$old\lightmap-mips-all"
```

`compare` matches every reference node that carries `mvmSource*` extras to the census by (map, owner, component,
instance). It compares transforms, LOD0 section triangle counts and per-section material names, and predicts the leaf
listing. It lists coverage differences by class. `sample` assembles a mini scene from fresh exports. `compare` then
checks that mini scene against the reference, triangle by triangle, on world positions, UV0 and material names.

## Scene format (what the app consumes)

The world GLB follows the world part of the Pearl app scene:

- one self-contained GLB 2.0 with a flat list of root nodes, one per placement;
- each node has a column-major `matrix` (UE cm Z-up converted to glTF m Y-up by the (x, z, y) swap and /100) and
  extras `mvmSourceMap / mvmSourceOwner / mvmSourceComponent / mvmInstanceIndex / mvmVariantId`. These are the keys
  the Pearl lightmap join (`lightmap-pass-20261017/build_lightmap_data.py`) used;
- each primitive is one LOD0 section, with `POSITION`, unit `NORMAL`, `TEXCOORD_0` and uint32 indices. There are no
  vertex colours, skins, morphs, animation or texture transforms;
- materials are base-colour PBR: an embedded PNG, `doubleSided`, and one repeat/linear sampler;
- `asset.extras.mvmScopeNote` is at most 512 characters, as `GltfScene.ReadScopeNote` requires. The file has no
  replay bolt or camera-relative nodes; those are replay-specific and belong to the app.

The app builds one leaf for each node × primitive that has at least one non-degenerate triangle.

**Lightmap sidecar.** `<code>-world.lightmap-uv.bin/.json` holds the UVs of each mesh's `LightMapCoordinateIndex`
channel. They are in source vertex order, keyed by glTF (mesh, primitive), in the `SourceLightmaps` `Uv` + `Meshes`
layout. `evidence.placements[*]` carries each node's `MapBuildDataId`s for the BuiltData join. Atlas, Nodes and
Coefficients come from the lighting stage. Engine-shape primitives have no lightmap UVs, because the reference scene
holds no `TEXCOORD_1`.

**Material policy (approximation; recorded per material in the evidence).**

- Base colour: `PM_Diffuse`, then `Diffuse`, `Albedo` or `BaseColor`, times `DiffuseColor`. An untextured material
  uses its colour parameter, or labelled neutral grey. Five Corrode meshes have one section authored with the engine
  `WorldGridMaterial`; those sections are labelled neutral grey.
- The native blend mode comes from the exported parent chain:
  - `Masked` becomes `MASK` at the recovered clip value, but only when the texture has alpha below 255;
  - `Translucent*` becomes `BLEND`, using the `Opacity` scalar;
  - `Additive` / `Modulate` and non-surface domains (decals) are skipped;
  - `MSM_Unlit` becomes `KHR_materials_unlit`.
- Diffuse is capped at `--texture-cap` (default 384 px), lowered automatically to fit the app's 64 M decoded-pixel
  budget. The budget is charged per material, as GltfScene does. Resizing uses Windows' own WIC codecs
  (`resize_png.ps1`).
- Native shaders, MRA/normal/emissive maps, lightmaps, sky lighting and fog are not applied here.

**Engine-shape library.** AgentAssetExport accepts `ShooterGame/Content` only, so `/Engine/BasicShapes` placements
have no export. The app's Pearl scene holds `Plane` and `Cube`, exported by an earlier approved pass from the same
engine packages. `engine-shapes` copies each into a one-mesh GLB. It accepts a shape only when it equals the census:
vertex count, triangle count, one section, and bounds after the swap. Every reference node of that shape must carry
identical geometry. `assemble` uses a shape only when the target map's census lists the same vertex and triangle
counts. The default library is `map-pitt-pass\engine-shapes\engine-shapes.json`; set `MVM_ENGINE_SHAPES` or pass
`--engine-shapes` to use another. Other engine meshes (`Cone`, `Cylinder`, `Sphere`) are not in the library; their
placements are skipped and reported.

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
2. mesh not resolved to a UStaticMesh with sections (blueprint template meshes, or a material bound as the mesh);
3. owner actor `bHidden`, `bHiddenInGame` or `bVisible=false` (recorded flags);
4. sky dome/box (kept for the sky GLB);
5. `SM_Glow_*` / light-shaft cards;
6. blocker by name, or a basic shape or `bCastHiddenShadow` mesh in the lighting level (inferred);
7. gameplay/volume actor classes;
8. ISM with zero instances;
9. engine packages outside `/Engine/BasicShapes`.

`DetailMode` (Medium/High) components are included, which matches the game at its highest detail setting. Materials
used only on engine-shape placements are exported by their own `mat-engine` job. This way, adding the library never
renames the main batches.

## Adding the next map

1. `run --map /Game/Maps/<Code>/<Code>` into `task-5\map-<code>-pass`.
2. Open `plan/summary.json` and check `excluded_levels`. An `unclassified` level needs a rule in `LEVEL_RULES`.
   Move `plan/` aside and rerun `plan`; finished exports stay valid, and unchanged batches keep their names.
3. Check `scene/verification.json`. If the triangle check fails, `app_triangle_cap_needed` is the per-scene cap the app
   must allow.
4. Wrap the scene as a map pack (App side). Lighting, materials and sky are separate stages.

## Limits

- This is static LOD0 geometry with base-colour approximations. It has no native shaders, lightmaps, sky lighting,
  fog, VFX, decals, dynamic or streamed (non-always-loaded) levels, or non-mesh actors.
- It is not native pixel parity, and not proof of what is visible at any replay time.
- Level classes are rule-based on names and recorded flags. Blocker detection is inferred from names.

## Files

- `mapkit.py`: entry point.
- `mk_common.py`: paths, which `MVM_*` environment variables can override, and run-locked.
- `mk_plan.py`, `mk_export.py`, `mk_assemble.py`, `mk_verify.py`, `mk_engine.py`, `mk_glb.py`: the stages, plus a
  stdlib GLB reader/writer and the UE↔glTF transforms.
- `resize_png.ps1`: WIC downscale.
- `MapCensus/`: C# census tool. It copies AgentAssetExport's provider and safety code: it refuses while VALORANT runs,
  mounts only unencrypted TOCs, uses no keys or network, and checks TOC hashes before and after. It builds offline
  against `approved-fmodel\bundle`.
- `SceneCheck/`: C# check. It loads a GLB with SharpGLTF 1.0.6 (Strict) and applies GltfScene's acceptance rules and
  leaf rule without WPF.
