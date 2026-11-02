# VALORANT-MVM

![Windows x64](https://img.shields.io/badge/platform-Windows%20x64-0078D4) ![License not declared](https://img.shields.io/badge/license-not%20declared-lightgrey) ![CI not configured](https://img.shields.io/badge/CI-not%20configured-lightgrey)

Turn compatible VALORANT replays into cinematic shots with camera paths, bone-attached cameras, scene editing and frame-sequence export.

**Prefer working in Blender?** VALORANT-BLENDER is our standalone backend project for that workflow, built around the replay-preparation pipeline used by MVM. The VALORANT-BLENDER repository currently contains project documentation; standalone tooling and the Blender importer are planned.

**Windows source build.** No downloadable release is published here. Use the .NET 10 SDK and a compatible local replay/asset bundle.

<p align="center">
  <img src="assets/screenshots/timeline-moments-20261023.png" width="1100" alt="Actual VALORANT-MVM timeline control showing match rounds, moments and a selected loop range"><br>
  <sub>Actual timeline UI capture, 23 October 2026. The viewport is outside this control capture; this is not R4 full-scene acceptance.</sub>
</p>
<p align="center">
  <img src="assets/screenshots/bone-camera-controls-r4.png" width="330" alt="R4 bone-camera controls with character and head-bone selection, local offsets, rotation following and attach/detach buttons"><br>
  <sub>Actual R4 bone-camera panel from the bounded offscreen UI fixture, 29 October 2026. Full Studio theming is not shown.</sub>
</p>

## Get started

1. On Windows x64 with the .NET 10 SDK, build the source:

   ```powershell
   ./scripts/Invoke-Checked.ps1 -Mode DesktopBuild -Attempt desktop-1
   ```

2. Keep the runtime folder together. Stage the compatible `source-*`, `playback-data`, `scene-fixtures`, `timeline-fixture` and `media` folders beside the executable as required by your bundle. Supply the matching licensed win-x64 GLFW runtime and its notices. Set `MVM_DATA_ROOTS` to your compatible replay/map/agent `packs` directory; it does not replace the loose `source-*` inputs. This repository does not include or download the game payloads or recordings.
3. Start `desktop/bin/Release/net10.0-windows/VALORANT-MVM-Dolly-Trial.exe` with no arguments for Home. Open a compatible replay, create a shot, and begin in **Fast/raster** mode. Use **Save As** for your test project and try one small still before a sequence.

## Create your shot

- **Camera authoring:** keyframed paths, interpolation, free-camera preview, saved projects, shot editing and undo/redo.
- **Bone cameras:** choose a recorded character and an actual rig bone; edit local position/rotation offsets and follow position alone or bone rotation too. Scrubbing, preview, export and audio share replay-time sampling; missing targets use an authored fallback.
- **Scene and look:** scene objects, lights, atmosphere, depth of field, composition controls and keyed scene settings.
- **Replay presentation:** reconstructed players, weapon/viewmodel states and ability effects from compatible staged data, with timeline rounds, moments and loop ranges. This is not a claim of complete native match reconstruction.
- **Rendering and export:** raster and traced rendering paths, render-pass controls, 8/16-bit PNG and half-float OpenEXR sequences, video through FFmpeg, and camera-data export. Video requires a compatible FFmpeg runtime.

## Bone cameras

Select **Shot camera**, choose a campath in the left outliner, then open **Camera > Bone camera** on the right. Choose a character and a bone from that rig's actual names, enter centimetre/degree offsets, and click **Apply / follow**. Turn **Follow bone rotation** off for position-only following. Position offsets use the bone's rigid local axes in both modes; move the lens outside the body geometry as needed.

Save/reopen preserves the settings; enable **Follow campath** to preview a saved attachment. **Detach** retains ordinary camera keys, and undo/redo preserves attachment edits. Invalid or absent targets use the authored fallback. Empty and single-key attachments work in Studio preview, stills and work-area renders; the older campath-only export still requires two temporal keys. Export uses the saved attachment even while manual preview has Follow campath disabled.

## Current status

The source build and bounded checks pass: **142 bone-camera**, **15 timing** and **83 media/export** checks. These use small fixtures. The original large black-frame scene, full real replay rig/animation graph and normal Studio startup still need user acceptance. The screenshots above show the actual timeline control and R4 bone-camera fixture, not a new full-scene acceptance run.

POV warmup before Home can temporarily hold about 265 MiB of buffers before metadata and rigs; full scenes need substantially more RAM. Native replay-audio payloads and automatic preparation tools are not included. Preparing new recordings is not claimed ready. Clear legacy/startup-scene/export environment overrides left by earlier builds. After failed traced-renderer initialization, use a fresh renderer/context; toggling preview modes alone is not a retry reset.

<details>
<summary>Build, tests and resource limits</summary>

The portable project restores SharpGLTF.Core 1.0.6 and OpenTK.GLWpfControl 4.3.6 from NuGet. The latest portable Release build passed with zero warnings/errors. DLL SHA-256: `8601C222D935A9E003D67AD044C9875D2D1818F68C8C72F863B87DE3D14E365C`.

Run the included tests serially, with a fresh attempt name for each invocation:

```powershell
./scripts/Invoke-Checked.ps1 -Mode TestBuild -Attempt bone-build-1
./scripts/Invoke-Checked.ps1 -Mode Bone -Attempt bone-1
./scripts/Invoke-Checked.ps1 -Mode TimingBuild -Attempt timing-build-1
./scripts/Invoke-Checked.ps1 -Mode Timing -Attempt timing-1
./scripts/Invoke-Checked.ps1 -Mode MediaBuild -Attempt media-build-1
./scripts/Invoke-Checked.ps1 -Mode Media -Attempt media-1
```

Use `-NuGetConfig path/to/offline.config` for an existing offline cache; keep that machine-specific file outside Git. After restore, `-NoRestore` can reuse restored inputs. Receipts go to ignored `.local/records`. On the constrained publication host, an offline build completed markup generation but reached the 240-second cap; the final incremental compile passed within the unchanged limit. This is not a claim that a clean build completed in one guarded attempt.

The wrappers preserve an 800 MiB admission floor and 400 MiB running floor. The desktop compiler retains a 1 GiB managed heap, 1536 MiB working cap and 2 GiB private cap; focused tests retain 128/256/512 MiB respectively, and test compilers a 350 MiB working cap. Jobs stop only their own children on pressure. Certificate generation and telemetry are disabled. Do not lower the guards to force a large scene through.

Bone checks cover settings persistence, forward/backward scrubbing, missing targets, follow modes, controls, audio sampling and two 320x240 authored-geometry PNG exports. The pose fixture uses a synthetic track/cache, not a full real animation graph. The historical R3 binary comparison is explicitly skipped unless `MVM_R3_BASELINE` names the independently retained, hash-pinned R3 DLL. All 142 checks passed with it supplied during publication validation. No historical binary is distributed here. Media checks use media-only scope with external-app checks disabled.

</details>

<details>
<summary>Source provenance and asset requirements</summary>

This source snapshot preserves the integration desktop plus the R3 rendering/export reliability changes and R4 bone cameras. All 336 production C#/XAML files match the sealed R4 inputs recorded in `source-manifest.json`. The portable project replaces machine-specific asset-copying rules with the same NuGet dependencies. Original owner/integration checkouts, their uncommitted work, earlier candidates and the assembled local R4 package are preserved separately; their asset-bearing Git history is not imported.

Compatible rigs, textures, animation data, replay/map packs, media tools and native dependencies must be staged locally. Replay-native audio needs compatible `source-native-audio` data, absent from the assembled R4 test package. User-attached audio is separate. No live-game process access is needed for the bounded fixture tests.

Game payloads, recordings, native binaries, caches, private machine configuration and raw test logs are excluded from Git. The two README images are inspected, unmodified project UI captures; they do not distribute the underlying assets or claim that the original black-frame case is solved. Third-party dependencies retain their own licenses. No repository-wide license has been declared.

</details>
