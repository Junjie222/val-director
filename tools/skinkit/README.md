# Skin kit

Makes the weapon skins, knives and buddies of one or more replays from your own installation. Only what the replays recorded is
exported, and what one replay already brought is not made again for the next.

It does not launch the game, use the network, read keys or write inside the installation. The game must be closed. The skins are
game-derived data for local use only; never publish them.

## Use

```powershell
$env:MVM_PAKS   = '<game>\live\ShooterGame\Content\Paks'
$env:MVM_USMAP  = '<mappings for that exact build>.usmap'
$env:MVM_BUNDLE = '<dependency folder>'
$env:MVM_CHARACTER_EXPORT = '<CharacterAssetExport.exe>'
$env:MVM_ANIMATION_EXPORT = '<AnimationAssetExport.exe>'
python prepare_cosmetics.py --out <work folder> --pack <packs>\cosmetics --build-scan <build-scan.json> <cosmetic-data.json>...
```

`cosmetic-data.json` is the cosmetics layer of a prepared replay (`tools/replaykit/build_stream_cosmetics.py`). The run can be stopped
at any time; the same command goes on where it was. `--minutes <n>` ends it by itself after that time (exit code 75, nothing is lost),
`--limit <n>` makes only the most used skins.

## Result

One folder per recorded combination of skin, upgrade level and colours, and one per buddy: `<packs>\cosmetics\<key>\`. `skin.json` names the skin as the game does, lists every file with its hash, and lists the parts that were left out with the
reason. Files that skins share (textures above all) are stored once in `<packs>\cosmetics\library\` on drives with hard links. A skin the
game itself shows as the plain gun gets a record without models. `cosmetics-report.json` sums up the last run.

The app calls it with `--tuples <list.json>` in place of replays: `{"schema": "mvm-cosmetic-tuples-1", "tuples": [{"key", "skin", "level",
"chroma", "class_path", "primary"}]}`, a buddy as a row with its charm under `skin` and an empty `chroma`. `class_path` and `primary` name the
weapon; the magazine, the silencer, the scope and most animations come from it. The folder then ends with `cosmetics-manifest.json`
(`mvm-cosmetics-1`: `kit`, `made`, `left_out`, `files`) and holds nothing but the finished skins.

`KIT` in `stage_skin.py` and `Kit` in `Characters/PreparedCosmetics.cs` are one number. Raise both when older skins have to be made again.

A skin that cannot be made is left out and named; it never stops the others. The app then shows the closest prepared one of the same
skin, or the plain gun, and says so.

## What is read from where

- `skinkit.py`: the classes. Which meshes, materials, magazines, scope, silencer and zoom sight a skin has at its level and in its
  colours, and which animation each state plays, all from the game's own records; there is no list of skins.
- `stage_skin.py`: the folder. Montages become cuts of their sequences; meshes keep their geometry.
- Not made: sounds, particle effects, moving extra meshes of some skins, kill effects and finishers.

Tests (made-up data only): `python -B -m unittest tools/skinkit/test_skinkit.py`
