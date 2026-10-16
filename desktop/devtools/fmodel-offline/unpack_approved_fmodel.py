"""Inspect/unpack standard .NET single-file contents from the approved archive.

No application entry point executes; all files derive from the hash-verified ZIP.
"""
from pathlib import Path
import hashlib,io,json,struct,zlib
root=Path(__file__).resolve().parent/'approved-fmodel'
archive=root/'FModel-aug-2026.zip'
assert hashlib.sha256(archive.read_bytes()).hexdigest()=='ce1995fbc876cd0d0f54d3f7af5babc0e949d87fe4c4f2fada55c6e1e062eacc'
exe=root/'extracted/FModel.exe';data=exe.read_bytes()
marker=bytes.fromhex('8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae')
assert data.count(marker)==1
position=data.index(marker);offset=struct.unpack_from('<Q',data,position-8)[0]
assert 0<offset<len(data);stream=io.BytesIO(data);stream.seek(offset)
def exact(n):
    result=stream.read(n);assert len(result)==n;return result
def string():
    size=0
    for shift in range(0,35,7):
        byte=exact(1)[0];size|=(byte&127)<<shift
        if byte<128:break
    else:raise ValueError('string length encoding')
    assert 0<=size<=4096
    return exact(size).decode('utf-8')
major,minor,count=struct.unpack('<IIi',exact(12));assert major==6 and minor==0 and 0<count<=1024
bundle_id=string();deps_offset,deps_size,config_offset,config_size,flags=struct.unpack('<qqqqQ',exact(40))
entries=[]
for _ in range(count):
    file_offset,size,compressed=struct.unpack('<qqq',exact(24));kind=exact(1)[0];name=string()
    assert 0<=file_offset and 0<=size<=64*1024*1024 and 0<=compressed<=64*1024*1024
    assert file_offset+(compressed or size)<=offset
    entries.append(dict(name=name,offset=file_offset,bytes=size,compressed_bytes=compressed,type=kind))
assert sum(e['bytes'] for e in entries)<=512*1024*1024
destination=(root/'bundle').resolve();assert not destination.exists();destination.mkdir()
for item in entries:
    target=(destination/item['name']).resolve();assert target.is_relative_to(destination) and not target.exists()
    body=data[item['offset']:item['offset']+(item['compressed_bytes'] or item['bytes'])]
    if item['compressed_bytes']:body=zlib.decompress(body,-15)
    assert len(body)==item['bytes'];target.parent.mkdir(parents=True,exist_ok=True);target.write_bytes(body)
    item['sha256']=hashlib.sha256(body).hexdigest()
result=dict(approved_archive_sha256=hashlib.sha256(archive.read_bytes()).hexdigest(),exe_sha256=hashlib.sha256(data).hexdigest(),bundle_version=major,entries=entries,application_entrypoint_executed=False,network_component_downloads=0,approval='yes; Sentinel_7deced7896408191a1ce2882a51a8f88, 2026-10-14 17:43:01 UTC',official_source='https://github.com/4sval/FModel/releases/tag/aug-2026',format_sources=['https://github.com/dotnet/runtime/blob/v10.0.0/src/installer/managed/Microsoft.NET.HostModel/Bundle/Manifest.cs','https://github.com/dotnet/runtime/blob/v10.0.0/src/installer/managed/Microsoft.NET.HostModel/Bundle/FileEntry.cs'])
(root/'intake-and-bundle-verification.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(dict(verified=True,embedded_files=count,embedded_bytes=sum(e['bytes'] for e in entries),conversion_files=[e['name'] for e in entries if any(s in e['name'].lower() for s in ('cue4','oodle','oo2','oz','mapping','usmap','native'))],entrypoint_executed=False)))
