# Photographic quality: rendering architecture and interchange contracts

This document describes the implementation introduced in `6570a77` on 2026-11-17. Its purpose is to make the accepted still-rendering approach reproducible in another project without losing the original project's camera, animation, effects or authored look. Numerical details below describe this implementation; they are not universal physically calibrated values.

Start with the [Photographic guide](README.md) for operation and [material treatment](MATERIALS.md) for the surface recipe. The authoritative implementation is the linked source. A future change to a format, pass order or shader must update this document and its regression checks together.

## 1. The architectural decision

Photographic quality combines two renderers. Blender/Cycles renders the posed scene with reworked materials and its own light transport. MVM renders the same frame again to provide native coverage, depth, sky, scene effects and the final photographic treatment. The interchange is a full-frame, scene-linear radiance image called the **material plate**. This plate already contains Cycles lighting, reflections, indirect illumination and material response. It is not an albedo texture or a set of per-object material parameters.

The native surface shader samples that plate in screen space while drawing the corresponding native geometry. Native geometry still determines which fragments exist and where they lie in depth. This retains existing effects that depend on native geometry and frame state while changing the light and material response of the transported surfaces.

An early standalone Cycles PNG could show the new materials but omitted the MVM finish. The production contract deliberately separates that diagnostic image from the final user image. Returning a successful Cycles PNG is only the completion of the base-render stage when `render.nativeFinish` is true.

```mermaid
flowchart TD
    A[Current frame and evaluated MVM composition] --> B[Owning-thread posed scene snapshot]
    B --> C[Worker writes glTF, textures and scene metadata]
    C --> D[Cycles material and lighting render]
    D --> E[AgX diagnostic PNG]
    D --> F[Scene-linear EXR then float RGBA plate]
    A --> G[Native geometry, depth, sky and scene effects]
    F --> G
    G --> H[Native lens, exposure, Look and screen effects]
    H --> I[Readback and downsample]
    I --> J[Output-resolution film and grain]
    J --> K[Final PNG, receipt and render report]
```

This is a still-image integration. It is not a general scene interchange system, a replacement for MVM's entire renderer, or a demonstrated movie pipeline. The plate cannot be moved to another camera or time without rendering again.

## 2. Entry point and frame ownership

The primary entry point is **Render > Quality > Photographic / realistic still** in [RenderDialog.cs](../../Studio/RenderDialog.cs). It uses that dialog's resolution, samples, folder and Render button. It selects the current-frame target and disables unsupported movie, thumbnail, pass and native-preview options. The ordinary quality settings remain a separate draft; selecting Photographic does not reinterpret its display row as a native quality index. The separate [PhotographicStillDialog.cs](../../Studio/PhotographicStillDialog.cs) shortcut remains available.

[StudioPhotographicStill.cs](../../Studio/StudioPhotographicStill.cs) coordinates the job:

1. Commit pending environment edits, stop playback, check Blender and the installed renderer/material pack, and obtain the selected output settings.
2. Resolve `FrameAt(time)` and evaluate `RenderSettings.CompositionAt(time)` once. An authored camera view explicitly disables the first-person weapon/POV presentation fields.
3. Copy/capture the project for the render report, pause automatic replay import, cancel an active look preview and export the loaded scene.
4. Write the optional camera-fill choice into metadata. The unchecked default is zero watts; the checked UI option supplies 120 watts.
5. Pause the native viewport while the external renderer runs. Resume it in `finally`, including failure or cancellation.
6. Validate and read the resulting float plate, then finish using the captured frame and evaluated composition.
7. Write a new final image and its evidence records.

The frame, composition and output size supplied to both stages must agree. The exporter does not produce motion vectors, reprojection data or a late-updating camera. Changing time, camera roll, actor visibility, lens FOV or pose after the plate is rendered would make a screen-space replacement attach its shading to the wrong geometry. A future host should freeze relevant edits for the job or snapshot enough state to reconstruct the exact same native frame.

## 3. Posed geometry and coordinate conventions

[PhotographicSceneExport.cs](../../Rendering/PhotographicSceneExport.cs) exports the already evaluated frame. It creates glTF meshes with explicit positions, normals, UVs and triangle indices, not skeletons, animation curves or a replay to resample in Blender. The large numeric payload is streamed into `scene.bin`; JSON accessors reference it. This avoids placing millions of numeric values into the JSON document.

### Geometry transforms

MVM world coordinates use centimetres and Z-up. The glTF geometry conversion is:

```text
position_gltf_metres = (x, z, -y) / 100
normal_gltf         = (nx, nz, -ny)
```

The Y-up glTF import into Blender restores the geometry to the Z-up convention used by the camera metadata. Do not apply the geometry conversion to the camera a second time. Camera position is already written as `(x, y, z) / 100`, with forward/up vectors in MVM's Z-up world frame.

For map and WPF model geometry, the exporter composes each node transform with its outer transform. Normals use the inverse transpose of the composed transform, including nonuniform scale. Singular transforms fail export. Negative-determinant geometry reverses triangle winding. Each written vertex must be finite; indices must lie within the mesh and their count must be divisible by three.

Recorded characters are sampled at the captured frame time. Their posed local vertices are rotated by **negative** player yaw and translated by the recorded root exactly once. Authored scene actors are evaluated using the same scene-key animation at that time and added to the export. Hidden actors and source-specific hidden states are filtered. The export also retains the native camera-inside-player exclusion rather than inventing a body that the native frame intentionally omits.

Player body parts are tagged `character`; their remaining parts are tagged `weapon`. Source material names are retained for the authored material-family classifier. These tags are application semantics, not glTF standard features.

### First-person geometry

The optional first-person model comes from the native presentation sampler for the same frame. MVM can use a different FOV for this model than for the world. The exporter bakes the projection difference into camera-relative geometry:

```text
k = tan(world_horizontal_fov / 2) / tan(viewmodel_horizontal_fov / 2)
forward distance is unchanged
lateral and vertical distances are multiplied by k
```

The normal mapping uses the inverse scale before normalization. The result is placed using the camera's forward/right/up basis; mirrored presentation also reverses winding. First-person material names containing `FP_` are treated as character surfaces so hands can receive the character treatment.

An unavailable viewmodel generates an export warning. The exporter does not substitute a different weapon. Environment switches that suppress viewmodels remain respected. A future implementation should test world and first-person FOV independently instead of assuming one camera projection serves both.

### Blender camera

[configure_scene](render_scene.py) normalizes the supplied forward/up vectors, derives right as `forward × up`, and rebuilds an orthogonal up vector. Blender's camera basis is `(right, up, -forward)`. This carries camera roll through the basis rather than approximating it with independent Euler rotations.

The camera uses horizontal sensor fitting and a 36 mm sensor width:

```text
focal_length_mm = 36 / (2 * tan(horizontal_fov_degrees / 2))
```

Near/far clip distances are 0.005 m and 5000 m. Metadata retains focus distance, original f-stop, autofocus choice and blur strength for provenance. In native-finish mode, Cycles depth of field is disabled; native finishing owns the actual focus/blur behavior. Standalone mode can instead enable Blender DOF when requested with a positive focus distance, using an f-stop of at least one.

## 4. Thread-safe capture and texture writing

WPF objects have thread ownership. Moving the file writer to a background task does not make the live scene safe to read from that task. The export therefore has an explicit capture boundary.

On the caller/owning thread, `CaptureMaterial` copies mutable materials with `CloneCurrentValue`, freezes the copy, and captures normal, MRA and recovered-alpha payloads plus identity-keyed metadata. Already frozen bitmaps can be shared; mutable bitmaps are cloned and frozen. Original scene materials are not frozen or replaced. A dictionary keyed by original material identity avoids repeatedly capturing the same material.

This identity step matters because shader metadata is associated with the original material object. Looking it up later using a clone, or accessing owner-thread dictionaries from the worker, loses information or triggers a thread exception. Geometry is similarly frozen or cloned before the writer runs.

There is a second boundary inside PNG encoding. A frozen `BitmapFrameDecode` can expose shareable pixels while its decoder metadata still belongs to the UI thread. Passing that frame directly to `BitmapFrame.Create` previously produced the error, “The calling thread cannot access this object because a different thread owns it.” The writer now copies BGRA pixels and constructs a detached `BitmapSource` on the worker before encoding. Interchange needs the pixels, not decoder metadata.

Material export preserves explicit alpha modes, mask cutoffs, double-sided flags, opacity and available normal/MRA channels. Solid brush colours are converted from sRGB bytes to linear factors. Packed MRA channels are reordered into glTF ORM with opaque transport alpha. Source world-channel manifests are checked against their pinned hash and scene identity; each referenced map texture is also hash checked. See [MATERIALS.md](MATERIALS.md) for the authored channel conventions and remaining shader-parity limits.

The export uses a new directory and create-new file operations. Failure identifies the mesh, role and source material where possible. Partial exports are diagnostic evidence, not complete scenes to reuse silently.

## 5. Cycles process, sampling and lighting

[PhotographicRender.cs](../../Rendering/PhotographicRender.cs) finds Blender through `MVM_BLENDER_EXE`, if configured, or the highest parseable Blender version under the standard Windows installation directory. An invalid explicit override does not silently choose another executable.

Blender is launched as an owned background process with structured argument-list entries, `--factory-startup`, `--disable-autoexec` and `--python-exit-code 1`. No shell string is used. Standard output and error are drained concurrently into the scene job directory. `MVM_PHOTO_PROGRESS` JSON and ordinary Cycles sample lines are parsed for status. A failed log pump or progress callback also stops the owned process, avoiding a renderer blocked on an unread pipe.

Device selection tries OptiX, then CUDA. `auto` can fall back to CPU and records that fact; explicit `--device gpu` fails if neither supported backend is available. This implementation does not select HIP, Metal or oneAPI devices. A future port must add and test those backends rather than describe all Blender GPU support as available here.

The profile enables adaptive sampling and denoising, uses an adaptive threshold of 0.02 and a minimum of `min(16, sample_budget)`, and sets total/diffuse/glossy/transmission/transparent bounce limits to 8/3/4/6/12. Indirect sample clamping is 8. These are the current authored cost/quality choices. The selected sample count is a budget, not proof that every pixel needed every sample. The exporter supplies seed zero; the Python fallback for metadata without a seed is 42.

Persistent Blender scene data is disabled. Config, CUDA, OptiX and Python caches are placed under each job's `.cache` directory. There is no shared persistent cache implementation across jobs. Preparation can therefore be noticeable before useful sample progress appears. The UI labels import/kernel preparation as a stage rather than presenting a stationary sample counter as rendering throughput.

### Lighting calibration and its limits

The exporter derives the vector **toward** the sun from MVM's evaluated environment/source-lighting direction. Cycles points its directional light along the opposite vector. The effective linear sun colour multiplies recovered source sun RGB by the native authored warmth/tint. Values above one are retained. `lighting.sunRgb` takes precedence over the older warmth approximation.

With custom lighting, Cycles sun strength is `3 × SunIntensity` and sky strength is `0.5 × SkyIntensity`. Without custom lighting, the strengths are 3 and 0.5. This is an artistic mapping that produced the accepted material illumination; it does not recover native radiometric units or reproduce a baked lightmap.

The sky node uses `MULTIPLE_SCATTERING` when that enum is available, otherwise `NISHITA`. Its direction follows the sun. Its own sun disc is disabled, and Cycles clamps the direct light's angular size to 0.3–12 degrees. The native finish supplies the final visible sky and sun/effect behavior. An offscreen or occluded sun is not forced into the camera frame to create a flare.

`skyRgb` is exported as source metadata but is not currently applied to the Cycles sky node. The complete MVM Look is serialized for provenance and native finishing; its presence does not mean Python translates every setting into Blender.

Optional camera fill is a separate authored 3 m disk area light with RGB `(1, 0.92, 0.82)`. It sits 1.5 m right, 1.5 m up and 1 m forward from the camera and aims at a point 3 m forward. The UI's enabled power is 120 watts, with light normalization enabled where supported. Leaving it disabled preserves the chosen lighting arrangement more faithfully. Authored MVM scene lights are not generally exported as additional Cycles lights.

## 6. The linear plate contract

The diagnostic PNG uses AgX and an available Medium High Contrast look. It is an 8-bit preview, not the input to native finishing. Using it would bake a display transform into the image before MVM applies its own exposure, tone mapping and Look.

When `render.nativeFinish` is true, the renderer also saves the Render Result as a 32-bit RGBA ZIP-compressed OpenEXR inside the scene directory. It reloads that file because direct background-mode `Render Result.pixels` access was not reliable for this integration. The reloaded image must identify its working space as `Linear` or `Linear Rec.709`. The float payload is read without the PNG's view transform, look, exposure or gamma, preserving HDR values above one.

The sidecar is `<base-output>.scene-linear.rgba32f`:

| Offset | Type | Meaning |
|---|---|---|
| 0–7 | Eight ASCII bytes | `MVMPHOTO` |
| 8–11 | Little-endian uint32 | Width |
| 12–15 | Little-endian uint32 | Height |
| 16 onward | Little-endian float32 | Interleaved R, G, B, A for every pixel |

Rows are **top-down**. RGB is scene-linear Rec.709. Alpha is declared straight; current opaque-background renders use alpha one. File length must be exactly `16 + width × height × 16` bytes. The writer converts Blender's bottom-up pixel order to this portable top-down representation and calculates SHA-256 while writing.

[PhotographicPlate.cs](../../Rendering/PhotographicPlate.cs) verifies magic, selected dimensions, exact length, bounded allocation and finite float values. It does not clamp positive HDR radiance. The C# reader permits dimensions through 16384 but also enforces the payload's `int` allocation bound. Python's scene validator currently permits only 16–8192 pixels per axis; that narrower cap is the relevant complete-pipeline limit before GPU/runtime resource limits. Do not advertise the reader's larger bound as supported render output.

The UI additionally compares the plate hash to the receipt before GPU upload. A complete plate can be large: it uses 16 bytes per pixel on disk, with additional CPU copies and an RGBA32F GPU texture during finishing. The pipeline does not stream image tiles into the native renderer.

## 7. Native injection, coverage and GL state

[GpuPhotographicPlate.cs](../../Rendering/Gpu/GpuPhotographicPlate.cs) implements a scoped GL resource. It validates a complete finite RGBA frame, copies and flips rows for OpenGL upload, checks GPU texture limits, then allocates an RGBA32F texture with linear filtering and clamp-to-edge wrapping. Texture unit 23 is reserved here; existing reflection intermediates use 17–22 and paint uses 26–28.

The scope restores pixel-unpack state after upload. On disposal it restores the prior sampler/enabled/viewport uniforms and texture binding, deletes the owned texture, clears native-mesh exclusions, and restores the caller's program/active-texture state. Creation and disposal both run on the native GL draw callback. Do not allocate on a UI worker and dispose after its GL context is gone.

The shader in [GpuWorldRenderer.cs](../../Rendering/Gpu/GpuWorldRenderer.cs) first runs ordinary material evaluation. That preserves native alpha discard, mask coverage, depth and paint evaluation. Eligible world/player/first-person fragments then replace their RGB with the plate sample. Diagnostic/data passes, non-lit display modes, native particles, special effect modes and sky-dome fragments are excluded.

The lookup uses `gl_FragCoord.xy / native_draw_viewport`. Updating that viewport allows native finishing to use export supersampling while the Cycles plate stays at the selected output resolution. The native export defaults to 2× per-axis supersampling; `MVM_GPU_EXPORT_SSAA` permits 1–3. This does not turn the plate itself into a higher-resolution Cycles render.

Plate alpha is not used as a general compositing mask. Native geometry supplies coverage. Consequently, mismatched alpha, different geometry or changed camera state cannot be repaired merely by supplying an RGBA plate. Transparent surfaces and overlapping layers deserve explicit visual regression cases in a future port.

The sampled RGB is clamped to a nonnegative value, passed through native fog, multiplied by native exposure and processed by native `toneOut`. In the current ordinary still finish, that follows the existing native display-rendering route. This design preserves scene-linear radiance **until native surface finishing**; it is not a claim that every downstream native effect operates in HDR.

Paint is composited once by coverage: under photographic mode, the native branch calculates fully painted shading where paint exists, and the final plate/native blend applies the paint alpha. Applying alpha in both places would weaken it twice. Shared native turf, blood, colour-wave and white-world treatment then run after the plate replacement.

Scene objects and dropped weapons explicitly suspend plate substitution. Their deferred translucent meshes are remembered so their later draw also stays native. Otherwise a native-only object would incorrectly display the Cycles background pixel that happened to lie behind it.

## 8. Exact native finishing order

[GpuReplayViewport.cs](../../Rendering/Gpu/GpuReplayViewport.cs) routes `CapturePhotographicFrameAsync` through the existing raster-export path with a temporary plate. It does not implement a second copy of the finish stack.

The meaningful order is:

1. Bind the export framebuffer and plate scope; draw native world, players, sky, scene objects and native scene-level content with the captured frame/composition.
2. Draw shot effects and native VFX.
3. Apply the world raster lens pass, including applicable focus and atmosphere/lens behavior.
4. Probe sun visibility using world depth **before** the first-person layer clears that depth.
5. Draw the viewmodel when requested, update sun visibility past it, and draw POV shot, hand and native effects.
6. Apply the viewmodel lens pass when appropriate.
7. Apply composition, measured automatic exposure and Look using the same frame time and sun result; then draw screen effects.
8. Read BGRA pixels, downsample native supersampling to the selected size, and apply output-grid film/grain once.

Cycles DOF must remain disabled for this path. Do not blur the plate and then blur it again with native depth. Likewise, the UI must not apply film after `CapturePhotographicFrameAsync`; that method already includes the output-resolution film pass.

Automatic exposure is measured from the new rendered result. Identical authored settings can produce a different measured EV than the native renderer because material reflectance and illumination have changed. Preserving the effect stack is not a promise of identical pixels or identical auto-exposure numbers.

## 9. What each stage actually owns

| Component | Cycles plate | Native finish | Limitation |
|---|---|---|---|
| Map geometry and supported material channels | Exported and shaded | Provides coverage/depth and surface overlays | Native baked lightmaps are not transported as Cycles illumination |
| Recorded and authored actors | Current posed geometry and materials | Matching actor coverage/depth and native finish | Original face/hair topology remains stylized |
| Available held weapons / first-person model | Exported posed presentation | Matching native presentation and POV effects | No invented substitute when a source model is unavailable |
| Native sky and atmosphere | Physical sky contributes Cycles illumination | Final visible sky, fog and relevant native effects | Cycles sky is not a complete translation of MVM sky/cloud controls |
| Other scene props and dropped weapons | Not generally transported | Drawn through their existing native route | No corresponding Cycles shadows, reflections or occlusion contribution |
| Ability, shot, hand and screen effects | Not transported as complete native systems | Existing native draw paths | No physically coupled emission/scattering in Cycles |
| Paint, blood, turf, colour waves, white world | Not the full authored coating/effect system | Native surface finish | Does not make native coatings participate in Cycles transport |
| DOF, lens, exposure, grading and film | Pinhole ungraded plate | Existing finish stack, respecting authored settings | Different base radiance can change measured exposure/flare response |

The final image can show a native-only effect or prop correctly without that content having existed in Cycles. Document this distinction when reusing the approach. Adding such content to physical light transport requires an exporter implementation and new validation, not just another native overlay flag.

## 10. Outputs, receipts and recovery

Each Studio render uses an owned timestamp/GUID job under `%LOCALAPPDATA%\VALORANT Movie Maker\photographic-work`. An absolute `MVM_PHOTOGRAPHIC_WORK` overrides that root. The job parent stores its ownership marker and exclusive lease; the exporter receives its initially absent `scene` child. The installed script and material-pack locations are resolved relative to the application directory. Source models and the saved project are not rewritten by the export.

The `scene` child contains `scene.gltf`, `scene.bin`, `scene.json`, exported textures, Blender logs and the diagnostic `cycles-base.png` with its receipt, EXR and float sidecar. The selected output folder receives the final PNG, `<final>.photographic.json` and `<final>.render.json`.

The base receipt has schema `mvm-photographic-render-1`. It records completion, actual Blender/device selection, sample budget, dimensions, elapsed time, material changes, lighting, script hash, material-manifest hash, metadata hash and diagnostic-output hash. Native mode adds `nativeFinishRequired`, the plate contract/hash and `cyclesDepthOfField: false`. Its elapsed time begins inside Python before import; it is not the entire UI export-plus-finish duration.

The final receipt has schema `mvm-photographic-finished-1`. It hashes the final PNG, nests the base receipt and records native-finish participation/measurements. Its finish booleans identify the enabled integration path; they do not prove that every effect was enabled, visible or contributed nonzero pixels in that frame. The render report records the frame/project snapshot, evaluated composition, source scene/replay identities, effect switches, final measurements and overall elapsed render time.

The final PNG is written atomically. Its JSON receipt and report are separate writes, so image existence alone is not proof of a completed job. The C# process wrapper checks process exit, PNG signature and receipt completion; the UI then checks native-finish intent, plate validity and plate hash before final output. It does not cryptographically validate every base receipt field. Renderer-side glTF asset checks enforce local paths and existence, not a complete per-file hash manifest for every generated geometry/texture file. Preserve the full job and source provenance when diagnosing a discrepancy.

Cancellation stops only the Blender process owned by the job and awaits its exit; it does not kill unrelated Blender sessions. Export cancellation is checked between work units. Errors retain job logs, annotate the render report and attempt to save `error.txt` in the owned job parent. A failed/cancelled job can leave intermediates for diagnosis. There is no automatic resume from a partially exported or partially rendered job. The ownership marker is completed only after the final native-finished receipt; failed and cancelled jobs retain their distinct state. Cleanup is explicit through the internal storage API, has no UI, and only removes selected owned completed inactive work. Active sessions, unknown/failed/cancelled jobs, reparse content and final-result paths are preserved. See [storage lifecycle and cleanup](../../docs/photographic-storage.md).

## 11. Rules worth carrying to another project

Keep one immutable frame contract across exporters and renderers. State coordinate units, handedness, camera axes and FOV convention in the format itself. Treat topology, alpha and pose agreement as prerequisites for a screen-space material plate.

Keep the external renderer's diagnostic view transform separate from the raw interchange. Use explicit working-space and row-order metadata, preserve HDR, reject non-finite values, and test these properties using synthetic colours above one. A visually plausible PNG cannot establish that a linear transport is correct.

Keep native effects in their established finish stack when their reconstruction would otherwise be incomplete. Assign exactly one owner to DOF, display transformation and grain. Reuse the actual export path, including depth/sun probing and readback order, rather than reproducing it approximately in a new button handler.

Use scoped renderer resources and owned subprocesses. Snapshot UI-owned data before moving work to another thread. Report preparation separately from sampling. Require final-stage receipts and a small rendered comparison in addition to CPU contract checks.

The current implementation leaves movie sequencing, persistent cross-job caches, full native-light/prop/VFX transport, transparent compositing deliverables, HDR final export and complete native shader parity for future work. Those are separate engineering projects. Their absence should remain explicit when the still workflow is reused.
