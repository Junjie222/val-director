<h1 align="center">Valorant Director</h1>

<p align="center"><b>A cinematic studio for your own VALORANT replays.</b><br>
Fly a camera through the match, key a path, set the light and the look, and render path-traced frames or video.</p>

<p align="center">
  <img src="https://img.shields.io/badge/status-source_preview-orange.svg" alt="Status: source preview">
  <img src="https://img.shields.io/badge/platform-Windows_x64-blue.svg" alt="Platform: Windows x64">
  <img src="https://img.shields.io/badge/.NET-10-512BD4.svg" alt=".NET 10">
  <img src="https://img.shields.io/badge/renderer-OpenGL_4.6_path_tracer-8A2BE2.svg" alt="Renderer: OpenGL 4.6 path tracer">
  <img src="https://img.shields.io/badge/license-GPL--3.0--or--later-green.svg" alt="License: GPL-3.0-or-later">
</p>

<p align="center">
  <img src="assets/media/pearl-tracking.webp" width="100%" alt="Low tracking shot following Reyna across Pearl, rendered in Valorant Director">
</p>

## What it is

VALORANT's own replays let you watch a match back. Valorant Director turns a recorded match into a 3D scene you direct: a free camera anywhere in the map, keyframed camera paths, your own sun, fog and lens, slow motion and frozen moments, and offline path-traced renders at up to 4K and 1000 fps, with render passes and camera data for your editor. It is made for frag movies, montages and cinematics.

## Rendered in Valorant Director

For stills, **Render > Quality > Photographic / realistic still** combines reworked Cycles materials with Valorant Director's authored lighting, atmosphere, lens effects and Look. The [Photographic quality handbook](tools/photographic/README.md) covers its style, setup, material recipe, architecture, validation and reuse in other projects. Blender and a separate local material pack are required; the source geometry stays recognizable.

<table>
  <tr>
    <td width="50%"><img src="assets/media/pearl-first-person.webp" width="100%" alt="First-person view on Pearl as an enemy runs into the corridor"></td>
    <td width="50%"><img src="assets/media/haven-first-person.webp" width="100%" alt="First-person walk out of a fog-filled alley into sunlight on Haven"></td>
  </tr>
  <tr>
    <td width="50%"><img src="assets/media/haven-reyna.jpg" width="100%" alt="Reyna running through a sunlit courtyard on Haven"></td>
    <td width="50%"><img src="assets/media/sheriff-duel.jpg" width="100%" alt="Two players aiming pistols, shot from a low angle against a pale sky"></td>
  </tr>
</table>

<sub>Rendered from recorded matches. Positions, aim and timing come from the replay; the camera is keyed in the Studio.</sub>

## The Studio

<p align="center">
  <img src="assets/screenshots/studio.png" width="100%" alt="The Valorant Director Studio: campath keys on the left, the shot camera viewport in the middle, Scene properties on the right, and the match timeline with every player, rounds, kills and deaths along the bottom">
</p>

Everything happens in one window. Campaths and scene objects sit on the left, the viewport in the middle, and the properties on the right, under Camera, Look, World, Objects, Skins and Overlays. Along the bottom, the timeline shows every player, round and death in the match, so you can find a moment and frame it without leaving the Studio.

<table>
  <tr>
    <td width="33%"><img src="assets/screenshots/viewport-solid.png" width="100%" alt="Gekko's recorded first-person camera on Pearl in Solid viewport shading: untextured grey geometry"></td>
    <td width="33%"><img src="assets/screenshots/viewport-material.webp" width="100%" alt="The same Pearl frame in Material viewport shading: textures without lighting"></td>
    <td width="33%"><img src="assets/screenshots/viewport-lit.webp" width="100%" alt="The same Pearl frame in Lit viewport shading: textures with the map's lighting and shadows"></td>
  </tr>
  <tr>
    <td align="center"><sub>Solid</sub></td>
    <td align="center"><sub>Material</sub></td>
    <td align="center"><sub>Lit</sub></td>
  </tr>
</table>

<sub>One frame of a recorded player camera in three viewport shading modes. Wireframe and Rendered (live path tracing) are the other two.</sub>

## Features

- **Camera paths.** Key a path while the replay plays, fly it with a free camera, choose the motion between keys, and keep it in saved projects with undo and redo. Keybinds are rebindable.
- **Player and bone cameras.** Watch any player's first-person view with optional smoothing, or lock the camera to a bone of a player's rig, such as the head or a hand, with your own offset.
- **The whole match.** Players are reconstructed from the recording with their agent, weapon and first-person arms, plus ability effects where they have been mapped. The timeline marks rounds, kills and deaths, and a Moments panel lists every kill to jump to.
- **Light, weather and look.** The map's own sun, sky and baked lighting, or your own sun and fog; clouds, rain and wet surfaces; light shafts, depth of field, lens flare, eye adaptation, colour and lens presets. Scene and look settings can be keyed over time.
- **Scene objects.** Place props and lights in the map.
- **Moment effects.** Optional authored effects tied to recorded kills and deaths, such as colour waves and flower blooms.
- **Time.** Speed ramps from 0.01× to 4× for slow motion, and frozen moments that hold the replay still while the camera orbits.
- **Rendering.** A fast OpenGL raster preview, and a GPU path tracer with adaptive sampling and denoising for final frames, also live in the viewport.
- **Export.** PNG (8/16-bit) and half-float OpenEXR sequences; MP4 (H.264 out of the box; H.265 10-bit with FFmpeg) and QuickTime ProRes (with FFmpeg), with an attached audio file, and the gun and footstep sounds of the match once they are prepared; render passes (beauty, depth, normal, matte per layer); camera data as CSV plus Blender and After Effects scripts. Up to 3840 × 2160 and 1–1000 fps.

## What you need

- Windows 10 or 11, 64-bit.
- A graphics card and driver with OpenGL 4.6. Path tracing also needs `GL_ARB_bindless_texture`; without it the Studio still opens and renders in the faster raster mode, and the start screen says so.
- Your own VALORANT installation. Maps are read from its files while the game is closed.
- Your own replay, a `.vrf` file saved by the game.
- 16 GB of memory is what development uses. Preparing a map needs 15 GB of free disk space and can take hours.

No game files, maps, agents, sounds or replays are included in this repository or in a download.

## First steps

1. Get a build. There is no download yet, so [build it from source](#building). A plain build has no map tools and no replay tools; [CONTRIBUTING.md](CONTRIBUTING.md#pre-alpha-candidate-builds) shows how to add them. Steps 4 and 5 need them.
2. Open `Start Valorant Director.cmd`. If Microsoft's .NET 10 Desktop Runtime is missing, it offers to download and install it.
3. Look at **Setup** on the start screen. It lists what is ready and what is missing on your PC.
4. Close VALORANT, choose **Prepare map** and pick the map your replay was played on.
5. Go back to the start screen. Replays in the game's `Demos` folder appear there by themselves, and **Browse demo** opens one from anywhere else. Each replay shows whether it is ready or what it still needs.

On a new PC a replay stops at the last step with "Agent assets needed". [What does not work yet](#what-does-not-work-yet) explains why.

## Maps

**Prepare map** offers Abyss, Ascent, Bind, Breeze, Corrode, Fracture, Haven, Icebox, Lotus, Pearl, Split, Summit and Sunset. The app marks a map as not tested when nobody has recorded a complete run for your version of the game. It still builds it, and adds it only if the map's own checks pass.

## Status

| | |
|---|---|
| **Works today** | The Studio, campaths, free and player cameras, scene and look settings, raster preview, path tracing, every export format above. |
| **Partial** | Animation phases, some visual states and effect placements are inferred rather than recorded. Cosmetics and several agents' ability effects are still tied to the development replays and are skipped on other replays. |
| **In progress** | Replay preparation: the tools that turn your install and your replays into the data the Studio opens. Maps can be prepared from the start screen; agents, weapons and animations cannot yet. |

### What does not work yet

- Agent bodies, first-person arms, weapons and animations have no preparation in the app. The command-line tools in `tools/agentkit`, `tools/animkit` and `tools/povkit` cover parts of it. Until this is done, a replay on a new PC does not open in the Studio.
- Replays are read up to patch 13.11. After a game update, replays from the new patch stay unsupported until the decoder is updated. Not every older patch has been tried with a whole match.
- Only matches with ten players can be prepared. Deathmatch and custom games with fewer players cannot.
- Shots, reloads, drawn guns and footsteps get the sounds of the default guns and agents, made on your PC. Skins, abilities, voices and the announcer have none, and the mix is close to the game's, not the same.
- Many agent abilities are missing or simplified. Materials and light come close to the game but do not match it.
- Player names are not read. Players are shown by agent.

Moment effects are authored art; only their timing and positions come from the replay. Full scenes need far more memory than the tests; development runs on a 16 GB machine.

## Offline and local only

Valorant Director works offline on local files. It never launches the game, never injects into or reads from the game process, and never connects to the game or its services. The Studio makes no network connections of its own. `Start Valorant Director.cmd` downloads Microsoft's .NET runtime if you agree to it, and **Updates** opens the release page in your browser. Apart from the images and clips in [`assets`](assets), this repository ships no game assets, replays or replay-derived data; you bring your own, prepared from your own install.

## Blender

If you'd rather work in Blender, Valorant Blender is in progress. It will load a replay there with the players already moving. It isn't ready yet. For now the Director can export its camera as a Blender script.

## Building

You need Windows x64, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and a GPU with OpenGL 4.6 (path tracing also needs `GL_ARB_bindless_texture`).

```powershell
dotnet build ValorantDirector.csproj -c Release
```

The app is `bin/Release/net10.0-windows/Valorant-Director.exe`. H.264 movies, PNG and EXR sequences need nothing extra. H.265, ProRes and videos on in-world screens need an `ffmpeg.exe` with those encoders: choose it under Setup on the start screen, or have it on `PATH`. Without prepared data the build starts but has no match to open (see [What does not work yet](#what-does-not-work-yet)).

Data layout, Python details and the test runners are in [CONTRIBUTING.md](CONTRIBUTING.md).

## Licence

Valorant Director is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version. See [LICENSE](LICENSE). Copyright (C) 2026 Junjie222. Project-owned source is covered by this licence. Vendored dependencies retain their own licences and notices.

Third-party packages and published methods are credited in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Valorant Director was created under Riot Games' "Legal Jibber Jabber" policy using assets owned by Riot Games. Riot Games does not endorse or sponsor this project. It is an independent project and is not affiliated with Riot Games.
