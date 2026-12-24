# First-person kit

Builds the shared first-person weapon library from your own installation: every default weapon's first-person mesh with its
magazines and scope, the arm clips and weapon clips of each weapon, which clip each weapon plays in each state (idle,
movement, aim-down-sights, equip, fire, reload), and the zoom sight that opens on a weapon while aiming. Agents' arms are not part of it; the agent kit makes those.

It does not launch the game, use the network, read keys or write inside the installation. The game must be closed. The library is
game-derived data for local use only; never publish it.

## Use

```powershell
# once: build the two exporters against the native reader dependency folder
..\agentkit\CharacterAssetExport\build.ps1 -Bundle <dependency folder>
..\animkit\AnimationAssetExport\build.ps1 -Bundle <dependency folder>

$env:MVM_PAKS   = '<game>\live\ShooterGame\Content\Paks'
$env:MVM_USMAP  = '<mappings for that exact build>.usmap'
$env:MVM_BUNDLE = '<dependency folder>'
python povkit.py run --out <new folder>
```

`run` keeps every intermediate file in the new folder:

1. `listing`: the package paths under the equipment folder (paths only).
2. `jobs`: the export jobs chosen from that listing by folder. A weapon is any folder under `Equippables/Guns` that holds a
   default first-person mesh named after it, plus the default melee. Nothing is hand-listed, so the jobs follow the build.
3. `classes-N`: the packages beside each weapon's class, read as metadata.
4. `meshes-<Weapon>`: one short export per weapon (mesh, magazines, scope, materials, textures). Mesh and texture conversion
   is the step that needs the most memory, so each weapon runs on its own.
5. `arms-clips`, `gun-clips`: every package of each weapon's first-person animation folder, exported once on the arms' skeleton
   and once on the weapons' skeleton. Each export records what belongs to the other skeleton as skipped.
6. `sight`, `sight-clips`: the shared zoom sight (its class, mesh, materials, lens frame and opening clips) and each weapon's own
   records of its attachments. Only made when the listing holds all of it.
7. `library`: `pov-manifest.json`, `pov-animations.bin`, `state-bindings.json`, `pov-validation.json`, `weapons/`, `attachments/`,
   `sights/`.

To use the library, close the app and copy the contents of `library` into `<app>\source-pov\local\`. Where the app has no
first-person library of its own, this one is the library. Beside a shipped library it adds only what that one lacks (a weapon
it does not hold, a weapon state it has no clip for) and changes nothing the shipped one holds. Deleting the folder, or setting
`MVM_POV_LIBRARY_BUNDLED=1`, goes back to the shipped library alone.

The steps can be run one at a time: `povkit.py listing-job <new-file>`, `povkit.py jobs <listing.json> <new-dir>`,
`stage_pov.py <run-dir> <new-library-dir>`.

## How a state's clip is chosen

From the weapon's own class, down its chain of parent classes:

- idle pose, idle loop, run, walk and crouch-walk, and the aim-down-sights pose: the class's animation slot tables for the
  arms, the alternate mode and the weapon;
- equip, fire, reload: the effect its readying, firing and reload state starts, and the montage that effect plays on the arms
  and on the weapon (the montage's first segment is the clip);
- where a class names no effect for a state, the clip beside the idle pose with the state's usual name; `state-bindings.json`
  records which rule gave each clip;
- a static magazine: the mesh the class sets on its magazine component, on the socket and at the offset the shared weapon
  class gives that component. Scopes and skinned magazines are placed by their name;
- the weapon's own third-person clips (states `tp_equip`, `tp_fire`, `tp_reload`): the clip the same effect plays on the
  weapon in third person, else the clip of that name in the weapon's third-person folder. These move the magazine out of
  the weapon, down to the hand and back, in step with the body's reload clip.

How far a weapon zooms comes from its class too: `zoom_levels` holds the field of view of the world and of the arms and weapon for
each zoom step, and `scope_from` says how far the zoom has come when the picture of a scope takes the weapon's place (only for
weapons with a real scope). A weapon that cannot aim has neither.

`scope_picture` is what is seen then: the game draws a flat card with the scope's housing and leaves the weapon out. `picture` is the
card's colour, `mask` says in its blue channel where the card is solid (from `clip` on); the lens and everything around the housing are
open. Its material is the one the card's mesh names, else the weapon's own scope material (the Warden's card names none).
Its size in the view is not in this data. Skins with a scope picture of their own are not covered.

When in a clip the game starts a state, and how clips blend, is not in this data; the app infers it.

## The zoom sight

`library/sights/` holds `sight-manifest.json` (`mvm-pov-sights-1`), `sight-animations.bin` and `library/`; every file is pinned by
its SHA-256. It is the default sight only: `by_variant` is empty and skins are not covered.

- The mesh, the socket and the lens effect are read from the sight's own class and the one it derives from.
- A weapon has the sight when its asset record names an attachment whose own record names this sight. Only when no weapon's
  record does, a fixed list is used; `by_weapon_basis` says which it was.
- The lens frame is the part of the lens effect that stays lit, with its colour and mask baked into one texture. The opening
  flash and the light beams on the wings are not made.
- When a package is missing, an export fails or a record has an unknown form, the weapons are made without the sight, and
  `pov-validation.json` gives the reason under `sight`. A run over agents and guns repeats it in `characters-manifest.json`
  under `guns_left_out`.

## Checks

`python test_povkit.py` covers the folder rules, the job writer, the stager and the zoom sight on made-up data; it reads no game files.

Status 2026-11-13: one complete set of exports on a 13.10 install found all 21 weapons, read 364 class packages, exported 44
meshes and 2 x 1,130 animation packages with no failures, and staged 21 weapons, 22 attachments and 328 clip rows from 202
clips (102 MB). Against the library the app used until now (17 weapons, assembled by hand): every one of its 238 default
clip rows is chosen the same, the 147 clips both hold have equal values and equal bone masks, and all 17 weapon meshes are
byte-identical; texture files differ in their encoding. New here: the Frenzy, Stinger, Bucky and Judge, and equip, reload
and movement for the Odin and Outlaw. Not in this library yet: an attachment a weapon is always given through its asset
record (the Ghost's silencer), recoil profiles, and anything belonging to a skin. In a test copy of the app beside the
shipped library, first-person stills of the Odin and Outlaw were looked at, and the playback (78), body animation (604),
ability and ability first-person checks pass. The library on its own was loaded up to its clips and weapon meshes; a whole
replay on it alone has not been played, because every replay on the test machine takes its agents' arms from the shipped one.

Status 2026-11-16: the weapon clip job also takes each weapon's own third-person clips (104 more packages, 52 clips; 19 of the
21 weapons have a reload, the Sheriff and the knife have none). The app draws the third-person weapon from this library's rig
with its magazine, plays `tp_reload` and `tp_equip` on it, and draws a weapon in both views when the library holds its rig, so
the four new weapons are drawn. Looked at in a test copy: a reload in ten steps, every weapon held, and recorded players on one
replay. The third-person fire clips are staged but not played yet.

Status 2026-12-23: the zoom sight was staged from separate exports of a 13.11 install, put together by hand into the form of a
run. Eight weapons name it in their records. Its mesh, materials, clips and lens picture equal the sight made by hand earlier.
The two new export jobs have not run yet, and the app has not drawn a sight made by this kit yet.
