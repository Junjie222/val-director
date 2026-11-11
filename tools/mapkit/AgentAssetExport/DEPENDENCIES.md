# Exporter dependencies and provenance

The adapter is project-authored offline source, consolidated from the existing map exporter with both subsequent improvements: geometry rebasing for large-position precision and exact engine default texture exports. Neither variant was substituted for the other. Engine BasicShapes are permitted as explicit static-mesh jobs; the higher-level bootstrap library generator still needs integration.

Build with .NET 10: `./build.ps1 -Bundle <explicit-directory>`. The five direct assembly references are CUE4Parse, CUE4Parse-Conversion, OffiUtils, Newtonsoft.Json and SharpGLTF.Core. Runtime conversion additionally needs the corresponding upstream transitive managed/native libraries. No dependency binaries or game assets are shipped here.

`dependency-reference.json` records the local assembly hashes/versions used to verify compilation, not a download manifest or proof of licensing. The local historical FModel August 2026 bundle inventory identifies archive SHA256 `ce1995fbc876cd0d0f54d3f7af5babc0e949d87fe4c4f2fada55c6e1e062eacc`, and subsequent assembly metadata plus official GitHub submodule inspection establish the exact upstream CUE4Parse/FModel commits (see `SOURCE-BUILD.md` and `upstream-reference.json`). Complete license obligations and a source build remain to be validated. Therefore an automatic installer must not silently fetch an arbitrary newer FModel bundle or present this as reproducible source provenance. Transitive/native build qualification and redistribution review remain release blockers for automatic clean-machine generation.

## Invocation

`AgentAssetExport <bundle> <paks> <matching-usmap> <job.json> <new-output> <output-root>`

Use the included `../run-locked.ps1` via MapKit; the game must be closed. Output must be a new descendant of the explicit output root, outside the game install and bundle, with no reparse-point ancestors. Same-drive output is allowed. No AGENTS.md, private checkout marker or developer path is required. The adapter retains encrypted-container refusal, explicit item paths, before/after archive stamps, single-object conversion and all prior material/texture/geometry controls. It does not acquire encryption keys, launch or attach to the game.

Guard records default to `<package>/.local/mapkit/run-records`, overridable with MVM_TASK5. The shared offline/GPU mutex, memory/disk budgets and runtime game checks are retained. Guard unit tests extract only its pure quoting/process functions; no archive job or renderer runs.

Only compilation and no-asset parser/self-tests were verified for this consolidated source. Native export and visual parity must be validated later with explicit inputs while the user is not testing the preview.
