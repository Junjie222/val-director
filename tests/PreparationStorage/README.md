# Preparation storage boundary fixtures

Build the product and this project with .NET 10, then run:

```text
dotnet PreparationStorage.dll <app/Valorant-Director.dll> <fresh-result-directory> <pinned-installed-Python312/python.exe>
python -B -m unittest discover -s tools/replaykit -p test_preparation_storage.py -v
```

Keep build output, result directories and TEMP/TMP inside the repository. The fixture temporarily denies file/folder creation in its controlled installation directory using NTFS ACLs, restores the ACL in `finally`, starts only its pinned synthetic Python worker, and creates junctions only between controlled fixture folders. It never starts the game, Studio, Blender or a GPU context. Do not point it at an actual installation or existing user assets.

The C# fixture exercises production storage resolution, the real C# process launcher, worker/result identity and publication pin validation, atomic Ready records, exact-SHA current/legacy recovery, external and generated inventory discovery, saved built-in map bindings, invalid workspace overrides and reparse refusal. The synthetic worker supplies a tiny match manifest; this does not prove real decoder parsing, desktop match-loader acceptance, or native map extraction. `tests/MapPreparation` independently exercises the real qualified bundle verifier and atomic generated-map publication boundary.

The Python fixture exercises `prepare_replay.prepare` before its pipeline, including distinct installation/workspace roots, escaping/overlapping/redirected output refusal before writes, and unchanged pinned assets resolved through a relocated compatibility receipt's explicit read-only `asset_root`. Existing portable/toolchain/package fixtures cover the installed bundle pins.

Review regressions call the actual `AutomaticReplayInventory.Create` with a scoped lightmap validator for synthetic built-in files; injected results never enter the default inventory cache, and the default real lightmap verifier remains covered. They check blocked workspace/compatibility files, exact unchanged legacy fallback, retention of genuine fixture-pinned installed/external maps and agents, explicit external root overlap shapes, and external Python exclusion before receipt/cache writes. Python also tests the CLI refusal path emits no protected status/result output. No synthetic fixture claims genuine game-asset verification.
