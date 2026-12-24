# Sound tools

## Gun and footstep sounds

`prepare_sounds.py` makes the clips the Studio plays for shots, reloads, drawn guns, footsteps, jumps and landings, from your own installation:

```
python -B tools/audiokit/prepare_sounds.py --out <work-folder> --pack <new-folder> --build-scan <build-scan.json> [--wanted <list.json>]
```

**Sounds** in Director's Prepare window runs it; the set takes about a minute and 250 MB. By hand it needs the
map kit's environment variables (see `../agentkit/README.md`) and `MVM_SOUND_EXPORT`, the program built from `SoundAssetExport`.

- The game's effects name their sound events, and the sound banks say what each event plays. Banks and recorded sounds are read where they lie
  unencrypted in the `.pak` files, so no key is needed. What cannot be read that way is named under `left_out` in `sounds-manifest.json`.
- `--archive-key-from-input` reads an archive key you type yourself from standard input and opens the missing files with it. The key is not
  shipped, saved, logged or put on a command line.
- A sound that lies in an archive without a name is found by the exact size its bank states, and only beside enough others of the same gun or
  shoe. Where more than one entry fits, none is taken.
- Each agent has its own steps, as its class in the game names them. The ground is not told apart yet: every step has the bank's usual ground.
- Clips are made from the levels, delays and variants of the banks for a listener close by. Distance, direction and the choice of variant are
  the app's, so the mix is close to the game's and not the same.
- `--wanted` names what matches recorded, as `{"schema": "mvm-sounds-wanted-1", "effects": ["/Game/.../FXC_Name"], "skins": [{"skin": "/Game/...", "level": "/Game/..."}]}`.
  **Prepare this match** writes it, with everything the last set was asked for. Each effect gets the sounds it names itself or takes from the effect
  it is made from: abilities, the spike, knives, orbs and the shots of skins. Each skin gets the sounds of its own reload and draw. The set may
  grow by 2 GB at most; what does not fit is named.
- A sound that goes on until it is stopped is kept as its own repeating clips. A sound that only allies, enemies or the player hear is left out,
  because a replay does not say who heard it.
- `catalog.json` tells the app what has no sound: `silent` are effects without any in the game, `lacking` those with one that could not be used.
- The sounds a player hears for a hit and for a headshot are the ones the game's base character names.
- `"lines"` of the list are recorded voice lines of agents and announcers, by the name of their sound event. They are made in the language that is installed.
- `"scene": true` looks up the beat and the charge of the planted spike and the sound of a kill in the packages that play them. A skin's own kill sound is found through the data of its kill banner. What names no sound, or several without saying which, is in `left_out` and in `unfound` of the catalog, with the names.
- Not covered: music.

The finished folder is game-derived data for the PC it was made on.

## Decoder audio observations

`capture_decoded_observations.py` preserves bounded schema-9 decoded effect RPC
observations, including their original payload and native clock fields. It reads
only an existing decoder export. Use Python 3.12 or later:

```
python capture_decoded_observations.py --export <decoder-output> --app-root <existing-private-work-folder> --output <work-folder>/audio-observations.json
python -B -m unittest discover -s tools/audiokit -p "test_*.py"
```

Output is exclusive, contained beneath the supplied app root, and pins both input
files. Paths through symlinks or junctions, duplicate JSON keys, nonfinite numbers,
oversized records and mismatched event counts are rejected. Inputs are read-only.

### What this does not establish

The distinct `mvm-decoded-audio-observations-1` schema is diagnostic evidence,
**not** `mvm-native-audio-events-1`, a native audio bank, or a playable Studio layer.
Effects may be visual-only. Decoder traversal completion is not complete audio
capture. Native event bindings, selected media and audible times remain null.
Do not pass this file to the replay pack's `--audio` argument.

Native capture additionally requires raw selector evidence and native-property
validation; playable audio requires proved event-to-bank membership, original
media and a supported timing/listener/selection policy. Those inputs are not
provided by the current decoder JSON export. No archive parsing, native media,
synthetic replacement, guessed clip or private game data ships here.

The function families follow the existing native capture contract and decoder
`ReplayEventJsonWriter.WriteRpc` export. Prefix matching only scopes observation;
it does not assign an audio meaning to a field or event. Developer tests use
synthetic data only. License: repository GPL license.

Bounds: 2 GiB expanded stream, 2 MiB per record, 100,000 selected observations,
128 MiB output. The original 512 MiB stream ceiling rejected an existing Lotus
export after 112,702 rows; the 2 GiB ceiling permits that known export while
retaining streaming input and bounded output. The full existing export produced
189,646 source rows and 15,140 observations, with zero playable events. This is
an observation smoke test only, not an audio support or rendering test.

Remaining upstream integration: raw RPC payload/field-bit capture with package-map
context; cooked-property evidence pins; complete field-consumption VO decoding;
then validated VO Event GUID/package mapping. The current decoded JSON does not
retain that raw capture contract. Even after those steps, event-to-media bank
membership and native timing/listener policy must be supplied independently.
