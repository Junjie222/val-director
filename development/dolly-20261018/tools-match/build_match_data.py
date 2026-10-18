"""Builds the hash-pinned whole-match data of the owned 13.08 replay for the Dolly pass (stdlib only, read-only on every input).

Inputs (never modified): the audited parser export corrected-export/{events,movement}.ndjson + manifest.json, the owned .vrf
(plaintext Event chunks only; the key bytes are skipped unread and nothing is decrypted or decompressed) and owned-replay-clip.json
(its 16 source-gated POV+weapon windows and eye offset). Outputs: source-match/{match-data.json,player-tracks.bin,gunfire.json,manifest.json}.
Re-running gives identical bytes (no clocks, no randomness, fixed ordering).

It does NOT: decode or keep player names, account ids or the obfuscated player-information blob (PlayerState payloads are read only for
PossessedCharacter/SpawnedCharacter); invent motion; interpolate; or decide who is alive from movement rows (rows continue ~2.75 s after a
kill). Alive = round start (game phase 3) until the MulticastNotifyKilledEnemy time, plus a resurrection only when the player state
re-possesses the pawn mid-combat and a recorded characterUltimateUsed event corroborates it. Teams, agent display names and round winners are inferred and say so.
"""
import base64,bisect,collections,hashlib,json,math,os,struct,sys
TASK=r"C:\Users\USER\Documents\Codex\2026-10-13\task-5"
EXPORT=os.path.join(TASK,r"animation-gap-audit-20261015\corrected-export")
BUNDLE=os.path.join(TASK,r"ak-native-pass-20261016\build\bundle\playback-data")
OUT=os.path.join(TASK,r"dolly-pass-20261018\source-match")
REPLAY_SHA="a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c";CLIP_SHA="421f1333960131305191f255bb10fd3cfbc0d03a45b69ad5abe605814db78309"
RECORDING=1510;GAP_MS=250;TELEPORT_CM=1000  # largest non-teleport step recorded is 57.7 cm; the only larger ones are Iso's ultimate arena (about 760 m)
ULT_BURST_MS=3000  # one player's characterUltimateUsed events less than 3 s apart share one timeline marker (Jett #866: 4 within 0.516 s)
CODENAME={'Hunter':'Sova','Vampire':'Reyna','Wushu':'Jett','Smonk':'Clove','AggroBot':'Gekko','Sequoia':'Iso','Thorne':'Sage'}  # community codename knowledge (inferred); Iris unknown
COLORS={'A':[0xFFFF4655,0xFFFF7B5C,0xFFE0457B,0xFFFF9F43,0xFFC2405A],'B':[0xFF3FD7C6,0xFF4AA8FF,0xFF7BE07F,0xFFB28DFF,0xFF2FB7A3]}
def sha_file(p):
 h=hashlib.sha256()
 with open(p,'rb') as f:
  for b in iter(lambda:f.read(1<<22),b''):h.update(b)
 return h.hexdigest()
def dumps(o):return json.dumps(o,ensure_ascii=True,separators=(',',':'),sort_keys=False)
def need(c,msg):
 if not c:raise SystemExit('CHECK FAILED: '+msg)
def wrap(a):return ((a+180)%360+360)%360-180
# ---------- quantized vector decoding (UE5 WriteQuantizedVector layout, as in the parser's ArchiveVectorReaders) ----------
class Bits:
 def __init__(s,raw):s.b=base64.b64decode(raw['Data']);s.n=raw['BitCount'];s.i=0
 def bit(s):
  if s.i>=s.n:raise EOFError
  v=(s.b[s.i>>3]>>(s.i&7))&1;s.i+=1;return v
 def bits(s,k):
  v=0
  for j in range(k):v|=s.bit()<<j
  return v
 def serint(s,mx):
  v=0;m=1
  while v+m<mx and m:
   if s.bit():v|=m
   m<<=1
  return v
def qvec(raw,scale):
 b=Bits(raw);h=b.serint(128);n=h&63;extra=h>>6
 if n>0:
  sb=1<<(n-1);c=[((b.bits(n)^sb)-sb) for _ in range(3)]
  if extra:c=[x/scale for x in c]
 elif extra:c=[struct.unpack('<d',b.bits(64).to_bytes(8,'little'))[0] for _ in range(3)]
 else:c=[struct.unpack('<f',b.bits(32).to_bytes(4,'little'))[0] for _ in range(3)]
 need(b.i==b.n,'quantized vector consumed its bit count');return c
def nvec(raw):
 b=Bits(raw);c=[(b.serint(65536)-32768)/32767 for _ in range(3)];need(b.i==b.n,'normal consumed its bit count');return c
# ---------- .vrf plaintext Event chunks (type 3). Header strings/keys skipped; no decryption or decompression ----------
WORDS={'characterDeath':2,'characterUltimateUsed':1,'roundStarted':1,'switchTeams':1,'spikePlanted':0,'spikeDefused':0}
def vrf_events(path):
 ev=[];size=os.path.getsize(path)
 with open(path,'rb') as f:
  def n(fmt):return struct.unpack('<'+fmt,f.read(struct.calcsize('<'+fmt)))[0]
  def s():
   c=n('i');raw=f.read(abs(c)*(2 if c<0 else 1))
   return '' if c==0 else (raw[:-2].decode('utf-16-le') if c<0 else raw[:-1].decode('utf-8','replace'))
  need(n('I')==0x43F4EFDD and n('I')==7,'vrf magic/version');cnt=n('i');f.seek(20*cnt,1);dur=n('i');n('I');n('I');c=n('i');f.seek(abs(c)*(2 if c<0 else 1),1)  # friendly name skipped unread
  n('I');n('q');comp=n('I');enc=n('I');ks=n('i');f.seek(ks,1)  # key bytes skipped unread
  while f.tell()+8<=size:
   ct=n('I');cs=n('i');st=f.tell()
   if ct==3:
    s();g=s();m=s();t1=n('I');n('I');d=n('i');data=f.read(d);k=WORDS.get(g,0)
    words=list(struct.unpack_from('<%dI'%k,data,4)) if k else []
    ev.append({'time_ms':t1,'group':g,'metadata':m,'words':words})
   f.seek(st+cs)
 return dur,comp,enc,ev
def main():
 t_files={'events.ndjson':os.path.join(EXPORT,'events.ndjson'),'movement.ndjson':os.path.join(EXPORT,'movement.ndjson'),'manifest.json':os.path.join(EXPORT,'manifest.json'),'owned.vrf':os.path.join(BUNDLE,'owned.vrf'),'owned-replay-clip.json':os.path.join(BUNDLE,'owned-replay-clip.json')}
 inputs={}
 man=json.load(open(t_files['manifest.json'],encoding='utf-8'))
 need(man['source_sha256']==REPLAY_SHA and man['parse_status']=='completed' and man['schema_version']==8,'export manifest identity')
 duration=man['duration_ms']
 clip_sha=sha_file(t_files['owned-replay-clip.json']);need(clip_sha==CLIP_SHA,'owned-replay-clip.json hash')
 clip=json.load(open(t_files['owned-replay-clip.json'],encoding='utf-8-sig'))
 windows=[(w['StartMs'],w['EndMs']) for w in clip['SupportedSegments']];need(len(windows)==16 and clip['SourceActorGuid']==RECORDING,'clip windows')
 vrf_sha=sha_file(t_files['owned.vrf']);need(vrf_sha==REPLAY_SHA,'owned.vrf hash')
 vdur,vcomp,venc,vev=vrf_events(t_files['owned.vrf']);need(vdur==duration,'vrf duration')
 # ---------- one streaming pass over events.ndjson ----------
 spawned={};closed=collections.defaultdict(list);pc={};crouch=collections.defaultdict(list);ps_poss=collections.defaultdict(list);inv=collections.defaultdict(list)
 instig={};phases=[];kills_rpc=[];dmg_point=[];dmg_base=[];bomb=[];shots=[];shot_rpc={}
 RPCS=(b'"function_name":"ClientGamePhaseBegin"',b'"function_name":"MulticastNotifyKilledEnemy"',b'"function_name":"MulticastNotifyDamage_Point"',b'"function_name":"MulticastNotifyDamage_Base"',b'"function_name":"BombPlantedRPC"',b'"function_name":"BombDefusedRPC"',b'"function_name":"ReplayPlayContinuousEffectAtLocation"')
 h=hashlib.sha256();lines=0
 with open(t_files['events.ndjson'],'rb') as f:
  for line in f:
   h.update(line);lines+=1;head=line[:48]
   if head.startswith(b'{"type":"actor_spawned"'):
    r=json.loads(line);spawned[r['actor_net_guid']]={'t':r['time_ms'],'arch':r.get('archetype_path'),'cls':r.get('replication_class_path'),'loc':r.get('location')}
   elif head.startswith(b'{"type":"actor_closed"'):
    r=json.loads(line);closed[r['actor_net_guid']].append(r['time_ms'])
   elif head.startswith(b'{"type":"export_group_received"'):
    pre=line[:700]
    if b'_PC_C"' in pre and b'"is_actor":true' in pre:
     r=json.loads(line);p=r.get('payload') or {};g=r['actor_net_guid']
     if r['actor_net_guid']==r['object_net_guid']:
      d=pc.setdefault(g,{'path':r['export_group_path'],'ps':None,'ctrl':None})
      if d['ps'] is None and p.get('PlayerState'):d['ps']=p['PlayerState']
      if d['ctrl'] is None and p.get('Controller'):d['ctrl']=p['Controller']
      if 'CrouchHeld' in p:crouch[g].append((r['time_ms'],bool(p['CrouchHeld'])))
    elif b'Swiftplay_EoRCredits_PlayerState.Swiftplay_EoRCredits_PlayerState_C' in pre:
     r=json.loads(line);p=r.get('payload') or {}
     if 'PossessedCharacter' in p:ps_poss[r['actor_net_guid']].append((r['time_ms'],p['PossessedCharacter']))
    elif b'/Script/ShooterGame.AresInventory' in pre and b'NewCurrentEquippable' in line:
     r=json.loads(line);p=r.get('payload') or {}
     if p.get('NewCurrentEquippable'):inv[p.get('Character') or r['actor_net_guid']].append((r['time_ms'],p['NewCurrentEquippable']))
    elif b'"Instigator"' in line and b'"is_actor":true' in pre:
     r=json.loads(line);p=r.get('payload') or {}
     if p.get('Instigator') and r['actor_net_guid'] not in instig:instig[r['actor_net_guid']]=p['Instigator']
   elif head.startswith(b'{"type":"rpc_received"'):
    pre=line[:900];hit=next((k for k in RPCS if k in pre),None)
    if hit is None:continue
    r=json.loads(line);fn=r['function_name'];p=r.get('payload') or {}
    if fn=='ClientGamePhaseBegin':
     if r['actor_net_guid']==2:phases.append((r['time_ms'],p.get('NewPhase')))
    elif fn=='MulticastNotifyKilledEnemy':kills_rpc.append((r['time_ms'],r['actor_net_guid'],p))
    elif fn=='MulticastNotifyDamage_Point':dmg_point.append((r['time_ms'],r['actor_net_guid'],p))
    elif fn=='MulticastNotifyDamage_Base':dmg_base.append((r['time_ms'],r['actor_net_guid'],p))
    elif fn in('BombPlantedRPC','BombDefusedRPC'):bomb.append((r['time_ms'],fn,p))
    else:shot_rpc[(r['packet_id'],p.get('EffectId'))]=p
   elif head.startswith(b'{"type":"valorant_shot_received"'):
    r=json.loads(line);shots.append((r['time_ms'],r['packet_id'],r['shot']))
 inputs['events.ndjson']={'sha256':h.hexdigest(),'bytes':os.path.getsize(t_files['events.ndjson']),'lines':lines}
 need(lines==man['counts']['events'],'events line count')
 # ---------- players ----------
 chars=sorted(g for g,s in spawned.items() if s['t']==67 and (s['cls'] or '').startswith('/Game/Characters/') and (s['cls'] or '').endswith('_PC') and 'PostDeath' not in s['cls'])
 need(len(chars)==10 and RECORDING in chars,'10 player pawns at 67 ms');need(not any(closed.get(g) for g in chars),'player pawns never closed')
 ps_of={g:pc[g]['ps'] for g in chars};need(len(set(ps_of.values()))==10 and all(ps_of.values()),'one player state per pawn')
 for g in chars:need(ps_poss[ps_of[g]] and ps_poss[ps_of[g]][0][1]==g,'player state possesses its pawn first')
 team={g:('A' if spawned[g]['loc']['z']>900 else 'B') for g in chars};need(sum(1 for v in team.values() if v=='A')==5 and team[RECORDING]=='B','5v5 spawn split')
 order=sorted(chars,key=lambda g:(team[g],g));idx={g:i for i,g in enumerate(order)}
 ps2pawn={ps_of[g]:g for g in chars}
 # ---------- rounds from BaseReplayController game phases (phase meanings inferred from timing) ----------
 phases.sort()
 rounds=[];cur=None
 for t,ph in phases:
  if ph==3:cur={'number':len(rounds)+1,'start_ms':t,'combat_start_ms':None,'end_phase_ms':None};rounds.append(cur)
  elif ph==4 and cur and cur['combat_start_ms'] is None:cur['combat_start_ms']=t
  elif ph==5 and cur and cur['end_phase_ms'] is None:cur['end_phase_ms']=t
 need(len(rounds)==9 and all(r['combat_start_ms'] and r['end_phase_ms'] for r in rounds),'9 rounds with buy/combat/end phases')
 vround=[e for e in vev if e['group']=='roundStarted'];need([e['words'][0] for e in vround]==list(range(9)),'vrf roundStarted 0..8')
 for i,r in enumerate(rounds):r['end_ms']=(rounds[i+1]['start_ms']-1) if i+1<len(rounds) else duration
 side_switch=[t for t,ph in phases if ph==6];vswitch=[e['time_ms'] for e in vev if e['group']=='switchTeams']
 starts=[r['start_ms'] for r in rounds]
 def round_of(t):
  i=bisect.bisect_right(starts,t)-1;return rounds[i] if i>=0 else None
 # ---------- weapon names: the parser's own equippable name per class (from shots), else the class short name ----------
 cls_name={}
 for t,pk,s in shots:
  e=s.get('equippable')
  if e and e.get('class_path') and e.get('name'):cls_name.setdefault(e['class_path'].split('.')[0],e['name'])
 def equip(guid):
  sp=spawned.get(guid) or {};c=sp.get('cls') or ''
  if not c and sp.get('arch'):c=sp['arch'].replace('Default__','')
  if c in cls_name:return c,cls_name[c],'parser equippable name'
  return c,(c.split('/')[-1] or ('#%d'%guid)),'class short name'
 # ---------- kills: killer RPC + fatal damage RPC on the victim + vrf characterDeath ----------
 kills_rpc.sort(key=lambda k:k[0]);vdeath=[e for e in vev if e['group']=='characterDeath']
 need(len(kills_rpc)==70 and len(vdeath)==70,'70 kills in RPCs and vrf events')
 dmg_all=[(t,v,p,'point') for t,v,p in dmg_point]+[(t,v,p,'base') for t,v,p in dmg_base]
 kills=[]
 for i,(t,actor,p) in enumerate(kills_rpc):
  k,v=p['KillerCharacter'],p['KilledCharacter'];need(k==actor and k in idx and v in idx,'kill on killer pawn between players')
  m=sorted([d for d in dmg_all if d[1]==v and d[2].get('DamageKilledTarget') and abs(d[0]-t)<=50],key=lambda d:(abs(d[0]-t),d[3]!='point'))
  need(m,'fatal damage row for kill %d'%t);d=m[0][2];need(d.get('KillCreditPlayerState')==ps_of[k],'kill credit matches killer')
  wg=(d.get('EquippableUsed') or {}).get('NetGuid');wc,wn,ws=equip(wg) if wg else ('','unknown','none')
  ve=vdeath[i];need(ve['words']==[k,v] and 0<=t-ve['time_ms']<=50,'vrf characterDeath agrees pairwise')
  reg=(d.get('RegionalDamage') or '').replace('regional_damage__','')
  kills.append({'time_ms':t,'killer':idx[k],'victim':idx[v],'killer_guid':k,'victim_guid':v,'weapon':wn,'weapon_class':wc,'weapon_guid':wg,'weapon_name_source':ws,
   'headshot':reg=='headshot','regional':reg,'bone':d.get('DamagedBone'),'wallbang':bool(d.get('IsWallPenetration')),'multikill_level':p.get('MultikillLevel'),
   'round':round_of(t)['number'],'fatal_damage_rpc':m[0][3],'fatal_damage_dt_ms':m[0][0]-t,'vrf_character_death_ms':ve['time_ms']})
 need(all(team[x['killer_guid']]!=team[x['victim_guid']] for x in kills),'all kills cross-team (team inference holds)')
 # ---------- characterUltimateUsed events (vrf, raw; what each one marks is not decoded), resurrections (player-state re-possession mid-combat, corroborated by one) ----------
 ults=[(e['time_ms'],e['words'][0]) for e in vev if e['group']=='characterUltimateUsed'];need(len(ults)==14 and all(u[1] in idx for u in ults),'14 characterUltimateUsed events by players')
 res=collections.defaultdict(list)
 for g in chars:
  for kt in [x['time_ms'] for x in kills if x['victim_guid']==g]:
   R=round_of(kt);prev=None
   for t,val in ps_poss[ps_of[g]]:
    if kt<t<R['end_phase_ms'] and val==g and prev!=g:
     need(any(u[1]==g and abs(u[0]-t)<=1000 for u in ults),'resurrection at %d corroborated by a characterUltimateUsed event'%t);res[g].append(t);break
    prev=val
 # other-pawn possession (e.g. Gekko's Thrash, Clove's post-death form)
 poss={g:[] for g in chars}
 for g in chars:
  seq=ps_poss[ps_of[g]];cur=None
  for t,val in seq:
   if val!=g and cur is None:cur=(t,val)
   elif val==g and cur is not None:poss[g].append([cur[0],t-1,cur[1],(spawned.get(cur[1]) or {}).get('cls')]);cur=None
  if cur is not None:poss[g].append([cur[0],duration,cur[1],(spawned.get(cur[1]) or {}).get('cls')])
 # ---------- alive intervals (closed ms ranges) ----------
 alive={g:[] for g in chars}
 for R in rounds:
  for g in chars:
   s=R['start_ms']
   for kt in sorted(x['time_ms'] for x in kills if x['victim_guid']==g and R['start_ms']<=x['time_ms']<=R['end_ms']):
    if s is None:need(False,'kill while dead')
    alive[g].append([s,kt-1,'killed']);nx=[t for t in res[g] if kt<t<=R['end_ms']];s=nx[0] if nx else None
   if s is not None:alive[g].append([s,R['end_ms'],'survived' if R['number']<9 else 'match end'])
 def is_alive(g,t):
  for a,b,_ in alive[g]:
   if a<=t<=b:return True
  return False
 for x in kills:need(is_alive(x['victim_guid'],x['time_ms']-1) and not is_alive(x['victim_guid'],x['time_ms']),'victim alive until its kill')
 # ---------- movement ----------
 crouch_s={g:sorted(crouch[g]) for g in chars}
 tr={g:{'t':[],'tick':[],'x':[],'y':[],'z':[],'yaw':[],'pitch':[]} for g in chars}
 h=hashlib.sha256();mlines=0
 with open(t_files['movement.ndjson'],'rb') as f:
  for line in f:
   h.update(line);mlines+=1
   i=line.find(b'"shooter_character_net_guid":');j=line.find(b',',i);g=int(line[i+29:j])
   if g not in tr:continue
   r=json.loads(line);T=tr[g];p=r['position']
   need(r['yaw']==r['raw_yaw']*360/65536 and r['pitch']==r['raw_pitch']*360/65536,'yaw/pitch are the 16-bit raw angles')
   q=[round(p[k]*100) for k in 'xyz'];need(all(abs(q[n]-p[k]*100)<1e-6 for n,k in enumerate('xyz')),'positions are exact centimetre hundredths')
   need(not T['t'] or r['time_ms']>T['t'][-1],'strictly increasing time per player')
   T['t'].append(r['time_ms']);T['tick'].append(r['timestamp']);T['x'].append(q[0]);T['y'].append(q[1]);T['z'].append(q[2]);T['yaw'].append(r['raw_yaw']);T['pitch'].append(r['raw_pitch'])
 inputs['movement.ndjson']={'sha256':h.hexdigest(),'bytes':os.path.getsize(t_files['movement.ndjson']),'lines':mlines};need(mlines==man['counts']['movement'],'movement line count')
 # flags: bit0 CrouchHeld (latest recorded export at/before the sample), bit1 cut before (first, gap>250 ms, tick not advancing, round start crossed, teleport > 10 m)
 tele=[]
 for g in chars:
  T=tr[g];fl=[];cs=crouch_s[g];ct=[c[0] for c in cs];n=len(T['t'])
  for i in range(n):
   t=T['t'][i];k=bisect.bisect_right(ct,t)-1;c=1 if k>=0 and cs[k][1] else 0
   cut=i==0 or t-T['t'][i-1]>GAP_MS or T['tick'][i]<=T['tick'][i-1] or bisect.bisect_right(starts,T['t'][i-1])!=bisect.bisect_right(starts,t)
   if not cut and math.dist((T['x'][i],T['y'][i],T['z'][i]),(T['x'][i-1],T['y'][i-1],T['z'][i-1]))>TELEPORT_CM*100:cut=True;tele.append((g,t))
   fl.append(c|(2 if cut else 0))
  T['flags']=fl
 need(sorted(tele)==[(1204,521943),(1204,528170),(1646,521943),(1646,528273)],'only the 4 arena teleports exceed 10 m')
 # parity of the bundled POV clip with the recording player's movement rows
 T=tr[RECORDING];pos={t:i for i,t in enumerate(T['t'])};mism=0
 for s in clip['Samples']:
  i=pos.get(s['TimeMs'])
  if i is None or [T['x'][i]/100,T['y'][i]/100,T['z'][i]/100]!=s['PositionCm'] or T['yaw'][i]*360/65536!=s['Yaw'] or T['pitch'][i]*360/65536!=s['Pitch'] or T['tick'][i]!=s['ServerTick']:mism+=1
 need(mism==0,'every clip sample equals the movement row at its time')
 for a,b in windows:
  ia,ib=pos[a],pos[b];need(all(not (T['flags'][i]&2) for i in range(ia+1,ib+1)),'window has no cut');need(sum(1 for s in clip['Samples'] if a<=s['TimeMs']<=b)==ib-ia+1,'window holds every movement row')
 # ---------- POV bands (closed ms ranges tiling 0..duration) ----------
 def covered(g):
  T=tr[g];out=[]
  for i in range(1,len(T['t'])):
   if T['flags'][i]&2:continue
   a,b=T['t'][i-1],T['t'][i]
   if out and out[-1][1]==a:out[-1][1]=b
   else:out.append([a,b])
  return out
 def intersect(A,B):
  out=[];i=j=0
  while i<len(A) and j<len(B):
   a=max(A[i][0],B[j][0]);b=min(A[i][1],B[j][1])
   if a<=b:out.append([a,b])
   if A[i][1]<B[j][1]:i+=1
   else:j+=1
  return out
 def bands_for(g):
  cam=intersect(covered(g),[[a,b] for a,b,_ in alive[g]]);weap=[[a,b] for a,b in windows] if g==RECORDING else []
  for a,b in weap:need(any(x<=a and b<=y for x,y in cam),'weapon window inside alive+covered camera span')
  ev=sorted(set([0,duration+1]+[a for a,b in cam]+[b+1 for a,b in cam]+[a for a,b in weap]+[b+1 for a,b in weap]))
  out=[]
  for s,e in zip(ev,ev[1:]):
   kind=2 if any(a<=s and e-1<=b for a,b in weap) else 1 if any(a<=s and e-1<=b for a,b in cam) else 0
   if out and out[-1][2]==kind:out[-1][1]=e-1
   else:out.append([s,e-1,kind])
  return out
 bands={g:bands_for(g) for g in chars}
 need([[a,b] for a,b,k in bands[RECORDING] if k==2]==[[a,b] for a,b in windows],'recording-player weapon bands equal the 16 windows')
 # ---------- equipment timeline (AresInventory NewCurrentEquippable value changes) ----------
 equipment={}
 for g in chars:
  seq=[];last=None
  for t,eg in sorted(inv[g]):
   if eg==last:continue
   c,nm,src=equip(eg);seq.append([t,eg,nm]);last=eg
  equipment[g]=seq
 # ---------- gunfire ----------
 gun=[];nongun=0
 dp=collections.defaultdict(list)
 for t,v,p in dmg_point:dp[(t,p.get('DamagerPlayerState'))].append((v,p))
 used=set()
 for t,pk,s in sorted(shots,key=lambda x:(x[0],x[2]['effect_id'])):
  fps=s.get('firing_player_state')
  if fps is None:nongun+=1;continue
  need(fps in ps2pawn,'shooter player state is a player');g=ps2pawn[fps];rp=shot_rpc.get((pk,s['effect_id']))
  ctx=None
  if rp:
   for o in rp.get('ObjectValues') or []:
    if ((o.get('Name') or {}).get('TagName'))=='FXC.EffectContext':ctx=o.get('Object')
  need(ctx==g,'FXC.EffectContext names the same pawn as the firing player state')
  e=s.get('equippable') or {};L=[s['location'][k] for k in 'xyz'];dirs=[[v['x'],v['y'],v['z']] for v in s['attack_vectors']]
  imp=[]
  for n,(v,p) in enumerate(dp.get((t,fps),[])):
   if (t,fps,n) in used:continue
   I=qvec(p['DamageImpactLocation'],1);O=qvec(p['DamageOrigin'],100);N=nvec(p['DamageImpactNormal'])
   best=None
   for d in dirs:
    w=[I[k]-L[k] for k in range(3)];a=sum(w[k]*d[k] for k in range(3));perp=math.dist(I,[L[k]+d[k]*a for k in range(3)])
    if best is None or perp<best[0]:best=(perp,a)
   if best is None or best[0]>1.0:continue
   used.add((t,fps,n));need(math.dist(O,L)<=0.02,'damage origin equals shot origin')
   imp.append({'point_cm':I,'normal':[round(c,6) for c in N],'victim_guid':v,'victim_player':idx.get(v,-1),'victim_class':(spawned.get(v) or {}).get('cls'),'bone':p.get('DamagedBone'),
    'regional':(p.get('RegionalDamage') or '').replace('regional_damage__',''),'damage':p.get('DamageDealt'),'killed':bool(p.get('DamageKilledTarget')),'wall_penetration':bool(p.get('IsWallPenetration')),
    'along_ray_cm':round(best[1],3),'perp_to_ray_cm':round(best[0],4)})
  gun.append({'t_ms':t,'effect_id':s['effect_id'],'shooter':idx[g],'shooter_guid':g,'shooter_player_state':fps,'weapon_guid':e.get('net_guid'),'weapon':e.get('name'),'weapon_class':e.get('class_path'),
   'fire_mode':s.get('fire_mode'),'ammo_after':s.get('ammo_remaining'),'num_projectiles':s.get('num_projectiles'),'burst_index':s.get('burst_shot_number'),'tracer_option':s.get('tracer_option'),
   'origin_cm':L,'aim_rot_deg':{'pitch':s['rotation']['pitch'],'yaw':s['rotation']['yaw']},'bullet_dirs':dirs,'impacts':imp})
 need(len(gun)==1265 and nongun==172,'1265 gunfire + 172 non-gun effects');need(len(used)==len(dmg_point)==262,'every point-damage row links to one shot ray')
 shot_times={g:[x['t_ms'] for x in gun if x['shooter_guid']==g] for g in chars}
 # ---------- events ----------
 def short(g):return '%s #%d'%(CODENAME.get(agent_code(g),agent_code(g)),g)
 def agent_code(g):return spawned[g]['cls'].split('/')[3]
 def mark(label,*gs):return label+(' [agent names inferred]' if any(agent_code(g) in CODENAME for g in gs) else '')  # display names are community knowledge, never decoded
 events=[]
 for R in rounds:events.append({'time_ms':R['start_ms'],'kind':'RoundStart','player':-1,'other_player':-1,'label':'Round %d start (buy phase, inferred)'%R['number']})
 for x in kills:
  tag=x['weapon']+(', headshot' if x['headshot'] else '')+(', wallbang' if x['wallbang'] else '')
  events.append({'time_ms':x['time_ms'],'kind':'Kill','player':x['killer'],'other_player':x['victim'],'label':mark('%s killed %s (%s)'%(short(x['killer_guid']),short(x['victim_guid']),tag),x['killer_guid'],x['victim_guid'])})
  events.append({'time_ms':x['time_ms'],'kind':'Death','player':x['victim'],'other_player':x['killer'],'label':mark('%s killed by %s (%s)'%(short(x['victim_guid']),short(x['killer_guid']),tag),x['killer_guid'],x['victim_guid'])})
 vplant=[e['time_ms'] for e in vev if e['group']=='spikePlanted'];vdef=[e['time_ms'] for e in vev if e['group']=='spikeDefused']
 plants=[];defuses=[]
 for t,fn,p in sorted(bomb,key=lambda b:b[0]):
  if fn=='BombPlantedRPC':
   who=p['BombPlanter'];owner=who if who in idx else instig.get(who);need(owner in idx,'planter resolves to a player')
   lab='Spike planted by %s'%short(owner)+('' if who==owner else " (via its Wingman pawn #%d)"%who)
   events.append({'time_ms':t,'kind':'SpikePlant','player':idx[owner],'other_player':-1,'label':mark(lab,owner)});plants.append({'time_ms':t,'planter_guid':who,'player':idx[owner],'location_cm':[p['PlantLocation'][k] for k in 'xyz'],'plant_site_field':p.get('PlantSite')})
  else:
   who=p['DefusingCharacter'];need(who in idx,'defuser is a player');events.append({'time_ms':t,'kind':'SpikeDefuse','player':idx[who],'other_player':-1,'label':mark('Spike defused by %s'%short(who),who)});defuses.append({'time_ms':t,'player':idx[who]})
 need(len(plants)==7 and len(defuses)==1 and len(vplant)==7 and len(vdef)==1,'7 plants and 1 defuse')
 # raw events stay one per recorded characterUltimateUsed; one player's events < ULT_BURST_MS apart share one timeline marker (timeline_marker/timeline_label)
 ugroups=[];ulast={}
 for t,g in sorted(ults):
  G=ulast.get(g)
  if G is not None and t-G[-1]<ULT_BURST_MS:G.append(t)
  else:G=[t];ugroups.append((g,G));ulast[g]=G
 for g,G in ugroups:
  n=len(G);span=(G[-1]-G[0])/1000
  for k,t in enumerate(G):
   e={'time_ms':t,'kind':'Ultimate','player':idx[g],'other_player':-1,'label':mark('Ultimate event by %s (recorded characterUltimateUsed%s)'%(short(g),'' if n==1 else ', %d of %d within %.3f s'%(k+1,n,span)),g),'source':'vrf characterUltimateUsed','timeline_marker':k==0}
   if k==0 and n>1:e['timeline_label']=mark('%d ultimate events by %s (recorded characterUltimateUsed x%d within %.3f s)'%(n,short(g),n,span),g)
   events.append(e)
 need(len(ugroups)==11 and [len(G) for g,G in ugroups if len(G)>1]==[4],'14 characterUltimateUsed events give 11 timeline markers (one burst of 4)')
 KO={'RoundStart':0,'SpikePlant':1,'SpikeDefuse':2,'Ultimate':3,'Kill':4,'Death':5}
 events.sort(key=lambda e:(e['time_ms'],KO[e['kind']],e['player']))
 # ---------- round winners (inferred from eliminations + defuse; RoundResults not decoded) ----------
 for R in rounds:
  ks=[x for x in kills if R['start_ms']<=x['time_ms']<=R['end_ms']];dA={x['victim_guid'] for x in ks if team[x['victim_guid']]=='A'};dB={x['victim_guid'] for x in ks if team[x['victim_guid']]=='B'}
  de=[d for d in defuses if R['start_ms']<=d['time_ms']<=R['end_ms']];att='A' if R['number']<=4 else 'B'
  R['attacking_team_inferred']=att
  if de:R['winner_inferred']='A' if att=='B' else 'B';R['win_reason_inferred']='defuse'
  elif len(dA)==5 and len(dB)<5:R['winner_inferred']='B';R['win_reason_inferred']='elimination'
  elif len(dB)==5 and len(dA)<5:R['winner_inferred']='A';R['win_reason_inferred']='elimination'
  else:R['winner_inferred']=None;R['win_reason_inferred']='unknown'
  R['side_switch_after']=any(R['end_phase_ms']<=t<=R['end_ms'] for t in side_switch)
 # ---------- player-tracks.bin (struct-of-arrays per player, little-endian) ----------
 HEAD=16+16*10;blob=bytearray(HEAD);dirent=[]
 for g in order:
  T=tr[g];n=len(T['t']);off=len(blob)
  blob+=struct.pack('<%di'%n,*T['t'])+struct.pack('<%dI'%n,*T['tick'])+struct.pack('<%di'%n,*T['x'])+struct.pack('<%di'%n,*T['y'])+struct.pack('<%di'%n,*T['z'])
  blob+=struct.pack('<%dH'%n,*T['yaw'])+struct.pack('<%dH'%n,*T['pitch'])+bytes(T['flags'])
  while len(blob)%8:blob.append(0)
  dirent.append((g,n,off))
 struct.pack_into('<8sII',blob,0,b'MVMTRK1\x00',1,10)
 for i,(g,n,off) in enumerate(dirent):struct.pack_into('<iiq',blob,16+16*i,g,n,off)
 layout={'file':'player-tracks.bin','endianness':'little','header':'char[8] magic "MVMTRK1\\0"; uint32 version=1; uint32 player_count=10; then per player (index order) int32 character_guid, int32 sample_count, int64 byte_offset',
  'block':'per player, arrays of sample_count in this order: int32 time_ms; uint32 server_tick (movement "timestamp"); int32 x, y, z in 1/100 cm (UE left-handed Z-up, capsule-centre root); uint16 raw_yaw; uint16 raw_pitch (degrees = raw*360/65536, exactly the parser yaw/pitch); uint8 flags; zero padding to 8 bytes',
  'flags':{'bit0':'CrouchHeld input flag (latest recorded *_PC_C CrouchHeld export at or before the sample; recorded input, not a stance)','bit1':'cut before this sample (derived: first sample, gap > 250 ms, server tick not advancing, a round start crossed, or a teleport of more than 10 m from the previous sample); never interpolate across it'},
  'omitted':'velocity, movement_state/mode_flags (always 0) and the other parser fields; speed is derivable from positions'}
 # ---------- match-data.json ----------
 players=[]
 for i,g in enumerate(order):
  code=agent_code(g);name=CODENAME.get(code,code);t=team[g]
  players.append({'index':i,'character_guid':g,'player_state_guid':ps_of[g],'controller_guid':pc[g]['ctrl'],'class_path':spawned[g]['cls'],'agent_codename':code,'agent_name':name,
   'agent_name_inferred':code in CODENAME,'agent_name_source':'community codename knowledge (not decoded)' if code in CODENAME else 'codename only (display name not found offline)',
   'team':t,'team_inferred':True,'is_recording_player':g==RECORDING,'color_argb':COLORS[t][[x for x in order if team[x]==t].index(g)],
   'label':'%s \u00b7 %s \u00b7 #%d'%(name,t,g),'spawn_location_cm':[spawned[g]['loc'][k] for k in 'xyz'],
   'kills':sum(1 for x in kills if x['killer_guid']==g),'deaths':sum(1 for x in kills if x['victim_guid']==g),
   'track_samples':len(tr[g]['t']),'track_first_ms':tr[g]['t'][0],'track_last_ms':tr[g]['t'][-1],
   'alive':[[a,b] for a,b,_ in alive[g]],'alive_ends_by':[e for _,_,e in alive[g]],'resurrections_ms':res[g],'possessing_other_pawn':poss[g],
   'pov_bands':bands[g],'crouch_held_toggles':[[t2,1 if v else 0] for t2,v in crouch_s[g]],'equipment':equipment[g],'shot_times_ms':shot_times[g]})
 doc={'schema':'mvm-match-data-1','source_replay_sha256':REPLAY_SHA,'replay_build':man['replay_build'],'parser_version':man['parser_version'],'parser_schema_version':man['schema_version'],
  'duration_ms':duration,'recording_player_guid':RECORDING,'recording_player_basis':'project evidence: owned-replay-clip.json SourceActorGuid 1510 / SourcePlayerStateGuid 146 and the earlier matched screenshot; no decoded field marks the replay owner (inferred)',
  'eye_offset_cm':clip['EyeOffsetCm'],'pov_horizontal_fov':clip['HorizontalFov'],
  'coordinates':'UE left-handed Z-up centimetres, capsule-centre root. Native (app) = (x, -y, z); native yaw = wrap(90 + yaw); POV camera = native root + eye_offset_cm in Z (the same convention as ReplayClip)',
  'alive_rule':'closed ms ranges: round start (game phase 3) to kill time - 1; a resurrection restarts it only when the player state re-possesses the pawn during combat and a recorded characterUltimateUsed event corroborates it. Movement rows do NOT imply alive (they continue ~2.75 s after a kill).',
  'pov_band_rule':'closed ms ranges tiling 0..duration_ms. kind 2 = POV camera + rebuilt weapon (recording player only; exactly the 16 owned-replay-clip windows); 1 = POV camera only (alive and consecutive movement samples without a cut); 0 = no POV (dead, between rounds or no samples).',
  'notes':['Player names, account ids and the obfuscated player-information blob are not decoded or stored; players are labelled by agent, team and pawn net guid.',
   'Teams are inferred from spawn side (z > 900 = A) and agree with a conflict-free split of all 70 kills. Agent display names are community codename knowledge; codename Iris has no known display name offline.',
   'Round phase meanings (3 buy, 4 combat, 5 round end, 6 side switch) are inferred from timing. Round winners are inferred from eliminations and the defuse (RoundResults not decoded).',
   'Kill times are MulticastNotifyKilledEnemy RPC times; the replay Event chunk characterDeath is 8-17 ms earlier. Weapon names are the parser equippable names.',
   'Equipment = AresInventory NewCurrentEquippable changes (recorded); cosmetics/skins are not resolved.',
   'Event labels end with "[agent names inferred]" when they use a community display name; player labels do not, so the UI must show the agent_name_inferred / team_inferred flags beside them.',
   'Ultimate events are the 14 raw replay Event-chunk characterUltimateUsed entries, not decoded ultimate activations: what each one marks is not decoded (Jett #866 has 4 within 0.516 s, so they are likely not one per activation). One player\'s events less than 3 s apart share one timeline marker: only the first has timeline_marker=true and its timeline_label counts them (11 markers).'],
  'supported_segments':[[a,b] for a,b in windows],
  'rounds':rounds,'players':players,'kills':kills,'events':events,'spike_plants':plants,'spike_defuses':defuses,
  'side_switch_phase_ms':side_switch,'vrf_switch_teams_ms':vswitch,'player_tracks':layout,
  'counts':{'players':10,'rounds':len(rounds),'kills':len(kills),'events':len(events),'gunfire':len(gun),'non_gun_effects':nongun,'impacts':sum(len(x['impacts']) for x in gun),'ultimate_events_raw':len(ults),'ultimate_timeline_markers':len(ugroups),'track_samples':sum(len(tr[g]['t']) for g in chars)}}
 gdoc={'schema':'mvm-gunfire-1','source_replay_sha256':REPLAY_SHA,'parser_version':man['parser_version'],
  'coordinates':'UE left-handed Z-up cm (native = x,-y,z). origin_cm = recorded firing origin (== decoded DamageOrigin; eye height above the capsule-centre root, about 76 cm standing / 58 crouched); the muzzle is NOT recorded',
  'fields':{'bullet_dirs':'recorded unit attack vectors (spread/recoil included)','aim_rot_deg':'recorded view rotation (FRotator degrees, pitch 0..360)','impacts':'decoded MulticastNotifyDamage_Point rows (UE5 quantized vectors) linked by damager player state, same ms and ray distance <= 1 cm; misses and world-surface hits have no recorded end point'},
  'count':len(gun),'non_gun_effects':nongun,'events':gun}
 os.makedirs(OUT,exist_ok=True)
 files={'match-data.json':(dumps(doc)+'\n').encode('ascii'),'player-tracks.bin':bytes(blob),'gunfire.json':(dumps(gdoc)+'\n').encode('ascii')}
 for k in ('manifest.json','owned.vrf','owned-replay-clip.json'):inputs[k]={'sha256':sha_file(t_files[k]),'bytes':os.path.getsize(t_files[k])}
 mf={'schema':'mvm-source-match-manifest-1','builder':'tools-match/build_match_data.py','builder_sha256':sha_file(os.path.abspath(__file__)),'parser_version':man['parser_version'],'parser_schema_version':man['schema_version'],
  'inputs':{k:dict(v,path=t_files[k]) for k,v in inputs.items()},'outputs':{k:{'sha256':hashlib.sha256(v).hexdigest(),'bytes':len(v)} for k,v in files.items()},
  'checks':['10 player pawns spawn at 67 ms, never close, one player state each','9 rounds from phase 3 begins = vrf roundStarted 0..8','70 kills: killer RPC + fatal damage row (credit = killer) + vrf characterDeath pairwise, all cross-team',
   'every victim alive until its kill','14 raw characterUltimateUsed events (11 timeline markers); resurrections corroborated by one','movement yaw/pitch exactly raw*360/65536; positions exact 1/100 cm','all 22420 clip samples equal movement rows; windows hold every row and no cut',
   'recording-player weapon bands == the 16 windows; each window inside alive+covered camera','teleports > 10 m (4: Iso ultimate arena entry/exit for 1204 and 1646) are cuts','1265 gunfire / 172 non-gun; EffectContext == firing player state pawn; 262 impacts within 1 cm of a recorded ray; damage origin == shot origin','7 plants, 1 defuse'],
  'counts':doc['counts']}
 files['manifest.json']=(json.dumps(mf,ensure_ascii=True,indent=1)+'\n').encode('ascii')
 for k,v in files.items():
  with open(os.path.join(OUT,k),'wb') as f:f.write(v)
 for g in order:
  b=bands[g];print(g,team[g],'alive_s',round(sum(y-x+1 for x,y,_ in alive[g])/1000,3),'bands_s',{k:round(sum(y-x+1 for x,y,kk in b if kk==k)/1000,3) for k in (0,1,2)},'n_bands',len(b),'res',res[g],'poss',poss[g][:3],'equip',len(equipment[g]),'crouch',len(crouch_s[g]),'shots',len(shot_times[g]))
 print('kill weapons',collections.Counter(x['weapon'] for x in kills).most_common())
 print(json.dumps({k:{'sha256':hashlib.sha256(v).hexdigest(),'bytes':len(v)} for k,v in files.items()},indent=1));print(json.dumps(doc['counts']))
if __name__=='__main__':main()
