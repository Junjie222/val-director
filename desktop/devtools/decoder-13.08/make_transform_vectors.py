"""Extract reviewed immutable upstream test literals as test data, not executable code."""
import json,re
from pathlib import Path
root=Path(__file__).parent/'parser-13.08-source/tests/Replay.Encoding.Tests/PayloadEncryption'
legacy=(root/'ValorantSeededTransformTests.cs').read_text(encoding='utf-8-sig');native=(root/'ValorantSeededTransform13_08Tests.cs').read_text(encoding='utf-8-sig')
payload=re.search(r'PayloadHex = "([A-F0-9]+)"',legacy)[1];alias=re.search(r'TransformedHex = "([A-F0-9]+)"',legacy)[1]
vectors=[]
for branch,bits,token in re.findall(r'new\("([^"]+)", (\d+), ("[A-F0-9]*"|TransformedHex)\)',legacy):
 vectors.append(dict(branch=branch,bits=int(bits),seed=int(bits)^2,expected_hex=alias if token=='TransformedHex' else token.strip('"')))
native_parts=native.split('public void Apply_MatchesNativeRoutine')[0]
for bits,seed,value in re.findall(r'\[TestCase\((\d+), (0x[0-9a-fA-F]+|\d+)u, "([A-F0-9]+)"\)\]',native_parts):vectors.append(dict(branch='++Ares-Core+release-13.08',bits=int(bits),seed=int(seed,0),expected_hex=value))
unaligned_section=native.split('public void Apply_MatchesNativeRoutine')[1].split('public void Apply_UnalignedExplicitPayload')[0]
unaligned=[dict(bits=int(bits),seed=int(seed,0),expected_hex=value) for bits,seed,value in re.findall(r'\[TestCase\((\d+), (0x[0-9a-fA-F]+|\d+)u, "([A-F0-9]+)"\)\]',unaligned_section)]
if len(vectors)<100 or len(unaligned)!=3:raise ValueError('Expected vector extraction count differs')
path=Path(__file__).parent/'transform-vectors-e86.json';path.write_text(json.dumps(dict(payload_hex=payload,vectors=vectors,unaligned_vectors=unaligned),indent=2)+'\n');print(json.dumps(dict(vectors=len(vectors),unaligned=len(unaligned),source_commit='e86ec408f2b89ea7ddca88ffae03113781d7c482')))
