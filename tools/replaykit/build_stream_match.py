"""Build generic Studio match data from schema 8 or 9 NDJSON (plain or gzip).

Read-only inputs; no native application/GPU required. Streams are never expanded.
Roster identity, movement, damage, shots and inventory come from decoded fields.
Team membership, replay owner, round winner, bones, cosmetics and first-person
weapon animation are never inferred. Missing channels remain explicitly absent.
"""
# Embedded Python does not add a script directory to its isolated search path.
import sys as _sys
from pathlib import Path as _Path
_sys.path.insert(0, str(_Path(__file__).resolve().parent))

import argparse, array, base64, bisect, collections, ctypes, gzip, hashlib
import json, math, os, pathlib, struct, sys, time

MAX_LINE = 16 << 20
MEMORY_LIMIT = 350 << 20
GAP_MS = 250
TELEPORT_CM = 1000
ULT_BURST_MS = 3000

def need(condition, message):
    if not condition: raise ValueError(message)

def sha(path):
    h=hashlib.sha256()
    with open(path,'rb') as f:
        for block in iter(lambda:f.read(1<<20),b''): h.update(block)
    return h.hexdigest()

def load(path): return json.loads(pathlib.Path(path).read_text(encoding='utf-8-sig'))
def write(path,value):
    with open(path,'w',encoding='ascii',newline='\n') as f:
        json.dump(value,f,ensure_ascii=True,separators=(',',':'),allow_nan=False);f.write('\n')

def working_set():
    if os.name!='nt': return 0
    class C(ctypes.Structure):
        _fields_=[('cb',ctypes.c_ulong),('faults',ctypes.c_ulong)]+[(k,ctypes.c_size_t) for k in ('peak','working','pp','p','np','n','page','peakpage')]
    c=C();c.cb=ctypes.sizeof(c);get=ctypes.windll.kernel32.GetCurrentProcess;get.restype=ctypes.c_void_p
    return c.working if ctypes.windll.psapi.GetProcessMemoryInfo(ctypes.c_void_p(get()),ctypes.byref(c),c.cb) else 0

class Budget:
    def __init__(self): self.peak=0
    def check(self):
        self.peak=max(self.peak,working_set());need(self.peak<=MEMORY_LIMIT,'working set exceeds 350 MiB')

def stream(path,stats,budget):
    h=hashlib.sha256();stats.update(lines=0,bytes=0,path=str(path),compressed=path.suffix=='.gz')
    with (gzip.open if path.suffix=='.gz' else open)(path,'rb') as f:
        while True:
            line=f.readline(MAX_LINE+1)
            if not line: break
            need(len(line)<=MAX_LINE,'NDJSON line exceeds 16 MiB');h.update(line);stats['lines']+=1;stats['bytes']+=len(line)
            if stats['lines']%4096==0: budget.check()
            yield json.loads(line)
    stats.update(uncompressed_sha256=h.hexdigest(),sha256=sha(path),file_bytes=path.stat().st_size,completed=True)

def source_stream(export,name):
    for p in (export/(name+'.gz'),export/name):
        if p.is_file(): return p
    raise FileNotFoundError(name)

class ReplayRefused(ValueError):
    """The replay is readable but holds no match this app can open. The text is one sentence for the user."""

MAX_PLAYERS=10

def check_player_count(count):
    if count<1:raise ReplayRefused('This replay has no player with recorded movement, so there is no match to open.')
    if count>MAX_PLAYERS:raise ReplayRefused('This replay has %d players, and Valorant Director opens matches with up to %d.'%(count,MAX_PLAYERS))

def pc_class(path):
    return isinstance(path,str) and path.startswith('/Game/Characters/') and path.rsplit('/',1)[-1].split('.')[0].endswith('_PC') and 'PostDeath' not in path

class Bits:
    def __init__(self,raw): self.data=base64.b64decode(raw['Data']);self.n=raw['BitCount'];self.i=0
    def bit(self):
        need(self.i<self.n,'quantized field truncated');v=(self.data[self.i>>3]>>(self.i&7))&1;self.i+=1;return v
    def bits(self,n):
        v=0
        for j in range(n): v|=self.bit()<<j
        return v
    def serint(self,mx):
        v=0;m=1
        while v+m<mx and m:
            if self.bit():v|=m
            m<<=1
        return v

def qvec(raw,scale):
    b=Bits(raw);h=b.serint(128);n=h&63;extra=h>>6
    if n:
        sb=1<<(n-1);v=[(b.bits(n)^sb)-sb for _ in range(3)]
        if extra:v=[x/scale for x in v]
    elif extra:v=[struct.unpack('<d',b.bits(64).to_bytes(8,'little'))[0] for _ in range(3)]
    else:v=[struct.unpack('<f',b.bits(32).to_bytes(4,'little'))[0] for _ in range(3)]
    need(b.i==b.n,'quantized vector bit count');return v

def nvec(raw):
    b=Bits(raw);v=[(b.serint(65536)-32768)/32767 for _ in range(3)];need(b.i==b.n,'normal bit count');return v

def source_xyz(raw):
    values=[raw[k] for k in 'xyz']
    need(all(type(value) in (int,float) and math.isfinite(value) for value in values),'invalid decoded source vector')
    return values

def intervals_intersect(a,b):
    out=[];i=j=0
    while i<len(a) and j<len(b):
        x=max(a[i][0],b[j][0]);y=min(a[i][1],b[j][1])
        if x<=y:out.append([x,y])
        if a[i][1]<b[j][1]:i+=1
        else:j+=1
    return out

def select_phase_controller(phases_by_actor,env,duration):
    """Choose source evidence, never a previous match's controller GUID.

    Envelope events precede their decoded RPC by up to the same 50 ms window
    accepted for death correlation below. A candidate must account for every
    indexed envelope round and ordered phase 3/4/5 in completed rounds. Only
    the last round can be a recorded prefix ending at the source replay EOF.
    """
    vr=[e for e in env if e['group']=='roundStarted']
    if not vr:raise ReplayRefused('This replay has no rounds, and Valorant Director cannot open modes without rounds, such as deathmatch.')
    need([e['words'] for e in vr]==[[i] for i in range(len(vr))],
         'unsupported replay layout: envelope rounds must be consecutive from zero')
    candidates=[]
    for actor,source_phases in phases_by_actor.items():
        phases=sorted(source_phases)
        starts=[t for t,p in phases if p==3]
        if len(starts)!=len(vr) or any(not 0<=t-e['time_ms']<=50 for t,e in zip(starts,vr)):
            continue
        complete=True
        for i,start in enumerate(starts):
            end=starts[i+1]-1 if i+1<len(starts) else duration
            round_phases=[(t,p) for t,p in phases if start<=t<=end and p in (3,4,5)]
            observed=[p for t,p in round_phases]
            if observed!=[3,4,5] and not (i==len(starts)-1 and observed in ([3],[3,4])):
                complete=False;break
        if complete:candidates.append((actor,phases))
    need(candidates,'unsupported replay layout: no complete phase controller agrees with envelope rounds')
    need(len(candidates)==1,'unsupported replay layout: ambiguous phase controller agrees with envelope rounds')
    return candidates[0]

def join_primary_players(spawned,pc,poss,state_spawns):
    """Join explicit forward or corroborated reverse source relationships.

    A primary PC may omit its own export group. PlayerState.SpawnedCharacter
    still identifies it when that same state's initial PossessedCharacter agrees.
    Possession alone also names temporary ability pawns and cannot establish this
    join. Every observed reverse claim is checked even when a forward join exists.
    """
    primary={g for g,s in spawned.items() if pc_class(s['cls'])}
    reverse=collections.defaultdict(set);groups=collections.defaultdict(list)
    for state,values in state_spawns.items():
        claimed=set(values)&primary
        if not claimed:continue
        need(claimed==values,'unsupported replay layout: primary PlayerState SpawnedCharacter includes an unknown pawn')
        ordered=sorted(claimed,key=lambda g:spawned[g]['t'])
        need(poss[state] and poss[state][0][1]==ordered[0],'unsupported replay layout: spawned/initial possession disagree')
        for g in ordered:
            reverse[g].add(state)
    for g in sorted(primary):
        d=pc.get(g)
        forward=d.get('ps') if d else None
        need(not d or len(d.get('ps_observations',set()))<=1,'unsupported replay layout: primary pawn changes PlayerState')
        claims=reverse[g]
        need(len(claims)<=1,'unsupported replay layout: multiple PlayerStates claim a primary pawn')
        if forward and claims:
            need(forward in claims,'unsupported replay layout: forward/reverse PlayerState disagreement')
        if forward and state_spawns.get(forward):
            need(g in state_spawns[forward],'unsupported replay layout: forward/reverse spawned character disagreement')
        state=forward or (next(iter(claims)) if claims else None)
        if state is None:continue
        if d is None:d=pc.setdefault(g,{'path':spawned[g]['cls'],'ps':None,'ctrl':None})
        d['ps']=state
        d['join_basis']='recorded primary-pawn PlayerState plus initial PlayerState possession' if forward else 'recorded PlayerState.SpawnedCharacter plus initial PossessedCharacter; primary PC export absent or lacks PlayerState'
        groups[state].append(g)
    # With any player count allowed, a player without a join must stop the build, never go missing from the match.
    need(not any(state not in groups and any(g in primary for t,g in rows) for state,rows in poss.items()),
         'unsupported replay layout: a player state possesses a primary pawn without a source join')
    check_player_count(len(groups))
    for state,pawns in groups.items():
        pawns.sort(key=lambda g:spawned[g]['t'])
        if len({spawned[g]['cls'] for g in pawns})>1:
            raise ReplayRefused('A player changes agent during this match, and Valorant Director cannot open such a match yet.')
        need(poss[state] and poss[state][0][1]==pawns[0],'player state initial possession mismatch')
        if len(pawns)>1:
            need(set(pawns)==state_spawns[state] and len({spawned[g]['cls'] for g in pawns})==1,
                 'unsupported replay layout: primary replacements need explicit same-agent SpawnedCharacter relationships')
    return groups

def terminal_lifecycles(groups,spawned,opens,closed,state_spawn_rows,state_poss_rows,kill_rpc,duration):
    result={};generations={}
    for state,pawns in groups.items():
        next_start={g:spawned[nxt]['t'] for g,nxt in zip(pawns,pawns[1:])}
        for g in pawns:
            boundary=next_start.get(g,duration+1)
            if g in next_start:
                need(bool(closed[g]) and closed[g][0]['time_ms']<boundary,
                     'unsupported replay layout: overlapping primary pawn generations')
            if closed[g]:
                result[g]=terminal_lifecycle(g,spawned,opens,closed,state_spawn_rows[state],state_poss_rows[state],kill_rpc,boundary)
            if len(pawns)==1:continue
            start=spawned[g]['t'];end=result[g]['available_until_ms'] if g in result else duration
            need(len(opens[g])==1 and start<=end,'unsupported replay layout: primary generation needs one opening and positive availability')
            spawned_rows=[r for r in state_spawn_rows[state] if start<=r['time_ms']<=end and r['value']]
            possessed_rows=[r for r in state_poss_rows[state] if start<=r['time_ms']<=end and r['value']]
            need(spawned_rows and all(r['value']==g for r in spawned_rows) and possessed_rows and possessed_rows[0]['value']==g,
                 'unsupported replay layout: primary generation lacks direct spawned/initial possession evidence')
            generations[g]={'character_guid':g,'start_ms':start,'end_ms':end,'spawn':opens[g][0],
                'spawned_character':spawned_rows[0],'possessed_character':possessed_rows[0],'actor_lifecycle':result.get(g)}
    return result,generations

def terminal_lifecycle(g,spawned,opens,closed,spawn_rows,poss_rows,kill_rpc,boundary):
    need(len(opens[g])==1 and len(closed[g])==1,'unsupported replay layout: primary actor reopen/close generations')
    close=closed[g][0];t=close['time_ms']
    need(close['reason']=='destroyed' and t>=spawned[g]['t'],'unsupported replay layout: primary close is not terminal Destroyed')
    clears=[]
    for rows in (spawn_rows,poss_rows):
        after=[r for r in rows if t<=r['time_ms']<boundary]
        need(after and all(r['value']==0 for r in after),'unsupported replay layout: terminal Destroyed lacks direct state clear or later reassigns')
        clears.append(after[0])
    need(not any(kt>=t and g in (p.get('KillerCharacter'),p.get('KilledCharacter')) for kt,actor,p in kill_rpc),
         'unsupported replay layout: primary kill event after terminal Destroyed')
    return {'destroyed_ms':t,'available_until_ms':t-1,'close':close,'spawned_clear':clears[0],'possessed_clear':clears[1],
        'basis':'One source Destroyed close, no reopen, direct PlayerState SpawnedCharacter and PossessedCharacter clear zero. Object availability ends; no death, kill, disconnect cause or winner inferred.'}

def correlate_death_evidence(env_deaths,kill_rpc,damage,idx,ps):
    """Require source identities and unique native observations, never nearest time.

    A missing killer-PC RPC can be bridged only by the plaintext death pair and
    one explicit victim Point fatal row whose native damager AND kill-credit
    PlayerState are the directly joined killer. Every input death/RPC is retained.
    """
    relations=[];used_rpc=set();used_damage=set()
    for index,envelope in enumerate(env_deaths):
        words=envelope.get('words',[])
        need(len(words)==2,'unsupported replay layout: death envelope pawn pair missing')
        k,v=words;et=envelope['time_ms']
        need(k in idx and v in idx,'unsupported replay layout: death envelope references unknown primary pawn')
        candidates=[(i,t,g,p) for i,(t,g,p) in enumerate(kill_rpc) if g==k and p.get('KillerCharacter')==k and p.get('KilledCharacter')==v and 0<=t-et<=50]
        need(len(candidates)<=1,'unsupported replay layout: ambiguous native kill RPC for envelope death')
        rpc=None
        if candidates:
            ri,t,g,rpc=candidates[0]
            need(ri not in used_rpc,'unsupported replay layout: native kill RPC reused by death envelopes')
            used_rpc.add(ri)
            fatal=[(i,row) for i,row in enumerate(damage) if row[1]==v and row[2].get('DamageKilledTarget') is True and row[2].get('KillCreditPlayerState')==ps[k] and abs(row[0]-t)<=50]
            point=[r for r in fatal if r[1][3]=='point']
            fatal=point or [r for r in fatal if r[1][3]=='base']
            basis='rpc_envelope_fatal_damage'
        else:
            fatal=[(i,row) for i,row in enumerate(damage) if row[1]==v and row[3]=='point' and row[2].get('DamageKilledTarget') is True and
                   row[2].get('KillCreditPlayerState')==ps[k] and row[2].get('DamagerPlayerState')==ps[k] and
                   isinstance(row[2].get('RegionalDamage'),str) and row[2]['RegionalDamage'] and 0<=row[0]-et<=50]
            basis='envelope_fatal_damage'
        need(len(fatal)==1,'unsupported replay layout: death requires one unique identity-matching native fatal observation')
        di,row=fatal[0];dt,vg,d,kind=row
        need(di not in used_damage,'unsupported replay layout: native fatal observation reused by death envelopes')
        used_damage.add(di)
        if rpc is None:t=dt
        evidence={'basis':basis,'envelope':{'index':index,'time_ms':et,'killer_guid':k,'victim_guid':v,'source_chunk_offset':envelope.get('source_chunk_offset')},
            'rpc':None if rpc is None else {'time_ms':t,'actor_guid':k,'event_line':rpc.get('_source_event_line'),'packet_id':rpc.get('_source_packet_id')},
            'fatal_damage':{'time_ms':dt,'victim_guid':v,'event_line':d.get('_source_event_line'),'packet_id':d.get('_source_packet_id'),'kind':kind,
                'kill_credit_player_state':d.get('KillCreditPlayerState'),'damager_player_state':d.get('DamagerPlayerState'),
                'regional_damage':d.get('RegionalDamage'),'bone':d.get('DamagedBone')}}
        relations.append({'time_ms':t,'killer_guid':k,'victim_guid':v,'rpc_payload':rpc,'fatal_damage':row,'envelope':envelope,'evidence':evidence})
    need(len(used_rpc)==len(kill_rpc),'unsupported replay layout: native kill RPC lacks an identity-matching death envelope')
    return sorted(relations,key=lambda r:(r['time_ms'],r['evidence']['envelope']['index']))


def life_restored(payload):
    """True when a recorded life change says the pawn is alive on the server with life above zero."""
    return payload.get('AliveOnServer') is True and any(
        change.get('AliveAfterChange') is True and (change.get('LifeResult') or 0)>0 for change in payload.get('LifeChanges') or [] if isinstance(change,dict))


def payload_guids(value):
    """Reduce schema 9 object references to the GUIDs used by match reducers."""
    if isinstance(value, dict):
        if value.keys() == {'net_guid', 'path'} and type(value['net_guid']) is int:
            return value['net_guid']
        return {key: payload_guids(item) for key, item in value.items()}
    if isinstance(value, list):
        return [payload_guids(item) for item in value]
    return value

def main():
    ap=argparse.ArgumentParser();ap.add_argument('--export',required=True);ap.add_argument('--vrf',required=True);ap.add_argument('--envelope-events',required=True);ap.add_argument('--out',required=True)
    a=ap.parse_args();start=time.monotonic();out=pathlib.Path(a.out).resolve();need(not out.exists(),'output directory must be new');out.mkdir(parents=True)
    export=pathlib.Path(a.export).resolve();man=load(export/'manifest.json');duration=man['duration_ms'];replay_sha=man['source_sha256'];budget=Budget()
    need(man['schema_version'] in (8, 9) and man['parse_status']=='completed' and man.get('total_diagnostic_count')==0,'requires completed schema 8 or 9 export without diagnostics')
    need(sha(a.vrf)==replay_sha,'replay identity mismatch');inputs={};env=[]
    for r in stream(pathlib.Path(a.envelope_events),inputs.setdefault('envelope_events',{}),budget):
        env.append({'time_ms':r['time_ms'],'group':r['group'],'words':r.get('observed_uint32_words',[]),'source_chunk_offset':r.get('source_chunk_offset')})
    spawned={};opens=collections.defaultdict(list);closed=collections.defaultdict(list);pc={};crouch=collections.defaultdict(list);poss=collections.defaultdict(list);state_spawns=collections.defaultdict(set);state_spawn_rows=collections.defaultdict(list);state_poss_rows=collections.defaultdict(list);inv=collections.defaultdict(list)
    instig={};phases_by_actor=collections.defaultdict(list);kill_rpc=[];damage=[];bomb=[];shots=[];shot_context={};team_fields=[]
    rpcs={'ClientGamePhaseBegin','MulticastNotifyKilledEnemy','MulticastNotifyDamage_Point','MulticastNotifyDamage_Base','BombPlantedRPC','BombDefusedRPC','ReplayPlayContinuousEffectAtLocation','MulticastSectionLifeChange'}
    alive_again=collections.defaultdict(list)
    for r in stream(source_stream(export,'events.ndjson'),inputs.setdefault('events',{}),budget):
        kind=r['type'];t=r['time_ms'];g=r.get('actor_net_guid');p=r.get('payload') or {}
        if man['schema_version']==9: p=payload_guids(p)
        if kind=='actor_spawned':
            opens[g].append({'time_ms':t,'channel':r.get('channel'),'event_line':inputs['events']['lines']});spawned[g]={'t':t,'cls':r.get('replication_class_path'),'arch':r.get('archetype_path'),'loc':r.get('location')}
        elif kind=='actor_closed':closed[g].append({'time_ms':t,'reason':r.get('reason'),'channel':r.get('channel'),'event_line':inputs['events']['lines']})
        elif kind=='export_group_received':
            path=r.get('export_group_path') or ''
            if pc_class(path) and g==r.get('object_net_guid'):
                d=pc.setdefault(g,{'path':path,'ps':None,'ctrl':None,'ps_observations':set()})
                if p.get('PlayerState'):d['ps']=p['PlayerState'];d['ps_observations'].add(p['PlayerState'])
                if p.get('Controller'):d['ctrl']=p['Controller']
                if 'CrouchHeld' in p:crouch[g].append((t,bool(p['CrouchHeld'])))
            if g==r.get('object_net_guid') and ('PlayerState' in path or 'CharacterState' in path):
                if 'PossessedCharacter' in p:
                    poss[g].append((t,p['PossessedCharacter']));state_poss_rows[g].append({'time_ms':t,'value':p['PossessedCharacter'],'event_line':inputs['events']['lines']})
                if 'SpawnedCharacter' in p:
                    state_spawn_rows[g].append({'time_ms':t,'value':p['SpawnedCharacter'],'event_line':inputs['events']['lines']})
                    if p['SpawnedCharacter']:state_spawns[g].add(p['SpawnedCharacter'])
            if path=='/Script/ShooterGame.AresInventory':
                field='CurrentEquippable' if 'CurrentEquippable' in p else 'NewCurrentEquippable' if 'NewCurrentEquippable' in p else None
                if field is not None:inv[p.get('Character') or g].append((t,p[field],field))
            if p.get('Instigator') and r.get('is_actor'):instig.setdefault(g,p['Instigator'])
            hit={k:v for k,v in p.items() if 'team' in k.lower() or 'winner' in k.lower()}
            if hit:team_fields.append({'time_ms':t,'actor_net_guid':g,'object_net_guid':r.get('object_net_guid'),'path':path,'fields':hit})
        elif kind=='rpc_received' and r.get('function_name') in rpcs:
            fn=r['function_name']
            p['_source_event_line']=inputs['events']['lines'];p['_source_packet_id']=r.get('packet_id')
            if fn=='ClientGamePhaseBegin' and g is not None:phases_by_actor[g].append((t,p.get('NewPhase')))
            elif fn=='MulticastNotifyKilledEnemy':kill_rpc.append((t,g,p))
            elif fn in ('MulticastNotifyDamage_Point','MulticastNotifyDamage_Base'):damage.append((t,g,p,'point' if fn.endswith('_Point') else 'base'))
            elif fn in ('BombPlantedRPC','BombDefusedRPC'):bomb.append((t,fn,p))
            elif fn=='MulticastSectionLifeChange':
                if life_restored(p):alive_again[g].append(t)
            elif fn=='ReplayPlayContinuousEffectAtLocation':
                ctx=[o.get('Object') for o in p.get('ObjectValues') or [] if (o.get('Name') or {}).get('TagName')=='FXC.EffectContext']
                if ctx:shot_context[(r['packet_id'],p.get('EffectId'))]=ctx[0]
        elif kind=='valorant_shot_received':
            shot=r['shot']
            shots.append((t,r['packet_id'],payload_guids(shot) if man['schema_version']==9 else shot))
    need(inputs['events']['lines']==man['counts']['events'],'event count differs from parser manifest')
    phase_controller_actor_guid,phases=select_phase_controller(phases_by_actor,env,duration)
    groups=join_primary_players(spawned,pc,poss,state_spawns)
    lifecycle,generations=terminal_lifecycles(groups,spawned,opens,closed,state_spawn_rows,state_poss_rows,kill_rpc,duration)
    by_slot={pawns[0]:pawns for pawns in groups.values()};chars=sorted(by_slot)
    slot={g:root for root,pawns in by_slot.items() for g in pawns}
    idx={g:i for i,root in enumerate(chars) for g in by_slot[root]};ps={g:pc[g]['ps'] for g in slot}
    def available(g,t):
        return g not in generations or generations[g]['start_ms']<=t<=generations[g]['end_ms']
    rounds=[]
    for t,phase in sorted(phases):
        if phase==3:rounds.append({'number':len(rounds)+1,'start_ms':t,'combat_start_ms':None,'end_phase_ms':None,'winner_inferred':None,'win_reason_inferred':'not decoded'})
        elif phase==4 and rounds and rounds[-1]['combat_start_ms'] is None:rounds[-1]['combat_start_ms']=t
        elif phase==5 and rounds and rounds[-1]['end_phase_ms'] is None:rounds[-1]['end_phase_ms']=t
    vr=[e for e in env if e['group']=='roundStarted'];need(len(vr)==len(rounds) and [e['words'] for e in vr]==[[i] for i in range(len(rounds))],'roundStarted and phase3 sequence mismatch')
    for i,r in enumerate(rounds):
        r['end_ms']=rounds[i+1]['start_ms']-1 if i+1<len(rounds) else duration
        complete=r['combat_start_ms'] is not None and r['end_phase_ms'] is not None
        need(complete or i==len(rounds)-1,'unsupported replay layout: incomplete nonfinal round')
        r['phase_completeness']='complete' if complete else 'right_censored_at_source_eof'
        r['end_basis']='next observed round start minus1' if i+1<len(rounds) else 'source replay duration (right-censored observation bound; no winner or missing phase inferred)'
    starts=[r['start_ms'] for r in rounds]
    def round_of(t):return rounds[bisect.bisect_right(starts,t)-1] if t>=starts[0] else None
    left_out=[]
    tracks={g:{k:array.array(tp) for k,tp in [('t','i'),('tick','I'),('x','i'),('y','i'),('z','i'),('yaw','H'),('pitch','H'),('flags','B')]} for g in chars}
    cuts=collections.Counter();teleports=[];crouch_times={g:[x[0] for x in crouch[g]] for g in slot};last_pawn={}
    nonprimary_count=0
    supplemental_path=out/'nonprimary-movement.ndjson.gz'
    supplemental_raw=supplemental_path.open('wb');supplemental=gzip.GzipFile(filename='',mode='wb',fileobj=supplemental_raw,compresslevel=3,mtime=0)
    try:
        for r in stream(source_stream(export,'movement.ndjson'),inputs.setdefault('movement',{}),budget):
            g=r['shooter_character_net_guid']
            if g not in slot:
                nonprimary_count+=1;supplemental.write((json.dumps(r,separators=(',',':'),allow_nan=False)+'\n').encode('ascii'));continue
            root=slot[g];d=tracks[root];t=r['time_ms'];p=r['position'];q=[round(p[k]*100) for k in 'xyz'];tick=r['timestamp'];need(not d['t'] or t>d['t'][-1],'movement time not strictly increasing')
            need(g not in lifecycle or t<=lifecycle[g]['destroyed_ms'],'unsupported replay layout: movement after terminal Destroyed')
            need(g not in generations or t>=generations[g]['start_ms'],'unsupported replay layout: movement before primary generation opening')
            need(all(math.isfinite(p[k]) and abs(q[j]-p[k]*100)<1e-5 for j,k in enumerate('xyz')),'position not exact 1/100cm');need(r['yaw']==r['raw_yaw']*360/65536 and r['pitch']==r['raw_pitch']*360/65536,'raw angle parity')
            reasons=[]
            if g in lifecycle and t==lifecycle[g]['destroyed_ms']:reasons.append('actor_closed')
            if not d['t']:reasons.append('first')
            elif g!=last_pawn[root]:reasons.append('actor_replacement')
            else:
                if t-d['t'][-1]>GAP_MS:reasons.append('gap')
                if tick<=d['tick'][-1]:reasons.append('tick_not_advancing')
                if bisect.bisect_right(starts,d['t'][-1])!=bisect.bisect_right(starts,t):reasons.append('round')
                if math.dist(q,[d[k][-1] for k in 'xyz'])>TELEPORT_CM*100:reasons.append('teleport');teleports.append([g,t])
            ci=bisect.bisect_right(crouch_times[g],t)-1;flag=(1 if ci>=0 and crouch[g][ci][1] else 0)|(2 if reasons else 0);cuts.update(reasons)
            for k,val in [('t',t),('tick',tick),('x',q[0]),('y',q[1]),('z',q[2]),('yaw',r['raw_yaw']),('pitch',r['raw_pitch']),('flags',flag)]:d[k].append(val)
            last_pawn[root]=g
    finally:
        supplemental.close();supplemental_raw.close()
    need(inputs['movement']['lines']==man['counts']['movement'],'movement count differs from parser manifest');budget.check()
    idle=[g for g in chars if len(tracks[g]['t'])<2]
    if idle:
        # Joined but never moved (left before the first round, or never loaded in): leave out only a player nothing else refers to.
        seen={w for e in env if e['group'] in ('characterDeath','characterUltimateUsed') for w in e['words']}
        seen|={p.get(k) for t,g,p in kill_rpc for k in ('KillerCharacter','KilledCharacter')}|{p.get(k) for t,fn,p in bomb for k in ('BombPlanter','DefusingCharacter')}
        seen|={instig.get(w) for w in tuple(seen)}
        firing={s.get('firing_player_state') for t,pk,s in shots}
        for g in idle:
            need(not seen.intersection(by_slot[g]) and ps[g] not in firing,'player has recorded actions but no movement')
            left_out.append({'character_guid':g,'player_state_guid':ps[g],'agent_codename':spawned[g]['cls'].split('/')[3],'reason':'no recorded movement'})
            groups.pop(ps[g]);del tracks[g]
            for pawn in by_slot.pop(g):del slot[pawn];del ps[pawn];lifecycle.pop(pawn,None);generations.pop(pawn,None)
        chars=sorted(by_slot);check_player_count(len(chars))
        idx={g:i for i,root in enumerate(chars) for g in by_slot[root]}
    class_names={}
    for t,pk,s in shots:
        e=s.get('equippable') or {}
        if e.get('class_path') and e.get('name'):class_names.setdefault(e['class_path'].split('.')[0],e['name'])
    def equip(g):
        if g==0:return '', 'none', 'recorded zero GUID (unequipped)'
        sp=spawned.get(g) or {};c=sp.get('cls') or (sp.get('arch') or '').replace('Default__','');c=c.split('.')[0]
        return c,class_names.get(c) or c.rsplit('/',1)[-1] or ('#%s'%g),'parser equippable name' if c in class_names else 'recorded class short name' if c else 'numeric GUID only'
    vdeath=[e for e in env if e['group']=='characterDeath'];relations=correlate_death_evidence(vdeath,kill_rpc,damage,idx,ps);kills=[]
    for relation in relations:
        t,k,v=relation['time_ms'],relation['killer_guid'],relation['victim_guid'];p=relation['rpc_payload'] or {}
        need(all(available(g,t) and (g not in lifecycle or t<lifecycle[g]['destroyed_ms']) for g in (k,v)),
             'unsupported replay layout: correlated kill after terminal Destroyed')
        dt,_,d,dk=relation['fatal_damage']
        e=d.get('EquippableUsed');wg=e.get('NetGuid') if isinstance(e,dict) else e;wc,wn,ws=equip(wg);reg=(d.get('RegionalDamage') or '').replace('regional_damage__','')
        kills.append({'time_ms':t,'killer':idx[k],'victim':idx[v],'killer_guid':k,'victim_guid':v,'weapon':wn,'weapon_class':wc,'weapon_guid':wg,'weapon_name_source':ws,'headshot':reg=='headshot','regional':reg,'bone':d.get('DamagedBone'),'wallbang':bool(d.get('IsWallPenetration')),'multikill_level':p.get('MultikillLevel'),'round':round_of(t)['number'],'fatal_damage_rpc':dk,'fatal_damage_dt_ms':dt-t,'vrf_character_death_ms':relation['envelope']['time_ms'],'evidence':relation['evidence']})
    ults=[(e['time_ms'],e['words'][0]) for e in env if e['group']=='characterUltimateUsed'];need(all(g in idx for t,g in ults),'ultimate references unknown pawn')
    res=collections.defaultdict(list);alive={g:[] for g in slot};possession={g:[] for g in slot}
    for g in slot:
        seq=sorted((t,val) for t,val in poss[ps[g]] if available(g,t));cur=None
        for t,val in seq:
            if val!=g and cur is None:cur=(t,val)
            elif val==g and cur is not None:possession[g].append([cur[0],t-1,cur[1],(spawned.get(cur[1]) or {}).get('cls')]);cur=None
        if cur:possession[g].append([cur[0],generations[g]['end_ms'] if g in generations else duration,cur[1],(spawned.get(cur[1]) or {}).get('cls')])
        for kt in [x['time_ms'] for x in kills if x['victim_guid']==g]:
            r=round_of(kt);previous=None
            for t,val in seq:
                if kt<t<(r['end_phase_ms'] if r['end_phase_ms'] is not None else r['end_ms']) and val==g and previous!=g and any(ug==g and abs(ut-t)<=1000 for ut,ug in ults):res[g].append(t);break
                previous=val
            else:
                # Another player's revive leaves the possession alone; the pawn's own recorded life change says when it is alive again.
                again=[t for t in alive_again[g] if kt<t<(r['end_phase_ms'] if r['end_phase_ms'] is not None else r['end_ms'])]
                if again:res[g].append(again[0])
        for r in rounds:
            current=r['start_ms']
            for kt in sorted(x['time_ms'] for x in kills if x['victim_guid']==g and r['start_ms']<=x['time_ms']<=r['end_ms']):
                need(current is not None and current<=kt,'second death lacks corroborated resurrection');alive[g].append([current,kt-1]);rev=[t for t in res[g] if kt<t<=r['end_ms']];current=rev[0] if rev else None
            if current is not None:alive[g].append([current,r['end_ms']])
        if g in generations:
            alive[g]=intervals_intersect(alive[g],[[generations[g]['start_ms'],generations[g]['end_ms']]])
    alive_by_slot={root:[interval for g in pawns for interval in alive[g]] for root,pawns in by_slot.items()}
    bands={};equipment={}
    for g,d in tracks.items():
        covered=[]
        for i in range(1,len(d['t'])):
            if d['flags'][i]&2:continue
            x,y=d['t'][i-1],d['t'][i]
            if covered and covered[-1][1]==x:covered[-1][1]=y
            else:covered.append([x,y])
        cam=intervals_intersect(covered,alive_by_slot[g])
        if g in lifecycle and g not in generations:cam=intervals_intersect(cam,[[spawned[g]['t'],lifecycle[g]['available_until_ms']]])
        bands[g]=[];edges=sorted(set([0,duration+1]+[x for x,y in cam]+[y+1 for x,y in cam]));ci=0
        for x,y1 in zip(edges,edges[1:]):
            while ci<len(cam) and cam[ci][1]<x:ci+=1
            kind=1 if ci<len(cam) and cam[ci][0]<=x<=cam[ci][1] else 0;y=y1-1
            if bands[g] and bands[g][-1][2]==kind:bands[g][-1][1]=y
            else:bands[g].append([x,y,kind])
        equipment[g]=[]
        for pawn in by_slot[g]:
            previous=None
            observed=inv[pawn]
            if pawn in generations:
                # Preserve source ordering for equal-millisecond inventory updates.
                observed={row[0]:row for row in observed}.values()
            for t,wg,field in sorted(observed):
                if not available(pawn,t) or wg==previous:continue
                wc,wn,ws=equip(wg);row=[t,wg,wn,wc,ws,field]
                if pawn in generations:row.append(pawn)
                equipment[g].append(row);previous=wg
    gun=[];nongun=0;unlinked_shot_context=0;damage_by=collections.defaultdict(list);used=set();unmatched_point=[]
    for i,(t,v,p,kind) in enumerate(damage):
        if kind=='point':damage_by[(t,p.get('DamagerPlayerState'))].append((i,v,p))
    for t,pk,s in sorted(shots,key=lambda x:(x[0],x[2]['effect_id'])):
        fps=s.get('firing_player_state')
        if fps is None:nongun+=1;continue
        candidates=[g for g in groups.get(fps,()) if available(g,t)]
        need(len(candidates)==1,'shot firing state has no unique active primary pawn');g=candidates[0];ctx=shot_context.get((pk,s['effect_id']))
        if ctx is None:unlinked_shot_context+=1
        else:need(ctx==g,'shot effect context disagrees with firing pawn')
        e=s.get('equippable') or {};loc=[s['location'][k] for k in 'xyz'];dirs=[[v[k] for k in 'xyz'] for v in s['attack_vectors']];imp=[]
        for di,v,p in damage_by.get((t,fps),[]):
            if di in used:continue
            if man['schema_version']==9:
                point,origin,normal=(source_xyz(p[k]) for k in ('DamageImpactLocation','DamageOrigin','DamageImpactNormal'))
            else:
                point=qvec(p['DamageImpactLocation'],1);origin=qvec(p['DamageOrigin'],100);normal=nvec(p['DamageImpactNormal'])
            best=None
            for direction in dirs:
                delta=[point[k]-loc[k] for k in range(3)];along=sum(delta[k]*direction[k] for k in range(3));perp=math.dist(point,[loc[k]+direction[k]*along for k in range(3)])
                if best is None or perp<best[0]:best=(perp,along)
            if best is None or best[0]>1:continue
            need(math.dist(origin,loc)<=0.02,'linked damage origin differs from shot');used.add(di)
            imp.append({'point_cm':point,'normal':[round(v,6) for v in normal],'victim_guid':v,'victim_player':idx.get(v,-1),'victim_class':(spawned.get(v) or {}).get('cls'),'bone':p.get('DamagedBone'),'regional':(p.get('RegionalDamage') or '').replace('regional_damage__',''),'damage':p.get('DamageDealt'),'killed':bool(p.get('DamageKilledTarget')),'wall_penetration':bool(p.get('IsWallPenetration')),'along_ray_cm':round(best[1],3),'perp_to_ray_cm':round(best[0],4)})
        gun.append({'t_ms':t,'effect_id':s['effect_id'],'shooter':idx[g],'shooter_guid':slot[g],'shooter_player_state':fps,'weapon_guid':e.get('net_guid'),'weapon':e.get('name'),'weapon_class':e.get('class_path'),'fire_mode':s.get('fire_mode'),'ammo_after':s.get('ammo_remaining'),'num_projectiles':s.get('num_projectiles'),'burst_index':s.get('burst_shot_number'),'tracer_option':s.get('tracer_option'),'origin_cm':loc,'aim_rot_deg':{'pitch':s['rotation']['pitch'],'yaw':s['rotation']['yaw']},'bullet_dirs':dirs,'impacts':imp})
        if g in generations:gun[-1]['native_shooter_guid']=g
    for i,(t,v,p,kind) in enumerate(damage):
        if kind=='point' and i not in used:unmatched_point.append({'time_ms':t,'victim_guid':v,'damager_player_state':p.get('DamagerPlayerState'),'killed':bool(p.get('DamageKilledTarget'))})
    def code(g):return spawned[g]['cls'].split('/')[3]
    def short(g):return '%s #%d'%(code(g),g)
    events=[{'time_ms':r['start_ms'],'kind':'RoundStart','player':-1,'other_player':-1,'label':'Round %d phase3 start'%r['number']} for r in rounds]
    for k in kills:
        tag=k['weapon']+(', headshot' if k['headshot'] else '')+(', wallbang' if k['wallbang'] else '')
        for kind,player,other,label in [('Kill',k['killer'],k['victim'],'%s killed %s (%s)'%(short(k['killer_guid']),short(k['victim_guid']),tag)),('Death',k['victim'],k['killer'],'%s killed by %s (%s)'%(short(k['victim_guid']),short(k['killer_guid']),tag))]:events.append({'time_ms':k['time_ms'],'kind':kind,'player':player,'other_player':other,'label':label})
    plants=[];defuses=[]
    for t,fn,p in sorted(bomb):
        if fn=='BombPlantedRPC':
            who=p['BombPlanter'];owner=who if who in idx else instig.get(who);need(owner in idx,'planter missing direct instigator identity');events.append({'time_ms':t,'kind':'SpikePlant','player':idx[owner],'other_player':-1,'label':'Spike planted by '+short(owner)});plants.append({'time_ms':t,'planter_guid':who,'player':idx[owner],'location_cm':[p['PlantLocation'][k] for k in 'xyz'],'plant_site_field':p.get('PlantSite')})
        else:
            who=p['DefusingCharacter'];owner=who if who in idx else instig.get(who);need(owner in idx,'defuser missing direct instigator identity');events.append({'time_ms':t,'kind':'SpikeDefuse','player':idx[owner],'other_player':-1,'label':'Spike defused by '+short(owner)});defuses.append({'time_ms':t,'defuser_guid':who,'player':idx[owner]})
    need(len(plants)==sum(e['group']=='spikePlanted' for e in env) and len(defuses)==sum(e['group']=='spikeDefused' for e in env),'bomb RPC/envelope count mismatch')
    groups=[];last={}
    for t,g in sorted(ults):
        group=last.get(g)
        if group is not None and t-group[-1]<ULT_BURST_MS:group.append(t)
        else:group=[t];groups.append((g,group));last[g]=group
    for g,group in groups:
        for i,t in enumerate(group):
            e={'time_ms':t,'kind':'Ultimate','player':idx[g],'other_player':-1,'label':'Recorded characterUltimateUsed by '+short(g),'source':'vrf characterUltimateUsed','timeline_marker':i==0}
            if i==0 and len(group)>1:e['timeline_label']='%d recorded ultimate events by %s'%(len(group),short(g))
            events.append(e)
    order={'RoundStart':0,'SpikePlant':1,'SpikeDefuse':2,'Ultimate':3,'Kill':4,'Death':5};events.sort(key=lambda e:(e['time_ms'],order[e['kind']],e['player']))
    track_path=out/'player-tracks.bin';header=16+16*len(chars);directory=[]
    with track_path.open('wb') as f:
        f.write(bytes(header))
        for g in chars:
            d=tracks[g];directory.append((g,len(d['t']),f.tell()))
            for k in ('t','tick','x','y','z','yaw','pitch','flags'):
                need(sys.byteorder=='little','little endian host required');d[k].tofile(f)
            f.write(bytes((-f.tell())%8))
        f.seek(0);f.write(struct.pack('<8sII',b'MVMTRK1\0',1,len(chars)))
        for g,n,offset in directory:f.write(struct.pack('<iiq',g,n,offset))
    players=[];colors=[0xffe79c55,0xff5ac8c5,0xffa896df,0xffa7c864,0xffdc718d,0xff6eace3,0xffdaa55e,0xff79bd9a,0xffca91ca,0xff90a5ce]
    for i,g in enumerate(chars):
        d=tracks[g];pawns=by_slot[g]
        players.append({'index':i,'character_guid':g,'player_state_guid':ps[g],'controller_guid':pc[g]['ctrl'],'class_path':spawned[g]['cls'],'agent_codename':code(g),'agent_name':code(g),'agent_name_inferred':False,'agent_name_source':'recorded asset codename; display name unavailable','team':'?','team_inferred':False,'team_source':'not decoded: no player-to-team relationship','is_recording_player':False,'color_argb':colors[i],'label':'%s · #%d'%(code(g),g),'spawn_location_cm':[spawned[g]['loc'][k] for k in 'xyz'],'kills':sum(k['killer']==i for k in kills),'deaths':sum(k['victim']==i for k in kills),'track_samples':len(d['t']),'track_first_ms':d['t'][0],'track_last_ms':d['t'][-1],'alive':alive_by_slot[g],'resurrections_ms':[t for pawn in pawns for t in res[pawn]],'possessing_other_pawn':[interval for pawn in pawns for interval in possession[pawn]],'pov_bands':bands[g],'crouch_held_toggles':[[t,int(v)] for pawn in pawns for t,v in crouch[pawn] if available(pawn,t)],'equipment':equipment[g],'shot_times_ms':[s['t_ms'] for s in gun if s['shooter_guid']==g]})
    for player in players:
        root=player['character_guid']
        player['player_state_join_basis']=pc[root]['join_basis'];player['actor_lifecycle']=lifecycle.get(root) if root not in generations else None
        if root in generations:player['actor_generations']=[generations[g] for g in by_slot[root]]
    counts={'players':len(players),'rounds':len(rounds),'kills':len(kills),'events':len(events),'gunfire':len(gun),'non_gun_effects':nongun,'impacts':sum(len(s['impacts']) for s in gun),'ultimate_events_raw':len(ults),'ultimate_timeline_markers':len(groups),'track_samples':sum(len(d['t']) for d in tracks.values())}
    doc={'schema':'mvm-match-data-1','source_replay_sha256':replay_sha,'replay_build':man['replay_build'],'parser_version':man['parser_version'],'parser_schema_version':man['schema_version'],'duration_ms':duration,'recording_player_guid':None,'recording_player_basis':'No decoded replay-owner field; user selection hints do not establish packet ownership.','eye_offset_cm':None,'pov_horizontal_fov':None,'coordinates':'UE left-handed Z-up cm, capsule centre root. App native=(x,-y,z); yaw=wrap(90+yaw).','alive_rule':'Derived closed ms intervals: phase3 start through fatal kill RPC minus1; revival only primary-pawn re-possession corroborated within1000ms by a recorded characterUltimateUsed, or a recorded life change that reports the same pawn alive again after its fatal event and before the round end phase. Movement presence never establishes alive.','pov_band_rule':'0 absent;1 camera root/view angles only in alive, cut-free movement coverage. No first-person weapon windows exist.','team_evidence':{'status':'unavailable','basis':'No decoded player-to-team relationship','decoded_team_fields':team_fields},'notes':['Player names/account ids/opaque player information are neither retained nor emitted.','Agent names are source asset codenames; teams and round winners remain unknown.','Camera eye height/FOV are explicit external presentation conventions, not measured on this replay.','Recorded damage bones are labels only; no animation/bone pose reconstruction is claimed.','Raw ultimate events can include multiple entries for one action; nearby entries share one timeline marker.'],'supported_segments':[],'rounds':rounds,'players':players,'kills':kills,'events':events,'spike_plants':plants,'spike_defuses':defuses,'side_switch_phase_ms':[t for t,p in phases if p==6],'vrf_switch_teams_ms':[e['time_ms'] for e in env if e['group']=='switchTeams'],'player_tracks':{'file':'player-tracks.bin','endianness':'little','header':'MVMTRK1\\0,uint32 version1,uint32 players; int32 guid,int32 count,int64 offset per player','block':'int32 time,uint32 tick,int32 x/y/z in1/100cm,uint16 yaw/pitch,uint8 flags per player (struct of arrays),8-byte padding','flags':{'bit0':'latest recorded CrouchHeld input','bit1':'cut before sample: first,gap>250ms,tick not advancing,round start,teleport>10m,terminal actor close'}},'counts':counts}
    gdoc={'schema':'mvm-gunfire-1','source_replay_sha256':replay_sha,'parser_version':man['parser_version'],'coordinates':'UE left-handed Z-up cm; firing origin and bullet directions recorded; muzzle position unavailable.','fields':{'bullet_dirs':'recorded attack vectors including spread/recoil','impacts':'point damage linked by same-ms damager player state,ray distance<=1cm,origin distance<=0.02cm; world misses have no invented endpoints'},'count':len(gun),'non_gun_effects':nongun,'events':gun}
    if generations:
        doc['alive_rule']+=' Replaced actors contribute only within their source-bounded generation.'
        doc['player_tracks']['flags']['bit1']+=',actor replacement'
        gdoc['fields']['native_shooter_guid']='Recorded primary actor within the firing PlayerState generation. The shooter GUID still names the stable track slot.'
    doc.update(phase_controller_actor_guid=phase_controller_actor_guid,phase_controller_basis='Unique decoded actor with complete prior phase3/4/5 rounds and optional final source-EOF prefix; phase3 agrees with every consecutive envelope roundStarted within 0..50 ms.')
    if left_out:doc['players_left_out']=left_out
    write(out/'match-data.json',doc);write(out/'gunfire.json',gdoc);outputs={n:{'sha256':sha(out/n),'bytes':(out/n).stat().st_size} for n in ('match-data.json','player-tracks.bin','gunfire.json')}
    inputs.update(manifest={'path':str(export/'manifest.json'),'sha256':sha(export/'manifest.json'),'bytes':(export/'manifest.json').stat().st_size},replay={'path':str(pathlib.Path(a.vrf).resolve()),'sha256':replay_sha,'bytes':pathlib.Path(a.vrf).stat().st_size})
    report={'schema':'mvm-source-match-manifest-1','builder':'tools/replaykit/build_stream_match.py','builder_sha256':sha(__file__),'parser_version':man['parser_version'],'parser_schema_version':man['schema_version'],'inputs':inputs,'outputs':outputs,'counts':counts,'checks':['Source replay SHA256 equals export manifest','%d source-joined PlayerStates with corroborated primary pawn possession'%len(players),'Phase3 sequence agrees with envelope roundStarted','Every kill has matching fatal damage credit and envelope pawn pair/time','Movement samples retain exact position hundredths and raw16bit angles without downsampling','Cut flags preserve gaps, tick regressions, round starts, teleports and primary pawn replacement','No recording owner,team membership,round winner,cosmetics,bone pose or first-person weapon inferred'],'movement_cuts':dict(cuts),'teleports':teleports,'unmatched_point_damage':unmatched_point,'shots_without_effect_context':unlinked_shot_context,'elapsed_seconds':round(time.monotonic()-start,3),'peak_working_set_bytes':budget.peak,'limitations':['No native rendering/runtime parity test performed','No decoded player-team membership or recording owner','No measured eye height/FOV or first-person weapon clip','Unmatched point damage is retained as evidence only; no fabricated shot linkage','Alive/camera coverage are explicit derived intervals, not a decoded alive-state channel']}
    write(out/'manifest.json',report);print(json.dumps({'out':str(out),'counts':counts,'outputs':outputs,'movement_cuts':dict(cuts),'unmatched_point_damage':len(unmatched_point),'seconds':report['elapsed_seconds'],'peak_working_set_bytes':budget.peak},indent=1))

if __name__=='__main__':main()
