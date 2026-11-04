<p align="center">
  <img src="assets/banner.svg" alt="VALORANT-MVM: demo → cinematic" width="100%">
</p>

![License: not declared](https://img.shields.io/badge/license-not_declared-lightgrey.svg) ![Platform: Windows x64](https://img.shields.io/badge/platform-Windows_x64-blue.svg) ![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)

Turn your own VALORANT replays into cinematic shots. Fly a camera through the match, key a path, attach it to a player's bones, set the look, and render frames or video.

There is no packaged release yet; see [Running from source](#running-from-source).

<table><tr>
  <td width="33%"><img src="assets/screenshots/reyna-ability.jpg" width="100%" alt="Reyna on Haven, reconstructed from a recorded replay during an ability"><br><sub>Reyna during an ability</sub></td>
  <td width="33%"><img src="assets/screenshots/vandal-hold.jpg" width="100%" alt="A player holding a Vandal on Haven, seen from a free shot camera"><br><sub>Vandal from a free camera</sub></td>
  <td width="33%"><img src="assets/screenshots/sova-ability.jpg" width="100%" alt="Sova on Haven, reconstructed from a recorded replay during an ability"><br><sub>Sova during an ability</sub></td>
</tr></table>

<sub>Work in progress: stills of players from a recorded Haven replay, from the current development build. This source snapshot predates some of what they show.</sub>

## What you can do

- **Camera paths.** Key a path while the replay plays, preview it with a free camera, edit keys and interpolation, with undo/redo and saved projects.
- **Bone cameras.** Attach the camera to any bone of a recorded player's rig, with local offsets, following position alone or rotation too.
- **Scene and look.** Scene objects, lights, sun, fog and atmosphere, depth of field and composition, all keyable over time.
- **Replay presentation.** Reconstructed players, weapons and viewmodels, and ability effects from compatible staged data, on a timeline with rounds, moments and loop ranges.
- **Rendering.** A fast raster mode and a path-traced mode, render passes, 8/16-bit PNG and half-float OpenEXR sequences, video through FFmpeg, and camera-data export.

<p align="center">
  <img src="assets/screenshots/timeline-moments-20261023.png" width="100%" alt="The VALORANT-MVM timeline with match rounds, moments and a selected loop range"><br>
  <sub>The timeline: rounds, moments and a loop range.</sub>
</p>

## Bone cameras

<img src="assets/screenshots/bone-camera-controls-r4.png" width="300" align="right" alt="Bone-camera panel with character and bone pickers, position and rotation offsets, follow options and Apply / Detach buttons">

Select **Shot camera**, pick a campath in the outliner, then open **Camera › Bone camera** on the right. Choose a character and one of its rig's bones, enter offsets in centimetres and degrees, and click **Apply / follow**. Turn **Follow bone rotation** off to follow position only. Offsets use the bone's own axes, so move the lens outside the body as needed.

Saving and reopening keeps the attachment. **Follow campath** previews it, **Detach** keeps the ordinary camera keys, and undo/redo covers attachment edits. A missing target falls back to the authored camera. Exports always use the saved attachment.

<br clear="right">

## Running from source

You need Windows x64, the .NET 10 SDK, and a compatible local replay and asset bundle prepared from your own install. This repository contains source only.

1. Build:

   ```powershell
   ./scripts/Invoke-Checked.ps1 -Mode DesktopBuild -Attempt desktop-1
   ```

2. Stage your bundle's `source-*`, `playback-data`, `scene-fixtures`, `timeline-fixture` and `media` folders beside the executable, and add a licensed win-x64 GLFW runtime with its notices. Point `MVM_DATA_ROOTS` at your replay/map/agent `packs` folder; it is used alongside the `source-*` folders, not instead of them.
3. Start `desktop/bin/Release/net10.0-windows/VALORANT-MVM-Dolly-Trial.exe` with no arguments to reach Home. Open a replay, create a shot, and start in **Fast** (raster) mode. Use **Save As** for your project and render one small still before a sequence.

<details>
<summary>Tests</summary>

Run serially, with a fresh attempt name each time:

```powershell
./scripts/Invoke-Checked.ps1 -Mode TestBuild -Attempt bone-build-1
./scripts/Invoke-Checked.ps1 -Mode Bone -Attempt bone-1
./scripts/Invoke-Checked.ps1 -Mode TimingBuild -Attempt timing-build-1
./scripts/Invoke-Checked.ps1 -Mode Timing -Attempt timing-1
./scripts/Invoke-Checked.ps1 -Mode MediaBuild -Attempt media-build-1
./scripts/Invoke-Checked.ps1 -Mode Media -Attempt media-1
```

The suites pass: **142 bone-camera**, **15 timing** and **83 media/export** checks, all on small fixtures. Bone checks cover persistence, scrubbing both ways, missing targets, follow modes, controls, audio sampling and two 320×240 PNG exports. Their pose data is a synthetic fixture, not a full animation graph. The historical R3 binary comparison is skipped unless `MVM_R3_BASELINE` names that hash-pinned DLL, which is not distributed here. Media checks run media-only, with external-app checks off.

Use `-NuGetConfig path/to/offline.config` for an offline cache (keep that file out of Git), and `-NoRestore` to reuse restored inputs. Receipts go to the ignored `.local/records`.

</details>

<details>
<summary>Build details and resource limits</summary>

The project restores SharpGLTF.Core 1.0.6 and OpenTK.GLWpfControl 4.3.6 from NuGet. The latest Release build passed with zero warnings and errors; DLL SHA-256 `8601C222D935A9E003D67AD044C9875D2D1818F68C8C72F863B87DE3D14E365C`.

The build wrappers keep an 800 MiB free-memory floor to start and 400 MiB while running. The desktop compiler is held to a 1 GiB managed heap, 1536 MiB working set and 2 GiB private memory; focused tests to 128/256/512 MiB, and test compilers to a 350 MiB working set. A job stops only its own child processes under pressure. Certificate generation and telemetry are off. Don't lower these limits to force a large scene through.

On the constrained publication host, an offline clean build reached its 240-second cap after markup generation; the following incremental compile passed within the same limit.

</details>

<details>
<summary>Status and known limits</summary>

- Players, weapons and abilities are reconstructed from recorded data where it exists. Some animation phases and visual states are inferred, and this is not a complete native match reconstruction.
- Full scenes need much more RAM than the fixture tests. Warming the first-person view before Home can briefly hold about 265 MiB of buffers.
- The original large black-frame scene, the full real rig and animation graph, and normal Studio startup still need user acceptance.
- Replay-native audio and the automatic replay-preparation tools are not included; preparing new recordings from this snapshot is not supported yet. Audio you attach yourself works.
- Clear environment overrides left by earlier builds. After the traced renderer fails to start, use a fresh renderer; switching preview modes does not reset it.

</details>

<details>
<summary>Source provenance</summary>

This snapshot preserves the integration desktop plus the R3 rendering and export reliability changes and R4 bone cameras. All 336 production C#/XAML files match the sealed R4 inputs recorded in `source-manifest.json`. The project file replaces machine-specific asset-copying rules with the same NuGet dependencies. Earlier checkouts and their asset-bearing history are kept privately and are not imported here.

</details>

## Related

VALORANT-BLENDER is the sister project for Blender users. It imports the same prepared replays into Blender (today the map and every player's recorded movement and aim), so you can light, frame and render there.

<sub>Game assets and replays are never distributed here; you bring your own. No live-game process access is needed. Not affiliated with or endorsed by Riot Games. VALORANT is a trademark of Riot Games, Inc.</sub>
