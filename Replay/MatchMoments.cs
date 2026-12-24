namespace ValorantMvm;
enum MomentKind{MultiKill,FirstBlood,Clutch,UltimateKill,HeadshotStreak,Wallbang,SpikePlant,SpikeDefuse}
// One highlight found in the whole-match data. [StartMs, EndMs] spans its events (first to last); Id is its index in MatchMoments.Find's
// list (time order). Derived = built from a rule over recorded facts (clutch alive counts + round winner, the ult + kill window);
// Basis says what is recorded and what is inferred. Jump / clip ranges add a fixed 2 s lead-in and 2 s tail, chosen for editing.
sealed record MatchMoment(int Id,MomentKind Kind,long StartMs,long EndMs,int Player,int Round,int Count,string Badge,string Title,string Detail,string Basis,bool Derived,int Priority)
{
 public const long LeadMs=2000,TailMs=2000;
 public long JumpMs=>Math.Max(0,StartMs-LeadMs);
 public ReplayWorkArea ClipRange(long durationMs)=>new ReplayWorkArea(StartMs-LeadMs,EndMs+TailMs).ClampTo(0,durationMs);
 public uint Argb=>MatchMoments.KindArgb(Kind,Count);
}
// Moments finder over MatchData (whole match, read-only). Every moment is computed from the pinned recorded data:
// - Multi-kill: a player's kills inside one round (2K, 3K, 4K; 5 or more = ACE). Round bounds come from recorded phase changes (phase
//   meanings inferred). The recorded per-kill MultikillLevel agrees (--verify-loop-moments checks it).
// - First blood: the first kill of each round.
// - Clutch (derived): the kill that leaves a team with one player alive while at least one enemy is alive (recorded alive intervals,
//   resurrections included), and that team won the round (recorded or inferred). Rounds with a living player of unknown team have none. Only the first time a team is down to one counts, and only
//   if that player stays last alive for at least ClutchMinMs (chosen) before the round ends: an immediate trade is not a clutch.
// - Ult + kill (derived): kills by the same player within 15 s of their recorded ultimate event (one per shown ultimate marker), same round.
//   The window is chosen; ultimate durations are not recorded.
// - Headshot streak: 3 or more of a player's kills in a row with the recorded headshot flag, inside one round.
// - Wallbang: a kill whose fatal damage carries the recorded wall-penetration flag (bIsWallPenetration).
// - Spike plant / defuse: the recorded events.
static class MatchMoments
{
 public const long UltimateWindowMs=15000,ClutchMinMs=1000;public const int HeadshotStreakMin=3;const string RoundBasis="round bounds from recorded phase changes; phase meanings inferred";
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MatchData,IReadOnlyList<MatchMoment>> cache=new();
 public static IReadOnlyList<MatchMoment> For(MatchData m)=>cache.GetValue(m,Find);
 public static uint KindArgb(MomentKind kind,int count)=>kind switch
 {
  MomentKind.MultiKill=>count>=5?0xFFF2C14Eu:0xFF61C5B5u,MomentKind.FirstBlood=>0xFFE57373u,MomentKind.Clutch=>0xFFD18CF0u,MomentKind.UltimateKill=>0xFF6EB6FFu,
  MomentKind.HeadshotStreak=>0xFFC9D3DCu,MomentKind.Wallbang=>0xFFF0965Au,MomentKind.SpikePlant=>0xFFE8B84Au,_=>0xFF4CC38Au
 };
 public static string KindLabel(MomentKind kind)=>kind switch{MomentKind.MultiKill=>"Multi-kills",MomentKind.FirstBlood=>"First bloods",MomentKind.Clutch=>"Clutches",MomentKind.UltimateKill=>"Ult + kill",MomentKind.HeadshotStreak=>"Headshot streaks",MomentKind.Wallbang=>"Wallbangs",MomentKind.SpikePlant=>"Spike plants",_=>"Spike defuses"};
 // "Reyna #1306" when two players share the agent, else "Reyna".
 public static string Name(MatchData m,int i)
 {
  if(i<0||i>=m.Players.Count)return "World";var p=m.Players[i];var agent=TimelineInk.Agent(p.Label);
  return m.Players.Count(o=>TimelineInk.Agent(o.Label)==agent)>1?$"{agent} {TimelineInk.Tag(p.Label)}":agent;
 }
 static string Seconds(long ms)=>(ms/1000d).ToString("0.0",TimelineInk.Inv)+" s";
 static string Agents(MatchData m,int player)=>player>=0&&player<m.Players.Count&&m.Players[player].AgentNameInferred?" · agent name inferred from the codename":"";
 public static IReadOnlyList<MatchMoment> Find(MatchData m)
 {
  var found=new List<MatchMoment>();
  void Add(MomentKind kind,long start,long end,int player,int round,int count,string badge,string title,string detail,string basis,bool derived,int priority)=>found.Add(new(0,kind,start,end,player,round,count,badge,title,detail,basis+Agents(m,player),derived,priority));
  string N(int i)=>Name(m,i);
  foreach(var r in m.Rounds)
  {
   var deaths=m.Deaths.Where(k=>k.TimeMs>=r.StartMs&&k.TimeMs<=r.EndMs).OrderBy(k=>k.TimeMs).ToArray();if(deaths.Length==0)continue;
   // Self-kills and deaths without a known killer remain deaths for alive/clutch analysis, but are not offensive highlights.
   var kills=deaths.Where(k=>k.Killer>=0&&k.Killer!=k.Victim).ToArray();
   if(kills.Length>0){var fb=kills[0];Add(MomentKind.FirstBlood,fb.TimeMs,fb.TimeMs,fb.Killer,r.Number,1,"FB",$"{N(fb.Killer)} · first blood",$"First kill of round {r.Number}: {N(fb.Killer)} › {N(fb.Victim)} · {fb.Weapon}{(fb.Headshot?" · headshot":"")}",$"Recorded kill, the first of its round ({RoundBasis})",false,2);}
   foreach(var g in kills.GroupBy(k=>k.Killer).Where(g=>g.Count()>=2))
   {
    var list=g.ToArray();var n=list.Length;var badge=n>=5?"ACE":$"{n}K";
    Add(MomentKind.MultiKill,list[0].TimeMs,list[^1].TimeMs,g.Key,r.Number,n,badge,$"{N(g.Key)} · {(n>=5?"ACE":badge)}",$"{n} kills in {Seconds(list[^1].TimeMs-list[0].TimeMs)}, round {r.Number}: {string.Join(", ",list.Select(k=>N(k.Victim)))}",$"Recorded kills in one round ({RoundBasis})",false,n>=5?9:n==4?8:n==3?6:3);
   }
   foreach(var team in new[]{'A','B'})
   {
    if(r.Winner!=team)continue;
    foreach(var k in deaths)
    {
     if(m.Players.Any(p=>!MatchTeams.Known(p.Team)&&m.IsAlive(p.Index,k.TimeMs)))break;
     var mates=m.Players.Where(p=>p.Team==team&&m.IsAlive(p.Index,k.TimeMs)).Select(p=>p.Index).ToArray();var foes=m.Players.Count(p=>p.Team!=team&&m.IsAlive(p.Index,k.TimeMs));
     if(mates.Length>1)continue;if(mates.Length==0||foes==0)break;
     var lone=mates[0];var end=Math.Max(k.TimeMs,r.EndPhaseMs>0?Math.Min(r.EndPhaseMs,r.EndMs):deaths[^1].TimeMs);if(end-k.TimeMs<ClutchMinMs)break;
     var after=kills.Count(x=>x.TimeMs>k.TimeMs&&x.Killer==lone);var survived=m.IsAlive(lone,end-1);
     Add(MomentKind.Clutch,k.TimeMs,end,lone,r.Number,foes,$"1v{foes}",$"{N(lone)} · 1v{foes} clutch",$"Last alive vs {foes} from {TimelineInk.Clock(k.TimeMs)} · {after} kill{(after==1?"":"s")} after · {(survived?"survived":"died")} · round won ({r.WinReason}{(r.WinnerInferred?" inferred":"")})",
      $"Derived: alive counts from recorded kills and alive intervals; round winner {(r.WinnerInferred?"inferred":"recorded")}; last alive for {ClutchMinMs/1000} s or more (chosen)",true,7);
     break;
    }
   }
  }
  foreach(var u in m.TimelineEvents.Where(e=>e.Kind==MatchEventKind.Ultimate))
  {
   if(m.RoundAt(u.TimeMs) is not { } r)continue;var limit=Math.Min(u.TimeMs+UltimateWindowMs,r.EndMs);
   var kills=m.Kills.Where(k=>k.Killer!=k.Victim&&k.Killer==u.Player&&k.TimeMs>=u.TimeMs&&k.TimeMs<=limit).OrderBy(k=>k.TimeMs).ToArray();if(kills.Length==0)continue;
   Add(MomentKind.UltimateKill,u.TimeMs,kills[^1].TimeMs,u.Player,r.Number,kills.Length,$"ULT+{kills.Length}",$"{N(u.Player)} · ult + {(kills.Length==1?"kill":kills.Length+" kills")}",$"Ultimate at {TimelineInk.Clock(u.TimeMs)}, then {kills.Length} kill{(kills.Length==1?"":"s")} within {Seconds(kills[^1].TimeMs-u.TimeMs)}: {string.Join(", ",kills.Select(k=>N(k.Victim)))}",
    $"Derived: recorded ultimate event + kills within {UltimateWindowMs/1000} s (window chosen; ultimate durations are not recorded)",true,5);
  }
  // a player's run of consecutive headshot kills across the match, cut into one clip per round (a run spanning rounds is a stat, not a clip)
  foreach(var p in m.Players)
  {
   var run=new List<MatchKill>();var own=m.Kills.Where(k=>k.Killer!=k.Victim&&k.Killer==p.Index).OrderBy(k=>k.TimeMs).ToList();
   void Flush()
   {
    foreach(var part in run.GroupBy(k=>m.RoundAt(k.TimeMs)?.Number??0).Where(g=>g.Count()>=HeadshotStreakMin))
    {
     var list=part.ToArray();var whole=run.Count>list.Length?$" (part of {run.Count} in a row across rounds {m.RoundAt(run[0].TimeMs)?.Number}–{m.RoundAt(run[^1].TimeMs)?.Number})":"";
     Add(MomentKind.HeadshotStreak,list[0].TimeMs,list[^1].TimeMs,p.Index,part.Key,list.Length,$"HS×{list.Length}",$"{N(p.Index)} · {list.Length} headshots in a row",$"{list.Length} headshot kills in a row in round {part.Key}{whole}: {string.Join(", ",list.Select(k=>N(k.Victim)))}",$"Recorded kills with the recorded headshot flag in one round ({RoundBasis})",false,4);
    }
    run.Clear();
   }
   foreach(var k in own){if(k.Headshot)run.Add(k);else Flush();}Flush();
  }
  foreach(var k in m.Kills.Where(k=>k.Killer!=k.Victim&&k.Wallbang))
  {
   var r=m.RoundAt(k.TimeMs);
   Add(MomentKind.Wallbang,k.TimeMs,k.TimeMs,k.Killer,r?.Number??0,1,"WALL",$"{N(k.Killer)} · wallbang kill",$"{N(k.Killer)} › {N(k.Victim)} through a wall · {k.Weapon}{(k.Headshot?" · headshot":"")}{(r is null?"":$" · round {r.Number}")}",
    "Recorded kill with the recorded wall-penetration flag on its fatal damage",false,4);
  }
  foreach(var e in m.Events.Where(e=>e.Kind is MatchEventKind.SpikePlant or MatchEventKind.SpikeDefuse))
  {
   var plant=e.Kind==MatchEventKind.SpikePlant;var r=m.RoundAt(e.TimeMs);
   Add(plant?MomentKind.SpikePlant:MomentKind.SpikeDefuse,e.TimeMs,e.TimeMs,e.Player,r?.Number??0,1,plant?"PLANT":"DEFUSE",$"{N(e.Player)} · spike {(plant?"planted":"defused")}",$"Spike {(plant?"planted":"defused")}{(r is null?"":$" in round {r.Number}")}","Recorded spike event",false,plant?1:2);
  }
  return [..found.OrderBy(x=>x.StartMs).ThenByDescending(x=>x.Priority).ThenBy(x=>x.Player).Select((x,i)=>x with{Id=i})];
 }
 // Navigation targets (Next / Previous kill or event): the selected player's kills, or every kill and death, spike plant / defuse and shown
 // ultimate marker. The playhead goes LeadMs before the event, like a marker click.
 public static long[] KillTimes(MatchData m,int player)=>[..m.Kills.Where(k=>k.Killer==player).Select(k=>k.TimeMs).Distinct().Order()];
 public static long[] EventTimes(MatchData m)=>[..m.Deaths.Select(k=>k.TimeMs).Concat(m.TimelineEvents.Where(e=>e.Kind is MatchEventKind.SpikePlant or MatchEventKind.SpikeDefuse or MatchEventKind.Ultimate).Select(e=>e.TimeMs)).Distinct().Order()];
 // The event whose jump target (event - lead, never before 0) is the next one after (direction > 0) or before (< 0) the playhead.
 public static long? Step(IReadOnlyList<long> eventTimes,long now,int direction,long lead=MatchMoment.LeadMs)
 {
  if(direction>0){foreach(var t in eventTimes)if(Math.Max(0,t-lead)>now)return t;return null;}
  for(var i=eventTimes.Count-1;i>=0;i--)if(Math.Max(0,eventTimes[i]-lead)<now)return eventTimes[i];return null;
 }
}
// The playback loop: In / Out marks [In, Out) for playback only; renders use the work area. A mark may be
// set on its own: the loop then waits for the other one ("incomplete") and runs only when both exist at least MinMs apart.
// Arming with no usable region seeds DefaultMs.
static class PlaybackLoop
{
 // The shortest loop that runs is a tenth of a second (three frames of a 30 fps render); a loop armed with nothing to go on
 // gets six seconds.
 public const long MinMs=100,DefaultMs=6000;
 public static bool Usable(long? start,long? end)=>start is { } s&&end is { } e&&e-s>=MinMs;
 // In at t: an Out at or before it is dropped, never invented; the loop waits for a new Out.
 public static (long? In,long? Out) WithIn(long? start,long? end,long t,long min,long max){var s=Math.Clamp(t,min,max);return(s,end is { } e&&e>s?e:null);}
 // Out at t: an In at or after it is dropped.
 public static (long? In,long? Out) WithOut(long? start,long? end,long t,long min,long max){var e=Math.Clamp(t,min,max);return(start is { } s&&s<e?s:null,e);}
 // Both marks at once: crossing marks swap roles, Out is pushed to at least In + MinMs, all
 // inside the replay.
 public static ReplayWorkArea Range(long a,long b,long min,long max)
 {
  var lo=Math.Clamp(Math.Min(a,b),min,Math.Max(min,max-MinMs));var hi=Math.Clamp(Math.Max(Math.Max(a,b),lo+MinMs),lo+1,max);return new(lo,hi);
 }
 // The region a loop switched on with no usable range gets: the active campath's first..last key (2+ keys,
 // at least MinMs) else the playhead + DefaultMs. A lone In or Out keeps its place and gets DefaultMs on its open side.
 // Near the replay end the region is shortened, never moved off the user's mark or the playhead.
 public static ReplayWorkArea Seed(long? start,long? end,IReadOnlyList<long> campathKeys,long playhead,long min,long max)
 {
  if(start is { } s)return Range(s,Math.Min(max,s+DefaultMs),min,max);if(end is { } e)return Range(Math.Max(min,e-DefaultMs),e,min,max);
  if(campathKeys.Count>=2&&campathKeys[^1]-campathKeys[0]>=MinMs)return Range(campathKeys[0],campathKeys[^1],min,max);
  return Range(playhead,Math.Min(max,playhead+DefaultMs),min,max);
 }
 // Playback moved from prev to t (only while playing and not scrubbing; a paused playhead past Out is left alone). At or past Out goes
 // back to In: a continuous crossing keeps the overshoot modulo the length so the wrap is
 // seamless; a playhead that was already past Out (sought there while playing) lands on In. Before In is not fought: the lead-in plays.
 public static long Advance(long prev,long t,ReplayWorkArea loop)=>t<loop.EndMs?t:prev<loop.EndMs?loop.StartMs+(t-loop.EndMs)%Math.Max(1,loop.DurationMs):loop.StartMs;
 // Loop status: where the playhead is relative to the loop.
 public static string Where(long t,ReplayWorkArea loop)=>t>=loop.EndMs?"after the loop":t>=loop.StartMs?"in the loop":"ahead of the loop";
}
