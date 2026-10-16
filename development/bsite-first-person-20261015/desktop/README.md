# Native camera workspace

Launch `../release/desktop-preview/Valorant-MVM.exe`. Import local replay metadata
and a permitted static GLB, then Frame scene → Preview scene. In the camera studio,
right-drag/WASD/QE or movement buttons compose the view; the FOV slider/wheel adjusts
the lens. Capture key, scrub, capture another view, Play path, Save project, then
Export PNGs. See [the minimal workflow](../docs/FILMMAKER_WORKFLOW.md).

Capture updates/inserts validated keys, reflects them in the workspace, and uses
existing undo/redo and project persistence. Preview and export share a 16:9 camera,
linear position/FOV/pitch interpolation, shortest yaw/roll arcs and explicit cuts.
PNG export creates a fresh child folder, saves committed authoring and writes clean
1280×720 images at 24 FPS (maximum 30 seconds per path), plus snapshot/pose hashes.
No encoder binary is needed. Existing sequence output is preserved.

The owned 13.08 replay is metadata-readable but lacks validated payload decoding.
The imported scene is static; no replay actors are animated and no external game
camera/time API is implemented. The included [example](../release/filmmaker-handoff/README.md)
is original synthetic geometry and contains no Haven/VALORANT assets.

## Existing runtime and build

Windows x64, .NET 10 Windows Desktop runtime and standard Python under
`%LOCALAPPDATA%/Programs/Python/Python312`, `Python313` or `Python311` are required.
This host already had Desktop 10.0.9 and Python 3.12. Metadata uses the bundled
original stdlib modules in `tools/`. Keep the whole publish folder together.
GLB reading uses the already cached SharpGLTF.Core 1.0.6 (MIT); its notice is included.
No engine/runtime/package was installed for this workflow.

From the project root with the existing SDK/cache:

```powershell
dotnet restore desktop/ValorantMvm.csproj --source C:\Users\USER\.nuget\packages --ignore-failed-sources
dotnet publish desktop/ValorantMvm.csproj -c Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false -o release/desktop-preview
```

Another machine needs the stated runtimes and SharpGLTF.Core 1.0.6 available.
Run packaged verification offscreen with a new output filename:

```powershell
& ./release/desktop-preview/Valorant-MVM.exe --verify ./test-data/public-vrf ./new-report.json ./replays/owned/565d5704-dcd8-4011-98a9-a49436d8dd25.vrf
```

Wait for this GUI process to exit before reading output. Final checks: **291**;
foundation Python suite: **19**. The optional owned-file argument adds two exact
13.08 checks. Verification creates isolated projects and labeled synthetic inputs.

`--render-authoring <project> <new.png> [width] [height]` renders actual WPF XAML
offscreen. `--render-imported-sequence <project> <new-or-empty-folder> [fps]` uses
the same clean native PNG renderer (1–60 FPS). `--render-stage-sequence` uses
original primitive geometry. These commands do not operate VALORANT.

Export can be canceled from the camera studio or workspace. Completed PNGs remain;
no completed proof is written. Each PNG/proof uses a temporary file and atomic
non-overwriting commit. See [the reliability pass](../docs/FILMMAKER_RELIABILITY.md)
for event checks, dispatcher measurements, backup location and acceptance limits.


Public motion diagnostics is a separate window opened from the REPLAYS inspector.
See [exact fixture coverage](../docs/NATIVE_PUBLIC_MOTION.md). Cached derived motion
in diagnostic-fixtures is local evaluation data, ignored by Git. The standalone
OwnedReplayGateProbe under devtools is excluded from GUI compilation and adds no
parser dependencies to this app.


Vertex-colored GLBs are refused with base-color conversion instructions. Save I/O
conflicts preserve a separate recovery manifest when the existing folder is writable.
See [HANDOFF.md](../HANDOFF.md) for the verified restart/recovery workflow.


Optional Ease between keys slows to zero at keys. See [measured performance](../docs/FILMMAKER_QUALITY.md)
for the large synthetic scene costs and why selectable 1080p remains deferred.


[Render profiling](../docs/RENDER_PERFORMANCE.md) records the bounded per-primitive
vertex cache, eight added geometry checks and exact before/after PNG compatibility.
Development commands: --profile-render <scene.glb> <new-report.json>;
--verify-mesh <new-report.json>. Wait for the GUI process to exit before reading.

