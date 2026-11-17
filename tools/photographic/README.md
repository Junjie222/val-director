# Photographic quality: style and implementation handbook

Photographic is the still-image quality mode that combines reworked Cycles materials with the camera, scene effects and finishing already authored in MVM. It keeps the recognizable characters, poses, weapons and map while giving surfaces more convincing light response. This handbook records the implementation accepted on 17 November 2026, based on code commit `6570a77ce782f5afb20fc44e6f3e3754965291c6`.

The intent is **recognizable game art photographed with more plausible materials and light**. It is not a geometry replacement, recovered native shader implementation, UE5 integration, or a promise that every source asset becomes photoreal. Original face proportions, sculpted hair, clothing silhouettes and map topology remain.

## Documentation map

| Document | What it preserves |
| --- | --- |
| This guide | Artistic intent, operation, practical tuning and outputs |
| [Materials and surface style](MATERIALS.md) | Exact shader recipe, texture channels, skin and cloth heuristics, world surfaces, asset provenance |
| [Rendering architecture](PIPELINE.md) | Frame export, coordinates, thread ownership, HDR plate contract, native finish and lifecycle |
| [Reuse in another project](REUSE.md) | Porting boundaries, minimum integrations, packaging, performance and future extensions |
| [Validation and troubleshooting](VALIDATION.md) | Tests, recorded evidence, benchmark method, past failures and diagnostics |

These documents describe the current source. Sections labeled recommendations or future work are not implemented features. Read the source alongside the guide when changing its contracts.

## The visual style

The useful change is the response of a material to illumination. A high sample count reduces sampling noise; it does not invent skin scattering, fabric weave, believable roughness or a more detailed mesh. The original complaint was that even renders above 5,000 samples still looked like game assets. Increasing that count again would not address the underlying appearance.

The accepted treatment combines five choices:

1. **Keep identity.** Preserve source colour design, costume boundaries, weapon identity, animation and map composition. Do not blanket-replace every material with a generic scan.
2. **Differentiate surfaces.** Give suitable skin restrained subsurface scattering and fine relief, cloth roughness variation and sheen, weapons conservative roughness/metallic treatment, and selected world surfaces photographic texture variation.
3. **Use physical scale.** Export centimetres as metres. Apply pore, weave, relief and tile parameters against that scale rather than arbitrary object size.
4. **Keep the author's lighting and finish.** Carry the evaluated sun direction, source tint and authored strengths into the material render. Then use MVM's native atmosphere, lens, exposure, grade, effects and grain for the final image.
5. **Keep enhancement restrained.** Preserve source hue and design information. Avoid large artificial pores, exaggerated waxy skin, uniformly glossy fabric or dirt added everywhere merely to signal realism.

This is a flexible material treatment, not a compulsory warm colour grade. A cool night scene should retain its authored mood. The warm demonstration came from its scene and Look settings. The optional camera fill is off by default.

## Tuning a shot

Change one group at a time and compare the same frame, camera and resolution.

| Symptom or aim | First useful adjustment |
| --- | --- |
| Grainy indirect shadows | Compare a higher sample budget with the same materials and light |
| Smooth, game-like face | Inspect material classification, textures and light; additional samples do not alter face geometry |
| Waxy skin | Inspect the skin heuristic, scale and scattering before increasing contrast |
| Flat character lighting | Adjust authored sun/sky balance or explicitly try Soft camera fill |
| Plastic-looking jacket | Check cloth/skin classification and roughness response |
| Texture looks too large | Inspect physical units and family tile scale |
| Missing sun warmth, fog or flare | Verify the native finish completed and that you opened the final PNG |
| Fine detail looks soft | Separate denoising softness from authored native depth of field |
| Photographic and native exposure differ | Compare measured exposure and radiance; auto exposure can legitimately choose different values |

A small proof render helps with material family, colour and lighting decisions, but cannot establish final-resolution pore detail, thin cutout stability or denoising quality. Film grain is a native artistic effect and should not be confused with Monte Carlo noise. Save the project before a comparison and keep the original render alongside the new result.

The owner accepted the corrected stills as beautiful and reported faster rendering than the previous Cinematic mode. That is owner feedback, not a controlled speedup measurement. See [validation](VALIDATION.md) for exactly what was tested.

## Operation and rendering contracts

In the Studio, open **Render**, then choose **Photographic / realistic still** in **Quality**. Use that window's resolution, samples, output folder and **Render** button. It captures the current camera and sampled actor poses. Begin with 64 or 128 samples. **Soft camera fill** optionally adds a broad light beside the camera. Cancel stops the Blender process owned by this render. The native viewport pauses while Cycles runs, then resumes. The separate **Render > Photographic still...** menu shortcut remains available.

This optional backend requires Blender/Cycles, `tools/photographic/render_scene.py` and a local material pack at `assets/photographic-materials/manifest.json`. It writes a new PNG, render report and photographic receipt. Working data defaults to `%LOCALAPPDATA%\VALORANT Movie Maker\photographic-work`; `MVM_PHOTOGRAPHIC_WORK` selects an absolute writable root. Each owned timestamp/GUID job has a marker and leases, with exported scenes, logs and caches under its `scene` child. Source models and project files are not replaced. The normal MVM still/movie renderer remains available separately. `MVM_BLENDER_EXE` selects an explicit Blender executable; otherwise the app searches version-named folders under `Program Files/Blender Foundation`. Blender 5.1.2 with an RTX 5060 using OptiX was the verified development combination, not a minimum-version support matrix.

Photographic currently outputs a current-frame **8-bit sRGB PNG**. The native **Preview frame** button is disabled for this quality because it would not preview the Cycles materials. Movie targets, thumbnail bundles, extra passes and camera-data export are not enabled through this quality selection. Returning to native quality restores native controls and the prior still format. Preparation may take longer than an individual sample; progress identifies scene/kernel preparation separately from sampling and native finishing.

| Artifact | Meaning |
| --- | --- |
| Final `MVM Photographic … .png` | Native-finished user image |
| Final `.png.photographic.json` | Final receipt with nested Cycles receipt and native measurements |
| Final `.png.render.json` | MVM job, project/frame snapshot, evaluated settings and outcome |
| Job `scene/scene.gltf`, `scene/scene.bin`, `scene/textures`, `scene/scene.json` | Frame interchange and provenance |
| Job `scene/cycles-base.png` | AgX debug image, not final output |
| Job `scene/cycles-base.png.scene-linear.rgba32f` | Ungraded HDR surface plate consumed by MVM |
| Job `scene/blender.stdout.log`, `scene/blender.stderr.log` | Preparation, device, sampling and error diagnostics |

Work directories are retained and can be large. There is no automatic cleanup or cleanup UI. The internal explicit cleanup API accepts only selected owned, completed, inactive jobs; unknown, failed, cancelled and linked content remains. A job is completed only after native finishing and its final receipt. See [storage lifecycle and cleanup](../../docs/photographic-storage.md). Archive receipts and required inputs when reproducibility matters. Keep generated scenes, local caches, private game assets and user projects out of source control.

Cycles transports map geometry, recorded/authored actors and available weapons as an ungraded material plate. MVM then renders its native sky, surface paint/blood, other scene objects, effects, fog, shafts, depth of field, exposure, Look and film over that plate. Native-only props and effects do not contribute to Cycles shadows or reflections. Original face and hair shapes remain stylized. Cycles does not reproduce native baked illumination. The Studio maps authored sun intensity to Cycles at 3x and sky intensity at 0.5x, preserving the native source sun RGB; this is an artistic lighting calibration rather than identical native irradiance.

`render_scene.py` consumes an MVM frame export (`scene.gltf`, its local buffers and textures, and `scene.json`) and renders a PNG through Blender/Cycles. Run it with the installed Blender executable:

```text
blender --background --factory-startup --disable-autoexec --python-exit-code 1 --python render_scene.py -- <scene-directory> <new.png> --samples 128 --materials <photographic-material-pack>
```

The result must be new. Successful output includes `<new.png>.photographic.json` with `complete: true`, the actual device, dimensions, material changes, source/output hashes and rendering time. A successful process exit alone is not acceptance. `--device gpu` requires a supported Cycles device; `auto` prefers OptiX, then CUDA, and explicitly reports CPU when neither exists.

Scene geometry is imported as standard glTF in metres. `scene.json` stores the camera in MVM's right-handed Z-up world, including forward/up vectors and horizontal FOV. Camera depth of field is optional. Lighting uses a direct sun and physical sky, with AgX display rendering.

When `render.nativeFinish` is `true`, Cycles supplies an ungraded material/lighting plate for MVM's native finish. Cycles depth of field is disabled so the native finish can apply authored focus and blur once. The PNG is an AgX debug preview and must not be used as the final native-finished image. A scene-local 32-bit OpenEXR intermediate preserves raw radiance independently of the preview's AgX look/exposure; it is reloaded to write `<new.png>.scene-linear.rgba32f`. The linear plate preserves values above one and contains no display transform, grade or native optical effects. Missing or false `nativeFinish` retains the standalone PNG behavior.

The plate begins with 16 bytes: ASCII `MVMPHOTO` (8 bytes), then unsigned little-endian 32-bit width and height. The remaining bytes are top-down, interleaved little-endian float32 RGBA in scene-linear Rec.709, with straight alpha (the current opaque world render has alpha one). Its exact size is `16 + width * height * 16` bytes. The receipt declares `nativeFinishRequired: true`, `cyclesDepthOfField: false`, and `sceneLinearPlate` containing the absolute path, SHA-256, dimensions, header/encoding, color space, row orientation and `graded: false`. A successful Cycles receipt in this mode means the base plate is ready; the native finish must complete before the final user image is accepted.

`lighting.sunRgb`, when present, supplies the effective native source tint multiplied by authored sun warmth, in linear RGB. It takes precedence over the legacy warmth approximation without changing the supplied direction, strength or angular size. No sun disc is forced into the camera frame. Sky and sun strength calibration remain separate from native exposure/atmosphere parity.

`lighting.cameraFillPower` optionally adds a warm-neutral 3 m area light in watts. Zero (the default) leaves it disabled. This is an explicitly authored photographic light, positioned above and beside the camera and aimed into the shot; it is not recovered game lighting. Sun and sky strengths retain the supplied nonnegative values without an additional renderer cap. The output receipt records the fill power, enablement and size. Skin-only pigment variation stays within two percent of the original colour.

This is an authored visual treatment. Warm albedo and nonmetal coverage provide a heuristic skin mask, with millimetre-scale Principled subsurface scattering and fine surface relief. Cloth uses roughness variation, weave and sheen. Hair/eyes retain their source geometry, textures and alpha. Known map surface families use hash-checked photographic textures at authored metre scales; painted plaster retains its original hue and some mortar/design information. Unknown and special surfaces retain their original material. Skin masks and generic material-family classification do not represent recovered native shader logic. Original facial/hair geometry remains stylized.

Material packs use `mvm-photographic-materials-1` and declare diffuse, roughness, normal and optional height paths with SHA-256 pins. World relief currently uses height maps (or conservative procedural grain), rather than misinterpreting box-projected normal RGB as tangent-space normals. Source/license records belong beside each pack. Private game assets and generated scene exports must remain excluded from Git.

Run `python test_render_scene.py` for the CPU contract tests, including the binary header, HDR preservation, row order and metadata validation. Rendered validation must additionally check raw EXR radiance and the native finish; CPU contract tests alone do not establish visual quality.
