using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// What the app shows against what was recorded, as numbers. Stored() reads the prepared match files a second time with its own reader;
// Raw() streams a finished decode of the replay itself (events.ndjson.gz, movement.ndjson.gz) and so also checks the preparation.
// Players are only ever named by index and agent; no name, account or match id is read out of the decode.
static class MatchHealthParity
{
 sealed class Row(string what,string unit,string basis,double tolerance=0)
 {
  long looked,equal,at=-1;double worst;bool measured;internal readonly List<double> Values=[];internal string Note="";
  internal void Add(double difference,long time){looked++;measured=true;if(difference<=tolerance)equal++;if(difference>worst){worst=difference;at=time;}}
  internal void Add(bool same,long time){looked++;if(same)equal++;else if(at<0)at=time;}
  internal HealthParity Done()=>new(what,looked,equal,measured?worst:null,unit,basis,Note,equal==looked?-1:at);
 }
 static double Turn(double a,double b)=>Math.Abs(CameraMath.Wrap(a-b));
 // Bones, as the drawn bodies have them; a match without prepared agents has none and those rows stay at 0 checked.
 internal static HealthParity[] Stored(ReplayPack pack,MatchData match,RecordedPlayers? bodies,ShotEvents shots)
 {
  const string file="prepared match file, read a second time";using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(pack.MatchDirectory,"match-data.json")));var d=doc.RootElement;var players=d.GetProperty("players").EnumerateArray().ToArray();
  var place=new Row("Player positions","cm",file,.0051);var aim=new Row("View direction (first person)","degrees",file,.001);var drawn=new Row("Drawn feet under the recorded place","cm",file,.05);var withheld=0;var bin=File.ReadAllBytes(Path.Combine(pack.MatchDirectory,"player-tracks.bin"));
  for(var p=0;p<players.Length;p++)
  {
   var n=BinaryPrimitives.ReadInt32LittleEndian(bin.AsSpan(20+16*p));var at=(int)BinaryPrimitives.ReadInt64LittleEndian(bin.AsSpan(24+16*p));int I(int block,int i)=>BinaryPrimitives.ReadInt32LittleEndian(bin.AsSpan(at+block*4*n+4*i));double A(int column,int i)=>BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(at+20*n+2*column*n+2*i))*360d/65536;
   for(var i=0;i<n;i++)
   {
    long t=I(0,i);if(match.Sample(p,t) is not { } s){withheld++;continue;}
    var x=I(2,i)/100d;var y=-(I(3,i)/100d);var z=I(4,i)/100d;place.Add((s.NativeRootCm-new Point3D(x,y,z)).Length,t);
    if(match.PovCamera(p,t,90) is { } camera)aim.Add(Math.Max(Turn(camera.Yaw,90+A(0,i)),Turn(camera.Pitch,A(1,i))),t);
    // Every body pose is costly to look up; an even part of them is enough for a fixed offset.
    if(i%40==0&&s.Alive&&bodies?.AnimationAt(p,t) is {IsDead:false} state){var root=RecordedPlayers.PresentationRoot(state);drawn.Add((root-new Point3D(x,y,z-RecordedSecondActor.CapsuleHalfHeightCm+RecordedPlayers.CrouchCapsuleReductionCm*state.Motion.CapsuleWeight)).Length,t);}
   }
  }
  if(withheld>0)place.Note=$"{withheld} single samples at round changes are left out by the app (no movement before or after them)";
  var guns=new Row("Held item at every change","",file);
  for(var p=0;p<players.Length;p++)
  {
   var rows=players[p].GetProperty("equipment").EnumerateArray().Select(e=>(T:e[0].GetInt64(),Name:e[2].GetString())).ToArray();
   for(var i=0;i<rows.Length;i++)if(i+1==rows.Length||rows[i+1].T>rows[i].T)guns.Add(match.EquipmentAt(p,rows[i].T)==rows[i].Name,rows[i].T);
  }
  var kills=new Row("Kills (time, killer, victim, gun)","",file);var recorded=d.GetProperty("kills").EnumerateArray().ToArray();
  for(var i=0;i<recorded.Length;i++){var k=recorded[i];kills.Add(i<match.Kills.Count&&match.Kills[i].TimeMs==k.GetProperty("time_ms").GetInt64()&&match.Kills[i].Killer==k.GetProperty("killer").GetInt32()&&match.Kills[i].Victim==k.GetProperty("victim").GetInt32()&&match.Kills[i].Weapon==k.GetProperty("weapon").GetString(),k.GetProperty("time_ms").GetInt64());}
  var fallen=new Row("Deaths with a falling body","","200 ms after each recorded death");foreach(var k in match.Kills)if(bodies is not null)fallen.Add(bodies.AnimationAt(k.Victim,Math.Min(match.DurationMs,k.TimeMs+200)) is {IsDead:true,DeathClip.Length:>0},k.TimeMs);
  if(bodies is null)fallen.Note="no agent bodies were loaded";
  var fire=new Row("Shots (time, shooter, gun, origin)","cm",file,.01);using(var g=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(pack.MatchDirectory,"gunfire.json"))))
  {
   var i=0;foreach(var e in g.RootElement.GetProperty("events").EnumerateArray())
   {
    var t=e.GetProperty("t_ms").GetInt64();if(i>=shots.All.Count){fire.Add(false,t);i++;continue;}var s=shots.All[i++];var o=e.GetProperty("origin_cm");
    fire.Add(s.TimeMs==t&&s.Shooter==e.GetProperty("shooter").GetInt32()&&s.Weapon==e.GetProperty("weapon").GetString()?(s.OriginCm-new Point3D(o[0].GetDouble(),-o[1].GetDouble(),o[2].GetDouble())).Length:double.MaxValue,t);
   }
  }
  var rounds=new Row("Round starts","",file);foreach(var r in d.GetProperty("rounds").EnumerateArray())rounds.Add(match.Rounds.FirstOrDefault(x=>x.Number==r.GetProperty("number").GetInt32())?.StartMs==r.GetProperty("start_ms").GetInt64(),r.GetProperty("start_ms").GetInt64());
  var spike=new Row("Spike plants and defuses","",file);foreach(var (name,kind) in new[]{("spike_plants",MatchEventKind.SpikePlant),("spike_defuses",MatchEventKind.SpikeDefuse)})if(d.TryGetProperty(name,out var list))foreach(var e in list.EnumerateArray()){var t=e.GetProperty("time_ms").GetInt64();spike.Add(match.Events.Any(x=>x.Kind==kind&&x.TimeMs==t&&(!e.TryGetProperty("player",out var who)||who.ValueKind!=JsonValueKind.Number||x.Player==who.GetInt32())),t);}
  var score=new Row("Rounds with a known winner","","match file");foreach(var r in match.Rounds)score.Add(MatchData.WinnerOf(r)!='?',r.StartMs);
  if(match.Rounds.All(r=>MatchData.WinnerOf(r)=='?'))score.Note="no round winner is in this match data, so no score can be shown";
  return[..new[]{place,drawn,aim,guns,kills,fallen,fire,rounds,spike,score}.Select(r=>r.Done())];
 }
 static int Guid(JsonElement p,string name)=>!p.TryGetProperty(name,out var v)?0:v.ValueKind==JsonValueKind.Number?v.GetInt32():v.ValueKind==JsonValueKind.Object&&v.TryGetProperty("net_guid",out var g)?g.GetInt32():0;
 static double N(JsonElement v,string name)=>v.GetProperty(name).GetDouble();
 internal static IEnumerable<string> Lines(string folder,string name)
 {
  var plain=Path.Combine(folder,name);using var raw=File.OpenRead(File.Exists(plain)?plain:plain+".gz");using var stream=File.Exists(plain)?(Stream)raw:new GZipStream(raw,CompressionMode.Decompress);using var reader=new StreamReader(stream);
  while(reader.ReadLine() is { } line)if(line.Length>2)yield return line;
 }
 static bool Is(string line,string type)=>line.StartsWith("{\"type\":\""+type+"\"",StringComparison.Ordinal);
 internal static HealthParity[] Raw(string folder,ReplayPack pack,MatchData match,RecordedPlayers? bodies,RecordedWeaponState? weapons,ShotEvents shots,Action<double,string>? boneError=null)
 {
  const string raw="replay decode";using(var manifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder,"manifest.json"))))if(!string.Equals(manifest.RootElement.GetProperty("source_sha256").GetString(),pack.ReplaySha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("This decode belongs to another replay.");
  var who=new Dictionary<int,int>();for(var p=0;p<match.Players.Count;p++)foreach(var g in match.CharacterGuids(p))who[g]=p;
  var place=new Row("Player positions","cm",raw,.0051);var aim=new Row("View direction (first person)","degrees",raw,.001);var drawn=new Row("Drawn feet under the recorded place","cm",raw,.05);long withheld=0,others=0,n=0;
  foreach(var line in Lines(folder,"movement.ndjson"))
  {
   if(!Is(line,"remote_character_movement"))continue;using var doc=JsonDocument.Parse(line);var r=doc.RootElement;if(!who.TryGetValue(Guid(r,"shooter_character_net_guid"),out var p)){others++;continue;}
   var t=r.GetProperty("time_ms").GetInt64();n++;if(match.Sample(p,t) is not { } s){withheld++;continue;}var q=r.GetProperty("position");var at=new Point3D(N(q,"x"),-N(q,"y"),N(q,"z"));place.Add((s.NativeRootCm-at).Length,t);
   if(match.PovCamera(p,t,90) is { } camera)aim.Add(Math.Max(Turn(camera.Yaw,90+N(r,"yaw")),Turn(camera.Pitch,N(r,"pitch"))),t);
   if(n%40==0&&s.Alive&&bodies?.AnimationAt(p,t) is {IsDead:false} state){var root=RecordedPlayers.PresentationRoot(state);drawn.Add((root-new Point3D(at.X,at.Y,at.Z-RecordedSecondActor.CapsuleHalfHeightCm+RecordedPlayers.CrouchCapsuleReductionCm*state.Motion.CapsuleWeight)).Length,t);}
  }
  place.Note=$"{withheld} single samples at round changes left out; {others} rows belong to controlled creatures and other pawns";
  var kills=new Row("Kills (time, killer, victim)","",raw);var seenKills=0;var plants=new Row("Spike plants and defuses","",raw);var phases=new Dictionary<int,List<long>>();var held=new Dictionary<(int Player,long Time),int>();var hits=new Row("Bullet hits on players (time, victim, bone)","",raw);var fire=new Row("Shots (time, effect, origin)","cm",raw,.01);var tools=0;var wonBy=new SortedDictionary<int,string>();var teamWins=new Dictionary<int,int>();
  var bones=new Row("Recorded hit points against the drawn bone","cm",raw,15);var byEffect=shots.All.ToLookup(s=>(s.TimeMs,s.EffectId));var matched=0;
  var impacts=shots.All.SelectMany(s=>s.Impacts.Where(i=>i.VictimPlayer>=0).Select(i=>(s.TimeMs,i.VictimPlayer,i.Bone))).ToHashSet();
  foreach(var line in Lines(folder,"events.ndjson"))
  {
   if(Is(line,"valorant_shot_received"))
   {
    using var doc=JsonDocument.Parse(line);var t=doc.RootElement.GetProperty("time_ms").GetInt64();var shot=doc.RootElement.GetProperty("shot");var o=shot.GetProperty("location");var at=new Point3D(N(o,"x"),-N(o,"y"),N(o,"z"));
    var own=byEffect[(t,shot.GetProperty("effect_id").GetInt32())].ToArray();if(own.Length==0){tools++;continue;}matched++;fire.Add(own.Min(s=>(s.OriginCm-at).Length),t);continue;
   }
   if(Is(line,"export_group_received"))
   {
    if(line.Contains("\"RoundResults\"",StringComparison.Ordinal)||line.Contains("\"/Script/ShooterGame.BaseTeamState\"",StringComparison.Ordinal))
    {
     using var state=JsonDocument.Parse(line);var row=state.RootElement;if(Guid(row,"actor_net_guid")!=Guid(row,"object_net_guid")||!row.TryGetProperty("payload",out var team)||team.ValueKind!=JsonValueKind.Object)continue;
     if(team.TryGetProperty("RoundResults",out var results)&&results.ValueKind==JsonValueKind.Object&&results.TryGetProperty("Updates",out var updates)&&updates.ValueKind==JsonValueKind.Array)foreach(var u in updates.EnumerateArray())if(u.ValueKind==JsonValueKind.Object&&u.TryGetProperty("RoundNumber",out var number)&&number.ValueKind==JsonValueKind.Number&&u.TryGetProperty("WinningTeam",out var side)&&side.ValueKind==JsonValueKind.String&&side.GetString() is {Length:>0} won)wonBy[number.GetInt32()]=won;
     if(team.TryGetProperty("Wins",out var wins)&&wins.ValueKind==JsonValueKind.Number)teamWins[Guid(row,"actor_net_guid")]=wins.GetInt32();continue;
    }
    if(!line.Contains("/Script/ShooterGame.AresInventory",StringComparison.Ordinal)||!line.Contains("CurrentEquippable",StringComparison.Ordinal))continue;using var doc=JsonDocument.Parse(line);var r=doc.RootElement;if(r.GetProperty("export_group_path").GetString()!="/Script/ShooterGame.AresInventory"||!r.TryGetProperty("payload",out var p)||p.ValueKind!=JsonValueKind.Object)continue;
    var name=p.TryGetProperty("CurrentEquippable",out _)?"CurrentEquippable":p.TryGetProperty("NewCurrentEquippable",out _)?"NewCurrentEquippable":null;if(name is null)continue;var owner=Guid(p,"Character");if(owner==0)owner=Guid(r,"actor_net_guid");
    if(who.TryGetValue(owner,out var player))held[(player,r.GetProperty("time_ms").GetInt64())]=Guid(p,name);continue;
   }
   if(!Is(line,"rpc_received"))continue;
   var kind=line.Contains("\"function_name\":\"MulticastNotifyKilledEnemy\"",StringComparison.Ordinal)?1:line.Contains("\"function_name\":\"BombPlantedRPC\"",StringComparison.Ordinal)?2:line.Contains("\"function_name\":\"BombDefusedRPC\"",StringComparison.Ordinal)?3:line.Contains("\"function_name\":\"ClientGamePhaseBegin\"",StringComparison.Ordinal)?4:line.Contains("\"function_name\":\"MulticastNotifyDamage_Point\"",StringComparison.Ordinal)?5:0;if(kind==0)continue;
   using var rpc=JsonDocument.Parse(line);var e=rpc.RootElement;var time=e.GetProperty("time_ms").GetInt64();if(!e.TryGetProperty("payload",out var load)||load.ValueKind!=JsonValueKind.Object)continue;
   switch(kind)
   {
    case 1:{seenKills++;var killer=who.GetValueOrDefault(Guid(load,"KillerCharacter"),-1);var victim=who.GetValueOrDefault(Guid(load,"KilledCharacter"),-1);kills.Add(match.Kills.Any(k=>k.TimeMs==time&&k.Killer==killer&&k.Victim==victim),time);break;}
    case 2 or 3:plants.Add(match.Events.Any(x=>x.TimeMs==time&&x.Kind==(kind==2?MatchEventKind.SpikePlant:MatchEventKind.SpikeDefuse)),time);break;
    case 4:if(load.TryGetProperty("NewPhase",out var phase)&&phase.ValueKind==JsonValueKind.Number&&phase.GetInt32()==3){var actor=Guid(e,"actor_net_guid");if(!phases.TryGetValue(actor,out var list))phases[actor]=list=[];list.Add(time);}break;
    default:
    {
     if(!who.TryGetValue(Guid(e,"actor_net_guid"),out var victim)||!load.TryGetProperty("DamagedBone",out var b)||b.GetString() is not {Length:>0} bone)break;
     // Only bullets: the prepared match lists hits of recorded shots, not of abilities.
     var bullet=impacts.Contains((time,victim,bone));var gun=shots.All.Any(s=>s.TimeMs<=time&&time-s.TimeMs<=60&&Guid(load,"EquippableUsed")==s.WeaponGuid);if(!bullet&&!gun)break;hits.Add(bullet,time);
     if(bodies is null||!load.TryGetProperty("DamageImpactBoneRelativeLocation",out var rel)||!load.TryGetProperty("DamageImpactLocation",out var hit)||rel.ValueKind!=JsonValueKind.Object||hit.ValueKind!=JsonValueKind.Object)break;
     var killed=load.TryGetProperty("DamageKilledTarget",out var dead)&&dead.ValueKind==JsonValueKind.True;if(bodies.BoneFrameUe(victim,killed?time-1:time,bone) is not { } frame)break;
     // The game gives the hit in the bone's own space: the drawn bone has to carry that point to the recorded place.
     var world=frame.Transform(new Point3D(N(rel,"x"),N(rel,"y"),N(rel,"z")));var error=(world-new Point3D(N(hit,"x"),N(hit,"y"),N(hit,"z"))).Length;bones.Add(error,time);bones.Values.Add(error);boneError?.Invoke(error,bone);break;
    }
   }
  }
  if(kills.Done().Checked!=match.Kills.Count)kills.Note=$"the decode has {seenKills} kill messages, the app shows {match.Kills.Count} kills";
  fire.Note=$"{tools} more shot messages come from ability tools and are not gunfire; the app shows {shots.All.Count} shots"+(matched==shots.All.Count?"":$", {matched} of them found in the decode");
  var rounds=new Row("Round starts","",raw);var starts=phases.Values.OrderByDescending(l=>l.Count).ThenByDescending(l=>l.Count(t=>match.Rounds.Any(r=>r.StartMs==t))).FirstOrDefault()??[];foreach(var t in starts)rounds.Add(match.Rounds.Any(r=>r.StartMs==t),t);if(starts.Count!=match.Rounds.Count)rounds.Note=$"the decode has {starts.Count} round starts, the app {match.Rounds.Count}";
  var items=new Row("Held item at every change (exact object)","",raw);if(weapons is null)items.Note="no recorded weapon state in this match";
  else foreach(var ((player,t),guid) in held)if(guid>0)items.Add(weapons.EquippedIntervals(player).Any(i=>i.WeaponGuid==guid&&t>=i.StartMs&&t<i.EndMsExclusive),t);
  // The replay calls the teams by colour and the app by letter: one colour has to be one letter in every round.
  var winners=new Row("Round winners","",raw);var letters=wonBy.Where(w=>w.Key>=0&&w.Key<match.Rounds.Count).GroupBy(w=>w.Value).ToDictionary(g=>g.Key,g=>g.Select(w=>MatchData.WinnerOf(match.Rounds[w.Key])).GroupBy(l=>l).MaxBy(l=>l.Count())!.Key);var clash=letters.Values.Distinct().Count()<letters.Count;
  foreach(var (number,name) in wonBy)winners.Add(!clash&&number>=0&&number<match.Rounds.Count&&letters[name]!='?'&&MatchData.WinnerOf(match.Rounds[number])==letters[name],number>=0&&number<match.Rounds.Count?match.Rounds[number].StartMs:-1);
  if(wonBy.Count==0)winners.Note="this decode holds no round results";else if(wonBy.Count!=match.Rounds.Count)winners.Note=$"the decode holds {wonBy.Count} results, the app {match.Rounds.Count} rounds";
  var score=new Row("Final score","",raw);if(teamWins.Count==0)score.Note="this decode holds no team score";
  else{var app=match.Rounds.Select(MatchData.WinnerOf).Where(l=>l!='?').GroupBy(l=>l).Select(g=>g.Count()).OrderDescending().ToArray();var game=teamWins.Values.Where(v=>v>0).OrderDescending().ToArray();score.Add(app.SequenceEqual(game),match.DurationMs);score.Note=$"replay {string.Join(" : ",game)}, app {string.Join(" : ",app)}";}
  if(bones.Values.Count>0)bones.Note=$"median {HealthRules.Median(bones.Values):0.0} cm, 9 of 10 within {HealthRules.Percentile(bones.Values,.9):0.0} cm; equal means within 15 cm";else bones.Note=bodies is null?"no agent bodies were loaded":"no hit with a drawn bone";
  return[..new[]{place,drawn,aim,items,kills,fire,hits,bones,rounds,winners,score,plants}.Select(r=>r.Done())];
 }
}
