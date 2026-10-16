"""List path metadata from observed unencrypted v5 IoStore directory indexes.

Original stdlib audit: no UCAS contents, cooked object, mesh/material, index
decryption, encryption GUID/key, signature bypass or installed tool execution.
"""
from pathlib import Path
import io,json,re,struct,sys
from toc_directory_paths import directory_paths
work=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else Path(__file__).resolve().parent
root=Path(r'E:\Riot Games\VALORANT\live')
pattern=re.compile(r'(^|/)(Pitt|CompactPistol|Compact|AggroBot)(/|[_.])|firstperson|first_person|viewmodel',re.I)
INVALID=0xffffffff
def count(stream):
    data=stream.read(4)
    if len(data)!=4:raise ValueError('truncated count')
    value=struct.unpack('<i',data)[0]
    if not 0<=value<=500000:raise ValueError('count budget')
    return value
def string(stream):
    n=struct.unpack('<i',stream.read(4))[0]
    if not -4096<=n<=4096:raise ValueError('string budget')
    size=abs(n)*(2 if n<0 else 1);data=stream.read(size)
    if len(data)!=size:raise ValueError('truncated string')
    if n==0:return ''
    ending=b'\0\0' if n<0 else b'\0'
    if not data.endswith(ending):raise ValueError('missing string terminator')
    return data[:-len(ending)].decode('utf-16-le' if n<0 else 'utf-8')
records=[]
for name in (work/'installed-valorant-file-inventory.txt').read_text(encoding='utf-8-sig').splitlines():
    path=Path(name)
    if path.suffix.lower()!='.utoc':continue
    assert path.resolve().is_relative_to(root.resolve())
    try:
        with path.open('rb') as f:
            if f.read(16)!=b'-==--==--==--==-':raise ValueError('magic')
            if f.read(1)!=b'\x05':raise ValueError('only observed v5 layout')
            f.seek(20);header,entries,blocks,block_size,methods,method_size,compression_size,index_size,partitions=struct.unpack('<9I',f.read(36))
            f.seek(80);flags=f.read(1)[0]
            if flags&2:raise ValueError('encrypted: refused without reading index')
            if not flags&8 or index_size==0:records.append(dict(file=path.name,status='no directory index'));continue
            if header!=144 or index_size>16*1024*1024 or block_size!=12:raise ValueError('layout/budget')
            f.seek(84);seeds=struct.unpack('<I',f.read(4))[0]
            f.seek(96);overflow=struct.unpack('<I',f.read(4))[0]
            offset=header+entries*22+(seeds+overflow)*4+blocks*block_size+methods*method_size
            f.seek(offset)
            if flags&4:
                sig_size=struct.unpack('<i',f.read(4))[0]
                if not 0<sig_size<=4096:raise ValueError('signature metadata size')
                offset+=4+sig_size*2+blocks*20
            if offset+index_size>path.stat().st_size:raise ValueError('index bounds')
            f.seek(offset);raw=f.read(index_size)
        index=io.BytesIO(raw);mount=string(index)
        dirs=[struct.unpack('<4I',index.read(16)) for _ in range(count(index))]
        files=[struct.unpack('<3I',index.read(12)) for _ in range(count(index))]
        strings=[string(index) for _ in range(count(index))]
        if index.tell()!=len(raw):raise ValueError('unexpected index tail')
        matches=[];matched_total=0;walked=0;targets={key:dict(count=0,examples=[]) for key in ('pitt_map','compact_weapon','aggrobot_character')};specific={key:[] for key in ('pitt_levels','compact_mesh_name_candidates','aggrobot_first_person_name_candidates','aggrobot_base_first_person_models')};master_map=False
        for full in directory_paths(mount,dirs,files,strings):
            walked+=1;lower=full.lower()
            basename=lower.rsplit('/',1)[-1]
            if '/content/maps/pitt/' in lower and lower.endswith('.umap'):specific['pitt_levels'].append(full)
            if lower.endswith('/content/maps/pitt/pitt.umap'):master_map=True
            if '/guns/sidearms/compact/' in lower and ('mesh' in basename or basename.startswith(('sk_','sm_'))):specific['compact_mesh_name_candidates'].append(full)
            if '/characters/aggrobot/' in lower and any(term in lower for term in ('/1p/','_1p','firstperson','first_person','arms')):specific['aggrobot_first_person_name_candidates'].append(full)
            if '/characters/aggrobot/s0/1p/models/' in lower:specific['aggrobot_base_first_person_models'].append(full)
            if pattern.search(full):
                matched_total+=1
                if len(matches)<40:matches.append(full)
            for category,fragment in [('pitt_map','/maps/pitt/'),('compact_weapon','/guns/sidearms/compact/'),('aggrobot_character','/characters/aggrobot/')]:
                if fragment in lower:
                    targets[category]['count']+=1
                    if len(targets[category]['examples'])<20:targets[category]['examples'].append(full)
        if walked!=len(files):raise ValueError('unreachable file entries')
        records.append(dict(file=path.name,status='read-only unencrypted path metadata',index_bytes=index_size,directory_count=len(dirs),file_count=len(files),listed_file_count=walked,matched_path_count=matched_total,matching_path_examples=matches,target_paths=targets,master_pitt_map_name_present=master_map,specific_name_evidence={key:dict(count=len(values),examples=values[:12]) for key,values in specific.items()},cooked_assets_read=False))
    except (ValueError,struct.error,IndexError,UnicodeError) as error:records.append(dict(file=path.name,status='refused/unsupported metadata',reason=str(error)))
(work/'installed-asset-path-metadata.private.json').write_text(json.dumps(dict(records=records,scope='Filename metadata only from unencrypted v5 directory indexes; no game assets obtained or extracted',primary_source_layout='https://github.com/FabianFG/CUE4Parse/tree/master/CUE4Parse/UE4/IO'),indent=2),encoding='utf-8')
print(json.dumps(dict(containers=len(records),metadata_indexes=sum(r['status']=='read-only unencrypted path metadata' for r in records),matched_paths=sum(r.get('matched_path_count',0) for r in records),refused=sum(r['status']=='refused/unsupported metadata' for r in records))))
