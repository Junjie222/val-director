"""Write the next eqp-anims export job: every native first-person ability animation (CDO 1P slot sequences, FXC 1P montages and their
segments/reference poses), held-mesh skeleton and effect-component class default that stage_ability_pov.discover() finds for the
recorded abilities but no export folder holds yet. Stdlib only; writes a new job file and refuses an existing one; does not run the
exporter (run-exports.ps1 -Jobs <name> -Prefix eqp-anims- does, offline, refusing while VALORANT runs).
Usage: make_eqp_job.py <job-name>"""
import json, os, sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))
import stage_ability_pov as s
PASS = Path(os.environ.get('MVM_VFX_PASS') or s.TASK / 'agent-vfx-pass-20261019').resolve()
JOBS = PASS / 'jobs'
found = s.discover(PASS); ix = found['index']
anims = set(); skeletons = set(); classes = set()
for spec in found['specs']:
    for a in spec['animations']:
        if not (ix.has('anim', a) or ix.has('montage', a)): anims.add(a)
    if spec['mesh'] and ix.has('meshinfo', spec['mesh']):
        sk = s.load(ix.file('meshinfo', spec['mesh'])).get('SkeletonPath')
        if sk and not ix.has('skeleton', sk): skeletons.add(s.game(s.rel_pkg(sk)))
    for f in spec['fxc']:
        for o in ix.exports(f):
            d = ix.obj(f, o)
            if not (d.get('Type', '').startswith('Comp_FXC_PlayAnimation') or d.get('Type') in s.SPAWN_TYPES): continue
            while d is not None:  # the component's archetype chain up to the first class default not exported yet
                t = ((d.get('Template') or {}).get('ObjectPath') or '').rsplit('.', 1)[0]
                if not t.startswith('/Game/'): break
                if not ix.exports(t): classes.add(t); break
                d = ix.ref(d.get('Template'))
# component class defaults chain one level at a time: rerun after exporting until nothing new resolves
items = [{'kind': 'animation', 'path': s.rel_pkg(p) + '.uasset', 'tag': 'eqp:anim', 'allFrames': True, 'includeRefPose': True, 'expand': True} for p in sorted(anims)]
items += [{'kind': 'skeleton', 'path': s.rel_pkg(p) + '.uasset', 'tag': 'eqp:skeleton', 'gltf': False} for p in sorted(skeletons)]
items += [{'kind': 'metadata', 'path': s.rel_pkg(p) + '.uasset', 'tag': 'eqp:component-class'} for p in sorted(classes)]
name = sys.argv[1]; out = JOBS / (name + '.json')
assert not out.exists(), out
if not items: print('nothing to export'); raise SystemExit(0)
job = {'schema': 'agent-asset-export-job/1', 'name': name,
       'purpose': 'Native first-person ability montages/sequences, held-mesh skeletons and effect-component class defaults for every recorded ability, as named by exported CDO/FXC metadata. Private, read-only, offline; playback phase stays anchored to recorded FXC/equipment edges.',
       'containers': ['global.utoc', 'pakchunk0-WindowsClient.utoc', 'pakchunk1-WindowsClient.utoc', 'pakchunk2-WindowsClient.utoc', 'pakchunk3-WindowsClient.utoc', 'pakchunk10-WindowsClient.utoc'],
       'labels': {'pass': 'native-vfx-stream-equip1p'}, 'items': items}
out.write_text(json.dumps(job, indent=1) + '\n', encoding='utf-8'); print(out, len(items), {'animations': len(anims), 'skeletons': len(skeletons), 'component_classes': len(classes)})
