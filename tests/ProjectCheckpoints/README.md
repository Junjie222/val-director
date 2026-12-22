# Project checkpoint CPU checks

Use a fresh repository-local result directory. Set TEMP/TMP to the outer repository `.local/tmp`, DOTNET_CLI_HOME to `.local/dotnet-home`, NUGET_PACKAGES to `.local/nuget-packages`, and MVM_OFFSCREEN=1. Builds are serial. The verified portable SDK is outer `.local/tools/dotnet-10.0.404/runtime/dotnet.exe`; scope DOTNET_ROOT/PATH to that installation for its apphosts. A 2 GiB scoped compiler heap cap was sufficient; 1 GiB exhausted Roslyn on the full product build.

```powershell
dotnet restore tests/ProjectCheckpoints --source $env:NUGET_PACKAGES -p:NuGetAudit=false
dotnet build tests/ProjectCheckpoints -c Release --no-restore --disable-build-servers -p:BuildInParallel=false -p:UseSharedCompilation=false -m:1
dotnet run --project tests/ProjectCheckpoints -c Release --no-build --no-restore -- <fresh-results>
dotnet run --project tests/ProjectCheckpoints -c Release --no-build --no-restore -- --baselines <fresh-baseline-results> bin/Release/net10.0-windows/Valorant-Director.exe
```

The main harness uses a real STA dispatcher, immutable CineProject documents, the real atomic checkpoint store, explicit ticks, controlled publication/retirement barriers, hash-checked media copies, NTFS write-denial restoration, and repository-local junction fixtures. It never constructs Studio, creates OpenGL, decodes media, runs Blender, or accesses a game installation. Root and liveness injection are instance-scoped. Production offscreen paths do not discover, create, prune or write checkpoints; forced controller tests require an explicit root. `MVM_CHECKPOINT_ROOT` supplies an optional production preview root without overriding offscreen gating.

The baseline mode runs the existing synthetic CineProject/save verifier, the CPU-only save/render-lock policy, and bounded owned `ui`, `thread`, `task`, `clean`, `hang` and `unforced` crash probes. Only the captured hang process handle is killed. It checks original hashes, managed recovery reopening, bounded nonfatal reports, seen markers, and live/dead session behavior. It never calls the aggregate crash-safety CPU entry point, which creates OpenGL.

Recovery is always a standalone recognized `.unsaved-recovery.<guid>.mvmcine` copy. Cache retention never manages that copy. Referenced screen, model and spray media are carried only during recovery fallback, through the existing containment/hash contracts. Missing/changed media retain the document and remain unavailable; these tests do not establish visual playback or decoder validity. Retirement is fenced before normal accepted closure resumes, with a three-second bound and a conservative recovery notice on actual failure/timeout. A process killed before retirement becomes durable may still offer its older snapshot.

Live minute-timer capture in Studio, natural forced termination during editing, full visual media reopening, and recovery card interaction remain separate runtime acceptance. Barrier tests establish storage/dispatcher behavior, not those live outcomes.
