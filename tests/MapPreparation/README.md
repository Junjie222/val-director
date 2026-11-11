# Map preparation boundary checks

This fixture-only console harness compiles the actual `Replay/MapPreparation*.cs` files. It never launches a process, reads game assets, creates a window, or initializes the renderer. Use the shared serial build slot; no build/test process should run while the user is testing the preview.

Set `TEMP` and `TMP` to the repository's `.local/tmp`, disable shared compilation/build servers, set `DOTNET_PROCESSOR_COUNT=1`, and set `DOTNET_GCHeapHardLimit=0x20000000`. Then build `tests/MapPreparation/MapPreparation.csproj` and run the DLL with a new repository-local fixture directory. The harness writes `checks.json` and exits nonzero on a failed check.

The initial checks cover missing bundles, executable/mappings pairing, actual CLI stage arguments, guarded metadata export, exact compatibility handoff, environment overrides, path escape, unpinned dependencies and changed worker bytes. They do not establish native tool compatibility or rendering parity. WPF integration must additionally be compiled with the full app and exercised through repeated start, cancel, close and reopen flows when UI testing is permitted.

Status 2026-11-11: all 16 checks pass, and the window compiles with the full app and renders off-screen (`--capture-loader` writes `01a-prepare-map.png`). The window's start, cancel, close and reopen flows have not been exercised, and no real map has been prepared through it.
