# Asset reader libraries

The exporters in `tools/` read the installed game's files through CUE4Parse and a few small packages. `tools/Build-Exporters.ps1` builds those libraries from pinned source, then builds every exporter against them.

```
powershell -File tools/Build-Exporters.ps1 -OutputDirectory <new folder>
```

Needed: the .NET 10 SDK, git and about 1 GB of free disk space. The output is

| Path | Content |
| --- | --- |
| `dependencies/` | the libraries, `dependencies.json` with a SHA-256 for every file, and `licenses/` |
| `exporters/<name>/` | one Release build per tool |
| `exporters.json` | which sources and which dependency folder each tool was built from |

Options:

- `-Source <folder>` clones CUE4Parse from a local checkout instead of GitHub. The commit is checked either way.
- `-PackageSource <folder;folder>` restores from local NuGet folders. The lock files fix every package version and hash either way.
- `-Dependencies <folder>` reuses a dependency folder this script made before.
- `-Only <names>` builds some of the exporters.
- `-Animation` also compiles `CUE4Parse-Natives.dll` from the pinned ACL and RTM sources. Only animation exports (`animkit`, `agentkit`) need it. It needs the Visual Studio C++ tools.

## What is pinned

| Part | Version | Licence |
| --- | --- | --- |
| CUE4Parse and CUE4Parse-Conversion, https://github.com/FabianFG/CUE4Parse | commit `7afcbb323c9fd9445d5452856b18b1d732d2dccd` plus `cue4parse-valorant.patch` | Apache-2.0 |
| ACL, https://github.com/nfrechette/acl (`-Animation` only) | commit `414689d5cff4286a7898487a46dc5e48005d38da` | MIT |
| RTM, https://github.com/nfrechette/rtm (`-Animation` only) | commit `d7982f2b2524feeb322f424b29cf43df30b5d5b7` | MIT |
| NuGet packages | `CUE4Parse.packages.lock.json`, `CUE4Parse-Conversion.packages.lock.json` | MIT, Apache-2.0 or BSD-2-Clause; listed one by one in the built `licenses/README.txt` |

## What the patch leaves out

VALORANT's PC files need none of this:

| Left out | SHA-256 | Why it was there |
| --- | --- | --- |
| `crunch.dll` | `ec21a855fe0afea27e5691c93eb6651c037dfec260cb513ef0a352914e2527f0` | crunched textures; no build origin given |
| `Detex.dll` | `a434f5759fadb73bf386e636481e4fddb29e6a2e9c177334c53770a7aba19a7e` | BC6H, BC7 and ETC textures; no build origin given. BC textures are decoded by AssetRipper.TextureDecoder (C#, MIT) instead; ETC (phones) is not supported |
| `tegra_swizzle_x64.dll` | `5bc8faf3290d6c45a0943722835c3fc23e067d943dfddb031f8182a621f27e33` | console textures; no build origin given |
| `ProSpiDecryptor.dll.gz` | `e3adec01beed395f9187694df481af551d74e6c01f380e69f9de73bab252cf8e` | archives of another game; no build origin given |
| `ACE7Key.bin`, `PUBGNameHashMap.json`, `BL4SoundTagsMap.json` | | data for other games |
| SixLabors.ImageSharp | | one 16-bit height map picture for landscapes. Version 3 has a licence that does not fit this project |
| `Utils/CRC32.cs` | | Ms-PL code used by one class for another game; replaced by System.IO.Hashing |

Reading a crunched, console or ETC texture stops with a message that says so.

## Native files that remain

| File | Source | Licence | SHA-256 |
| --- | --- | --- | --- |
| `libSkiaSharp.dll` (writes PNG files) | NuGet package SkiaSharp.NativeAssets.Win32 2.88.9 | MIT, with Skia and its parts under the terms in `licenses/skiasharp.nativeassets.win32` | `9a0d95e8caaa852c70d085af6a40a744242172ad9ea3fd6bc7599875a8a1dbcd` |
| `glfw3.dll` (only in `exporters/AtlasCheck`) | NuGet package OpenTK.redist.glfw 3.4.0.44, the version the Studio ships | zlib | `3dcbeae25f5a38935f00056e14b4a64815a81dd2f14e5a10701be13ca6a56bc3` |
| `CUE4Parse-Natives.dll` (`-Animation` only) | compiled from the pinned sources above | Apache-2.0, MIT | differs per build |

The native part of the Blake3 package is not copied: only archives of other games use it.

## Compressed archives

The game's archives use Oodle compression. They are read by the C# package OodleSharp 0.0.1, which declares the MIT licence. Its source describes itself as a port of the Oodle C++ SDK, so its licence deserves a second look before a wide release. No Oodle DLL is shipped, searched for or downloaded, and the exporters never call the code paths in CUE4Parse that would download one.

## Security updates

The patch raises Microsoft.Bcl.Memory from 9.0.0 to 9.0.14 and pins indirect package versions.
