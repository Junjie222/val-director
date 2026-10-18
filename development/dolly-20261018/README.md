# Dolly pass (2026-10-18)

User feedback round after testing the Studio build. The goals were a start screen with project files, -style campaths, no "replay windows", Shot/Player camera tabs, player switching, kills and deaths on the timeline, the crosshair, obvious render progress and faster startup.

- **Contract:** `DESIGN.md`. Its interfaces, file ownership and rules governed 7 component builds in isolated `work-<key>/desktop` copies.
- **Research:** `research/` holds 9 reports from parallel read-only investigations, in `research/all.json` plus a topic folder per report.
- **Integrated source:** `build/desktop` (AssemblyName `VALORANT-MVM-Dolly-Trial`), published to `build/published`.
- **Package:** `../VALORANT-MVM-Cinematic-Handoff-20261018-Dolly`. It is built from the Studio package, which is left unchanged.

## Components
| key | what | check |
|---|---|---|
| match | `tools-match/build_match_data.py` → `source-match/` (players, rounds, 70 kills, POV bands, tracks, gunfire), `MatchData`, `ReplayClip.SeekWorld/SeekPov`, `PlayerTagsOverlay` | `--verify-match-data` 139 |
| startup | parallel/pixel-identical GLB import, leaf conversion, actor load; `MVM_STARTUP_LEGACY=1` | `--verify-startup` |
| loader | `LoaderWindow`/`LoaderLaunch` (own STA thread, VALORANT-minimal), `CineProject` store | `--verify-cine-project` 101, `--capture-loader` |
| keys | `Keybinds` (Dolly defaults; M3 key, Space/Ctrl, Z/C + Q/E tilt, Backspace stop), `KeybindsDialog` | `--verify-keybinds` 110 |
| timeline | `SequencerTimeline` rows (rounds, kills, players, coverage, keys), `PlayersStrip`, `TimelineFeed` | `--verify-timeline` 68 |
| overlays | `CrosshairOverlay`/`CrosshairRaster`, `RenderProgressOverlay`, `CameraTabs` | `--verify-overlays` 110 |
| shots | Spline interpolation, `CinematicShotEditor` (campaths, undo/redo, export), take v2 | `--verify-shot-editor` 93 + gpu 7 |

The integration lives in `StudioWindow.cs`, which holds `StudioWindow`, `StudioLauncher` and `StudioStartup`, plus `DollyVerification` (40 checks) and `StudioStartupVerification` (11). `NativeStageWindow` is kept for the legacy checks and static scenes; `MVM_LEGACY_VIEWER=1` opens it.

## Reviews
- An adversarial integration review over 4 lenses confirmed 25 issues (`integration-review.json`). All the majors were fixed.
- A separate fix-verification workflow then checked each fix and found smaller leftovers. Those were fixed in turn. Two items are deferred and documented in START HERE:
  - the tracer BVH is still built on the UI thread on the first trace (about 5 s);
  - player-camera playback with the weapon is about 13–19 fps (viewmodel pose cache).

## Evidence
`regression-r3/` runs on the final DLL `11bbc833…`. It passes:
- the start-up flow (11) and studio (40) checks, plus every component check above;
- camera workflow 3/3 + path-traced, 32 checks each, and old studio 20;
- AK 78, second actor, WallPanelA, volume A/B and playback measure.

It also has POV renders. The recording player's view at 462000 ms is byte-identical to the match component's reference.

The package's own `final-verification/` repeats the start-up flow, studio and the four workflow runs.

## Not done here
Other players' bodies and the gunfire VFX are left for the next pass. Their inputs are ready: the exports in `../bodies-pass-20261018` and the shots in `source-match/gunfire.json`. Live render preview, composition, DOF and weather also come later. Iris still shows as a codename until `build_match_data.py` reads the verified Miks name.
