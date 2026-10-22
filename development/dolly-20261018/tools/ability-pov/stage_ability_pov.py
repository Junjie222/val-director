"""Stage first-person ability viewmodels into a native VFX bundle for EVERY recorded ability equipment class: the native 1P montages
and slot sequences, the equippable 1P mesh with its SCS attachments and materials, the 1P particle components of the effect
containers, and the recorded owner effect (FXC) timeline that anchors them. Output: <bundle>/ability-pov/.

Stdlib only. Inputs are read-only and hash-checked against their export provenance (every folder under <pass>/export-agents):
ability CDOs (CharacterAnims1P / GunAnims1P slot maps, EquippableAttachPoint1P, WeaponMesh1P, SCS nodes), effect containers
(Comp_FXC_PlayAnimation*, Comp_FXC_SpawnParticle_ShooterCharacter/_Equippable, EffectParticlesComponent and their component
class defaults), the eqp-anims-* animation exports, agent-assets-* meshes/materials/textures, the shared FP_Core_Skeleton, and the
corrected parser's events.ndjson of the owned replay (EffectManager play/stop RPCs on the owner character).
Discovery is generic: an ability's containers are the effects recorded on its owner inside its recorded equipment intervals that live
in the ability's own agent folder and either in a folder of its CDO chain or in at least half of its intervals.
What it does NOT do: export assets, evaluate anim graphs or blueprint script, invent timing. Where a rule is inferred (default 1P
attach socket, Sova's bow hold state and slot filters and arrow hide on fire, generic VFX UV transform order, particle attach target by
bone lookup) the record carries an explicit note.
Usage: stage_ability_pov.py <base-bundle-dir> <new-tag>  -> copies the base bundle to <pass>/source-vfx-<tag> and adds ability-pov/;
from build_native_vfx.py: particle_roots(pass_dir) -> 1P particle packages to bundle, then stage(out_dir, pass_dir) -> manifest rows.
make_eqp_job.py uses discover() to list the animation/metadata exports a new bundle still needs."""
import hashlib, json, math, os, re, shutil, struct, sys
from array import array
from collections import defaultdict
from pathlib import Path

TASK = Path(r'C:\Users\USER\Documents\Codex\2026-10-13\task-5')
EVENTS = TASK / 'iso-ult-pass-20261019' / 'events-guid-r1'
ABILITY_DATA = TASK / 'native-vfx-pass-20261019' / 'source-abilities' / 'ability-data.json'
REPLAY_SHA = 'a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c'
PREFIX = 'ab1p:'  # supplementary clip names never collide with the main POV library
H = '/Game/Characters/Hunter/S0/'
# Recorded equipment classes that keep another presentation (or are not abilities).
EXCLUDE = {'Equippable_Unarmed': 'not an ability', 'Ability_X_Sequoia_ArenaLineCapture': 'dedicated Iso arena presentation (iso-scene pass)',
           'Equippable_Sequoia_X_ArenaTeleport': 'dedicated realm teleport presentation (iso-scene pass)'}
# INFERRED: EquippableAttachPoint1P is never serialized when it keeps the C++ default, and no exported CDO names 'WeaponPoint' (the
# FP_Core_Skeleton socket on R_WeaponMaster); the default is taken to be that socket.
DEFAULT_ATTACH = 'WeaponPoint'
# Native details the generic discovery cannot read (anim-graph state machines are bytecode), per bow ability; all labelled inferred.
BOW = dict(hold=H + 'Ability_Q/1P/Anims/AB_Hunter_S0_Q_Bow_DrawHoldV2', graph=H + '1P/Models/AB_Hunter_S0_Bow_AnimGraph',
           slot_filters={'OverrideWingSlot': 'AnimGraphNode_LayeredBoneBlend', 'FlapSlot': 'AnimGraphNode_LayeredBoneBlend_1'})
SPECIAL = {'Ability_Hunter_Q_RevealBolt_Signature': dict(BOW, hide={'ArrowMeshComponent': H + 'Ability_Q/FXC_Hunter_Q_SonarBoltFire'}),
           'Ability_Hunter_4_BoltExplosive': dict(BOW, hide={'ArrowMeshComponent': H + 'Ability_4/FXC_Hunter_4_MolotovBoltFire'})}
# 1P particle systems reviewed in the viewmodel and left out because their material graph is not translated well enough to show
# them a hand's width from the lens (system leaf -> reason). Their components stay listed under 'unstaged'.
EXCLUDE_PARTICLES = {}
MONTAGE_BLEND_DEFAULT = 0.25  # UAnimMontage constructor BlendIn/BlendOut; CUE4Parse omits properties equal to their defaults
SPAWN_TYPES = ('Comp_FXC_SpawnParticle_ShooterCharacter_C', 'Comp_FXC_SpawnParticle_Equippable_C')
ARMS_SLOTS = ('IdleBaseAnimSlot1P', 'IdleAdditiveAnimSlot1P', 'RunAnimSlot1P', 'WalkAnimSlot1P', 'CrouchWalkAnimSlot1P')  # the slots the viewmodel evaluates
GUN_SLOTS = ('IdleAnimSlotGun1P', 'RunAnimSlotGun1P')
CORE_POSE = '/Game/Characters/_Core/1P/Anims/FP_Core_Ability_IdlePose'


def sha(path):
    return hashlib.file_digest(Path(path).open('rb'), 'sha256').hexdigest()


def load(path):
    d = json.loads(Path(path).read_text(encoding='utf-8-sig')); return d


def rel_pkg(path):  # '/Game/A/B.C' or 'ShooterGame/Content/A/B' -> 'ShooterGame/Content/A/B'
    p = path.split("'")[0].split(':')[0]
    last = p.rsplit('/', 1)[-1]
    p = p[:len(p) - len(last)] + last.split('.')[0]
    return 'ShooterGame/Content/' + p[6:] if p.startswith('/Game/') else p


def game(rel):
    return '/Game/' + rel[len('ShooterGame/Content/'):] if rel.startswith('ShooterGame/Content/') else rel


class Export:
    """One approved-exporter output folder; its provenance loads on first use and every file read is checked against it."""
    def __init__(self, root):
        self.root = Path(root); self.name = self.root.name; self._hashes = None; self.ok = set()
    @property
    def hashes(self):
        if self._hashes is None:
            prov = load(self.root / 'provenance.json'); assert prov['ExitCode'] in (0, 1), self.root
            self._hashes = {o['Path']: o['Sha256'] for o in prov['Outputs']}
        return self._hashes
    def path(self, relative):
        if relative not in self.ok:
            assert relative in self.hashes, ('no provenance', self.root, relative)
            assert sha(self.root / relative) == self.hashes[relative], ('changed', self.root / relative)
            self.ok.add(relative)
        return self.root / relative


class Index:
    """Every export folder: metadata exports by package and ordinal, animation/montage/raw/info/export files by package."""
    def __init__(self, pass_dir):
        self.meta = defaultdict(dict); self.files = defaultdict(list); self.leaf = defaultdict(set)
        folders = sorted((pass_dir / 'export-agents').iterdir(), key=lambda f: (not f.name.startswith('eqp-anims-'), f.name))
        for folder in folders:
            if not (folder / 'provenance.json').exists(): continue
            ex = Export(folder)
            for sub in ('metadata', 'anims', 'info', 'export'):
                base = folder / sub
                if not base.exists(): continue
                for dirpath, _, names in os.walk(base):
                    for n in names:
                        relative = Path(dirpath, n).relative_to(folder).as_posix(); pkg_dir = Path(dirpath).relative_to(base).as_posix()
                        if sub == 'metadata':
                            m = re.match(r'(.+?)--(\d+)--(.+)\.json$', n)
                            if m:
                                pkg = pkg_dir + '/' + m.group(1); self.meta[pkg].setdefault(int(m.group(2)), (ex, relative, m.group(3))); self.leaf[m.group(1)].add(pkg); continue
                            if n.endswith('.raw.json'): self.files[('raw', pkg_dir + '/' + n[:-9])].append((ex, relative)); continue
                        elif sub == 'anims':
                            if n.endswith('.montage.json'): self.files[('montage', pkg_dir + '/' + n[:-13])].append((ex, relative))
                            elif n.endswith('.json'): self.files[('anim', pkg_dir + '/' + n[:-5])].append((ex, relative))
                        elif sub == 'info':
                            for suffix, kind in (('.mesh-info.json', 'meshinfo'), ('.static-mesh-info.json', 'smeshinfo'), ('.skeleton.json', 'skeleton')):
                                if n.endswith(suffix): self.files[(kind, pkg_dir + '/' + n[:-len(suffix)])].append((ex, relative))
                        else:
                            stem, ext = os.path.splitext(n); self.files[(ext.lower()[1:], pkg_dir + '/' + stem)].append((ex, relative))
    def hits(self, kind, pkg):  # exact, else case-insensitive (cooked object names and package paths differ in case, e.g. BabySpikeBot)
        exact = self.files.get((kind, rel_pkg(pkg)))
        if exact: return exact
        if not hasattr(self, '_lower'):
            self._lower = defaultdict(list)
            for (k, key), v in self.files.items(): self._lower[(k, key.lower())].extend(v)
        return self._lower.get((kind, rel_pkg(pkg).lower()), [])
    def has(self, kind, pkg): return bool(self.hits(kind, pkg))
    def file(self, kind, pkg):
        hits = self.hits(kind, pkg)
        assert hits, ('missing export', kind, pkg); ex, relative = hits[0]; return ex.path(relative)
    def exports(self, pkg): return self.meta.get(rel_pkg(pkg), {})
    def obj(self, pkg, ordinal):
        ex, relative, _ = self.exports(pkg)[ordinal]; d = load(ex.path(relative)); return d[0] if isinstance(d, list) else d
    def named(self, pkg, name):
        hits = [o for o, (_, _, n) in self.exports(pkg).items() if n == name]
        return self.obj(pkg, hits[0]) if len(hits) == 1 else None
    def cdo(self, pkg):
        leaf = rel_pkg(pkg).rsplit('/', 1)[-1]; return self.named(pkg, 'Default__' + leaf + '_C')
    def ref(self, ref):  # an object reference '/Game/Pkg.<ordinal>' -> that export
        path = (ref or {}).get('ObjectPath') or ''; m = re.fullmatch(r'(.+)\.(\d+)', path)
        if not m or int(m.group(2)) not in self.exports(m.group(1)): return None
        return self.obj(m.group(1), int(m.group(2)))


def defaults(ix, d, depth=0):
    """Properties of an export merged over its archetype chain (component instance <- class CDO <- parent class CDO)."""
    props = dict(d.get('Properties', {}))
    if depth < 8:
        t = ix.ref(d.get('Template'))
        if t is not None:
            for k, v in defaults(ix, t, depth + 1).items(): props.setdefault(k, v)
    return props


def recorded_effects(owners):
    plays = []; stops = defaultdict(list)
    marks = tuple(('"actor_net_guid":%d,' % g).encode() for g in owners)
    with (EVENTS / 'events.ndjson').open('rb') as stream:
        for line in stream:
            if b'Multicast' not in line or not any(m in line for m in marks): continue
            r = json.loads(line); fn = r.get('function_name', ''); p = r.get('payload') or {}
            if fn == 'MulticastStopContinuousEffect': stops[(r['actor_net_guid'], p.get('EffectId'))].append(r['time_ms'])
            elif fn in ('MulticastPlayContinuousEffect', 'MulticastPlayOneShotEffect') and p.get('EffectContainerPackagePath'):
                plays.append({'character_guid': r['actor_net_guid'], 'fxc': p['EffectContainerPackagePath'], 'play_ms': r['time_ms'], 'effect_id': p.get('EffectId'),
                              'continuous': fn == 'MulticastPlayContinuousEffect'})
    for e in plays:  # the first recorded stop of the same EffectId at/after the play; one-shots have no stop
        later = [t for t in stops.get((e['character_guid'], e['effect_id']), []) if t >= e['play_ms']] if e['continuous'] else []
        e['stop_ms'] = min(later) if later else None
    plays.sort(key=lambda e: (e['character_guid'], e['play_ms'], e['fxc']))
    return plays


def agent_of(pkg):
    m = re.search(r'/Characters/([^/]+)/', '/' + rel_pkg(pkg)); return m.group(1) if m else None


_CACHE = {}
def discover(pass_dir):
    """Per recorded ability class: CDO chain, 1P slot maps, attach point, 1P mesh and SCS attachments, effect containers with their
    1P montage and particle components. Cached per pass folder (the bundle builder and stage() share one scan)."""
    pass_dir = Path(pass_dir).resolve()
    if pass_dir in _CACHE: return _CACHE[pass_dir]
    ix = Index(pass_dir); data = load(ABILITY_DATA); assert data['source_replay_sha256'] == REPLAY_SHA
    ev_manifest = load(EVENTS / 'manifest.json'); assert ev_manifest['source_sha256'] == REPLAY_SHA
    classes = sorted({e['class_name'] for e in data['equipment']} - set(EXCLUDE))
    owners = sorted({e['character_guid'] for e in data['equipment'] if e['class_name'] in classes})
    plays = recorded_effects(owners); specs = []; skipped = {}
    for cls in classes:
        pkgs = sorted(ix.leaf.get(cls, ()))
        if len(pkgs) != 1 or ix.cdo(pkgs[0]) is None: skipped[cls] = 'no unique exported blueprint'; continue
        pkg = pkgs[0]; chain = []; arms = {}; gun = {}; attach = None; cur = pkg
        for _ in range(12):
            d = ix.cdo(cur)
            if d is None: break
            chain.append(game(rel_pkg(cur))); props = d.get('Properties', {})
            for e in props.get('CharacterAnims1P') or []: arms.setdefault(e['Key'].split('.')[-1].rstrip("'"), (e['Value'] or {}).get('AssetPathName'))
            for e in props.get('GunAnims1P') or []: gun.setdefault(e['Key'].split('.')[-1].rstrip("'"), (e['Value'] or {}).get('AssetPathName'))
            attach = attach or props.get('EquippableAttachPoint1P')
            t = (d.get('Template') or {}).get('ObjectPath')
            if not t: break
            cur = game(rel_pkg(t.rsplit('.', 1)[0]))
        # 1P mesh: the nearest chain element whose WeaponMesh1P component (template or inherited override) names a skeletal mesh
        mesh = None; mesh_owner = None
        for c in chain:
            for name in ('WeaponMesh1P', 'WeaponMesh1P_GEN_VARIABLE'):
                d = ix.named(c, name)
                sm = ((d or {}).get('Properties', {}).get('SkeletalMesh') or {}).get('ObjectPath')
                if sm: mesh, mesh_owner = game(rel_pkg(sm)), c; break
            if mesh: break
        # SCS static-mesh children of the 1P mesh component (Sova's arrow, Jett's knives); a child class override (<Var>_GEN_VARIABLE) wins
        attachments = []
        if mesh:
            seen = set()
            for c in reversed(chain):
                for o, (ex, relative, name) in sorted(ix.exports(c).items()):
                    if not name.startswith('SCS_Node'): continue
                    n = ix.obj(c, o).get('Properties', {})
                    if n.get('ParentComponentOrVariableName') != 'WeaponMesh1P' or n.get('InternalVariableName') in seen: continue
                    var = n['InternalVariableName']; sm = None
                    for cc in chain:  # most-derived first
                        d = ix.named(cc, var + '_GEN_VARIABLE')
                        if d and d.get('Type') == 'StaticMeshComponent' and (d.get('Properties', {}).get('StaticMesh') or {}).get('ObjectPath'):
                            sm = d['Properties']; break
                    if sm is None: continue
                    seen.add(var); attachments.append({'variable': var, 'socket': n.get('AttachToName'), 'mesh': game(rel_pkg(sm['StaticMesh']['ObjectPath'])), 'scs_package': c,
                                                       'location': sm.get('RelativeLocation'), 'rotation': sm.get('RelativeRotation'), 'scale': sm.get('RelativeScale3D')})
        ivals = [e for e in data['equipment'] if e['class_name'] == cls]
        dirs = {rel_pkg(c).rsplit('/', 1)[0] for c in chain if agent_of(c) == agent_of(pkg)}
        counts = defaultdict(set)
        for e in ivals:
            for p in plays:
                if p['character_guid'] == e['character_guid'] and e['start_ms'] <= p['play_ms'] < e['end_ms_exclusive']: counts[p['fxc']].add((e['start_ms']))
        fxcs = sorted(f for f, hit in counts.items() if agent_of(f) == agent_of(pkg) and ix.exports(f) and (rel_pkg(f).rsplit('/', 1)[0] in dirs or 2 * len(hit) >= len(ivals)))
        montages = []; particles = []
        for f in fxcs:
            for o, (ex, relative, name) in sorted(ix.exports(f).items()):
                d = ix.obj(f, o); typ = d.get('Type', '')
                if typ.startswith('Comp_FXC_PlayAnimation'):
                    props = defaults(ix, d); anim = (props.get('1P_Animation') or {}).get('ObjectPath')
                    if not anim or 'Attachment' in typ: continue
                    montages.append({'fxc': f, 'component': name, 'component_type': typ, 'target': 'gun' if 'Equippable' in typ else 'arms', 'montage_package': game(rel_pkg(anim)),
                                     'stop_with_effect': bool(props.get('StopAnimWhenEffectIsDestroyed', False)), 'play_rate': props.get('1P_PlayRate', 1.0)})
                elif typ in SPAWN_TYPES:
                    props = defaults(ix, d); tmpl = (props.get('EmitterTemplate1P') or {}).get('ObjectPath')
                    if not tmpl: continue
                    particles.append({'fxc': f, 'component': name, 'component_type': typ, 'particle': game(rel_pkg(tmpl)), 'kind': 'spawn',
                                      'target': 'gun' if typ.endswith('Equippable_C') else 'arms', 'attach': props.get('AttachPoint1P'),
                                      'camera': bool(props.get('Attach1PEffectToCamera', False)), 'offset': props.get('EmitterOffset1P'), 'rotation': props.get('EmitterRotation1P'),
                                      'scale': props.get('EmitterScale1P'), 'stop_behavior': props.get('StopEffectBehavior')})
                elif typ.startswith('Comp_FXC_HUD_Particle'):
                    # HUD particle components ride the 1P camera unless they name an arms socket (Reyna's Dismiss soul orb in her palm, birth trail)
                    # only an AttachSocket the component sets itself: the class default parks HUD particles on the camera (screen effects stay with Pov())
                    props = defaults(ix, d); tmpl = (props.get('HUD_Particle_Template') or {}).get('ObjectPath'); sock = d.get('Properties', {}).get('AttachSocket')
                    if not tmpl or not sock or sock in ('None', 'Camera', 'CameraSocket', 'VFX_Camera', 'VFX_CameraSocket'): continue
                    particles.append({'fxc': f, 'component': name, 'component_type': typ, 'particle': game(rel_pkg(tmpl)), 'kind': 'spawn', 'target': 'arms', 'attach': sock,
                                      'camera': False, 'offset': props.get('ParticleOffset'), 'rotation': props.get('ParticleRotation'), 'scale': props.get('ParticleScale'), 'stop_behavior': None})
                elif typ == 'EffectParticlesComponent':
                    props = d.get('Properties', {}); tmpl = (props.get('Template1P') or {}).get('ObjectPath'); a = props.get('Attach1P') or {}
                    if not tmpl or props.get('bShowIn1P') is False: continue
                    rt = a.get('RelativeTransform') or {}
                    particles.append({'fxc': f, 'component': name, 'component_type': typ, 'particle': game(rel_pkg(tmpl)), 'kind': 'effect', 'target': None,
                                      'attach': a.get('Bone'), 'component_reference': a.get('Component'), 'relative_transform': rt})
        anim_paths = sorted({game(rel_pkg(arms[k])) for k in ARMS_SLOTS if arms.get(k)} | {game(rel_pkg(gun[k])) for k in GUN_SLOTS if gun.get(k)} | {m['montage_package'] for m in montages}
                            | ({BOW['hold']} if cls in SPECIAL else set()) | {CORE_POSE})
        specs.append({'equipment_class': cls, 'package': game(rel_pkg(pkg)), 'agent': agent_of(pkg), 'chain': chain, 'arms_slots': arms, 'gun_slots': gun,
                      'attach_point': attach or DEFAULT_ATTACH, 'attach_inferred': attach is None, 'mesh': mesh, 'mesh_owner': mesh_owner, 'attachments': attachments,
                      'fxc': fxcs, 'montages': montages, 'particles': particles, 'animations': anim_paths, 'intervals': len(ivals)})
    result = {'index': ix, 'specs': specs, 'skipped': skipped, 'plays': plays, 'classes': classes}
    _CACHE[pass_dir] = result
    return result


def particle_roots(pass_dir):
    """1P particle packages the bundle must carry for the staged abilities (the bundle builder resolves them like any other)."""
    return sorted({p['particle'] for s in discover(pass_dir)['specs'] for p in s['particles']})


def rotator_quat(r):  # UE FRotator::Quaternion
    p, y, ro = (math.radians((r or {}).get(k, 0)) * .5 for k in ('Pitch', 'Yaw', 'Roll'))
    sp, cp, sy, cy, sr, cr = math.sin(p), math.cos(p), math.sin(y), math.cos(y), math.sin(ro), math.cos(ro)
    return [cr * sp * sy - sr * cp * cy, -cr * sp * cy - sr * cp * sy, cr * cp * sy - sr * sp * cy, cr * cp * cy + sr * sp * sy]


def vec(v, default):
    return [float((v or {}).get(k, d)) for k, d in zip('XYZ', default)] if isinstance(v, dict) else list(default)


def stage(out, pass_dir):
    out = Path(out); pass_dir = Path(pass_dir).resolve(); dst = out / 'ability-pov'
    assert not dst.exists(), dst
    found = discover(pass_dir); ix = found['index']
    dst.mkdir(parents=True); files = []; sources = {}

    def put(src, suffix=None):
        src = Path(src); h = sha(src); name = h + (suffix or src.suffix.lower()); target = dst / name
        if not target.exists(): shutil.copy2(src, target); files.append({'file': 'ability-pov/' + name, 'sha256': h})
        sources[str(src)] = h
        return {'file': name, 'sha256': h}

    skel = load(ix.file('skeleton', '/Game/Characters/_Core/1P/Models/FP_Core_Skeleton'))
    arm_bones = {b['Name'].lower(): b['Name'] for b in skel['Bones']}; arm_sockets = {s['Name'].lower(): s for s in skel['Sockets']}
    skeletons = {'FP_Core_Skeleton': skel}
    blob = bytearray(b'MVMPOV01' + struct.pack('<II', 1, 0)); clips = {}

    def skeleton_for(path):
        leaf = path.rsplit('.', 1)[-1]
        if leaf not in skeletons: skeletons[leaf] = load(ix.file('skeleton', path))
        return skeletons[leaf]

    def pack(pkg, target, library):
        p = rel_pkg(pkg); name = PREFIX + p.rsplit('/', 1)[-1]
        if (name, target) in clips: return clips[(name, target)]
        path = ix.file('anim', pkg); d = load(path); bones = d['Bones']; names = [b['Name'] for b in bones]; count = d['NumFrames']
        assert len(d['Frames']) == d['ExportedFrames'] == count and 1 <= count <= 8192 and len(set(names)) == len(names) == d['SkeletonBones']
        keyed = [b.get('SourceTrackPresent') is True for b in bones]; reliable = [True] * len(names); floats = array('f')
        for fi, frame in enumerate(d['Frames']):
            assert frame['Frame'] == fi and len(frame['Tracks']) == len(names)
            for bi, t in enumerate(frame['Tracks']):
                assert t['Name'] == names[bi]; q, tr, s = t['RotationUEQuat'], t['TranslationUECm'], t['Scale3D']; vals = q + tr + s
                assert len(vals) == 10 and all(math.isfinite(v) for v in vals)
                norm = math.sqrt(sum(v * v for v in q))
                if norm < .5 or max(abs(v) for v in s) < 1e-6: reliable[bi] = False
                floats.extend(vals)
        reference = None; self_ref = d.get('IsAdditive') and rel_pkg(d['RefPoseSeq']) == p
        if d.get('IsAdditive'):
            # A self-referencing additive (RefPoseType AnimFrame of itself, e.g. FP_Core_Rifle_Idle_Additive) uses its own keyed/reliable bits.
            reference = {'name': name, 'bones': names, 'keyed': ''.join('1' if k else '0' for k in keyed), 'reliable': ''.join('1' if r else '0' for r in reliable)} if self_ref else pack(d['RefPoseSeq'], target, library)
            assert reference['bones'] == names
            sk = skeleton_for(d['SkeletonPath']); bind = sk['Bones']; modes = sk.get('BoneTranslationRetargeting') or ['Animation'] * len(bind)
            assert [b['Name'] for b in bind] == names
            bad_rot = []; bad_t = []
            for i, b in enumerate(bind):  # same reliability rule as the main library's additive staging (stage_source_pov_r4)
                q = b['RotationUEQuat']; n = math.sqrt(sum(v * v for v in q))
                nonidentity = n < .5 or math.degrees(2 * math.acos(min(1.0, abs(q[3]) / n))) > 1e-3
                lost = modes[i] == 'Animation' and math.sqrt(sum(v * v for v in b['TranslationUECm'])) > 1e-3
                bad_rot.append(reference['keyed'][i] == '0' and nonidentity); bad_t.append(reference['keyed'][i] == '0' and lost)
            for i in range(len(names)):
                bad = bad_rot[i] or bad_t[i] or reference['reliable'][i] == '0'
                if d.get('AdditiveAnimType') == 'AAT_RotationOffsetMeshSpace':
                    parent = bones[i]['ParentIndex']
                    while parent >= 0: bad = bad or bad_rot[parent]; parent = bones[parent]['ParentIndex']
                reliable[i] = reliable[i] and not bad
        if sys.byteorder != 'little': floats.byteswap()
        payload = floats.tobytes(); assert len(payload) == count * len(names) * 40
        offset = len(blob); blob.extend(payload); length = float(d['SequenceLength']); assert length > 0
        record = {'name': name, 'target': target, 'weapon': library, 'state': 'sequence', 'byte_offset': offset, 'frames': count, 'length': length,
                  'rate': (count - 1) / length if count > 1 else 0.0, 'rate_scale': float(d.get('RateScale') or 1.0), 'bones': names, 'keyed': ''.join('1' if k else '0' for k in keyed),
                  'reliable': ''.join('1' if r else '0' for r in reliable), 'additive': bool(d.get('IsAdditive')),
                  'reference': reference['name'] if reference else None, 'reference_frame': int(d.get('RefFrameIndex') or 0),
                  'additive_type': d.get('AdditiveAnimType'), 'source_path': d['SourcePath'], 'source_sha256': sha(path), 'skeleton': d['SkeletonPath']}
        clips[(name, target)] = record; return record

    def montage(pkg, target, library):
        summary = load(ix.file('montage', pkg)); raw = load(ix.file('raw', pkg))
        raw = raw[0] if isinstance(raw, list) else raw; props = raw.get('Properties', raw)
        def blend(key): v = props.get(key); return float(v['BlendTime']) if isinstance(v, dict) and 'BlendTime' in v else MONTAGE_BLEND_DEFAULT
        slots = []
        for slot in summary['Slots']:
            segs = [{'clip': pack(s['Animation'], target, library)['name'], 'start_pos': s['StartPos'], 'anim_start': s['AnimStartTime'], 'anim_end': s['AnimEndTime'],
                     'rate': s['AnimPlayRate'], 'loops': s['LoopingCount']} for s in slot['Segments'] if s.get('Animation')]
            if segs: slots.append({'slot': slot['Slot'], 'segments': segs})
        if not slots: return None
        assert all(s['segments'] == slots[0]['segments'] for s in slots), (pkg, 'slots disagree')
        sections = [{'name': c['Name'], 'next': c['Next'], 'time': c['TimeSeconds']} for c in summary['CompositeSections']]
        return {'montage': summary['Name'], 'length': summary['LengthSeconds'], 'rate_scale': summary['RateScale'], 'blend_in': blend('BlendIn'),
                'blend_out': blend('BlendOut'), 'auto_blend_out': props.get('bEnableAutoBlendOut', True), 'slots': [s['slot'] for s in slots],
                'segments': slots[0]['segments'], 'sections': sections,
                'blend_defaults_note': 'absent BlendIn/BlendOut = UAnimMontage default 0.25 s (CUE4Parse omits default-valued properties)'}

    def material_rows(info_slots, glb_path, mesh_pkg):
        b = Path(glb_path).read_bytes(); n = struct.unpack_from('<I', b, 12)[0]; doc = json.loads(b[20:20 + n]); rows = []
        for mat in doc.get('materials', []):
            name = mat.get('name', ''); hit = [s for s in info_slots if s.get('Material') and rel_pkg(s['Material']).rsplit('/', 1)[-1].lower() == name.lower()]
            if not hit or not ix.has('json', hit[0]['Material']): rows.append({'name': name, 'missing': 'material description not exported'}); continue
            mpkg = rel_pkg(hit[0]['Material']); mj = load(ix.file('json', mpkg))
            params = mj.get('Parameters', {}); tex = mj.get('Textures', {}); over = params.get('Properties', {}).get('BasePropertyOverrides', {}) or {}
            switches = params.get('Switches', {}); shading = over.get('ShadingModel', ''); two = bool(over.get('TwoSided', False))
            def png(texture): return put(ix.file('png', texture)) if ix.has('png', texture) else None
            if shading.endswith('MSM_Unlit') and switches.get('Emissive_aToggle') and tex.get('Emissive_Base') and ix.has('png', tex['Emissive_Base']):
                blend = over.get('BlendMode', 'EBlendMode::BLEND_Opaque' if over.get('bOverride_BlendMode') else 'EBlendMode::BLEND_Translucent')
                col = params.get('Colors', {}).get('Emissive_ColorMult', {'R': 1, 'G': 1, 'B': 1}); sc = params.get('Scalars', {})
                rows.append({'name': name, 'source_material': hit[0]['Material'], 'double_sided': two, 'vfx_emissive': {
                    'texture': png(tex['Emissive_Base']), 'emission_linear': [col['R'], col['G'], col['B']], 'power': sc.get('Emissive_Base_Power', 1.0),
                    'blend': blend.rsplit('_', 1)[-1].lower(), 'rotate_turns': sc.get('Emissive_Rotate', 0.0), 'offset': [sc.get('Emissive_OffsetU', 0.0), sc.get('Emissive_OffsetV', 0.0)],
                    'scale': [sc.get('Emissive_ScaleU', 1.0), sc.get('Emissive_ScaleV', 1.0)], 'scroll_per_second': [sc.get('Emissive_ScrollU', 0.0), sc.get('Emissive_ScrollV', 0.0)],
                    'alpha_enabled': bool(switches.get('Alpha_aToggle', False)), 'vertex_color_switch': bool(switches.get('StaticMeshColor_aToggle', False)),
                    'evidence': 'Generic VFX MI parameters: Emissive_Base texture x Emissive_ColorMult (linear HDR), static switches, blend override (absent value with bOverride = Opaque). '
                                'UV rotate/offset/scale order INFERRED (graph not exported); scroll not animated; mesh COLOR_0 all-zero = no stream (white)'}})
            else:
                roles = {}
                for key, value in tex.items():  # every exported texture parameter by its native name; the app's cosmetic factory picks the roles
                    t = png(value) if isinstance(value, str) else None
                    if t: roles[key] = t
                for want, keys in (('Albedo', ('Albedo', 'PM_Diffuse', 'Diffuse_Base', 'BC_Texture')), ('MRS', ('MRS', 'PM_SpecularMasks')), ('Normal', ('Normal', 'PM_Normals', 'Normal_Base'))):
                    k = next((k for k in keys if k in roles), None)
                    if k and want not in roles: roles[want] = roles[k]
                rows.append({'name': name, 'source_material': hit[0]['Material'], 'double_sided': two, 'native_parameters': params, 'textures': roles})
        return rows

    def socket_entry(sockets, bones, name, note):
        """Resolve an attach name (bone or socket, case-insensitive) on a skeleton to {bone, rotation/translation/scale}."""
        if not name or name == 'None': return None
        s = sockets.get(name.lower())
        if s: return {'name': name, 'bone': s['Bone'], 'rotation_ue_quat': rotator_quat(s['RelativeRotationUEDeg']), 'translation_ue_cm': s['RelativeLocationUECm'], 'scale': s['RelativeScale'], 'evidence': note + ' (socket)'}
        b = bones.get(name.lower())
        if b: return {'name': name, 'bone': b, 'rotation_ue_quat': [0, 0, 0, 1], 'translation_ue_cm': [0, 0, 0], 'scale': [1, 1, 1], 'evidence': note + ' (bone)'}
        return None

    data = load(ABILITY_DATA); abilities = []; rigs = []; staged_particles = set(); unstaged = []
    for spec in found['specs']:
        cls = spec['equipment_class']; lib = cls; special = SPECIAL.get(cls, {}); notes = []
        missing_anims = [a for a in spec['animations'] if not (ix.has('anim', a) or ix.has('montage', a))]
        slots = {}
        def slot(role, path, target='arms'):
            if path and ix.has('anim', path): slots[role] = pack(path, target, lib)['name']
        arms = spec['arms_slots']; gun = spec['gun_slots']
        slot('arms_reference', arms.get('IdleBaseAnimSlot1P')); slot('arms_idle', arms.get('IdleAdditiveAnimSlot1P'))
        slot('arms_run', arms.get('RunAnimSlot1P')); slot('arms_walk', arms.get('WalkAnimSlot1P')); slot('arms_crouch_walk', arms.get('CrouchWalkAnimSlot1P'))
        # An additive in the base slot (Clove's map smoke, Jett's smoke loop): its reference pose is the base and it plays as the idle additive (INFERRED).
        base = next((c for c in clips.values() if c['name'] == slots.get('arms_reference') and c['target'] == 'arms'), None)
        if base and base['additive']:
            ref = base['reference']; slots.setdefault('arms_idle', base['name']); slots['arms_reference'] = ref
            notes.append('IdleBaseAnimSlot1P holds an additive: its reference pose is the base and the additive plays as idle (INFERRED)')
        montages = []
        for m in spec['montages']:
            if m['target'] == 'gun' and not spec['mesh']: continue
            if not ix.has('montage', m['montage_package']): continue
            r = montage(m['montage_package'], m['target'], lib)
            if r is None: continue
            r.update({'fxc': m['fxc'], 'component': m['component'], 'component_type': m['component_type'], 'target': m['target'], 'stop_with_effect': m['stop_with_effect'], 'play_rate': m['play_rate']})
            montages.append(r)
        if 'arms_reference' not in slots:
            # No base slot of its own (Jett's dash/updraft, Iso's shield): the arms play their montages over the agent's core ability idle pose (INFERRED)
            slot('arms_reference', CORE_POSE); notes.append('no IdleBaseAnimSlot1P: core ability idle pose FP_Core_Ability_IdlePose (INFERRED)')
        if 'arms_reference' not in slots or not montages and 'arms_idle' not in slots:
            unstaged.append({'class': cls, 'reason': 'no exported 1P base pose or montage', 'missing_animations': missing_anims}); continue
        record = {'equipment_class': cls, 'agent': spec['agent'], 'library': lib, 'slots': slots, 'montages': montages, 'cdo_chain': spec['chain'], 'fxc': spec['fxc'],
                  'attach_point': spec['attach_point'], 'attach_inferred': spec['attach_inferred'], 'missing_animations': missing_anims,
                  'evidence': 'Native CDO CharacterAnims1P/GunAnims1P slots (child keys over parent), FXC Comp_FXC_PlayAnimation 1P montages; recorded EffectManager play/stop edges', 'notes': notes}
        rig_bones = {}; rig_sockets = {}
        if spec['mesh'] and ix.has('glb', spec['mesh']) and ix.has('meshinfo', spec['mesh']):
            mesh_pkg = spec['mesh']; info = load(ix.file('meshinfo', mesh_pkg)); glb = ix.file('glb', mesh_pkg)
            rig_bones = {b['Name'].lower(): b['Name'] for b in info.get('Bones', [])}; rig_sockets = {s['Name'].lower(): s for s in info.get('Sockets', []) or []}
            if gun.get('IdleAnimSlotGun1P'): slot('gun_idle', gun['IdleAnimSlotGun1P'], 'gun')
            if gun.get('RunAnimSlotGun1P'): slot('gun_run', gun['RunAnimSlotGun1P'], 'gun')
            if special.get('hold'): slots['gun_hold'] = pack(special['hold'], 'gun', lib)['name']
            if special.get('graph'):
                graph = ix.cdo(special['graph'])['Properties']; filters = {}
                for s, node in special['slot_filters'].items(): filters[s] = [f['BoneName'] for layer in graph[node]['LayerSetup'] for f in layer['BranchFilters']]
                for m in montages:  # a montage only on filtered slots (e.g. OverrideWingSlot) poses just those branches; any full-body slot poses everything
                    m['bone_filter'] = sorted({b for s in m['slots'] for b in filters[s]}) if m['target'] == 'gun' and all(s in filters for s in m['slots']) else []
            sock = socket_entry(arm_sockets, arm_bones, spec['attach_point'], 'CDO EquippableAttachPoint1P' + (' (INFERRED default)' if spec['attach_inferred'] else ''))
            assert sock, (cls, spec['attach_point'])
            rig = {'code': lib, 'rig': put(glb), 'materials': material_rows(info['MaterialSlots'], glb, mesh_pkg), 'source_package': mesh_pkg, 'skeleton': info.get('SkeletonPath'),
                   'attach_socket': {'socket': spec['attach_point'], 'bone': sock['bone'], 'rotation_ue_quat': sock['rotation_ue_quat'], 'translation_ue_cm': sock['translation_ue_cm'], 'scale': sock['scale'],
                                     'evidence': sock['evidence'] + ' on the 1P arms (FP_Core_Skeleton); component space = socket (no root registration)'},
                   'attachments': []}
            for a in spec['attachments']:
                if not (ix.has('glb', a['mesh']) and ix.has('smeshinfo', a['mesh'])): notes.append('attachment mesh not exported: ' + a['mesh']); continue
                at = socket_entry(rig_sockets, rig_bones, a['socket'], 'SCS AttachToName on the 1P mesh')
                if at is None: notes.append('attachment socket unresolved: ' + str(a['socket'])); continue
                ainfo = load(ix.file('smeshinfo', a['mesh'])); aglb = ix.file('glb', a['mesh'])
                # the component's own relative transform composes under the socket (UE: component -> socket -> bone)
                rel = {'rotation_ue_quat': rotator_quat(a['rotation']), 'translation_ue_cm': vec(a['location'], (0, 0, 0)), 'scale': vec(a['scale'], (1, 1, 1))}
                entry = {'socket': at['name'], 'socket_bone': at['bone'], 'component': a['variable'], 'parent_component': 'WeaponMesh1P', 'rig': put(aglb),
                         'materials': material_rows(ainfo['MaterialSlots'], aglb, a['mesh']), 'source_package': a['mesh'],
                         'rotation_ue_quat': at['rotation_ue_quat'], 'translation_ue_cm': at['translation_ue_cm'], 'scale': at['scale'], 'component_relative': rel}
                if a['variable'] in special.get('hide', {}):
                    entry['hide_from_fxc'] = special['hide'][a['variable']]
                    entry['hide_note'] = 'INFERRED: the mesh hides from the recorded fire effect until unequip (blueprint visibility toggle is bytecode, not exported)'
                rig['attachments'].append(entry)
            rigs.append(rig); record['rig'] = lib
            if special.get('hold'): record['hold_note'] = 'gun_hold: bow anim graph sequence player shown after the draw montage ends while the charge FXC is live (INFERRED state)'
        elif spec['mesh']:
            notes.append('1P mesh not exported: ' + spec['mesh'])
        # 1P particle components: attach point resolved on the 1P mesh (equippable components) or the 1P arms (character components);
        # EffectParticlesComponent bones resolve on the equippable mesh first, then the arms (INFERRED target)
        parts = []
        for p in spec['particles']:
            target = p['target']; at = None
            if p['kind'] == 'spawn':
                if p['camera']: target = 'camera'
                elif target == 'gun': at = socket_entry(rig_sockets, rig_bones, p['attach'], 'AttachPoint1P on the 1P mesh') if record.get('rig') else None
                else: at = socket_entry(arm_sockets, arm_bones, p['attach'] or 'Root', 'AttachPoint1P on the 1P arms')
                rel = {'rotation_ue_quat': rotator_quat(p['rotation']), 'translation_ue_cm': vec(p['offset'], (0, 0, 0)), 'scale': vec(p['scale'], (1, 1, 1))}
            else:
                if (p.get('component_reference') or {}).get('Mode', '').endswith('Property'): unstaged.append({'class': cls, 'particle': p['particle'], 'reason': 'attach component is a runtime blueprint property'}); continue
                at = socket_entry(rig_sockets, rig_bones, p['attach'], 'Attach1P bone on the 1P mesh (INFERRED target)') if record.get('rig') else None
                target = 'gun' if at else 'arms'
                at = at or socket_entry(arm_sockets, arm_bones, p['attach'], 'Attach1P bone on the 1P arms (INFERRED target)')
                rt = p['relative_transform']; q = rt.get('Rotation') or {}
                rel = {'rotation_ue_quat': [q.get('X', 0), q.get('Y', 0), q.get('Z', 0), q.get('W', 1)], 'translation_ue_cm': vec(rt.get('Translation'), (0, 0, 0)), 'scale': vec(rt.get('Scale3D'), (1, 1, 1))}
            if target != 'camera' and at is None: unstaged.append({'class': cls, 'particle': p['particle'], 'reason': f"attach point {p['attach']!r} unresolved on the {target}"}); continue
            leaf = p['particle'].rsplit('/', 1)[-1]
            if leaf in EXCLUDE_PARTICLES: unstaged.append({'class': cls, 'particle': p['particle'], 'component': p['component'], 'reason': EXCLUDE_PARTICLES[leaf]}); continue
            parts.append({'fxc': p['fxc'], 'component': p['component'], 'component_type': p['component_type'], 'particle': p['particle'], 'target': target,
                          'socket': at, 'relative': rel, 'stop_behavior': p.get('stop_behavior')})
            staged_particles.add(p['particle'])
        record['particles'] = parts
        abilities.append(record)

    used = {c['name'] for c in clips.values()}
    (dst / 'ability-pov.bin').write_bytes(bytes(blob)); files.append({'file': 'ability-pov/ability-pov.bin', 'sha256': sha(dst / 'ability-pov.bin')})
    wanted = {r['equipment_class'] for r in abilities}; owners = {e['character_guid'] for e in data['equipment'] if e['class_name'] in wanted}
    fxcs = {rel_pkg(f) for r in abilities for f in r['fxc']}
    plays = [{k: e[k] for k in ('character_guid', 'fxc', 'play_ms', 'stop_ms', 'effect_id', 'continuous')} for e in found['plays'] if e['character_guid'] in owners and rel_pkg(e['fxc']) in fxcs]
    doc = {'schema': 'mvm-ability-pov-2', 'animation_binary': {'file': 'ability-pov.bin', 'sha256': sha(dst / 'ability-pov.bin')},
           'units': 'Animation: UE local centimetres, left-handed Z-up, quaternion X,Y,Z,W. Rigs: CUE4Parse glTF metres Y-up. Sockets/relative transforms: UE.',
           'clips': list(clips.values()), 'rigs': rigs, 'abilities': abilities, 'recorded_effects': plays, 'particles': sorted(staged_particles),
           'skipped': found['skipped'], 'unstaged': unstaged, 'excluded': EXCLUDE,
           'sources': {'events': {'manifest_sha256': sha(EVENTS / 'manifest.json'), 'events_bytes': (EVENTS / 'events.ndjson').stat().st_size, 'replay_sha256': REPLAY_SHA},
                       'ability_data_sha256': sha(ABILITY_DATA), 'files': sources},
           'limits': ['Montage phase = recorded FXC play edge; montage stop = recorded FXC stop (StopAnimWhenEffectIsDestroyed) or the next montage in the slot group',
                      'Look aim offsets, hand IK, anim-graph state machines and the bow string-to-hand ModifyBone are not evaluated',
                      'Default 1P attach socket, bow hold state, slot bone filters, arrow hide on fire, generic VFX UV transform order and EffectParticlesComponent attach target are inferred',
                      '1P particles are evaluated in the viewmodel camera space at the current socket transform (world-space trails are not reproduced)']}
    (dst / 'ability-pov.json').write_text(json.dumps(doc, indent=0), encoding='utf-8')
    files.append({'file': 'ability-pov/ability-pov.json', 'sha256': sha(dst / 'ability-pov.json')})
    return files


if __name__ == '__main__':
    base, tag = Path(sys.argv[1]).resolve(), sys.argv[2]
    pass_dir = Path(os.environ.get('MVM_VFX_PASS') or TASK / 'agent-vfx-pass-20261019').resolve(); out = pass_dir / f'source-vfx-{tag}'
    assert tag.startswith('eqp') and not out.exists() and (base / 'manifest.json').exists(), 'tag must be new and start with eqp'
    shutil.copytree(base, out, ignore=shutil.ignore_patterns('ability-pov'))
    manifest = load(out / 'manifest.json'); manifest['files'] = [f for f in manifest['files'] if not f['file'].startswith('ability-pov/')]
    manifest['files'] += stage(out, pass_dir); manifest['ability_pov_base_bundle'] = base.name
    (out / 'manifest.json').write_text(json.dumps(manifest, indent=0), encoding='utf-8'); print(out, len(manifest['files']))
