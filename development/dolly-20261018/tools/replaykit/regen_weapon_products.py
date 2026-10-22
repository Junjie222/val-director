"""Regenerate the per-replay cosmetic and weapon-state products for any replay with the UNCHANGED first-match builders.

The builders (fidelity-audit-20261018/cosmetics/build_cosmetics.py and build_weapon_states.py) are imported and only their
module-level path constants are redirected into a new staging folder; no builder file is edited or copied. Unlike the trial in
replay-c3c0d9b3-pass/weapons/regen-r2 (a stand-in roster ordered by pawn guid), the stand-in task here holds the REAL match-data.json
of the replay, so player indexes are the app's MatchData indexes and build_cosmetics' canonical-equipment assertion compares against
the real match product (not tautological).

  python -B regen_weapon_products.py <probe-dir> <source-match-dir> <new-out-dir>

<probe-dir> is the replay's weapon wire probe (weapons/probe-r1 of a replay pass: wire-fields.ndjson, identity.ndjson,
cache-referenced.json, parse-result.json, weapon-events.ndjson). The cosmetics builder gets only its /Game/Equippables/* and
PersonalizationComponent rows (the first match's wire-group set; the same filter as replay-c3c0d9b3-pass regen_weapon_data_r2.py).
Inputs are read only; everything is written under <new-out-dir> (must not exist). Does not decode the replay itself.
"""
import hashlib, importlib.util, json, pathlib, shutil, sys
TASK = pathlib.Path(r'C:\Users\USER\Documents\Codex\2026-10-13\task-5')
COS = TASK/'fidelity-audit-20261018/cosmetics'
def sha(p): return hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()
def load(name):
    spec = importlib.util.spec_from_file_location(name, COS/(name+'.py')); m = importlib.util.module_from_spec(spec); spec.loader.exec_module(m); return m
def main():
    probe, match_dir, out = (pathlib.Path(a).resolve() for a in sys.argv[1:4])
    if out.exists(): raise SystemExit('output must be new: '+str(out))
    match = json.loads((match_dir/'match-data.json').read_text(encoding='utf-8'))
    replay_sha, duration = match['source_replay_sha256'], match['duration_ms']
    parse = json.loads((probe/'parse-result.json').read_text(encoding='utf-8'))
    assert parse['replay_sha256'] == replay_sha, 'wire probe belongs to another replay'
    out.mkdir(parents=True); ex = out/'extracted-r2'; ex.mkdir()
    for n in ('identity.ndjson', 'cache-referenced.json', 'parse-result.json'): shutil.copyfile(probe/n, ex/n)
    with open(probe/'wire-fields.ndjson', encoding='utf-8') as f, open(ex/'wire-fields.ndjson', 'w', encoding='utf-8', newline='\n') as o:
        for line in f:
            r = json.loads(line)
            if r['path'].startswith('/Game/Equippables/') or r['path'] == '/Script/ShooterGame.PersonalizationComponent': o.write(line)
    stand = out/'stand-in-task/dolly-pass-20261018/source-match'; stand.mkdir(parents=True)
    shutil.copyfile(match_dir/'match-data.json', stand/'match-data.json')
    bc = load('build_cosmetics'); bc.ROOT = out; bc.TASK = out/'stand-in-task'; bc.REPLAY_SHA = replay_sha
    argv = sys.argv; sys.argv = ['build_cosmetics', 'bindings-r3']
    try: bc.main()
    finally: sys.argv = argv
    bw = load('build_weapon_states'); bw.ROOT = out; bw.SRC = probe; bw.OUT = out/'weapon-states-r1'
    bw.main()
    cd = json.loads((out/'bindings-r3/cosmetic-data.json').read_text(encoding='utf-8'))
    ws = json.loads((out/'weapon-states-r1/weapon-state-data.json').read_text(encoding='utf-8'))
    roster = [(p['index'], p['character_guid']) for p in match['players']]
    assert [(p['index'], p['character_guid']) for p in cd['players']] == roster, 'cosmetic roster is not the match roster'
    assert [(p['index'], p['character_guid']) for p in ws['players']] == roster, 'weapon-state roster is not the match roster'
    assert cd['duration_ms'] == duration and ws['duration_ms'] == duration
    summary = {'schema': 'mvm-weapon-products-regen-1', 'replay_sha256': replay_sha, 'duration_ms': duration,
               'builders': {n: sha(COS/(n+'.py')) for n in ('build_cosmetics', 'build_weapon_states')}, 'builders_edited': False,
               'match_data_sha256': sha(match_dir/'match-data.json'), 'roster': roster,
               'cosmetic_data': {'sha256': sha(out/'bindings-r3/cosmetic-data.json'), 'asset_tuples': len(cd['asset_tuples']), 'weapons': len(cd['weapons'])},
               'weapon_state_data': {'sha256': sha(out/'weapon-states-r1/weapon-state-data.json'), 'weapons': len(ws['weapons']), 'reloads': sum(len(w['reloads']) for w in ws['weapons'])},
               'note': 'Player indexes follow the real match-data.json roster; cosmetics/skins are recorded references, animation phase stays reconstructed.'}
    (out/'regen-summary.json').write_text(json.dumps(summary, indent=1)+'\n', encoding='utf-8')
    print(json.dumps(summary, indent=1))
if __name__ == '__main__': main()
