"""Independent structural/semantic audit of a generic source-match output."""
# Embedded Python does not add a script directory to its isolated search path.
import sys as _sys
from pathlib import Path as _Path
_sys.path.insert(0, str(_Path(__file__).resolve().parent))

import argparse, array, bisect, collections, gzip, hashlib, json, math, pathlib, re, struct
from build_stream_match import MAX_PLAYERS, SPIKE_ROLES, SPIKE_RPCS, RecordedTeams, _REMOTE_MOVE_RPC, compile_needles, deaths_without_kill, iter_ndjson_chunks, match_teams, payload_guids, pc_class, recorded_payload, shot_fault, unread_fields

WORKSPACE = None
TIME_MS_RE = re.compile(rb'"time_ms"\s*:\s*(\d+)\s*[,}]')
VALIDATE_BASE_NEEDLES = (
    b'"actor_spawned"', b'"actor_closed"', b'"valorant_shot_received"',
    b'"PlayerState"', b'"SpawnedCharacter"', b'"PossessedCharacter"',
    b'CombatReport', b'"AssignedTeamState"', b'"Subject"', b'"RoundResults"', b'BaseTeamState',
    b'"ClientGamePhaseBegin"', b'"MulticastNotifyKilledEnemy"',
    b'"MulticastNotifyDamage_Point"', b'"MulticastNotifyDamage_Base"',
    b'"BombPickedUpRPC"', b'"BombPlantStartRPC"', b'"BombDefuseStartRPC"',
)
VALIDATE_BASE_RE = compile_needles(VALIDATE_BASE_NEEDLES)
VALIDATE_GEN_RE = compile_needles(VALIDATE_BASE_NEEDLES + (b'CurrentEquippable', b'"ReplayPlayContinuousEffectAtLocation"'))

def sha(p):
    h=hashlib.sha256()
    with p.open('rb') as f:
        for b in iter(lambda:f.read(1<<20),b''):h.update(b)
    return h.hexdigest()

def validate_rounds(d,require):
    rounds=d['rounds'];require(bool(rounds),'recorded rounds required')
    for i,r in enumerate(rounds):
        require(r['number']==i+1 and r['start_ms']<=r['end_ms'] and
                (i==0 or r['start_ms']==rounds[i-1]['end_ms']+1),'round ordering and continuity')
        combat,end=r.get('combat_start_ms'),r.get('end_phase_ms')
        completeness=r.get('phase_completeness','complete')
        if completeness=='complete':
            require(type(combat) is int and type(end) is int and r['start_ms']<=combat<=end<=r['end_ms'],
                    'complete round phase ordering')
        else:
            require(completeness=='right_censored_at_source_eof' and i==len(rounds)-1 and end is None and
                    (combat is None or type(combat) is int and r['start_ms']<=combat<=r['end_ms']) and
                    isinstance(r.get('end_basis'),str) and bool(r['end_basis'].strip()),'only final round may be right censored at source EOF')
    require(rounds[-1]['end_ms']==d['duration_ms'],'final round ends at source duration')

def validate_teams(d,recorded,tracks,require):
    """Teams, sides, winners and score: what they claim about each other, then the same answer again from the pinned evidence.

    recorded is None for a product that carries no source evidence; tracks = [(times, xs, ys)] per player."""
    evidence=d.get('team_evidence') or {};status=evidence.get('status');players=d['players'];rounds=d['rounds']
    require(status in ('recorded','inferred','unavailable') and isinstance(evidence.get('basis'),str),'team evidence status and basis')
    unknown=[p['index'] for p in players if p['team']=='?']
    require(all(p['team'] in ('A','B','?') and type(p['team_inferred']) is bool and isinstance(p.get('team_source'),str) for p in players),'team letters and sources')
    require(all(not p['team_inferred'] for p in players if p['team']=='?'),'an unknown team is never called inferred')
    if status=='unavailable':
        require(len(unknown)==len(players) and isinstance(evidence.get('reason'),str) and bool(evidence['reason']),'unknown teams are explicit for every player and have a reason')
        require(all(r['attackers'] is None and r['winner'] is None and r['score'] is None for r in rounds),'no side, winner or score without teams')
    else:
        require(len(unknown)<len(players) and evidence.get('unresolved_players')==unknown,'players without a team are listed')
        require(status!='recorded' or not any(p['team_inferred'] for p in players),'recorded teams hold no inferred player')
        require(status!='inferred' or any(p['team_inferred'] for p in players),'inferred teams name the inferred players')
    score={'A':0,'B':0};known=True
    for r in rounds:
        require(r['attackers'] in ('A','B',None) and r['attackers_source'] in ('recorded','inferred','unknown') and (r['attackers'] is None)==(r['attackers_source']=='unknown'),'attacking side and its source')
        require(r['winner'] in ('A','B',None) and r['winner_source'] in ('recorded','inferred','unknown') and (r['winner'] is None)==(r['winner_source']=='unknown') and isinstance(r['win_reason'],str),'round winner and its source')
        known=known and r['winner'] is not None
        if r['winner']:score[r['winner']]+=1
        require(r['score']==(score if known else None),'score follows the winners and stops at the first unknown one')
    for e in d['events']:
        role=SPIKE_ROLES.get(e['kind']);r=next((r for r in rounds if r['start_ms']<=e['time_ms']<=r['end_ms']),None);team=players[e['player']]['team'] if e['player']>=0 else '?'
        if role and r and r['attackers'] and team!='?':require((team==r['attackers'])==(role=='attack'),'spike actions fit the attacking side')
    if recorded is None:return
    again=[{k:v for k,v in r.items() if k not in ('attackers','attackers_source','winner','win_reason','winner_source','score','rule_winner','winner_unknown_because')} for r in rounds]
    result=match_teams(recorded,again,[{'state':p['player_state_guid'],'times':t,'xs':x,'ys':y,'revivals':sorted(p['resurrections_ms'])} for p,(t,x,y) in zip(players,tracks)],d['kills'],d['events'],switches=d['side_switch_phase_ms'],deaths=d.get('deaths_without_kill',()))
    require([{k:p[k] for k in ('team','team_inferred','team_source')} for p in players]==result['players'],'player teams differ from the pinned evidence')
    require(json.loads(json.dumps(result['evidence']))==evidence,'team evidence differs from the pinned evidence')
    require(json.loads(json.dumps(again))==rounds,'sides, winners or score differ from the pinned evidence')

def source_path(pin,require):
    path=pathlib.Path(pin['path']).resolve()
    require(WORKSPACE is not None and path.is_relative_to(WORKSPACE),'source evidence stays inside explicit root')
    require(path.is_file() and sha(path)==pin['sha256'],'source evidence pin '+path.name)
    return path

def source_rows(path):
    with (gzip.open if path.suffix=='.gz' else open)(path,'rb') as stream:
        while True:
            line=stream.readline((16<<20)+1)
            if not line:break
            if len(line)>16<<20:raise ValueError('source evidence line exceeds16MiB')
            yield json.loads(line)

def validate_death_bridge(d,mf,players,fields,forward_states,spawned,rpc_rows,fatal_rows,require):
    """Rebuild strict envelope/RPC/fatal joins from native source observations."""
    path=source_path(mf['inputs']['envelope_events'],require)
    envelope=[row for row in source_rows(path) if row.get('group')=='characterDeath']
    used_envelope=set();used_rpc=set();used_fatal=set()
    for death in d.get('deaths_without_kill',()):
        index=death.get('envelope_index');require(type(index) is int and 0<=index<len(envelope) and index not in used_envelope,'unmatched death consumed once')
        used_envelope.add(index);native=envelope[index];words=native.get('observed_uint32_words') or []
        require(len(words)==2 and death['victim_guid']==words[1] and players[words[1]]['index']==death['victim'] and death['time_ms']==native['time_ms'],'unmatched death differs from pinned source')
    unmatched=set(used_envelope)
    for kill in d['kills']:
        evidence=kill.get('evidence')
        require(isinstance(evidence,dict),'death source evidence required')
        event=evidence.get('envelope') or {};index=event.get('index')
        require(type(index) is int and 0<=index<len(envelope) and index not in used_envelope,'envelope death consumed once')
        used_envelope.add(index);native=envelope[index];words=native.get('observed_uint32_words') or []
        require(len(words)==2 and all(type(g) is int and g in players for g in words),'envelope death uses source-joined primary identities')
        killer,victim=words;player=players[killer];state=player['player_state_guid'];time=native['time_ms']
        require(event==dict(index=index,time_ms=time,killer_guid=killer,victim_guid=victim,source_chunk_offset=native.get('source_chunk_offset')),
                'envelope death evidence differs from pinned source')
        require(kill.get('killer_guid')==killer and kill.get('victim_guid')==victim and
                kill.get('killer')==player['index'] and kill.get('victim')==players[victim]['index'],'death player/GUID identity')
        # Replacement identities are independently joined to the source below.
        if not player.get('actor_generations'):
            direct=forward_states.get(killer,set())
            claims={ps for (ps,name),rows in fields.items() if name=='SpawnedCharacter' and any(v['value']==killer for v in rows)}
            state_spawn={v['value'] for v in fields[(state,'SpawnedCharacter')] if v['value']}
            possessions=fields[(state,'PossessedCharacter')]
            require(possessions and possessions[0]['value']==killer,'killer state initial possession source proof')
            require(not direct or direct=={state},'killer direct PlayerState source proof')
            require(not claims or claims=={state},'killer unique reverse PlayerState source proof')
            require(not state_spawn or state_spawn=={killer},'killer state SpawnedCharacter source proof')
            require(bool(direct) or claims=={state} and state_spawn=={killer},'killer state join source proof')
            require(bool(spawned[killer]),'killer primary spawn source proof')
        candidates=[row for row in rpc_rows if row['killer_guid']==killer and row['victim_guid']==victim and
                    row['actor_guid']==killer and 0<=row['time_ms']-time<=50]
        require(len(candidates)<=1,'ambiguous native kill RPC join')
        if candidates:
            rpc=candidates[0]
            require(evidence.get('basis')=='rpc_envelope_fatal_damage','native RPC cannot be dropped from death evidence')
            expected_rpc={key:rpc[key] for key in ('time_ms','actor_guid','event_line','packet_id')}
            require(evidence.get('rpc')==expected_rpc and rpc['event_line'] not in used_rpc,'native kill RPC source evidence')
            used_rpc.add(rpc['event_line']);canonical=rpc['time_ms']
            choices=[row for row in fatal_rows if row['victim_guid']==victim and row['kill_credit_player_state']==state and
                     abs(row['time_ms']-canonical)<=50]
            points=[row for row in choices if row['kind']=='point']
            choices=points or [row for row in choices if row['kind']=='base']
        else:
            require(evidence.get('basis')=='envelope_fatal_damage' and evidence.get('rpc') is None,'missing native kill RPC cannot be fabricated')
            choices=[row for row in fatal_rows if row['kind']=='point' and row['victim_guid']==victim and
                     row['kill_credit_player_state']==state and row['damager_player_state']==state and
                     0<=row['time_ms']-time<=50 and isinstance(row['regional_damage'],str) and bool(row['regional_damage'].strip())]
            canonical=choices[0]['time_ms'] if len(choices)==1 else None
        require(len(choices)==1,'unique native fatal damage source row required')
        fatal=choices[0]
        require(fatal['event_line'] not in used_fatal,'native fatal damage row cannot be reused')
        used_fatal.add(fatal['event_line'])
        expected_fatal={key:fatal[key] for key in ('time_ms','victim_guid','event_line','packet_id','kind',
            'kill_credit_player_state','damager_player_state','regional_damage','bone')}
        require(evidence.get('fatal_damage')==expected_fatal,'native fatal damage evidence differs from source credit/damage')
        require(type(kill.get('time_ms')) is int and kill['time_ms']==canonical,'canonical death timestamp must be actual RPC or native Point time')
        regional=(fatal['regional_damage'] or '').replace('regional_damage__','')
        require(kill.get('regional')==regional and type(kill.get('headshot')) is bool and kill['headshot']==(regional=='headshot'),
                'native regional/headshot evidence')
        require(kill.get('bone')==fatal['bone'],'native fatal damage bone evidence')
        if 'wallbang' in kill:require(kill['wallbang']==fatal['wall_penetration'],'native fatal wall penetration evidence')
        if 'vrf_character_death_ms' in kill:require(kill['vrf_character_death_ms']==time,'native envelope death time')
        if 'fatal_damage_dt_ms' in kill:require(kill['fatal_damage_dt_ms']==fatal['time_ms']-canonical,'native fatal/RPC delivery delta')
    # Every other recorded death names no player of this match, or repeats one that is told already.
    odd=[dict(envelope_index=i,time_ms=row['time_ms'],words=row.get('observed_uint32_words') or []) for i,row in enumerate(envelope) if i in unmatched or i not in used_envelope]
    require({row['envelope_index'] for row in deaths_without_kill(odd,[(kill['time_ms'],kill['victim_guid']) for kill in d['kills']],players)}==unmatched,'envelope death count must be consumed exactly')
    require(used_rpc<={row['event_line'] for row in rpc_rows} and len(rpc_rows)-len(used_rpc)==d.get('kill_calls_left_out',0),'all native kill RPCs consumed without fabrication')

def validate_source_evidence(d,mf,gf,require,recorded):
    """Independently inspect pinned source rows for new EOF/lifetime semantics.

    Product fields do not prove their own source basis. Read only the completed
    parser streams named and pinned by the build manifest, without retaining raw
    event payloads or decoding a replay again.
    """
    players={};lifecycles={};generations={};next_start={}
    for player in d['players']:
        root=player['character_guid'];pawns=player.get('actor_generations')
        if pawns is None:
            require(root not in players,'primary actor GUID belongs to one player');players[root]=player
            if player.get('actor_lifecycle') is not None:lifecycles[root]=player['actor_lifecycle']
            continue
        require(isinstance(pawns,list) and len(pawns)>1 and pawns[0]['character_guid']==root and
                player.get('actor_lifecycle') is None,'actor generations preserve the stable roster GUID')
        previous_end=-1
        for i,pawn in enumerate(pawns):
            g,start,end=(pawn[key] for key in ('character_guid','start_ms','end_ms'))
            require(type(g) is int and 0<g<2**31 and g not in players and type(start) is int and type(end) is int and
                    previous_end<start<=end<=d['duration_ms'],'disjoint actor generation availability')
            players[g]=player;generations[g]=pawn;previous_end=end
            if pawn.get('actor_lifecycle') is not None:lifecycles[g]=pawn['actor_lifecycle']
            if i+1<len(pawns):
                require(g in lifecycles,'actor replacement requires previous Destroyed close')
                next_start[g]=pawns[i+1]['start_ms']
        for label,intervals in [('camera',[(x,y) for x,y,kind in player['pov_bands'] if kind==1]),('alive',player['alive'])]:
            require(all(any(p['start_ms']<=x<=y<=p['end_ms'] for p in pawns) for x,y in intervals),
                    label+' availability crosses actor generation')
    partial=any(r.get('phase_completeness')=='right_censored_at_source_eof' for r in d['rounds'])
    death_evidence=any(isinstance(k.get('evidence'),dict) for k in d['kills'])
    if not lifecycles and not partial and not death_evidence and not generations and d.get('phase_controller_actor_guid') is None:return None
    source_manifest_path=source_path(mf['inputs']['manifest'],require)
    source=json.loads(source_manifest_path.read_text(encoding='utf-8-sig'))
    require(source.get('schema_version') in (8, 9) and source.get('parse_status')=='completed' and
            source.get('total_diagnostic_count')==0 and source.get('source_sha256')==d['source_replay_sha256'] and
            source.get('duration_ms')==d['duration_ms'],'completed source EOF/schema/identity evidence')
    event_path=source_path(mf['inputs']['events'],require)
    primary=set(players)
    spawned=collections.defaultdict(list);closed=collections.defaultdict(list);fields=collections.defaultdict(list)
    phases=[];kills=[];event_count=spike_rpcs=0;rpc_rows=[];fatal_rows=[];forward_states=collections.defaultdict(set);spawn_classes={}
    replacement_states={players[g]['player_state_guid'] for g in generations}
    source_shots=[];shot_context={}
    equipment_by_pawn={g:{} for g in generations}
    unread=unread_fields(source)
    max_time=d['duration_ms']+1
    event_search=(VALIDATE_GEN_RE if generations else VALIDATE_BASE_RE).search
    time_ms_search=TIME_MS_RE.search
    ev_stats={}
    for start_line, parts in iter_ndjson_chunks(event_path, ev_stats):
      for line in parts:
        event_count+=1
        head=line[:320]
        if _REMOTE_MOVE_RPC in head or (b'"valorant_' in head[:48] and b'"valorant_shot_received"' not in head[:48]):
            pos=head.find(b'"time_ms":',0,128)
            if pos>=0:
                i=pos+10
                while i<len(head) and head[i] in (32,9): i+=1
                j=i
                while j<len(head) and 48<=head[j]<=57: j+=1
                if j>i and j<len(head) and head[j] in (44,125):
                    t=int(head[i:j])
                    require(0<=t<=max_time,'source event time bounds')
                    continue
        if event_search(line) is None:
            m=time_ms_search(line)
            if m is not None:
                t=int(m.group(1))
                require(0<=t<=max_time,'source event time bounds')
                continue
        row=json.loads(line)
        kind=row['type'];t=row['time_ms'];g=row.get('actor_net_guid')
        require(type(t) is int and 0<=t<=max_time,'source event time bounds')  # The last frame's time is rounded up, the duration is not.
        if kind=='actor_spawned':
            if g in primary:
                spawned[g].append(dict(time_ms=t,channel=row.get('channel'),event_line=event_count));spawn_classes[g]=row.get('replication_class_path')
        elif kind=='actor_closed':
            if g in primary:
                closed[g].append(dict(time_ms=t,reason=row.get('reason'),channel=row.get('channel'),event_line=event_count))
        elif kind=='export_group_received':
            path=row.get('export_group_path') or ''
            is_team_or_self=(g==row.get('object_net_guid') and (pc_class(path) or 'PlayerState' in path or 'CharacterState' in path))
            is_inv=path=='/Script/ShooterGame.AresInventory'
            payload=recorded_payload(row,unread)
            recorded.read(row,t,g,payload)
            if is_team_or_self or is_inv:
                if source['schema_version']==9: payload=payload_guids(payload)
                if g==row.get('object_net_guid') and pc_class(path) and payload.get('PlayerState'):
                    forward_states[g].add(payload['PlayerState'])
                if g==row.get('object_net_guid') and ('PlayerState' in path or 'CharacterState' in path):
                    for name in ('SpawnedCharacter','PossessedCharacter'):
                        if name in payload:
                            fields[(g,name)].append(dict(time_ms=t,value=payload[name],event_line=event_count))
                if is_inv:
                    character=payload.get('Character') or g
                    field=next((name for name in ('CurrentEquippable','NewCurrentEquippable') if name in payload),None)
                    if character in equipment_by_pawn and field is not None:
                        equipment_by_pawn[character][t]=(payload[field],field)
        elif kind=='rpc_received':
            name=row.get('function_name')
            if name in SPIKE_RPCS: spike_rpcs+=1
            if name=='ClientGamePhaseBegin' and g==d.get('phase_controller_actor_guid'):
                payload=recorded_payload(row,unread)
                if source['schema_version']==9: payload=payload_guids(payload)
                phases.append((t,payload.get('NewPhase')))
            elif name=='MulticastNotifyKilledEnemy':
                payload=recorded_payload(row,unread)
                if source['schema_version']==9: payload=payload_guids(payload)
                kills.append((t,payload.get('KillerCharacter'),payload.get('KilledCharacter')))
                rpc_rows.append(dict(time_ms=t,killer_guid=payload.get('KillerCharacter'),victim_guid=payload.get('KilledCharacter'),
                    actor_guid=g,event_line=event_count,packet_id=row.get('packet_id')))
            elif name in ('MulticastNotifyDamage_Point','MulticastNotifyDamage_Base'):
                payload=recorded_payload(row,unread)
                if payload.get('DamageKilledTarget') is True:
                    if source['schema_version']==9: payload=payload_guids(payload)
                    fatal_rows.append(dict(time_ms=t,victim_guid=g,event_line=event_count,packet_id=row.get('packet_id'),
                        kind='point' if name.endswith('_Point') else 'base',kill_credit_player_state=payload.get('KillCreditPlayerState'),
                        damager_player_state=payload.get('DamagerPlayerState'),regional_damage=payload.get('RegionalDamage'),
                        bone=payload.get('DamagedBone'),wall_penetration=bool(payload.get('IsWallPenetration'))))
            elif generations and name=='ReplayPlayContinuousEffectAtLocation':
                payload=recorded_payload(row,unread)
                if source['schema_version']==9: payload=payload_guids(payload)
                for value in payload.get('ObjectValues') or []:
                    if (value.get('Name') or {}).get('TagName')=='FXC.EffectContext':
                        shot_context[(row.get('packet_id'),payload.get('EffectId'))]=value.get('Object')
                        break
        elif kind=='valorant_shot_received':
            shot=row['shot'];state=payload_guids(shot.get('firing_player_state')) if source['schema_version']==9 else shot.get('firing_player_state')
            if state in replacement_states and shot_fault(shot,t,d['duration_ms']) is None:
                source_shots.append((t,state,shot['effect_id'],(shot.get('equippable') or {}).get('net_guid'),row.get('packet_id')))
    require(event_count==source['counts']['events'],'source event count evidence')
    require(spike_rpcs==sum(e['kind'] in ('SpikePickup','SpikePlantStart','SpikeDefuseStart') for e in d['events'])+d.get('spike_events_without_player',0),'every recorded spike action is kept or counted')
    require(sum(row.get('group')=='spikeExploded' for row in source_rows(source_path(mf['inputs']['envelope_events'],require)))==sum(e['kind']=='SpikeExplode' for e in d['events']),'every recorded explosion is kept')
    require({g for g,rows in closed.items() if rows}==set(lifecycles),'source primary closures require explicit lifecycle records')
    for player in d['players']:
        state=player['player_state_guid'];pawns=player.get('actor_generations')
        native_spawns={v['value'] for v in fields[(state,'SpawnedCharacter')] if v['value']}
        if not pawns:
            opened=spawned[player['character_guid']]
            require(bool(opened) and all(opened[0]['time_ms']<=x for x,y in player['alive']),'alive before the actor opens')
            require(not native_spawns or native_spawns=={player['character_guid']},'source PlayerState replacement requires generation records')
            continue
        require(native_spawns=={p['character_guid'] for p in pawns},'actor generation SpawnedCharacter list differs from source')
        require(fields[(state,'PossessedCharacter')] and fields[(state,'PossessedCharacter')][0]['value']==player['character_guid'],
                'initial primary possession differs from source')
        expected_equipment=[]
        for pawn in pawns:
            g,start,end=(pawn[key] for key in ('character_guid','start_ms','end_ms'))
            require(len(spawned[g])==1 and spawned[g][0]==pawn.get('spawn') and spawned[g][0]['time_ms']==start and
                    pc_class(spawn_classes[g]) and spawn_classes[g]==player['class_path'],'actor generation source opening and same-agent class')
            require(not forward_states[g] or forward_states[g]=={state},'actor generation forward source PlayerState')
            claims={s for (s,name),rows in fields.items() if name=='SpawnedCharacter' and any(v['value']==g for v in rows)}
            require(claims=={state},'actor generation has one source PlayerState')
            for name,key in [('SpawnedCharacter','spawned_character'),('PossessedCharacter','possessed_character')]:
                rows=[r for r in fields[(state,name)] if start<=r['time_ms']<=end and r['value']]
                require(rows and rows[0]['value']==g and rows[0]==pawn.get(key),'actor generation direct '+name+' evidence')
                if name=='SpawnedCharacter':require(all(r['value']==g for r in rows),'actor generation has one spawned pawn at a time')
            require(end==(lifecycles[g]['available_until_ms'] if g in lifecycles else d['duration_ms']),'actor generation end is source-bounded')
            previous=None
            for t,(weapon,field) in sorted(equipment_by_pawn[g].items()):
                if start<=t<=end and weapon!=previous:
                    expected_equipment.append((t,weapon,field,g));previous=weapon
        for row in player['equipment']:
            require(len(row)==7 and any(p['character_guid']==row[6] and p['start_ms']<=row[0]<=p['end_ms'] for p in pawns),
                    'equipment observation outside its actor generation')
        require([(row[0],row[1],row[5],row[6]) for row in player['equipment']]==expected_equipment,
                'equipment observations differ from native source inventory')
    expected_shots=[]
    for t,state,effect,weapon,packet in source_shots:
        candidates=[g for g,pawn in generations.items() if players[g]['player_state_guid']==state and
                    pawn['start_ms']<=t<=pawn['end_ms']]
        # The builder leaves the same odd shots out and counts them in the manifest.
        if len(candidates)!=1 or shot_context.get((packet,effect)) not in (None,candidates[0]):continue
        expected_shots.append((t,state,effect,weapon,candidates[0]))
    emitted_shots=[]
    for shot in gf['events']:
        state=shot.get('shooter_player_state')
        if state not in replacement_states:continue
        g=shot.get('native_shooter_guid');pawn=generations.get(g);t=shot['t_ms']
        require(pawn and players[g]['player_state_guid']==state and shot['shooter']==players[g]['index'] and
                pawn['start_ms']<=t<=pawn['end_ms'],'shot native actor generation identity')
        emitted_shots.append((t,state,shot['effect_id'],shot['weapon_guid'],g))
    # A shot is only missing here when another one of the match already has its number.
    numbers={shot['effect_id'] for shot in gf['events']};missing=collections.Counter(expected_shots)-collections.Counter(emitted_shots)
    require(not collections.Counter(emitted_shots)-collections.Counter(expected_shots) and all(row[2] in numbers for row in missing),'replacement native shot source evidence')
    # No phase can be inserted or silently omitted when declaring an EOF prefix.
    for i,r in enumerate(d['rounds']):
        observed=sorted((t,p) for t,p in phases if r['start_ms']<=t<=r['end_ms'] and p in (3,4,5))
        expected=[(r['start_ms'],3)]
        if r.get('combat_start_ms') is not None:expected.append((r['combat_start_ms'],4))
        if r.get('end_phase_ms') is not None:expected.append((r['end_phase_ms'],5))
        require(observed==expected,'source phase evidence differs from declared round phases')
        codes=[p for _,p in observed]
        require(codes==[3,4,5] if r.get('phase_completeness','complete')=='complete' else
                i==len(d['rounds'])-1 and codes in ([3],[3,4]),'source phase prefix ordering')
    if death_evidence or not d['kills']:  # A match can hold deaths and no kill at all.
        validate_death_bridge(d,mf,players,fields,forward_states,spawned,rpc_rows,fatal_rows,require)
    else:
        expected_kills=collections.Counter((k['time_ms'],k['killer_guid'],k['victim_guid']) for k in d['kills'])
        require(collections.Counter(kills)==expected_kills,'source kills unchanged by lifecycle availability')
    for g,lifecycle in lifecycles.items():
        player=players[g]
        require(isinstance(lifecycle,dict) and type(lifecycle.get('destroyed_ms')) is int,'terminal lifecycle record')
        at=lifecycle['destroyed_ms']
        require(0<=at<=d['duration_ms'] and lifecycle.get('available_until_ms')==at-1 and
                isinstance(lifecycle.get('basis'),str) and bool(lifecycle['basis'].strip()),'terminal lifecycle availability basis')
        require(len(spawned[g])==1 and spawned[g][0]['time_ms']<=at,'terminal actor has one opening and no reopen')
        require(len(closed[g])==1 and closed[g][0]['reason']=='destroyed' and closed[g][0]['time_ms']==at,
                'terminal source closure must be Destroyed')
        require(lifecycle.get('close')==closed[g][0],'terminal source close evidence')
        state=player['player_state_guid']
        for source_field,output_field in (('SpawnedCharacter','spawned_clear'),('PossessedCharacter','possessed_clear')):
            after=[v for v in fields[(state,source_field)] if at<=v['time_ms']<next_start.get(g,d['duration_ms']+1)]
            require(bool(after) and all(type(v['value']) is int and v['value']==0 for v in after),'direct state zero clear evidence')
            require(lifecycle.get(output_field)==after[0],'direct state clear source record')
        require(not any(t>=at and g==victim for t,killer,victim in kills),'source kill occurs after terminal destruction')
        require(not any(k['time_ms']>=at and g==k['victim_guid'] for k in d['kills']),
                'correlated death occurs after terminal destruction')
        if g not in generations:
            require(all(kind!=1 or end<at for start,end,kind in player['pov_bands']),'camera available at/after destroyed close')
            require(all(y<at for x,y in player['alive']),'alive at/after destroyed close')
    for kill in d['kills']:
        for g,until in ((kill['killer_guid'],d['duration_ms']),(kill['victim_guid'],None)):  # A fire still kills after its owner left.
            if g in generations:
                require(generations[g]['start_ms']<=kill['time_ms']<=(until or generations[g]['end_ms']),'death uses an available actor generation')
    movement={g:array.array('i') for g in lifecycles.keys()|generations.keys()}
    if movement:
        movement_path=source_path(mf['inputs']['movement'],require)
        movement_count=0
        mv_stats={}
        for _, parts in iter_ndjson_chunks(movement_path, mv_stats):
            for line in parts:
                movement_count+=1
                pos=line.find(b'"shooter_character_net_guid"')
                if pos>=0:
                    colon=line.find(b':',pos+28)
                    if colon>=0:
                        i=colon+1
                        while i<len(line) and line[i] in (32,9): i+=1
                        j=i
                        while j<len(line) and 48<=line[j]<=57: j+=1
                        if j>i and int(line[i:j]) not in movement: continue
                row=json.loads(line)
                g=row['shooter_character_net_guid']
                if g not in movement:continue
                t=row['time_ms'];require(type(t) is int and (g not in lifecycles or t<=lifecycles[g]['destroyed_ms']),'source movement after destroyed close')
                require(g not in generations or t>=generations[g]['start_ms'],'source movement before actor generation opening')
                movement[g].append(t)
        require(movement_count==source['counts']['movement'],'source movement count evidence')
    return movement

def main():
    global WORKSPACE
    ap=argparse.ArgumentParser();ap.add_argument('directory');ap.add_argument('--root');a=ap.parse_args();root=pathlib.Path(a.directory).resolve();WORKSPACE=pathlib.Path(a.root).resolve() if a.root else root.parent;d=json.loads((root/'match-data.json').read_text());mf=json.loads((root/'manifest.json').read_text());gf=json.loads((root/'gunfire.json').read_text());checks=0
    def require(ok,label):
        nonlocal checks
        if not ok:raise ValueError(label)
        checks+=1
    for n,pin in mf['outputs'].items():require(sha(root/n)==pin['sha256'] and (root/n).stat().st_size==pin['bytes'],'pin '+n)
    require(d['schema']=='mvm-match-data-1' and gf['schema']=='mvm-gunfire-1' and d['source_replay_sha256']==gf['source_replay_sha256'],'schema/source identity')
    count=len(d['players']);require(1<=count<=MAX_PLAYERS and [p['index'] for p in d['players']]==list(range(count)) and d['counts']['players']==count,'indexed roster')
    require(len(set(p['character_guid'] for p in d['players']))==count and len(set(p['player_state_guid'] for p in d['players']))==count,'unique identities')
    require(d['recording_player_guid'] is None and not any(p['is_recording_player'] for p in d['players']) and not d['supported_segments'],'no inferred owner or first-person windows')
    validate_rounds(d,require)
    recorded=RecordedTeams();lifecycle_movement=validate_source_evidence(d,mf,gf,require,recorded);places=[]
    if lifecycle_movement is None:lifecycle_movement={};recorded=None
    ec=collections.Counter(e['kind'] for e in d['events']);require(ec['Kill']==ec['Death']==len(d['kills']) and ec['RoundStart']==len(d['rounds']) and len(d['events'])==d['counts']['events'],'event counts')
    require(all(x['time_ms']<=y['time_ms'] for x,y in zip(d['events'],d['events'][1:])),'event time ordering')
    def alive(i,t):return any(x<=t<=y for x,y in d['players'][i]['alive'])
    for k in d['kills']:require(alive(k['victim'],k['time_ms']-1) and not alive(k['victim'],k['time_ms']),'fatal alive boundary')
    require(not any(alive(k['victim'],k['time_ms']) for k in d.get('deaths_without_kill',())),'unmatched death alive boundary')
    for p in d['players']:
        bands=p['pov_bands'];require(bands[0][0]==0 and bands[-1][1]==d['duration_ms'] and all(x<=y and kind in(0,1) and (i==0 or x==bands[i-1][1]+1 and kind!=bands[i-1][2]) for i,(x,y,kind) in enumerate(bands)),'camera bands tile duration')
        require(all(x<=y and (i==0 or x>p['alive'][i-1][1]) for i,(x,y) in enumerate(p['alive'])),'alive intervals ordered')
    starts=[r['start_ms'] for r in d['rounds']];counts=collections.Counter();total=0
    with (root/'player-tracks.bin').open('rb') as f:
        require(f.read(8)==b'MVMTRK1\0' and struct.unpack('<II',f.read(8))==(1,count),'binary header');directory=[struct.unpack('<iiq',f.read(16)) for _ in range(count)]
        for p,(guid,n,offset) in zip(d['players'],directory):
            require(guid==p['character_guid'] and n==p['track_samples'] and n>1 and offset>=16+16*count,'track directory');f.seek(offset);v={}
            for key,tp in [('t','i'),('tick','I'),('x','i'),('y','i'),('z','i'),('yaw','H'),('pitch','H'),('flags','B')]:v[key]=array.array(tp);v[key].fromfile(f,n)
            require(v['t'][0]==p['track_first_ms'] and v['t'][-1]==p['track_last_ms'] and v['flags'][0]&2,'track endpoints')
            require(all(x<y for x,y in zip(v['t'],v['t'][1:])),'strict movement time')
            lifecycle=p.get('actor_lifecycle')
            replacement_cuts=set();replacement_closes=set()
            if p.get('actor_generations'):
                expected=array.array('i')
                for pawn in p['actor_generations']:
                    samples=lifecycle_movement[pawn['character_guid']]
                    if samples:replacement_cuts.add(len(expected))
                    expected.extend(samples)
                    if pawn.get('actor_lifecycle'):replacement_closes.add(pawn['actor_lifecycle']['destroyed_ms'])
                require(v['t']==expected,'actor generation source movement samples preserved without dropping or resampling')
            if lifecycle is not None:
                require(v['t']==lifecycle_movement[guid],'terminal source movement samples preserved without dropping or resampling')
                require(all(t<=lifecycle['destroyed_ms'] for t in v['t']),'terminal movement ends by destroyed close')
            ts,ticks,xs,ys,zs,fl=v['t'],v['tick'],v['x'],v['y'],v['z'],v['flags']
            n_starts=len(starts);ri=0;prev_ri=0;destroyed_ms=lifecycle['destroyed_ms'] if lifecycle is not None else -1
            cut_count=0
            for j in range(n):
                tj=ts[j]
                while ri<n_starts and starts[ri]<=tj: ri+=1
                if j==0:
                    cut=True
                else:
                    dx=xs[j]-xs[j-1];dy=ys[j]-ys[j-1];dz=zs[j]-zs[j-1]
                    cut=(tj-ts[j-1]>250 or ticks[j]<=ticks[j-1] or ri!=prev_ri or dx*dx+dy*dy+dz*dz>10000000000)
                prev_ri=ri
                if destroyed_ms>=0 and tj==destroyed_ms:cut=True
                if (replacement_cuts and j in replacement_cuts) or (replacement_closes and tj in replacement_closes):cut=True
                if bool(fl[j]&2)!=cut:raise ValueError('cut flag differs from recorded discontinuities')
                if cut:cut_count+=1
            counts['cut_samples']+=cut_count
            checks+=n;total+=n;places.append((v['t'],v['x'],v['y']))
    require(total==d['counts']['track_samples']==mf['counts']['track_samples'],'track sample aggregate')
    validate_teams(d,recorded,places,require)
    require(gf['count']==len(gf['events'])==d['counts']['gunfire'] and len({s['effect_id'] for s in gf['events']})==len(gf['events']),'unique shot count')
    impacts=0
    for s in gf['events']:
        require(0<=s['t_ms']<=d['duration_ms'] and 0<=s['shooter']<count and s['shooter_guid']==d['players'][s['shooter']]['character_guid'] and type(s['weapon_guid'])==int and s['weapon_guid']>0 and (s.get('effect_class') is None or type(s['effect_class']) is str and s['effect_class'].startswith('/Game/')),'shot identity')
        require(1<=len(s['bullet_dirs'])<=32 and len(s['bullet_dirs'])==s['num_projectiles'] and all(abs(sum(x*x for x in direction)-1)<.002 for direction in s['bullet_dirs']),'shot unit vectors')
        for i in s['impacts']:require(abs(sum(x*x for x in i['normal'])-1)<.002 and i['damage']>=0 and i['along_ray_cm']>0 and 0<=i['perp_to_ray_cm']<=1.01,'linked impact validity');impacts+=1
    require(impacts==d['counts']['impacts'],'impact aggregate')
    report={'schema':'mvm-source-match-validation-1','checks':checks,'source_sha256':d['source_replay_sha256'],'counts':d['counts'],'cut_samples':counts['cut_samples'],'status':'passed','native_runtime_verified':False,'match_data_sha256':sha(root/'match-data.json'),'manifest_sha256':sha(root/'manifest.json')}
    print(json.dumps(report,indent=1))
if __name__=='__main__':main()
