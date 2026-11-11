# Changelog

Valorant Director is a pre-alpha source preview. Entries describe what changed and what was checked; "checked off-screen" means the automated checks and rendered frames in this repository's test runners, not a hands-on session.

## 0.1.0 pre-alpha (unreleased)

### Added

- **Prepare map (start screen).** Opens a window that builds a map's geometry, baked lighting, environment, sky and materials from your own install: pick the VALORANT live folder, the mappings file for the installed build and the map (Pearl, Haven, Lotus or Corrode fill in the native package). It runs one preparation at a time with the game closed, checks the installed build and the mappings against the tool bundle's pins before reading anything, refuses when the game is running or when memory or disk space is short, can be cancelled, keeps a receipt for every stage and adds the map only after the finished pack passes its checks. The preparation tools are not part of the build yet; without them the window says so and its action is disabled. Checked off-screen: 16 service tests with stand-in tools (`tests/MapPreparation`) and a rendered frame of the window; no real map has been prepared through this window.
- **World abilities for twelve more agents, when the ability bundle carries them.** Chamber, Omen, Deadlock, Raze, KAY/O, Skye, Fade, Killjoy, Hush, Phoenix, Sova's drone and Iso's moving cover are presented with the same rules as the agents already covered. Aids the game shows only to the owner or the owner's team are left out of world views: range and placement indicators (Chamber's teleport range disc), the guide meshes of Hush's redirected throws and the hologram of Killjoy's cloaked nanoswarm. A component's overlay material no longer replaces the mesh's own surface (the nanoswarm drew solid magenta). Omen's smoke reads its dome textures as masks and takes its dark colour from the effect's own emitters, because the material's colour is not in the exported data; `MVM_OMEN_DOME_TINT_OFF=1` draws the raw masks. Raze's and KAY/O's thrown projectiles are not placed yet (the replay records only the launch), and several of the new classes are still rough (flat colours, an untextured piece). Looked at off-screen with `--capture-ability-classes`; coverage measured with `--audit-abilities`.
- **Actors.** Scene objects > Actor stands any loaded agent holding a weapon on the map, apart from the recorded players. Its position and facing are keyable, and walking, running and strafing come from the keyed path. Shoot, Burst, Reload, Equip, Jump and Die are set at the playhead, and a list of them moves the playhead to each and removes one; aim pitch, crouch and aim down sights are keyable. Die plays the chosen standing death, the gun falls to the floor and the body stays where it fell. A weapon skin with a third-person model can be chosen. Walk to view and Run to view key a move to the floor point the camera looks at, and Aim at view turns the actor toward it. Actors are drawn in the viewport and in Fast and path-traced renders. The pose comes from the same inferred third-person animation graph the recorded players use; a shot draws a simple flash and tracer rather than the gun's own muzzle effect; the dropped gun's fall and the jump's arc are presentation values, not physics; abilities are not included. `MVM_ACTORS_OFF=1` leaves actors undrawn and `MVM_ACTOR_GUN_DROP_OFF=1` keeps a dead actor's gun in its hand. Checked off-screen (`--verify-actors-gpu`, `--verify-actors-studio`).
- **Odin and Outlaw.** Both guns are drawn from their own assets in first person (idle and fire) and third person. Third person borrows the Ares and Marshal hold animations until their own are exported. Equip, reload, aim and the Odin's magazine are not included yet. `MVM_RESTORED_GUNS_OFF=1` leaves both undrawn.
- **Select several campath keys.** Drag empty space in the campath lane to highlight keys; Shift or Ctrl adds to the selection; Delete removes the selection in one undoable step.
- **Shot render range.** A Shot render runs from the first campath key to the last. A Player POV render still uses the work area, as does a campath with fewer than two keys. `MVM_SHOT_RANGE_WORK_AREA=1` restores the work area for Shot renders.
- **Version on the start screen.**
- **Camera graph.** The Graph button on the timeline (also View > Camera graph) shows the active campath's position, rotation, FOV and travel speed as curves, drawn with the same interpolation playback and renders use. Drag a key up or down to change that channel's value and sideways to retime it (Shift keeps the drag to one direction); the edit is one undo step. Click a channel to work on it, click its swatch to show or hide it.
- Hush and Fade appear under their display names.
- Recorded ability effect packs are found under the folders listed in `MVM_DATA_ROOTS`.
- **World abilities from a per-build effect pack.** The pinned effect pack for a replay's game build (`packs/recorded-vfx/<build>/`) can now also carry world-actor classes (smoke zones, projectiles, ability pawns). They are drawn from that pack's own assets, exported from the same build as the replay, in the raster and path-traced views. `MVM_PINNED_WORLD_ACTORS_OFF=1` limits the pack to recorded player effects, as before.
- **Per-class patch claims for the shared ability bundle.** The bundle's manifest can list, for a newer replay patch, the ability classes whose bundle entries were rebuilt from that patch's install and found equal (`scoped_replay_builds`, each claim pinned to an evidence file inside the bundle). On that patch only those classes' world actors are drawn; first-person ability viewmodels, ability animations and every other class stay off. `MVM_SCOPED_ABILITY_CLAIMS_OFF=1` ignores the claims.

### Changed

- Recorded players raise their gun to the eye in third person while they are scoped in. The scope state is recorded; the raised hold is the weapon's own aim-down-sights pose, and the 150 ms raise and 120 ms lower are estimates. Weapons without that pose stay at the hip. `MVM_TP_ADS_OFF=1` keeps every recorded player at the hip as before. Checked off-screen (`--verify-tp-ads-gpu`).
- The Studio now runs the same way started directly as through a launcher script: the GPU first-person view and the other launcher settings are built-in defaults for an ordinary start (a value set in the environment still wins; command-line check modes are untouched). Before, a double-click on the exe ran without the GPU first-person view and renders refused to start.
- `Start Valorant Director.cmd` is copied next to the app. It starts the Studio and, when Microsoft's .NET 10 Desktop Runtime is missing, offers to download and install it (Microsoft's installer, run only if its signature is valid) or to open the download page.
- Scene keys hold their first value before the first key and their last value after the last key.
- A recorded ability effect on a player now draws the emitters this route can place and leaves out the ones it cannot (world-space emitters, ones that orbit or need the owner's velocity or team), instead of dropping the whole effect when one emitter is unsupported. `MVM_RECORDED_VFX_WHOLE_SYSTEMS=1` restores the earlier rule.
- Recorded movement modes are read per pawn lifetime, so a replacement character does not inherit the earlier one's state.
- Class names recorded by newer replays (for example `AssaultRifle_AK`, `LugerPistol`) resolve to their weapon.

### Fixed

- Clove's hair no longer has see-through holes where the hair clips are. Its texture alpha is a highlight mask, not opacity, and the game's material is opaque. `MVM_NATIVE_BLEND_OVERRIDES_OFF=1` loads it as before.

### Known gaps

- Frenzy, Stinger, Bucky and Judge are not drawn.
- Most agent abilities are not reconstructed. Game audio is not recovered.
- Map and agent data must be prepared from your own install; the preparation workflow is not complete.
