# Recorded VFX discovery CPU checks

Run `Run.ps1 -Output <new-repository-local-folder> -Dotnet <dotnet.exe>` when no other build is active and at least 1 GiB of RAM is free. `-PrepareOnly` writes the harness without building or running it.

The runner copies the current production discovery, cache/refresh, local-path validation, and installed-pack polling methods verbatim into a tiny .NET 10 console project. Missing source markers fail preparation rather than silently testing a stale copy. Fake replay objects and a fake asset loader isolate these tests from game files, WPF, GPU, renderer initialization, and large asset verification. Existing Timing tests remain responsible for real pinned-bundle validation and raster bindings.

Fixtures cover local precedence, exact full-build identity, external ambiguity (including equal pins), malformed and oversized receipts, canonical duplicate roots, complete/incomplete explicit overrides, UNC/device/ADS paths, reparse roots, polling installation/removal/modification, root changes, warm-cache preservation, failed verification, and stale asynchronous refresh publication. All fixtures, source copies, and results remain in the requested repository-local output folder. The runner sets one CPU, a 512 MiB GC heap limit, no shared compilation, and repository-local TEMP/TMP. It does not touch the running preview or publish anything.
