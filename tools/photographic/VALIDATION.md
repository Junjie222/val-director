# Validation, evidence and troubleshooting

This guide distinguishes code contracts, rendered checks and owner acceptance for [Photographic quality](README.md). Baseline: `6570a77ce782f5afb20fc44e6f3e3754965291c6`. Evidence was recorded on 16–17 November 2026; it does not assert that all future revisions or configurations pass.

## Recorded evidence

| Evidence | Result | What it does not establish |
| --- | --- | --- |
| Release build before local code commit | Passed; zero warnings and errors | Every packaging/platform combination |
| Character material CPU fixtures | 19 checks passed | Every character/native shader layout |
| Photographic process/controller fixtures | 11 checks passed | Driver/kernel behavior on all devices |
| Scene exporter CPU fixtures | 38 checks passed | Visual parity for every scene/effect |
| Float plate reader fixtures | 8 checks passed | Shader integration by themselves |
| Render-dialog handoff fixtures | 12 checks passed | Every human UI workflow |
| Production relight arithmetic harness | 258 checks passed | All full-resolution scenes |
| Python photographic contracts | 13 tests passed | Rendered Blender image quality by themselves |
| Python character material staging fixtures | 16 tests passed | Proprietary native shader equivalence |
| Tiny actual Blender 5.1.2 CPU render | HDR 4.0, row order, effective sun RGB and native/standalone DOF checked | Full-scene performance |
| Actual owner-shot material proof | 640 × 360, 8 samples, RTX 5060 OptiX; Python receipt reported 57.86 seconds | End-to-end speedup versus Cinematic |
| Native finish on that proof | Authored effects, neutral control and native reference captured; viewport healthy afterward | Pixel identity between different material renderers |
| Owner feedback on corrected build | Stills described as beautiful and faster than previous Cinematic renders | Controlled benchmarking or animation qualification |

The five focused .NET fixtures total 88 checks; relight arithmetic is separate. Earlier character runs included two additional installed-asset supplement checks, giving 21 when optional inputs were supplied. Do not combine counts as if every invocation exercises identical inputs.

The native-finish proof changed all 230,400 pixels between its neutral control and authored finish. That proves the finish changed the image; the count alone does not prove each effect works. Visual inspection and a native reference accompanied it. The sun was outside this shot's field of view, so a null projected sun was expected.

The verified installed DLL hash was `913a7ece31cf8fa2990d3a40cc87e8996a4c5f0b5f77df51a59db45165d969fd`; renderer script hash was `91070c8b5ba8d18421030bc7de5249a8e03857dcef1032c44615f4864cd6a218`. These identify that artifact; a rebuild elsewhere need not produce identical binaries without reproducing the build environment.

## Fast checks without a scene render

Run from the Director source checkout. Keep outputs and caches inside the allowed workspace. Use a new run directory: the exporter fixture intentionally rejects existing output.

```powershell
$source = (Get-Location).Path
$run = Join-Path $source ('.local/photo-check-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $run | Out-Null
$env:TEMP = Join-Path $run 'tmp'
$env:TMP = $env:TEMP
New-Item -ItemType Directory -Path $env:TEMP | Out-Null
$env:DOTNET_CLI_HOME = Join-Path $run 'dotnet-home'
$env:NUGET_PACKAGES = Join-Path $run 'packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $run 'nuget-http'
$env:PYTHONDONTWRITEBYTECODE = '1'

python -B -m unittest discover -s tools/photographic -p test_render_scene.py -v
if ($LASTEXITCODE -ne 0) { throw 'Photographic Python contracts failed' }
# Requires Pillow from tools/agentkit/requirements.txt in your chosen environment.
python -B -m unittest discover -s tools/agentkit -p test_stage_agent_materials.py -v
if ($LASTEXITCODE -ne 0) { throw 'Material staging tests failed' }

$appBuild = Join-Path $run 'app'
dotnet build ValorantDirector.csproj -c Release -o $appBuild -m:1 --disable-build-servers
if ($LASTEXITCODE -ne 0) { throw 'Application build failed' }
```

Build each relevant test project with `dotnet build <project> -c Release -o <test-build> -m:1 --disable-build-servers`, check its exit code, then invoke the DLL with these arguments. These programs are executable harnesses, not conventional `dotnet test` projects.

| Project under `tests/` | Arguments after its DLL |
| --- | --- |
| `CharacterMaterials/CharacterMaterials.csproj` | `<new-results-directory>`; optional installed appearance and supplement inputs are described in its source |
| `PhotographicRender/PhotographicRender.csproj` | `<new-results-directory>` |
| `PhotographicPlate/PhotographicPlate.csproj` | `<new-results-directory>` |
| `PhotographicExport/PhotographicExport.csproj` | `<built-Valorant-Director.dll> <new-results-directory>` |
| `PhotographicEntry/PhotographicEntry.csproj` | `<built-Valorant-Director.dll> <source-App.xaml> <new-results-directory>` |

Example:

```powershell
$exportTest = Join-Path $run 'export-test'
dotnet build tests/PhotographicExport/PhotographicExport.csproj -c Release -o $exportTest -m:1 --disable-build-servers
if ($LASTEXITCODE -ne 0) { throw 'Exporter test build failed' }
dotnet (Join-Path $exportTest 'PhotographicExport.dll') (Join-Path $appBuild 'Valorant-Director.dll') (Join-Path $run 'export-results')
if ($LASTEXITCODE -ne 0) { throw 'Exporter checks failed' }
```

`tests/TraceRelight/Run.ps1 -Output <new-workspace-directory>` extracts production GLSL arithmetic into its CPU harness. Its boundary guard expects the workspace's `AGENTS.md` above the source. Do not weaken that guard just to write outputs elsewhere. The entry harness creates offscreen WPF windows without the live GPU viewport. The process harness launches/cancels its own tiny test process, not a real scene render.

Inspect the [exporter tests](../../tests/PhotographicExport/Program.cs), [plate tests](../../tests/PhotographicPlate/Program.cs), [entry tests](../../tests/PhotographicEntry/Program.cs), [process tests](../../tests/PhotographicRender/Program.cs), [material tests](../../tests/CharacterMaterials/Program.cs), [Python contracts](test_render_scene.py) and [relight harness](../../tests/TraceRelight/Run.ps1) before extending coverage.

## Rendered acceptance sequence

1. **Tiny transport fixture.** Render HDR patches and asymmetric rows in actual Blender. Change the debug look/exposure and verify linear radiance stays ungraded. Check native-finish mode disables Cycles DOF.
2. **Small fixed scene.** Freeze a real frame, camera and evaluated composition. Use a modest image/sample budget on the actual device. Check receipt dimensions, device, hashes and warnings.
3. **Host finish controls.** Finish that plate with authored effects and a neutral control; capture the native reference. Inspect relevant effects, edge alignment, cutouts, pose and DOF.
4. **Lifecycle.** Confirm normal viewport rendering afterward. Test cancellation and a controlled failure without leaving a process running or freezing the UI.
5. **Final-resolution confirmation.** In a requested render, inspect skin/cloth detail, hair/foliage edges, bright highlights and native-only content. Record owner acceptance separately from automation.

Substantial GPU work must not compete with the user's active preview/render. This workspace's GPU runner requires a closed preview and takes a machine-wide mutex. A documentation edit does not justify rerunning a long GPU suite.

A speed comparison needs the same frame, camera, dimensions, output type and authored effects. Record device, cold/prepared condition, full wall-clock duration and visual acceptance. Equal samples across two renderers are not equivalent work. The 57.86-second small material proof is not a full-resolution final-render timing.

## Diagnostic workflow

Start with the final MVM `.render.json`, work-directory `blender.stdout.log`/`blender.stderr.log`, and both photographic receipts. Match frame, dimensions, hashes and completion stage. Preserve that evidence before retrying.

| Symptom | Boundary | Useful next check |
| --- | --- | --- |
| Photographic missing from Quality | Installed app/entry point | Verify running build and dialog availability |
| Blender or material set missing | Discovery/packaging | Executable selection, script, manifest and pins |
| “A different thread owns it” before samples | WPF export ownership | Original-identity snapshot and detached worker encoding |
| Long preparation/sample-1 wait | Export/import/kernel setup | Progress logs and actual device; separate setup from sample throughput |
| Unexpectedly slow CPU | Device selection | Receipt backend and `hardwareAccelerated`; auto allows fallback |
| Materials present, authored mood/effects absent | Host finish/output choice | Require final schema `mvm-photographic-finished-1`, not just the debug PNG |
| Dark or double-graded image | Colour transport | Host must consume the raw linear plate, not AgX PNG |
| Flipped/offset image | Projection/upload | Row order, camera, dimensions, viewport and SSAA |
| Double blur | Lens ownership | Disable Cycles DOF in native-finish mode |
| Hair/foliage fringes or lost cutouts | Alpha/coverage | Mask, cutoff and original material identity |
| Effects visible but absent in reflections | Deliberate hybrid limit | Native-only participants do not affect Cycles transport |
| Wrong material treatment | Classification | Source role/name and skin mask; retain unknown/special surfaces |
| Rejected plate | Binary integrity | Exact length, dimensions, finite values and SHA |
| PNG exists without final complete receipt | Output transaction | Treat job as incomplete and inspect finish/receipt error |

## Failures that shaped the implementation

### Samples did not change the artwork

The original high-sample native renders still used the source art's surface behavior and geometry. The solution was an explicitly authored material treatment, while retaining recognizable characters and map. Keep that decision separate from denoising and sample controls.

### Frozen decoded PNGs still crossed thread ownership

PNG frame creation on the worker reached decoder metadata. A frozen frame did not remove that relationship. The repaired exporter captures live material/auxiliary-map state on the owning thread and encodes detached pixel-only bitmaps on the worker. Regressions cover mutable materials, recovered masks and frozen decoder-backed channels. A test that only asserts `IsFrozen` would miss the failure.

### A finished Cycles PNG lost the scene's finish

The earlier photographic path returned a display-transformed PNG without MVM atmosphere and Look. The repair transports scene-linear radiance and finishes through native depth, sky, scene effects, lens and colour processing. Base and final receipt completion deliberately mean different things.

### Native paint coverage could be applied twice

Plate mode computes fully painted native shading, then blends it with the photographic surface by paint coverage once. Using partially painted native shading in that second mix would square coverage. Ordinary native rendering retains its existing behavior.

### Dark outlines belonged to the original path tracer

The bottom-edge outline repair changed native relight ambient-floor and bounded seam behavior in [GpuPathTracer.cs](../../Rendering/Gpu/GpuPathTracer.cs). It has a separate arithmetic harness. Keep that regression, but do not call it a Cycles material feature or proof that every black artifact is fixed.

## Future acceptance reports

Record code commit, installed binary/script hashes, Blender/device versions, material-manifest hash, source identity, exact evaluated frame/camera, resolution, samples, lighting/Look, fill state, output/receipt hashes, elapsed time, exclusions and reviewer observations. Keep private projects and replays outside Git. Evidence tied to actual artifacts is more useful than a general statement that a render looks cinematic.
