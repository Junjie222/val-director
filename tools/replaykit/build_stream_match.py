"""Build generic Studio match data from schema 8 or 9 NDJSON (plain or gzip).

Read-only inputs; no native application/GPU required. Streams are never expanded.
Roster identity, movement, damage, shots and inventory come from decoded fields.
Teams, sides, round winners and the score are written with their source: recorded,
inferred from round starts, spike and kills, or unknown. Replay owner, bones, cosmetics
and first-person weapon animation are never inferred. Missing channels remain explicitly absent.
"""
# Embedded Python does not add a script directory to its isolated search path.
import sys as _sys
from pathlib import Path as _Path
_sys.path.insert(0, str(_Path(__file__).resolve().parent))

import argparse, array, base64, bisect, collections, ctypes, gzip, hashlib, itertools
import json, math, os, pathlib, re, struct, sys, time, zlib

MAX_LINE = 16 << 20
MEMORY_LIMIT = 350 << 20
GAP_MS = 250
TELEPORT_CM = 1000
ULT_BURST_MS = 3000
ENOUGH_DEATHS = 10
SAME_DEATH_MS = 50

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

def compile_needles(needles):
    if needles is None: return None
    if isinstance(needles, re.Pattern): return needles
    return re.compile(b'|'.join(re.escape(n) for n in needles))

MATCH_EVENT_NEEDLES_RE = compile_needles((
    b'"actor_spawned"', b'"actor_closed"', b'"valorant_shot_received"',
    b'"PlayerState"', b'"Controller"', b'"CrouchHeld"',
    b'"PossessedCharacter"', b'"SpawnedCharacter"',
    b'CurrentEquippable', b'"Instigator"',
    b'CombatReport', b'"AssignedTeamState"', b'"Subject"', b'"RoundResults"', b'BaseTeamState',
    b'"ClientGamePhaseBegin"', b'"MulticastNotifyKilledEnemy"',
    b'"MulticastNotifyDamage_Point"', b'"MulticastNotifyDamage_Base"',
    b'"BombPlantedRPC"', b'"BombDefusedRPC"',
    b'"BombPickedUpRPC"', b'"BombPlantStartRPC"', b'"BombDefuseStartRPC"',
    b'"ReplayPlayContinuousEffectAtLocation"', b'"MulticastSectionLifeChange"',
))

_MATCH_EXPORT_RE = compile_needles((
    b'"PlayerState"', b'"Controller"', b'"CrouchHeld"',
    b'"PossessedCharacter"', b'"SpawnedCharacter"',
    b'CurrentEquippable', b'"Instigator"',
    b'CombatReport', b'"AssignedTeamState"', b'"Subject"', b'"RoundResults"', b'BaseTeamState',
))
_MATCH_RPC_RE = compile_needles((
    b'"ClientGamePhaseBegin"', b'"MulticastNotifyKilledEnemy"',
    b'"MulticastNotifyDamage_Point"', b'"MulticastNotifyDamage_Base"',
    b'"BombPlantedRPC"', b'"BombDefusedRPC"',
    b'"BombPickedUpRPC"', b'"BombPlantStartRPC"', b'"BombDefuseStartRPC"',
    b'"ReplayPlayContinuousEffectAtLocation"', b'"MulticastSectionLifeChange"',
))

_REMOTE_MOVE_RPC = b'"ReplaysClientReceiveRemoteCharacterUpdates'

MOVEMENT_LINE_RE = re.compile(
    rb'\A\{"type":"remote_character_movement","time_ms":(-?\d+),"shooter_character_net_guid":(-?\d+),'
    rb'"position":\{"x":(-?\d+(?:\.\d+)?),"y":(-?\d+(?:\.\d+)?),"z":(-?\d+(?:\.\d+)?)\},'
    rb'"yaw":(-?\d+(?:\.\d+)?),"pitch":(-?\d+(?:\.\d+)?),'
    rb'"timestamp":(\d+),"raw_yaw":(\d+),"raw_pitch":(\d+)\}\r?\n?\Z'
)


def iter_ndjson_chunks(path, stats, budget=None, max_bytes=None, max_line=MAX_LINE):
    """Stream chunks of raw NDJSON lines from plain or .gz files using 1 MiB chunked zlib decompression,
    computing both file SHA-256 and uncompressed SHA-256 in a single pass. Yields (start_line_1based, lines_list)."""
    path = pathlib.Path(path)
    is_gz = path.suffix == '.gz'
    file_h = hashlib.sha256()
    uncomp_h = hashlib.sha256()
    stats.update(lines=0, bytes=0, path=str(path), compressed=is_gz)
    line_count = 0
    total_bytes = 0
    max_observed = 0
    carry = b''
    read_size = 1 << 20
    check_budget = budget.check if budget is not None else None

    def process(data):
        nonlocal carry, line_count, total_bytes, max_observed
        uncomp_h.update(data)
        total_bytes += len(data)
        if max_bytes is not None and total_bytes > max_bytes:
            raise ValueError(path.name + ' exceeds bounded stream byte limit')
        buf = carry + data if carry else data
        parts = buf.splitlines(True)
        stats['bytes'] = total_bytes
        if parts and not parts[-1].endswith(b'\n'):
            carry = parts.pop()
            cl = len(carry)
            if cl > max_line:
                raise ValueError('NDJSON line byte limit exceeded')
            if cl > max_observed:
                max_observed = cl
        else:
            carry = b''
        if parts:
            if max_line < MAX_LINE or len(buf) > max_line:
                for line in parts:
                    ll = len(line)
                    if ll > max_line:
                        raise ValueError('NDJSON line byte limit exceeded')
                    if ll > max_observed:
                        max_observed = ll
            else:
                if len(buf) > max_observed:
                    max_observed = max(max_observed, max(map(len, parts)))
            start_line = line_count + 1
            line_count += len(parts)
            stats['lines'] = line_count
            if check_budget is not None:
                check_budget()
            return start_line, parts
        return None

    with open(path, 'rb') as f:
        if is_gz:
            dec = zlib.decompressobj(16 + zlib.MAX_WBITS)
            while True:
                raw = f.read(read_size)
                if not raw:
                    break
                file_h.update(raw)
                chunk = dec.decompress(raw)
                if chunk:
                    out = process(chunk)
                    if out is not None:
                        yield out
                while dec.eof and dec.unused_data:
                    rest = dec.unused_data
                    dec = zlib.decompressobj(16 + zlib.MAX_WBITS)
                    chunk = dec.decompress(rest)
                    if chunk:
                        out = process(chunk)
                        if out is not None:
                            yield out
            tail = dec.flush()
            if tail:
                out = process(tail)
                if out is not None:
                    yield out
        else:
            while True:
                raw = f.read(read_size)
                if not raw:
                    break
                file_h.update(raw)
                out = process(raw)
                if out is not None:
                    yield out

    if carry:
        cl = len(carry)
        if cl > max_line:
            raise ValueError('NDJSON line byte limit exceeded')
        if cl > max_observed:
            max_observed = cl
        start_line = line_count + 1
        line_count += 1
        stats['lines'] = line_count
        stats['bytes'] = total_bytes
        if check_budget is not None:
            check_budget()
        yield start_line, [carry]

    stats.update(
        lines=line_count,
        bytes=total_bytes,
        max_observed_line=max_observed,
        uncompressed_sha256=uncomp_h.hexdigest(),
        sha256=file_h.hexdigest(),
        file_bytes=path.stat().st_size,
        completed=True,
    )


def iter_ndjson_lines(path, stats, budget=None, max_bytes=None, max_line=MAX_LINE):
    """Stream raw NDJSON lines from plain or .gz files using chunked zlib decompression."""
    for start_line, parts in iter_ndjson_chunks(path, stats, budget, max_bytes=max_bytes, max_line=max_line):
        ln = start_line
        for line in parts:
            stats['lines'] = ln
            ln += 1
            yield line


def iter_event_lines(path, stats, budget=None, max_bytes=None, max_line=MAX_LINE):
    """Yield (orig_line_1based, raw_line) for all non-remote-character-update event lines.

    When MVM_COMPACT_EVENTS points to a verified same-attempt compact stream produced by
    build_stream_match.py, reads the ~16x smaller uncompressed file directly instead of
    re-decompressing and re-hashing 2+ GB of gzipped events in every downstream reducer.
    Falls back transparently to full streaming decompression of `path` otherwise.
    """
    path = pathlib.Path(path)
    compact_env = os.environ.get('MVM_COMPACT_EVENTS')
    if not compact_env:
        tmp_dir = os.environ.get('TEMP') or os.environ.get('TMP')
        if tmp_dir:
            cand = pathlib.Path(tmp_dir) / 'events-compact.ndjson'
            if cand.is_file():
                compact_env = str(cand)
    if compact_env:
        cp = pathlib.Path(compact_env)
        mp = cp.with_suffix(cp.suffix + '.json')
        if cp.is_file() and mp.is_file():
            try:
                meta = json.loads(mp.read_bytes())
                st = path.stat()
                if (meta.get('source_path') == str(path.resolve()) and
                        meta.get('file_bytes') == st.st_size and
                        meta.get('mtime_ns') == st.st_mtime_ns and
                        meta.get('completed') is True):
                    if max_bytes is not None and meta['bytes'] > max_bytes:
                        raise ValueError(path.name + ' exceeds bounded stream byte limit')
                    if meta.get('max_observed_line', 0) > max_line:
                        raise ValueError('NDJSON line byte limit exceeded')
                    check_budget = budget.check if budget is not None else None
                    carry = b''
                    stats.update(lines=0, bytes=meta['bytes'], path=str(path), compressed=meta['compressed'])
                    with open(cp, 'rb') as f:
                        while True:
                            raw = f.read(1 << 20)
                            if not raw:
                                break
                            buf = carry + raw if carry else raw
                            parts = buf.splitlines(True)
                            if parts and not parts[-1].endswith(b'\n'):
                                carry = parts.pop()
                            else:
                                carry = b''
                            if check_budget is not None:
                                check_budget()
                            for entry in parts:
                                tab = entry.find(b'\t')
                                ln = int(entry[:tab])
                                stats['lines'] = ln
                                yield ln, entry[tab + 1:]
                    if carry:
                        tab = carry.find(b'\t')
                        ln = int(carry[:tab])
                        stats['lines'] = ln
                        yield ln, carry[tab + 1:]
                    stats.update(
                        lines=meta['lines'],
                        bytes=meta['bytes'],
                        skipped_remote_move_count=meta.get('skipped_remote_move_count', 0),
                        uncompressed_sha256=meta['uncompressed_sha256'],
                        sha256=meta['sha256'],
                        file_bytes=meta['file_bytes'],
                        completed=True,
                    )
                    return
            except ValueError:
                raise
            except OSError:
                pass
    skipped_remote = 0
    for start_line, parts in iter_ndjson_chunks(path, stats, budget, max_bytes=max_bytes, max_line=max_line):
        ln = start_line
        for line in parts:
            if _REMOTE_MOVE_RPC not in line[:320]:
                stats['lines'] = ln
                yield ln, line
            else:
                skipped_remote += 1
            ln += 1
    stats['skipped_remote_move_count'] = skipped_remote
    stats['lines'] = stats.get('lines', 0)


def stream(path,stats,budget,needles=None):
    matcher=compile_needles(needles).search if needles is not None else None
    if isinstance(needles, re.Pattern):
        skip_remote_move = b'ReplaysClient' not in needles.pattern
    elif isinstance(needles, (tuple, list)):
        skip_remote_move = not any(b'ReplaysClient' in n for n in needles)
    else:
        skip_remote_move = matcher is not None
    for start_line, parts in iter_ndjson_chunks(path, stats, budget):
        ln = start_line
        for line in parts:
            if skip_remote_move and _REMOTE_MOVE_RPC in line[:320]:
                ln += 1
                continue
            if matcher is not None and matcher(line) is None:
                ln += 1
                continue
            stats['lines'] = ln
            ln += 1
            yield json.loads(line)
        stats['lines'] = start_line + len(parts) - 1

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

def unit(v): return abs(sum(x*x for x in v)-1)<.002

def shot_fault(shot,t,duration):
    """Why one recorded shot cannot be kept, as the name of its counter, or None. The match and its other shots stay."""
    gun=(shot.get('equippable') or {}).get('net_guid')
    if type(gun) is not int or gun<=0:return 'shot_from_an_unknown_gun'
    try:
        dirs=[source_xyz(v) for v in shot['attack_vectors']];source_xyz(shot['location']);turn=[shot['rotation'][k] for k in ('pitch','yaw')]
        sound=0<=t<=duration and type(shot['effect_id']) is int and 0<shot['effect_id']<2**31 and 1<=len(dirs)<=32 and len(dirs)==shot['num_projectiles'] and all(map(unit,dirs)) and all(math.isfinite(a) for a in turn)
    except (KeyError,TypeError,ValueError):sound=False
    return None if sound else 'shot_without_usable_values'

def hit_vectors(hit,schema):
    """(point, origin, normal) of one damage row, or None when one of them was not recorded or cannot be read."""
    try:
        if schema==9:return tuple(source_xyz(hit[k]) for k in ('DamageImpactLocation','DamageOrigin','DamageImpactNormal'))
        return qvec(hit['DamageImpactLocation'],1),qvec(hit['DamageOrigin'],100),nvec(hit['DamageImpactNormal'])
    except (KeyError,TypeError,ValueError,IndexError,struct.error):return None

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
    if not vr:raise ReplayRefused('No rounds were recorded in this replay. Deathmatch is not supported yet.')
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

def correlate_death_evidence(env_deaths,kill_rpc,damage,idx,ps,odd=None):
    """Require source identities and unique native observations, never nearest time.

    A missing killer-PC RPC can be bridged only by the plaintext death pair and
    one explicit victim Point fatal row whose native damager AND kill-credit
    PlayerState are the directly joined killer. Every input death/RPC is retained.
    With a list for odd, a death that does not join is put there with its reason and the others are kept.
    """
    relations=[];used_rpc=set();used_damage=set()
    def join(index,envelope):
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
    for index,envelope in enumerate(env_deaths):
        try:join(index,envelope)
        except ValueError as error:
            if odd is None:raise
            odd.append(dict(envelope_index=index,time_ms=envelope['time_ms'],words=list(envelope.get('words') or []),reason=str(error).split(': ',1)[-1]))
    need(odd is not None or len(used_rpc)==len(kill_rpc),'unsupported replay layout: native kill RPC lacks an identity-matching death envelope')
    return sorted(relations,key=lambda r:(r['time_ms'],r['evidence']['envelope']['index']))

def deaths_without_kill(odd,known,players):
    """The odd deaths of a known player, in time order; known = [(time, victim)] of the kills. A second record of a death already told is left out."""
    told=list(known);out=[]
    for row in sorted(odd,key=lambda x:(x['time_ms'],x['envelope_index'])):
        words=row['words']
        if len(words)!=2 or words[1] not in players or any(v==words[1] and abs(t-row['time_ms'])<=SAME_DEATH_MS for t,v in told):continue
        told.append((row['time_ms'],words[1]));out.append(row)
    return out


def unread_fields(manifest):
    return {(x.get('export_group_path'),x.get('field_name')) for x in manifest.get('dropped_optional_fields') or ()}

def recorded_payload(row,unread):
    """Payload of one row. What the decoder could not read in this replay counts as not recorded, also where an earlier value was read."""
    payload=row.get('payload') or {}
    if not unread:return payload
    if (row.get('class_path'),row.get('function_name')) in unread:return {}
    return {k:v for k,v in payload.items() if (row.get('export_group_path'),k) not in unread}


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

# ---- teams, sides, winners and score ----
# Order of evidence: the recorded team state, then the team names in the recorded combat reports, then who stands together at round starts.
# Sources that disagree give an unknown team, never a guess.
SPAWN_WINDOW_MS=(200,1500);SPAWN_GAP_CM=5000;SPAWN_INNER_CM=1500;SPAWN_RATIO=5;SPAWN_SAME_PLACE_CM=2500
TEAM_LETTERS='AB'
SPIKE_ROLES={'SpikePickup':'attack','SpikePlantStart':'attack','SpikePlant':'attack','SpikeDefuseStart':'defend','SpikeDefuse':'defend'}

def spawn_places(times,xs,ys,starts):
    """First sample 200-1500 ms after each round start as (x,y) cm, or None. Later samples already mix the two sides."""
    out=[]
    for start in starts:
        i=bisect.bisect_left(times,start+SPAWN_WINDOW_MS[0])
        out.append((xs[i]/100,ys[i]/100) if i<len(times) and times[i]<=start+SPAWN_WINDOW_MS[1] else None)
    return out

def spawn_split(places):
    """(two groups or None, gap, largest step inside a group): cut the longest edge of the shortest tree that joins all places."""
    if len(places)<2:return None,0,0
    left=sorted(places);inside=[left.pop(0)];edges=[]
    while left:
        edge=min((math.dist(places[a],places[b]),a,b) for a in inside for b in left);edges.append(edge);inside.append(edge[2]);left.remove(edge[2])
    edges.sort(reverse=True);gap=edges[0][0];inner=edges[1][0] if len(edges)>1 else 0
    if gap<SPAWN_GAP_CM or inner>SPAWN_INNER_CM or gap<SPAWN_RATIO*inner:return None,gap,inner
    group={edges[0][1]};grown=True
    while grown:
        grown=False
        for _,a,b in edges[1:]:
            if (a in group)!=(b in group):group|={a,b};grown=True
    return (frozenset(group),frozenset(places)-group),gap,inner

def spawn_teams(places_by_player,kills):
    """Teams from who starts rounds together. kills = (killer, victim, made with a weapon); teams are 0/1 without a meaning."""
    rounds=[];votes={}
    for number,row in enumerate(zip(*(places_by_player[p] for p in sorted(places_by_player))),1):
        places={p:place for p,place in zip(sorted(places_by_player),row) if place is not None}
        parts,gap,inner=spawn_split(places)
        rounds.append({'round':number,'players':len(places),'gap_cm':round(gap),'inner_cm':round(inner),'parts':parts,'places':places})
        for a,b in itertools.combinations(sorted(places),2) if parts else ():votes.setdefault((a,b),set()).add((a in parts[0])==(b in parts[0]))
    result={'team':{},'rounds':rounds,'cross_kills':0,'reason':None};split=[r for r in rounds if r['parts']]
    def unknown(reason):result['reason']=reason;return result
    if not split:return unknown('No round start shows two separate groups of players.')
    if any(len(v)>1 for v in votes.values()):return unknown('Round starts disagree about who belongs together.')
    links=collections.defaultdict(list);components=[];seen=set()
    for (a,b),v in votes.items():links[a].append((b,0 if True in v else 1));links[b].append((a,0 if True in v else 1))
    for first in sorted(links):
        if first in seen:continue
        team={first:0};todo=[first]
        while todo:
            p=todo.pop()
            for q,other in links[p]:
                if q not in team:team[q]=team[p]^other;todo.append(q)
                elif team[q]!=team[p]^other:return unknown('Round starts do not form two teams.')
        seen|=set(team);components.append(team)
    team=max(components,key=len)  # Players never seen in the same round as these stay unknown.
    if any(a!=b and weapon and a in team and b in team and team[a]==team[b] for a,b,weapon in kills):return unknown('A weapon kill happened inside one spawn group.')
    result['cross_kills']=sum(a!=b and a in team and b in team and team[a]!=team[b] for a,b,_ in kills)
    if len(split)<2 and not result['cross_kills']:return unknown('Only one round start separates the players and no kill confirms it.')
    result['team']=team;return result

def label_teams(labels,what):
    """Teams from one recorded label per player; labels = {player:{label,...}}."""
    known={p:next(iter(v)) for p,v in labels.items() if len(v)==1};names=sorted(set(known.values()),key=str)
    if len(names)>2:return {},'The %s name more than two teams.'%what
    if not known:return {},'The replay has no readable %s.'%what
    return {p:names.index(v) for p,v in known.items()},None

def same_partition(first,second):
    """None when the two sources cannot be compared, else whether they split the players they share the same way."""
    shared=first.keys()&second.keys()
    if len(shared)<2:return None
    pairs={(first[p],second[p]) for p in shared}
    return len(pairs)==len({a for a,b in pairs})==len({b for a,b in pairs})

def resolve_teams(count,tiers):
    """tiers = [(name, team {player:0/1}, reason)] in order of trust. Returns the team per player with the tier it came from."""
    report=[{'source':name,'players':len(team),'result':'no answer' if not team else 'not needed','reason':reason} for name,team,reason in tiers]
    usable=[(i,team) for i,(name,team,reason) in enumerate(tiers) if team]
    if not usable:return {},{},report,' '.join(dict.fromkeys(t[2] for t in tiers if t[2])) or 'The replay holds no team evidence.'
    for (i,a),(j,b) in itertools.combinations(usable,2):
        if same_partition(a,b) is False:
            for k in (i,j):report[k]['result']='disagrees'
            return {},{},report,'%s and %s disagree about the teams.'%(tiers[i][0][:1].upper()+tiers[i][0][1:],tiers[j][0])
    first,team=usable[0];team=dict(team);source={p:tiers[first][0] for p in team};report[first]['result']='used'
    for i,other in usable[1:]:
        shared=team.keys()&other.keys();turn={other[p]:team[p] for p in shared}
        if len(turn)==1:turn.update({1-k:1-v for k,v in tuple(turn.items())})
        report[i]['result']='agrees' if same_partition(team,other) else 'cannot be compared'
        for p in other.keys()-team.keys() if same_partition(team,other) else ():team[p]=turn[other[p]];source[p]=tiers[i][0]
    return team,source,report,None

def spawn_sides(rounds,team,spike):
    """Attacking team per round from who carries the spike and where that side starts. spike = [(round index, player, 'attack'|'defend')].

    The place where the spike side starts is learned from the whole match, so no half length is assumed."""
    votes=[set() for _ in rounds];places=[];seen=[]
    for k,p,role in spike:
        if p in team:votes[k].add(team[p] if role=='attack' else 1-team[p])
    for k,r in enumerate(rounds):
        row=[]
        for part in r['parts'] or ():
            side={team[p] for p in part if p in team}
            if len(side)!=1:row=[];break
            centre=tuple(sum(r['places'][p][i] for p in part)/len(part) for i in (0,1))
            at=next((i for i,c in enumerate(places) if math.dist(c,centre)<SPAWN_SAME_PLACE_CM),None)
            if at is None:at=len(places);places.append(centre)
            row.append((at,side.pop(),part))
        seen.append(row if len(row)==2 and row[0][0]!=row[1][0] and row[0][1]!=row[1][1] else [])
    use=collections.defaultdict(set)
    for k,p,role in spike:
        for at,side,part in seen[k]:use[at].add(role if p in part else 'defend' if role=='attack' else 'attack') if p in team else None
    for k,row in enumerate(seen):
        for at,side,part in row:
            if len(use[at])==1:votes[k].add(side if 'attack' in use[at] else 1-side)
    return [next(iter(v)) if len(v)==1 else None for v in votes],[k for k,v in enumerate(votes) if len(v)>1]

def rule_winner(attackers,present,team,deaths,revivals,plant,defuse,explosion):
    """(winner, reason, None) from the round rules, or (None, None, why it stays unknown).

    deaths/revivals = [(time, player)] before the round end. The side that is empty FIRST loses, because survivors can still die afterwards.
    Attackers who die after a plant have not lost yet: the explosion or the defuse decides."""
    ends=[]
    if defuse is not None:ends.append((defuse,None if attackers is None else 1-attackers,'defuse'))
    if explosion is not None:ends.append((explosion,attackers,'detonate'))
    unknown=[p for p in present if p not in team];alive={side:{p for p in present if team.get(p)==side} for side in (0,1)}
    if not unknown and alive[0] and alive[1]:
        for t,_,p,back in sorted([(t,0,p,False) for t,p in deaths]+[(t,1,p,True) for t,p in revivals]):
            if p not in team or p not in present:continue
            if back:alive[team[p]].add(p);continue
            alive[team[p]].discard(p)
            if not alive[team[p]] and not (plant is not None and plant<=t and (attackers is None or team[p]==attackers)):ends.append((t,1-team[p],'elimination'))
    if not ends:return None,None,'no defuse, explosion or elimination is recorded'
    first=min(t for t,_,_ in ends);now=[(w,why) for t,w,why in ends if t==first]
    if len({w for w,_ in now})>1 or now[0][0] is None:return None,None,'the deciding moment does not name one side'
    return *now[0],None  # defuse and explosion stand before eliminations in the list

SPIKE_RPCS={'BombPickedUpRPC':'NewBombHolder','BombPlantStartRPC':'Planter','BombDefuseStartRPC':'Defuser'}
SPIKE_EVENTS={'BombPickedUpRPC':('SpikePickup','Spike picked up by '),'BombPlantStartRPC':('SpikePlantStart','Spike plant started by '),'BombDefuseStartRPC':('SpikeDefuseStart','Spike defuse started by ')}
WIN_REASONS={'elimination':'elimination','defuse':'defuse','detonate':'detonate','timeexpired':'time','surrendered':'surrender','cheat':'forfeit'}

class RecordedTeams:
    """Decoded team rows of one replay. Subject ids only join players to the combat reports in memory; they are never written."""
    def __init__(self):
        self.assigned=collections.defaultdict(list);self.states=collections.defaultdict(list)
        self.subjects=collections.defaultdict(set);self.reports=collections.defaultdict(set);self.results={}
    def read(self,row,t,g,p):
        path=row.get('export_group_path') or '';own=g==row.get('object_net_guid')
        if 'CombatReport' in path:self.report(p)
        elif own and ('PlayerState' in path or 'CharacterState' in path):
            if 'AssignedTeamState' in p:self.assigned[g].append((t,payload_guids(p['AssignedTeamState'])))
            if isinstance(p.get('Subject'),str) and p['Subject']:self.subjects[g].add(p['Subject'])
        elif own and 'GameState' in path and isinstance(p.get('RoundResults'),dict):
            for update in p['RoundResults'].get('Updates') or ():
                if update and type(update.get('RoundNumber')) is int:self.results.setdefault(update['RoundNumber'],{}).update({k:v for k,v in update.items() if v is not None})
        elif own and path=='/Script/ShooterGame.BaseTeamState':
            component=p.get('TeamComponent');name=component.get('path') if isinstance(component,dict) else None
            row={k:p[k] for k in ('InitialRole','TeamRole','Wins') if p.get(k) is not None}
            if name:row['Name']=re.sub('Team$','',re.split(r'[./:]',name)[-1])
            if row:self.states[g].append((t,row))
    def report(self,value):
        if isinstance(value,dict):
            if isinstance(value.get('Subject'),str) and value['Subject'] and isinstance(value.get('Team'),str) and value['Team'] not in ('','None'):self.reports[value['Subject']].add(value['Team'])
            for item in value.values():self.report(item)
        elif isinstance(value,list):
            for item in value:self.report(item)

TIER_STATE='recorded team state';TIER_REPORT='combat reports';TIER_SPAWN='round starts'

def recorded_tiers(recorded,states,starts):
    """The two recorded tiers for the players whose PlayerStates are given: [(name, team, reason, barred players, names)]."""
    first,last=starts[0],math.inf;labels={};barred=set()
    for i,state in enumerate(states):
        rows=[(t,v) for t,v in recorded.assigned.get(state,()) if v];before=[v for t,v in rows if t<=first]
        labels[i]=set(before[-1:])|{v for t,v in rows if t>first}
    team,reason=label_teams({i:v for i,v in labels.items() if v},TIER_STATE)
    names={v:next((r['Name'] for t,r in reversed(recorded.states.get(v,())) if 'Name' in r),None) for v in set().union(*labels.values())} if labels else {}
    state=(TIER_STATE,team,reason,{i for i,v in labels.items() if len(v)>1},{team[i]:names[next(iter(labels[i]))] for i in team if names.get(next(iter(labels[i])))},{team[i]:next(iter(labels[i])) for i in team})
    labels={i:set().union(*(recorded.reports.get(s,set()) for s in recorded.subjects.get(p,()))) for i,p in enumerate(states)}
    team,reason=label_teams({i:v for i,v in labels.items() if v},TIER_REPORT)
    return [state,(TIER_REPORT,team,reason,{i for i,v in labels.items() if len(v)>1},{team[i]:next(iter(labels[i])) for i in team},{})]

def match_teams(recorded,rounds,players,kills,events,switches,deaths=()):
    """Fill attackers, winner, reason and score into the rounds; return the team of every player and the evidence for all of it.

    deaths = those without a kill: they empty a side like any other death."""
    starts=[r['start_ms'] for r in rounds];count=len(players)
    def at(t):return bisect.bisect_right(starts,t)-1
    spawn=spawn_teams({i:spawn_places(p['times'],p['xs'],p['ys'],starts) for i,p in enumerate(players)},[(k['killer'],k['victim'],'/Equippables/' in (k.get('weapon_class') or '')) for k in kills])
    tiers=recorded_tiers(recorded,[p['state'] for p in players],starts)+[(TIER_SPAWN,spawn['team'],spawn['reason'],set(),{},{})]
    team,source,report,reason=resolve_teams(count,[t[:3] for t in tiers])
    for i in set().union(*(t[3] for t in tiers)):team.pop(i,None);source.pop(i,None)  # A player recorded in both teams stays unknown.
    conflicts=[];names={}
    def turned(tier):
        """This tier's own team numbers in the numbers of the answer."""
        pairs={(tier[1][i],team[i]) for i in tier[1].keys()&team.keys()};turn=dict(pairs)
        if len(turn)==1:turn.update({1-k:1-v for k,v in tuple(turn.items())})
        return turn if len(set(turn.values()))==len(turn) else {}
    for tier in tiers:
        for own,name in tier[4].items():
            if own in turned(tier):names.setdefault(name,set()).add(turned(tier)[own])
    spike=[(at(e['time_ms']),e['player'],SPIKE_ROLES[e['kind']]) for e in events if e['kind'] in SPIKE_ROLES and at(e['time_ms'])>=0]
    inferred,unclear=spawn_sides(spawn['rounds'],team,spike) if team else ([None]*len(rounds),[])
    results={k:v for k,v in recorded.results.items() if 0<=k<len(rounds)}
    roles={k:{x['TeamName']:x.get('TeamRole') for x in v.get('TeamResults') or () if x and x.get('TeamName')} for k,v in results.items()}
    if not names:  # Neither recorded tier names the teams: the recorded role in each round does, through who attacked.
        for k,row in roles.items():
            for name,role in row.items():
                if inferred[k] is not None and role in ('attacker','defender'):names.setdefault(name,set()).add(inferred[k] if role=='attacker' else 1-inferred[k])
    if any(len(v)>1 for v in names.values()) or len(names)>2 or len({next(iter(v)) for v in names.values()})<len(names):
        conflicts.append({'what':'team names','reason':'the recorded names do not fit one team each'});names={}
    names={name:next(iter(v)) for name,v in names.items()}
    state_of={turned(tiers[0])[own]:actor for own,actor in tiers[0][5].items() if own in turned(tiers[0])}
    sides=[];winners=[]
    for k,r in enumerate(rounds):
        claims={names[name] if role=='attacker' else 1-names[name] for name,role in roles.get(k,{}).items() if name in names and role in ('attacker','defender')}
        until=r['end_phase_ms'] if r['end_phase_ms'] is not None else r['end_ms']
        for side,actor in state_of.items():
            role=next((row['TeamRole'] for t,row in reversed(recorded.states.get(actor,())) if t<until and 'TeamRole' in row),None)
            if role in ('attacker','defender'):claims.add(side if role=='attacker' else 1-side)
        if len(claims)==1 and inferred[k] in (None,*claims) and k not in unclear:sides.append((claims.pop(),'recorded'))
        elif claims:sides.append((None,'unknown'));conflicts.append({'what':'side','round':k+1,'reason':'recorded roles and the spike side disagree' if len(claims)==1 else 'recorded roles disagree'})
        else:
            sides.append((inferred[k],'unknown' if inferred[k] is None else 'inferred'))
            if k in unclear:conflicts.append({'what':'side','round':k+1,'reason':'the spike and the starting places disagree'})
        here=[e for e in events if r['start_ms']<=e['time_ms']<=r['end_ms']];when={kind:min((e['time_ms'] for e in here if e['kind']==kind),default=None) for kind in ('SpikePlant','SpikeDefuse','SpikeExplode')}
        present={i for i,p in enumerate(players) if (n:=bisect.bisect_left(p['times'],r['start_ms']))<len(p['times']) and p['times'][n]<=r['end_ms']}
        winner,why,unknown=rule_winner(sides[k][0],present,team,[(x['time_ms'],x['victim']) for x in (*kills,*deaths) if r['start_ms']<=x['time_ms']<=until],[(t,i) for i,p in enumerate(players) for t in p['revivals'] if r['start_ms']<=t<=until],when['SpikePlant'],when['SpikeDefuse'],when['SpikeExplode']) if team else (None,None,'teams are unknown')
        row=results.get(k,{});said=names.get(row.get('WinningTeam'));role=row.get('WinningTeamRole')
        if said is None and sides[k][0] is not None and role in ('attacker','defender'):said=sides[k][0] if role=='attacker' else 1-sides[k][0]
        cause=WIN_REASONS.get(str(row.get('RoundResult')).lower().replace('_',''))
        if said is not None:
            winners.append((said,cause or why if said==winner else cause,'recorded',None))
            if winner is not None and winner!=said:conflicts.append({'what':'winner','round':k+1,'reason':'the recorded winner differs from the round rules, the recorded one is used'})
        else:winners.append((winner,why,'inferred' if winner is not None else 'unknown',unknown))
        r['_rule']=winner
    if set(names)=={'Red','Blue'}:first,basis=names['Red'],'A is the recorded team Red.'
    elif sides and sides[0][0] is not None:first,basis=sides[0][0],'A is the side that attacks in round 1.'
    else:first,basis=(team[min(team)] if team else 0),'A holds the first listed player; the side that attacks first is unknown.'
    letter=lambda side:None if side is None else TEAM_LETTERS[side!=first]
    score={0:0,1:0};open_score=True;agree=0
    for r,(attackers,side_source),(winner,why,winner_source,unknown) in zip(rounds,sides,winners):
        rule=r.pop('_rule');agree+=winner_source=='recorded' and rule==winner;open_score=open_score and winner is not None
        if winner is not None:score[winner]+=1
        r.update(attackers=letter(attackers),attackers_source=side_source,winner=letter(winner),win_reason=why or 'unknown',winner_source=winner_source,score={letter(s):n for s,n in sorted(score.items(),key=lambda x:letter(x[0]))} if open_score else None)
        if winner is None:r['winner_unknown_because']=unknown
        if winner_source=='recorded':r['rule_winner']=letter(rule)
    missing=[i for i in range(count) if i not in team];recorded_all=bool(team) and all(source[i]!=TIER_SPAWN for i in team)
    text={TIER_STATE:'recorded: team state of the player',TIER_REPORT:'recorded: team name in the combat reports',TIER_SPAWN:'inferred: starts every round with this team'}
    rows=[{'team':letter(team[i]),'team_inferred':source[i]==TIER_SPAWN,'team_source':text[source[i]]} if i in team else
          {'team':'?','team_inferred':False,'team_source':'unknown: '+('no team evidence for this player' if team else reason)} for i in range(count)]
    evidence={'status':'unavailable' if not team else 'recorded' if recorded_all else 'inferred','basis':reason if not team else 'Teams from the %s.'%next(x['source'] for x in report if x['result']=='used'),'reason':reason,
        'sources':report,'unresolved_players':missing if team else [],'letters':basis if team else None,
        'names':{letter(v):k for k,v in sorted(names.items(),key=lambda x:letter(x[1]))} if team else {},
        'round_starts':[{'round':r['round'],'players':r['players'],'gap_cm':r['gap_cm'],'inner_cm':r['inner_cm'],'split':[len(x) for x in r['parts']] if r['parts'] else None} for r in spawn['rounds']],
        'cross_kills':sum(k['killer']!=k['victim'] and team.get(k['killer'],-1)!=team.get(k['victim'],-1) and {k['killer'],k['victim']}<=team.keys() for k in kills),
        'same_team_kills':sum(k['killer']!=k['victim'] and k['killer'] in team and team[k['killer']]==team.get(k['victim']) for k in kills),
        'recorded_winners':sum(w[2]=='recorded' for w in winners),'recorded_winners_equal_to_rules':agree,'conflicts':conflicts,
        'side_rule':'Sides change where the recorded roles change, or where the attackers\' starting place changes hands; no half length is assumed.','switch_phases_ms':switches}
    wins={letter(side):next((row['Wins'] for t,row in reversed(recorded.states.get(actor,())) if 'Wins' in row),None) for side,actor in state_of.items()}
    if any(v is not None for v in wins.values()):
        evidence['recorded_wins']={k:wins[k] or 0 for k in sorted(wins)}
        if rounds[-1]['score'] and len(wins)==2 and evidence['recorded_wins']!=rounds[-1]['score']:conflicts.append({'what':'score','reason':'the recorded win counters differ from the last score'})
    return {'players':rows,'evidence':evidence}

def main():
    ap=argparse.ArgumentParser();ap.add_argument('--export',required=True);ap.add_argument('--vrf',required=True);ap.add_argument('--envelope-events',required=True);ap.add_argument('--out',required=True);ap.add_argument('--compact-events',default=None)
    a=ap.parse_args();start=time.monotonic();out=pathlib.Path(a.out).resolve();need(not out.exists(),'output directory must be new');out.mkdir(parents=True)
    export=pathlib.Path(a.export).resolve();man=load(export/'manifest.json');duration=man['duration_ms'];replay_sha=man['source_sha256'];budget=Budget()
    need(man['schema_version'] in (8, 9) and man['parse_status']=='completed' and man.get('total_diagnostic_count')==0,'requires completed schema 8 or 9 export without diagnostics')
    need(sha(a.vrf)==replay_sha,'replay identity mismatch');inputs={};env=[]
    for r in stream(pathlib.Path(a.envelope_events),inputs.setdefault('envelope_events',{}),budget):
        env.append({'time_ms':r['time_ms'],'group':r['group'],'words':r.get('observed_uint32_words',[]),'source_chunk_offset':r.get('source_chunk_offset')})
    spawned={};opens=collections.defaultdict(list);closed=collections.defaultdict(list);pc={};crouch=collections.defaultdict(list);poss=collections.defaultdict(list);state_spawns=collections.defaultdict(set);state_spawn_rows=collections.defaultdict(list);state_poss_rows=collections.defaultdict(list);inv=collections.defaultdict(list)
    instig={};phases_by_actor=collections.defaultdict(list);kill_rpc=[];damage=[];bomb=[];shots=[];shot_context={};shot_class={};odd=collections.Counter();recorded=RecordedTeams()
    rpcs={'ClientGamePhaseBegin','MulticastNotifyKilledEnemy','MulticastNotifyDamage_Point','MulticastNotifyDamage_Base','BombPlantedRPC','BombDefusedRPC',*SPIKE_RPCS,'ReplayPlayContinuousEffectAtLocation','MulticastSectionLifeChange'}
    alive_again=collections.defaultdict(list);unread=unread_fields(man)
    events_path = source_stream(export, 'events.ndjson')
    events_stats = inputs.setdefault('events', {})
    compact_path = pathlib.Path(a.compact_events).resolve() if a.compact_events else None
    compact_file = open(compact_path, 'wb', buffering=1 << 20) if compact_path is not None else None
    skipped_remote_move = 0
    export_search = _MATCH_EXPORT_RE.search
    rpc_search = _MATCH_RPC_RE.search
    fallback_search = MATCH_EVENT_NEEDLES_RE.search
    try:
        for start_line, parts in iter_ndjson_chunks(events_path, events_stats, budget):
            ln = start_line
            if compact_file is not None:
                cwrite = compact_file.write
                for line in parts:
                    head = line[:320]
                    if _REMOTE_MOVE_RPC in head:
                        skipped_remote_move += 1
                        ln += 1
                        continue
                    cwrite(f'{ln}\t'.encode('ascii'))
                    cwrite(line if line.endswith(b'\n') else line + b'\n')
                    p48 = head[:48]
                    if b'"export_group_received"' in p48:
                        if export_search(line) is None:
                            ln += 1; continue
                    elif b'"rpc_received"' in p48:
                        if rpc_search(head) is None and rpc_search(line) is None:
                            ln += 1; continue
                    elif b'"actor_spawned"' in p48 or b'"actor_closed"' in p48 or b'"valorant_shot_received"' in p48:
                        pass
                    elif b'"valorant_' in p48:
                        ln += 1; continue
                    elif fallback_search(line) is None:
                        ln += 1; continue
                    r = json.loads(line)
                    kind=r['type'];t=r['time_ms'];g=r.get('actor_net_guid');p=recorded_payload(r,unread)
                    if kind=='export_group_received':recorded.read(r,t,g,p)
                    if man['schema_version']==9: p=payload_guids(p)
                    if kind=='actor_spawned':
                        opens[g].append({'time_ms':t,'channel':r.get('channel'),'event_line':ln});spawned[g]={'t':t,'cls':r.get('replication_class_path'),'arch':r.get('archetype_path'),'loc':r.get('location')}
                    elif kind=='actor_closed':closed[g].append({'time_ms':t,'reason':r.get('reason'),'channel':r.get('channel'),'event_line':ln})
                    elif kind=='export_group_received':
                        path=r.get('export_group_path') or ''
                        if pc_class(path) and g==r.get('object_net_guid'):
                            d=pc.setdefault(g,{'path':path,'ps':None,'ctrl':None,'ps_observations':set()})
                            if p.get('PlayerState'):d['ps']=p['PlayerState'];d['ps_observations'].add(p['PlayerState'])
                            if p.get('Controller'):d['ctrl']=p['Controller']
                            if 'CrouchHeld' in p:crouch[g].append((t,bool(p['CrouchHeld'])))
                        if g==r.get('object_net_guid') and ('PlayerState' in path or 'CharacterState' in path):
                            if 'PossessedCharacter' in p:
                                poss[g].append((t,p['PossessedCharacter']));state_poss_rows[g].append({'time_ms':t,'value':p['PossessedCharacter'],'event_line':ln})
                            if 'SpawnedCharacter' in p:
                                state_spawn_rows[g].append({'time_ms':t,'value':p['SpawnedCharacter'],'event_line':ln})
                                if p['SpawnedCharacter']:state_spawns[g].add(p['SpawnedCharacter'])
                        if path=='/Script/ShooterGame.AresInventory':
                            field='CurrentEquippable' if 'CurrentEquippable' in p else 'NewCurrentEquippable' if 'NewCurrentEquippable' in p else None
                            if field is not None:inv[p.get('Character') or g].append((t,p[field],field))
                        if p.get('Instigator') and r.get('is_actor'):instig.setdefault(g,p['Instigator'])
                    elif kind=='rpc_received' and r.get('function_name') in rpcs:
                        fn=r['function_name']
                        p['_source_event_line']=ln;p['_source_packet_id']=r.get('packet_id')
                        if fn=='ClientGamePhaseBegin' and g is not None:phases_by_actor[g].append((t,p.get('NewPhase')))
                        elif fn=='MulticastNotifyKilledEnemy':kill_rpc.append((t,g,p))
                        elif fn in ('MulticastNotifyDamage_Point','MulticastNotifyDamage_Base'):damage.append((t,g,p,'point' if fn.endswith('_Point') else 'base'))
                        elif fn in ('BombPlantedRPC','BombDefusedRPC') or fn in SPIKE_RPCS:bomb.append((t,fn,p))
                        elif fn=='MulticastSectionLifeChange':
                            if life_restored(p):alive_again[g].append(t)
                        elif fn=='ReplayPlayContinuousEffectAtLocation':
                            ctx=[o.get('Object') for o in p.get('ObjectValues') or [] if (o.get('Name') or {}).get('TagName')=='FXC.EffectContext']
                            if ctx:shot_context[(r['packet_id'],p.get('EffectId'))]=ctx[0]
                            effect=(r.get('payload') or {}).get('EffectContainer');effect=effect.get('path') if isinstance(effect,dict) else None
                            if effect:shot_class[(r['packet_id'],p.get('EffectId'))]=effect
                    elif kind=='valorant_shot_received':
                        shot=r['shot']
                        shots.append((t,r['packet_id'],payload_guids(shot) if man['schema_version']==9 else shot))
                    ln += 1
            else:
                for line in parts:
                    head = line[:320]
                    if _REMOTE_MOVE_RPC in head:
                        ln += 1
                        continue
                    p48 = head[:48]
                    if b'"export_group_received"' in p48:
                        if export_search(line) is None:
                            ln += 1; continue
                    elif b'"rpc_received"' in p48:
                        if rpc_search(head) is None and rpc_search(line) is None:
                            ln += 1; continue
                    elif b'"actor_spawned"' in p48 or b'"actor_closed"' in p48 or b'"valorant_shot_received"' in p48:
                        pass
                    elif b'"valorant_' in p48:
                        ln += 1; continue
                    elif fallback_search(line) is None:
                        ln += 1; continue
                    r = json.loads(line)
                    kind=r['type'];t=r['time_ms'];g=r.get('actor_net_guid');p=recorded_payload(r,unread)
                    if kind=='export_group_received':recorded.read(r,t,g,p)
                    if man['schema_version']==9: p=payload_guids(p)
                    if kind=='actor_spawned':
                        opens[g].append({'time_ms':t,'channel':r.get('channel'),'event_line':ln});spawned[g]={'t':t,'cls':r.get('replication_class_path'),'arch':r.get('archetype_path'),'loc':r.get('location')}
                    elif kind=='actor_closed':closed[g].append({'time_ms':t,'reason':r.get('reason'),'channel':r.get('channel'),'event_line':ln})
                    elif kind=='export_group_received':
                        path=r.get('export_group_path') or ''
                        if pc_class(path) and g==r.get('object_net_guid'):
                            d=pc.setdefault(g,{'path':path,'ps':None,'ctrl':None,'ps_observations':set()})
                            if p.get('PlayerState'):d['ps']=p['PlayerState'];d['ps_observations'].add(p['PlayerState'])
                            if p.get('Controller'):d['ctrl']=p['Controller']
                            if 'CrouchHeld' in p:crouch[g].append((t,bool(p['CrouchHeld'])))
                        if g==r.get('object_net_guid') and ('PlayerState' in path or 'CharacterState' in path):
                            if 'PossessedCharacter' in p:
                                poss[g].append((t,p['PossessedCharacter']));state_poss_rows[g].append({'time_ms':t,'value':p['PossessedCharacter'],'event_line':ln})
                            if 'SpawnedCharacter' in p:
                                state_spawn_rows[g].append({'time_ms':t,'value':p['SpawnedCharacter'],'event_line':ln})
                                if p['SpawnedCharacter']:state_spawns[g].add(p['SpawnedCharacter'])
                        if path=='/Script/ShooterGame.AresInventory':
                            field='CurrentEquippable' if 'CurrentEquippable' in p else 'NewCurrentEquippable' if 'NewCurrentEquippable' in p else None
                            if field is not None:inv[p.get('Character') or g].append((t,p[field],field))
                        if p.get('Instigator') and r.get('is_actor'):instig.setdefault(g,p['Instigator'])
                    elif kind=='rpc_received' and r.get('function_name') in rpcs:
                        fn=r['function_name']
                        p['_source_event_line']=ln;p['_source_packet_id']=r.get('packet_id')
                        if fn=='ClientGamePhaseBegin' and g is not None:phases_by_actor[g].append((t,p.get('NewPhase')))
                        elif fn=='MulticastNotifyKilledEnemy':kill_rpc.append((t,g,p))
                        elif fn in ('MulticastNotifyDamage_Point','MulticastNotifyDamage_Base'):damage.append((t,g,p,'point' if fn.endswith('_Point') else 'base'))
                        elif fn in ('BombPlantedRPC','BombDefusedRPC') or fn in SPIKE_RPCS:bomb.append((t,fn,p))
                        elif fn=='MulticastSectionLifeChange':
                            if life_restored(p):alive_again[g].append(t)
                        elif fn=='ReplayPlayContinuousEffectAtLocation':
                            ctx=[o.get('Object') for o in p.get('ObjectValues') or [] if (o.get('Name') or {}).get('TagName')=='FXC.EffectContext']
                            if ctx:shot_context[(r['packet_id'],p.get('EffectId'))]=ctx[0]
                            effect=(r.get('payload') or {}).get('EffectContainer');effect=effect.get('path') if isinstance(effect,dict) else None
                            if effect:shot_class[(r['packet_id'],p.get('EffectId'))]=effect
                    elif kind=='valorant_shot_received':
                        shot=r['shot']
                        shots.append((t,r['packet_id'],payload_guids(shot) if man['schema_version']==9 else shot))
                    ln += 1
    finally:
        if compact_file is not None:
            compact_file.close()
    need(events_stats['lines']==man['counts']['events'],'event count differs from parser manifest')
    if compact_path is not None:
        st_ev = events_path.stat()
        meta = dict(events_stats, source_path=str(events_path.resolve()), mtime_ns=st_ev.st_mtime_ns,
                    skipped_remote_move_count=skipped_remote_move)
        write(compact_path.with_suffix(compact_path.suffix + '.json'), meta)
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
        if phase==3:rounds.append({'number':len(rounds)+1,'start_ms':t,'combat_start_ms':None,'end_phase_ms':None})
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
    teleport_sq=(TELEPORT_CM*100)**2
    n_starts=len(starts)
    isfinite=math.isfinite;round_=round;inv_65536=360.0/65536.0
    # Per-slot shared state: [has_any, last_t, last_tick, last_x, last_y, last_z, ri, last_pawn]
    root_state = {r: [False, 0, 0, 0, 0, 0, 0, None] for r in chars}
    # Single dict lookup per movement line by pawn guid `g`:
    # (root_st, dt_app, dtick_app, dx_app, dy_app, dz_app, dyaw_app, dpitch_app, dflags_app, lc_end, gs, ct, cl, cv, ci_box)
    pawn_state = {}
    for g, root in slot.items():
        tr = tracks[root]
        ct = crouch_times[g]
        cv = [x[1] for x in crouch[g]]
        pawn_state[g] = (
            root_state[root],
            tr['t'].append, tr['tick'].append, tr['x'].append, tr['y'].append,
            tr['z'].append, tr['yaw'].append, tr['pitch'].append, tr['flags'].append,
            lifecycle[g]['destroyed_ms'] if g in lifecycle else None,
            generations[g]['start_ms'] if g in generations else None,
            ct, len(ct), cv, [0],
        )
    pawn_get = pawn_state.get
    mov_match = MOVEMENT_LINE_RE.match
    try:
        for _, parts in iter_ndjson_chunks(source_stream(export,'movement.ndjson'),inputs.setdefault('movement',{}),budget):
            for line in parts:
                m = mov_match(line)
                if m is not None:
                    s_t, s_g, s_x, s_y, s_z, s_yaw, s_pitch, s_tick, s_ry, s_rp = m.groups()
                    g = int(s_g)
                    ps_entry = pawn_get(g)
                    if ps_entry is None:
                        nonprimary_count += 1
                        supplemental.write(line if line.endswith(b'\n') else line + b'\n')
                        continue
                    t = int(s_t)
                    px, py, pz = float(s_x), float(s_y), float(s_z)
                    yaw_val, pitch_val = float(s_yaw), float(s_pitch)
                    tick = int(s_tick); ry = int(s_ry); rp = int(s_rp)
                    fast_finite = True
                else:
                    r = json.loads(line)
                    g = r['shooter_character_net_guid']
                    ps_entry = pawn_get(g)
                    if ps_entry is None:
                        nonprimary_count += 1; supplemental.write((json.dumps(r,separators=(',',':'),allow_nan=False)+'\n').encode('ascii')); continue
                    t = r['time_ms']; p = r['position']; px, py, pz = p['x'], p['y'], p['z']
                    yaw_val, pitch_val = r['yaw'], r['pitch']
                    tick = r['timestamp']; ry, rp = r['raw_yaw'], r['raw_pitch']
                    fast_finite = False
                rst, dt_app, dtick_app, dx_app, dy_app, dz_app, dyaw_app, dpitch_app, dflags_app, lc_end, gs, ct, cl, cv, ci_box = ps_entry
                px100 = px * 100.0; py100 = py * 100.0; pz100 = pz * 100.0
                qx = round_(px100); qy = round_(py100); qz = round_(pz100)
                if not fast_finite and not (isfinite(px) and isfinite(py) and isfinite(pz)):
                    raise ValueError('position not exact 1/100cm')
                if abs(qx - px100) >= 1e-5 or abs(qy - py100) >= 1e-5 or abs(qz - pz100) >= 1e-5:
                    raise ValueError('position not exact 1/100cm')
                if yaw_val != ry * inv_65536 or pitch_val != rp * inv_65536:
                    raise ValueError('raw angle parity')
                if lc_end is not None and t > lc_end:
                    raise ValueError('unsupported replay layout: movement after terminal Destroyed')
                if gs is not None and t < gs:
                    raise ValueError('unsupported replay layout: movement before primary generation opening')
                ri = rst[6]
                prev_ri = ri
                if ri < n_starts and starts[ri] <= t:
                    while ri < n_starts and starts[ri] <= t:
                        ri += 1
                    rst[6] = ri
                cut = False
                if lc_end is not None and t == lc_end:
                    cuts['actor_closed'] += 1; cut = True
                if not rst[0]:
                    rst[0] = True
                    cuts['first'] += 1; cut = True
                else:
                    if t <= rst[1]:
                        raise ValueError('movement time not strictly increasing')
                    if g != rst[7]:
                        cuts['actor_replacement'] += 1; cut = True
                    else:
                        if t - rst[1] > GAP_MS:
                            cuts['gap'] += 1; cut = True
                        if tick <= rst[2]:
                            cuts['tick_not_advancing'] += 1; cut = True
                        if ri != prev_ri:
                            cuts['round'] += 1; cut = True
                        ddx = qx - rst[3]; ddy = qy - rst[4]; ddz = qz - rst[5]
                        if ddx * ddx + ddy * ddy + ddz * ddz > teleport_sq:
                            cuts['teleport'] += 1; teleports.append([g, t]); cut = True
                ci = ci_box[0]
                if ci < cl and ct[ci] <= t:
                    while ci < cl and ct[ci] <= t:
                        ci += 1
                    ci_box[0] = ci
                flag = (1 if ci > 0 and cv[ci - 1] else 0) | (2 if cut else 0)
                dt_app(t); dtick_app(tick); dx_app(qx); dy_app(qy); dz_app(qz); dyaw_app(ry); dpitch_app(rp); dflags_app(flag)
                rst[1] = t; rst[2] = tick; rst[3] = qx; rst[4] = qy; rst[5] = qz; rst[7] = g
    finally:
        supplemental.close();supplemental_raw.close()
    need(inputs['movement']['lines']==man['counts']['movement'],'movement count differs from parser manifest');budget.check()
    idle=[g for g in chars if len(tracks[g]['t'])<2]
    if idle:
        # Joined but never moved (left before the first round, or never loaded in): leave out only a player nothing else refers to.
        seen={w for e in env if e['group'] in ('characterDeath','characterUltimateUsed') for w in e['words']}
        seen|={p.get(k) for t,g,p in kill_rpc for k in ('KillerCharacter','KilledCharacter')}|{p.get(k) for t,fn,p in bomb for k in ('BombPlanter','DefusingCharacter',*SPIKE_RPCS.values())}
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
    vdeath=[e for e in env if e['group']=='characterDeath'];odd_deaths=[];relations=correlate_death_evidence(vdeath,kill_rpc,damage,idx,ps,odd_deaths);kills=[]
    # A changed replay format breaks nearly every death; a few falls or spike deaths in a short match do not mean that.
    need(len(vdeath)<ENOUGH_DEATHS or len(odd_deaths)*2<=len(vdeath),'unsupported replay layout: most deaths have no matching fatal hit')
    # The victim is dead all the same; who did it and with what is not claimed.
    unmatched_deaths=[dict(time_ms=x['time_ms'],victim=idx[x['words'][-1]],victim_guid=x['words'][-1],envelope_index=x['envelope_index'],reason=x['reason']) for x in deaths_without_kill(odd_deaths,[(r['time_ms'],r['victim_guid']) for r in relations],idx)]
    odd['deaths_without_a_matching_fatal_hit']+=len(odd_deaths)
    named={*idx,*(p['character_guid'] for p in left_out)};odd['death_of_an_unknown_player']+=sum(len(x['words'])!=2 or x['words'][1] not in named for x in odd_deaths)
    for relation in relations:
        t,k,v=relation['time_ms'],relation['killer_guid'],relation['victim_guid'];p=relation['rpc_payload'] or {}
        # The killer may be gone already: a fire or trap still kills after its owner left the match.
        need(available(v,t) and (v not in lifecycle or t<lifecycle[v]['destroyed_ms']),'unsupported replay layout: correlated kill after terminal Destroyed')
        dt,_,d,dk=relation['fatal_damage']
        e=d.get('EquippableUsed');wg=e.get('NetGuid') if isinstance(e,dict) else e;wc,wn,ws=equip(wg);reg=(d.get('RegionalDamage') or '').replace('regional_damage__','')
        kills.append({'time_ms':t,'killer':idx[k],'victim':idx[v],'killer_guid':k,'victim_guid':v,'weapon':wn,'weapon_class':wc,'weapon_guid':wg,'weapon_name_source':ws,'headshot':reg=='headshot','regional':reg,'bone':d.get('DamagedBone'),'wallbang':bool(d.get('IsWallPenetration')),'multikill_level':p.get('MultikillLevel'),'round':round_of(t)['number'],'fatal_damage_rpc':dk,'fatal_damage_dt_ms':dt-t,'vrf_character_death_ms':relation['envelope']['time_ms'],'evidence':relation['evidence']})
    ults=[(e['time_ms'],e['words'][0]) for e in env if e['group']=='characterUltimateUsed'];odd['ultimate_without_known_player']+=sum(g not in idx for t,g in ults);ults=[row for row in ults if row[1] in idx]
    res=collections.defaultdict(list);alive={g:[] for g in slot};possession={g:[] for g in slot}
    for g in slot:
        seq=sorted((t,val) for t,val in poss[ps[g]] if available(g,t));cur=None
        for t,val in seq:
            if val!=g and cur is None:cur=(t,val)
            elif val==g and cur is not None:possession[g].append([cur[0],t-1,cur[1],(spawned.get(cur[1]) or {}).get('cls')]);cur=None
        if cur:possession[g].append([cur[0],generations[g]['end_ms'] if g in generations else duration,cur[1],(spawned.get(cur[1]) or {}).get('cls')])
        fatal_times=sorted(x['time_ms'] for x in [*kills,*unmatched_deaths] if x['victim_guid']==g)
        for kt in fatal_times:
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
            for kt in (t for t in fatal_times if r['start_ms']<=t<=r['end_ms']):
                if current is None or current>kt:odd['second_death_without_recorded_revival']+=1;current=kt-1  # known alive only at that moment
                alive[g].append([current,kt-1]);rev=[t for t in res[g] if kt<t<=r['end_ms']];current=rev[0] if rev else None
            if current is not None:alive[g].append([current,r['end_ms']])
        if g in generations:
            alive[g]=intervals_intersect(alive[g],[[generations[g]['start_ms'],generations[g]['end_ms']]])
        else:  # Not there yet, or gone for good: nobody is alive without their body.
            alive[g]=intervals_intersect(alive[g],[[opens[g][0]['time_ms'],lifecycle[g]['available_until_ms'] if g in lifecycle else duration]])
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
    gun=[];nongun=0;unlinked_shot_context=0;damage_by=collections.defaultdict(list);used=set();numbers=set();unusable=set();unmatched_point=[]
    for i,(t,v,p,kind) in enumerate(damage):
        if kind=='point':damage_by[(t,p.get('DamagerPlayerState'))].append((i,v,p))
    for t,pk,s in sorted(shots,key=lambda x:(x[0],x[2].get('effect_id') or 0)):
        fps=s.get('firing_player_state')
        if fps is None:nongun+=1;continue
        candidates=[g for g in groups.get(fps,()) if available(g,t)]
        if len(candidates)!=1:odd['shot_without_one_active_shooter']+=1;continue
        g=candidates[0];ctx=shot_context.get((pk,s.get('effect_id')))
        if ctx is None:unlinked_shot_context+=1
        elif ctx!=g:odd['shot_effect_of_another_player']+=1;continue
        fault=shot_fault(s,t,duration)
        if fault:odd[fault]+=1;continue
        if s['effect_id'] in numbers:odd['shot_with_a_used_number']+=1;continue  # Everything of a shot is found by its number.
        numbers.add(s['effect_id'])
        e=s.get('equippable') or {};loc=[s['location'][k] for k in 'xyz'];dirs=[[v[k] for k in 'xyz'] for v in s['attack_vectors']];imp=[]
        for di,v,p in damage_by.get((t,fps),[]):
            if di in used:continue
            vectors=hit_vectors(p,man['schema_version']);best=None
            if vectors is None:unusable.add(di);continue
            point,origin,normal=vectors
            for direction in dirs:
                delta=[point[k]-loc[k] for k in range(3)];along=sum(delta[k]*direction[k] for k in range(3));perp=math.dist(point,[loc[k]+direction[k]*along for k in range(3)])
                if best is None or perp<best[0]:best=(perp,along)
            if best[0]>1:continue
            if math.dist(origin,loc)>0.02:odd['hit_with_another_origin']+=1;continue
            dealt=p.get('DamageDealt')
            if type(dealt) not in (int,float) or not 0<=dealt<math.inf or not unit(normal) or round(best[1],3)<=0:unusable.add(di);continue
            used.add(di)
            imp.append({'point_cm':point,'normal':[round(v,6) for v in normal],'victim_guid':v,'victim_player':idx.get(v,-1),'victim_class':(spawned.get(v) or {}).get('cls'),'bone':p.get('DamagedBone'),'regional':(p.get('RegionalDamage') or '').replace('regional_damage__',''),'damage':dealt,'killed':bool(p.get('DamageKilledTarget')),'wall_penetration':bool(p.get('IsWallPenetration')),'along_ray_cm':round(best[1],3),'perp_to_ray_cm':round(best[0],4)})
        gun.append({'t_ms':t,'effect_id':s['effect_id'],'effect_class':effect if (effect:=shot_class.get((pk,s['effect_id'])) or '').startswith('/Game/') else None,'shooter':idx[g],'shooter_guid':slot[g],'shooter_player_state':fps,'weapon_guid':e.get('net_guid'),'weapon':e.get('name'),'weapon_class':e.get('class_path'),'fire_mode':s.get('fire_mode'),'ammo_after':s.get('ammo_remaining'),'num_projectiles':s.get('num_projectiles'),'burst_index':s.get('burst_shot_number'),'tracer_option':s.get('tracer_option'),'origin_cm':loc,'aim_rot_deg':{'pitch':s['rotation']['pitch'],'yaw':s['rotation']['yaw']},'bullet_dirs':dirs,'impacts':imp})
        if g in generations:gun[-1]['native_shooter_guid']=g
    odd['hit_without_usable_values']+=len(unusable-used)
    for i,(t,v,p,kind) in enumerate(damage):
        if kind=='point' and i not in used:unmatched_point.append({'time_ms':t,'victim_guid':v,'damager_player_state':p.get('DamagerPlayerState'),'killed':bool(p.get('DamageKilledTarget'))})
    def code(g):return spawned[g]['cls'].split('/')[3]
    def short(g):return '%s #%d'%(code(g),g)
    events=[{'time_ms':r['start_ms'],'kind':'RoundStart','player':-1,'other_player':-1,'label':'Round %d phase3 start'%r['number']} for r in rounds]
    for k in kills:
        tag=k['weapon']+(', headshot' if k['headshot'] else '')+(', wallbang' if k['wallbang'] else '')
        for kind,player,other,label in [('Kill',k['killer'],k['victim'],'%s killed %s (%s)'%(short(k['killer_guid']),short(k['victim_guid']),tag)),('Death',k['victim'],k['killer'],'%s killed by %s (%s)'%(short(k['victim_guid']),short(k['killer_guid']),tag))]:events.append({'time_ms':k['time_ms'],'kind':kind,'player':player,'other_player':other,'label':label})
    plants=[];defuses=[];unowned=0
    for t,fn,p in sorted(bomb,key=lambda row:row[:2]):
        if fn in SPIKE_RPCS:
            # These three only support the side rules, so one without a player is counted, not refused.
            who=p.get(SPIKE_RPCS[fn]);owner=who if who in idx else instig.get(who);kind,text=SPIKE_EVENTS[fn]
            if owner in idx:events.append({'time_ms':t,'kind':kind,'player':idx[owner],'other_player':-1,'label':text+short(owner)})
            else:unowned+=1
        elif fn=='BombPlantedRPC':
            who=p['BombPlanter'];owner=who if who in idx else instig.get(who);
            if owner not in idx:odd['plant_without_known_player']+=1;continue
            events.append({'time_ms':t,'kind':'SpikePlant','player':idx[owner],'other_player':-1,'label':'Spike planted by '+short(owner)});plants.append({'time_ms':t,'planter_guid':who,'player':idx[owner],'location_cm':[p['PlantLocation'][k] for k in 'xyz'],'plant_site':p.get('PlantSite') or 0,'plant_site_source':'recorded' if p.get('PlantSite') is not None else 'default omitted'})
        else:
            who=p['DefusingCharacter'];owner=who if who in idx else instig.get(who);
            if owner not in idx:odd['defuse_without_known_player']+=1;continue
            events.append({'time_ms':t,'kind':'SpikeDefuse','player':idx[owner],'other_player':-1,'label':'Spike defused by '+short(owner)});defuses.append({'time_ms':t,'defuser_guid':who,'player':idx[owner]})
    odd['plants_differ_from_event_list']+=abs(len(plants)-sum(e['group']=='spikePlanted' for e in env));odd['defuses_differ_from_event_list']+=abs(len(defuses)-sum(e['group']=='spikeDefused' for e in env))
    for t in [e['time_ms'] for e in env if e['group']=='spikeExploded']:
        laid=[x for x in plants if x['time_ms']<=t and round_of(x['time_ms']) is round_of(t)]
        events.append({'time_ms':t,'kind':'SpikeExplode','player':laid[-1]['player'] if laid else -1,'other_player':-1,'label':'Spike exploded'+(', planted by '+short(chars[laid[-1]['player']]) if laid else ''),'source':'vrf spikeExploded'})
    teams=match_teams(recorded,rounds,[{'state':ps[g],'times':tracks[g]['t'],'xs':tracks[g]['x'],'ys':tracks[g]['y'],'revivals':sorted(t for pawn in by_slot[g] for t in res[pawn])} for g in chars],kills,events,switches=[t for t,p in phases if p==6],deaths=unmatched_deaths)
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
    order={'RoundStart':0,'SpikePickup':1,'SpikePlantStart':1,'SpikePlant':1,'SpikeDefuseStart':2,'SpikeDefuse':2,'SpikeExplode':2,'Ultimate':3,'Kill':4,'Death':5};events.sort(key=lambda e:(e['time_ms'],order[e['kind']],e['player']))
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
        players.append({'index':i,'character_guid':g,'player_state_guid':ps[g],'controller_guid':pc[g]['ctrl'],'class_path':spawned[g]['cls'],'agent_codename':code(g),'agent_name':code(g),'agent_name_inferred':False,'agent_name_source':'recorded asset codename; display name unavailable',**teams['players'][i],'is_recording_player':False,'color_argb':colors[i],'label':'%s · #%d'%(code(g),g),'spawn_location_cm':[spawned[g]['loc'][k] for k in 'xyz'],'kills':sum(k['killer']==i for k in kills),'deaths':sum(k['victim']==i for k in kills),'track_samples':len(d['t']),'track_first_ms':d['t'][0],'track_last_ms':d['t'][-1],'alive':alive_by_slot[g],'resurrections_ms':[t for pawn in pawns for t in res[pawn]],'possessing_other_pawn':[interval for pawn in pawns for interval in possession[pawn]],'pov_bands':bands[g],'crouch_held_toggles':[[t,int(v)] for pawn in pawns for t,v in crouch[pawn] if available(pawn,t)],'equipment':equipment[g],'shot_times_ms':[s['t_ms'] for s in gun if s['shooter_guid']==g]})
    for player in players:
        root=player['character_guid']
        player['player_state_join_basis']=pc[root]['join_basis'];player['actor_lifecycle']=lifecycle.get(root) if root not in generations else None
        if root in generations:player['actor_generations']=[generations[g] for g in by_slot[root]]
    counts={'players':len(players),'rounds':len(rounds),'kills':len(kills),'events':len(events),'gunfire':len(gun),'non_gun_effects':nongun,'impacts':sum(len(s['impacts']) for s in gun),'ultimate_events_raw':len(ults),'ultimate_timeline_markers':len(groups),'track_samples':sum(len(d['t']) for d in tracks.values())}
    doc={'schema':'mvm-match-data-1','source_replay_sha256':replay_sha,'replay_build':man['replay_build'],'parser_version':man['parser_version'],'parser_schema_version':man['schema_version'],'duration_ms':duration,'recording_player_guid':None,'recording_player_basis':'No decoded replay-owner field; user selection hints do not establish packet ownership.','eye_offset_cm':None,'pov_horizontal_fov':None,'coordinates':'UE left-handed Z-up cm, capsule centre root. App native=(x,-y,z); yaw=wrap(90+yaw).','alive_rule':'Derived closed ms intervals: phase3 start through fatal kill RPC minus1; revival only primary-pawn re-possession corroborated within1000ms by a recorded characterUltimateUsed, or a recorded life change that reports the same pawn alive again after its fatal event and before the round end phase. Movement presence never establishes alive.','pov_band_rule':'0 absent;1 camera root/view angles only in alive, cut-free movement coverage. No first-person weapon windows exist.','team_evidence':teams['evidence'],'notes':['Player names/account ids/opaque player information are neither retained nor emitted.','Agent names are source asset codenames.','Teams, sides, round winners and the score carry their own source: recorded, inferred or unknown.','Camera eye height/FOV are explicit external presentation conventions, not measured on this replay.','Recorded damage bones are labels only; no animation/bone pose reconstruction is claimed.','Raw ultimate events can include multiple entries for one action; nearby entries share one timeline marker.'],'supported_segments':[],'rounds':rounds,'players':players,'kills':kills,'events':events,'spike_plants':plants,'spike_defuses':defuses,'side_switch_phase_ms':[t for t,p in phases if p==6],'vrf_switch_teams_ms':[e['time_ms'] for e in env if e['group']=='switchTeams'],'player_tracks':{'file':'player-tracks.bin','endianness':'little','header':'MVMTRK1\\0,uint32 version1,uint32 players; int32 guid,int32 count,int64 offset per player','block':'int32 time,uint32 tick,int32 x/y/z in1/100cm,uint16 yaw/pitch,uint8 flags per player (struct of arrays),8-byte padding','flags':{'bit0':'latest recorded CrouchHeld input','bit1':'cut before sample: first,gap>250ms,tick not advancing,round start,teleport>10m,terminal actor close'}},'counts':counts}
    gdoc={'schema':'mvm-gunfire-1','source_replay_sha256':replay_sha,'parser_version':man['parser_version'],'coordinates':'UE left-handed Z-up cm; firing origin and bullet directions recorded; muzzle position unavailable.','fields':{'bullet_dirs':'recorded attack vectors including spread/recoil','impacts':'point damage linked by same-ms damager player state,ray distance<=1cm,origin distance<=0.02cm; world misses have no invented endpoints'},'count':len(gun),'non_gun_effects':nongun,'events':gun}
    if generations:
        doc['alive_rule']+=' Replaced actors contribute only within their source-bounded generation.'
        doc['player_tracks']['flags']['bit1']+=',actor replacement'
        gdoc['fields']['native_shooter_guid']='Recorded primary actor within the firing PlayerState generation. The shooter GUID still names the stable track slot.'
    doc.update(phase_controller_actor_guid=phase_controller_actor_guid,phase_controller_basis='Unique decoded actor with complete prior phase3/4/5 rounds and optional final source-EOF prefix; phase3 agrees with every consecutive envelope roundStarted within 0..50 ms.')
    if left_out:doc['players_left_out']=left_out
    if unmatched_deaths:doc['deaths_without_kill']=unmatched_deaths
    calls_left_out=len(kill_rpc)-sum(x['rpc_payload'] is not None for x in relations)
    if calls_left_out:doc['kill_calls_left_out']=calls_left_out
    if unowned:doc['spike_events_without_player']=unowned
    write(out/'match-data.json',doc);write(out/'gunfire.json',gdoc);outputs={n:{'sha256':sha(out/n),'bytes':(out/n).stat().st_size} for n in ('match-data.json','player-tracks.bin','gunfire.json')}
    inputs.update(manifest={'path':str(export/'manifest.json'),'sha256':sha(export/'manifest.json'),'bytes':(export/'manifest.json').stat().st_size},replay={'path':str(pathlib.Path(a.vrf).resolve()),'sha256':replay_sha,'bytes':pathlib.Path(a.vrf).stat().st_size})
    report={'schema':'mvm-source-match-manifest-1','builder':'tools/replaykit/build_stream_match.py','builder_sha256':sha(__file__),'parser_version':man['parser_version'],'parser_schema_version':man['schema_version'],'inputs':inputs,'outputs':outputs,'counts':counts,'left_out':dict(sorted((+odd).items())),'unread_optional_fields':sorted('%s %s'%x for x in unread),'checks':['Source replay SHA256 equals export manifest','%d source-joined PlayerStates with corroborated primary pawn possession'%len(players),'Phase3 sequence agrees with envelope roundStarted','Every kill has matching fatal damage credit and envelope pawn pair/time','Movement samples retain exact position hundredths and raw16bit angles without downsampling','Cut flags preserve gaps, tick regressions, round starts, teleports and primary pawn replacement','No recording owner,cosmetics,bone pose or first-person weapon inferred','Teams %s; %d of %d rounds have a winner'%(teams['evidence']['status'],sum(r['winner'] is not None for r in rounds),len(rounds))],'movement_cuts':dict(cuts),'teleports':teleports,'unmatched_point_damage':unmatched_point,'shots_without_effect_context':unlinked_shot_context,'elapsed_seconds':round(time.monotonic()-start,3),'peak_working_set_bytes':budget.peak,'limitations':['No native rendering/runtime parity test performed',*(['No decoded recording owner'] if teams['evidence']['status']!='unavailable' else ['Teams unknown: '+teams['evidence']['reason'],'No decoded recording owner']),'No measured eye height/FOV or first-person weapon clip','Unmatched point damage is retained as evidence only; no fabricated shot linkage','Alive/camera coverage are explicit derived intervals, not a decoded alive-state channel']}
    write(out/'manifest.json',report);print(json.dumps({'out':str(out),'counts':counts,'outputs':outputs,'movement_cuts':dict(cuts),'unmatched_point_damage':len(unmatched_point),'seconds':report['elapsed_seconds'],'peak_working_set_bytes':budget.peak},indent=1))

if __name__=='__main__':main()
