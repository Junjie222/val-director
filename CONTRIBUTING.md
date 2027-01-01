# Contributing

Valorant Director is an alpha project. Build steps are in the [README](README.md#building); this page covers the details a developer needs on top of that.

## Data

On its own, the build starts but has no match to open. It reads data prepared from your own install and replays: data folders next to the app, plus per-replay, map and agent packs in a `packs` folder next to the app or under the folders listed in `MVM_DATA_ROOTS` (separated by `;`). Pack files are hash-checked when they load. Replay preparation source is in `tools/replaykit`, and the source-built decoder is in `tools/replay-decoder`. Map preparation source is in `tools/mapkit`; `tools/agentkit`, `tools/animkit`, `tools/povkit` and `tools/spikekit` build agents, guns, animations and the spike; `tools/skinkit` prepares weapon skins and buddies; `tools/vfxkit` prepares ability effects; and `tools/audiokit` prepares game sounds. All of these run from the start screen via **Prepare this match** (or **Setup > Prepare map**), or from the command line via `--prepare-map`.

Supplemental agent packs can declare a top-level replay_builds array in agents-manifest.json. Use full replay branch names such as ++Ares-Core+release-13.09. Matching packs take priority for the roster entries they supply. Packs without the field keep the legacy fallback.

The shared native ability bundle can declare the same field in its manifest.json. Studio uses the bundle's replay presentation only for listed builds. Existing bundles can omit the field.

### Map registration

Start with outputs from the local extraction tools and keep the metadata export and scene alongside their original manifests. With VALORANT closed, scan the shipping executable and verify stored block hashes from the same installation. The archive tool requires signed version 5 containers and samples up to eight blocks per container referenced by the census or metadata export. [IoStore block table layout](https://github.com/FabianFG/CUE4Parse/blob/ecc4878950336126f125af0747190edf474b2a21/CUE4Parse/UE4/IO/Objects/FIoStoreTocResource.cs#L119-L126)

```powershell
$install = "C:\Riot Games\VALORANT\live"
python -B tools/installed_native_build_scan.py --executable "$install\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe" --output build-scan.json
python -B tools/native_archive_sample.py --install-root $install --census census.json --provenance provenance.json --build-scan build-scan.json --output archive-receipt.json
python -B tools/map_compatibility_evidence.py --provenance provenance.json --census census.json --scene-manifest scene-manifest.json --build-scan build-scan.json --archive-receipt archive-receipt.json --output native-compatibility.json
```

Pass the generated file to the map pack writer with `--compatibility-evidence`. Studio checks the recorded scene SHA-256 against the map manifest and advertises the exact replay build in the receipt. A receipt establishes map routing. Visual parity is verified separately.

### Map preview without a replay

Render one lit view of an exported map using the desktop renderer. Set the camera position in native centimetres and yaw, pitch, and horizontal field of view in degrees. The command saves `map.png` and `preview.json` to a new directory.

```powershell
.\bin\Release\net10.0-windows\Valorant-Director.exe --render-map .\packs\maps\Plummet\map-manifest.json .\test-results\plummet-preview "8400,-12000,260.41,45,-4,64" 320 180
```

## Python

Opening already-prepared packs needs no Python: Studio matches a replay to its prepared pack by SHA-256. Automatic replay preparation uses the hash-pinned Python runtime in its preparation bundle. Only the older project window reads replay headers, through a small standard-library Python script in `tools`. For that it looks for Python 3.11 to 3.14 in `%LOCALAPPDATA%\Programs\Python` and `Program Files`, then for `python.exe` on `PATH` (the Microsoft Store alias is skipped).

## Tests

One script builds the app and every test runner, runs them one after another and prints a line for each. The runners use small synthetic fixtures and need no game data or GPU. The media checks also need `ffmpeg.exe` and `ffprobe.exe` (with libx264, libx265, prores_ks and zscale) in the same folder on `PATH`.

```powershell
./tests/Run-Tests.ps1                      # everything
./tests/Run-Tests.ps1 -Only Checks,Timing  # some of it
```

Logs go to a new folder under `test-results/`. GitHub runs the same script on every push and pull request. A single runner can also be started by hand. Build the app first, then the runner, and give each run an output path that does not exist yet:

```powershell
dotnet build tests/BoneIntegration/BoneIntegration.csproj -c Release
dotnet build tests/Timing/Timing.csproj -c Release
dotnet build tests/MediaChecks/MediaChecks.csproj -c Release

$dll = (Resolve-Path bin/Release/net10.0-windows/Valorant-Director.dll).Path
$sha = (Get-FileHash $dll -Algorithm SHA256).Hash.ToLowerInvariant()
New-Item -ItemType Directory test-results/bone | Out-Null
dotnet tests/BoneIntegration/bin/Release/net10.0-windows/BoneIntegration.dll cpu $dll $sha test-results/bone/tests.json
dotnet tests/Timing/bin/Release/net10.0-windows/Timing.dll $dll test-results/timing
dotnet tests/MediaChecks/bin/Release/net10.0-windows/MediaChecks.dll $dll test-results/media
```

Each runner exits with 0 when every check passes. `test-results/` is ignored by git.

## Reporting problems

Use the bug report form. Please do not attach replays: a `.vrf` file holds data about everyone in the match. Do not attach game files or prepared packs either. Security problems go through [SECURITY.md](SECURITY.md).

## Pull requests

- Start from `main` and keep each pull request to one change.
- Say what you tried: what you built, what checks or tests you ran, and what you saw in the Studio. If you could not open a match or try it in the Studio, say so.
- Add a picture if the interface looks different.
- Commit messages are one line that says what changes, like "Keep the selected camera after a seek".
- Commits show the name and e-mail address your git is set to. GitHub can give you a [private address](https://docs.github.com/en/account-and-profile/how-tos/email-preferences/setting-your-commit-email-address).
- If an AI agent helped with the change, name it in the AI disclosure line of the pull request template, for example `AI disclosure: found and written with Claude in Claude Code.` If none helped, write `AI disclosure: none.`
- Do not commit game files, replays, prepared packs, archive keys, player names or paths from your own PC.

## Licence

By contributing you agree that your contribution is licensed under the MIT License, the same as the rest of the project.

## Release zip

> **Why demos say “Not supported yet” in a source build:** a plain `dotnet build` does not include `replay-tools`, so `AutomaticReplayImport` never starts and no demo can be read. Build with `tools/Build-Release.ps1` (with `-Exporters` for maps, agents and guns) or add a preparation bundle, then check **Setup → Reading replays** on the start screen.

One command makes the zip a user downloads (build the exporters first with `-Animation`, which requires the Visual Studio C++ Build Tools for the native animation decoder):

```powershell
./tools/Build-Exporters.ps1 -OutputDirectory .local/release/exporters -Animation
./tools/Build-Release.ps1 -OutputDirectory .local/release/try-1 -Exporters .local/release/exporters
./tests/Release/Test-CleanMachine.ps1 -Zip "<the zip>" -Results test-results/clean-1 -WorkRoot "<a folder outside your user profile>"
```

The zip runs on a PC with nothing installed: it carries one .NET runtime for the app and its tools, and Python for replay and map preparation. Without `-Exporters` or `-MapTools` it is complete except for Prepare map, which then says that it has no tools. `tools/release/check_release.py` refuses game files, data made from them, local paths, names, e-mail addresses and keys, and writes `release-files.json` with every file's size and SHA-256; on Home the app reports files that went missing. The second command unpacks the zip into an empty profile, starts it and takes pictures of the first screens; look at them. Neither command publishes anything. The build job on GitHub runs both.

## Pre-alpha candidate builds

`tools/Build-Prealpha.ps1` builds the full Studio as a Windows x64 candidate (framework-dependent by default: it runs on Microsoft's .NET 10 Desktop Runtime; `-SelfContained` bundles the runtime instead) and copies an explicitly supplied, hash-checked portable preparation bundle. It does not trim features, include game assets, replace an installation, or publish a release. Use a new output directory below this checkout, such as `.local/prealpha/candidate-1`.

Prepare the decoder from `tools/replay-decoder` and the worker/runtime bundle as described in `tools/replaykit`. Then run:

```powershell
./tools/Build-Prealpha.ps1 -OutputDirectory "$PWD/.local/prealpha/candidate-1" -PreparationBundle "<prepared portable replay-tools folder>" -DecoderBuildReceipt "<decoder-build-receipt.json>"
```

To let that build prepare maps, make the map tools first (passing `-Animation`, which requires the Visual Studio C++ Build Tools to compile the native animation decoder) and add `-MapTools "<folder>"`:

```powershell
./tools/Build-Exporters.ps1 -OutputDirectory "<new folder A>" -Animation
./tools/Build-MapTools.ps1 -OutputDirectory "<new folder B>" -Exporters "<new folder A>" -Python "<unpacked CPython 3.12 embeddable package>"
```

`tools/mapkit/APP-PREPARATION-CONTRACT.md` describes that folder and what "tested" means. A self-contained build needs map tools made with `-SelfContained`. After changing these scripts, run `./tests/BuildPrealpha/MapTools.Tests.ps1`, `./tests/BuildPrealpha/RecordTestedMap.Tests.ps1` and the Python tests in `tools/mapkit`.

The resulting `build-info.json` records source revision, dirty state, tool version and file hashes; `source-files.json` records the exact source file hashes. Its validation state remains `not_run` and `release_ready` remains false. Compilation and a portable runtime are not evidence that maps, agent assets or every replay layer can be generated on another PC. Verify the actual candidate from a fresh data directory with named builds, maps and demos before release.
Candidate builds require a decoder build receipt with source and published-file SHA-256 pins, so an old decoder cannot silently accompany newer source. Use `-ValidateOnly` to check bundle/source/receipt consistency without building. A receipt records provenance; it is not a claim of clean-room or rendering success.

The candidate builder snapshots source before and after publication. If files or the revision change during the build, it fails without producing a successful build receipt; keep that incomplete output for diagnosis and rebuild from stable source. Run `./tests/BuildPrealpha/SourceSnapshot.Tests.ps1` to check rejection of changed revisions, modified files, additions and deletions.
