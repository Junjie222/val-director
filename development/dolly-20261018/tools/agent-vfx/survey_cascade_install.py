"""Install-wide Cascade module survey over the offline agent metadata exports (agent-meta-*/metadata): for every module and type-data
class, how many particle systems (and of which agents) use it. Reads export file names only (<package>--<ordinal>--<Export>_<n>.json);
it does not parse or interpret the exports, does not tell enabled from disabled modules and does not know which systems a replay uses
(the app's --verify-native-vfx <dir> coverage survey states that, weighted by recorded use).
Usage: survey_cascade_install.py <agent-vfx-pass>/export-agents <new-output.json>"""
import json, os, re, sys, collections
root, out = sys.argv[1], sys.argv[2]
if os.path.exists(out): raise SystemExit('output exists')
name = re.compile(r'^(?P<package>.+)--\d+--(?P<cls>ParticleModule[A-Za-z0-9]+?)(?:_\d+)?\.json$')
systems = collections.defaultdict(set); agents = collections.defaultdict(set); every = set()
for job in sorted(os.listdir(root)):
    if not job.startswith('agent-meta-'): continue
    base = os.path.join(root, job, 'metadata')
    for folder, _, files in os.walk(base):
        for f in files:
            m = name.match(f)
            if not m: continue
            package = os.path.relpath(os.path.join(folder, m['package']), base).replace(os.sep, '/')
            systems[m['cls']].add(package); agents[m['cls']].add(job[len('agent-meta-'):]); every.add(package)
rows = sorted(({'Class': c, 'Systems': len(s), 'Agents': sorted(agents[c])} for c, s in systems.items()), key=lambda r: (-r['Systems'], r['Class']))
json.dump({'Schema': 'mvm-cascade-install-survey-1', 'Source': 'export file names under agent-meta-*/metadata (module and type-data exports per package)', 'ParticleSystems': len(every), 'Classes': rows}, open(out, 'w', encoding='utf-8'), indent=1)
print(json.dumps({'ParticleSystems': len(every), 'Classes': len(rows)}))
