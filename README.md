# VALORANT-MVM

Windows replay cinematic editor with camera paths, bone-attached cameras, shot editing and image/video export. This source snapshot combines the preserved integration desktop with the tested R4 camera and rendering/export reliability changes.

## Build

Install the .NET 10 SDK on Windows. From this repository, run:

```powershell
./scripts/Invoke-Checked.ps1 -Mode DesktopBuild -Attempt desktop-1
./scripts/Invoke-Checked.ps1 -Mode TestBuild -Attempt tests-1
./scripts/Invoke-Checked.ps1 -Mode Bone -Attempt bone-1
```

The guarded build restores SharpGLTF.Core 1.0.6 and OpenTK.GLWpfControl 4.3.6 from NuGet. Build output is `desktop/bin/Release/net10.0-windows/VALORANT-MVM-Dolly-Trial.exe`. No game assets, replays, native library binaries or export results are included. Building source does not make a usable replay bundle by itself: see [runtime setup](docs/RUNTIME.md).

An existing offline NuGet cache can be supplied through a local configuration with `-NuGetConfig path/to/offline.config`. Keep machine-specific configuration outside Git. Timing and media regressions are also available with modes `TimingBuild`, `Timing`, `MediaBuild` and `Media`, each using a fresh attempt name.

The wrappers retain the existing 800 MiB host admission / 400 MiB running floors. The desktop compiler uses a 1 GiB managed heap, 1536 MiB working-set cap and 2 GiB private cap; focused tests use 128 MiB / 256 MiB / 512 MiB. They stop their own child processes on pressure and never close unrelated applications. Builds are serial; .NET certificate generation and telemetry are disabled.

## Bone cameras

In Studio select **Shot camera**, select a campath in the left outliner, then open **Camera > Bone camera** on the right. Select a recorded character and an actual rig bone, edit centimetre/degree offsets, and click **Apply / follow**. **Follow bone rotation** switches between position-only and position/orientation following. Scrub, save/reopen, and enable Follow campath to preview the attachment. Detach and undo/redo preserve ordinary keys. Preview, export and audio sample the same replay-time pose. Missing targets use the authored fallback.

## Validation and limits

The sealed development R4 build passed with zero warnings/errors and 142 synthetic integration checks, including persistence, scrubbing, UI controls, missing targets, audio sampling and two 320x240 authored-geometry PNG exports. The portable test harness reports the historical binary parity comparison as skipped unless `MVM_R3_BASELINE` points to the retained, hash-pinned R3 assembly; no historical binaries are uploaded.

Full real replay rig/animation-graph acceptance and the original large black-frame scene remain unverified under current RAM limits. Tiny GPU resolve/export checks do not establish that the original scene is fixed. No game launch or live-game process access is required by these bounded tests.

See [source provenance](docs/PROVENANCE.md) and [runtime setup](docs/RUNTIME.md). This is a source-only initial snapshot: previous local owner branches, integration edits, test packages and history are preserved separately.
