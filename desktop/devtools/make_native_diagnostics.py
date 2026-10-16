"""Original development exporter for LOCAL native diagnostic fixtures.

Reads only already-decoded, hash-bound public captures. No parser execution,
synthetic motion, game connection or asset extraction. Not a redistribution grant.
"""
import argparse
from dataclasses import asdict
import hashlib
import json
from pathlib import Path
import sys

PARSER_COMMIT='68a248da82c5e33f887149f4684bfc1368c5af3c'
CHARACTERS=tuple('/Game/Characters/'+name+'/'+name+'_PC' for name in (
    'Gumshoe','Deadeye','Thorne','Mage','Wraith','Rift','Sequoia','Pandemic'))

def digest(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream,'sha256').hexdigest()

def main():
    args=argparse.ArgumentParser()
    args.add_argument('--project',type=Path,required=True)
    args.add_argument('--output',type=Path,required=True)
    options=args.parse_args()
    sys.path.insert(0,str(options.project))
    from actor_tracks import load_export,seek
    attribution=json.loads((options.project/'test-data/public-vrf/manifest.json').read_text())
    sources={entry['file']:entry for entry in attribution['files']}
    cases=json.loads((options.project/'tests/fixtures/captured-boundary-cases.json').read_text())['cases']
    output=options.output.resolve();output.mkdir(parents=True,exist_ok=True)
    normalizer_hash=digest(options.project/'actor_tracks.py')
    entries=[]
    for directory in sorted((options.project/'exports/public-vrf-pinned').iterdir()):
        if not directory.is_dir():continue
        replay=options.project/'test-data/public-vrf'/(directory.name+'.vrf')
        tracks=load_export(directory,replay,allow_round_summary_warnings=True)
        manifest=json.loads((directory/'manifest.json').read_text())
        source=sources[replay.name]
        if manifest['source_sha256']!=source['sha256'] or not source['git_blob_verified']:
            raise ValueError('capture is not bound to attributed upstream bytes')
        track_data=[];oracles=[];boundary_count=0;excluded_samples=0;character_tracks=0
        for guid,samples in sorted(tracks.items()):
            classes=set(sample.actor_class_path for sample in samples)
            eligible=any(path in CHARACTERS for path in classes)
            if eligible:character_tracks+=1
            excluded_samples+=sum(sample.actor_class_path not in CHARACTERS for sample in samples)
            boundary_count+=sum(bool(sample.boundary_before) for sample in samples)
            track_data.append(dict(guid=guid,samples=[dict(time_ms=s.time_ms,server_tick=s.server_tick,
                position_cm=s.position_cm,view_yaw_deg=s.view_yaw_deg,view_pitch_deg=s.view_pitch_deg,
                segment=s.segment,active=s.active,actor_class_path=s.actor_class_path,
                boundary_before=s.boundary_before) for s in samples]))
            queries={max(0,samples[0].time_ms-1),samples[0].time_ms,samples[-1].time_ms,
                     min(manifest['duration_ms'],samples[-1].time_ms+1)}
            stride=max(1,len(samples)//128)
            for index in range(1,len(samples)):
                before,after=samples[index-1:index+1]
                if index%stride==0 or after.segment!=before.segment or not after.active:
                    queries.update((before.time_ms,after.time_ms,(before.time_ms+after.time_ms)//2))
            for case in cases.values():
                if case['source_sha256']==source['sha256'] and case['rows'][0]['shooter_character_net_guid']==guid:
                    queries.add(case['query_ms'])
            for time in sorted(queries):
                pose=seek(samples,time)
                oracles.append(dict(guid=guid,time_ms=time,pose=None if pose is None else asdict(pose)))
        payload=dict(schema_version=1,synthetic_motion=False,provenance='Real public decoded replay; original diagnostic glyphs only',
            parser_commit=PARSER_COMMIT,source_file=replay.name,source_sha256=source['sha256'],source_url=source['source_url'],
            replay_build=manifest['replay_build'],duration_ms=manifest['duration_ms'],parse_status=manifest['parse_status'],
            unsupported_fields=list(tracks.unsupported_fields),normalizer_sha256=normalizer_hash,
            export_manifest_sha256=digest(directory/'manifest.json'),movement_sha256=digest(directory/'movement.ndjson'),
            events_sha256=digest(directory/'events.ndjson'),normalization_policy=dict(max_gap_ms=250,max_step_cm=1000),
            tracks=track_data,seek_oracles=oracles)
        destination=output/(directory.name+'.json')
        destination.write_text(json.dumps(payload,allow_nan=False,sort_keys=True,separators=(',',':')),encoding='utf-8')
        entries.append(dict(name=directory.name,file=destination.name,sha256=digest(destination),source_sha256=source['sha256'],
            replay_build=manifest['replay_build'],duration_ms=manifest['duration_ms'],parse_status=manifest['parse_status'],
            unsupported_fields=list(tracks.unsupported_fields),tracks=len(tracks),character_tracks=character_tracks,
            samples=sum(map(len,tracks.values())),excluded_helper_or_unresolved_samples=excluded_samples,boundary_samples=boundary_count,
            source_url=source['source_url']))
    catalog=dict(schema_version=1,parser_commit=PARSER_COMMIT,normalizer_sha256=normalizer_hash,
                 scope='Local diagnostic evaluation only; not distributable game assets',entries=entries)
    catalog_file=output/'catalog.json'
    catalog_file.write_text(json.dumps(catalog,allow_nan=False,sort_keys=True,indent=2),encoding='utf-8')
    print(json.dumps(dict(catalog_sha256=digest(catalog_file),fixtures=entries),indent=2))

if __name__=='__main__':main()
