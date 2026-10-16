from pathlib import Path
import hashlib,json,shutil,struct
work=Path(__file__).resolve().parent;root=work/'mapping-trial'
project=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM')
original=root/'VALORANT_13.06_zs.usmap';raw=original.read_bytes()
assert len(raw)==800856 and hashlib.sha256(raw).hexdigest()=='5555dd628883df9d9f68272a2099e4f7bfc15bcdcc8cb9bf31216a61bb1174dc'
assert raw[:3]==bytes.fromhex('c43005') and struct.unpack_from('<I',raw,3)[0]==0
compression=raw[7];compressed,decoded=struct.unpack_from('<II',raw,8)
assert compression==3 and compressed==len(raw)-16 and 0<decoded<32*1024*1024
# The inspected upstream v5 reader adds only FEngineVersion inside the true
# HasVersioning branch; this candidate's false branch has identical layout.
assert (root/'current-usmap-properties.txt').read_bytes()==(root/'pinned-usmap-properties.txt').read_bytes()
compatible=bytearray(raw);compatible[2]=4;target=root/'VALORANT_13.06_format4_no_version_metadata.usmap';assert not target.exists();target.write_bytes(compatible)
assert len(raw)==len(compatible) and raw[:2]==compatible[:2] and raw[3:]==compatible[3:]
packages=root/'package-copies';assert not packages.exists();shutil.copytree(project/'assets/fmodel-recovered-packages',packages)
copies=[]
for path in sorted(packages.rglob('package.zen')):
 source=project/'assets/fmodel-recovered-packages'/path.relative_to(packages)
 assert hashlib.sha256(path.read_bytes()).digest()==hashlib.sha256(source.read_bytes()).digest()
 copies.append(dict(path=path.relative_to(root).as_posix(),bytes=path.stat().st_size,sha256=hashlib.sha256(path.read_bytes()).hexdigest()))
metadata=root/'global-metadata-copy';assert not metadata.exists();metadata.mkdir()
for name in ('global.utoc','global.ucas'):
 source=Path(r'E:\Riot Games\VALORANT\live\ShooterGame\Content\Paks')/name;assert source.stat().st_size<8*1024*1024
 out=metadata/name;shutil.copy2(source,out);assert hashlib.sha256(source.read_bytes()).digest()==hashlib.sha256(out.read_bytes()).digest()
 copies.append(dict(path=out.relative_to(root).as_posix(),bytes=out.stat().st_size,sha256=hashlib.sha256(out.read_bytes()).hexdigest(),purpose='Copied script-object metadata, not other asset package payloads'))
record=dict(magic='0x30c4',original_format_version=5,engine_versioning_present=False,compression_method='ZStandard',compressed_bytes=compressed,declared_decoded_bytes=decoded,header_bytes=16,length_matches=True,adapter='One-byte format-header conversion 5 to 4 only when HasVersioning=false; original preserved and compressed schema payload byte-identical',converted_sha256=hashlib.sha256(compatible).hexdigest(),changed_byte_offsets=[2],schema_payload_sha256=hashlib.sha256(raw[16:]).hexdigest(),property_reader_source_identical=True,copies=copies)
(root/'structure-and-copy-verification.json').write_text(json.dumps(record,indent=2),encoding='utf-8');print(json.dumps(record))
