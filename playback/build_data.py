"""Generate local proof data from completed, hash-bound parser exports only."""
from pathlib import Path
import json
import re
import sys
project = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(project))
from actor_tracks import load_export

captures = []
for directory in sorted((project / 'exports/public-vrf-pinned').iterdir()):
    manifest = json.loads((directory / 'manifest.json').read_text(encoding='utf-8'))
    item = dict(name=directory.name, source=manifest['source_file'],
                source_sha256=manifest['source_sha256'], branch=manifest['replay_build'],
                duration_ms=manifest['duration_ms'], status=manifest['parse_status'],
                diagnostic_count=manifest['total_diagnostic_count'])
    try:
        tracks = load_export(directory, project / 'test-data/public-vrf' / manifest['source_file'])
        item['tracks'] = {str(guid): [[s.time_ms, s.server_tick, *s.position_cm, s.view_yaw_deg, s.view_pitch_deg] for s in track] for guid, track in tracks.items()}
        identities = {}
        with (directory / 'events.ndjson').open(encoding='utf-8') as events:
            for line in events:
                event = json.loads(line)
                if event.get('type') == 'actor_spawned':
                    path = event.get('replication_class_path') or ''
                    identities[str(event['actor_net_guid'])] = dict(class_path=path,
                        kind='player-pawn' if re.fullmatch(r'/Game/Characters/([^/]+)/\1_PC', path) else 'helper-or-other')
        item['identities'] = identities
    except ValueError as error:
        item['refused_reason'] = str(error)
    captures.append(item)
path = Path(__file__).with_name('data.json')
path.write_text(json.dumps(dict(parser_commit='68a248da82c5e33f887149f4684bfc1368c5af3c', captures=captures), separators=(',', ':'), allow_nan=False), encoding='utf-8')
print(f'Generated {path.name}: {sum("tracks" in c for c in captures)} accepted captures; {path.stat().st_size} bytes')
