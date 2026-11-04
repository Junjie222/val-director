<p align="center">
  <img src="assets/banner.svg" alt="VALORANT-MVM: demo → cinematic" width="100%">
</p>

<p align="center">
  <img src="https://img.shields.io/badge/platform-Windows_x64-blue.svg" alt="Platform: Windows x64">
  <img src="https://img.shields.io/badge/.NET-10-512BD4.svg" alt=".NET 10">
  <img src="https://img.shields.io/badge/renderer-OpenGL_4.6_path_tracer-8A2BE2.svg" alt="Renderer: OpenGL 4.6 path tracer">
  <img src="https://img.shields.io/badge/license-not_declared-lightgrey.svg" alt="License: not declared">
</p>

<p align="center"><b>A cinematic studio for your own VALORANT replays.</b><br>
Fly a camera through the match, key a path, set the light and the look, and render path-traced frames or video.</p>

<p align="center">
  <img src="assets/screenshots/haven-garden.jpg" width="100%" alt="A sunlit garden on Haven with a blossoming tree, path-traced in VALORANT-MVM">
</p>

## The Studio

<p align="center">
  <img src="assets/screenshots/studio.png" width="100%" alt="The VALORANT-MVM Studio: campaths and keys on the left, the shot camera viewport with player tags in the middle, Look properties on the right, and the match timeline with every player, rounds and deaths along the bottom">
</p>

Everything happens in one window. Campaths and scene objects sit on the left, the viewport in the middle, and Camera, Scene, Look and Overlays properties on the right. Along the bottom, the timeline shows every player, round and death in the match, so you can find a moment and frame it without leaving the Studio.

## Rendered in VALORANT-MVM

<table>
  <tr>
    <td width="50%"><img src="assets/screenshots/reyna.jpg" width="100%" alt="Reyna standing in a courtyard on Haven"></td>
    <td width="50%"><img src="assets/screenshots/sova.jpg" width="100%" alt="Sova aiming a pistol beside a white wall on Haven"></td>
  </tr>
  <tr>
    <td width="50%"><img src="assets/screenshots/vandal.jpg" width="100%" alt="A player holding a Vandal by a doorway on Haven"></td>
    <td width="50%"><img src="assets/screenshots/jett-pov.jpg" width="100%" alt="Jett's first-person view with her knives out on Haven"></td>
  </tr>
</table>

<sub>Path-traced at 1920×1080, 256 samples, from a recorded Haven match; every pose and position comes from the replay. The Studio is shown on Pearl. All images come from the current development build, which is newer than this source snapshot.</sub>

## Features

- **Camera paths.** Key a path while the replay plays, fly it with a free camera, choose the motion between keys, and keep it all in saved projects with undo and redo.
- **Bone cameras.** Lock the camera to any bone of a player's rig, such as the head or a hand, with your own offset.
- **The whole match.** Every player is reconstructed from the recording, with their agent, weapon and first-person view, plus ability effects and a timeline of rounds, kills and moments.
- **Light and look.** The map's own sun, sky and baked lighting, your own sun and fog, light shafts, depth of field, colour and lens presets, all keyable over time.
- **Rendering.** A fast raster preview, and a path tracer for final frames, live in the viewport too.
- **Export.** 8/16-bit PNG and half-float OpenEXR sequences, render passes, video through FFmpeg, and camera data for other tools.

## Where the source is

All of the app is in [`src/ValorantMvm`](src/ValorantMvm), a single WPF project for .NET 10, grouped by feature:

| Folder | What's in it |
| --- | --- |
| [`App`](src/ValorantMvm/App) | Startup, the Home screen and demo discovery, older standalone windows (`App.xaml` and the diagnostics theme stay at the project root, where WPF resolves them) |
| [`Studio`](src/ValorantMvm/Studio) | The editor: outliner and properties panels, timeline, overlays, keybinds, render dialog |
| [`Camera`](src/ValorantMvm/Camera) | Camera paths and keys, free-camera navigation, bone cameras |
| [`Replay`](src/ValorantMvm/Replay) | Loading prepared replays: match data, rounds and moments, recorded players, weapons and deaths |
| [`Characters`](src/ValorantMvm/Characters) | Agent bodies, first-person viewmodels, animation, recoil, cosmetics and character materials |
| [`Effects`](src/ValorantMvm/Effects) | Abilities and native VFX, smokes, muzzle flashes, hits and impacts |
| [`Scene`](src/ValorantMvm/Scene) | The map scene, scene objects, recovered lighting, fog, sky and atmosphere, look settings |
| [`Rendering`](src/ValorantMvm/Rendering) | Frame rendering, render passes and settings; [`Gpu`](src/ValorantMvm/Rendering/Gpu) holds the OpenGL raster renderer and the path tracer |
| [`Export`](src/ValorantMvm/Export) | PNG/EXR sequences, video and camera-data export |
| [`Audio`](src/ValorantMvm/Audio) | Replay audio, attached audio and mixing |
| [`Projects`](src/ValorantMvm/Projects) | Project files, saved scenes, built-in presets and data packs |
| [`Verification`](src/ValorantMvm/Verification) | Built-in self-checks and diagnostics, run from the command line |

Elsewhere: [`tests`](tests) holds the bone-camera, timing and media test runners, [`scripts`](scripts) the guarded build and test wrapper, and [`assets`](assets) the images on this page.

## Running from source

You need Windows x64, the .NET 10 SDK, and a compatible local replay and asset bundle prepared from your own install. This repository contains source only; there is no packaged release yet.

1. Build:

   ```powershell
   ./scripts/Invoke-Checked.ps1 -Mode DesktopBuild -Attempt desktop-1
   ```

2. Stage your bundle's `source-*`, `playback-data`, `scene-fixtures`, `timeline-fixture` and `media` folders beside the executable, and add a licensed win-x64 GLFW runtime with its notices. Point `MVM_DATA_ROOTS` at your replay/map/agent `packs` folder; it is used alongside the `source-*` folders, not instead of them.
3. Start `src/ValorantMvm/bin/Release/net10.0-windows/VALORANT-MVM-Dolly-Trial.exe` with no arguments to reach Home. Open a replay, create a shot, and start in **Fast** (raster) mode. Use **Save As** for your project and render one small still before a sequence.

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

All three suites pass on this layout: **114 bone-camera**, **15 timing** and **83 media/export** checks, on small fixtures. Bone checks cover persistence, scrubbing both ways, missing targets, follow modes, controls, audio sampling and two 320×240 PNG exports; their pose data is a synthetic fixture, not a full animation graph. Setting `MVM_R3_BASELINE` to the hash-pinned historical R3 DLL (not distributed here) adds a binary comparison, for 142 checks. Media checks run media-only, with external-app checks off.

Use `-NuGetConfig path/to/offline.config` for an offline cache (keep that file out of Git), and `-NoRestore` to reuse restored inputs. Receipts go to the ignored `.local/records`.

</details>

<details>
<summary>Build details and resource limits</summary>

The project restores SharpGLTF.Core 1.0.6 and OpenTK.GLWpfControl 4.3.6 from NuGet and builds with zero warnings.

The build wrappers keep an 800 MiB free-memory floor to start and 400 MiB while running. The desktop compiler is held to a 1 GiB managed heap, 1536 MiB working set and 2 GiB private memory; focused tests to 128/256/512 MiB, and test compilers to a 350 MiB working set. A job stops only its own child processes under pressure. Certificate generation and telemetry are off. Don't lower these limits to force a large scene through.

</details>

<details>
<summary>Status and known limits</summary>

- Players, weapons and abilities are reconstructed from recorded data where it exists. Some animation phases and visual states are inferred, and this is not a complete native match reconstruction.
- Full scenes need much more RAM than the fixture tests. Warming the first-person view before Home can briefly hold about 265 MiB of buffers.
- The original large black-frame scene, the full real rig and animation graph, and normal Studio startup still need user acceptance in this snapshot.
- Replay-native audio and the automatic replay-preparation tools are not included; preparing new recordings from this snapshot is not supported yet. Audio you attach yourself works.
- Clear environment overrides left by earlier builds. After the traced renderer fails to start, use a fresh renderer; switching preview modes does not reset it.

</details>

<details>
<summary>Source provenance</summary>

This snapshot preserves the integration desktop plus the R3 rendering and export reliability changes and R4 bone cameras. All 336 production C#/XAML files match the sealed R4 inputs recorded in `source-manifest.json` byte for byte; only their folders changed when the source was grouped by feature, and the manifest paths follow. The project file replaces machine-specific asset-copying rules with the same NuGet dependencies. Earlier checkouts and their asset-bearing history are kept privately and are not imported here.

</details>

## Related

VALORANT-BLENDER is the sister project for Blender users. It imports the same prepared replays into Blender (today the map and every player's recorded movement and aim), so you can light, frame and render there.

<sub>Game assets and replays are never distributed here; you bring your own. No live-game process access is needed. Not affiliated with or endorsed by Riot Games. VALORANT is a trademark of Riot Games, Inc.</sub>
