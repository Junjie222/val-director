> [!CAUTION]
> **Not ready for everyday use.** This is an early test version. Expect bugs, missing abilities and slow moments. [Read more](#status)

<h1 align="center">Valorant Director</h1>

<p align="center"><b>A cinematic studio for your own VALORANT replays.</b><br>
Fly a camera through the match, key a path, set the light and the look, and render path-traced frames or video.</p>

<p align="center">
  <img src="https://img.shields.io/badge/status-alpha-orange.svg" alt="Status: alpha">
  <img src="https://img.shields.io/badge/platform-Windows_x64-blue.svg" alt="Platform: Windows x64">
  <img src="https://img.shields.io/badge/.NET-10-512BD4.svg" alt=".NET 10">
  <img src="https://img.shields.io/badge/renderer-OpenGL_4.6_path_tracer-8A2BE2.svg" alt="Renderer: OpenGL 4.6 path tracer">
  <img src="https://img.shields.io/badge/license-MIT-green.svg" alt="License: MIT">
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
  <tr>
    <td colspan="2"><img src="assets/media/white-fall.jpg" width="100%" alt="A player falling beside a dropped sniper rifle in an all-white scene, with a blurred reflection below"></td>
  </tr>
</table>

<sub>Rendered from recorded matches. Positions, aim and timing come from the replay; the camera is keyed in the Studio.</sub>

## The Studio

<p align="center">
  <img src="assets/screenshots/studio.png" width="100%" alt="The Valorant Director Studio: cameras, keys and players on the left, the viewport in the middle, tabbed properties on the right, and the match timeline with rounds, kills and deaths along the bottom">
</p>

Everything happens in one window. Cameras, keys, players and scene objects sit on the left, the viewport in the middle, and the properties on the right, under Camera, Look, World, Objects, Skins, Overlays and Sound. The top bar holds search, camera playback, the viewport shading modes (Wireframe, Solid, Material, Lit and Rendered) and Render. Along the bottom, the timeline shows rounds, kills, deaths and camera keys so you can find a moment and frame it without leaving the Studio.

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
- Your own VALORANT installation. Maps, agents, guns, skins, ability effects and sounds are read from its files while the game is closed.
- Your own replay, a `.vrf` file saved by the game.
- 16 GB of memory is what development uses. Preparing a map needs 15 GB of free disk space and can take hours.

No game files, maps, agents, sounds or replays are included in this repository or in a download.

## Download

The first public alpha is [0.1.0-alpha.1](https://github.com/Junjie222/val-director/releases/tag/v0.1.0-alpha.1) for Windows x64. The zip is self-contained: it carries its own .NET 10 runtime, Python, the replay preparation tools and the map tools. See the [release notes](docs/release-notes-prealpha.md) for the full list of supported patches and known limitations.

## First steps

1. Download the release zip and its `.sha256` from [Releases](https://github.com/Junjie222/val-director/releases), check the hash and unzip the whole folder, for example to `C:\Valorant Director`. **Do not use a plain `dotnet build` to open demos:** it builds only the Studio and has no replay tools, so every demo shows **Replay tools missing** or **Not supported yet** until you make a full build with `tools/Build-Release.ps1`. See [CONTRIBUTING.md](CONTRIBUTING.md#release-zip).
2. Open `Valorant-Director.exe`. The release zip carries its own .NET runtime, so nothing has to be installed. A source build made without a private runtime uses `Start Valorant Director.cmd`, which offers to install Microsoft's .NET 10 Desktop Runtime if it is missing.
3. Look at **Setup** on the start screen. It lists what is ready and what is missing on your PC.
4. Choose your replay. Replays in the game's `Demos` folder appear on the start screen by themselves, and **Browse demo** opens one from anywhere else. Director reads the match and shows what it still needs.
5. Close VALORANT and choose **Prepare this match**. It lists the map, the agents and guns, the skins, the abilities and the sounds this PC still lacks, and makes them from your installation. You can pause it and go on later.

A match opens once the agents and guns are made. Without its map it plays on a flat stand-in. In the Studio, **What this match shows** marks every part as exact, best guess or missing.

> [!IMPORTANT]
> **Every demo says “Replay tools missing” or “Not supported yet”?** That is not the replay's game version. A plain source build has no replay tools, so it has not read the file. Use a release zip or make a full release build with `tools/Build-Release.ps1` (see [Building](#building)); the app's **Open Setup** and **Replay tools guide** buttons explain the same thing.

## Updating

There is no automatic updater (**Setup > Look for updates** opens the releases page in your browser). To update:

1. Close Valorant Director and delete the old app folder (for example `C:\Valorant Director`).
2. Download the new release zip and its `.sha256` from [Releases](https://github.com/Junjie222/val-director/releases), check the hash, and unzip it into a fresh folder instead of overwriting the old copy in place.
3. If Windows SmartScreen blocks the new copy or hides **Run anyway**, unblock the zip before extracting (right-click > **Properties** > **Unblock**, or run `Unblock-File Valorant-Director-*.zip` in PowerShell).

Your saved projects (`Documents\VALORANT Movie Maker`) and prepared maps, agents, skins, abilities, sounds and replays (`%LOCALAPPDATA%\VALORANT Movie Maker`) live outside the app folder and stay safe across updates.

## Maps

**Prepare map** offers Abyss, Ascent, Bind, Breeze, Corrode, Fracture, Haven, Icebox, Lotus, Pearl, Split, Summit and Sunset. The app marks a map as not tested when nobody has recorded a complete run for your version of the game. It still builds it, and adds it only if the map's own checks pass.

## Status

<img src="assets/status/what-works.png" width="100%" alt="8 of 13 maps are tested with a full match, Bind and Breeze are partly done, and Ascent, Fracture and Icebox are not tested. All 30 agents load; 12 of them show every ability object.">

| | |
|---|---|
| **Works today** | The Studio, cameras (camera paths), free and player cameras, scene and look settings, raster preview, path tracing, every export format above. |
| **Partial** | Animation phases, some visual states and effect placements are inferred rather than recorded. Some moving glows of skins and some ability objects are left out; **What this match shows** names them. |
| **In progress** | Replay preparation: the tools that turn your replays into the data the Studio opens. They run from the start screen and are tested with patches 12.08, 12.10, 12.11, 13.00, 13.01, 13.08, 13.09 and 13.11. The 0.1.0-alpha.1 zip includes the replay tools and the map tools that build maps, agents, guns, skins, effects and sounds from an installed game. |

### What does not work yet

- Patches 12.08–13.11 are tested. Replays from a newer patch are tried automatically with the nearest known transform and marked **Not tested with this game version** if they pass every check, or rejected with the patch name if the game's format changed until the decoder is updated. Not every older patch has been tested with a whole match.
- Matches with more than ten players and deathmatch cannot be prepared.
- Shots, hits, reloads, drawn guns, footsteps, skins, abilities, the spike (including beep and charge), kill sounds, agent/ability voice lines and the watched side's announcer get the game's own sounds, made on your PC for the matches you prepare. Matches imported before voice lines were added need to be imported again. Sounds only some players hear and unfound events are left out, and the mix is close to the game's, not the same.
- Many agent abilities are missing or simplified. Materials and light come close to the game but do not match it.
- Player names are not read. Players are shown by agent.
- **Play yourself** needs `val-sim`, which is not out yet. There is no automatic update; **Setup > Look for updates** opens the release page.

Moment effects are authored art; only their timing and positions come from the replay. Full scenes need far more memory than the tests; development runs on a 16 GB machine.

## Offline and local only

Valorant Director works offline on local files. It never launches the game, never injects into or reads from the game process, and never connects to the game or its services. The Studio makes no network connections of its own. A source build's `Start Valorant Director.cmd` downloads Microsoft's .NET runtime if you agree to it, the release zip carries its own runtime, and **Setup > Look for updates** opens the release page in your browser. Apart from the images and clips in [`assets`](assets), this repository ships no game assets, replays or replay-derived data; you bring your own, prepared from your own install.

## Blender

If you'd rather work in Blender, see the sister project [Valorant Blender](https://github.com/Junjie222/val-blender) — it imports replays into Blender with moving players, cameras, skins, abilities, and map lighting using data prepared by Valorant Director. Valorant Director can also export its camera as a Blender script.

## Building

You need Windows x64, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and a GPU with OpenGL 4.6 (path tracing also needs `GL_ARB_bindless_texture`).

```powershell
dotnet build ValorantDirector.csproj -c Release
```

That plain build is only for working on the Studio interface. It **cannot read or open any replay**: it has no replay tools, so every demo is shown as needing replay tools. To build the app the way users get it (with the replay tools and map tools), build the exporters (with `-Animation`, which requires the Visual Studio C++ Build Tools to compile the native animation decoder) and then a full release zip:

```powershell
./tools/Build-Exporters.ps1 -OutputDirectory .local/release/exporters -Animation
./tools/Build-Release.ps1 -OutputDirectory .local/release/full -Exporters .local/release/exporters
```

Unzip `.local/release/full/Valorant-Director-*-win-x64.zip`, then run `Valorant-Director.exe` inside it. A release built without `-Exporters` or `-MapTools` includes replay tools but no map tools, so it can read a demo only after maps and agents exist on the PC. The 0.1.0-alpha.1 release includes both replay tools and map tools.

The plain build output is `bin/Release/net10.0-windows/Valorant-Director.exe`. H.264 movies, PNG and EXR sequences need nothing extra. H.265, ProRes and videos on in-world screens need an `ffmpeg.exe` with those encoders: choose it under Setup on the start screen, or have it on `PATH`. Without prepared data the build starts but has no match to open (see [What does not work yet](#what-does-not-work-yet)).

Data layout, Python details and the test runners are in [CONTRIBUTING.md](CONTRIBUTING.md).

## Licence

Valorant Director is licensed under the MIT License. See [LICENSE](LICENSE). Copyright (c) 2026 Junjie222. Project-owned source is covered by this licence. Vendored dependencies retain their own licences and notices.

Third-party packages and published methods are credited in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Valorant Director was created under Riot Games' "Legal Jibber Jabber" policy using assets owned by Riot Games. Riot Games does not endorse or sponsor this project. It is an independent project and is not affiliated with Riot Games.
