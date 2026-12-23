# Animation kit

Builds the shared third-person clip library (`clips-library.json` + `clips-library.bin`) from your own installation: locomotion,
crouch, jumps, turns, aim offsets, deaths (shared ones and each agent's own ability deaths) and each default weapon's hold, fire,
reload and equip animations, all on the shared character skeleton. Every recorded player's body is animated from this one library.

It does not launch the game, use the network, read keys or write inside the installation. The game must be closed. The library is
game-derived data for local use only; never publish it.

## Use

```powershell
# once: build the exporter against the native reader dependency folder
.\AnimationAssetExport\build.ps1 -Bundle <dependency folder>

$env:MVM_PAKS   = '<game>\live\ShooterGame\Content\Paks'
$env:MVM_USMAP  = '<mappings for that exact build>.usmap'
$env:MVM_BUNDLE = '<dependency folder>'
python animkit.py run --out <new folder>
```

`run` does four things and keeps every intermediate file in the new folder:

1. `listing`: the package paths under the character folder and the equipment folder (paths only).
2. `export.job.json`: the packages chosen from that listing by folder. Nothing is hand-listed, so the job follows the build.
3. `export`: one guarded offline export. Packages that hold no animation, or animate another skeleton (the guns' own parts),
   are recorded as skipped.
4. `library`: `clips-library.bin`, `clips-library.json`, `library-manifest.json` and `clips-validation.json`.

To use the library, close the app and copy `clips-library.bin`, `clips-library.json` and `library-manifest.json` into
`<app>\source-players\library\`. The app then reads the body library from there; the files it shipped with are left as they
are, so replays prepared earlier keep opening. Deleting that folder goes back to the shipped library.

The steps can be run one at a time: `animkit.py listing-job <new-file>`, `animkit.py jobs <listing.json> <new-file>`,
`build_clip_library.py <export-dir> <new-out-dir>`.

## What the files hold

- `clips-library.bin`: a 32-byte header, then one block per clip of float32 `[frame][bone][qx,qy,qz,qw,tx,ty,tz,sx,sy,sz]` in
  bone-local space (centimetres, left-handed Z-up).
- `clips-library.json`: the skeleton's bone table and sockets; for every clip its name, source package, frame count, length, key
  rate, which bones carry keys, additive type and reference pose, the bones that are not usable as absolute pose, and its
  offset in the binary; every blend space with its samples; every montage with its slots, sections, notifies and its own
  serialized properties.
- `clips-validation.json`: the checks that ran, every problem, counts, and references that point outside the library.

Additive clips are stored as absolute poses (the additive accumulated onto its reference frame), not as deltas. Which clip plays
when, its phase and its blend weights are not in the game files this kit reads; the app infers them.

## Ability creatures

`stage_creatures.py` makes the animations of Gekko's Wingman and Thrash (`creatures.json` + `creatures.bin`) from the same exporter.
`../agentkit/prepare_characters.py --effects <effects bundle>` runs it when that bundle holds their meshes. A clip the installed game
lacks is named in the run's `characters-manifest.json`; without its run clip a creature is left out. Which clip plays is inferred by
the app. From exports of a 13.11 install the result equals the set the app used before to within float rounding.

## Checks

`python test_animkit.py` covers the folder rules and the packer, `python test_stage_creatures.py` the creatures, both on synthetic
data; they read no game files.

Status 2026-11-11: one complete `run` on a 13.10 install exported 1,792 of 1,928 chosen packages with no failures (136 skipped:
105 on another skeleton, 31 without an animation) and packed 1,510 clips, 121 blend spaces and 164 montages (159 MB) in under a
minute. Against the library the app used until now (791 clips, built from a hand-kept list on an earlier build): all 791 clips
are present with equal values and equal bone masks, and all 28 death montages are present: 27 are equal, and one agent ability
death differs by under 0.02 ms in length and in the rounding of its notify times. With that library swapped into a test copy of
the app, the playback check (78) and the body animation check (604) pass. A frame with other players in view has not
been compared yet.
