# Third-party notices

Valorant Director is licensed under the GNU General Public License v3.0 or later (see [LICENSE](LICENSE)). It builds on the open-source packages and published methods below. Each keeps its own licence.

## NuGet packages

Restored from nuget.org by `ValorantDirector.csproj`. Two are referenced directly; the rest come in as dependencies.

| Package | Version | Licence | Copyright | Project |
| --- | --- | --- | --- | --- |
| SharpGLTF.Core | 1.0.6 | MIT | Copyright (c) 2025 Vicente Penades | https://github.com/vpenades/SharpGLTF |
| OpenTK.GLWpfControl | 4.3.6 | MIT | Copyright (c) 2022 Team OpenTK | https://github.com/opentk/GLWpfControl |
| OpenTK | 4.9.4 | MIT | Copyright (c) 2006 - 2020 Stefanos Apostolopoulos for the Open Toolkit library | https://github.com/opentk/opentk |
| OpenTK.Audio.OpenAL, OpenTK.Compute, OpenTK.Core, OpenTK.Graphics, OpenTK.Input, OpenTK.Mathematics, OpenTK.Windowing.Common, OpenTK.Windowing.Desktop, OpenTK.Windowing.GraphicsLibraryFramework | 4.9.4 | MIT | Team OpenTK (as OpenTK above) | https://github.com/opentk/opentk |
| OpenTK.redist.glfw (GLFW native runtime, `glfw3.dll`) | 3.4.0.44 | zlib | Copyright (c) 2002-2006 Marcus Geelnard; Copyright (c) 2006-2019 Camilla Löwy | https://www.glfw.org/ |

A build copies these packages' assemblies, and the GLFW runtime under `runtimes/`, into the output folder.

### MIT License (SharpGLTF, OpenTK, OpenTK.GLWpfControl)

The MIT License applies to each package above marked MIT, with that package's copyright line as listed:

```
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### OpenEXR half-float conversion (in OpenTK.Mathematics)

OpenTK.Mathematics includes half-float conversion code (`Half`) derived from OpenEXR, Copyright (c) 2002 Industrial Light & Magic, under the BSD 3-Clause License. OpenTK lists it in https://github.com/opentk/opentk/blob/master/THIRD_PARTIES.md:

```
Copyright (c) 2002, Industrial Light & Magic, a division of Lucas Digital Ltd. LLC. All rights reserved.

Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:
* Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
* Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.
* Neither the name of Industrial Light & Magic nor the names of its contributors may be used to endorse or promote products derived from this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### zlib License (GLFW)

```
Copyright (c) 2002-2006 Marcus Geelnard

Copyright (c) 2006-2019 Camilla Löwy

This software is provided 'as-is', without any express or implied
warranty. In no event will the authors be held liable for any damages
arising from the use of this software.

Permission is granted to anyone to use this software for any purpose,
including commercial applications, and to alter it and redistribute it
freely, subject to the following restrictions:

1. The origin of this software must not be misrepresented; you must not
   claim that you wrote the original software. If you use this software
   in a product, an acknowledgment in the product documentation would
   be appreciated but is not required.

2. Altered source versions must be plainly marked as such, and must not
   be misrepresented as being the original software.

3. This notice may not be removed or altered from any source
   distribution.
```

## ACES filmic tone curve

The display tonemap uses the fitted ACES curve (input and output matrices plus the `RRTAndODTFit` rational fit) by Stephen Hill, as published in BakingLab by MJP and David Neubelt: https://github.com/TheRealMJP/BakingLab (`BakingLab/ACES.hlsl`). BakingLab is licensed under the MIT License:

```
MIT License

Copyright (c) 2016 MJP

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Published methods

The renderer and editor implement these published techniques. The constants and formulas come from the cited publications; the code is this project's own.

- **Environment BRDF approximation**: Brian Karis, "Physically Based Shading on Mobile", Unreal Engine blog, 2014. Used for split-sum specular in the raster renderer (`iblSpecular` in `GpuWorldRenderer.cs`).
- **Fitted ACES tone curve**: Stephen Hill, via BakingLab (above).
- **Visible-normal GGX sampling**: Eric Heitz, "Sampling the GGX Distribution of Visible Normals", Journal of Computer Graphics Techniques (JCGT) 7(4), 2018.
- **Hash-based Owen-scrambled Sobol sampling**: Brent Burley, "Practical Hash-based Owen Scrambling", JCGT 9(4), 2020.
- **PCG hash**: Mark Jarzynski and Marc Olano, "Hash Functions for GPU Rendering", JCGT 9(3), 2020, after Melissa O'Neill's PCG family.
- **Wet surfaces**: after Sébastien Lagarde's published wet-surface model (darkening, smoothing and a water film on exposed surfaces).
- **OKLab colour blending**: Björn Ottosson, "A perceptual color space for image processing", 2020.
- **Centripetal Catmull-Rom splines** for camera paths and key tangents.
- **Monotone cubic (PCHIP) interpolation**: F. N. Fritsch and R. E. Carlson, "Monotone Piecewise Cubic Interpolation", SIAM Journal on Numerical Analysis 17(2), 1980, with the slope rule of S. Butland (1980). Used for monotone key interpolation.
- **Edge-avoiding À-Trous wavelet filter**: Holger Dammertz, Daniel Sewtz, Johannes Hanika and Hendrik P. A. Lensch, "Edge-Avoiding À-Trous Wavelet Transform for fast Global Illumination Filtering", High Performance Graphics 2010. Used to denoise path-traced frames.
- **Spherical-harmonic irradiance (cosine-lobe transfer)**: Ravi Ramamoorthi and Pat Hanrahan, "An Efficient Representation for Irradiance Environment Maps", SIGGRAPH 2001. Used for SH3 light-volume lighting.

Some shading reads Unreal Engine 4 data conventions so that data exported from the game displays correctly: HQ lightmap decoding, exponential height fog and SH3 light-volume lighting. Cascade particle modules and animation montage sections are likewise interpreted from exported asset properties. These are this project's own implementations. No Unreal Engine source files or code are part of this repository.

## Replay decoder (`tools/replay-decoder`)

The replay preparation decoder is built from source in this repository. It is a separate program from the Studio and keeps its own licence files.

| Component | Version | Licence | Copyright | Project |
| --- | --- | --- | --- | --- |
| ValorantReplayParser (vendored source under `tools/replay-decoder/vendor/ValorantReplayParser`, with the patch in `tools/replay-decoder/patches`) | commit `df428f6ca4ce050589f77ff0cbb545787440f341` | MIT | Copyright (c) 2026 Michel Giehl | https://github.com/michel-giehl/ValorantReplayParser |
| vrfkit (payload transforms ported inside ValorantReplayParser) | v0.2.0, commit `b85e7f954bfe6d315f7a2a1b0d44713bc3d2519f` | MIT | Copyright (c) 2026 vrfkit contributors | https://github.com/yakisoba0728/vrfkit |
| ValCoach (one payload transform ported inside ValorantReplayParser) | commit `62708dc31d5beac89c588a04502303eade77fbe6` | MIT | Copyright (c) 2026 ValCoach contributors | https://github.com/STarRyx727/ValCoach |
| OozSharp (NuGet) | 3.0.1 | MIT | Copyright (c) 2020-2026 Shiqan | https://www.nuget.org/packages/OozSharp |
| Microsoft.Extensions.Logging.Abstractions and its dependencies (NuGet) | 10.0.0 | MIT | Copyright (c) .NET Foundation and Contributors | https://github.com/dotnet/runtime |

The licence texts are in `tools/replay-decoder/LICENSE`, `tools/replay-decoder/licenses`, and the vendored project's `LICENSE`, `THIRD-PARTY-NOTICES.md` and `third-party` folder. A published decoder should carry them.

## Mappings tool (`tools/mappings`)

The reader for the type tables in the game program contains code under the MIT License, Copyright (c) 2026 Marcel K. The licence text is in `tools/mappings/LICENSE.txt` and must stay with the source and the built tool.

## Sound exporter (`tools/audiokit`)

The decoder for the game's sound format uses the code book file `packed_codebooks_aoTuV_603.bin` under the BSD 3-Clause License, Copyright (c) 2002, Xiph.org Foundation, Copyright (c) 2009-2016, Adam Gashlin. The licence text is in `tools/audiokit/SoundAssetExport/CODEBOOKS-LICENSE.txt` and must stay with the source and the built tool.

## Map preparation tools (`tools/mapkit`)

The exporters under `tools/mapkit`, `tools/agentkit`, `tools/animkit` and `tools/audiokit` use the libraries below. They are not in this repository. `tools/Build-Exporters.ps1` builds them from pinned source, and a build that ships the exporters carries them in `map-tools/dependencies` with every licence text in `map-tools/dependencies/licenses`.

| Component | Version | Licence | Copyright | Project |
| --- | --- | --- | --- | --- |
| CUE4Parse, CUE4Parse-Conversion, changed by `tools/dependencies/cue4parse-valorant.patch`, with the archive keys of other games replaced with zeros | commit `7afcbb323c9fd9445d5452856b18b1d732d2dccd` | Apache-2.0 | Copyright (c) 2026 FabianFG; see its `NOTICE` for the code it contains | https://github.com/FabianFG/CUE4Parse |
| Its NuGet packages | see `licenses/README.txt` in the built folder | MIT, Apache-2.0 or BSD-2-Clause | listed there per package | listed there per package |
| SkiaSharp and `libSkiaSharp.dll` | 2.88.9 | MIT; Skia and its parts under the terms in `licenses/skiasharp.nativeassets.win32` | Microsoft Corporation; Google Inc. and the Skia authors | https://github.com/mono/SkiaSharp |
| ACL and RTM (only in builds with animation export) | commits `414689d5cff4286a7898487a46dc5e48005d38da`, `d7982f2b2524feeb322f424b29cf43df30b5d5b7` | MIT | Copyright (c) Nicholas Frechette and contributors | https://github.com/nfrechette/acl |
| CPython, Windows embeddable package | 3.12 | PSF License Version 2, with the licences of the parts it contains | Copyright (c) 2001 Python Software Foundation | https://www.python.org/ |

CPython's licence file is `python/LICENSE.txt` in each tools folder that carries it.

## Not bundled

- **The .NET runtime** is not part of the source. A release zip carries Microsoft's .NET 10 Desktop Runtime (x64) in `map-tools/dotnet`, unchanged, with Microsoft's `LICENSE.txt` and `ThirdPartyNotices.txt` next to it. A build without it runs on an installed one; `Start Valorant Director.cmd` offers to download that from Microsoft, or see https://dotnet.microsoft.com/download/dotnet/10.0.
- **FFmpeg** is not included. MP4 (H.264) movies are written by Windows' own encoder when there is no ffmpeg. H.265, QuickTime ProRes and videos on in-world screens run an `ffmpeg.exe` that you supply yourself: chosen under Setup, on `PATH`, or in a `media` folder next to the app. FFmpeg is licensed separately by its authors (LGPL/GPL, depending on the build); see https://ffmpeg.org/legal.html. PNG and OpenEXR sequences need no external tools.
- **Python** is not part of the Studio itself; the tools folders of a release may carry the embeddable package listed above. The replay-header reader in `tools`, used only by the older project window, runs on an installed Python 3.11 or later (a python.org install, or `python.exe` on `PATH`) and uses only its standard library.
- **VALORANT game data and replays** are not included and are never distributed by this project. VALORANT and all of its assets are the property of Riot Games, Inc.
