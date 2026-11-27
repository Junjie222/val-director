using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Synthesizes a match timeline, player strip, moments and Clip Hunter feed directly from captured sandbox
// SceneObjects (e.g. Valorant-Source recordings) when all original base-demo players are hidden.
// Normal .vrf replay projects (where base-demo players are visible) return null and stay 100% unchanged.
sealed class SandboxMatchFeed
{
 internal sealed record SandboxKill(long TimeMs,int Killer,int Victim,string Weapon,bool Headshot,double? DistanceM,double? SpeedMps,double? FlickDegPerS);

 static readonly Dictionary<string,string> AgentDisplayNames=new(StringComparer.OrdinalIgnoreCase)
 {
  ["Clay"]="Raze",["Pandemic"]="Viper",["Vampire"]="Reyna",["Wushu"]="Jett",["Thorne"]="Sage",
  ["Smonk"]="Omen",["Hunter"]="Sova",["Gumshoe"]="Cypher",["Phoenix"]="Phoenix",["Sarge"]="Brimstone",
  ["Breach"]="Breach",["Killjoy"]="Killjoy",["Guide"]="Skye",["Stealth"]="Yoru",["Rift"]="Astra",
  ["Grenadier"]="KAY/O",["Deadeye"]="Chamber",["Sprinter"]="Neon",["BountyHunter"]="Fade",["Mage"]="Harbor",
  ["AggroBot"]="Gekko",["Cable"]="Deadlock",["Sequoia"]="Iso",["Sloane"]="Clove",["Iris"]="Clove",
  ["Nox"]="Vyse",["Cashew"]="Tejo",["Terra"]="Waylay"
 };
 public static string AgentDisplayName(string code)=>AgentDisplayNames.TryGetValue(code,out var mapped)?mapped:code;

 static readonly Regex ParenName=new(@"\(([^()]{1,48})\)\s*$",RegexOptions.CultureInvariant);
 static readonly Regex BotNum=new(@"\bBot\s+(\d+)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

 public long ClipStartMs {get;}
 public long ClipEndMs {get;}
 public IReadOnlyList<SceneObject> Actors {get;}
 public TimelineRound[] Rounds {get;}
 public TimelinePlayer[] Players {get;}
 public TimelineMarker[] Markers {get;}
 public IReadOnlyList<SandboxKill> Kills {get;}
 public IReadOnlyList<MatchMoment> Moments {get;}
 public IReadOnlyList<HunterRow> HunterRows {get;}
 public string Signature {get;}

 SandboxMatchFeed(long clipStartMs,long clipEndMs,IReadOnlyList<SceneObject> actors,TimelineRound[] rounds,TimelinePlayer[] players,TimelineMarker[] markers,IReadOnlyList<SandboxKill> kills,IReadOnlyList<MatchMoment> moments,IReadOnlyList<HunterRow> hunterRows,string signature)
 {
  ClipStartMs=clipStartMs;ClipEndMs=clipEndMs;Actors=actors;Rounds=rounds;Players=players;Markers=markers;Kills=kills;Moments=moments;HunterRows=hunterRows;Signature=signature;
 }

 public int IndexOfActor(string? actorId)
 {
  if(string.IsNullOrEmpty(actorId))return -1;
  for(var i=0;i<Actors.Count;i++)if(Actors[i].Id==actorId)return i;
  return -1;
 }

 public string Name(int index)=>index>=0&&index<Players.Length?Players[index].Label:"World";
 public uint TeamColor(int index)=>index>=0&&index<Players.Length?Players[index].ColorArgb:TimelineInk.NoTeam;
 public long[] KillTimes(int playerIndex)=>[..Kills.Where(k=>k.Killer==playerIndex).Select(k=>k.TimeMs).Distinct().Order()];
 public long[] AllKillTimes()=>[..Kills.Select(k=>k.TimeMs).Distinct().Order()];

 public string KillText(long timeMs,int selectedIndex,bool onlySelected)
 {
  var k=Kills.FirstOrDefault(x=>x.TimeMs==timeMs&&(!onlySelected||x.Killer==selectedIndex));
  return k is null?"kill":$"{Name(k.Killer)} › {Name(k.Victim)} ({k.Weapon}{(k.Headshot?", headshot":"")})";
 }

 public static SandboxMatchFeed? TryBuild(MatchData match,IReadOnlyCollection<int>? hiddenPlayers,IReadOnlyList<SceneObject>? objects,ReplayWorkArea? workArea)
 {
  if(match.Players.Count==0||hiddenPlayers is not {Count:>0})return null;
  if(!Enumerable.Range(0,match.Players.Count).All(hiddenPlayers.Contains))return null;
  if(objects is not {Count:>0})return null;

  var visibleActors=objects.Where(o=>o.Kind=="actor"&&!o.Hidden&&o.Attachment=="world"&&o.Actor is not null).ToList();
  var povActors=visibleActors.Where(o=>o.Actor!.IsBot!=true).ToList();
  if(povActors.Count==0)return null;

  var primary=povActors[0];
  var span=SceneActors.TrackSpan(primary);
  var clipStart=span?.StartMs??workArea?.StartMs??0;
  var clipEnd=Math.Max(clipStart+1,span?.EndMs??workArea?.EndMs??match.DurationMs);

  // Exclude bots already killed before the clip began (e.g. pre-dead placeholders at clipStart - 1200 ms).
  static ActorAction? DeathOf(SceneObject o)=>o.Actor?.Actions?.FirstOrDefault(a=>a.Kind==ActorSettings.Death);
  static bool IsAllyBot(SceneObject o)=>o.Name.StartsWith("Ally",StringComparison.OrdinalIgnoreCase);

  var roster=new List<SceneObject>();
  roster.AddRange(povActors);
  roster.AddRange(visibleActors.Where(o=>o.Actor!.IsBot==true&&IsAllyBot(o)&&(DeathOf(o) is not { } d||d.TimeMs>=clipStart)));
  roster.AddRange(visibleActors.Where(o=>o.Actor!.IsBot==true&&!IsAllyBot(o)&&(DeathOf(o) is not { } d||d.TimeMs>=clipStart)));
  roster=roster.Distinct().ToList();

  var teams=new char[roster.Count];
  var deaths=new ActorAction?[roster.Count];
  var baseLabels=new string[roster.Count];
  for(var i=0;i<roster.Count;i++)
  {
   var o=roster[i];
   var isPov=o.Actor!.IsBot!=true;
   teams[i]=isPov||IsAllyBot(o)?'B':'A';
   var death=DeathOf(o);
   deaths[i]=death is not null&&death.TimeMs>=clipStart?death:null;
   baseLabels[i]=DisplayName(o,isPov);
  }

  // Disambiguate duplicate agent names among bots cleanly while preserving the POV actor's name.
  var labelCounts=baseLabels.GroupBy(x=>x,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.Count(),StringComparer.OrdinalIgnoreCase);
  var labels=new string[roster.Count];
  for(var i=0;i<roster.Count;i++)
  {
   if(labelCounts[baseLabels[i]]>1&&roster[i].Actor!.IsBot==true)
   {
    var m=BotNum.Match(roster[i].Name);
    labels[i]=m.Success?$"{baseLabels[i]} #{m.Groups[1].Value}":$"{baseLabels[i]} #{i+1}";
   }
   else labels[i]=baseLabels[i];
  }

  // Synthesize kills from in-clip deaths.
  var kills=new List<SandboxKill>();
  var deathOrder=Enumerable.Range(0,roster.Count).Where(i=>deaths[i] is not null).OrderBy(i=>deaths[i]!.TimeMs).ThenBy(i=>i).ToArray();
  foreach(var victimIdx in deathOrder)
  {
   var death=deaths[victimIdx]!;
   var deathMs=death.TimeMs;
   var headshot=death.Clip?.Contains("Head",StringComparison.OrdinalIgnoreCase)==true;
   var killerIdx=ResolveKiller(roster,teams,deaths,victimIdx,deathMs);
   var weapon=killerIdx>=0?SceneActors.WeaponName(roster[killerIdx].Actor!.EquippedAt(deathMs).Weapon):"Unknown";
   var (distM,speedMps,flick)=killerIdx>=0?MeasureKill(roster[killerIdx],roster[victimIdx],deathMs):(null,null,null);
   kills.Add(new(deathMs,killerIdx,victimIdx,weapon,headshot,distM,speedMps,flick));
  }

  var players=new TimelinePlayer[roster.Count];
  for(var i=0;i<roster.Count;i++)
  {
   var o=roster[i];
   var isPov=o.Actor!.IsBot!=true;
   var killCount=kills.Count(k=>k.Killer==i);
   var deathCount=kills.Count(k=>k.Victim==i);
   var aliveEnd=deaths[i]?.TimeMs??clipEnd;
   IReadOnlyList<(long Start,long End)> alive=aliveEnd>clipStart?[(clipStart,aliveEnd)]:[];
   players[i]=new TimelinePlayer(labels[i],TimelineInk.TeamColor(teams[i]),teams[i],killCount,deathCount,alive,IsRecording:isPov,AgentInferred:false,TeamInferred:false,Codename:o.Actor.Agent){IsSceneActor=true};
  }

  var rounds=new[]{new TimelineRound(1,clipStart,clipEnd)};
  var markers=kills.Select(k=>new TimelineMarker(k.TimeMs,k.Killer,k.Victim,MatchEventKind.Kill,k.Headshot?$"{k.Weapon} · headshot":k.Weapon)).ToArray();
  var moments=BuildMoments(kills,players);
  var hunterRows=BuildHunterRows(kills);
  var sig=BuildSignature(clipStart,clipEnd,roster,kills);
  return new SandboxMatchFeed(clipStart,clipEnd,roster,rounds,players,markers,kills,moments,hunterRows,sig);
 }

 static string DisplayName(SceneObject o,bool isPov)
 {
  if(isPov)return o.Name;
  var m=ParenName.Match(o.Name);
  if(m.Success&&!string.IsNullOrWhiteSpace(m.Groups[1].Value))return m.Groups[1].Value.Trim();
  return AgentDisplayNames.TryGetValue(o.Actor!.Agent,out var mapped)?mapped:o.Name;
 }

 static int ResolveKiller(List<SceneObject> roster,char[] teams,ActorAction?[] deaths,int victimIdx,long deathMs)
 {
  var victimTeam=teams[victimIdx];
  var candidates=new List<int>();
  for(var i=0;i<roster.Count;i++)
  {
   if(i==victimIdx||teams[i]==victimTeam)continue;
   if(deaths[i] is { } d&&d.TimeMs<=deathMs-100)continue;
   candidates.Add(i);
  }
  if(candidates.Count==0)return -1;

  // Prefer an opposing actor who fired near the death timestamp (small forward tolerance covers take-export alignment).
  int best=-1;long bestDelta=long.MaxValue;bool bestPov=false;
  foreach(var idx in candidates)
  {
   var shots=roster[idx].Actor!.Shots;
   if(shots is not {Count:>0})continue;
   long nearest=long.MaxValue;
   foreach(var s in shots)
   {
    if(s<deathMs-650||s>deathMs+250)continue;
    var delta=Math.Abs(deathMs-s);
    if(delta<nearest)nearest=delta;
   }
   if(nearest==long.MaxValue)continue;
   var isPov=roster[idx].Actor!.IsBot!=true;
   if(best<0||(isPov&&!bestPov&&nearest<=bestDelta+150)||(!bestPov||isPov)&&nearest<bestDelta)
   {
    best=idx;bestDelta=nearest;bestPov=isPov;
   }
  }
  if(best>=0)return best;

  // If the victim is an enemy and the POV actor is alive, attribute to the POV actor (e.g. knife / untimed kill).
  if(victimTeam=='A')
  {
   var pov=candidates.FirstOrDefault(i=>roster[i].Actor!.IsBot!=true,-1);
   if(pov>=0)return pov;
  }
  return candidates[0];
 }

 static (double? DistanceM,double? SpeedMps,double? FlickDegPerS) MeasureKill(SceneObject killer,SceneObject victim,long deathMs)
 {
  var kt=killer.Actor?.Track?.Decode();
  var vt=victim.Actor?.Track?.Decode();
  double? distM=null,speedMps=null,flick=null;
  if(kt is not null&&vt is not null)
  {
   var ks=kt.Sample(deathMs);
   var vs=vt.Sample(Math.Max(vt.StartMs,deathMs-30));
   var d=new Vector3D(ks.X-vs.X,ks.Y-vs.Y,ks.Z-vs.Z).Length;
   if(d<=15000)distM=Math.Round(d/100d,1);
  }
  if(kt is not null)
  {
   speedMps=Math.Round(kt.Sample(deathMs).Motion.Speed/100d,1);
   double peak=0;
   (double Yaw,double Pitch)? prev=null;
   for(var t=deathMs-250;t<=deathMs;t+=25)
   {
    var s=kt.Sample(t);
    var yaw=CameraMath.Wrap(90-s.Yaw);
    if(prev is { } p)
    {
     var dy=CameraMath.Wrap(yaw-p.Yaw);
     var dp=s.Pitch-p.Pitch;
     peak=Math.Max(peak,Math.Sqrt(dy*dy+dp*dp)/.025);
    }
    prev=(yaw,s.Pitch);
   }
   flick=Math.Round(peak);
  }
  return(distM,speedMps,flick);
 }

 static IReadOnlyList<MatchMoment> BuildMoments(List<SandboxKill> kills,TimelinePlayer[] players)
 {
  if(kills.Count==0)return [];
  var found=new List<MatchMoment>();
  string N(int i)=>i>=0&&i<players.Length?players[i].Label:"World";
  static string Sec(long ms)=>(ms/1000d).ToString("0.0",CultureInfo.InvariantCulture)+" s";
  void Add(MomentKind kind,long start,long end,int player,int count,string badge,string title,string detail,int priority)
   =>found.Add(new(0,kind,start,end,player,1,count,badge,title,detail,"Captured sandbox actor clip",false,priority));

  var fb=kills[0];
  Add(MomentKind.FirstBlood,fb.TimeMs,fb.TimeMs,fb.Killer,1,"FB",$"{N(fb.Killer)} · first blood",$"First kill of clip: {N(fb.Killer)} › {N(fb.Victim)} · {fb.Weapon}{(fb.Headshot?" · headshot":"")}",2);

  foreach(var g in kills.Where(k=>k.Killer>=0&&k.Killer!=k.Victim).GroupBy(k=>k.Killer).Where(g=>g.Count()>=2))
  {
   var list=g.ToArray();var n=list.Length;var badge=n>=5?"ACE":$"{n}K";
   Add(MomentKind.MultiKill,list[0].TimeMs,list[^1].TimeMs,g.Key,n,badge,$"{N(g.Key)} · {badge}",$"{n} kills in {Sec(list[^1].TimeMs-list[0].TimeMs)}: {string.Join(", ",list.Select(k=>N(k.Victim)))}",n>=5?9:n==4?8:n==3?6:3);
  }

  foreach(var g in kills.Where(k=>k.Killer>=0&&k.Killer!=k.Victim).GroupBy(k=>k.Killer))
  {
   var run=new List<SandboxKill>();
   void Flush()
   {
    if(run.Count>=MatchMoments.HeadshotStreakMin)
    {
     var list=run.ToArray();
     Add(MomentKind.HeadshotStreak,list[0].TimeMs,list[^1].TimeMs,g.Key,list.Length,$"HS×{list.Length}",$"{N(g.Key)} · {list.Length} headshots in a row",$"{list.Length} headshot kills in a row: {string.Join(", ",list.Select(k=>N(k.Victim)))}",4);
    }
    run.Clear();
   }
   foreach(var k in g){if(k.Headshot)run.Add(k);else Flush();}
   Flush();
  }

  return [..found.OrderBy(x=>x.StartMs).ThenByDescending(x=>x.Priority).ThenBy(x=>x.Player).Select((x,i)=>x with{Id=i})];
 }

 static IReadOnlyList<HunterRow> BuildHunterRows(List<SandboxKill> kills)
 {
  var rows=new List<HunterRow>(kills.Count);
  for(var i=0;i<kills.Count;i++)
  {
   var k=kills[i];
   var before=kills.Take(i).Where(o=>o.Killer==k.Killer).ToArray();
   rows.Add(new(i,k.TimeMs,1,k.Killer,k.Victim,k.Weapon,k.Headshot,false,k.DistanceM,k.SpeedMps,k.FlickDegPerS,null,before.Length+1,before.Length>0?k.TimeMs-before[^1].TimeMs:null));
  }
  return rows;
 }

 static string BuildSignature(long start,long end,List<SceneObject> roster,List<SandboxKill> kills)
  =>string.Create(CultureInfo.InvariantCulture,$"{start}:{end}|")+string.Join(",",roster.Select(o=>o.Id+":"+o.Name))+"|"+string.Join(",",kills.Select(k=>$"{k.TimeMs}:{k.Killer}>{k.Victim}:{k.Weapon}:{(k.Headshot?1:0)}"));
}
