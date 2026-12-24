"""The animations of the creatures an ability sends out (Gekko's Wingman and Thrash), for an effects bundle that holds their meshes.

  export_jobs(paths, found)            the animation export jobs, one per creature, for the clips the listing holds
  stage(exports, found, out)           creatures.json (mvm-ability-creatures-1) and creatures.bin from the finished exports

The bundle (native-vfx.json and meshes/) is the app's effects data. It is only read; without one, or without these meshes in it, there is
nothing to make, because the app would have no creature to move. creatures.bin holds one finished skinning matrix per frame and joint
(little-endian float32, UE axes, cm, row vectors: 3x3, then the offset), made for the exact mesh file it names under mesh_file.

Standard library only. It does not launch the game or read its files itself. Which clip plays when is inferred by the app."""
import hashlib, json, math, struct
from array import array
from pathlib import Path

SCHEMA = 'mvm-ability-creatures-1'
WINGMAN, THRASH = '/Game/Characters/AggroBot/S0/Ability_Q/', '/Game/Characters/AggroBot/S0/Ability_X/'
Q, X = 'ABTP_AggroBot_S0_Q_Spikebot_', 'ABTP_AggroBot_S0_X_Shark_'
# lower_cm: a recorded path runs 59.2 cm above the floor, the mesh hangs 50 cm below it and its standing feet end 1.8 cm lower.
RIGS = [
    {'id': 'wingman', 'mesh': WINGMAN + '1P/Models/AB_AggroBot_S0_Q_Spikebot_Skelmesh', 'clips_in': WINGMAN + '3P/Anims/', 'lower_cm': 7.4, 'clips': {
        'intro': Q + 'Intro', 'run': Q + 'Run', 'attack_intro': Q + 'Attack_Aggro_Intro', 'attack': Q + 'Attack_Aggro_Loop',
        'plant': Q + 'Bomb_Activate', 'defuse_intro': Q + 'Bomb_DeActivate_Intro', 'defuse': Q + 'Bomb_DeActivate_Loop'}},
    {'id': 'thrash', 'mesh': THRASH + '1P/Models/AB_AggroBot_S0_X_Shark_Skelmesh', 'clips_in': THRASH + '3P/Anims/', 'lower_cm': 0, 'clips': {
        'intro': X + 'Intro', 'run': X + 'Run_N', 'idle': X + 'Idle', 'attack': X + 'Attack'}},
]
ROW = 12  # floats per joint and frame


def package(path): return 'ShooterGame/Content/' + path[len('/Game/'):] + '.uasset'


def bundled_meshes(effects):
    """{creature: mesh file name in the bundle}, for the creatures the bundle holds with the bytes its file name promises."""
    index = Path(effects) / 'native-vfx.json'
    if not index.is_file(): return {}
    meshes = json.loads(index.read_text(encoding='utf-8')).get('meshes') or {}
    files = {row.get('path') or key: row.get('file') for key, row in meshes.items()}; found = {}
    for rig in RIGS:
        name = files.get(rig['mesh'])
        if not name: continue
        path = Path(effects) / 'meshes' / Path(name).name
        if name != 'meshes/' + path.name or not path.is_file(): continue
        if hashlib.sha256(path.read_bytes()).hexdigest() == path.stem.lower(): found[rig['id']] = name
    return found


def export_jobs(paths, found):
    """({creature: export job}, [what the installed game does not hold]). A creature needs its skeleton and its run clip."""
    held = {path.lower(): path for path in paths}; jobs, left = {}, []
    for rig in RIGS:
        if rig['id'] not in found: continue
        skeleton = held.get(package(rig['mesh'] + '_Skeleton').lower())
        clips = {state: held.get(package(rig['clips_in'] + clip).lower()) for state, clip in rig['clips'].items()}
        if not skeleton or not clips['run']: left.append({'part': rig['id'], 'reason': 'The installed game does not hold its skeleton or its run clip under the known name'}); continue
        jobs[rig['id']] = {'schema': 'animation-export-job/1', 'skeleton': skeleton, 'items': [{'path': path, 'tag': 'creature'} for path in clips.values() if path]}
    return jobs, left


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
        self.nodes = g['nodes']; self.joints = g['skins'][0]['joints']; accessor = g['accessors'][g['skins'][0]['inverseBindMatrices']]; view = g['bufferViews'][accessor['bufferView']]
        if not 1 <= len(self.joints) <= 256 or accessor['count'] != len(self.joints): raise ValueError('the mesh has an unknown skeleton')
        self.parent = {child: i for i, node in enumerate(self.nodes) for child in node.get('children') or []}
        self.local = [transform(node.get('rotation', (0, 0, 0, 1)), node.get('translation', (0, 0, 0)), node.get('scale', (1, 1, 1))) for node in self.nodes]
        values = struct.unpack_from(f'<{16 * len(self.joints)}f', data, start + view.get('byteOffset', 0) + accessor.get('byteOffset', 0))
        self.inverse = [[[values[16 * j + 4 * c + r] for c in range(4)] for r in range(4)] for j in range(len(self.joints))]
        if max(abs(v - e) for row in [self.rows({})] for joint in range(len(self.joints)) for v, e in zip(row[ROW * joint:ROW * joint + ROW], (1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0))) > .02: raise ValueError('the mesh does not stand in its own bind pose')

    def rows(self, pose):
        """The finished matrices of one pose {bone name: local transform}; a bone the pose does not name keeps its place."""
        world = {}
        def at(i):
            if i not in world:
                local = pose.get(self.nodes[i].get('name')) or self.local[i]
                world[i] = product(at(self.parent[i]), local) if i in self.parent else local
            return world[i]
        out, axis = [], (0, 2, 1)  # glTF X, Y, Z is UE X, Z, Y; metres to centimetres
        for joint, inverse in zip(self.joints, self.inverse):
            m = product(at(joint), inverse)
            out += [m[axis[r]][axis[c]] for c in range(3) for r in range(3)] + [m[axis[r]][3] * 100 for r in range(3)]
        return out


def read_clip(exports, name):
    """(info, one pose per frame) of an exported clip; None when the export holds none of that name."""
    info = next(iter(sorted(Path(exports, 'anims').rglob(name + '.json'))), None)
    if info is None: return None
    j = json.loads(info.read_text(encoding='utf-8-sig')); bones = [bone['Name'] for bone in j['Bones']]; values = array('f'); values.frombytes(info.with_suffix('.f32').read_bytes())
    frames, width = j['NumFrames'], 10 * len(bones)
    if not 2 <= frames <= 4096 or len(values) != frames * width or not 0 < j['SequenceLength'] < 60: raise ValueError(f'{name} has an unexpected size')
    def pose(frame):
        rows = values[frame * width:(frame + 1) * width]; found = {}
        for i, bone in enumerate(bones):
            qx, qy, qz, qw, tx, ty, tz, sx, sy, sz = rows[10 * i:10 * i + 10]; found[bone] = transform((qx, qz, qy, -qw), (tx / 100, tz / 100, ty / 100), (sx, sz, sy))
        return found
    return j, (pose(frame) for frame in range(frames))


def stage(exports, effects, found, out):
    """Writes <out>/creatures.json and creatures.bin from {creature: its export folder}. Returns what was left out and why."""
    data, rigs, left = array('f'), [], []
    for rig in (row for row in RIGS if row['id'] in exports):
        begin = len(data)
        try:
            mesh, clips = Mesh((Path(effects) / found[rig['id']]).read_bytes()), {}
            for state, name in rig['clips'].items():
                clip = read_clip(exports[rig['id']], name)
                if clip is None:
                    if state == 'run': raise ValueError('its run clip was not exported')
                    left.append({'part': f'{rig["id"]} {state}', 'reason': f'{name} was not found in the installed game'}); continue
                rows = array('f', (value for pose in clip[1] for value in mesh.rows(pose)))
                if not all(abs(value) <= 1000 for value in rows): raise ValueError(f'{name} moves out of range')
                clips[state] = {'clip': clip[0]['Name'], 'frames': clip[0]['NumFrames'], 'length': clip[0]['SequenceLength'], 'offset': 4 * len(data)}; data.extend(rows)
        except (OSError, ValueError, KeyError, IndexError, TypeError, struct.error) as error:
            del data[begin:]; left = [row for row in left if not row['part'].startswith(rig['id'] + ' ')] + [{'part': rig['id'], 'reason': str(error)[:300]}]; continue
        rigs.append({'id': rig['id'], 'mesh': rig['mesh'], 'mesh_file': found[rig['id']], 'joints': len(mesh.joints), 'lower_cm': rig['lower_cm'], 'clips': clips})
    if rigs:
        out = Path(out); out.mkdir(parents=True); (out / 'creatures.bin').write_bytes(data.tobytes())
        document = {'schema': SCHEMA, 'binary': {'file': 'creatures.bin', 'sha256': hashlib.sha256(data.tobytes()).hexdigest()}, 'rigs': rigs}
        (out / 'creatures.json').write_text(json.dumps(document, indent=1) + '\n', encoding='utf-8')
    return left
