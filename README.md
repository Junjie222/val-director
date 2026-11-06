<p align="center">
  <img src="assets/banner.svg" alt="VALORANT-MVM: demo → cinematic" width="100%">
</p>

<p align="center">
  <img src="https://img.shields.io/badge/status-source_preview-orange.svg" alt="Status: source preview">
  <img src="https://img.shields.io/badge/platform-Windows_x64-blue.svg" alt="Platform: Windows x64">
  <img src="https://img.shields.io/badge/.NET-10-512BD4.svg" alt=".NET 10">
  <img src="https://img.shields.io/badge/renderer-OpenGL_4.6_path_tracer-8A2BE2.svg" alt="Renderer: OpenGL 4.6 path tracer">
  <img src="https://img.shields.io/badge/license-GPL--3.0--or--later-green.svg" alt="License: GPL-3.0-or-later">
</p>

<p align="center"><b>A cinematic studio for your own VALORANT replays.</b><br>
Fly a camera through the match, key a path, set the light and the look, and render path-traced frames or video.</p>

<p align="center">
  <img src="assets/screenshots/haven-garden.jpg" width="100%" alt="A sunlit garden on Haven with a blossoming tree, path-traced in VALORANT-MVM">
</p>

> [!IMPORTANT]
> **This is a developer source preview, not a release.** The app draws everything from VALORANT data exported from your own game install and from your own replays. The tools that export that data and prepare replays are not in this repository yet, so the app builds on any Windows x64 machine but cannot open a match on another PC. A runnable release, with the preparation pipeline, is the next milestone.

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

<sub>Path-traced from a recorded Haven match; every pose and position comes from the replay. The Studio is shown on Pearl. Images are from a development build with locally prepared data.</sub>

## Features

- **Camera paths.** Key a path while the replay plays, fly it with a free camera, choose the motion between keys, and keep it in saved projects with undo and redo. Keybinds are rebindable.
- **Player and bone cameras.** Watch any player's first-person view with optional smoothing, or lock the camera to a bone of a player's rig, such as the head or a hand, with your own offset.
- **The whole match.** Every player is reconstructed from the recording with their agent, weapon and first-person arms, plus ability effects where they have been mapped. The timeline marks rounds, kills and deaths, and a Moments panel lists every kill to jump to.
- **Light, weather and look.** The map's own sun, sky and baked lighting, or your own sun and fog; clouds, rain and wet surfaces; light shafts, depth of field, lens flare, eye adaptation, colour and lens presets. Scene and look settings can be keyed over time.
- **Scene objects.** Place props and lights in the map.
- **Moment effects.** Optional authored effects tied to recorded kills and deaths, such as colour waves and flower blooms.
- **Time.** Speed ramps from 0.01× to 4× for slow motion, and frozen moments that hold the replay still while the camera orbits.
- **Rendering.** A fast OpenGL raster preview, and a GPU path tracer with adaptive sampling and denoising for final frames, also live in the viewport.
- **Export.** PNG (8/16-bit) and half-float OpenEXR sequences; MP4 (H.264, H.265 10-bit) and QuickTime ProRes through FFmpeg with replay or attached audio; render passes (beauty, depth, normal, matte per layer); camera data as CSV plus Blender and After Effects scripts. Up to 3840 × 2160 and 1–1000 fps.

## Where the source is

All of the app is in [`src/ValorantMvm`](src/ValorantMvm), a single WPF project for .NET 10, grouped by feature:

| Folder | What's in it |
| --- | --- |
| [`App`](src/ValorantMvm/App) | Startup, the Home screen and demo discovery, older standalone windows (`App.xaml` and the diagnostics theme stay at the project root, where WPF resolves them) |
| [`Studio`](src/ValorantMvm/Studio) | The editor: outliner and properties panels, timeline, overlays, keybinds, render dialog |
| [`Camera`](src/ValorantMvm/Camera) | Camera paths and keys, free-camera navigation, bone cameras, scene keys |
| [`Replay`](src/ValorantMvm/Replay) | Loading prepared replays: match data, rounds and moments, recorded players, weapons and deaths |
| [`Characters`](src/ValorantMvm/Characters) | Agent bodies, first-person viewmodels, animation, recoil, cosmetics and character materials |
| [`Effects`](src/ValorantMvm/Effects) | Abilities and native VFX, smokes, muzzle flashes, hits and impacts, moment effects |
| [`Scene`](src/ValorantMvm/Scene) | The map scene, scene objects, recovered lighting, fog, sky and atmosphere, look settings |
| [`Rendering`](src/ValorantMvm/Rendering) | Frame rendering, render passes and settings; [`Gpu`](src/ValorantMvm/Rendering/Gpu) holds the OpenGL raster renderer and the path tracer |
| [`Export`](src/ValorantMvm/Export) | PNG/EXR sequences, video, time curves and camera-data export |
| [`Audio`](src/ValorantMvm/Audio) | Replay audio, attached audio and mixing |
| [`Projects`](src/ValorantMvm/Projects) | Project files, saved scenes, built-in presets and data packs |
| [`Verification`](src/ValorantMvm/Verification) | Built-in self-checks used during development; most need prepared data and a GPU. The runners in [`tests`](tests) need neither. |

[`tests`](tests) holds the bone-camera, timing and media test runners, and [`assets`](assets) the images on this page.

## Building

You need Windows x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Packages restore from nuget.org.

```powershell
dotnet build src/ValorantMvm/ValorantMvm.csproj -c Release
```

The app is `src/ValorantMvm/bin/Release/net10.0-windows/Valorant-MVM.exe`. The renderer needs an OpenGL 4.6 GPU; path tracing also needs `GL_ARB_bindless_texture`.

Movie export needs FFmpeg, which is not bundled: put `ffmpeg.exe` on `PATH` or in a `media` folder next to the app. PNG and EXR sequences need nothing extra.

The Studio needs no Python: it matches a replay to its prepared pack by SHA-256. Only the older project window reads replay headers, through a small standard-library Python script in `src/ValorantMvm/tools`. For that it looks for Python 3.11 to 3.14 in `%LOCALAPPDATA%\Programs\Python` and `Program Files`, then for `python.exe` on `PATH` (the Microsoft Store alias is skipped).

### Data

On its own, the build starts but has no match to open. It reads data prepared from your own install and replays: data folders next to the app, plus per-replay, map and agent packs in a `packs` folder next to the app or under the folders listed in `MVM_DATA_ROOTS` (separated by `;`). Pack files are hash-checked when they load. The tools that write this data are not published yet.

### Tests

The three test runners use small synthetic fixtures and need no game data or GPU. The media checks also need `ffmpeg.exe` and `ffprobe.exe` (with libx264, libx265 and prores_ks) in the same folder on `PATH`. Build the app first, then each runner, and give each run an output path that does not exist yet:

```powershell
dotnet build tests/BoneIntegration/BoneIntegration.csproj -c Release
dotnet build tests/Timing/Timing.csproj -c Release
dotnet build tests/MediaChecks/MediaChecks.csproj -c Release

$dll = (Resolve-Path src/ValorantMvm/bin/Release/net10.0-windows/Valorant-MVM.dll).Path
$sha = (Get-FileHash $dll -Algorithm SHA256).Hash.ToLowerInvariant()
New-Item -ItemType Directory test-results/bone | Out-Null
dotnet tests/BoneIntegration/bin/Release/net10.0-windows/BoneIntegration.dll cpu $dll $sha test-results/bone/tests.json
dotnet tests/Timing/bin/Release/net10.0-windows/Timing.dll $dll test-results/timing
dotnet tests/MediaChecks/bin/Release/net10.0-windows/MediaChecks.dll $dll test-results/media
```

Each runner exits with 0 when every check passes. `test-results/` is ignored by git.

## Status and known limits

- Players, weapons and abilities are reconstructed from recorded data where it exists. Some animation phases, visual states and effect placements are inferred, and this is not a complete native reconstruction of the match.
- Some presentation (cosmetics and several agents' ability effects) is currently tied to the development replays by hash and is not yet general; on other replays those parts are skipped.
- Moment effects are authored art; only their timing and positions come from the replay.
- Full scenes need much more memory than the tests; development runs on a 16 GB machine.
- Replay preparation and data export are not included yet (see above).

## Offline and local only

Valorant-MVM works offline on local files. It never launches the game, never injects into or reads from the game process, and never connects to the game or its services. Apart from the screenshots in [`assets/screenshots`](assets/screenshots), this repository ships no game assets, replays or replay-derived data; you bring your own, prepared from your own install.

## Related

VALORANT-BLENDER is the sister project for Blender users. It imports the same prepared replays into Blender, so you can light, frame and render there.

## Licence

Valorant-MVM is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version. See [LICENSE](LICENSE). Copyright (C) 2026 Junjie222. Every file in `src/` and `tests/` is covered by this licence.

Third-party packages and published methods are credited in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Valorant-MVM was created under Riot Games' "Legal Jibber Jabber" policy using assets owned by Riot Games. Riot Games does not endorse or sponsor this project.
