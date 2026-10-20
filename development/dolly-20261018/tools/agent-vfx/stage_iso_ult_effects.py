"""Stage the recorded per-participant effect timeline of Iso's ultimate (Kill Contract) from a corrected parser export (read-only inputs;
writes one new JSON file).

Input: the CliReader `export` events.ndjson of the owned replay produced by the corrected parser (effect-guid-pass-20261015, MarkDecoded
fix), which emits EffectContainerPath / EffectContainerPackagePath for every MulticastPlay*Effect RPC whose container GUID resolves in the
replay's package map. The window is 511000-535000 ms; the participants are the characters named by the recorded realm intervals in
source-abilities/ability-data.json (Iso 1204, victim 1646).

Output records: every Play/Stop/OneShot effect RPC on those characters (EffectManager), plus the replay-controller's
ReplayPlayContinuousEffectAtLocation RPCs whose FXC.EffectContext is a participant (the return markers). Stops are matched to plays by
EffectId. path_basis says how each container path is known:
  'recorded'  - EffectContainerPackagePath emitted by the corrected parser for this RPC;
  'inferred'  - the at-location RPC's EffectContainer handle is not decoded (handle 0 absent); the class is inferred from the native
                arena blueprint (AuthTryCreateReturnPoint / TeleportMarker FXC) and the marker's role, and is labelled as such.
Optional third input: the kill list of the Iso pass's parser probe (iso-ult-pass-20261019/parser-r2, `CliReader probe-death`), which
resolves MulticastNotifyDamage_Point's DeathMontageEffectOverride (a packed container GUID the legacy export leaves raw) through the
replay's GUID cache. A participant's override inside the window becomes a 'death_override' record (path_basis 'recorded'): the
loser-kill container Iso's arena plays on the captured player's death.
It does not decode payloads beyond what the parser emits, does not interpret animation, and invents no stop time.
Usage: stage_iso_ult_effects.py <events.ndjson> <new-output.json> [death-overrides.json]"""
import hashlib, json, sys
from pathlib import Path

P = Path(__file__).resolve().parent
EVENTS = Path(sys.argv[1]); OUT = Path(sys.argv[2]); DEATHS = Path(sys.argv[3]) if len(sys.argv) > 3 else None
if OUT.exists(): raise SystemExit('output exists')
ABILITY = P.parent / 'studio-polish-pass-20261019' / 'source-abilities' / 'ability-data.json'
REPLAY_SHA = 'a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c'
WINDOW = (511000, 535000)
MARKER = '/Game/Characters/Sequoia/S0/Ability_X/FXC_Sequoia_X_TeleportMarker'

def sha(path):
    h = hashlib.sha256()
    with path.open('rb') as f:
        for block in iter(lambda: f.read(1 << 22), b''): h.update(block)
    return h.hexdigest()

ability = json.loads(ABILITY.read_text(encoding='utf-8'))
if ability['source_replay_sha256'] != REPLAY_SHA: raise SystemExit('ability data is not from the owned replay')
realms = ability['realm_intervals']
player_of = {r['character_guid']: r['player_index'] for r in realms}
plays = []; stops = {}
def named(values, key):
    for v in values or []:
        if (v.get('Name') or {}).get('TagName') == key: return v.get('Value', v.get('Float', v.get('Object')))
    return None
with EVENTS.open(encoding='utf-8') as f:
    for line in f:
        if '"rpc_received"' not in line or 'Effect' not in line: continue
        e = json.loads(line); t = e['time_ms']
        if not WINDOW[0] <= t <= WINDOW[1]: continue
        fn = e.get('function_name') or ''; p = e.get('payload') or {}; actor = e.get('actor_net_guid')
        if fn == 'ReplayPlayContinuousEffectAtLocation':
            ctx = named(p.get('ObjectValues'), 'FXC.EffectContext')
            # firing-state at-location effects (tracers/impacts) carry FiringState values; the return markers carry only the context
            if ctx not in player_of or p.get('FloatValues') or len(p.get('ObjectValues') or []) != 1: continue
            loc = p.get('Location') or {}; rot = p.get('Rotation') or {}
            plays.append({'t_ms': t, 'character_guid': ctx, 'player': player_of[ctx], 'kind': 'at_location', 'effect_id': p.get('EffectId'), 'container_guid': None,
                          'container_path': MARKER, 'path_basis': 'inferred: EffectContainer handle not decoded in the at-location RPC; TeleportMarker by role (return point created on teleport, the victim pickup returns there)',
                          'ctx': ctx, 'transient': p.get('IsTransient'), 'start_movement_time': p.get('StartMovementTime'),
                          'location_ue': [loc.get('x'), loc.get('y'), loc.get('z')], 'rotation_ue': {'pitch': rot.get('pitch'), 'yaw': rot.get('yaw'), 'roll': rot.get('roll')}})
            continue
        if actor not in player_of or not fn.startswith('Multicast') or 'Effect' not in fn: continue
        if fn == 'MulticastStopContinuousEffect':
            stops.setdefault((actor, p.get('EffectId')), {'t_ms': t, 'stop_effect_type': p.get('StopEffectType'), 'stop_movement_time': p.get('StopMovementTime')}); continue
        if fn not in ('MulticastPlayContinuousEffect', 'MulticastPlayOneShotEffect'): continue
        path = p.get('EffectContainerPackagePath')
        plays.append({'t_ms': t, 'character_guid': actor, 'player': player_of[actor], 'kind': 'play' if fn.endswith('ContinuousEffect') else 'oneshot', 'effect_id': p.get('EffectId'),
                      'container_guid': p.get('EffectContainer'), 'container_path': path, 'container_class': p.get('EffectContainerPath'),
                      'path_basis': 'recorded' if path else 'unresolved', 'ctx': named(p.get('FunctionObjectValues'), 'FXC.EffectContext'),
                      'timed_state_duration': named(p.get('FunctionFloatValues'), 'FXC.TimedStateDuration'), 'buff_duration': named(p.get('FunctionFloatValues'), 'FXC.Buff.Duration'),
                      'start_movement_time': p.get('StartMovementTime')})
if DEATHS is not None:
    for d in json.loads(DEATHS.read_text(encoding='utf-8')):
        t = d['TimeMs']; c = d['Character']
        if not WINDOW[0] <= t <= WINDOW[1] or c not in player_of or not d.get('DeathMontageEffectOverridePackagePath'): continue
        plays.append({'t_ms': t, 'character_guid': c, 'player': player_of[c], 'kind': 'death_override', 'effect_id': None, 'container_guid': d['DeathMontageEffectOverrideGuid'],
                      'container_path': d['DeathMontageEffectOverridePackagePath'], 'container_class': d.get('DeathMontageEffectOverridePath'), 'path_basis': 'recorded',
                      'ctx': d.get('DeathMontageEffectOverrideContextGuid'), 'killer_guid': d.get('EventInstigatorPawn'), 'death_anim_montage': d.get('DeathAnimMontagePath'),
                      'source': 'MulticastNotifyDamage_Point.DeathMontageEffectOverride (parser-r2 probe-death, packed GUID resolved through the replay GUID cache)'})
for r in plays:
    s = stops.get((r['character_guid'], r['effect_id'])) if r['kind'] == 'play' else None
    r['stop_ms'] = s['t_ms'] if s else None; r['stop_basis'] = 'recorded MulticastStopContinuousEffect' if s else ('one-shot' if r['kind'] == 'oneshot' else 'death override (the kill RPC carries no stop)' if r['kind'] == 'death_override' else 'no stop recorded in the window')
out = {'schema': 'mvm-iso-ult-effects-1', 'source_replay_sha256': REPLAY_SHA, 'source_events_sha256': sha(EVENTS), 'source_events_bytes': EVENTS.stat().st_size,
       'source_parser': 'effect-guid-pass-20261015 CliReader export (MarkDecoded fix: EffectContainerPath/EffectContainerPackagePath)', 'source_ability_data_sha256': sha(ABILITY),
       'window_ms': list(WINDOW), 'source_death_overrides_sha256': sha(DEATHS) if DEATHS is not None else None, 'participants': [{'character_guid': c, 'player': i} for c, i in sorted(player_of.items())],
       'recorded_effects': sorted(plays, key=lambda r: (r['t_ms'], r['character_guid'], r['effect_id'] or 0)),
       'limits': ['Container paths are recorded where path_basis is recorded; the at-location return markers are inferred.',
                  'A one-shot RPC carries no stop: the container runs its own native lifespan/timelines.',
                  'A death_override record is the container the kill RPC names for the victim death montage; it has no RPC of its own and no stop.',
                  'Transient at-location effects record no stop in this replay; their end is inferred by the consumer and labelled.']}
OUT.write_text(json.dumps(out, indent=1), encoding='utf-8')
print(json.dumps({'records': len(plays), 'recorded_paths': sum(r['path_basis'] == 'recorded' for r in plays), 'inferred': sum(r['path_basis'].startswith('inferred') for r in plays)}))
