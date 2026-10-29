# VALORANT-MVM

![Windows x64](https://img.shields.io/badge/platform-Windows%20x64-0078D4) ![License not declared](https://img.shields.io/badge/license-not%20declared-lightgrey) ![CI not configured](https://img.shields.io/badge/CI-not%20configured-lightgrey)

Turn compatible VALORANT replays into cinematic shots with camera paths, bone-attached cameras, scene editing and frame-sequence export.

**Windows source build.** No downloadable release is published here. Build with the .NET 10 SDK, then supply the compatible local runtime assets described in [Setup](docs/RUNTIME.md).

## Get started

```powershell
./scripts/Invoke-Checked.ps1 -Mode DesktopBuild -Attempt desktop-1
```

Keep the staged runtime folder together and start `desktop/bin/Release/net10.0-windows/VALORANT-MVM-Dolly-Trial.exe` with no arguments. Open a compatible replay from Home, create a shot, and begin in Fast/raster mode. A source checkout alone does not contain the replay, map, rig, texture or audio payloads needed to reconstruct a scene. [Build and test instructions](docs/DEVELOPMENT.md).

## Create your shot

- **Camera authoring:** keyframed paths, interpolation, free-camera preview, saved projects, shot editing and undo/redo.
- **Bone cameras:** choose a recorded character and an actual rig bone; edit local position/rotation offsets and follow position alone or bone rotation too. Scrubbing, preview, export and audio share replay-time sampling; missing targets use an authored fallback.
- **Scene and look:** scene objects, lights, atmosphere, depth of field, composition controls and keyed scene settings.
- **Replay presentation:** reconstructed players, weapon/viewmodel states and ability effects from compatible staged data. This is not a claim of complete native match reconstruction.
- **Rendering and export:** raster and traced rendering paths, render-pass controls, 8/16-bit PNG and half-float OpenEXR sequences, video through FFmpeg, and camera-data export.

To attach a camera, select **Shot camera**, choose a campath, then open **Camera > Bone camera** and click **Apply / follow**. [Controls and runtime requirements](docs/RUNTIME.md).

## Current status

The source build and bounded checks pass: **142 bone-camera**, **15 timing** and **83 media/export** checks. These use small fixtures; the original large black-frame scene, full real replay rig/animation graph and normal Studio startup still need user acceptance. Existing POV warmup and full scenes can require substantial RAM. Native replay-audio payloads and automatic preparation tools are not included. [Validation details](docs/VALIDATION.md).

[Setup](docs/RUNTIME.md) | [Development](docs/DEVELOPMENT.md) | [Source provenance](docs/PROVENANCE.md)

Game assets, recordings, native binaries and private machine configuration are excluded. Third-party dependencies retain their own licenses; no repository-wide license has been declared.
