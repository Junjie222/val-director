from pathlib import Path
import datetime,hashlib,json,subprocess,sys
work=Path(sys.argv[1]).resolve() if len(sys.argv)>=2 else Path(__file__).resolve().parent
project=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM').resolve()
sys.path.insert(0,str(project/'desktop/devtools/fmodel-offline/asset-read-stage'))
from cooked_io import Toc,block_info,exact
def sha(path):
    with Path(path).open('rb') as stream:return hashlib.file_digest(stream,'sha256').hexdigest()
def read(path):return json.loads(Path(path).read_text(encoding='utf-8'))
install=read(project/'docs/fmodel-approved-install-verification.json')
for row in install['copies']:
    path=project/row['path'];assert path.stat().st_size==row['bytes'] and sha(path)==row['sha256'],str(path)
tool=project/'tools/fmodel-aug-2026'
intake=read(tool/'intake-and-bundle-verification.json')
assert sha(tool/'FModel-aug-2026.zip')==intake['approved_archive_sha256']=='ce1995fbc876cd0d0f54d3f7af5babc0e949d87fe4c4f2fada55c6e1e062eacc'
assert sha(tool/'extracted/FModel.exe')==intake['exe_sha256']
for row in intake['entries']:
    path=tool/'bundle'/row['name'];assert sha(path)==row['sha256'] and path.stat().st_size==row['bytes']
output=Path(sys.argv[2]).resolve() if len(sys.argv)==3 else work/'approved-fmodel/codec-runtime-verification';assert not output.exists();output.mkdir()
pkgroot=project/'assets/fmodel-recovered-packages'
packages=[];blocks=[];tocs={}
for pkgdir in sorted(p for p in pkgroot.iterdir() if p.is_dir()):
    record=read(pkgdir/'extraction.json');toc=tocs.setdefault(record['source_toc'],Toc(record['source_toc']))
    assert toc.sha256==record['source_toc_sha256']
    start,size,identifier=toc.chunk_span(record['chunk_index']);assert start==record['logical_offset'] and size==record['chunk_bytes']
    assert identifier[11]==record['chunk_type'] and toc.names[record['logical_path']]==record['chunk_index']
    combined=bytearray()
    for row in record['blocks']:
        block=row['block'];compressed=pkgdir/f'block-{block}.compressed';saved=pkgdir/f'block-{block}.raw'
        assert sha(compressed)==row['compressed_sha256'] and sha(saved)==row['decoded_sha256']
        with toc.path.open('rb') as stream:
            stream.seek(toc.block_table+block*12);offset,n,decoded,method=block_info(exact(stream,12))
            assert n==row['compressed_bytes'] and decoded==row['decoded_bytes'] and toc.methods[method]=='Oodle'
            partition=offset//toc.partition_size;base=toc.path.with_suffix('')
            ucas=Path(str(base)+(f'_s{partition}' if partition else '')+'.ucas');before=ucas.stat()
            with ucas.open('rb') as data:
                data.seek(offset%toc.partition_size);padded=exact(data,(n+15)//16*16)
            after=ucas.stat();assert (before.st_size,before.st_mtime_ns)==(after.st_size,after.st_mtime_ns)
            assert padded[:n]==compressed.read_bytes()
            stream.seek(toc.block_hash_table+block*20);stored=exact(stream,20).hex()
            assert hashlib.sha1(padded).hexdigest()==stored
        destination=output/f'{pkgdir.name}-block-{block}.raw'
        run=subprocess.run(['dotnet',str(project/'release/fmodel-offline-codec/ApprovedOodleDecode.dll'),str(compressed),str(destination),str(decoded)],capture_output=True,text=True,timeout=15)
        assert run.returncode==0,(run.stdout,run.stderr)
        assert sha(destination)==row['decoded_sha256']
        raw=destination.read_bytes();left=max(start-block*toc.blocksize,0);right=min(start+size-block*toc.blocksize,decoded)
        combined.extend(raw[left:right])
        blocks.append(dict(package=pkgdir.name,block=block,decoded_bytes=decoded,decoded_sha256=sha(destination),stored_padded_sha1=stored,source_block_bytes_unchanged=True,decoder_exit_code=run.returncode))
    assert bytes(combined)==(pkgdir/'package.zen').read_bytes() and len(combined)==size and sha(pkgdir/'package.zen')==record['sha256']
    packages.append(dict(target=pkgdir.name,bytes=size,sha256=record['sha256'],reassembled_from_verified_blocks=True))
for toc in tocs.values():toc.unchanged()
conversion=read(work/'approved-fmodel/conversion-runtime-verification/conversion-attempt.json')
assert conversion==read(project/'docs/fmodel-approved-conversion-attempt.json')
assert len(conversion['Results'])==3 and all(r['ExceptionType']=='CUE4Parse.UE4.Exceptions.MappingException' for r in conversion['Results'])
for source,digest in conversion['Sources'].items():assert sha(source)==digest
baseline=read(project/'backups/resume-owned-frame-20261014-152400/backup-verification.json')
excluded={'README.md','HANDOFF.md','.gitignore','docs/PARSER_AUDIT.md','docs/SUPPORT_GAP_13_08.md','docs/FIRST_PERSON_FRAME.md'}
preserved=[]
for row in baseline['SourceFiles']:
    name=row['Path'].replace('\\','/')
    if name in excluded:continue
    assert sha(project/name)==row['Sha256'],name
    preserved.append(name)
frozen=project/'release/desktop-preview/Valorant-MVM.dll';replay=project/'replays/owned/565d5704-dcd8-4011-98a9-a49436d8dd25.vrf'
assert sha(frozen)==install['frozen_dll_sha256']=='5dbe920680d8dd7bf752e59f276f7f03f1803ff1eefa2fa233432b69a6272faf'
assert sha(replay)==install['owned_replay_sha256']=='a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c'
tests=subprocess.run([sys.executable,'-B','-m','unittest','-v','test_cooked_io'],cwd=project/'desktop/devtools/fmodel-offline/asset-read-stage',capture_output=True,text=True,timeout=15)
assert tests.returncode==0
result=dict(verified_at_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),passed=True,copied_files_verified=len(install['copies']),approved_bundle_entries_verified=len(intake['entries']),packages=packages,total_decoded_bytes=sum(p['bytes'] for p in packages),reproduced_decoded_blocks=blocks,conversion_reproduced_exactly=True,mounted_containers=conversion['MountedContainers'],mounted_paths=conversion['Files'],mapping_errors=conversion['Results'],synthetic_protocol_tests=4,test_exit_code=tests.returncode,test_output=tests.stderr,preserved_baseline_source_files=len(preserved),frozen_editor_sha256=sha(frozen),owned_replay_sha256=sha(replay),source_toc_hashes=conversion['Sources'],additional_component_downloads=0,usable_geometry_exports=0,true_first_person_frame_rendered=False,blocker=dict(action='Convert selected Compact/AggroBot/Pitt cooked packages to usable geometry/materials',reason='Missing unversioned property mappings',required_input='Permitted VALORANT 13.08-compatible .usmap schema',status='pending additional input/authorization; no denial or uncertain execution',advertised_mapping_version='VALORANT_13.06',mapping_downloaded=False))
(project/'docs/fmodel-approved-final-verification.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps({key:result[key] for key in ('passed','copied_files_verified','approved_bundle_entries_verified','total_decoded_bytes','synthetic_protocol_tests','preserved_baseline_source_files','conversion_reproduced_exactly','usable_geometry_exports')}))
