"""The moving things an ability sends out (Gekko's creatures, Fade's prowler, Skye's animals, Sova's and Tejo's drones, Raze's bot):
their animations for an effect bundle that holds their meshes.

  find(source, bundle, classes, listing)   every ability class with a skinned mesh of its own, and the clips made for that mesh
  stage(source, clips, creatures, files)   creatures/creatures.json (mvm-ability-creatures-1) and creatures.bin

creatures.bin holds one finished skinning matrix per frame and joint (little-endian float32, UE axes, cm, row vectors: 3x3, then the
offset), made for the exact mesh file it names. The class-to-creature table is exact, and so is a clip a class plays on its own. An
animation graph names the clips it plays; which of them belongs to which state is code, so that is a best guess from the clips' names."""
import hashlib, json, math, re, struct, sys
from array import array
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))
from effect_source import game_path, leaf, package_file, package_of, reference  # noqa: E402

SCHEMA, ROW, MAX_BINARY = 'mvm-ability-creatures-1', 12, 64 << 20
# State -> clip name endings, best first. A clip name is <kind>_<agent>_S0_<slot>_<creature>_<state>.
STATES = {'run': ('Run', 'Run_N', 'Run_Loop', 'Run_Loop_A', 'Walk_N', 'Walk', 'Fly', 'Fly_Loop', 'N', 'Loop'), 'idle': ('Idle', 'Idle_Loop', 'Alert_Idle', 'Activate_Idle', 'Active'), 'intro': ('Intro', 'Spawn', 'Deploy', 'Reactivate'),
          'attack_intro': ('Attack_Aggro_Intro', 'Attack_Intro', 'Explode_Jump_Intro'), 'attack': ('Attack_Aggro_Loop', 'Attack_Loop', 'Attack', 'Explode_Jump', 'Detonate', 'Fire'), 'plant': ('Bomb_Activate',),
          'defuse_intro': ('Bomb_DeActivate_Intro',), 'defuse': ('Bomb_DeActivate_Loop',), 'jump': ('Jump',), 'fall': ('Fall', 'Jump_Loop'), 'land': ('Land', 'Jump_Land'), 'death': ('Death', 'Deactivate', 'Explode_Jump_Death'),
          'walk': ('Walk_N', 'Walk'), 'turn_left': ('Turn_L', 'L_Turn', 'TurnW_90', 'Turn_W_90'), 'turn_right': ('Turn_R', 'R_Turn', 'TurnE_90', 'Turn_E_90')}
SKIP = re.compile(r'(Montage(_TEMP)?|Blend_?Space\w*|Aim_?Offset\w*|_Pose|_Add|_AdditivePose|_NavSet|Aims?_\w+)$', re.I)
MOMENT = re.compile(r'_(Jump|Land|Fall|Attack|Explode|Bounce|Death)_', re.I)  # not what a body does all the time
BLEND = re.compile(r'(Blend_?Space\w*|_NavSet)$', re.I)
# A recorded path runs this far above the floor for these bodies while the mesh hangs lower (measured on Gekko's Wingman); others are not moved.
LOWER = {'AB_AggroBot_S0_Q_Spikebot_Skelmesh': 7.4}


def subject(name):  # 'ABTP_AggroBot_S0_Q_Spikebot_Run' or its mesh -> 'aggrobot_s0_q_spikebot...'
    return re.sub(r'^(ABTP|ABCS|AB|TP|FP)_', '', name, flags=re.I).lower()


def states_of(names, body='', graph=()):
    """{state: clip name} for the clips of one creature, by their endings; a state nothing is named after is left out. The clips its
    animation graph plays come first. Another body of the same skeleton can lie in the same folder, so then clips named after this one
    (body, its mesh)."""
    found = {}; own = subject(re.sub(r'_Skelmesh$', '', body, flags=re.I)); played = [n for n in names if n in graph]
    for pool in (played, names):
        moves = {'run', 'idle'} & set(found)  # a graph that has one of the two has no other
        for state, endings in STATES.items():
            for ending in endings if state not in found and not (moves and state in ('run', 'idle')) else ():
                fits = [n for n in pool if n.lower().endswith('_' + ending.lower()) and not (state == 'intro' and re.search(r'(attack|activate|jump)_intro$', n, re.I)) and not (state in ('run', 'idle') and MOMENT.search(n)) and not n.lower().endswith('_non_' + ending.lower())]
                if fits: found[state] = min(fits, key=lambda n: (not subject(n).startswith(own), len(n), n)); break
    return found


def played(source, path, component):
    """(the animation graph of a class's body, the one clip it plays instead of a graph)."""
    own = {}
    for c in reversed(source.chain(path)): own.update((source.named(c, component) or {}).get('Properties') or {})
    graph = reference(own.get('AnimClass')); alone = str(own.get('AnimationMode') or '').endswith('AnimationSingleNode') or not graph
    return None if alone else graph, reference((own.get('AnimationData') or {}).get('AnimToPlay'), 'AnimSequence') if alone else None


def named_by(clips, graph):
    """The names of the clips an animation graph plays, also through its movement blends."""
    found = set()

    def walk(value):
        if isinstance(value, list):
            for x in value: walk(x)
        elif isinstance(value, dict):
            path = reference(value, 'AnimSequence', 'BlendSpace', 'BlendSpace1D')
            if path: found.update(leaf(package_of(s['Animation'])) for s in samples if s.get('Animation')) if (samples := (clips.facts(path) or {}).get('Samples')) is not None else found.add(leaf(path))
            for x in value.values():
                if isinstance(x, (dict, list)): walk(x)
    walk(clips.defaults(graph)); return found


def find(source, bundle, classes, listing):
    """[{id, mesh, classes, folder, clips: {package}}]; one creature per mesh, however many classes show it."""
    found = {}
    for path in classes:
        if re.match(r'(Ability|Equippable|Gun|FXC|Buff|Comp)_', leaf(path)): continue
        for c in (bundle.actors.get(source.name(path)) or {}).get('components') or []:
            mesh = c.get('mesh')
            if c['type'] != 'SkeletalMeshComponent' or not mesh or mesh not in bundle.meshes or re.search(r'/S0/[13]P/Models/|/_Core/', mesh): continue
            row = found.setdefault(mesh, {'mesh': mesh, 'classes': [], 'component': c['name'], 'skeleton': package_of((source.facts(mesh) or {}).get('SkeletonPath')), 'graphs': [], 'alone': []}); row['classes'].append(source.name(path)); graph, alone = played(source, path, c['name'])
            if graph and graph not in row['graphs']: row['graphs'].append(graph)
            if alone and alone not in row['alone']: row['alone'].append(alone)
    creatures = []
    for mesh, row in sorted(found.items()):
        folder = mesh.split('/1P/')[0].split('/3P/')[0].rsplit('/Models/', 1)[0] + '/'; near = [p for p in map(game_path, (p for p in listing if '/Anims/' in p and game_path(p).lower().startswith(folder.lower()))) if re.match(r'(ABTP|ABCS|AB)_|TP_\w+_(Idle|Loop)$', leaf(p), re.I)]; clips = {p for p in near if not SKIP.search(leaf(p))} | set(row['alone'])
        if clips: creatures.append({**row, 'id': leaf(mesh).lower().removesuffix('_skelmesh'), 'candidates': sorted(clips), 'blends': [p for p in near if BLEND.search(leaf(p))]})
    return creatures


def clip_packages(creatures): return sorted({package_file(p) for c in creatures for p in (*c['candidates'], *c['blends'], *c['graphs'])})


def product(a, b): return [[sum(a[r][k] * b[k][c] for k in range(4)) for c in range(4)] for r in range(4)]


def transform(q, t, s):
    n = math.sqrt(sum(v * v for v in q))
    if not n > 0: raise ValueError('a bone has no rotation')
    x, y, z, w = (v / n for v in q)
    rows = ((1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)), (2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)), (2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)))
    return [[*(rows[r][c] * s[c] for c in range(3)), t[r]] for r in range(3)] + [[0, 0, 0, 1]]


class Mesh:
    """The skeleton a bundled mesh is bound to (glTF, metres, Y up)."""
    def __init__(self, data):
        if data[:4] != b'glTF': raise ValueError('the mesh is not a GLB')
        size = struct.unpack_from('<I', data, 12)[0]; g = json.loads(data[20:20 + size]); start = 28 + size
        if not g.get('skins'): raise ValueError('the mesh has no skeleton')
        self.nodes = g['nodes']; self.joints = g['skins'][0]['joints']; accessor = g['accessors'][g['skins'][0]['inverseBindMatrices']]; view = g['bufferViews'][accessor['bufferView']]
        if not 1 <= len(self.joints) <= 256 or accessor['count'] != len(self.joints): raise ValueError('the mesh has an unknown skeleton')
        self.parent = {child: i for i, node in enumerate(self.nodes) for child in node.get('children') or []}
        self.local = [transform(node.get('rotation', (0, 0, 0, 1)), node.get('translation', (0, 0, 0)), node.get('scale', (1, 1, 1))) for node in self.nodes]
        values = struct.unpack_from(f'<{16 * len(self.joints)}f', data, start + view.get('byteOffset', 0) + accessor.get('byteOffset', 0))
        self.inverse = [[[values[16 * j + 4 * c + r] for c in range(4)] for r in range(4)] for j in range(len(self.joints))]
        if max(abs(v - e) for v, e in zip(self.rows({}), (1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0) * len(self.joints))) > .02: raise ValueError('the mesh does not stand in its own bind pose')

    def rows(self, pose):
        """The finished matrices of one pose {bone name: local transform}; a bone the pose does not name keeps its place."""
        world = {}

        def at(i):
            if i not in world:
                local = pose.get(self.nodes[i].get('name')) or self.local[i]; world[i] = product(at(self.parent[i]), local) if i in self.parent else local
            return world[i]
        out, axis = [], (0, 2, 1)  # glTF X, Y, Z is UE X, Z, Y; metres to centimetres
        for joint, inverse in zip(self.joints, self.inverse):
            m = product(at(joint), inverse); out += [m[axis[r]][axis[c]] for c in range(3) for r in range(3)] + [m[axis[r]][3] * 100 for r in range(3)]
        return out


def poses(clips, path):
    """(facts, one pose per frame) of an exported clip."""
    found = clips.clip(path)
    if not found: raise ValueError(clips.error(path) or 'not an animation sequence')
    facts, file = found; skeleton = clips.facts(facts['SkeletonPath']) or {}; bones = [b['Name'] for b in skeleton.get('Bones') or []]; values = array('f'); values.frombytes(file.read_bytes()); frames, width = facts['NumFrames'], 10 * len(bones)
    if not 2 <= frames <= 4096 or len(values) != frames * width or not 0 < facts['SequenceLength'] < 60: raise ValueError('the clip has an unexpected size')

    def pose(frame):
        rows = values[frame * width:(frame + 1) * width]; found = {}
        for i, bone in enumerate(bones):
            qx, qy, qz, qw, tx, ty, tz, sx, sy, sz = rows[10 * i:10 * i + 10]; found[bone] = transform((qx, qz, qy, -qw), (tx / 100, tz / 100, ty / 100), (sx, sz, sy))
        return found
    return facts, (pose(frame) for frame in range(frames))


def stage(source, clips, creatures, files):
    """Writes creatures/ through files. Returns ([{id, classes, states}], what was left out and why)."""
    data, rigs, left, done = array('f'), [], [], []
    for c in creatures:
        begin = len(data); states = {}
        try:
            own = [p for p in c['candidates'] if clips.clip(p) and package_of(clips.clip(p)[0]['SkeletonPath']) == c['skeleton'] and clips.clip(p)[0]['NumFrames'] >= 2]
            named = {leaf(p): p for p in own}; chosen = states_of(named, leaf(c['mesh']), {n for g in c['graphs'] for n in named_by(clips, g)}); alone = next((leaf(p) for p in c['alone'] if p in own), None)
            if alone and not c['graphs']: chosen = {'idle': alone, 'run': alone}  # the class plays this one, over and over
            if 'run' not in chosen and 'idle' in chosen: chosen['run'] = chosen['idle']  # it stands or hovers: the same clip while it moves
            if 'run' not in chosen: raise ValueError('no clip for standing or moving was found for this body')
            path = source.file(c['mesh'], '.glb'); mesh = Mesh(path.read_bytes()); stored = files.add(path, 'meshes'); offsets = {}
            for state, name in chosen.items():
                if name not in offsets:
                    facts, frames = poses(clips, named[name]); rows = array('f', (value for pose in frames for value in mesh.rows(pose)))
                    if not all(abs(value) <= 1000 for value in rows): left.append({'class': leaf(c['mesh']), 'reason': f'{state}: the clip moves out of range'}); continue
                    if 4 * (len(data) + len(rows)) > MAX_BINARY: left.append({'class': leaf(c['mesh']), 'reason': f'{state}: more animation than the program accepts'}); continue
                    offsets[name] = {'clip': name, 'frames': facts['NumFrames'], 'length': facts['SequenceLength'], 'offset': 4 * len(data)}; data.extend(rows)
                states[state] = offsets[name]
            if 'run' not in states: raise ValueError('its moving clip could not be used')
        except (OSError, ValueError, KeyError, IndexError, TypeError, struct.error) as error: del data[begin:]; left.append({'class': leaf(c['mesh']), 'reason': str(error)[:300]}); continue
        rigs.append({'id': c['id'], 'mesh': c['mesh'], 'mesh_file': stored, 'joints': len(mesh.joints), 'lower_cm': LOWER.get(leaf(c['mesh']), 0), 'classes': c['classes'], 'clips': states}); done.append({'id': c['id'], 'classes': [leaf(x) for x in c['classes']], 'states': {k: v['clip'] for k, v in states.items()}})
    if rigs:
        if sys.byteorder != 'little': data.byteswap()
        raw = data.tobytes(); files.write('creatures/creatures.bin', raw)
        files.write('creatures/creatures.json', json.dumps({'schema': SCHEMA, 'binary': {'file': 'creatures.bin', 'sha256': hashlib.sha256(raw).hexdigest()}, 'state_names': 'best guess from the clip names', 'rigs': rigs}, indent=1).encode('utf-8'))
    return done, left
