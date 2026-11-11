# Pinned dependency source-build plan

## Established source origin

The local FModel assembly embeds commit `7c86ee47ec2722152b735b7cb788686f6ea3e91a`, identical to official [aug-2026](https://github.com/4sval/FModel/tree/7c86ee47ec2722152b735b7cb788686f6ea3e91a). That tag's CUE4Parse submodule is `7afcbb323c9fd9445d5452856b18b1d732d2dccd`, also embedded in both local CUE4Parse assemblies. This establishes a concrete upstream source target; it is stronger than matching assembly versions alone. It does not establish binary reproducibility or absence of uncommitted upstream build changes.

[CUE4Parse source](https://github.com/FabianFG/CUE4Parse/tree/7afcbb323c9fd9445d5452856b18b1d732d2dccd) declares Apache-2.0 and .NET 10. Its Directory.Packages.props pins direct package versions. `upstream-reference.json` includes source commits and the historical NuGet version/content hashes from FModel.deps.json. The latter includes unrelated UI packages and is a comparison reference, not a new application's restore lock.

## Staged build procedure

Use a fresh writable build directory outside the game install, inside the project workspace. Never use the installed preview for this procedure.

1. Fetch https://github.com/FabianFG/CUE4Parse.git at the exact commit above into a new directory and check `git rev-parse HEAD`. Do not follow moving main or latest releases.
2. Initialize its ACL submodule at `414689d5cff4286a7898487a46dc5e48005d38da` from https://github.com/nfrechette/acl.git. Its nested RTM submodule must be `d7982f2b2524feeb322f424b29cf43df30b5d5b7` from https://github.com/nfrechette/rtm.git. Verify each repository URL and checkout SHA. ACL declares MIT; retain license notices for the complete tree.
3. Use .NET SDK 10, Windows C++ build tools and CMake. Keep NUGET_PACKAGES, TEMP and TMP in the build workspace. Restore only CUE4Parse-Conversion/CUE4Parse-Conversion.csproj with `dotnet restore --use-lock-file --source https://api.nuget.org/v3/index.json`. Inspect project.assets.json for the selected dependency closure and package licenses. Compare contentHash to the reference wherever package ID/version overlaps. Retain the generated packages.lock.json files and use `--locked-mode` on subsequent restores.
4. Build that conversion project with `dotnet build -c Release --no-restore --disable-build-servers -m:1 -p:CopyLocalLockFileAssemblies=true`. This also builds CUE4Parse and invokes its native CMake target. Do not set CUE4PARSE_SKIP_NATIVE for a full runtime. Upstream can continue after a failed native configure: independently require CUE4Parse-Natives.dll and verify compiled feature coverage rather than trusting exit zero.
5. Collect only that project's actual managed/runtime dependency closure, not every FModel DLL. Keep runtime-specific native paths or explicitly stage them as expected by the adapter resolver. Build AgentAssetExport with `build.ps1 -Bundle <that-directory>`, then run its no-asset self-test and MapKit CPU tests.
6. During an agreed idle test window, exercise an explicit native shape job followed by a small material job, compare counts/bounds/UV evidence and prove no unexpected file/network access. Then validate the complete map pipeline. Do not call this done from compilation alone.

## Remaining native and license qualification

- Conversion embeds upstream `Resources/Detex.dll`, `crunch.dll`, and `tegra_swizzle_x64.dll`. The managed AssetRipper BC decoder is selected by our adapter, but embedded binaries still require traceable build origins/licenses before a strictly source-built redistributable claim. Do not remove them silently and declare all formats supported.
- CUE4Parse-Natives/Oodle/external/oodle2 is only a placeholder in the pinned source. Oodle feature compilation is conditional. Determine which compression formats the actual approved inputs need; supply a properly licensed local implementation or report a precise codec limitation.
- Pinned OodleHelper.Initialize can download from WorkingRobot/OodleUE if no local codec is found. The adapter does not invoke this initializer. Do not add it to fix a missing codec: that would introduce unreviewed downloads and undermine offline operation.
- SixLabors.ImageSharp is pinned at 3.1.12. Review its applicable license terms plus all transitive/native notices; the top-level Apache license alone does not cover every dependency.
- No source dependency build/restore, native job or game read was performed in this investigation. Only official repository metadata/source and local assembly/dependency metadata were read. The existing adapter's local-bundle build is separate evidence.

## Implemented preflight helper

`powershell -NoProfile -File prepare-source.ps1 -SourceRoot <pinned-checkout>` verifies required CUE4Parse, ACL and RTM origins, commits and tracked files, and hashes embedded conversion resources. Use per-command `git -c core.longpaths=true` on Windows. Initialize only the required ACL and RTM source trees; recursively fetching optional benchmark/test dependencies can exceed Git's internal path limit in deeply nested workspaces.

Adding `-Restore` starts a guarded NuGet-only restore with one processor, a 512 MiB managed heap limit, 768 MiB process working-set cap and 1 GiB available-memory floor. It creates package locks and uses locked mode on later runs. It never builds or runs native converters/codecs. Output is stored beside the source checkout in `verification`.

Local verification: source preflight passed. The first guarded restore stopped at the available-memory floor (guard exit 97), after a NuGet transport failure downloading BouncyCastle.Cryptography 2.6.2. No successful restore, dependency lock or complete source build is claimed. Retry only when memory and connectivity permit; do not lower the safeguards to force progress.

Codec clarification: the pinned CUE runtime already uses managed OodleSharp by default, so absence of native Oodle source is not itself proof of missing decompression. See CODECS.md for verified package origins, coverage limitations and the explicit-local native API if later needed.
