# mapkit: map geometry, baked lighting, environment and material bindings for any VALORANT map

mapkit builds, for a map, every map-side input the Studio reads: the static world scene, its baked lightmaps and light
volume, the environment (sun, sky light and its cubemap, height fog, path-tracer lamps) and every material binding (MRA,
normal, alpha, hi-res/colour/alpha base colour, emissive). It also inventories what the renderer cannot draw yet (an
authored sky dome, VFX vista meshes). It is map-agnostic: the only input is the map's package path. Corrode
(`/Game/Maps/Rook/Rook`) was the first run. Pearl (`/Game/Maps/Pitt/Pitt`) is the validation case, because the app
already ships a hand-built Pearl scene and its `source-*` data.

Everything is offline and read-only. Four tools read the installed archives (the approved AgentAssetExport and
mapkit's own MapCensus, MapBuiltData and MapEnv, which copy its provider and safety code), all under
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
& .\MapEnv\build.ps1                                      # once: builds MapEnv.exe (offline, approved bundle DLLs)
& .\TexTool\build.ps1                                     # once: builds TexTool.exe (WPF/WIC image checks, no packages)
& $py -B .\mapkit.py run --map /Game/Maps/Rook/Rook --out C:\Users\USER\Documents\Codex\2026-10-13\task-5\map-rook-pass --display-name Corrode
```

`run` chains `census`, `plan`, `export`, `assemble`, `verify`, then the lighting stages `builtdata`, `lightmaps`,
`volume` and `lighting-verify` (`lighting` runs just those four), the environment stages `envdump`, `environment`,
`env-verify` and `backdrop` (`env` runs those four) and the material stages `materials` and `materials-verify` (`look`
runs those two). Each stage keeps finished products and skips them, so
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
| `envdump` | `MapEnv.exe` dumps every census level's environment exports (light, sky light, fog, atmosphere, post-process, reflection-capture components) as cooked JSON with absolute light transforms, plus the raw mips of every SkyLight cubemap | `envdump/env.json`, `components/`, `cubemaps/` |
| `environment` | Applies the environment rules below and writes the app's formats | `env/source-lighting/`, `source-fog/`, `source-ibl/`, `source-lights/`, `env/environment-evidence.json` |
| `env-verify` | Re-reads every environment product with the app loaders' rules (`SourceLighting`, `SourceFog`, `SourceIbl`, the tracer's lamp grid) | `env/verification.json`, `env/map-pack-layers.json` |
| `env-compare` | Validation map only: the same products against the app's built-in Pitt files | `env-compare/env-compare.json` |
| `backdrop` | Inventories the sky dome and VFX vista meshes the renderer cannot draw yet: one small export (materials + LOD0 geometry) and the renderer change each needs | `backdrop/backdrop-evidence.json`, `backdrop/export/` |
| `materials` | Binds every scene material to its exported MI and writes the material layers (rules below); TexTool decodes images with the app's WPF/WIC decoder | `materials/source-mra/`, `source-normals/`, `source-alpha/`, `source-textures/`, `source-colour/`, `source-alpha-textures/`, `source-emissive/`, `materials/materials-evidence.json` |
| `materials-verify` | Re-reads every material layer with the app loaders' rules (`SourceMraBindings`, `SourceNormalBindings`, `SourceAlphaBindings`, `SourceTextureBindings`, `GpuPathTracer.LoadEmissive`) | `materials/verification.json`, `materials/map-pack-layers.json` |
| `materials-compare` | Validation map only: `materials` on the app's Pearl scene, compared layer by layer with the app's `source-*` manifests (`--tag` names a new run) | `materials-compare*/materials-compare.json` |
| `mra-pairing` | Read-only audit of an `mra` layer's blend-layer pairing (see "MRA pairing for blend MIs"). `--reference-app` adds the app's built-in layer; `--pack` cross-checks a map pack's `derived_layers.mra`. Changes no layer | `<tag>/mra-pairing.json` |
| `same-products` | Compares a rerun folder (`--tag`) with a published one (`--against`) file by file: SHA-256, hard link or regenerated, JSON equality after the folder rename (see "Reproducibility"). Changes neither folder | `same-products-<tag>-vs-<against>.json` |

`environment`, `env-verify`, `env-compare` and `env` take `--tag` like the material stages: the products go to `<out>/<tag>/`
(and `<tag>-compare/`) instead of `env/`, from the same dump. A rerun therefore never replaces a published folder.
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

### Corrode lighting (`map-rook-pass`, 2026-10-20)

- **Dump** (`builtdata/`, 251 MiB, 10 s): 54 levels, 51 BuiltData registries (no BuiltData for `Mode_FFA`,
  `Mode_BombMode` and `Design_Blockout_Update2026`), 255 textures, 281 light components, 0 errors. Every archive was
  unchanged across the run (install after the 03:14 UTC update).
- **Lights.** All 281 light components are `Static`: 1 directional (`Sun_0`, intensity 8), 2 SkyLights
  (`SkyLight_Original` 5.0 with indirect intensity 2.0; `SkyLight_Original2` 0.1 with indirect 0.0), 197 point, 68 spot
  and 13 rect. No bound MeshBuildData has a valid shadow channel. Direct sun, shadows and bounce are all in the bake.
- **Lightmaps** (`lighting/source-lightmaps/`):
  - 7,053 of 7,065 placements are bound, which is 8,282 of the 8,294 leaves. The other 12 are the engine-shape
    placements, which have no lightmap UVs.
  - Every join found its MeshBuildData in the component's own level registry. 3,317 ISM/HISM instances take their
    per-instance UV bias.
  - The atlas packs 216 DXT5 textures (43 at 128 px, 15 at 256, 25 at 512, 130 at 1024 and 3 at 2048) into **16384×10240**
    with 6 levels: 223,641,600 bytes (213.3 MiB), 93.7 % filled, with no texture demoted.
  - There are 4,692 coefficient rows.
  - The UV file is byte-identical to the geometry stage's sidecar (`31900370…`).
  - SHA-256: bindings `b84c506a…`, atlas `f52d5b9e…`.
- **One GUID collision.** MapBuildDataId `1D1A2116CE77116C4CD998C3B7B09BD1` is in three registries (`Art_BSite`,
  `Art_VistaDef`, `Art_VistaAtk`) with three different lightmaps. UE resolves a component through its own level's
  registry. The stage does the same, and uses another level's entry only when the id is unique.
- **Volume** (`lighting/source-volume/`, `138c5416…`): 19,679 HQ SH3 samples from the 28 levels the scene includes.
  The largest are `Art_VistaAtk` 8,481, the persistent level 5,703, `Ground` 1,232 and `Lighting` 474. Three levels
  with samples are excluded: `AuxiliaryZones` 1,024, `Design_Blockout` 1,494 and `Design_Blockout_Walls` 1,478.
  48 persistent-level samples lie 219–249 m below the scene at x = ±525 m, where `AuxiliaryZones`' own samples are
  (inferred from position). They are kept as stored.
- **`lighting-verify`: 23 of 23** (`lighting/verification.json`):
  - The app-loader rules hold: SHA-256 pins, a 16384 limit, whole DXT5 blocks at every level, and coefficient, UV-range
    and node bounds.
  - Every tile at every level of at least 4 px is the source mip, byte for byte (1,296 tile-levels). Tiles are inside
    the atlas and do not overlap.
  - Every node's tile, scale, bias and coefficient row is recomputed from evidence plus registry and matches.
  - All sun and sky lights are static.
  - A hidden GL 4.6 context on the RTX 5060 (driver 617.42, max texture size 32768) takes the app's upload calls. It
    returns all 6 levels byte-identical (`atlas-gpu-check-f52d5b9e42b8.json`). Pearl's shipped atlas, run as the
    control, also returns identical.
  - 12 nodes (11 `Ground_SaltSkirt_01`, 1 `SaltTools_1_IngotB`) sample up to 0.0092 of a texture outside their
    texture space. Their mesh lightmap UVs are authored outside 0..1 (u from −0.032, or up to 1.168), so UE samples the
    same neighbouring texels.

### Pearl lighting validation (`map-pitt-pass`)

- **Dump** (41 levels, 40 registries, 185 textures, 937 lights, 0 errors), compared with the 2026-10-17 dump that the
  app's data came from:
  - all 19 registries: 3,291 of 3,291 MeshBuildData entries equal;
  - volume and LightBuildData equal in 19 of 19;
  - 1,460 of 1,460 mip files byte-identical.

  Pearl's BuiltData is unchanged by the client update.
- **Lightmaps.** `lighting-compare` re-joins the app's Pearl scene to the census and the new dump, using the app's own
  UV layout. It writes `lightmap-bindings.json`, `lightmap-atlas.bin` and `lightmap-uv.bin` **byte-identical** to the
  app's (`f85e22be…`, `4821f7e7…`, `aff5b5be…`): 7,863 of 7,888 nodes, 137 textures, 16384×8192. Runs r1–r4 are
  identical, the last on the final code. The regenerated copies (718 MiB in total) were deleted after the comparison
  (`lighting-compare/deleted-regenerated-copies.json`).
- **Volume.** Concatenated in the app manifest's level order, the new dump gives the app's `volume-samples.bin` byte
  for byte (`531d35b3…`, 8,772 samples). The generalized level rule gives 8,777: it adds `Pitt_Lighting`'s 5 samples,
  which the app's volume lacks. It excludes `AuxiliaryZones` (1,024 samples near z = −500 m) and the dynamic
  `GreyboxRefrence` (2,683).
- **Lights.** The dumped `Pitt_Lighting` Sun and Sky components parse equal to the app's `source-lighting` JSONs, so
  the dumped light files are the map pack's `sun` layer format.

### Corrode environment (`map-rook-pass/env`, 2026-10-20)

`envdump` read 54 levels (`envdump/env.json`). `env-verify` passes **28 of 28** (`env/verification.json`).

- **Sun** (`source-lighting/Rook_Lighting--Sun_0--LightComponent0.resolved.json`, `2db1bbff…`): `Sun_0` in
  `Rook_Lighting`, Static, intensity 8, indirect 5, rotation (P −53.27, Y −130.98, R −31.18), forward
  (−0.392, 0.452, −0.801), so it points down as `SourceLighting` requires. The cooked component omits `LightColor`
  (equal to its archetype), so the file is the cooked JSON plus the UE4 class default `FColor::White`, listed under
  `MvmResolvedDefaults`.
- **Sky light** (`Rook_Lighting--SkyLight_Original--SkyLightComponent0.json`, `cae23701…`): Corrode has two Static
  SkyLights with the same cubemap and colour (`CCCFFF`): `SkyLight_Original` (5.0, indirect 2.0) and
  `SkyLight_Original2` (0.1, indirect 0.0). The rule picks the dominant one by Intensity × (1 + Indirect): 15.0
  against 0.1, which is 98 % of the summed intensity. The other is recorded as bake-only. See "Environment rules".
- **IBL** (`source-ibl/NeutralSkyColorSmall_CubeMap-…-mip0.bin`, `fde8e801…`): the chosen sky light's
  `SLS_SpecifiedCubemap`, `/Game/Environment/Duality/Textures/NeutralSkyColorSmall_CubeMap`. It is 32² per face (Pearl's
  is 64²), PF_FloatRGBA, with 6 mips. It is near-uniform: face means 0.9961–0.9969, a spread of 0.08 %, so its SH9 is
  almost pure L0 (mean irradiance luminance 3.131). Corrode's sky light is therefore a neutral, direction-free ambient;
  the tint comes from `LightColor` × intensity. The face-order check is moot at that spread and passes as "uniform".
- **Fog** (`source-fog/Rook_Lighting--ExponentialHeightFog--HeightFogComponent0.json`, `2733ef7c…`): density 0.008,
  falloff 0.15, max opacity 0.55, start distance 8,000 cm. Every property `SourceFog` reads is present.
- **Post-process** (`source-fog/Rook_Lighting--PersistentLevel--PostProcessVolume_1.json`): the only unbound volume,
  priority 1. It overrides 17 settings (auto-exposure min = max = 1, bloom, AO, SSR and the indirect lighting scale
  curve). It is written for reference; the app has no post-process layer.
- **Lamps** (`source-lights/rook-lights.bin`, `b60381dc…`): 278 local light components in the included levels (all
  Static). 37 have `bAffectsWorld` false (29 point, 6 spot, 2 rect): they are disabled in game and not baked, so they
  are left out. That leaves **241 lamps**: 168 point, 62 spot, 11 rect. No lamp was skipped for intensity or transform.
  The tracer's 400 cm lamp grid is 67 × 204 × 124 cells (1.69 M, under its 8 M limit).

### Pearl environment validation (`map-pitt-pass/env-compare`)

The same stages on Pearl, against the app's built-in files (`env-compare/env-compare.json`; `env-verify` 27 of 27):

- **Byte-identical:** sun (`Pitt_Lighting-Sun-LightComponent0.json`, `5dfebfa3…`), sky light (`b43a9880…`), height fog
  (`14d7cfa6…`), the IBL mip 0 (`2086b48b…`) and its probe JSON (`2879e24f…`). Pearl has one sky light, so the rule
  picks it as the only candidate.
- **Lamps:** 903 components; 6 are skipped (intensity ≤ 0 or no transform, as `build_lights_data.py` did) and none is
  disabled, so there are 897 lamps (350 point, 122 spot, 425 rect). That is the same multiset as the app's
  `pitt-lights.bin`. Written in the reference pass's level order (`pathtrace-pass-20261017/umaps-lights.json`), it is
  byte-identical (`c26f52dc…`). The default order (census level order) differs only in order.
- **Post-process:** one difference. The new dump resolves `IndirectLightingScaleCurve` to
  `/Game/Lighting/Misc/IndirectLightScaleCurve`, where the app's older file has `null`. It is reference only.

### Corrode materials (`map-rook-pass/materials`, 2026-10-20)

On the world scene `a84bef58…` (405 materials, 244 images). 404 of 405 material names resolve to their exported MI; the
one that does not is the engine `WorldGridMaterial`, which the exporter cannot read (labelled neutral grey in the
scene). `materials-verify` passes **32 of 32**. The layers hold 728 files, 59.5 MB (hard links into `export/`, no extra
disk).

| Layer | Bindings | Manifest SHA-256 | Notes |
|---|---|---|---|
| `mra` | 315 | `62dde8e2…` | Of the other 89 resolved names, 64 have no MRA texture, 15 more are not opaque and 10 lack `HasTopSpecularMasks` |
| `normals` | 9 | `9733c5f7…` | NMINT A = 1 set on the MI. **162 more** meet the rule with NMINT A = 1 inherited (see "The NMINT rule") |
| `alpha` | 0 | | Not needed: the GLB already carries the roles. 14 MASK (MI Masked, `alphaCutoff` = `OpacityMaskClipValue`) and 24 BLEND (MI Translucent); no OPAQUE entry has a Masked/Translucent MI (verified) |
| `textures` | 158 | `60a32487…` | 194 meet the rule; 36 of them land in `colour` or `alpha_textures` (the app's precedence) |
| `colour` | 96 | `b1dd573a…` | Opaque, source alpha is data (< 255), provenance from the assembler's resize record |
| `alpha_textures` | 38 | `a18e0ceb…` | Masked/Translucent with the GLB carrying the same role |
| `emissive` | 30 | `46b86d38…` | 17 mode 1 (alpha-as-emissive mask), 13 mode 2 (unlit), 0 mode 3 |

Coverage: every material whose source PNG is larger than its embedded image binds in one of the three base-colour
layers. 89 fail the textures rule's 4/255 match. All 89 are covered by `colour` (64) or `alpha_textures` (25): WIC's
decode-time downscale premultiplies by alpha, and the alpha-weighted difference is ≤ 4/255 for every one of them. The
103 images embedded at source size are pixel-identical to their source (RGB and alpha, max difference 0), so they need
no correction.

### Pearl materials validation (`map-pitt-pass/materials-compare-r2`)

`materials-compare` runs `materials` on the app's own Pearl scene (`222fe971…`, 796 materials, 583 names; 576 names
resolve) and compares each layer with the app's manifests. "Equal" means the material, MI file hash and texture
file/hash are equal. `materials-verify` passes 35 of 35.

| Layer | App | mapkit | Equal | App only (why) | mapkit only (why) |
|---|---|---|---|---|---|
| `mra` | 353 | 368 | **351** | 2: `Compact_S0_MI`, `FP_AggroBot_S0_MI`, not world-scene materials | 17: the old audit found no or conflicting MI exports then |
| `normals` | 7 | 17 | **7** | 0 | 10: the Pearl pass hand-picked 7 of the eligible materials |
| `alpha` | 86 | 84 | **83** | 3: two of the four hand-added bindings (embedded image has no alpha below 255) and one logo whose glTF material is not OPAQUE | 1: `PlantPotted_0_M0_A_MI_Wind`, no MI export then |
| `textures` | 284 | 298 | **284** | 0 | 14: no or conflicting MI export then |
| `colour` (RGB-affected) | 124 | 124 | **120** | 4: 3 same-size sources, 1 unverified provenance | 4: 3 had no MI export then; `Water_M3_MI` is in the app's set with no RGB pixel affected |
| `alpha_textures` | 88 | 87 | **85** | the same 3 hand additions | 2 |
| `emissive` | 56 | 56 | **56** | 0 | 0 |

Emissive: all 56 modes, source textures and multipliers are equal, and all 46 mode-1 masks are pixel-identical.

Pearl's `colour` manifest has 455 bindings. 124 record RGB pixels changed by the old exporter's premultiplied resize
(121 larger sources, 3 same-size); the other 331 changed no pixel (128 same-size, 203 larger). mapkit binds `colour`
only where it corrects something: an opaque material whose source alpha is data and whose image was reduced. Without
the data-alpha condition, the rule gives 323 of the 455 exactly; 129 of the other 132 are same-size images, which a
mapkit scene embeds as exact copies. The first comparison (`materials-compare`, without the
alpha-weighted provenance) matched 79 of 124 colour and 45 of 88 alpha-texture bindings. TexTool's alpha-weighted
difference, which models a premultiply/filter/unpremultiply resize, recovers 41 and 40 of those.

### Corrode backdrop (`map-rook-pass/backdrop`): Corrode-only elements

None of these elements is in Pearl (`backdrop/backdrop-evidence.json`; one export job, 29 of 29 items: 11 meshes and 18
materials not already exported, 1.3 MB). Every one of the 19 materials is `MSM_Unlit`. When this inventory was written the
app drew none of them. Since then the app stream's integration pass draws the sky dome (below); the storm and the fog card
are still not drawn.

- **Authored sky dome** (`shared_SkyDomeB_0` in `Rook_Lighting`, scale 200, centred at z = 770 m; 2,112 triangles;
  `scene/rook-sky.glb`, `220bf36d…`). Material `Skybox_0_M0_MI_2`: opaque, unlit, one texture
  (`Skybox_0_M0_Rook_DF`) × `DiffuseColor` (0.91, 0.86, 1.0) × `Brightness` 0.8, base `BaseEnvEmissiveUnlit_MAT`, no
  shadow. Its vertices reach 8.96 km from the origin. **Renderer change:** a background pass before the world with its
  own depth range (or a camera-relative / reversed-Z projection). The world pass's far plane is 500 m (`uFar` 50,000 cm,
  near 1 cm), so the dome would be clipped as a world mesh. The shading itself (unlit textured colour) is within what
  the app's unlit path already does. **Done by the app stream** (integration commit `e186aa5`): `make_map_pack --sky-dome`
  adds a `sky_dome` layer (this `rook-sky.glb` plus the exported `Skybox_0_M0_Rook_DF.png`, `ee14d2ab…`, 2048×1024). The
  raster draws it behind the world and the tracer uses it as the camera-miss background; it lights nothing. Its colour,
  sRGB-decoded texture × `DiffuseColor` × `Brightness`, is inferred from the parameter names (the base graph is not
  translated).
- **Supercell storm** (`Rook_Art_VFX`, 19 placements of 10 `SM_Supercell_*` meshes, 11,849 triangles, around UE
  (−1.2 km, +0.6 km), reaching up to 2.9 km from the origin). 17 materials: 3 opaque unlit cloud bodies/saucers and 14
  translucent unlit layers. The translucent ones use VALORANT's `BLEND_TranslucentGreyTransmittance`, ordered by
  `TranslucencySortPriority` −200 to 0. 11 of the 17 bind no texture on the MI, so their look comes from the base
  graphs (`M_Rook_SuperCell_CloudBody`, `…_Saucer`, `…SmokeTopClouds`, `…SmokeClouds_Fresnel`, `…DetailRing`). The
  parameter names include `Rook Storm Global Time Scale`, cloud UV speeds/twists, `Lightning Flicker Period`, `Depth
  Fade Distance`, `Fresnel Exponent` and flow-map distortion (inferred features). **Renderer change:** the same
  background depth range; sorted translucency with that blend mode and the sort priorities (the app blends only glTF
  BLEND world materials, sorted by distance); and a translation of those material graphs (time-animated UVs, lightning,
  depth fade, fresnel). A base-colour GLB cannot represent them. The meshes and MI JSON are exported
  (`backdrop/export/map-rook-backdrop-000-a73ef000/`) for that later step.
- **Fog card** `SM_Rook_FogCard_Curved3` (`SM_AbbeyFogCard_00`, 1 placement, within 480 m of the origin): one translucent unlit
  fog-card material with UV speeds and fresnel. It needs the same translucency and graph translation, but not the
  background depth range.

Not backdrop, and also not drawn: Corrode's other `Rook_Art_VFX` meshes (steam, cauldron overlays and glows, wind
streaks, salt drifts, sprite stacks; 504 placements) and its particle systems are gameplay-space effects, a VFX-pass
topic.

### Reproducibility on the final code (2026-10-20)

The published environment and material products were written while the code was still changing (env at 04:47, materials
at 07:41; the last code changes came after). So each stage was rerun on the final code into a new `--tag` folder, from the
same dumps and exports, and compared with `same-products`. "Regenerated" files are newly written; "linked" files are hard
links into `export/`, the same selection of source files.

| Map | Rerun vs published | Files | Regenerated, identical | Linked, identical | Equal after folder rename | Different |
|---|---|---|---|---|---|---|
| Corrode | `env-r2` vs `env` | 11 | 10 | 0 | 1 (`map-pack-layers.json` paths) | 0 |
| Corrode | `materials-r2` vs `materials` | 733 | 26 | 705 | 1 (`map-pack-layers.json`) | 1 (`mra-pairing.json`, see below) |
| Pearl | `env-r2` vs `env` | 11 | 10 | 0 | 1 | 0 |
| Pearl | `env-r2-compare` vs `env-compare` | 1 | 0 | 0 | 1 | 0 |
| Pearl | `materials-compare-r3` vs `materials-compare-r2` | 1,099 | 57 | 1,040 | 2 | 0 |

- The regenerated files include every manifest, the sun/sky/fog JSON, the IBL mip and probe JSON, both lamp files, every
  emissive mask (TexTool decoded them again in a new work folder), the evidence, the NMINT candidates and both
  verifications. Reruns pass `env-verify` 28/28 (Corrode) and 27/27 (Pearl), and `materials-verify` 32/32 and 35/35.
  The Pearl env-compare again finds sun, sky, fog, IBL mip and probe byte-identical to the app's files, and the lamps
  byte-identical in the reference level order.
- The one difference is an input, not a product. Corrode's published `mra-pairing.json` cross-checked the pack manifest
  `a3e156bb…`. The integration pass has since re-wrapped the pack with the `sky_dome` layer (`ed91bbed…`; the older
  manifest is kept in `superseded/packs-maps-Rook-int1`). The result is unchanged: the same 5 changes, equal.
- New disk: 8.2 MB, mostly regenerated JSON and masks, because the layer files are hard links. The `*-r2`/`-r3` folders
  are reproducibility evidence, not pack inputs. The packs use `env/` and `materials/`.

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
  Corrode --leaves 8294`. The integration pass has re-wrapped `packs/maps/Rook` in `map-rook-pass` on the current scene
  (`a84bef58…`, 8,294 leaves, triangle cap 4.3 M) with the lighting, environment and material layers and the `sky_dome`
  layer. The first pack, on `scene-r1` (`2653c17e…`, 8,282 leaves), was moved to `superseded/`.
- **What the pack loads (checked 2026-10-20, read-only).** 12 of its 13 file layers equal the mapkit specs in
  `lighting/`, `env/` and `materials/map-pack-layers.json` (file and SHA-256): lightmaps, volume, sun {sun, sky}, fog,
  ibl, lamps, normals, textures, colour, alpha_textures and emissive. The 13th, `mra`, is the wrapper's derived
  `source-mra-bindings.paired.json` (`dda93cbf…`), made from the mapkit layer `62dde8e2…`. Of the pack's 738 environment and
  material files, 736 are hard links of the mapkit products. The other 2 are the wrapper's: the paired manifest and
  `Ground_M0_StoneBricks_Wet_MRA.png`, which one of the 5 re-pairings brings in. `sky_dome` is the geometry stage's
  `rook-sky.glb` (`220bf36d…`) plus the exported sky texture.
- **Triangle cap.** Corrode needs a triangle cap of at least **4,235,017**. GltfScene's cap is 3.2 M in four places
  (`TriangleCount>3_200_000` and the parallel budgets). Pearl is 2.95 M, so a per-scene cap taken from the manifest
  leaves Pearl unchanged. The meshes are single-LOD (1,188 of 1,224), so there is no LOD route to a smaller scene. Only
  dropping content would fit 3.2 M; the four vista levels hold 1.23 M triangles.
- **Leaf pin.** `scene/<code>-world.evidence.json` → `summary.leaves` is the scene's leaf pin. It replaces the
  Pearl-only `9271`. Culling and shadow cells are built at run time from leaf bounds.
- **Lighting layers.** `lighting/map-pack-layers.json` gives the pack layer specs: `lightmaps` →
  `lightmaps/lightmap-bindings.json` (`b84c506a…`) and `volume` → `volume/volume-samples.bin` (`138c5416…`). It also gives
  the folders to hard-link into the pack. The bindings carry the current scene's SHA-256 (`a84bef58…`), so the pack
  must be re-wrapped on that scene first: a pack on `scene-r1` refuses them ("belong to another scene").
- **Sun layer.** `GpuWorldRenderer` uploads lightmaps only when the pack also has a `sun` layer: its sky radiance scales
  the lightmap specular. The environment stage writes it (`env/map-pack-layers.json`), with the two-SkyLight rule
  applied (see "Environment rules").
- **Environment layers.** `env/map-pack-layers.json` gives `sun` {sun, sky}, `fog`, `ibl` and `lamps`, plus the
  folders `source-lighting/`, `source-fog/`, `source-ibl/` and `source-lights/` to hard-link into the pack. These
  layers carry no scene pin. The `ibl` spec has `face: 32` and also `count: 32`. The app stream's `SourceIbl.Load` now
  reads `face` first (`layer.Int("face", layer.Count(64))`). `count` stays for an older loader, which read the face size
  only through `count` (fallback 64) and refused Corrode's 32² cubemap as "Sky cubemap size changed." The post-process
  JSON in `source-fog/` is reference only.
- **Material layers.** `materials/map-pack-layers.json` gives `mra`, `normals`, `textures`, `colour`,
  `alpha_textures` and `emissive` (Corrode has no `alpha` layer), each with its count, plus the seven folders. Every
  manifest names `SceneSha256` `a84bef58…`, so the pack must be on that scene. `SourceTextureBindings` reads `colour`
  and `alpha_textures` only when the pack has a `textures` layer, which Corrode has.
- **Inherited NMINT.** The 162 normal candidates in `materials/normal-candidates-inherited-nmint.json` need a loader
  change before they can be a layer (see "The NMINT rule").
- **MRA pairing.** The integration pass re-wrapped `packs/maps/Rook` on the current scene with these lighting,
  environment and material layers. `make_map_pack --pair-blend-mra` re-pairs 5 two-layer blend MIs (`derived_layers.mra`).
  `mra-pairing --pack` finds the same 5 (material, old MRA, new MRA, file hash): equal. A further **17** Corrode blend MIs
  (`mixed-inherited`) leave the PM_Diffuse layer's MRA to the base material, whose default is the neutral
  `EnvBaseMat/MRA_MRA`. The wrapper's rule does not resolve parents, so they keep the other layer's MRA. See "MRA
  pairing for blend MIs".
- **Volume size.** Corrode has 19,679 samples, against Pearl's 8,772. The app's `SampleVolume` scans every sample for
  each lookup. That is still linear and small, but it costs about 2.2× Pearl's per lookup.
- **Positions and draw range.** World placements reach 6.4 km (the salt-flat vista cards). The sky dome reaches 8.96 km
  per vertex. Both are inside the importer's ±1e6 cm bound. The world pass's far plane is 50,000 cm (500 m, near 1 cm),
  so the outer vista cards (and the sky dome and storm, if drawn as world meshes) are clipped. See "Corrode backdrop"
  for the renderer change.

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

## Lighting: lightmaps and light volume (`mk_lighting.py`)

The game bakes every static light (sun, sky, lamps, bounce, shadows) into per-level `MapBuildDataRegistry` packages
(`<level>_BuiltData`). The stages turn that bake into the two formats the Studio already reads for Pearl. They reproduce
`lightmap-pass-20261017/build_lightmap_data.py` and `volume-lighting-pass-20261017/build_volume_data.py`, the Pearl
passes the app ships, now for any map and stdlib-only. Pearl's regeneration is byte-identical to them.

**`builtdata`.** `MapBuiltData.exe` reads `<level>_BuiltData` for every census level. It writes:

- the registry as CUE4Parse/Newtonsoft JSON (the same shape the Pearl pass read: `MeshBuildData`,
  `LevelPrecomputedLightVolumeBuildData`, `LightBuildData`);
- every texture export's serialized mips as raw bytes, with per-mip SHA-256;
- every `*LightComponent` of the level as JSON (mobility, intensity, colour, as cooked).

The tool is resumable: a finished `builtdata.json` is kept, and an interrupted folder is renamed. It refuses while any
VALORANT* process runs and queues on the GPU mutex.

**`lightmaps`.** The steps:

1. **Join.** Each scene node maps to its census component (map, owner, component). Its LOD0 `MapBuildDataId` is looked
   up in the component's own level registry (another level's entry is used only when the id is unique). That gives
   `MeshBuildData.LightMap`: the texture, `CoordinateScale/Bias`, and HQ `ScaleVectors[0..1]` / `AddVectors[0..1]`, the
   16 floats of a coefficient row in first-use order. An ISM/HISM instance takes `PerInstanceLightmapData[i].LightmapUVBias`
   in place of the component bias. The mesh's `LightMapCoordinateIndex` channel comes from the geometry stage's sidecar.
2. **UVs.** Each used range is copied once in mesh order. A range shared by material variants of one source mesh is
   written once. A range whose vertex count differs from the scene primitive is refused, because the app throws on such
   a leaf.
3. **Atlas.** Textures are sorted largest first, then by name. Square power-of-two tiles are buddy-packed into
   2048-px cells of a 16384-wide atlas. The height is the smallest multiple of 2048 that holds the tile area, which is
   exact for this packing (non-power-of-two heights are fine: whole blocks at all 6 levels). Raw DXT5 blocks are copied
   per mip. A tile under 4 px at a level takes its 4×4 mip, as the Pearl pass did.
4. **Budget.** The atlas edge is at most `--atlas-max` (default 16384, the app loader's limit). Over it, the largest
   texture is demoted to its next mip, one step at a time down to 128 px. These are raw blocks of a smaller mip, never
   re-encoded. Node scale and bias are normalized, so they stay valid. Each demotion is recorded in
   `lighting/lightmap-evidence.json → demoted`. Memory: the GPU holds one DXT5 copy with mips (Corrode 213 MiB). The app
   reads the file whole and copies each level, so its peak is about twice that (≈ 427 MiB). A forced 8192 budget on
   Corrode demotes 104 textures into 8192×8192 (85 MiB) and passes every format and tile check (scratch test, not kept).
5. **Refusals.** Only square power-of-two `PF_DXT5` textures with a full mip chain are accepted. Pearl and Corrode meet
   this for every used lightmap. A non-square texture would need its tile rule folded into the node scale and bias first.

**`volume`.** The `HighQualitySamples` of every level the scene includes (plan `include`: persistent, art, lighting),
in census order. Each sample is 31 float32 values: position in UE cm, radius, then SH3 R0..8, G0..8, B0..8 (UE4
`FSHVectorRGB3` incident lighting). Samples of other levels are listed in the manifest, not included. Samples are kept
as stored, including any outside the scene box.

**`lighting-verify`.** The checks:

- the app loader's rules, re-implemented from `SourceLightmaps.Load`;
- every atlas tile against its source mip at every level;
- every node's tile, scale, bias and coefficients against an independent recomputation from the evidence and registry;
- UV overrun allowed only where the mesh's own UVs leave 0..1;
- shadow channels, and sun/sky mobility;
- the volume's size, finiteness, per-level counts, and its outliers' distance from the scene;
- the GPU upload (below).

It writes `atlas-level4-dxt5-rgb.png`, a decode of the raw colour blocks only. That shows tile content, not lighting.
When everything passes, it writes `map-pack-layers.json`.

**`AtlasCheck`** (built with `AtlasCheck/build.ps1` against the OpenTK/GLFW binaries the Studio ships; no new
packages). It makes the app's exact upload calls (`CompressedTexImage2D` 0x83F3 per level) on a hidden GL 4.6 core
window under the GPU mutex. It reads every level back with `glGetCompressedTexImage` and compares it byte for byte. If
it is not built, `lighting-verify` records the check as skipped. Tool paths can be overridden with `MVM_MAP_BUILTDATA`,
`MVM_ATLAS_CHECK` and `MVM_APP_BIN` (the Studio build whose OpenTK/GLFW binaries AtlasCheck loads).

## Environment rules (`mk_env.py`)

The products are the file formats the Studio reads for Pearl (`source-lighting`, `source-fog`, `source-ibl`,
`source-lights`). Every candidate and every decision is in `env/environment-evidence.json`.

- **Candidates.** Only components of levels the plan includes (persistent, art, lighting) count. A component whose
  owner is `bHidden`, or that has `bAffectsWorld` or `bVisible` false, is refused.
- **Sun.** The `DirectionalLightComponent` of an included level. With several, the highest `Intensity` wins; a tie
  refuses.
- **Sky light: the rule for several SkyLights.** Every SkyLight of an included level is a candidate. With several, the
  dominant one wins by `Intensity × (1 + IndirectLightingIntensity)`; a tie refuses. It drives the app's sky tint, sky
  radiance (lightmap specular) and IBL. The others are recorded as bake-only. This is safe when they are Static (true
  for every Corrode and Pearl sky light): a Static sky light's diffuse and bounce are already in the lightmaps, so the
  app needs only one at run time. Inferred: UE4 renders a single SkyLight at run time (the most recently registered),
  and that order cannot be recovered offline. On Corrode the choice also has no visible alternative: both sky lights
  use the same cubemap and colour, and the loser holds 2 % of the summed intensity.
- **IBL.** The chosen sky light's `SLS_SpecifiedCubemap` TextureCube, raw mip 0, PF_FloatRGBA, six faces of `SizeX`²
  (any size 4..512; Corrode 32, Pearl 64). Its SH9 is computed exactly as `SourceIbl.Load` does, for the evidence only.
  A captured-scene sky light (no specified cubemap) refuses the layer: the capture cannot be recovered offline.
- **Fog.** The `ExponentialHeightFogComponent` of an included level; with several, the highest
  `FogDensity × FogMaxOpacity`.
- **Post-process.** The unbound `PostProcessVolume` with the highest priority, written for reference. The app has no
  post-process layer and keeps its own exposure.
- **Lamps.** Every Point/Spot/Rect light component of an included level, in census level order, then export order.
  Each is converted with `pathtrace-pass-20261017/build_lights_data.py`'s formulas (UE4 `ComputeLightBrightness`
  units; 28 float32 per lamp). Skipped: `Intensity ≤ 0` or no transform (as that script did), and disabled lights
  (`bAffectsWorld` false, `bVisible` false or a `bHidden` owner), which the game neither renders nor bakes. Pearl has
  no disabled light, so its file is unchanged by that rule.
- **Missing properties.** A cooked component omits every property equal to its archetype. When an app loader reads a
  property the export lacks, the product is the cooked JSON plus that UE4 class default, listed under
  `MvmResolvedDefaults` with its source (for example, Corrode's `Sun_0` has no `LightColor`). Only the defaults in
  `DEFAULTS` are filled; any other missing property refuses the layer.
- **`env-verify`** re-checks each product against the loader's rule: the hash, a downward sun, a non-black colour, the
  numbers the path tracer reads, mobility, cubemap size and finiteness, the face order (or uniformity), the fog
  ranges, and the lamp record size, finiteness, types, unit vectors and grid size.

**`MapEnv/`** is a C# dump tool, built like MapBuiltData against `approved-fmodel\bundle` with the same safety code. It
writes cooked component JSON, light world transforms (CUE4Parse `GetAbsoluteTransform` over the attach chain) and the raw mips of
every SkyLight cubemap.

## Material rules (`mk_materials.py`)

**Identity.** A scene material binds its exported MI JSON. In a mapkit scene this goes through
`extras.mvmSourceMaterial`; in another scene it goes by file name, and several different exports of one name refuse.
Texture references resolve to the export's PNG. TexTool decodes every image with the app's own WPF/WIC decoder.

| Layer | Rule (reference pass) |
|---|---|
| `mra` | `mra-pass-20261016`: glTF OPAQUE, MI BlendMode 0, `HasTopSpecularMasks`, and the MI binds `MRA` (or `PM_SpecularMasks`) |
| `normals` | `material-normal-expansion-20261016` (the WallPanelA rule): MI `Textures.Normal`, BlendMode 0, glTF OPAQUE, not `IsTranslucent`, `Scalars["NMINT A"] == 1` on the MI, `HasTopNormals`, the `MSM_AresEnvironment` override; plus the loader's 16..2048 px range and a non-flat map. Pearl's pass then hand-picked 7; here every eligible material binds |
| `alpha` | `glass-pass-20261016`: glTF OPAQUE with MI BlendMode 1 (cutout at `OpacityMaskClipValue`) or 2 (sorted blend), and an embedded image with alpha below 255. Empty for mapkit scenes, which encode MASK/BLEND themselves |
| `textures` | `texture-pass-20261017`: the source PNG is larger, and reduced to the GLB size it differs by ≤ 4/255 mean RGB (box mean for integer factors, exact area average otherwise) |
| `colour` | `fidelity-audit-20261018`: opaque (MI and glTF), the GLB image is that exact source texture, provenance is verified, the source is larger, and its alpha is data (< 255) |
| `alpha_textures` | `production-pass-20261018`: MI BlendMode 1/2 with the GLB carrying the same role (or an `alpha` binding), exact texture identity, verified provenance |
| `emissive` | `pathtrace-pass-20261017/build_emissive_data.py`: `MSM_Unlit` → mode 2 (`DiffuseColor`); switch `Use Alpha As Emissive` → mode 1 (mask = the diffuse alpha, resized like Pillow BILINEAR to ≤ 512); `Colors.EmissiveColor` → mode 3 |

- **Provenance.** In a mapkit scene, provenance is the assembler's resize record (embedded image hash ↔ source hash).
  In another scene it is the TexTool match: straight, premultiplied, or alpha-weighted, each ≤ 4/255. The
  alpha-weighted form models a premultiply/filter/unpremultiply resize (Pillow on RGBA, WIC's decode-time scaler). It
  compares colour only where the small image is visible, and also requires the alpha channel to match within 4/255.
- **Precedence.** The three base-colour layers are written disjoint, in the app's order (textures < colour <
  alpha_textures): a material lands in the last layer whose rule it meets. The evidence keeps every rule's full set.
- **`materials-verify`** re-reads each manifest the way the app loader does: hash pins, scene SHA-256, counts, file
  names inside the layer folder, one hash per file name across layers, MI files still meeting the rule, image sizes,
  and emissive modes, multipliers and mask hashes. It also checks the alpha roles the scene carries itself: every glTF
  MASK has MI BlendMode 1 and `alphaCutoff` = `OpacityMaskClipValue`, every BLEND has MI BlendMode 1/2, and every
  OPAQUE entry with a Masked/Translucent MI is in the `alpha` layer or refused with a reason. When everything passes it writes `map-pack-layers.json`.

**The NMINT rule.** The app loader requires `Scalars["NMINT A"] == 1` on the MI itself (Pearl's WallPanelA rule). Most
environment MIs do not set it. `materials` therefore walks each normal-bearing MI's parent chain (MI → parent MIs →
base `Material`, whose default is in `CachedExpressionData`). On Corrode (`materials-evidence.json → nmint`):

| NMINT A | MIs with a Normal texture |
|---|---|
| inherited 1.0 from the `BaseEnv_MAT_V4` default | 202 |
| inherited 1.0 from `BaseEnv_MAT_VertFresnel` | 1 |
| set on the MI to 1 | 11 |
| set on the MI to another value (−1 to 7.46) | 43 |
| inherited 0.309 from a parent MI | 1 |
| base material has no NMINT A parameter | 4 |

So NMINT A = 1 does hold through the parent for 203 MIs. 162 of them meet every other part of the rule. They are
written to `materials/normal-candidates-inherited-nmint.json` with their MI and normal hashes and the hash-pinned chain
of properties files. They are **not** a layer: the current loader would refuse them. To use them, the loader must
accept an MI without `NMINT A` when the manifest carries that chain, ending in a base default of 1. The normal layer
would then grow from 9 to 171. Pearl gives the same picture: 351 inherit 1.0 from `BaseEnv_MAT_V4`, 24 set 1 on the MI,
and 248 inherited candidates.

**MRA pairing for blend MIs** (`mra-pairing`, `<tag>/mra-pairing.json`). The scene embeds a vertex-blend MI's
`PM_Diffuse` as its base colour, and the `mra` rule binds its top-level `MRA`/`PM_SpecularMasks`. The two cooked
top-level textures can come from different layers (`Diffuse A..D`, `MRA A..D`). The app samples the bound MRA with the
base colour's UVs, so the MRA should be the PM_Diffuse layer's. The audit classifies every binding:

| Kind | Meaning | Corrode | Pearl (mapkit / app built-in) |
|---|---|---|---|
| `single-layer` | no layer parameters | 215 | 329 / 316 |
| `paired` | top MRA is the PM_Diffuse layer's | 65 | 21 / 20 |
| `mixed` | top MRA is another layer's; one layer carries PM_Diffuse and sets its MRA on the MI | **5** | 0 / 0 |
| `mixed-inherited` | as `mixed`, but the PM_Diffuse layer's MRA comes from the parent chain | **17** | 11 / 11 |
| `paired-inherited` | the parent chain's MRA equals the top one | 1 | 0 / 0 |
| `ambiguous` | several layers share the PM_Diffuse texture | 11 | 7 / 6 |
| `no-diffuse-layer` | no layer carries PM_Diffuse | 1 | 0 / 0 |

- `mixed` is exactly `make_map_pack --pair-blend-mra`. The 5 Corrode cases equal the Rook pack's `derived_layers.mra`.
- Every `mixed-inherited` MRA is the base material's default `EnvBaseMat/MRA_MRA` (`BaseEnv_Blend_MAT_V4`,
  `BaseEnv_MAT_V4_Overlay`, `BaseEnv_Blend_ZProjection_MAT_V5`), resolved through the MI's hash-pinned parent chain
  (`inherited_texture`, the texture counterpart of the NMINT walk). It is exported. Pairing them would need the wrapper
  (or `mra`) to resolve parents.
- Pearl has no `mixed` binding, so the pairing rule changes nothing there. Its 11 `mixed-inherited` bindings are in the
  app's built-in layer too. They are reported only, because Pearl must stay byte-identical.
- Inferred: the app shows one layer of a vertex-painted blend, so any pairing is an approximation of the blended look.

## Backdrop (`mk_backdrop.py`)

The world scene leaves out, on purpose, what the renderer cannot draw yet. `backdrop` lists it with its native
materials, so that the renderer change it needs is stated from evidence:

- **sky**: every placement the plan classes `sky` (an authored sky dome/box/sphere mesh, by name). The geometry stage
  already builds it as `<code>-sky.glb`.
- **vista**: every static-mesh placement of a `vfx`-class level whose mesh is under a VFX `…/Vista/` folder. These are
  the art team's background effect meshes. Other VFX-level meshes (steam, sparks, cauldron overlays, wind streaks) are
  local effects, not backdrop.

One small AgentAssetExport job (material parameter JSON and textures, LOD0 geometry) runs under run-locked into
`backdrop/export/`. Items already exported by the geometry stage are reused. Requirements come from parameters (blend
mode, shading model, base-material flags, parameter names). Features suggested by parameter names (pan/speed, depth
fade, erosion, distortion) are labelled "inferred from parameter names", because the material graphs are not
translated. Pearl has neither element: no sky-class placement and no VFX vista mesh. Its sky is the SkyLight cubemap
only.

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
4. `lighting` (part of `run`) dumps BuiltData, builds the lightmap atlas and the volume, and verifies them. Read
   `lighting/verification.json`. A refusal names the texture that is not square power-of-two DXT5, or says the atlas
   is over budget even at 128 px.
5. `env` (part of `run`) dumps the environment, applies the rules and verifies. Read `env/verification.json` and
   `env/environment-evidence.json → refused`: a refusal names the layer and why (for example, a tie between two sky
   lights, a captured-scene sky with no cubemap, or a property the export lacks with no listed class default). Then
   read `backdrop/backdrop-evidence.json` for the elements the renderer cannot draw yet.
6. `look` (part of `run`) writes and verifies the material layers. Read `materials/verification.json` and
   `materials-evidence.json → counts` and `nmint`; every material's decisions and refusals are listed there.
7. Wrap the scene as a map pack (App side) and merge the `layers` of `lighting/`, `env/` and `materials/`
   `map-pack-layers.json`, hard-linking each listed folder into the pack.

## Limits

- The scene is static LOD0 geometry with base-colour approximations; the baked lightmaps and light volume are the
  separate lighting products (see "Lighting"). The scene has no native shaders, sky lighting,
  fog, VFX, decals, dynamic or streamed (non-always-loaded) levels, or non-mesh actors.
- It is not native pixel parity, and not proof of what is visible at any replay time.
- Level classes are rule-based on names and recorded flags. Blocker detection is inferred from names.
- Lighting is the recorded bake only. Lightmaps cover static mesh placements that carry lightmap UVs; engine-shape
  placements have none, so they stay unlit by the bake. The UE4 HQ decode and the shading are the app's (an existing,
  documented approximation). The app stream's integration pass rendered Corrode with these layers; there is no
  comparison with native footage. Volume sampling (8 nearest, inverse distance) is the app's inferred rule.
- The volume's level rule (scene-included levels) is a choice. On Pearl it adds 5 `Pitt_Lighting` samples that the
  app's volume lacks. Samples of excluded always-loaded levels (`AuxiliaryZones`) are left out.
- Only square power-of-two DXT5 lightmaps are accepted (true for both maps). Shadow-map textures (stationary lights)
  are not handled; no bound Corrode or Pearl MeshBuildData has one.
- Environment: the layers are the recorded component parameters in the app's formats. With several sky lights, the
  choice of one is a rule (inferred UE4 behaviour: one SkyLight renders at run time). Corrode's cubemap is near-uniform,
  so its IBL adds no directional detail. Post-process, atmosphere and reflection captures are dumped but not used. Lamp
  brightness units follow the Pearl tracer pass's formulas; the lamps are also in the bake. Disabled lamps are
  left out by `bAffectsWorld`/`bVisible`/`bHidden`; no lamp is checked for visibility at any replay time.
- Materials: the layers are parameter and texture bindings for the app's existing shading, not native shaders. The
  MRA channel order is the Pearl pass's inference. Corrode's normal layer is the strict on-MI NMINT rule (9); the 162
  inherited-NMINT candidates are evidence, not a layer. Provenance for a non-mapkit scene is a TexTool match, a
  heuristic with a 4/255 threshold. mapkit checks formats, sources and loader rules, not the look. The app stream's
  integration pass rendered Corrode with these layers (`map-rook-pass/evidence/integration/corrode-integration-sheet-r2.png`);
  that is not a comparison with native footage.
- Backdrop: an inventory. The sky dome GLB is a base-colour approximation. The storm's look lives in material graphs
  that are not translated; their features are inferred from parameter names. The backdrop stage writes no map-pack
  layer. The app stream's wrapper builds the `sky_dome` layer from the geometry stage's sky GLB.
- Reproducibility (`same-products`) shows that the final code gives the same products from the same dumps and exports.
  It does not re-read the install. The env dump is from after the 2026-10-20 03:14 UTC client update.

## Files

- `mapkit.py`: entry point.
- `mk_common.py`: paths, which `MVM_*` environment variables can override, and run-locked.
- `mk_plan.py`, `mk_export.py`, `mk_assemble.py`, `mk_verify.py`, `mk_engine.py`, `mk_glb.py`: the stages, plus a
  stdlib GLB reader/writer and the UE↔glTF transforms.
- `resize_png.ps1`: WIC downscale.
- `MapCensus/`: C# census tool. It copies AgentAssetExport's provider and safety code: it refuses while VALORANT runs,
  mounts only unencrypted TOCs, uses no keys or network, and checks TOC hashes before and after. It builds offline
  against `approved-fmodel\bundle`.
- `mk_lighting.py`: the lighting stages (`builtdata`, `lightmaps`, `volume`, `lighting-verify`, `lighting-compare`).
- `MapBuiltData/`: C# BuiltData dump tool. It uses MapCensus's provider and safety code and builds offline against
  `approved-fmodel\bundle`.
- `AtlasCheck/`: C# GPU upload and readback check for a `source-lightmaps` folder. It builds against the Studio's own
  OpenTK and GLFW binaries.
- `SceneCheck/`: C# check. It loads a GLB with SharpGLTF 1.0.6 (Strict) and applies GltfScene's acceptance rules and
  leaf rule without WPF.
- `mk_env.py`: the environment stages (`envdump`, `environment`, `env-verify`, `env-compare`).
- `MapEnv/`: C# environment dump tool, with MapCensus's provider and safety code; builds offline against
  `approved-fmodel\bundle`.
- `mk_materials.py`: the material stages (`materials`, `materials-verify`, `materials-compare`) and the `mra-pairing` audit.
- `TexTool/`: C# image checks with the app's WPF/WIC decoder (`match`, `alpha`, `mask`, `gray`); no packages.
- `mk_backdrop.py`: the `backdrop` inventory.
- `mk_repro.py`: the `same-products` comparison of a rerun folder with a published one.
