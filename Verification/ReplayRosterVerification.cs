using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace ValorantMvm;

// CPU only, synthetic matches in a temporary folder: 1 to 10 players, uneven, partly or fully unknown teams, sides, winners and score, a flat map, named stand-in agents and an
// unknown gun. No replay, game data, window or installed preview is read.
static class ReplayRosterVerification
{
 const long Duration=20000;
 static string Sha(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
 static JsonArray Pair(long a,long b)=>new(a,b);
 internal sealed class Sample:IDisposable
 {
  internal readonly string Root=Path.Combine(Path.GetTempPath(),"mvm-roster-"+Guid.NewGuid().ToString("N"));
  internal readonly JsonObject Match;internal byte[] Tracks;internal JsonObject Manifest=new();internal JsonObject? LeftOut;
  internal Sample(string teams,(int Killer,int Victim)[] kills)
  {
   Directory.CreateDirectory(Path.Combine(Root,"source-match"));var players=new JsonArray();var count=teams.Length;
   using var bin=new MemoryStream();using var w=new BinaryWriter(bin);w.Write("MVMTRK1\0"u8);w.Write(1u);w.Write((uint)count);const int samples=2;var block=25*samples+6;
   for(var i=0;i<count;i++){w.Write(100+i);w.Write(samples);w.Write((long)(16+16*count+i*block));}
   for(var i=0;i<count;i++)
   {
    w.Write(0);w.Write((int)Duration);w.Write(1u);w.Write(2u);foreach(var axis in new[]{i*10000,500,20000}){w.Write(axis);w.Write(axis);}for(var k=0;k<4;k++)w.Write((ushort)0);w.Write((byte)3);w.Write((byte)1);w.Write(new byte[6]);
    var death=Array.FindIndex(kills,k=>k.Victim==i);var alive=death<0?new JsonArray(Pair(0,Duration)):new JsonArray(Pair(0,KillTime(death)-1));
    players.Add(new JsonObject{["index"]=i,["character_guid"]=100+i,["player_state_guid"]=200+i,["agent_codename"]=i==0?"Hunter":"Wushu",["agent_name"]=i==0?"Hunter":"Wushu",["agent_name_inferred"]=false,["team"]=teams[i].ToString(),["team_inferred"]=false,
     ["is_recording_player"]=false,["color_argb"]=4293368917,["label"]="Player #"+i,["track_samples"]=samples,["track_first_ms"]=0,["track_last_ms"]=Duration,["alive"]=alive,["pov_bands"]=new JsonArray(new JsonArray(0,Duration,0)),
     ["crouch_held_toggles"]=new JsonArray(),["equipment"]=new JsonArray(new JsonArray(0,300+i,"NewRifle","/Game/Equippables/Guns/Rifles/NewRifle/NewRifle","recorded class short name","NewCurrentEquippable")),["shot_times_ms"]=new JsonArray(),["possessing_other_pawn"]=new JsonArray()});
   }
   Tracks=bin.ToArray();var events=new JsonArray(Event(0,"RoundStart",-1,-1));
   for(var i=0;i<kills.Length;i++){events.Add(Event(KillTime(i),"Kill",kills[i].Killer,kills[i].Victim));events.Add(Event(KillTime(i),"Death",kills[i].Victim,kills[i].Killer));}
   Match=new(){["schema"]="mvm-match-data-1",["source_replay_sha256"]=new string('a',64),["duration_ms"]=Duration,["recording_player_guid"]=null,["eye_offset_cm"]=null,["pov_horizontal_fov"]=null,["supported_segments"]=new JsonArray(),["players"]=players,
    ["rounds"]=new JsonArray(new JsonObject{["number"]=1,["start_ms"]=0,["end_ms"]=Duration}),["events"]=events,["counts"]=new JsonObject{["track_samples"]=samples*count},
    ["kills"]=new JsonArray([..kills.Select((k,i)=>(JsonNode)new JsonObject{["time_ms"]=KillTime(i),["killer"]=k.Killer,["victim"]=k.Victim,["weapon"]="Vandal",["headshot"]=false})])};
   if(teams.All(t=>t=='?'))Match["team_evidence"]=new JsonObject{["status"]="unavailable"};
  }
  // Equal rounds over the match; each ends 1 s after its middle and carries the given fields.
  internal void SetRounds(params JsonObject[] rows)
  {
   var length=Duration/rows.Length;var events=Match["events"]!.AsArray();foreach(var e in events.Where(e=>(string)e!["kind"]! =="RoundStart").ToArray())events.Remove(e);
   for(var i=0;i<rows.Length;i++)
   {
    var start=i*length;rows[i]["number"]=i+1;rows[i]["start_ms"]=start;rows[i]["end_ms"]=i==rows.Length-1?Duration:start+length-1;rows[i]["end_phase_ms"]=start+length/2+1000;
    events.Insert(Enumerable.Range(0,events.Count+1).First(k=>k==events.Count||(long)events[k]!["time_ms"]!>=start),Event(start,"RoundStart",-1,-1));
   }
   Match["rounds"]=new JsonArray([..rows]);
  }
  internal void Add(long time,string kind,int player){var events=Match["events"]!.AsArray();events.Insert(Enumerable.Range(0,events.Count+1).First(k=>k==events.Count||(long)events[k]!["time_ms"]!>time),Event(time,kind,player,-1));}
  internal Sample Evidence(string status,int[]? unresolved=null,string? reason=null,bool named=false)
  {
   Match["team_evidence"]=new JsonObject{["status"]=status,["reason"]=reason,["unresolved_players"]=new JsonArray([..(unresolved??[]).Select(i=>(JsonNode)i)]),["names"]=named?new JsonObject{["A"]="Red",["B"]="Blue"}:new JsonObject()};return this;
  }
  // A death nobody is named for: the spike, a fall, or a kill whose hit was not found.
  internal Sample Fall(int player,long time,bool dies=true)
  {
   if(dies)Match["players"]![player]!["alive"]=new JsonArray(Pair(0,time-1));if(Match["deaths_without_kill"] is not JsonArray rows)Match["deaths_without_kill"]=rows=new JsonArray();
   rows.Add(new JsonObject{["time_ms"]=time,["victim"]=player});return this;
  }
  static long KillTime(int i)=>5000+i*1000;
  static JsonObject Event(long time,string kind,int player,int other)=>new(){["time_ms"]=time,["kind"]=kind,["player"]=player,["other_player"]=other,["label"]=kind};
  // The pack as the preparation writes it, with every pin taken from the files on disk.
  internal ReplayPack Read(Action<JsonObject>? change=null)
  {
   var folder=Path.Combine(Root,"source-match");JsonObject File_(string name,byte[] bytes){File.WriteAllBytes(Path.Combine(folder,name),bytes);return new(){["file"]="source-match/"+name,["sha256"]=Sha(bytes)};}
   var layer=new JsonObject{["match-data.json"]=File_("match-data.json",JsonSerializer.SerializeToUtf8Bytes(Match)),["player-tracks.bin"]=File_("player-tracks.bin",Tracks),
    ["gunfire.json"]=File_("gunfire.json",JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-gunfire-1",source_replay_sha256=new string('a',64),count=0,events=Array.Empty<int>()}))};
   layer["manifest.json"]=File_("manifest.json",JsonSerializer.SerializeToUtf8Bytes(new{outputs=new[]{"match-data.json","player-tracks.bin","gunfire.json"}.ToDictionary(n=>n,n=>new{sha256=(string)layer[n]!["sha256"]!}),left_out=LeftOut}));
   var n=Match["players"]!.AsArray().Count;var kills=Match["kills"]!.AsArray();
   Manifest=new(){["schema"]="mvm-replay-pack-1",["id"]="synthetic",["build"]="++Ares-Core+release-99.01",["replay_sha256"]=new string('a',64),["replay_bytes"]=1,["duration_ms"]=Duration,["map"]=new JsonObject{["codename"]="Jam",["name"]="Jam",["package"]="/Game/Maps/Jam/Jam"},
    ["replay"]=new JsonObject{["file"]="replay.vrf",["sha256"]=new string('a',64)},["layers"]=new JsonObject{["match"]=layer},["recording_player"]=new JsonObject{["character_guid"]=null},["conventions"]=new JsonObject{["eye_offset_cm"]=64,["pov_horizontal_fov"]=103},
    ["counts"]=new JsonObject{["players"]=n,["rounds"]=Match["rounds"]!.AsArray().Count,["kills"]=kills.Count,["self_kills"]=0,["track_samples"]=2*n,["weapon_windows"]=0,["shots"]=0,["impacts"]=0,["events"]=new JsonObject([..Match["events"]!.AsArray().GroupBy(e=>(string)e!["kind"]!).Select(g=>KeyValuePair.Create(g.Key,(JsonNode?)g.Count()))])}};
   change?.Invoke(Manifest);return ReplayPacks.ReadReplayBytes(Path.Combine(Root,"replay-manifest.json"),JsonSerializer.SerializeToUtf8Bytes(Manifest));
  }
  // The first form of the recorded ability effects: one play per player, no pin to the match file.
  internal PackLayer Effects(int players)
  {
   var bytes=JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-recorded-ability-effects-1",source_replay_sha256=new string('a',64),duration_ms=Duration,participants=Enumerable.Range(0,players).Select(i=>new{character_guid=100+i,player=i}),
    effects=Enumerable.Range(0,players).Select(i=>new{time_ms=1000+i,character_guid=100+i,player=i,kind="play",effect_id=i+1,path="/Game/Characters/Hunter/S0/Ability_E/FXC_Test",path_basis="recorded",stop_ms=(long?)null}),resources=Array.Empty<int>()});
   var path=Path.Combine(Root,"recorded-effects-"+players+".json");File.WriteAllBytes(path,bytes);return new(path,Sha(bytes),JsonSerializer.SerializeToElement(new{effects=players,resources=0}));
  }
  // A match on its own flat map: no PC has a map of that name, so none takes its place.
  internal ReplayPack ReadFlat()=>Read(m=>
  {
   m["map"]=new JsonObject{["codename"]="Nowhere",["name"]="Nowhere",["package"]="/Game/Maps/Nowhere/Nowhere"};
   m["preparation"]=new JsonObject{["schema"]="mvm-replay-preparation-receipt-1",["map_inventory"]=null,["version_tested"]=false,["stand_ins"]=new JsonObject{["map"]=FlatMap("Nowhere"),["agents"]=new JsonArray()}};
  });
  internal MatchData Load(){var pack=Read();return MatchData.Load(pack.MatchDirectory,pack);}
  internal JsonObject FlatMap(string codename="Jam",bool placeholder=true)
  {
   var folder=Path.Combine(Root,"flat-map");Directory.CreateDirectory(folder);var scene=Encoding.ASCII.GetBytes("synthetic scene");File.WriteAllBytes(Path.Combine(folder,"flat-map.glb"),scene);
   var bytes=JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-map-pack-1",codename,name=codename,placeholder,note="synthetic",scene=new{file="flat-map.glb",sha256=Sha(scene),leaves=1},layers=new{}});
   File.WriteAllBytes(Path.Combine(folder,"flat-map.json"),bytes);return new(){["file"]="flat-map/flat-map.json",["sha256"]=Sha(bytes)};
  }
  public void Dispose()=>Directory.Delete(Root,true);
 }
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();
  void Require(bool ok,string name){if(!ok)throw new InvalidOperationException(name);checks.Add(name);}
  void Refused(Action action,string name){try{action();}catch(Exception e)when(e is InvalidDataException or InvalidOperationException or KeyNotFoundException){checks.Add(name);return;}throw new InvalidOperationException("Accepted: "+name);}
  using(var three=new Sample("AAB",[(0,2),(2,1)]))
  {
   var match=three.Load();var strip=new PlayersStrip();var seq=new SequencerTimeline();
   Require(match.Players.Count==3&&match.TrackSamples==6&&match.SameTeam(0,1)==true&&match.SameTeam(0,2)==false&&match.RecordingPlayer==-1,"A 2 v 1 match loads with its recorded teams");
   Require(ViewerSide.Ally(match,0,1)&&!ViewerSide.Ally(match,0,2)&&ViewerSide.Ally(match,0,-1)&&ViewerSide.Ally(match,-1,2),"Effects are shown from the viewed player's side; an unknown owner or viewer has the ally look");
   Require(match.Sample(2,0)is{Alive:true}&&!match.IsAlive(2,5000)&&match.IsAlive(0,Duration),"Every player of a small match has their own track and life");
   TimelineFeed.Show(match,seq,strip,1,true);strip.Measure(new Size(900,60));strip.Arrange(new Rect(0,0,900,60));seq.Measure(new Size(900,240));seq.Arrange(new Rect(0,0,900,240));
   var chips=Enumerable.Range(0,4).Select(i=>strip.ChipRectForChecks(i)).ToArray();
   Require(chips.Take(3).All(c=>c is{Width:>0})&&chips[3]is null&&strip.Selected==1,"The player strip draws one chip per player");
   var seen=new HashSet<int>();for(var i=0;i<3;i++){strip.Cycle(1);seen.Add(strip.Selected);}Require(seen.SetEquals([0,1,2]),"Next player visits every player of uneven teams once");
   Require(TimelineFeed.Markers(match).Length>=2&&TimelineFeed.Players(match).Select(p=>(p.Kills,p.Deaths)).SequenceEqual([(1,0),(0,1),(1,1)]),"The timeline carries both kills and each player's count");
   Require(match.EquipmentAt(0,10)=="NewRifle"&&GeneralPovWeapon.EquipmentCode("NewRifle")=="AK"&&GeneralPovWeapon.EquipmentCode("SomethingElse")is null,"An unknown rifle keeps its recorded name and is drawn as the default rifle");
   GeneralPovWeapon.RegisterGun("AbilityGun","/Game/Characters/Deadeye/S0/AbilityGun");GeneralPovWeapon.RegisterGun("Vandal","/Game/Equippables/Guns/Sidearms/X/X");
   Require(GeneralPovWeapon.EquipmentCode("AbilityGun")is null&&GeneralPovWeapon.EquipmentCode("Vandal")=="AK","Ability weapons and known guns are never replaced");
  }
  using(var one=new Sample("?",[])){var match=one.Load();var strip=new PlayersStrip();TimelineFeed.Show(match,new SequencerTimeline(),strip,0);strip.Cycle(1);Require(match.Players.Count==1&&strip.Selected==0&&!MatchTeams.Known(match.Players[0].Team),"A custom game with one player and no teams loads");}
  using(var nine=new Sample("AAAABBBBB",[(0,4)]))Require(nine.Load().Players.Count==9,"A match one player left loads as 4 v 5");
  foreach(var teams in new[]{"?","AB","AAB","AAAABBBBB","AAAAABBBBB"})using(var sample=new Sample(teams,[]))
  {
   var pack=sample.Read();var n=teams.Length;var data=RecordedAbilityEffects.Load(sample.Effects(n),pack);
   Require(data.Effects.Count==n&&data.Effects.Select(e=>e.Player).SequenceEqual(Enumerable.Range(0,n)),$"The recorded ability effects of a match with {n} player{(n==1?"":"s")} load");
   if(n>1)Refused(()=>RecordedAbilityEffects.Load(sample.Effects(n-1),pack),$"Recorded ability effects of {n-1} player{(n==2?"":"s")} are refused in a match with {n}");
  }
  using(var ten=new Sample("AAAAABBBBB",[(0,5)]))Require(ten.Load().Players.Count==10,"A full match loads");
  using(var eleven=new Sample("AAAAABBBBBB",[]))Refused(()=>eleven.Load(),"Eleven players are refused");
  using(var none=new Sample("",[]))Refused(()=>none.Load(),"A match without players is refused");
  using(var friendly=new Sample("AAB",[(0,1),(0,2)])){var match=friendly.Load();Require(match.SameTeamKills==1&&match.Kills.Count==2,"An imported match with a team kill loads and counts it");}
  using(var mixed=new Sample("A?B",[]))
  {
   Refused(()=>mixed.Load(),"Half-known teams without evidence are refused");mixed.Evidence("unavailable",[1]);Refused(()=>mixed.Load(),"Known teams next to an unavailable team source are refused");
   mixed.Evidence("inferred",[]);Refused(()=>mixed.Load(),"A player without a team who is not listed is refused");mixed.Evidence("inferred",[0]);Refused(()=>mixed.Load(),"A listed player who is not the unknown one is refused");
   mixed.Evidence("inferred",[1]);var match=mixed.Load();var strip=new PlayersStrip();TimelineFeed.Show(match,new SequencerTimeline(),strip,0);strip.Measure(new Size(900,60));strip.Arrange(new Rect(0,0,900,60));
   double Left(int i)=>strip.ChipRectForChecks(i)!.Value.X;
   Require(match.SameTeam(0,1)is null&&match.SameTeam(0,2)==false&&Left(0)<Left(2)&&Left(2)<Left(1)&&strip.DividersForChecks==2,"One player without a team stands apart, after both teams");
   Require(TimelineInk.TeamNote(TimelineFeed.Players(match)[1])=="Team unknown"&&TimelineFeed.Players(match)[1].ColorArgb==TimelineInk.NoTeam,"A player without a team is grey and never shown as A or B");
  }
  Require(MatchTeams.LooksAllied(null)&&MatchTeams.LooksAllied(true)&&!MatchTeams.LooksAllied(false),"An unknown relation is drawn like the viewer's own team, known relations keep their look");
  JsonObject Round(string? attackers,string? winner,string source,string reason,(int A,int B)? score)=>new(){["attackers"]=attackers,["attackers_source"]=attackers is null?"unknown":source,["winner"]=winner,["win_reason"]=reason,["winner_source"]=winner is null?"unknown":source,["score"]=score is { } v?new JsonObject{["A"]=v.A,["B"]=v.B}:null};
  JsonObject[] Played(string source)=>[Round("A","B",source,"defuse",(0,1)),Round("A","A",source,"detonate",(1,1)),Round("B",null,source,"unknown",null),Round("B","A",source,"elimination",null)];
  using(var named=new Sample("AAB",[]).Evidence("recorded",named:true))
  {
   named.SetRounds(Played("recorded"));var match=named.Load();
   Require(match.Rounds.Select(r=>(r.Winner,r.Attackers,r.WinnerInferred,r.Score)).SequenceEqual([('B','A',false,(0,1)),('A','A',false,(1,1)),('?','B',true,null),('A','B',false,((int,int)?)null)]),"Recorded sides, winners and the score load, and the score stops at the unknown winner");
   Require(TimelineFeed.RoundText(match,100)=="Round 1 of 4 · Red 0–0 Blue · Red attacks"&&TimelineFeed.RoundText(match,4999)=="Round 1 of 4 · Red 0–1 Blue · Red attacks"&&TimelineFeed.RoundText(match,10100)=="Round 3 of 4 · Red 1–1 Blue · Blue attacks","The round line gives the score so far and the attacking side by the recorded names");
   Require(TimelineFeed.RoundText(match,14999)=="Round 3 of 4 · Blue attacks"&&TimelineFeed.RoundText(match,19999)=="Round 4 of 4 · Blue attacks","No score is shown after a round whose winner is unknown");
   var rounds=TimelineFeed.Rounds(match);
   Require(rounds.Select(r=>r.WinnerArgb).SequenceEqual([TimelineInk.TeamB,TimelineInk.TeamA,0u,TimelineInk.TeamA])&&rounds.Select(r=>r.Score).SequenceEqual(["0–1","1–1","",""])&&rounds[0].Facts.SequenceEqual(["Red attacks","Blue won · defuse","Score Red 0–1 Blue"])&&rounds[2].Facts.SequenceEqual(["Blue attacks","Winner unknown"]),"The round bars carry the winner's colour, the score and the reason");
   var strip=new PlayersStrip();TimelineFeed.Show(match,new SequencerTimeline(),strip,0);strip.SetTeams(("Red","attacks"),("Blue","defends"));strip.Measure(new Size(900,60));strip.Arrange(new Rect(0,0,900,60));var shown=strip.CaptionsForChecks();
   Require(shown.Count==2&&shown[0] is{Team:'A',Name:"Red",Side:"attacks"}&&shown[0].Rect.Right<=strip.ChipRectForChecks(0)!.Value.X&&shown[1] is{Team:'B',Side:"defends"}&&shown[1].Rect.X>=strip.ChipRectForChecks(2)!.Value.Right,"Each team's chips stand next to its name and side");
   strip.Measure(new Size(300,60));strip.Arrange(new Rect(0,0,300,60));Require(strip.CaptionsForChecks().Count==0,"The names give way when the strip is narrow");
   Require(TimelineInk.TeamNote(TimelineFeed.Players(match)[0])=="Team Red: recorded","The hover note names a recorded team");
   named.Match["rounds"]![1]!["score"]!["A"]=2;Refused(()=>named.Load(),"A score that does not follow from the winners is refused");
  }
  using(var worked=new Sample("AAB",[]).Evidence("inferred"))
  {
   worked.SetRounds(Played("inferred"));var match=worked.Load();
   Require(match.Rounds[0] is{WinnerInferred:true,AttackersInferred:true}&&TimelineFeed.RoundText(match,4999)=="Round 1 of 4 · Team A 0–1 Team B · Team A attacks · inferred"&&TimelineFeed.Rounds(match)[0].Facts[1]=="Team B won · defuse (inferred)","Sides and winners that were worked out say so");
  }
  using(var unknown=new Sample("???",[]).Evidence("unavailable",reason:"No round start shows two separate groups of players."))
  {
   var match=unknown.Load();var strip=new PlayersStrip();TimelineFeed.Show(match,new SequencerTimeline(),strip,0);strip.Measure(new Size(900,60));strip.Arrange(new Rect(0,0,900,60));
   Require(TimelineFeed.RoundText(match,100)=="Round 1 of 1 · Teams unknown"&&match.ScoreAt(19000)is null&&strip.DividersForChecks==0&&TimelineFeed.Rounds(match)[0] is{WinnerArgb:0,Score:""}&&TimelineFeed.Rounds(match)[0].Facts.Contains(match.TeamsUnknownReason),"Unknown teams show no side, score or split, and give the reason");
   unknown.SetRounds(Round(null,"A","inferred","elimination",(1,0)));Refused(()=>unknown.Load(),"A winner without teams is refused");
  }
  foreach(var (teams,listed,expected) in new[]{("AAB",Array.Empty<int>(),1),("AAB?",new[]{3},0)})using(var last=new Sample(teams,[(2,0)]).Evidence("recorded",listed))
  {
   last.SetRounds(Round("A","A","recorded","elimination",(1,0)));var match=last.Load();var clutches=MatchMoments.Find(match).Where(m=>m.Kind==MomentKind.Clutch).ToArray();
   Require(clutches.Length==expected&&(expected==0||clutches[0].Player==1&&clutches[0].Count==1&&!clutches[0].Detail.Contains("inferred",StringComparison.Ordinal)),expected==1?"The last living player of the winning side has a clutch":"A living player without a team rules a clutch out");
  }
  using(var fall=new Sample("AAB",[(0,2)]).Fall(1,8000))
  {
   fall.Match["kill_calls_left_out"]=1;fall.Match["players_left_out"]=new JsonArray(new JsonObject{["agent_codename"]="Wushu"});fall.LeftOut=new(){["shot_from_an_unknown_gun"]=2,["shot_without_usable_values"]=1,["hit_with_another_origin"]=1,["a_later_counter"]=7};
   var match=fall.Load();
   Require(match.Kills.Count==1&&match.Events.Count==3&&match.Deaths.Select(k=>(k.TimeMs,k.Killer,k.Victim)).SequenceEqual([(5000L,0,2),(8000L,-1,1)]),"A death without a known killer is told after the kills and changes none of them");
   Require(match.LeftOut is{Kills:1,Shots:3,Hits:1,Deaths:0,Ultimates:0,Plants:0,Defuses:0}&&match.LeftOut.Agents.SequenceEqual(["Wushu"]),"What the preparation left out is read with its counts");
   Require(TimelineFeed.Players(match).Select(p=>(p.Kills,p.Deaths)).SequenceEqual([(1,0),(0,1),(0,1)]),"It counts as a death of its player and as nobody's kill");
   var seq=new SequencerTimeline{AllKillsVisible=true};TimelineFeed.Show(match,seq,new PlayersStrip(),1);var shown=seq.SelectedEventsForChecks;
   Require(shown.Count==1&&shown[0].TimeMs==8000&&shown[0].Killer==-1&&shown[0].Label=="Death: unknown"&&seq.MatchEventMarksForChecks==2,"The timeline marks it and names no killer");
   Require(MatchMoments.EventTimes(match).SequenceEqual([5000L,8000])&&MatchMoments.Find(match).All(m=>m.Player>=0)&&AgentKitStates.OwnerEndMs(match,1,1000,9000)==8000,"Next event stops at it, no highlight belongs to nobody, and its player's effects end with it");
   fall.Fall(1,9000,false);match=fall.Load();Require(match.Deaths.Count==2&&match.LeftOut.Deaths==1,"A second death of a dead player is not shown twice, only counted");
  }
  using(var outside=new Sample("AAB",[]).Fall(3,8000,false))Refused(()=>outside.Load(),"A death of a player outside the roster is refused");
  using(var living=new Sample("AAB",[]).Fall(1,8000,false))Refused(()=>living.Load(),"A death of a player who lives on is refused");
  using(var lone=new Sample("AAB",[]).Evidence("recorded").Fall(0,5000))
  {
   lone.SetRounds(Round("A","A","recorded","elimination",(1,0)));var moments=MatchMoments.Find(lone.Load());
   Require(moments.Count==1&&moments[0] is{Kind:MomentKind.Clutch,Player:1,Count:1},"A death without a known killer leaves the last player of a side alone, and is no first blood");
  }
  using(var spike=new Sample("AB",[]))
  {
   spike.Add(100,"SpikePickup",0);spike.Add(3000,"SpikePlantStart",0);spike.Add(4000,"SpikePlant",0);spike.Add(5000,"SpikeDefuseStart",1);spike.Add(9000,"SpikeExplode",-1);var match=spike.Load();
   Require(match.Events.Count==6&&match.TimelineEvents.Select(e=>e.Kind).SequenceEqual([MatchEventKind.RoundStart,MatchEventKind.SpikePlant,MatchEventKind.SpikeExplode])&&TimelineFeed.Markers(match).Length==1,"Spike pickup, plant start, defuse start and explosion load without new timeline marks");
   spike.Add(9500,"SpikePickup",-1);Refused(()=>spike.Load(),"A spike pickup by nobody is refused");
  }
  using(var wrong=new Sample("AB",[(0,1)]))
  {
   wrong.Match["kills"]![0]!["killer"]=2;wrong.Match["events"]![1]!["player"]=2;Refused(()=>wrong.Load(),"A kill by a player outside the roster is refused");
  }
  using(var flat=new Sample("AB",[]))
  {
   var before=ReplayPacks.Active;var chosen=RenderSettings.ChosenQuality;
   try
   {
    RenderSettings.Quality=2;ReplayPacks.Activate(flat.ReadFlat());
    Require(RenderSettings.TracingProblem is not null&&!RenderSettings.PathTraced&&RenderSettings.Quality==0&&RenderSettings.ChosenQuality==2,"On a flat map a render is a Fast one instead of a failed one, and the chosen quality is kept");
   }
   finally{ReplayPacks.Activate(before);RenderSettings.Quality=chosen;}
   Require(RenderSettings.TracingProblemOf(ReplayPacks.Pitt) is null&&RenderSettings.TracingProblemOf(null) is null,"A map with its light keeps every quality");
  }
  using(var header=new Sample("AB",[])){header.Tracks[12]=3;Refused(()=>header.Load(),"A track file for another number of players is refused");}
  using(var flat=new Sample("AB",[]))
  {
   JsonObject Receipt(JsonObject? map,params string[] agents)=>new(){["schema"]="mvm-replay-preparation-receipt-1",["map_inventory"]=null,["version_tested"]=false,["stand_ins"]=new JsonObject{["map"]=map,["agents"]=new JsonArray([..agents.Select(a=>(JsonNode)a)])}};
   var pack=flat.Read(m=>m["preparation"]=Receipt(flat.FlatMap(),"Phoenix","NewAgent"));
   Require(pack is{MapName:"Lotus",MapPin:null,VersionTested:false,StandIns:{FlatMap:{Flat:true,Placeholder:true,Name:"Lotus"},Agents.Count:2}},"A match prepared without its map reads its own flat map and the missing agents");
   Require(flat.Read(m=>{m["build"]="++Ares-Core+release-13.11";m["preparation"]=Receipt(flat.FlatMap());})is{VersionTested:true}&&flat.Read(m=>{m["build"]="++Ares-Core+release-13.110";m["preparation"]=Receipt(flat.FlatMap());})is{VersionTested:false},"A match prepared before its game version was tested is not called untested");
   var note=StudioLauncher.StandInNote(pack,pack.StandIns!.FlatMap!)!;
   Require(note.Contains("Not tested with this game version.",StringComparison.Ordinal)&&note.Contains("Lotus is not prepared on this PC",StringComparison.Ordinal)&&note.Contains("Prepare this match",StringComparison.Ordinal)&&note.Contains("NewAgent",StringComparison.Ordinal),"The card says what stands in and what to do");
   Refused(()=>flat.Read(m=>m["preparation"]=Receipt(null,"Phoenix")),"A receipt without a map and without a flat map is refused");
   Refused(()=>flat.Read(m=>m["preparation"]=Receipt(flat.FlatMap("Triad"))),"A flat map of another map is refused");
   Refused(()=>flat.Read(m=>m["preparation"]=Receipt(flat.FlatMap(placeholder:false))),"A flat map that claims to be the real map is refused");
   Refused(()=>flat.Read(m=>{var map=flat.FlatMap();map["sha256"]=new string('0',64);m["preparation"]=Receipt(map);}),"A changed flat map is refused");
   Refused(()=>flat.Read(m=>{var map=flat.FlatMap();map["file"]="../flat-map.json";m["preparation"]=Receipt(map);}),"A flat map outside its pack is refused");
   Refused(()=>flat.Read(m=>m["preparation"]=Receipt(flat.FlatMap(),"../x")),"A malformed agent name is refused");
   Require(StudioLauncher.StandInNote(ReplayPacks.Pearl,ReplayPacks.Pitt)is null,"A fully prepared match has no note");
  }
  return checks;
 }
}
