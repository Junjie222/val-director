Current local build: [Native ability effects for every recorded agent, October 19](HANDOFF-20261019-NATIVE-VFX.md). Restart through `launch.bat` or `launch-pathtraced.bat`. Every agent's ability assets are exported from the local install and drawn natively on the recorded actors: Sova's recon bolt (flight, trail, stuck bolt, sonar dome), Reyna's Dismiss body and screen effect, Leer, soul orbs and the other recorded abilities.

Previous: [Studio polish, lighting and Reyna, October 19](HANDOFF-20261019-STUDIO-POLISH.md). Restart through `launch.bat` or `launch-pathtraced.bat`. Fixed Outliner/Properties layout, work area on the ruler, live Look with a progressive path-traced Rendered view, a custom sun that keeps the baked map lighting, light shafts and dust, any fog colour, and Reyna's Dismiss/soul orbs/Leer/Empress presentation.

Earlier: [Iso materials, sight and Scene repair, October 18](HANDOFF-20261018-ISO-SCENE.md).

Delivery (stream `export`, not yet packaged): [Pro export, October 19](HANDOFF-20261019-PRO-EXPORT.md). The Render window's File section adds Rec.709-tagged H.264/H.265 (limited or full levels), ProRes 422 HQ and 4444 (sky-matte alpha when path traced), 16-bit PNG and half-float OpenEXR from the pre-tonemap HDR buffers, plus camera data (`camera.csv`, a Blender script and an After Effects script) with any render. The default H.264 movie is now Rec.709-converted and tagged, so it is not byte-identical to earlier builds; `MVM_MOVIE_LEGACY=1` restores the earlier movie and proof exactly. Formats and buffer contents: [docs/PRO_EXPORT.md](docs/PRO_EXPORT.md).

See the [older handoff](HANDOFF.md) for original formats, recovery and historical evidence.

# VALORANT MVM

The sections below retain earlier development snapshots. The current Iso/Scene handoff above supersedes their old limits and launch paths; [Production](HANDOFF-20261018-PRODUCTION.md) retains the preceding verified workflow checkpoint.

Native Windows camera workspace for local `.vrf` metadata and permitted static GLB
scenes. Launch `release/desktop-preview/Valorant-MVM.exe` to import verified copies,
save projects, and compose camera views visually. Capture keys, play/scrub paths,
undo/redo, save and export clean PNG sequences through the native camera studio.
The UI follows the requested Deadlock-MVM reference.

See [the minimal filmmaker workflow](docs/FILMMAKER_WORKFLOW.md),
[runtime/build instructions](desktop/README.md), and
[included synthetic example](release/filmmaker-handoff/README.md).
Final package: **291 executable checks**; foundation: **19 Python tests**.
Screenshots show actual WPF controls/viewport rendered offscreen. Hardware mouse,
keyboard and folder-picker interaction remains unverified after the recorded
supported screen runtime failure.

The owned 13.08 replay now decodes with reviewed upstream e86ec408 plus a narrow
local Swiftplay join. A bounded actor clip passes deterministic seek checks in
separate developer tooling; see [owned decoder evidence](docs/OWNED_13_08_DECODER.md).
The frozen GUI still imports owned metadata only. A permitted recognizable map
has not been supplied here; the included geometry is original
synthetic data. Static scene filming works independently, while faithful match
animation and external native game camera/time control remain unimplemented.
See [support gap](docs/SUPPORT_GAP_13_08.md) and
[native integration gate](docs/NATIVE_REPLAY_FEASIBILITY.md).

`actor_tracks.py` remains the original standard-library normalization/seek layer
over audited C# movement exports. Seven older public captures were parsed; five
clean exports supply real motion evidence. Run `& "$env:LOCALAPPDATA\Programs\Python\Python312\python.exe" -B -m unittest discover -s tests -v`.
It does not decode `.vrf` or operate the game. See [parser audit](docs/PARSER_AUDIT.md).

Offline local-file input only. No game memory, injection, security/Vanguard changes,
network interception, mandatory Blender or engine
installation. Existing SharpGLTF.Core 1.0.6 (MIT) is included with its notice.
Private, explicitly approved cooked-asset inspection is documented below.
No asset distribution, commit, public push or unrelated project modification was made.

See [the reliability pass](docs/FILMMAKER_RELIABILITY.md) for cancellation,
input-state checks, dispatcher measurements and the preserved backup.


The separate [public motion diagnostic view](docs/NATIVE_PUBLIC_MOTION.md) now plays
hash-bound real captured actor tracks with original glyphs. Verified fixture
versions: 12.08, 12.10/12.11 with explicit RoundResults warning scope, 13.00 and
13.01. This does not provide owned 13.08 playback or reconstructed character visuals.



[Measured camera quality](docs/FILMMAKER_QUALITY.md) adds optional per-key easing,
retains default linear semantics and records actual large-scene performance limits.


[Measured render improvement](docs/RENDER_PERFORMANCE.md) preserves PNG bytes and
reduces the same synthetic 49-frame export from 27.75 to 9.67 seconds. Physical
preview FPS and real-map performance remain unverified.



## Approved offline asset pass â€” October 14, 2026

The separately approved August FModel archive is hash-verified. Its managed
decoder recovered four complete selected cooked packages (1,004,738 bytes).
The copied converter mounts 108,454 paths, then all three selected assets fail
with a missing unversioned property mapping. The configured mapping service
currently advertises 13.06; it has not been downloaded or applied to 13.08.
A permitted 13.08-compatible `.usmap` is the next required schema input.

See [the result](docs/FMODEL_APPROVED_RESULT.md) and
[fresh verification](docs/fmodel-approved-final-verification.json).
All six decoded blocks reproduce exactly, four synthetic protocol tests pass,
and 226 baseline source files, the frozen editor and original replay are unchanged.
There are no usable geometry exports or true first-person frame yet. This pass
uses private offline tools separately from the frozen editor; no public publishing
or asset distribution occurred.


The [mapping compatibility investigation](docs/MAPPING_COMPATIBILITY_13_08.md)
identifies the exact publicly reachable 800,856-byte 13.06 schema candidate.
Its older label does not establish incompatibility with 13.08. A private download
and scoped offline trial remain pending explicit authorization; no mapping body
was fetched or applied.


## Completed private schema trial

The [authorized 13.06 mapping trial](docs/MAPPING_TRIAL_13_06_RESULT.md) now exports
two actual first-person skeletal models with validated geometry and weights.
Materials/textures and complete Pitt map surfaces remain absent. A documented
format-5-to-4 representation preserves all schema bytes because optional version
metadata is absent. No new software was downloaded; no true first-person frame
is claimed. Earlier pending-download notes are historical.


## Actual local asset preview

The [Pitt local asset pass](docs/PITT_LOCAL_ASSET_PREVIEW.md) now has two actual-asset
screenshots, ten verified mesh exports, 23 material descriptions and 52 textures.
All 28 scene material overrides and 32 placement basis checks pass. The eight
selected scene components contain 8,085 triangles. Shader effects, true replay
camera/cosmetics and animated firing pose remain unverified. The frozen editor
and release assets are unchanged; all recovered assets stay private.


The [combined first-person asset preview](docs/COMBINED_FIRST_PERSON_PREVIEW.md)
now uses decoded real asset poses. Camera eye/lens, attachment semantics and
replay animation phase are explicitly approximate. All three screenshots are
saved privately in Library for phone delivery. Frozen UI/releases remain unchanged.
