# Mappings tool

VALORANT stores its asset properties without names. A mappings file (`.usmap`) lists the names, types and order of every property, so the map tools can read those assets. This tool builds that file from the game program on disk.

```
Mappings.exe <VALORANT-Win64-Shipping.exe> <new file.usmap> [new receipt.json]
```

It opens the program file read-only and reads the type tables and start-up code inside it. It does not start the game, does not open a running process and uses no network. It stops when the game or Riot Client is running, and it does not write into the game folder or over an existing file.

| Exit code | Meaning |
| --- | --- |
| 0 | The mappings file was written |
| 1 | The file could not be read or written |
| 2 | Wrong use, or an output file already exists |
| 3 | The game or Riot Client is running |
| 4 | This game version stores its type tables in a way the tool does not know |

The receipt holds the SHA-256 of the program and of the mappings file, the detected engine layout and the number of names, enums and types.

Other C# code can compile the files and call `MappingsGenerator.Generate(path)`; see `MappingsGenerator.cs`.

## What was checked

- Game version 13.10 (program SHA-256 `8e6f270fd509b3996685ef986423866796b7b4db12f41eb51c769e50a99a1372`): 2,798 enums, 16,343 types, 2,500,883 bytes, SHA-256 `26c85f792e04313a14749fadebe8a2d3e91768b6d3fc9bc3b1058a3ebbd9d234`. That is byte for byte the mappings file the map tools already used for this version.
- `tests/MappingsTool` builds small programs with known types, reads them back and checks that damaged or unknown input is refused.
- Other game versions were not tried. The tool knows the table layouts of Unreal Engine 5.0 and later.

## Licence

Parts of this folder are under the MIT licence in `LICENSE.txt`; the notice is also in `THIRD_PARTY_NOTICES.md` in the repository root.
