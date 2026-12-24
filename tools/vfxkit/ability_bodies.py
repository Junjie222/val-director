"""The third-person side of an agent's abilities for an effect bundle (ability-3p/, schema mvm-ability-pov-supplement-1): how the body
holds and casts an ability, and the model other players see in its hands.

  find(source, classes, listing)               {code, abilities, casts}: held poses and models by class, animations by effect container
  stage(source, clips, found, files)           supplement.json, ability-3p.bin and the skeletons the clips were made on

Poses, angles, directions, sockets and rates are the classes' own. Best guesses, marked as such: the sample of a movement blend taken as
walk and run (the one straight ahead), the clip a held model plays while nothing happens (by its name), the class an effect belongs to
when none names it (by its folder). Not here: movements of cloth and hair meshes, aim offsets, turns, jumps and the second mode of an
ability that has one."""
import hashlib, json, re, sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))
from ability_arms import DEFAULT_ATTACH, Clips, attach_point, by_direction, components, containers, equipment, materials, montages, on_model, owner, replaced, rotator, slot_map, vector, with_defaults  # noqa: E402
from effect_source import game_path, leaf, package_file, package_of, reference  # noqa: E402

SCHEMA, FOLDER, PREFIX, BODY = 'mvm-ability-pov-supplement-1', 'ability-3p', 'ab3p:', '/Game/Characters/_Core/3P/Models/Core_Skeleton'
OTHER = 'moves something the ability placed, not the body'
ABILITY = re.compile(r'(Ability|Equippable|Gun)_')
UPPER = {'idle': ('IdleBaseUpperBody3P', 'IdleUpperBody3P'), 'walk': ('WalkUpperBody3P', 'RunUpperBody3P'), 'run': ('RunUpperBody3P',), 'crouch_idle': ('CrouchUpperBody3P',), 'crouch_walk': ('CrouchWalkUpperBody3P',)}
LOWER = {'idle': ('IdleLowerBody3P',), 'walk': ('WalkLowerBody3P', 'RunLowerBody3P'), 'run': ('RunLowerBody3P',), 'crouch_idle': ('CrouchLowerBody3P',), 'crouch_walk': ('CrouchWalkLowerBody3P',)}
LIMITS = ['Movements of cloth and hair meshes are not in this file.', 'Aim offsets, turns, jumps and the second mode of an ability are not in this file.', 'Which part of the body a slot moves is decided by the agent\'s animation graph, which is code.']


def casts(source, effect):
    """What an effect container plays on the body (body) or on the held model (gun3p), once for each view angle or movement direction."""
    rows = []
    for name, rate, clip, degrees in by_direction(source, effect, '3P'):
        rows += [{'fxc': effect, 'component': name, 'target': 'body', 'montage': clip, 'stop_with_effect': False, 'play_rate': rate, 'motion_direction_degrees': d} for d in degrees]
    for item in components(source, effect):
        kind = item['Type'] or ''
        if not kind.startswith('Comp_FXC_PlayAnimation') or 'Attachment' in kind: continue
        p = with_defaults(source, item.get('Data') or {}); row = {'fxc': effect, 'component': item['Name'], 'target': 'gun3p' if 'Equippable' in kind else 'body', 'stop_with_effect': bool(p.get('StopAnimWhenEffectIsDestroyed', False)), 'play_rate': p.get('3P_PlayRate', 1.0)}
        angles = [(float(a['Key']), clip) for a in p.get('AngleTo3P_Animation') or [] if (clip := reference(a.get('Value')))] if p.get('UseAngleMatching3P_Animation') else []
        if angles: rows += [{**row, 'montage': clip, 'pitch_variant_degrees': angle} for angle, clip in angles]
        elif clip := reference(p.get('3P_Animation')): rows.append({**row, 'montage': clip})
    return rows


def idle_of(mesh, paths):
    """The clip a held model plays while nothing happens: named like the mesh, ending in Idle."""
    stem = re.sub(r'_Skelmesh$', '', leaf(mesh), flags=re.I).lower(); folder = mesh.split('/1P/')[0].split('/3P/')[0] + '/3P/'
    fits = [p for p in map(game_path, paths) if p.lower().startswith(folder.lower()) and re.fullmatch(re.escape(stem) + r'_idle(_loop)?', leaf(p).lower())]
    return min(fits, key=lambda p: (len(p), p), default=None)


def find(source, classes, paths):
    abilities = []; named = {}
    for path in classes:
        if not ABILITY.match(leaf(path)): continue
        chain = source.chain(path); upper, lower = (slot_map(source, chain, f'CharacterAnims{part}Body3P') for part in ('Upper', 'Lower')); mesh, own, attachments = equipment(source, chain, 'WeaponMesh3P'); path = source.name(path)
        for effect in containers(source, chain, classes): named.setdefault(effect, []).append(path)
        abilities.append({'class': leaf(path), 'package': path, 'upper': {k: v for k, v in upper.items() if any(k in keys for keys in UPPER.values())}, 'lower': {k: v for k, v in lower.items() if any(k in keys for keys in LOWER.values())}, 'mesh': mesh, 'component': own, 'attachments': attachments,
                          'attach': next((v for c in chain if (v := source.defaults(c).get('EquippableAttachPoint3P'))), None), 'idle': idle_of(mesh, paths) if mesh else None})
    rows = []; folder = lambda p: p.rsplit('/', 1)[0]
    for effect in (source.name(c) for c in classes if leaf(c).startswith('FXC_')):
        for row in casts(source, effect):
            users = named.get(effect, [])
            if row['target'] == 'gun3p': rows += [{**row, 'equipment_class': leaf(u)} for u in users if any(a['package'] == u and a['mesh'] for a in abilities)]
            else:  # one effect is one movement of the body, so it is written once, for the class nearest to it
                near = min(users, key=lambda u: (folder(u) != folder(effect), re.search(r'(Parent|Base)$', leaf(u)) is not None, len(u), u), default=None); rows.append({**row, 'equipment_class': leaf(near) if near else None})
    code = next((owner(c) for c in classes if owner(c)), None)
    return {'code': code, 'abilities': [a for a in abilities if a['upper'] or a['mesh']], 'casts': rows}


def clip_packages(found):
    wanted = {r['montage'] for r in found['casts']} | {v for a in found['abilities'] for v in (*a['upper'].values(), *a['lower'].values(), a['idle']) if v}
    return sorted({package_file(p) for p in wanted} | {package_file(BODY)}) if wanted else []


def named_for(code):
    """One name per clip of a set: a clip of the agent keeps its own name, a shared one carries the agent's, so no two agents' lists collide."""
    names, taken = {}, set()

    def name(path):
        if path not in names:
            stem = leaf(path); label = PREFIX + (stem if owner(path) == code and code.lower() in stem.lower() else f'{code}.{stem}'); given = label
            while given in taken: given = f'{label}.{len(taken)}'
            taken.add(given); names[path] = given
        return names[path]
    return name


def refused(source):
    def why(path, target):
        facts = source.facts(path); other = target == 'body' and facts and facts.get('SkeletonPath') and not {'Spine1', 'R_Hand', 'L_Hand'} <= {b['Name'] for b in (source.facts(facts['SkeletonPath']) or {}).get('Bones') or []}
        return 'not a third-person animation' if 'FP_' in leaf(path) or not other and ('/1P/' in path or '/3P/' not in path) else OTHER if other else None
    return why


def pose(clips, path, role):
    """[(clip package, rate)] of a base slot: the sequence itself, or the samples of a movement blend straight ahead, slowest first."""
    facts = clips.s.facts(path) or {}
    if 'Samples' not in facts: return [(package_of(path), 1.0)] if clips.s.clip(path) else []
    ahead = sorted((s['SampleValue'][1], package_of(s['Animation']), s.get('RateScale') or 1.0) for s in facts['Samples'] if s.get('Animation') and abs(s['SampleValue'][0]) < 1 and s['SampleValue'][1] > 0)
    return [ahead[-1 if role in ('run', 'crouch_walk') else 0][1:]] if ahead else []


def named_in(source, path):
    """A montage or clip, with the clips the montage names."""
    return [source.name(package_of(s['Animation'])) for slot in (source.facts(path) or {}).get('Slots') or [] for s in slot['Segments'] if s.get('Animation')] + [source.name(path)]


def compact(clips, used):
    """(binary, records) of the clips something plays, each with only the bones it moves: the reader leaves the others alone, and they
    are more than half of the data. An additive clip and the pose it is made on stay whole."""
    rows = list(clips.rows.values()); added = [c for c in rows if c['additive'] and c['name'] in used]; whole = {c['name'] for c in added} | {c['reference'] for c in added}; data = bytearray(clips.data[:16]); records = []
    with memoryview(clips.data) as old:
        for c in rows:
            if c['name'] not in used and c['name'] not in whole: continue
            keep = list(range(len(c['bones']))) if c['name'] in whole else [i for i, k in enumerate(c['keyed']) if k == '1'] or [0]; runs = []; offset = len(data)
            for i in keep:
                if runs and runs[-1][1] == i: runs[-1][1] = i + 1
                else: runs.append([i, i + 1])
            for start in range(c['byte_offset'], c['byte_offset'] + c['frames'] * len(c['bones']) * 40, len(c['bones']) * 40):
                for a, b in runs: data += old[start + 40 * a:start + 40 * b]
            records.append({**c, 'byte_offset': offset, 'bones': [c['bones'][i] for i in keep], **{k: ''.join(c[k][i] for i in keep) for k in ('keyed', 'reliable')}})
    return bytes(data), records


def needs_own(source, found):
    """Whether a held model sits on a point of the body that the shared skeleton does not have."""
    facts = source.facts(BODY) or {}; return any(a['mesh'] and a['attach'] and not attach_point(facts, a['attach'], '') for a in found['abilities'])


def stage(source, exported, found, files):
    """Writes ability-3p/ through files. Returns ({routes, held, models}, what was left out and why)."""
    code = found['code']; clips = Clips(exported, named_for(code), refused(exported)); left = []; body, held_model, bases, rigs = [], [], [], []; skeletons = {}; done = set()
    for r in found['casts']:
        records = montages(clips, r['montage'], r['target'], r['equipment_class'] or '')
        if not records:
            if (reasons := {clips.missing[c] for c in named_in(clips.s, r['montage']) if c in clips.missing}) != {OTHER}: left.append({'class': leaf(r['fxc']), 'reason': f"third-person movement not readable: {leaf(r['montage'])} ({', '.join(sorted(reasons)) or ('it names no animation' if clips.s.has(r['montage']) else 'not exported')})"})
            continue
        for record in records:
            route = {**record, **{k: r[k] for k in ('fxc', 'component', 'target', 'stop_with_effect', 'play_rate', 'pitch_variant_degrees', 'motion_direction_degrees', 'equipment_class') if k in r}, 'native_slot': record['slots'][0], 'start_time': 0, 'agent': code, 'bone_filter': [], 'source_montage_path': r['montage'], 'evidence': 'Effect container class; its slot, sections, angles and rates'}
            key = (route['fxc'], route['target'], route['native_slot'], route.get('pitch_variant_degrees'), route.get('motion_direction_degrees'), route['montage'], route['equipment_class'])
            if key not in done and route['play_rate'] > 0 and route['rate_scale'] > 0: done.add(key); (body if r['target'] == 'body' else held_model).append(route)
    for a in found['abilities']:
        slots = {}
        for part, roles in (('upper', UPPER), ('lower', LOWER)):
            slots[part] = {}
            for role, keys in roles.items():
                for path in (a[part][k] for k in keys if k in a[part]):
                    chosen = next(iter(pose(clips, path, role)), None); record = clips.add(chosen[0], 'body', a['class']) if chosen else None
                    if record and not record['additive']: slots[part][role] = {'clip': record['name'], 'rate_scale': record['rate_scale'] * chosen[1], 'loop': True}; break
        if slots['upper']: bases.append({'agent': code, 'equipment_class': a['class'], 'upper_slots': slots['upper'], 'lower_slots': slots['lower'], 'loop': True, 'source_property': 'CharacterAnimsUpperBody3P / CharacterAnimsLowerBody3P', 'source_cdo': a['package'], 'evidence': 'Class animation slots; walk and run are the samples straight ahead of its movement blend (best guess)'})
        if not a['mesh']: continue
        facts = source.facts(a['mesh']); socket = a['attach'] or DEFAULT_ATTACH; on = on_model(exported, source.facts(BODY) or {}, code, '3P', socket, 'Class attach point' if a['attach'] else 'Class attach point not stated (best guess)')
        if not facts or not source.file(a['mesh'], '.glb') or not on: left.append({'class': a['class'], 'reason': 'its third-person model has no known place on the body: ' + socket if facts else 'its third-person model was not exported'}); continue
        own = a['component']; relative = lambda r: {'rotation_ue_quat': rotator(r.get('rotation')), 'translation_ue_cm': vector(r.get('location'), (0, 0, 0)), 'scale': vector(r.get('scale'), (1, 1, 1))}

        def part(mesh, overrides): stored = files.add(source.file(mesh, '.glb'), FOLDER); return {'rig': {'file': stored.split('/', 1)[1], 'sha256': files.rows[stored]}, 'materials': materials(source, files, mesh, overrides, FOLDER)}
        rig = {'agent': code, 'equipment_class': a['class'], **part(a['mesh'], replaced(own)), 'source_3p': a['package'] + ':WeaponMesh3P', 'source_package': a['mesh'], 'attach_socket': {'socket': socket, **{k: on[k] for k in ('bone', 'rotation_ue_quat', 'translation_ue_cm', 'scale', 'evidence')}},
               'component_relative': relative({'rotation': own.get('RelativeRotation'), 'location': own.get('RelativeLocation'), 'scale': own.get('RelativeScale3D')}), 'hidden_in_class': bool(own.get('bHiddenInGame', False) or own.get('bVisible') is False), 'attachments': [], 'evidence': 'Class component and its attach point'}
        for child in a['attachments']:
            at = attach_point(facts, child['socket'] or facts['Bones'][0]['Name'], 'Attach socket on the held model')
            if not at or not source.file(child['mesh'], '.glb'): left.append({'class': a['class'], 'reason': f"part of its third-person model left out: {child['variable']}"}); continue
            rig['attachments'].append({'component': child['variable'], 'parent_component': 'WeaponMesh3P', 'socket': at['name'], 'socket_bone': at['bone'], **part(child['mesh'], child['overrides']), 'source_package': child['mesh'], 'source_3p': f"{a['package']}:{child['variable']}", **{k: at[k] for k in ('rotation_ue_quat', 'translation_ue_cm', 'scale')}, 'component_relative': relative(child)})
        idle = clips.add(a['idle'], 'gun3p', a['class']) if a['idle'] else None
        if idle and not idle['additive']: rig['third_person_slots'] = {'gun_idle': idle['name'], 'gun_idle_loops': True, 'evidence': 'best guess from the clip\'s name'}
        rigs.append(rig)
    left += [{'class': leaf(p), 'reason': 'clip: ' + why} for p, why in sorted(clips.missing.items())]
    if not (body or held_model or bases or rigs): return {'routes': 0, 'held': 0, 'models': 0}, left

    def skeleton(path):
        path = exported.name(path)
        if path not in skeletons:
            data = json.dumps({'SourcePackage': path, 'Bones': [{k: b[k] for k in ('Name', 'ParentIndex', 'RotationUEQuat', 'TranslationUECm', 'Scale3D')} for b in exported.facts(path)['Bones']]}, separators=(',', ':')).encode('utf-8')
            stored = files.write(f'{FOLDER}/{hashlib.sha256(data).hexdigest()}.json', data); skeletons[path] = {'file': stored.split('/', 1)[1], 'sha256': files.rows[stored]}
        return skeletons[path]
    used = {s['clip'] for r in body + held_model for s in r['segments']} | {v['clip'] for b in bases for part in ('upper_slots', 'lower_slots') for v in b[part].values()} | {r['third_person_slots']['gun_idle'] for r in rigs if 'third_person_slots' in r}
    data, records = compact(clips, used); binary = files.write(f'{FOLDER}/ability-3p.bin', data)
    document = {'schema': SCHEMA, 'agent': code, 'animation_binary': {'file': 'ability-3p.bin', 'sha256': files.rows[binary]}, 'clips': [{**c, 'source_skeleton': skeleton(c['skeleton'])} for c in records], 'third_person': body, 'third_person_equippable': held_model, 'third_person_bases': bases, 'third_person_rigs': rigs, 'limits': LIMITS}
    files.write(f'{FOLDER}/supplement.json', json.dumps(document, separators=(',', ':'), ensure_ascii=False).encode('utf-8'))
    return {'routes': len(body) + len(held_model), 'held': len(bases), 'models': len(rigs)}, left
