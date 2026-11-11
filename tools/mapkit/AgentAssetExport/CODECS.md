# Offline codec configuration

## Default: managed OodleSharp, no native codec file needed

Pinned CUE4Parse `7afcbb323c9fd9445d5452856b18b1d732d2dccd`, `CUE4Parse/Compression/Compression.cs`, registers `OodleSharp.OodleDecompressor.TryDecompress` by default. It does not call OodleHelper.Initialize to enable this decoder. The adapter can therefore keep its existing offline path without obtaining or distributing an Oodle native DLL.

Official NuGet metadata for OodleSharp 0.0.1 names [NotOfficer/OodleSharp commit 716d8b9ce3bd74ece37097d2b5e5ef67ef0c48c5](https://github.com/NotOfficer/OodleSharp/tree/716d8b9ce3bd74ece37097d2b5e5ef67ef0c48c5), targets .NET 10 and declares MIT with no package dependencies. Its source is managed unsafe C#, not a P/Invoke wrapper. This identifies a source build candidate. Declared licensing is not a legal audit; the source describes its implementation as ported from the Oodle C++ SDK, which warrants review before a redistribution assurance.

The pinned source includes multiple decoder paths and explicit unsupported cases. Symbol names or a successful build do not establish support for every installed game archive. Validate the actual input compression formats and bounded decoding behavior with owned test inputs later. No native or managed decompression was executed during this investigation.

## Optional explicit native replacement: supported upstream API, not enabled here

If a validated input exposes a managed-decoder limitation, the source-level replacement is:

1. Obtain an explicitly chosen, authorized local codec path and expected SHA256. Check absolute path, file existence, reparse-point ancestry, hash and x64 compatibility before any load. Do not search the game installation automatically or choose the first DLL matching a name.
2. Construct `new OodleDotNet.Oodle(absolutePath)` from pinned Oodle.NET 2.2.0, then pass that object to `CUE4Parse.Compression.Compression.UseNativeOodle(instance)`. Keep it alive until all provider jobs finish and dispose after use.
3. Never call OodleHelper.Initialize/InitializeAsync or DownloadOodleDll methods. Those have an upstream network fallback.
4. Record codec source, exact hash and version in the job receipt. Do not copy it into a release or treat mere presence in an installed game as permission to redistribute it.

The Oodle.NET NuGet metadata pins [commit 6a6b78bc3c145eddd6a3ae139fd95d6678049e12](https://github.com/NotOfficer/Oodle.NET/tree/6a6b78bc3c145eddd6a3ae139fd95d6678049e12), declares MIT and has no package dependencies. Its constructor immediately calls NativeLibrary.Load, so construction executes local native code. It then requires OodleLZ_Compress, OodleLZ_Decompress and OodleLZ_GetCompressedBufferSizeNeeded exports. A decompression-only library may not meet this wrapper contract. Filename alone cannot establish compatibility, ownership or trust.

No native-path option has been enabled in the exporter yet. The current default already uses the managed decoder, and introducing an untested native loader is unnecessary before a real input demonstrates a need. Any agent-run load from an unrecognized source requires the applicable explicit approval before execution. No game installation was scanned and no codec DLL was loaded.

## Evidence

- https://api.nuget.org/v3-flatcontainer/oodlesharp/0.0.1/oodlesharp.nuspec
- https://api.nuget.org/v3-flatcontainer/oodle.net/2.2.0/oodle.net.nuspec
- https://github.com/FabianFG/CUE4Parse/blob/7afcbb323c9fd9445d5452856b18b1d732d2dccd/CUE4Parse/Compression/Compression.cs
- https://github.com/FabianFG/CUE4Parse/blob/7afcbb323c9fd9445d5452856b18b1d732d2dccd/CUE4Parse/Compression/OodleHelper.cs
