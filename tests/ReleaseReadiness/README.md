# Dependency readiness CPU checks

Run from the source checkout with the serial .NET build lane. Set TEMP/TMP to the outer repository `.local/tmp`, DOTNET_CLI_HOME to `.local/dotnet-home`, and NUGET_PACKAGES to `.local/nuget-packages` before every agent build/run. Restore only from the existing local package cache; the harness needs no downloads.

```powershell
dotnet restore tests/ReleaseReadiness --source $env:NUGET_PACKAGES -p:NuGetAudit=false
dotnet build tests/ReleaseReadiness -c Release --no-restore -p:BuildInParallel=false -m:1
dotnet run --project tests/ReleaseReadiness -c Release --no-build --no-restore -- <new-repository-local-result-directory>
```

Use a fresh result directory. Run through the generated apphost (`dotnet run` above), since cancellation fixtures launch that same harmless console executable as an owned parent/child process tree. The harness does not start Blender, create an OpenGL context, open Studio, read a game installation, render, extract assets, or use the physical cursor. Blender/device findings are injected. File hashes, startup folder probes, atomic settings writes, owned process cancellation, preparation scheduler/worker barriers and read-only Windows ACL fixtures exercise the production code. ACL changes apply only to new fixture directories and are restored in `finally`.

`results.json` records passing checks; a failure exits nonzero. Covering regressions are `tests/MapPreparation` (exact build/mappings qualification and output boundaries) and `tests/PhotographicRender` (standalone apphost/process cancellation and argument handling). The aggregate crash-safety `cpu` verifier creates OpenGL and must not be used as a CPU-only substitute.

Runtime limits: setup offers a feature-only Cycles/device probe, not a render or clean-machine qualification. GPU support currently matches the photographic renderer's OPTIX/CUDA choices. CPU findings remain visible as unsupported for photographic GPU stills; the render invocation requires GPU explicitly. Native stills and already prepared projects remain independent of optional setup failures. Real Blender/device/UI acceptance must be performed separately when permitted.
