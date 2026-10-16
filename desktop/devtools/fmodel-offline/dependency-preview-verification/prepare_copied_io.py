"""Private bounded selected-chunk copy plus checksummed compressed block archive."""
from pathlib import Path
import hashlib,json,shutil,struct,sys
work=Path(__file__).resolve().parents[1];sys.path.insert(0,str(work/'asset-read-stage'))
from cooked_io import Toc,exact,block_info
root=work/'dependency-pass/copied-io';root.mkdir(exist_ok=True)
source=Path(r'E:\Riot Games\VALORANT\live\ShooterGame\Content\Paks')
decoder=work/'approved-fmodel/codec-runtime/ApprovedOodleDecode.dll'
manifest_path=root/'manifest.json'
manifest=json.loads(manifest_path.read_text()) if manifest_path.exists() else dict(archives={},packages=[],decoded_bytes=0,max_decoded_bytes=256*1024*1024,source_reads_only_during_copy=True)
tocs={}
for name in ('pakchunk0-WindowsClient.utoc','pakchunk1-WindowsClient.utoc','pakchunk10-WindowsClient.utoc'):
    toc=Toc(source/name);tocs[name]=toc;out=root/name
    if not out.exists():shutil.copy2(toc.path,out)
    assert hashlib.sha256(out.read_bytes()).hexdigest()==toc.sha256
    cas=(source/name).with_suffix('.ucas');stamp=cas.stat();manifest['archives'].setdefault(cas.name,dict(length=stamp.st_size,source_bytes=stamp.st_size,source_mtime_ns=stamp.st_mtime_ns,source_toc=name,source_toc_sha256=toc.sha256,blocks=[]))
for name in ('global.utoc','global.ucas'):
    source_copy=work/'mapping-trial/global-metadata-copy'/name;out=root/name
    if not out.exists():shutil.copy2(source_copy,out)
    assert hashlib.sha256(out.read_bytes()).digest()==hashlib.sha256(source_copy.read_bytes()).digest()
targets=[]
if len(sys.argv)==2:
    requested=json.loads(Path(sys.argv[1]).read_text())
    for path in requested:
        full='../../../'+path
        matches=[(n,t) for n,t in tocs.items() if full in t.names]
        if not matches:print(json.dumps(dict(path=path,error='not in scoped containers')),flush=True);continue
        container,toc=matches[0];targets.append((container,full,path))
        if path.endswith('.uasset'):
            with toc.path.open('rb') as f:
                f.seek(toc.header+toc.names[full]*12);owner=exact(f,12)[:8]
                f.seek(toc.header);ids=[exact(f,12) for _ in range(toc.entries)]
            for kind,extension in ((2,'.ubulk'),(3,'.uptnl'),(4,'.m.ubulk')):
                slots=[i for i,b in enumerate(ids) if b[:8]==owner and b[11]==kind and b[8:10]==b'\0\0']
                if not slots:continue
                assert len(slots)==1
                alias=full.rsplit('.',1)[0]+extension;toc.names[alias]=slots[0];targets.append((container,alias,path.rsplit('.',1)[0]+extension))
else:
    for name,toc in tocs.items():
        with toc.path.open('rb') as f:
            f.seek(toc.header)
            ids=[exact(f,12) for _ in range(toc.entries)]
        slots=[i for i,b in enumerate(ids) if b[11]==6];assert len(slots)==1
        alias='__copied_container_header__';toc.names[alias]=slots[0];targets.append((name,alias,name+'::container-header'))
    for label in ('compact-first-person','aggrobot-first-person','pitt-root','pitt-art-patch'):
        record=json.loads((work/'mapping-trial/package-copies'/label/'extraction.json').read_text());targets.append((Path(record['source_toc']).name,record['logical_path'],record['logical_path'].removeprefix('../../../')))
for container,logical,path in targets:
    if any(p['path']==path for p in manifest['packages']):continue
    toc=tocs[container];folder=root/'chunks'/hashlib.sha256(path.encode()).hexdigest()[:16]
    size=toc.chunk_span(toc.names[logical])[1];assert manifest['decoded_bytes']+size<=manifest['max_decoded_bytes']
    result=toc.read_chunk(logical,folder,decoder);cas=source/Path(container).with_suffix('.ucas');archive=manifest['archives'][cas.name]
    with toc.path.open('rb') as f,cas.open('rb') as data:
        for b in result['blocks']:
            f.seek(toc.block_table+b['block']*12);offset,n,decoded,method=block_info(exact(f,12));assert offset<toc.partition_size
            data.seek(offset);padded=exact(data,(n+15)//16*16);f.seek(toc.block_hash_table+b['block']*20);stored=exact(f,20).hex();assert hashlib.sha1(padded).hexdigest()==stored
            block=root/'blocks'/cas.stem/f"{b['block']}.padded";block.parent.mkdir(parents=True,exist_ok=True)
            if block.exists():assert block.read_bytes()==padded
            else:block.write_bytes(padded)
            row=dict(offset=offset,bytes=len(padded),path=block.relative_to(root).as_posix(),sha256=hashlib.sha256(padded).hexdigest(),stored_padded_sha1=stored,checksum_matches=True)
            old=[r for r in archive['blocks'] if r['offset']==offset]
            if old:assert old[0]==row
            else:archive['blocks'].append(row)
    current=cas.stat();assert (current.st_size,current.st_mtime_ns)==(archive['source_bytes'],archive['source_mtime_ns'])
    manifest['packages'].append(dict(path=path,container=container,bytes=result['chunk_bytes'],sha256=result['sha256'],folder=folder.relative_to(root).as_posix(),chunk_type=result['chunk_type']))
    manifest['decoded_bytes']+=result['chunk_bytes'];manifest_path.write_text(json.dumps(manifest,indent=2))
    print(json.dumps(dict(copied=path,decoded_bytes=result['chunk_bytes'],total_decoded_bytes=manifest['decoded_bytes'])),flush=True)
for toc in tocs.values():toc.unchanged()
manifest_path.write_text(json.dumps(manifest,indent=2))
