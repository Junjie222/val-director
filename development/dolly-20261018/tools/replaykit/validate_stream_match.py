"""Independent structural/semantic audit of a generic source-match output."""
import argparse, array, bisect, collections, gzip, hashlib, json, math, pathlib, struct

WORKSPACE=next(p for p in pathlib.Path(__file__).resolve().parents if (p/'AGENTS.md').is_file())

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

def source_path(pin,require):
    path=pathlib.Path(pin['path']).resolve()
    require(path.is_relative_to(WORKSPACE),'source evidence stays inside workspace')
    require(path.is_file() and sha(path)==pin['sha256'],'source evidence pin '+path.name)
    return path

def source_rows(path):
    with (gzip.open if path.suffix=='.gz' else open)(path,'rb') as stream:
        while True:
            line=stream.readline((16<<20)+1)
            if not line:break
            if len(line)>16<<20:raise ValueError('source evidence line exceeds16MiB')
            yield json.loads(line)

def validate_death_bridge(d,mf,fields,forward_states,spawned,rpc_rows,fatal_rows,require):
    """Rebuild strict envelope/RPC/fatal joins from native source observations."""
    path=source_path(mf['inputs']['envelope_events'],require)
    envelope=[row for row in source_rows(path) if row.get('group')=='characterDeath']
    require(len(envelope)==len(d['kills']),'envelope death count must be consumed exactly')
    players={p['character_guid']:p for p in d['players']}
    used_envelope=set();used_rpc=set();used_fatal=set()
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
        # A raw state number in damage is not enough: prove the source join.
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
    require(len(used_envelope)==len(envelope),'all envelope deaths consumed')
    require(used_rpc=={row['event_line'] for row in rpc_rows},'all native kill RPCs consumed without fabrication')

def validate_source_evidence(d,mf,require):
    """Independently inspect pinned source rows for new EOF/lifetime semantics.

    Product fields do not prove their own source basis. Read only the completed
    parser streams named and pinned by the build manifest, without retaining raw
    event payloads or decoding a replay again.
    """
    lifecycles={p['character_guid']:(p,p.get('actor_lifecycle')) for p in d['players'] if p.get('actor_lifecycle') is not None}
    partial=any(r.get('phase_completeness')=='right_censored_at_source_eof' for r in d['rounds'])
    death_evidence=any(isinstance(k.get('evidence'),dict) for k in d['kills'])
    if not lifecycles and not partial and not death_evidence:return {}
    source_manifest_path=source_path(mf['inputs']['manifest'],require)
    source=json.loads(source_manifest_path.read_text(encoding='utf-8-sig'))
    require(source.get('schema_version')==8 and source.get('parse_status')=='completed' and
            source.get('total_diagnostic_count')==0 and source.get('source_sha256')==d['source_replay_sha256'] and
            source.get('duration_ms')==d['duration_ms'],'completed source EOF/schema/identity evidence')
    event_path=source_path(mf['inputs']['events'],require)
    primary={p['character_guid'] for p in d['players']}
    spawned=collections.defaultdict(list);closed=collections.defaultdict(list);fields=collections.defaultdict(list)
    phases=[];kills=[];event_count=0;rpc_rows=[];fatal_rows=[];forward_states=collections.defaultdict(set)
    for event_count,row in enumerate(source_rows(event_path),1):
        kind=row['type'];t=row['time_ms'];g=row.get('actor_net_guid');payload=row.get('payload') or {}
        require(type(t) is int and 0<=t<=d['duration_ms'],'source event time bounds')
        if kind=='actor_spawned' and g in primary:
            spawned[g].append(dict(time_ms=t,channel=row.get('channel')))
        elif kind=='actor_closed' and g in primary:
            closed[g].append(dict(time_ms=t,reason=row.get('reason'),channel=row.get('channel'),event_line=event_count))
        elif kind=='export_group_received':
            path=row.get('export_group_path') or ''
            if (g==row.get('object_net_guid') and path.startswith('/Game/Characters/') and 'PostDeath' not in path and
                    path.rsplit('/',1)[-1].split('.')[0].endswith('_PC') and payload.get('PlayerState')):
                forward_states[g].add(payload['PlayerState'])
            if g==row.get('object_net_guid') and ('PlayerState' in path or 'CharacterState' in path):
                for name in ('SpawnedCharacter','PossessedCharacter'):
                    if name in payload:
                        fields[(g,name)].append(dict(time_ms=t,value=payload[name],event_line=event_count))
        elif kind=='rpc_received':
            name=row.get('function_name')
            if name=='ClientGamePhaseBegin' and g==d.get('phase_controller_actor_guid'):
                phases.append((t,payload.get('NewPhase')))
            elif name=='MulticastNotifyKilledEnemy':
                kills.append((t,payload.get('KillerCharacter'),payload.get('KilledCharacter')))
                rpc_rows.append(dict(time_ms=t,killer_guid=payload.get('KillerCharacter'),victim_guid=payload.get('KilledCharacter'),
                    actor_guid=g,event_line=event_count,packet_id=row.get('packet_id')))
            if name in ('MulticastNotifyDamage_Point','MulticastNotifyDamage_Base') and payload.get('DamageKilledTarget') is True:
                fatal_rows.append(dict(time_ms=t,victim_guid=g,event_line=event_count,packet_id=row.get('packet_id'),
                    kind='point' if name.endswith('_Point') else 'base',kill_credit_player_state=payload.get('KillCreditPlayerState'),
                    damager_player_state=payload.get('DamagerPlayerState'),regional_damage=payload.get('RegionalDamage'),
                    bone=payload.get('DamagedBone'),wall_penetration=bool(payload.get('IsWallPenetration'))))
    require(event_count==source['counts']['events'],'source event count evidence')
    require({g for g,rows in closed.items() if rows}==set(lifecycles),'source primary closures require explicit lifecycle records')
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
    if death_evidence:
        validate_death_bridge(d,mf,fields,forward_states,spawned,rpc_rows,fatal_rows,require)
    else:
        expected_kills=collections.Counter((k['time_ms'],k['killer_guid'],k['victim_guid']) for k in d['kills'])
        require(collections.Counter(kills)==expected_kills,'source kills unchanged by lifecycle availability')
    for g,(player,lifecycle) in lifecycles.items():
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
            after=[v for v in fields[(state,source_field)] if v['time_ms']>=at]
            require(bool(after) and all(type(v['value']) is int and v['value']==0 for v in after),'direct state zero clear evidence')
            require(lifecycle.get(output_field)==after[0],'direct state clear source record')
        require(not any(t>=at and g in (killer,victim) for t,killer,victim in kills),'source kill occurs after terminal destruction')
        require(not any(k['time_ms']>=at and g in (k['killer_guid'],k['victim_guid']) for k in d['kills']),
                'correlated death occurs after terminal destruction')
        require(all(kind!=1 or end<at for start,end,kind in player['pov_bands']),'camera available at/after destroyed close')
    movement={g:array.array('i') for g in lifecycles}
    if lifecycles:
        movement_path=source_path(mf['inputs']['movement'],require)
        movement_count=0
        for movement_count,row in enumerate(source_rows(movement_path),1):
            g=row['shooter_character_net_guid']
            if g not in movement:continue
            t=row['time_ms'];require(type(t) is int and t<=lifecycles[g][1]['destroyed_ms'],'source movement after destroyed close')
            movement[g].append(t)
        require(movement_count==source['counts']['movement'],'source movement count evidence')
    return movement

def main():
    ap=argparse.ArgumentParser();ap.add_argument('directory');a=ap.parse_args();root=pathlib.Path(a.directory);d=json.loads((root/'match-data.json').read_text());mf=json.loads((root/'manifest.json').read_text());gf=json.loads((root/'gunfire.json').read_text());checks=0
    def require(ok,label):
        nonlocal checks
        if not ok:raise ValueError(label)
        checks+=1
    for n,pin in mf['outputs'].items():require(sha(root/n)==pin['sha256'] and (root/n).stat().st_size==pin['bytes'],'pin '+n)
    require(d['schema']=='mvm-match-data-1' and gf['schema']=='mvm-gunfire-1' and d['source_replay_sha256']==gf['source_replay_sha256'],'schema/source identity')
    require(len(d['players'])==10 and [p['index'] for p in d['players']]==list(range(10)),'indexed roster')
    require(len(set(p['character_guid'] for p in d['players']))==10 and len(set(p['player_state_guid'] for p in d['players']))==10,'unique identities')
    require(d['recording_player_guid'] is None and not any(p['is_recording_player'] for p in d['players']) and not d['supported_segments'],'no inferred owner or first-person windows')
    require(all(p['team']=='?' and not p['team_inferred'] and p['team_source'].startswith('not decoded') for p in d['players']),'unknown teams explicit')
    require(all(r.get('winner_inferred') is None for r in d['rounds']),'unknown winners explicit')
    validate_rounds(d,require)
    lifecycle_movement=validate_source_evidence(d,mf,require)
    ec=collections.Counter(e['kind'] for e in d['events']);require(ec['Kill']==ec['Death']==len(d['kills']) and ec['RoundStart']==len(d['rounds']) and len(d['events'])==d['counts']['events'],'event counts')
    require(all(x['time_ms']<=y['time_ms'] for x,y in zip(d['events'],d['events'][1:])),'event time ordering')
    def alive(i,t):return any(x<=t<=y for x,y in d['players'][i]['alive'])
    for k in d['kills']:require(alive(k['victim'],k['time_ms']-1) and not alive(k['victim'],k['time_ms']),'fatal alive boundary')
    for p in d['players']:
        bands=p['pov_bands'];require(bands[0][0]==0 and bands[-1][1]==d['duration_ms'] and all(x<=y and kind in(0,1) and (i==0 or x==bands[i-1][1]+1 and kind!=bands[i-1][2]) for i,(x,y,kind) in enumerate(bands)),'camera bands tile duration')
        require(all(x<=y and (i==0 or x>p['alive'][i-1][1]) for i,(x,y) in enumerate(p['alive'])),'alive intervals ordered')
    starts=[r['start_ms'] for r in d['rounds']];counts=collections.Counter();total=0
    with (root/'player-tracks.bin').open('rb') as f:
        require(f.read(8)==b'MVMTRK1\0' and struct.unpack('<II',f.read(8))==(1,10),'binary header');directory=[struct.unpack('<iiq',f.read(16)) for _ in range(10)]
        for p,(guid,n,offset) in zip(d['players'],directory):
            require(guid==p['character_guid'] and n==p['track_samples'] and n>1 and offset>=176,'track directory');f.seek(offset);v={}
            for key,tp in [('t','i'),('tick','I'),('x','i'),('y','i'),('z','i'),('yaw','H'),('pitch','H'),('flags','B')]:v[key]=array.array(tp);v[key].fromfile(f,n)
            require(v['t'][0]==p['track_first_ms'] and v['t'][-1]==p['track_last_ms'] and v['flags'][0]&2,'track endpoints')
            require(all(x<y for x,y in zip(v['t'],v['t'][1:])),'strict movement time')
            lifecycle=p.get('actor_lifecycle')
            if lifecycle is not None:
                require(v['t']==lifecycle_movement[guid],'terminal source movement samples preserved without dropping or resampling')
                require(all(t<=lifecycle['destroyed_ms'] for t in v['t']),'terminal movement ends by destroyed close')
            for j in range(n):
                cut=j==0
                if j:
                    cut=(v['t'][j]-v['t'][j-1]>250 or v['tick'][j]<=v['tick'][j-1] or bisect.bisect_right(starts,v['t'][j])!=bisect.bisect_right(starts,v['t'][j-1]) or math.dist([v[k][j] for k in 'xyz'],[v[k][j-1] for k in 'xyz'])>100000)
                if lifecycle is not None and v['t'][j]==lifecycle['destroyed_ms']:cut=True
                if bool(v['flags'][j]&2)!=cut:raise ValueError('cut flag differs from recorded discontinuities')
                counts['cut_samples']+=cut
            checks+=n;total+=n
    require(total==d['counts']['track_samples']==mf['counts']['track_samples'],'track sample aggregate')
    require(gf['count']==len(gf['events'])==d['counts']['gunfire'] and len({s['effect_id'] for s in gf['events']})==len(gf['events']),'unique shot count')
    impacts=0
    for s in gf['events']:
        require(0<=s['t_ms']<=d['duration_ms'] and 0<=s['shooter']<10 and s['shooter_guid']==d['players'][s['shooter']]['character_guid'] and type(s['weapon_guid'])==int and s['weapon_guid']>0,'shot identity')
        require(1<=len(s['bullet_dirs'])<=32 and len(s['bullet_dirs'])==s['num_projectiles'] and all(abs(sum(x*x for x in direction)-1)<.002 for direction in s['bullet_dirs']),'shot unit vectors')
        for i in s['impacts']:require(abs(sum(x*x for x in i['normal'])-1)<.002 and i['damage']>=0 and i['along_ray_cm']>0 and 0<=i['perp_to_ray_cm']<=1.01,'linked impact validity');impacts+=1
    require(impacts==d['counts']['impacts'],'impact aggregate')
    report={'schema':'mvm-source-match-validation-1','checks':checks,'source_sha256':d['source_replay_sha256'],'counts':d['counts'],'cut_samples':counts['cut_samples'],'status':'passed','native_runtime_verified':False,'match_data_sha256':sha(root/'match-data.json'),'manifest_sha256':sha(root/'manifest.json')}
    print(json.dumps(report,indent=1))
if __name__=='__main__':main()
