# Studio map preparation contract (source boundary, not a shipped runtime)

Studio's Home screen has an explicit **Prepare map** entry point. It selects a local VALORANT `live` directory, a local `.usmap`, a native package and a display name. It never searches for credentials, downloads dependencies, launches the game or accepts a user-selected executable. No qualified runtime is currently provided. Missing tools or qualification stop before extraction; this source integration is not evidence of a working clean-install workflow.

## Portable directory and manifest

The only accepted bundle is `<app>/map-tools/preparation-tools.json`. It uses schema `mvm-map-preparation-tools-1` and these fields:

- `version`: nonempty release-tool version.
- `python`: relative path to the bundled `python.exe`.
- `tools`: relative file paths keyed by `mapkit`, `package_map`, `build_scan`, `archive_sample`, `compatibility`, `export`, `guard`, `census`, `builtdata`, `environment`, `scene_check`, `texture`, `atlas_check`.
- `dependency_root` and `renderer_root`: relative directories containing the exact native parser dependencies and AtlasCheck's matching renderer dependencies.
- `files`: complete array of `{path, sha256, bytes}` pins for every file under map-tools, except preparation-tools.json itself. Include the Python runtime/stdlib, all importable scripts, managed/native dependencies, runtime configuration, license notices and qualification evidence. Duplicate, outside-root and unpinned files are refused. Keep `tools/mapkit` and `tools/replaykit` sibling layouts expected by package_generated_map.py; the identity scripts and their Python imports must also remain siblings.
- `supported_inputs`: rows with `executable_sha256`, `mappings_sha256`, `replay_build`, `native_packages` and a relative pinned `qualification_receipt`. Exactly one row must match the selected executable bytes, mapping bytes and requested package. Filenames and display names are never compatibility evidence.

The source does **not** ship a guessed manifest, synthetic qualification row or native executable. An app release must package a genuinely reviewed bundle after the qualification below. Arbitrary mapkit environment overrides from the launching shell are removed. The app sets every native tool location explicitly from verified pins, plus MVM_PAKS/MVM_USMAP, a per-run MVM_TASK5 for run-records, and per-run TEMP/TMP. No developer paths are required.

## Qualifying a new installation/build

This is a reproducible evidence boundary, not a permanent hardcoded map/build whitelist. For each new exact installation, mapping pair and native map:

1. Rebuild/review the native dependencies from their recorded official source pins; retain the successful build/self-test and codec qualification receipts. Resolve distribution licensing before including binary dependencies.
2. With the game closed, run the complete mapkit pipeline on explicitly selected local data. Keep successful geometry, lighting, environment, materials, sky and native export receipts. Do not mark skipped checks as passed or remove troublesome layers.
3. Export the map's native PrimaryAsset metadata with the reviewed exporter. Run installed_native_build_scan.py, native_archive_sample.py and map_compatibility_evidence.py against that same installation and pass. Keep source hashes and exact replay build evidence.
4. Run package_generated_map.py with all original layer/sky handoffs and generated compatibility evidence. Verify the resulting map in Studio's exact-build inventory. Rendering parity is a separate review and must not be inferred from these checks.
5. Create a `mvm-map-tools-qualification-1` receipt with `tool_version`, `executable_sha256`, `mappings_sha256`, `replay_build`, `native_packages`, and `checks`. Required check keys are `native_dependencies`, `mapkit_all_stages`, `primary_asset_identity`, `signed_archive_sample`, `layer_preserving_package`, `studio_inventory`. Each contains `{passed: true, receipt: <relative pinned evidence file>}` only after its real check succeeds. Include useful reproducibility commands/source pins in those evidence reports. Do not include private game asset payloads in the distributable tools bundle.
6. Add the exact supported_inputs row referring to that qualification receipt, regenerate all bundle file pins, then run clean-directory app preparation on another computer. Record this last acceptance separately; it is not implied by a local source fixture.

The qualification receipt must match the row, version and selected bytes. Its six evidence references must exist in the pinned bundle. These are reviewed release artifacts, not self-asserted user approvals. Do not fabricate them to make an unknown build run. The final per-run native compatibility generator still derives compatibility from source properties and signed archive evidence; qualification does not replace it.

## Runtime stages and retained outputs

The app runs these actual tools in order, without a substitute worker success format:

1. `mapkit.py run --map <native-package> --out <attempt>/pass --display-name <name>`.
2. `AgentAssetExport` through the pinned run-locked.ps1, with the six existing arguments: dependency root, Paks, mappings, generated explicit PrimaryAsset job, new metadata directory, attempt output root.
3. `installed_native_build_scan.py` on the selected shipping executable.
4. `native_archive_sample.py` on the census, metadata provenance and build scan.
5. `map_compatibility_evidence.py` on those receipts and the real scene manifest.
6. `package_generated_map.py --pass-dir ... --name ... --output-root <attempt> --out <attempt>/packs/maps/candidate --compatibility-evidence ...`.

The app validates packaged scene/layer pins, the packaging receipt's exact layer set, native package/build, and existing Studio inventory acceptance. Only then is the complete detached pack atomically moved to `<workspace>/packs/maps/generated-<id>`. Existing packs and the active project are not replaced. Replay preparation sees the updated inventory through its normal polling path.

`<workspace>` defaults to `%LOCALAPPDATA%/VALORANT Movie Maker/workspace`. `MVM_WORKSPACE_ROOT` may select an absolute local non-volume directory. It must be separate from the installation, selected game directory and mappings file; redirected/reparse paths are rejected before writes. Installation and qualified tool paths remain read-only. This workspace is independent of photographic storage.

Requests, native receipts, stage log tails and final result receipt stay under `<workspace>/.map-preparation/<id>`. Failed/cancelled attempts remain for diagnosis; there is no background retry or automatic deletion. A new attempt uses a new directory. Success explicitly says native visual parity is unverified. Discovery reads `<workspace>/packs`, installed `<app>/packs`, and explicitly configured `MVM_DATA_ROOTS`; no developer workspace marker is required.

The UI is nonblocking; repeated starts cannot launch another job, and closing while active first cancels and waits for cleanup. Every launched stage uses a Windows kill-on-close job (3 GiB aggregate tree memory, 32-process limit), below-normal priority, process-tree termination on timeout/cancel, and continuous game/resource checks. The native run-locked.ps1 guard additionally owns its existing machine-wide native/GPU mutex and per-process budgets. Preparation needs 2 GiB available RAM and 15 GiB free disk. A render starting or game appearing aborts the current attempt; partial maps are not installed.

## Remaining acceptance work

- Supply and validate the complete portable native/Python/renderer runtime.
- Produce real qualification receipts for the desired installed build/mappings/maps.
- Compile the prepared C# fixture harness and combined WPF app after the user's preview session ends.
- Exercise repeated start, cancellation, timeout/resource refusal, Close/reopen, read-only app directory and staged pack inventory routing.
- Run the complete native extraction/packaging path on real local input in an authorized serial slot, followed by clean-PC acceptance. No such game reads or app runs occurred while implementing this boundary.
