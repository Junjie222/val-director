# Bounded replay decoder

This maintained wrapper exports generic schema-8 streams from the installed
parser. The eight `JsonExport` writers are copied without edits from
`desktop/devtools/decoder-13.08/parser-13.08-source/src/CliReader/JsonExport`
in this checkout. `Program.cs` promotes the bounded local wrapper: input
256 MiB, working set 800 MiB, elapsed 120 seconds, output 1 GiB including an
8 MiB audit reserve. It sets BelowNormal priority and requires a new output
directory inside the repository. Existing output junctions/symlinks are refused.

Build using the existing .NET 10 SDK and an explicit repository-local parser
library directory. `ParserLibraryDirectory` must contain `Replay.Encoding.dll`,
`Replay.Models.dll`, `Replay.Unreal.dll`, `Replay.Valorant.dll`, `OozSharp.dll`,
`Microsoft.Extensions.Logging.Abstractions.dll`, and
`Microsoft.Extensions.DependencyInjection.Abstractions.dll`. Dependencies are
copied to the output by MSBuild. `NuGet.Config` clears all package sources;
there is no installation or download step. Build/test TEMP, TMP, DOTNET_CLI_HOME,
and NuGet cache locations must remain under the repository `.local/` tree.

```powershell
dotnet restore DecoderCli.csproj --configfile NuGet.Config -p:NuGetAudit=false
dotnet build DecoderCli.csproj -c Release --no-restore -p:ParserLibraryDirectory=<absolute-local-library-directory>
```

The preparation bundle packager receives the entire compiled output directory.
Use `BoundedReplayDecoder.exe metadata <replay.vrf> <new-directory>` for support
and native map metadata, then `export` for gameplay streams. Both are offline.
The interpreter/runtime must already be installed; the worker never installs
one. Do not run full traversal beside the user's preview or without the serial
resource queue grant.

A process outcome of `completed` describes traversal, not gameplay fidelity.
The promoted exporter additionally refuses to commit a manifest unless the
parser reports `Completed`, zero diagnostics, and unchanged source bytes.
Consumers must independently enforce the same schema/outcome/identity gates,
validate products, and verify all published file pins before reporting Ready.
