# Decoder audio observations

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

## What this does not establish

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
