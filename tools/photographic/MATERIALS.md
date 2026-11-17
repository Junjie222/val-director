# Photographic materials and visual style

This reference describes the implemented treatment at source commit `6570a77` (17 November 2026). It is a recipe for preserving a recognizable game scene while giving its surfaces more plausible photographic responses. It documents the current constants and limitations, not a promise that every asset will look photorealistic. Start with the [Photographic overview](README.md) for the render workflow.

The implementation lives in [render_scene.py](render_scene.py), particularly `material_family`, `_character_material`, `_world_material`, and `_weapon_material`. Values below are shader implementation values unless explicitly identified as artist guidance. Most are currently code constants; they are not exposed as sliders in MVM.

## The visual objective

Keep the character silhouette, facial identity, costume colors, weapon design, map layout, camera and pose recognizable. Improve how those existing surfaces scatter and reflect light: distinguish skin from fabric, let roughness vary subtly, retain source normal detail, and introduce photographic grain on appropriate map materials. Preserve the owner's authored lighting and finish through MVM's native pipeline.

Three scales of information contribute different things:

| Scale | Existing or added information | What it should communicate |
| --- | --- | --- |
| Large | Source geometry, silhouette, costume shapes, map architecture | Identity and composition |
| Medium | Source albedo, source normal/packed surface maps, photographic material tiles | Construction, wear and surface type |
| Small | Roughness variation, micro bump, cloth sheen, small bevel shading | A surface that reacts to light rather than appearing uniformly smooth |

The current system changes shading and selected texture inputs. It does not sculpt a new face, generate hair strands, add cloth thickness, replace buildings, subdivide geometry, or create displacement geometry. A stylized hair mesh remains a stylized hair mesh under improved lighting. Shader bump changes normals, not the visible silhouette.

More samples estimate the same lighting and material model more cleanly. They cannot supply missing surface detail, improve a low-detail silhouette, identify skin correctly, or recover an absent effect. First fix the scene and material interpretation; then raise the sample budget when sampling noise is the remaining issue. Stronger bump, more gloss or more subsurface scattering is not automatically more realistic.

## What comes from the source and what is authored

The distinction matters when carrying this style to another game or tool.

| Input or behavior | Provenance |
| --- | --- |
| Posed meshes, UVs, source material names, base color, available alpha | Transported from the loaded scene |
| Character normal and packed surface channels | Imported from supported glTF fields, optionally supplemented by a hash-pinned local carrier |
| World normal/MRA bindings | Read from the prepared map's pinned surface layers |
| Skin-versus-cloth mask | Authored warm-albedo/nonmetal heuristic |
| Skin scattering, roughness variation, pigment, cloth weave and sheen | Authored photographic treatment |
| World photographic tiles and their blend amounts | Authored material replacement/blending |
| World tile scale | Artist-chosen metres; not a recovered measurement of the game texture |
| Weapon metallic fallback | Name-based authored heuristic when no metallic input is linked |
| Native proprietary skin/material shader parity | Not established |

The producer's optional `cue-mra` interpretation and the world normal green-channel conversion are documented conventions, not verified reconstructions of every native shader. Keep this distinction in ports, release notes and render receipts.

## Material identity and classification

[PhotographicSceneExport.cs](../../Rendering/PhotographicSceneExport.cs) writes `mvmRole` and `mvmSourceName` in glTF material extras. The Blender importer carries those extras onto material custom properties. These tags give the treatment context that a texture filename alone cannot provide.

Current roles are `world`, `character` and `weapon`. Recorded player body parts receive `character`; their held weapon parts receive `weapon`. First-person meshes whose source material name contains `FP_` receive the character treatment, while the surrounding viewmodel is exported as a weapon. The classification depends on that retained identity, so a port must preserve its own equivalent tags.

`material_family` lowercases names and roles, then performs substring matching in this order:

| Context | Match | Result |
| --- | --- | --- |
| Character | `eyelash`, `eyebrow`, or `hair` | `hair` |
| Character, after hair check | `eye` | `eye` |
| Remaining character | Any name | `character` |
| Weapon | Any name | `weapon` |
| Any other non-world role | Any name | Retain material |
| World exclusion | `metal`, `glass`, `poster`, `screen`, `water`, `sky`, `leaf`, `leaves`, `flower` | Retain material |
| World | `grass`, `dirt`, `mud`, `soil`, `ground` | `ground` |
| World | `plaster`, `stucco`, `wallpaint`, `paintedwall`, `wall_white` | `plaster` |
| World | `wood`, `timber`, `plank`, `crate`, `beam` | `wood` |
| World | `stone`, `rock`, `concrete`, `paver`, `brick`, `cobble` | `stone` |
| Remaining world | Any name | Retain material |

Order is meaningful: a brick/plaster blend name selects plaster, and a name containing both metal and wood is excluded before wood is considered. These are substring rules, not a semantic classifier or complete material taxonomy. Unknown surfaces should retain their source treatment rather than receive an arbitrary generic texture.

The material must also contain a Principled BSDF. A world family is modified only when that family has an entry in the supplied photographic material pack. The receipt's `materialSummary` and `changedMaterials` record which treatments were actually applied; inspect those before assuming a specific surface changed. `retained` can mean deliberately excluded, unknown, absent from the pack, or unsupported by the node treatment.

## Character skin and fabric

The generic character treatment retains the imported metallic input and builds a continuous skin weight from the original base color. It does not identify faces, arms or garments through UV regions or body-part labels.

For base-color channels `R`, `G`, and `B`, the mask uses:

```text
rb = (R - B) / max(R, 0.001)
gb = (G - B) / max(G, 0.001)
rg = (R - G) / max(R, 0.001)

warm = smooth_ramp(rb, 0.08, 0.32)
     * smooth_ramp(gb, 0.025, 0.18)
     * smooth_ramp(rg, 0.015, 0.14)
     * smooth_ramp(R, 0.004, 0.018)

skin = warm * (1 - smooth_ramp(metallic, 0.08, 0.4))
cloth = 1 - skin
```

Each ramp is clamped to zero through one and uses smoothstep interpolation. Color texture inputs have already been interpreted in their intended color space by the glTF import; these are shader channel values, not thresholds on raw eight-bit sRGB bytes.

This is deliberately a soft mask. Warm fabric, leather, paint or exposed armor can be mistaken for skin; cool-colored, highly stylized or very dark skin can be under-selected. The complementary `cloth` weight includes every remaining generic character region, even if that region is physically rubber, leather or armor. For a future asset family that does not fit, explicit artist-authored masks are the appropriate extension. They do not exist in this baseline.

### Current character constants

The procedural textures sample world-space `Geometry.Position`, with scene coordinates in metres. Their scale values are spatial-frequency controls, not a measured pore diameter or a precise fabric thread count.

| Property | Implemented value |
| --- | --- |
| Fine noise | Scale `2600`, detail `2` |
| Broad roughness noise | Scale `65`, detail `2` |
| Pigment noise | Scale `350`, detail `2` |
| Skin pigment multiplier | `0.98 + 0.04 * noise`, applied only by skin weight |
| Skin roughness | `0.40 + 0.12 * fineNoise` |
| Complementary fabric roughness | `0.72 + 0.13 * broadNoise` |
| Subsurface weight | `0.16 * skin` |
| Subsurface radius | `(1.0, 0.45, 0.22)` |
| Subsurface scale | `0.003 m` / `3 mm` |
| IOR | `1.43` |
| Specular IOR Level | `0.32` |
| Sheen weight | `0.22 * cloth` |
| Sheen roughness | `0.65` |
| Fabric wave | Diagonal bands, scale `950`, distortion `0.12` |
| Micro bump distance | `0.00005 m` / `0.05 mm` |
| Micro bump strength | `0.28` |

The roughness output blends fabric and skin roughness by the mask and replaces the previous roughness connection. Pigment modulation stays within plus or minus two percent before the skin blend, preserving the original color design. The bump blends diagonal fabric waves and fine skin noise by the same mask. An existing normal connection feeds the bump's Normal input, so transported source detail is retained beneath the additional relief.

Because the procedural coordinates are world-space, an animated character moving through the field would sample different procedural features. The current product is a still renderer; temporal stability and object/UV-space alternatives require separate work before reusing these shaders in animation. Do not infer animation readiness from a good single frame.

### Hair and eyes

Hair, eyebrows and eyelashes bypass the generic skin/fabric mask. The source mesh, texture and alpha remain. Hair gets roughness `0.5` only when roughness is unlinked, anisotropic default `0.45`, and sheen-weight default `0.08`. This is surface shading on the existing hair representation, not strand generation.

Eye inputs receive defaults of roughness `0.18`, IOR `1.38`, coat weight `0.25`, and coat roughness `0.08`. Assigning a socket's default does not override an existing link. Check the imported node graph before concluding those defaults control an asset. This treatment does not construct a layered eyeball, separate cornea or wet tear line.

## Weapons

Weapon changes are conservative. Unlinked roughness receives `0.34`. If metallic is unlinked and the source name contains `barrel`, `bolt`, `receiver`, `slide` or `metal`, metallic receives `0.85`. Existing linked metallic/roughness textures remain in control. The implementation adds no procedural weapon scratches, edge wear, engraving or geometry.

Names are only a fallback: a painted receiver, polymer part or unusual skin can contradict the heuristic. Preserve reliable source surface maps and inspect their reflections before expanding keyword lists. Metallic is a material classification, not a general brightness or quality control.

## World surfaces

The world treatment samples photographic maps in world space. Position is multiplied by `1 / tileMeters`, and image nodes use box projection with blend `0.22`, linear interpolation and repeat extension. This allows a reusable texture to cover varied source geometry without replacing the original UV layout.

World-space mapping gives a consistent authored scale across static map surfaces. It also ties the pattern to world orientation, so future moving props need a deliberate mapping decision. Box projection can visibly blend around corners; inspect oblique and grazing views.

| Family | Photographic base-color contribution | Roughness floor | Bump distance | Extra bevel shading |
| --- | --- | --- | --- | --- |
| Plaster | `0.40`; `0.32` when source name also contains `brick` | `0.58` | `0.0007 m` / `0.7 mm` | None |
| Wood | `0.72` | `0.38` | `0.001 m` / `1 mm` | Radius `0.0006 m`, 2 samples |
| Stone | `0.72` | `0.58` | `0.002 m` / `2 mm` | Radius `0.0006 m`, 2 samples |
| Ground | `0.82` | `0.58` | `0.006 m` / `6 mm` | None |

When a diffuse map exists, its contribution is blended with original albedo by the amounts above. Plaster first uses a COLOR blend at factor `0.9` to retain the source paint's hue/saturation while drawing detail from the photograph. The lower brick/plaster contribution retains more of the source mortar and design. These operations preserve character rather than replacing every wall with identical white plaster.

If a roughness map exists, the shader uses the maximum of its value and the family floor. Without one, it leaves the imported roughness input. Specular IOR Level defaults to `0.42`. Height maps drive bump at strength `0.45`; if no height exists, noise supplies conservative grain at scale `250` for wood or `80` otherwise. The imported normal connection is chained beneath bump. Wood/stone additionally chain the small Bevel node, which creates edge-normal highlights without altering mesh topology.

`normal_gl` files are validated when declared in the pack but are **not connected by the current world photographic shader**. Feeding box-projected normal RGB directly into a tangent-space normal node would use the wrong basis. The implementation intentionally uses scalar height/procedural grain for added world relief. Source UV-mapped world normals are a separate transport and remain usable.

The accepted prototype pack records these artist choices:

| Family | Recorded asset identifier | Tile size |
| --- | --- | --- |
| Plaster | `white_rough_plaster` | `1.0 m` |
| Wood | `rough_wood` | `0.5 m` |
| Stone | `concrete_floor_02` | `2.0 m` |
| Ground | `grass_ground` | `2.51 m` |

Those four local entries use 1K textures and record Poly Haven as their source with CC0 provenance. They are a baseline, not a required universal selection. Confirm the actual source record and downloaded files when constructing another pack; neither the names nor the tile sizes establish measured dimensions in a new scene.

## Texture and channel transport

Keep data channels out of color transforms. Diffuse images use sRGB in the added Blender image nodes. Roughness and height use Non-Color. The image cache keys by both resolved path and color/data interpretation so using one file in different roles cannot silently change another node's color space.

Logical RGB conventions are:

| Representation | R | G | B | Alpha |
| --- | --- | --- | --- | --- |
| Native MRA interpretation used here | Metallic | Roughness | Ambient occlusion | Not interpreted as skin/emission |
| glTF ORM | Ambient occlusion | Roughness | Metallic | Not used for these surface channels |
| Tangent normal | X | Y | Z | Discarded by the normal staging conversion |

WPF's `Bgra32` memory order is different from this logical RGB table. [CharacterMaterials.cs](../../Characters/CharacterMaterials.cs) converts glTF ORM into the runtime's MRA arrangement; the photographic exporter reverses that ordering back into glTF ORM. Do not add a second gamma conversion or swap channels based on byte-array index names alone.

The agent stager's declared third-person normals come from verified material bindings (`Normal`/`PM_Normals`). It inverts green for DirectX-to-glTF/OpenGL orientation, preserves the decoder's reconstructed blue/Z, drops alpha, and records the conversion. First-person arms still use base color only in that producer. The optional `--packed-mask-layout cue-mra` requires a successfully exported named `MRA`/`MRAE` texture, rejects conflicting bindings, and rearranges `(R,G,B)` to `(B,G,R)` for ORM. It is opt-in because the full native shader semantics are unverified. See the [agent preparation documentation](../agentkit/README.md) and [producer](../agentkit/stage_agent.py).

The character reader also honors scalar metallic and roughness factors without texture maps by packing a 1-by-1 MRA image. Losing those scalars previously allowed matte source surfaces to fall back to shinier behavior. Normal scale multiplies tangent X/Y and renormalizes; occlusion strength is clamped to zero through one. The reader accepts embedded supported textures with UV0 and repeat wrapping; it declines alternate UV sets, `KHR_texture_transform`, non-repeat sampling, BLEND materials and unlit materials for these supplemental channels. A port must preserve or explicitly extend those boundaries.

## Photographic pack contract

The runtime material-pack location is `assets/photographic-materials/manifest.json` relative to the application. The CLI can receive a different pack through `--materials`. The loader requires schema `mvm-photographic-materials-1` and a `materials` object keyed by family. Each declared map path is relative to the pack root and must remain inside it after resolution. Each map must match its declared SHA-256.

This is a complete illustrative one-family manifest. Paths and hashes are placeholders, not downloadable assets or valid pins; replace them with files you are authorized to use and their actual hashes before rendering.

```json
{
  "schema": "mvm-photographic-materials-1",
  "source": "Your documented texture source",
  "license": "Your verified license identifier",
  "materials": {
    "plaster": {
      "assetId": "example-plaster",
      "tileMeters": 1.0,
      "tileScaleProvenance": "Authored scale for this project; not a recovered measurement",
      "source": "source-record.json",
      "license": "Your verified license identifier",
      "diffuse": "plaster/diffuse.png",
      "normal_gl": "plaster/normal-gl.png",
      "roughness": "plaster/roughness.png",
      "height": "plaster/height.png",
      "sha256": {
        "plaster/diffuse.png": "REPLACE_WITH_ACTUAL_64_HEX_SHA256",
        "plaster/normal-gl.png": "REPLACE_WITH_ACTUAL_64_HEX_SHA256",
        "plaster/roughness.png": "REPLACE_WITH_ACTUAL_64_HEX_SHA256",
        "plaster/height.png": "REPLACE_WITH_ACTUAL_64_HEX_SHA256"
      }
    }
  }
}
```

The loader checks schema, local containment, positive finite tile size and hashes for every declared supported map. `tileMeters` is optional at load time and defaults to `1`, but always author it explicitly in reusable packs: `_world_material` expects the field on the returned entry. Diffuse, roughness, normal and height are individually optional. Metadata such as asset ID, source and license is documentation; the loader does not verify licensing or download missing files. Keep a separate source/license record and a download/conversion receipt beside the manifest.

For each original or converted image, record its source identifier, retrieval provenance, license, channel meaning, color interpretation, dimensions and final hash. Recompute pins after a legitimate resize, normal conversion or recompression and keep the conversion record. A hash proves byte identity, not a legal right to redistribute. Keep private game-derived carriers and scene exports outside source control even when the added photographic textures have redistributable licenses.

## Optional character surface library

[CharacterSurfaceLibrary.cs](../../Characters/CharacterSurfaceLibrary.cs) supplements channels without replacing original geometry, UVs, animation, base color or transparency. It looks under `source-players/local-surfaces` relative to the application. The manifest schema is `mvm-character-surfaces-1`; each appearance entry has an exact `appearanceSha256` and a `surface` object with relative `file` and `sha256` fields.

The original appearance hash selects the entry, and the carrier hash verifies its bytes. The library rejects duplicate appearance hashes, invalid hash strings, escaping or redirected carrier paths, empty supported surfaces, and material names absent from the original appearance. Available normal/MRA channels replace their corresponding originals; absent supplemental channels retain the originals. An unrelated skin with the same friendly name cannot silently inherit the supplement, because the original file hash must match.

Use this mechanism when supported source channels are available but absent from the original appearance transport. It is not a general texture replacement or character remodeling API. Keep carrier production and receipt validation separate from the artist-authored skin/fabric shader.

## Reusing and tuning the style

1. **Verify scale and identity first.** Use metre-based geometry and preserve role/source-name tags. A hundredfold unit error makes the same SSS and bump values describe a different material.
2. **Establish a controlled frame.** Hold camera, pose, lighting, exposure and finish stable while comparing material changes. Auto-exposure can react to a new material and obscure the source of a brightness change.
3. **Audit classification.** Compare `changedMaterials` with intended surfaces, including face, gloves, hair, eyes, colored costume regions, trim, foliage and glass. Keep source albedo and alpha available for inspection.
4. **Judge broad response before micro detail.** Check highlight width, nonmetal/metal separation, skin softness and cloth roughness. Then inspect bump at intended output scale. Do not turn every surface into noisy texture to make it appear detailed.
5. **Tune world tile size with a familiar object.** Compare grain or cracks against doors, hands, stairs or paving dimensions. Record the selected scale as an artist decision rather than claiming it was recovered.
6. **Keep the native finish in the comparison.** The production result is the scene-linear Cycles material plate finished by MVM. The AgX debug PNG has a different presentation and omits the native effects; it is not the user-facing acceptance image.
7. **Raise samples after the treatment works.** Begin with the workflow's 64/128-sample checks, then inspect at the intended resolution. Preserve receipt, scene and script identities with the accepted result.

Useful visual regression pairs include a skin close-up in neutral light, the same face in warm light, white fabric beside skin, colored clothing that could trigger the mask, a metallic weapon beside polymer, a plaster/brick transition, wood at grazing angles, and foliage against the sky. Check both normal-incidence and grazing highlights: inverted normals or excessive bump can hide in a front-lit image.

CPU coverage exists in [test_render_scene.py](test_render_scene.py), [test_stage_agent_materials.py](../agentkit/test_stage_agent_materials.py), [CharacterMaterials tests](../../tests/CharacterMaterials/Program.cs), and [PhotographicExport tests](../../tests/PhotographicExport/Program.cs). It checks transport and contracts, not artistic quality. Rendered acceptance must still verify the actual scene, alpha edges, raw linear radiance, native finish and intended material appearance. For future animation work, additionally test temporal stability of procedural coordinates, sampling, denoising and native effects before claiming the still style transfers unchanged.
