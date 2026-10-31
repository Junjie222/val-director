# Cinematic Studio desktop source

This directory contains the current Windows WPF/.NET 10 desktop application.
The executable is `VALORANT-MVM-Dolly-Trial.exe`. Keep its complete staged or
published runtime folder together; native assets, replay packs, FFmpeg and other
runtime data are required alongside the executable.

Current source includes the Pearl and Corrode replay workspaces, camera and scene
editing, scene objects, authored atmosphere, native ability effects, raster and
traced rendering, render passes, and image/sequence export. Read the repository
[README](../../../README.md) for the current package entry point and handoff.
Feature availability is broader than the early playback slice documented below;
reconstruction and rendering limits still apply.

Integration builds use an isolated staging directory with explicitly selected
native resource roots. A source checkout alone does not contain the complete
private runtime assets. Use the recorded build, verification and package evidence
for the selected candidate; source features do not by themselves establish that a
particular packaged binary passed acceptance.

## Historical playback slice

The following notes describe the original limited playback build and retain its
commands and constraints for historical reference. They are not the current
application's launch or replay-support instructions.

Double-click `Valorant-MVM-Replay-BaseMaterial.exe` in the complete publish folder.
The approved dark/gold viewer opens directly to first-person POV at 50.834 seconds,
paused. Use **Play replay**, **Pause**, or its single replay timeline. **Open replay**
accepts the validated owned file. **Camera tools** opens a separate authored-camera
workspace; its timeline is not replay time.

This build supports only replay SHA-256
`a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c`,
build `++Ares-Core+release-13.08`, interval **48.005-53.998 seconds**. Its 768 decoded
movement observations drive camera position/angles. Retained source events drive
ammo and bolt visibility. Seek reconstructs state independently of seek order.
Other replay files and times are refused; there is no live game connection.

The partial B Site scene retains 21 embedded source textures, 22 textured materials,
and the recovered 22-frame paired arms/Compact firing sequence. Its phase starts at
the recorded shot 50.841s for 350ms. Outside that interval, it selects recovered
IdlePose frame 0 for the arms and attaches gun Fire frame 0 through the recovered
weapon socket. This idle-base selection is inferred. It uses direct selection;
no native blend, locomotion additive, or reload transition is available.
This is reconstructed event timing, not recorded bone motion. Ground uses the
recovered stone base texture with tint .6 as an explicitly approximate layer proxy. Eye height/lens are approximate. Full map,
other actors, other body/locomotion/viewmodel states, cosmetics, game shaders/lighting and complete
VFX remain missing. This is not complete match reconstruction.

Windows x64 and the existing .NET 10 Windows Desktop runtime are required. The
separate camera workspace's metadata tools use existing Python 3.12. SharpGLTF.Core
1.0.6 is already cached and its MIT notice is included. No new runtime is installed.
Keep `playback-data`, `sample-project`, and the remaining publish files together.
The source sibling `bundle` is private local replay/scene data and is copied by MSBuild.

From this source directory, using the existing SDK/cache and supplied offline config:

```powershell
dotnet restore ValorantMvm.csproj --configfile ../NuGet.Config -p:NuGetAudit=false
dotnet publish ValorantMvm.csproj -c Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false -o ../publish
```

Diagnostic commands (use a new output path and wait for `dotnet` to exit):

```powershell
dotnet ../publish/Valorant-MVM-Replay-BaseMaterial.dll --verify-replay ../publish/playback-data/owned.vrf ../verification
dotnet ../publish/Valorant-MVM-Replay-BaseMaterial.dll --capture-replay ../publish/playback-data/owned.vrf ../capture
dotnet ../publish/Valorant-MVM-Replay-BaseMaterial.dll --render-replay-sequence ../publish/playback-data/owned.vrf ../frames 24
```

Replay PNG export uses actual replay time and records movement/state provenance in
`proof.json`; existing output is preserved. Camera tools retain the previous camera
authoring/export workflow. Physical mouse/keyboard and native file/folder dialogs have
not been verified in this execution environment.

Base-color texture tint now multiplies decoded linear RGB and re-encodes sRGB,
matching glTF color rules. Alpha handling and existing lighting remain unchanged.
Walking/idle/reload assets and animation-state selection remain incomplete.
