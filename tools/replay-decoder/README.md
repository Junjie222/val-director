# Replay preparation decoder

This is the source-built bounded offline decoder used by the preparation worker.
It vendors the required parser library projects from
`michel-giehl/ValorantReplayParser` at commit
`df428f6ca4ce050589f77ff0cbb545787440f341`, plus four patches in `patches`:
`record-effect-container-packages.patch` (recorded effect packages),
`stand-in-payload-transform.patch` (the `as=` option below),
`team-state-and-optional-fields.patch` (teams, round results of every round mode,
knife skins, gun attachments and the optional fields below) and
`voice-lines.patch` (the recorded voice lines of agents and announcers, and the
beeps of the planted spike). No prebuilt parser DLL
folder is needed. The bounded wrapper and JSON stream exporters match the
maintained preparation decoder; the wrapper's write boundary is now explicit.

## Build

Use the .NET 10 SDK on Windows x64. Restore uses only nuget.org. The project
references vendored source and pinned packages; keep the package lock files.

```powershell
dotnet restore tools/replay-decoder/DecoderCli.csproj -r win-x64 --locked-mode --configfile tools/replay-decoder/NuGet.Config
dotnet publish tools/replay-decoder/DecoderCli.csproj -c Release -r win-x64 --self-contained false --no-restore -o <new-output-directory>
```

The output runs on the .NET 10 runtime, which the Studio needs as well; `--self-contained true` bundles the runtime instead. Copy the complete publish directory, not
just the executable. Runtime notices are under `licenses` and should accompany
the binary. Do not include generated replay products with the distributed tools.

## Run

The worker sets `MVM_PREPARATION_APP_ROOT` to its owned data root. A direct CLI
caller must also set it explicitly to an existing non-volume directory. Output
must be a new directory strictly beneath that root; reparse points in its
ancestry are rejected. Input replays can live elsewhere and are read-only.
No `AGENTS.md`, source checkout, game process or network is needed at runtime.

```powershell
$env:MVM_PREPARATION_APP_ROOT = '<owned-output-root>'
BoundedReplayDecoder.exe metadata '<replay.vrf>' '<owned-output-root>/new-metadata'
BoundedReplayDecoder.exe export '<replay.vrf>' '<owned-output-root>/new-export'
```

A replay version without its own payload transform is refused. `metadata` then
lists `untested_candidates`: registered versions worth trying, only when the
replay, network and engine format match. `export <replay> <out> default
as=<version>` tries one. A wrong transform fails on the first field it cannot
read, and only a complete read without diagnostics writes a manifest. The run
result names the version used in `stand_in_version`; callers must mark such a
match as not tested. `test_versions.py` checks this with edited copies of a
small 13.01 replay.

Some fields are optional: the game state, player states, team states, combat
reports, guns, knives, voice lines and the beeps of the spike. Such a field that cannot be read is left out from that
moment on and listed in the manifest as `dropped_optional_fields` with its export
group, name, message and time; the export still completes. Treat a listed field
as not recorded, also where earlier rows carry a value. The link from a player to
its character stays required, and so does every other field: those still end the
export. A stand-in version is only accepted when nothing was left out.
`tests/ReplayDecoder` checks this with made-up payloads.

Limits follow the size of the replay: 800 MiB plus twice the input for the
working set, 10 minutes plus 30 seconds per MiB elapsed, and 1 GiB or 24 times
the input for output, including an 8 MiB audit reserve. Input is limited to
1 GiB. While it exports, the decoder prints `progress <0-100>` lines from the
replay timeline. Completed traversal is not proof
of full gameplay semantics or rendering parity. Consumers must verify identity,
completion, diagnostics, file pins and all layer-specific validation.

## Licensing

The Director wrapper is GPL-3.0-or-later. Vendored parser and original JSON
exporter code retain their upstream MIT license. The parser's vrfkit and
ValCoach notices are in `vendor/ValorantReplayParser/THIRD-PARTY-NOTICES.md`.
OozSharp 3.0.1 uses MIT; Microsoft.Extensions packages and .NET runtime use MIT
with accompanying third-party notices. Preserve all notices when packaging.
