# Reusing Photographic quality in future projects

This guide separates reusable design from Valorant Director integration. Its baseline is code commit `6570a77ce782f5afb20fc44e6f3e3754965291c6`, documented in the [handbook](README.md). It does not describe a published, standalone rendering SDK.

## Choose the integration boundary

| Path | When it fits | What the new project owns |
| --- | --- | --- |
| Hybrid material render plus host finish | The host already owns authored sky, VFX, fog, lens and grading | Snapshot export, exact projection/depth alignment, linear plate import, effect ordering and final receipt |
| Standalone Cycles image | The project has no host renderer or wants Blender to own the whole image | Complete scene representation and all desired atmosphere, effects and lens treatment |

The accepted MVM result uses the first path. Setting `render.nativeFinish` to false or omitting it takes the Python renderer's standalone PNG path, but does not recreate MVM's effects in Blender. Its AgX image uses a different finishing pipeline. A generic glTF render is a starting point rather than a replacement for missing host systems.

## Reusable components and dependencies

| Component | Reusable idea | Host-specific replacement |
| --- | --- | --- |
| [Python renderer](render_scene.py) | Shader construction, metadata validation, local hash checks, device selection, linear plate encoding | Material roles/classification, surface library, light calibration, Blender compatibility |
| [Process controller](../../Rendering/PhotographicRender.cs) | Argument-list launch, owned cancellation, pipe draining, logging and completion checks | Executable discovery, progress UI and packaging |
| [Frame exporter](../../Rendering/PhotographicSceneExport.cs) | Immutable posed snapshot, streamed glTF buffers, units and provenance | Scene graph, animation sampling, camera conventions, visibility and engine materials |
| [Plate reader](../../Rendering/PhotographicPlate.cs) | Strict binary boundary with finite-value and size checks | Working gamut, texture upload, limits and memory policy |
| [GPU integration](../../Rendering/Gpu/GpuPhotographicPlate.cs) | Scoped temporary state, native depth/coverage, surface replacement and cleanup | Host shader, texture slots, transparency and effects |
| [Studio coordinator](../../Studio/StudioPhotographicStill.cs) | One evaluated frame, staged completion and final receipt | Project state, native capture API, job UI and atomic output |

The C# files are coupled to the application and are not drop-in classes for another engine. Extract interfaces around the boundary if creating a shared library. Preserve the repository's license when reusing source; see [LICENSE](../../LICENSE). Game assets and separately licensed material inputs require their own provenance decisions.

## Porting sequence

### 1. Establish the visual contract

Record what must remain recognizable: silhouette, facial proportions, costume colours, logos, map layout, weapon identity and poses. Decide which surfaces may be reinterpreted. Identify effects that must remain host-owned and effects whose shadows or reflections matter. This prevents a technically successful render from replacing the author's intended image.

Keep a reference shot with a face, cloth, metal, a world surface, a cutout edge and meaningful illumination. Add a separate transparency shot when needed. One attractive portrait is not sufficient scene coverage.

### 2. Capture one evaluated frame

Sample time, camera, poses, material overrides, visibility and effect settings once. Copy or freeze worker payloads. In WPF, capture original-identity material metadata before cloning, and use detached pixel-only bitmaps for worker PNG encoding. The [pipeline guide](PIPELINE.md) explains why a frozen decoder-backed frame alone was insufficient.

For another engine the requirement is data ownership, not WPF itself. Prevent editor updates from changing a transform during serialization. Do not resample animation after the external render and combine that new pose with an older material plate.

### 3. Lock units, orientation and camera projection

Test a one-metre object and basis axes before tuning shaders. Verify normals under nonuniform transforms, mirrored winding, horizontal versus vertical FOV, camera roll and clip planes. First-person weapons may use a separate projection that needs explicit remapping.

MVM starts in centimetres in a Z-up world, writes glTF coordinates, and reconstructs the intended camera in Blender. Copying those conversions into a metre-based or Y-up host without adapting them will change texture scale, scattering and framing together.

### 4. Preserve material meaning

Give each material a stable source identity and role. Retain supported alpha mode/cutoff, double-sidedness, colour, metalness, roughness and normal information. Treat colour textures as colour and data textures as data. Avoid tinting a second time when imported base-colour pixels already contain a factor.

Adapt name-based classification to the new project; prefer explicit tags when available. Test warm cloth and painted metal against the skin heuristic. A texture filename containing “mask” does not establish a channel layout. See [material contracts](MATERIALS.md).

### 5. Prove the colour transport

Use a tiny image with HDR values, different top/bottom rows and a cutout edge. Confirm the plate is scene-linear, finite, untone-mapped and oriented correctly. Check that the host uses the same camera and dimensions and renders normally after the temporary plate scope exits.

This implementation's working contract is scene-linear Rec.709. Another gamut needs an explicit conversion. “Linear” alone does not specify gamut, alpha association or row order.

### 6. Assign effects to one owner

Record who owns illumination, visible sky, surface coatings, fog, particles, DOF, flare, exposure, tone mapping, grading and film. Apply each once. MVM replaces eligible surface radiance while retaining native geometry depth and coverage, visible sky, and native-only scene content. This is more precise than pasting a finished image over the viewport.

Host-only objects cannot participate in the external renderer's shadows or reflections. If that matters, export those participants or design a separate compositing solution. Merely making them visible in the last pass does not restore light-transport interaction.

### 7. Recalibrate illumination

The current mapping of sun strength to three times authored intensity and sky strength to half authored intensity is an artistic calibration. It is not a universal engine-to-Cycles conversion. Revisit it for the new project's units, exposure, environment maps and materials.

Carry effective source tint and direction. Preserve authored zero sun/sky values. Expose camera fill as an additional artistic light, rather than silently using it as recovered scene lighting. A warm scene does not require an on-screen sun disc; the real light may be outside the view.

### 8. Require final-output acceptance

Require a valid, complete external receipt and linear plate, then require the host finish to complete. Hash the final image independently from the base image. Record dimensions, frame identity, script/material inputs, device and final measurements. A successful child-process exit is not sufficient hybrid-output acceptance.

Write new output files, preserve the original project and stop only the job's owned process on cancellation. Test normal viewport rendering after success and failure before declaring integration complete.

## Current sampling and device profile

These are implementation settings in `configure_scene`, not universal recommendations or additional UI controls.

| Setting | Current value |
| --- | --- |
| UI initial sample budget | 128 |
| Suggested initial material proof | 64–128 samples |
| Accepted sample range | 1–65,536 |
| Python image dimensions | 16–8,192 per axis |
| Denoising | Enabled |
| Adaptive sampling | Enabled, threshold 0.02 |
| Adaptive minimum samples | `min(16, sample_budget)` |
| Total / diffuse / glossy / transmission bounces | 8 / 3 / 4 / 6 |
| Transparent bounces | 12 |
| Indirect sample clamp | 8 |
| Persistent scene data | Disabled |
| Exported random seed | 0; Python defaults to 42 when omitted |
| Automatic device preference | OptiX, then CUDA, otherwise explicitly reported CPU |

The current selector does not select HIP, Metal or oneAPI; that is a limitation of this implementation, not a claim about Blender's capabilities. `--device gpu` fails if this selector finds no supported GPU; `auto` permits CPU fallback. Check the receipt rather than assuming acceleration.

Some C# boundaries permit dimensions larger than the Python renderer accepts. Use the stricter Python bound for the complete pipeline. Limits are not memory guarantees: a 3840 × 2160 float32 RGBA plate alone occupies about 127 MiB before CPU/GPU copies, depth targets, geometry and denoising buffers.

## Measure the whole job

The owner reported faster stills than the prior Cinematic mode. Do not turn that into a fixed speed claim. Different integrators, adaptive stopping, denoising and sample budgets make equal-sample comparisons misleading.

Measure `snapshot/export + import/material setup + device preparation + sampling/denoise + plate I/O + native finish + encoding`. Keep total elapsed time and stage timings. The Python receipt's `seconds` measures its job after the timer starts, including import/setup and output work; MVM records end-to-end time separately.

Each current job gets separate Blender, CUDA, OptiX and Python cache directories and a new background Blender process. Cross-job persistent caching is not implemented. A quick second render does not prove such a cache exists. Record cold/prepared conditions and the actual receipt device; startup can dominate a small proof render even when samples are quick.

## Packaging and clean-machine setup

Treat the host app, compatible Blender installation and material pack as separate dependencies. The project copies `render_scene.py` to output; it does not automatically download Blender or assemble the local/private material pack. Keep license records and hashes beside the pack and avoid machine-specific paths in portable manifests.

Confirm executable discovery, script presence, manifest schema and hashes before a large render. Use only a tiny scene to test CPU fallback. Keep work directories writable and separate from source assets. Archive enough provenance to reproduce a render without committing private game assets, generated scenes, user projects or credentials.

## Future work, not shipped behavior

Potential extensions include explicit material tags, artist-editable character masks, persistent kernels and scenes, tiled/streamed plates, additional GPU backends, richer host-only object transport, geometric face/hair upgrades, render passes and HDR delivery.

Animation requires its own design: temporal noise stability, denoising, motion blur, effect timing, amortized export, resumable frames and sequence manifests. The present still pipeline and per-job process model do not establish a production movie renderer. Verify temporal stability before offering this as a movie quality setting.
