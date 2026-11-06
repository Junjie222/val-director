using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-match-data <new-dir>: whole-match data identity, counts, alive rules, POV bands, POV parity with the strict clip, SeekWorld/SeekPov
// and tag projection. No GPU and no scene load (the clip only hashes the scene file). --render-pov <new.png> <player|-1> <ms> [w h [traceSpp]]:
// GPU frame of a player's recorded POV (-1: the SeekWorld frame) through the export path (weapon layer only where SeekPov allows it) plus a
// .tags.png overlay composite and a .json sidecar; it fails if actor 968 is drawn in its own POV or the hidden WPF fallback stage refuses the frame.
static class MatchDataVerification
{
 static readonly JsonSerializerOptions indented=new(){WriteIndented=true};
 static string Sha(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
 static bool Throws<T>(Action action) where T:Exception{try{action();return false;}catch(T){return true;}}
 public static async Task RunAsync(string output)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Verification output must be new.");
  Directory.CreateDirectory(output);var checks=new List<string>();var numbers=new Dictionary<string,object>();
  void Check(bool condition,string name){if(!condition)throw new InvalidDataException("Check failed: "+name);checks.Add(name);}
  var clock=Stopwatch.StartNew();var m=MatchData.LoadBundled();numbers["LoadBundledMs"]=clock.Elapsed.TotalMilliseconds;
  clock.Restart();var again=MatchData.Load(MatchData.DataDirectory);numbers["SecondUncachedLoadMs"]=clock.Elapsed.TotalMilliseconds;
  Check(ReferenceEquals(m,MatchData.LoadBundled()),"LoadBundled returns the cached hash-checked instance");
  // identity and hashes
  var dir=MatchData.DataDirectory;
  Check(Sha(Path.Combine(dir,"match-data.json"))==MatchData.MatchDataSha256&&Sha(Path.Combine(dir,"player-tracks.bin"))==MatchData.TracksSha256&&Sha(Path.Combine(dir,"gunfire.json"))==MatchData.GunfireSha256&&Sha(Path.Combine(dir,"manifest.json"))==MatchData.ManifestSha256,"Bundled source-match files match their four pinned SHA-256 values");
  foreach(var file in new[]{"match-data.json","player-tracks.bin","gunfire.json","manifest.json"})
  {
   var copy=Path.Combine(output,"tamper-"+Path.GetFileNameWithoutExtension(file));Directory.CreateDirectory(copy);foreach(var f in Directory.GetFiles(dir))File.Copy(f,Path.Combine(copy,Path.GetFileName(f)));
   var bytes=File.ReadAllBytes(Path.Combine(copy,file));bytes[bytes.Length/2]^=1;File.WriteAllBytes(Path.Combine(copy,file),bytes);
   Check(Throws<InvalidDataException>(()=>MatchData.Load(copy)),"One flipped bit in "+file+" is refused with InvalidDataException");
   File.Delete(Path.Combine(copy,file));Check(Throws<InvalidDataException>(()=>MatchData.Load(copy)),"A missing "+file+" is refused with InvalidDataException");Directory.Delete(copy,true);
  }
  // counts
  Check(m.DurationMs==1016006&&m.Players.Count==10&&m.Kills.Count==70&&m.Rounds.Count==9&&m.TrackSamples==1030834,"10 players, 70 kills, 9 rounds, 1,030,834 movement samples over 1,016,006 ms");
  int Count(MatchEventKind k)=>m.Events.Count(e=>e.Kind==k);
  Check(Count(MatchEventKind.Kill)==70&&Count(MatchEventKind.Death)==70&&Count(MatchEventKind.SpikePlant)==7&&Count(MatchEventKind.SpikeDefuse)==1&&Count(MatchEventKind.Ultimate)==14&&Count(MatchEventKind.RoundStart)==9,"Events: 70 kills + 70 deaths, 7 plants, 1 defuse, 14 recorded characterUltimateUsed events, 9 round starts");
  var ultimates=m.Events.Where(e=>e.Kind==MatchEventKind.Ultimate).ToArray();var ultMarkers=m.TimelineEvents.Where(e=>e.Kind==MatchEventKind.Ultimate).ToArray();var jett=m.IndexOfGuid(866);
  Check(ultimates.All(e=>e.Label.StartsWith("Ultimate event by ",StringComparison.Ordinal)&&e.Label.Contains(" (recorded characterUltimateUsed",StringComparison.Ordinal))&&m.Events.Concat(m.TimelineEvents).All(e=>!e.Label.Contains("Ultimate used",StringComparison.Ordinal)),"Ultimate labels name the raw recorded characterUltimateUsed event, never a decoded ultimate activation");
  Check(m.TimelineEvents.Count==m.Events.Count-3&&ultMarkers.Length==11&&m.TimelineEvents.Where(e=>e.Kind!=MatchEventKind.Ultimate).SequenceEqual(m.Events.Where(e=>e.Kind!=MatchEventKind.Ultimate))&&ultimates.Count(e=>e.Player==jett&&e.TimeMs is >=836549 and <=837065)==4
   &&ultMarkers.Single(e=>e.TimeMs==836549).Label.StartsWith("4 ultimate events by Jett #866 (recorded characterUltimateUsed x4 within 0.516 s)",StringComparison.Ordinal)&&!ultMarkers.Any(e=>e.TimeMs is >836549 and <=837065),"TimelineEvents: Jett #866's 4 characterUltimateUsed events within 0.516 s share one marker (14 raw events, 11 markers); every other event is unchanged");
  numbers["UltimateMarkers"]=new{Raw=ultimates.Select(e=>new{e.TimeMs,e.Label}),Timeline=ultMarkers.Select(e=>new{e.TimeMs,e.Label})};
  var rec=m.RecordingPlayer;var recPlayer=m.Players[rec];
  Check(recPlayer.CharacterGuid==1510&&recPlayer.Team=='B'&&recPlayer.TeamInferred&&recPlayer.AgentName=="Gekko"&&recPlayer.Label=="Gekko · B · #1510","Recording player is #1510 (Gekko, team B, inferred)");
  Check(m.Players.All(p=>p.Label==$"{p.AgentName} · {p.Team} · #{p.CharacterGuid}"&&p.TeamInferred)&&m.Players.Count(p=>p.Team=='A')==5&&m.Players.Single(p=>p.CharacterGuid==1646).AgentName=="Miks"&&!m.Players.Single(p=>p.CharacterGuid==1646).AgentNameInferred,"Labels use agent / team / net guid; Iris is displayed as its locally verified name Miks");
  Check(m.Players.All(p=>m.Kills.Count(k=>k.Killer==p.Index)==m.Events.Count(e=>e.Kind==MatchEventKind.Kill&&e.Player==p.Index)&&m.Kills.Count(k=>k.Victim==p.Index)==m.Events.Count(e=>e.Kind==MatchEventKind.Death&&e.Player==p.Index)),"Per-player kill/death events agree with the kill list");
  numbers["KillsDeaths"]=m.Players.Select(p=>new{p.Label,Kills=m.Kills.Count(k=>k.Killer==p.Index),Deaths=m.Kills.Count(k=>k.Victim==p.Index)}).ToArray();
  Check(m.RoundAt(66) is null&&m.RoundAt(67)?.Number==1&&m.RoundAt(173856)?.Number==1&&m.RoundAt(173857)?.Number==2&&m.RoundAt(1016006)?.Number==9,"RoundAt uses contiguous closed rounds from the game-phase starts");
  // strict clip and weapon bands
  var clip=ReplayClip.Load(ReplayClip.DataDirectory);
  var weapon=m.PovBands(rec).Where(b=>b.Kind==PovKind.CameraAndWeapon).Select(b=>new ReplaySegment(b.StartMs,b.EndMs)).ToArray();
  Check(weapon.SequenceEqual(clip.SupportedSegments)&&m.WeaponWindows.SequenceEqual(clip.SupportedSegments),"PovBands(recording) CameraAndWeapon equals ReplayClip.SupportedSegments exactly (16 spans)");
  Check(m.Players.Where(p=>!p.IsRecordingPlayer).All(p=>m.PovBands(p.Index).All(b=>b.Kind!=PovKind.CameraAndWeapon)),"No other player has a weapon band");
  numbers["RecordingPlayerBandSeconds"]=Enum.GetValues<PovKind>().ToDictionary(k=>k.ToString(),k=>m.PovBands(rec).Where(b=>b.Kind==k).Sum(b=>b.EndMs-b.StartMs+1)/1000d);
  // POV parity: every millisecond inside the 16 windows
  double maxPos=0,maxAng=0,maxFov=0;long exact=0,total=0;
  foreach(var w in clip.SupportedSegments)for(var t=w.StartMs;t<=w.EndMs;t++)
  {
   var a=clip.Seek(t).Camera;var b=m.PovCamera(rec,t,a.Fov)??throw new InvalidDataException("No POV camera inside window at "+t);total++;if(a==b)exact++;
   maxPos=Math.Max(maxPos,Math.Max(Math.Abs(a.X-b.X),Math.Max(Math.Abs(a.Y-b.Y),Math.Abs(a.Z-b.Z))));maxAng=Math.Max(maxAng,Math.Max(Math.Abs(CameraMath.Wrap(a.Yaw-b.Yaw)),Math.Abs(CameraMath.Wrap(a.Pitch-b.Pitch))));maxFov=Math.Max(maxFov,Math.Abs(a.Fov-b.Fov));
  }
  numbers["PovParity"]=new{MillisecondsCompared=total,BitIdenticalPoses=exact,MaxPositionErrorCm=maxPos,MaxAngleErrorDeg=maxAng,MaxFovError=maxFov};
  Check(total==175258&&exact==total&&maxPos==0&&maxAng==0,"MatchData.PovCamera(1510) equals ReplayClip.Seek(t).Camera bit-for-bit at all 175,258 window milliseconds");
  // bands vs camera availability and alive state for every player
  long probes=0;
  foreach(var p in m.Players)foreach(var b in m.PovBands(p.Index))
   for(var t=b.StartMs;;t=Math.Min(b.EndMs,t+997))
   {
    var cam=m.PovCamera(p.Index,t,103);probes++;
    if(b.Kind==PovKind.None){if(cam is not null)throw new InvalidDataException($"POV camera inside a None band: {p.Label} {t}");}
    else if(cam is null||!m.IsAlive(p.Index,t))throw new InvalidDataException($"Missing POV camera inside a band: {p.Label} {t}");
    if(t==b.EndMs)break;
   }
  Check(probes>9000,"PovCamera exists exactly where bands say CameraOnly/CameraAndWeapon and those players are alive ("+probes+" probes)");
  // no value is produced inside a cut (gap > 250 ms, tick reset or round start)
  long cutProbes=0,cuts=0;
  foreach(var p in m.Players)foreach(var (prev,next) in m.Cuts(p.Index)){cuts++;if(next-prev<2)continue;foreach(var t in new[]{prev+1,(prev+next)/2,next-1}){cutProbes++;if(m.Sample(p.Index,t) is not null||m.PovCamera(p.Index,t,103) is not null)throw new InvalidDataException($"Value inside a cut: {p.Label} {prev}-{next} at {t}");}}
  Check(cutProbes>0,"Sample and PovCamera return null strictly inside all "+cuts+" cuts ("+cutProbes+" probes); no interpolation across gaps, tick resets or round starts");
  var roundProbes=0;foreach(var r in m.Rounds.Skip(1))foreach(var p in m.Players){var times=(int[])m.SampleTimes(p.Index);var i=Array.BinarySearch(times,(int)r.StartMs);i=i<0?~i:i;if(i>0&&i<times.Length&&times[i]-times[i-1]>1){roundProbes++;if(m.Sample(p.Index,(times[i-1]+(long)times[i])/2) is not null)throw new InvalidDataException($"Interpolated across round {r.Number} start for {p.Label}");}}
  Check(roundProbes>=70,"No sample is interpolated across any round start ("+roundProbes+" player/round boundaries)");
  var isolated=m.Players.SelectMany(p=>m.IsolatedSampleTimes(p.Index).Select(t=>(p.Index,t))).ToArray();
  Check(isolated.Length==20&&isolated.All(x=>m.RoundAt(x.t)?.StartMs==x.t&&m.Sample(x.Index,x.t) is null&&m.PovCamera(x.Index,x.t,103) is null&&m.Tags(x.t).All(g=>g.Label!=m.Players[x.Index].Label)),"The 20 lone samples cut on both sides are all round-start milliseconds carrying the previous round's tick; Sample, PovCamera and Tags give no data there");
  numbers["IsolatedRoundStartSamples"]=isolated.Select(x=>new{Player=m.Players[x.Index].Label,TimeMs=x.t}).ToArray();
  clock.Restart();long aliveMs=0,mismatch=0,offMap=0;var offPlayers=new SortedSet<int>();long offFirst=long.MaxValue,offLast=-1;
  for(var p=0;p<10;p++)for(var t=0L;t<=m.DurationMs;t++)
  {
   var s=m.Sample(p,t);var live=s is {Alive:true};if(live)aliveMs++;if(live!=(m.PovKindAt(p,t)!=PovKind.None))mismatch++;
   if(s is { } v&&MatchData.OutsidePlayArea(v.NativeRootCm)){offMap++;offPlayers.Add(m.Players[p].CharacterGuid);offFirst=Math.Min(offFirst,t);offLast=Math.Max(offLast,t);if(!v.Status.Contains("off the map",StringComparison.Ordinal))mismatch++;}
  }
  numbers["ExhaustiveSampleVsBands"]=new{PlayerMilliseconds=10L*(m.DurationMs+1),AliveWithSampleMs=aliveMs,Mismatches=mismatch,Seconds=clock.Elapsed.TotalSeconds};
  Check(mismatch==0&&aliveMs>6000000,"Every one of the 10 x 1,016,007 player-milliseconds: Sample is alive with data exactly where PovBands is not None ("+aliveMs+" ms)");
  var iso=m.IndexOfGuid(1204);var isoUlt=m.Events.Where(e=>e.Kind==MatchEventKind.Ultimate&&e.Player==iso&&e.TimeMs<=offFirst&&offFirst-e.TimeMs<5000).ToArray();
  numbers["OffMap"]=new{PlayerMilliseconds=offMap,Players=offPlayers,FirstMs=offFirst,LastMs=offLast,IsoUltimateMs=isoUlt.Select(e=>e.TimeMs)};
  Check(offPlayers.SetEquals([1204,1646])&&offFirst>=521943&&offLast<=528265&&isoUlt.Length==1,"Off-map samples are only Iso #1204 and Iris #1646 inside 521.943-528.265 s, right after Iso's recorded characterUltimateUsed event (the arena)");
  var arena=clip.SeekPov(m,iso,525000,103);var thrash=clip.SeekPov(m,m.IndexOfGuid(1068),374500,103);
  Check(arena.Pov==PovKind.CameraOnly&&arena.MotionEvidence.Contains("off the map",StringComparison.Ordinal)&&thrash.Pov==PovKind.CameraOnly&&thrash.MotionEvidence.Contains("controls pawn #",StringComparison.Ordinal),"SeekPov labels the off-map arena POV and Gekko #1068's Thrash possession in MotionEvidence");
  numbers["LabelledPov"]=new{Arena=arena.MotionEvidence,Possession=thrash.MotionEvidence,PossessedPawn=m.PossessedPawnAt(m.IndexOfGuid(1068),374500)};
  bool Inferred(int i)=>i>=0&&m.Players[i].AgentNameInferred;
  Check(m.Events.Concat(m.TimelineEvents).All(e=>e.Kind==MatchEventKind.RoundStart?e.Label.Contains("inferred",StringComparison.Ordinal):e.Label.EndsWith("[agent names inferred]",StringComparison.Ordinal)==(Inferred(e.Player)||Inferred(e.OtherPlayer))),"Every event label that uses an inferred agent display name says so");
  // alive rules around three kills (alive from kills + rounds, not from rows)
  object AliveProbe(MatchKill k,string why)
  {
   var times=m.SampleTimes(k.Victim);var after=times.Where(t=>t>=k.TimeMs&&t<=k.TimeMs+5000&&!m.IsAlive(k.Victim,t)).ToArray();var tail=after.Length>0?after[^1]-k.TimeMs:0;
   Check(m.IsAlive(k.Victim,k.TimeMs-1)&&!m.IsAlive(k.Victim,k.TimeMs)&&m.IsAlive(k.Killer,k.TimeMs),why+": victim alive until kill-1, dead from the kill; killer alive");
   Check(after.Length>100&&after.All(t=>m.Sample(k.Victim,t) is {Alive:false} s&&s.Status.StartsWith("Dead",StringComparison.Ordinal)),why+": "+after.Length+" recorded rows continue "+tail+" ms after the kill and all report Alive=false");
   Check(m.PovKindAt(k.Victim,k.TimeMs)==PovKind.None&&m.PovCamera(k.Victim,k.TimeMs+500,103) is null,why+": no POV camera after the kill even though rows exist");
   return new{k.TimeMs,Killer=m.Players[k.Killer].Label,Victim=m.Players[k.Victim].Label,k.Weapon,k.Headshot,RowsAfterKill=after.Length,RowTailMs=tail};
  }
  var first=m.Kills[0];var recDeath=m.Kills.First(k=>k.Victim==rec);var clove=m.IndexOfGuid(968);var inWindow=m.Kills.Single(k=>k.TimeMs==1002978);
  numbers["AliveProbes"]=new[]{AliveProbe(first,"First kill 57.639 s"),AliveProbe(recDeath,"Recording player's first death 111.468 s"),AliveProbe(inWindow,"Kill inside window 16 at 1002.978 s")};
  Check(!m.IsAlive(clove,520052)&&m.IsAlive(clove,520053)&&m.PossessedPawnAt(clove,519500)==10476&&m.PossessedPawnAt(clove,520053) is null,"Clove #968 is dead in its post-death pawn #10476 until its resurrection at 520.053 s, corroborated by a recorded characterUltimateUsed event");
  var tails=m.Kills.Select(k=>{var t=m.SampleTimes(k.Victim).Where(x=>x>=k.TimeMs&&x<=k.TimeMs+5000&&!m.IsAlive(k.Victim,x)).ToArray();return t.Length>0?t[^1]-k.TimeMs:0;}).Order().ToArray();
  numbers["PostKillRowTailMs"]=new{Median=tails[tails.Length/2],Min=tails[0],Max=tails[^1],KillsWithRowsAfterDeath=tails.Count(x=>x>0)};
  var deadRows=m.Kills.Sum(k=>m.SampleTimes(k.Victim).Count(t=>t>=k.TimeMs&&t<=k.TimeMs+5000&&!m.IsAlive(k.Victim,t)));numbers["PostKillRowsMarkedDead"]=deadRows;
  Check(deadRows>10000&&tails.Count(x=>x>0)>=50,"Rows continue after most kills ("+deadRows+" rows, median tail "+tails[tails.Length/2]+" ms) yet the victims are dead: row presence is not alive status");
  // Seek is unchanged; SeekWorld anywhere
  var strict=clip.Seek(462000);Check(strict.FirstPersonWeapon&&strict.Pov==PovKind.CameraAndWeapon&&strict.Player==-1&&strict.Equipment.StartsWith("AK",StringComparison.Ordinal)&&strict.Magazine>=0,"ReplayClip.Seek keeps its strict frames (new fields at their defaults)");
  Check(Throws<InvalidDataException>(()=>clip.Seek(300000)),"ReplayClip.Seek still refuses times outside the 16 windows");
  var world=new List<object>();
  foreach(var t in new long[]{0,100000,200000,300000,462000,600000,1016006})
  {
   var f=clip.SeekWorld(t);var live=m.PovCamera(rec,t,f.Camera.Fov);
   Check(f.TimeMs==t&&!f.FirstPersonWeapon&&f.Pov==PovKind.None&&f.Player==-1&&f.Magazine==-1&&f.Reserve==-1&&!f.ShotOccurred&&f.Equipment.StartsWith("not shown",StringComparison.Ordinal),$"SeekWorld({t}) returns a world frame without weapon or invented ammo");
   Check(live is null?f.MotionEvidence.StartsWith("held",StringComparison.Ordinal):f.Camera==live,$"SeekWorld({t}) camera = live recorded POV, else the last valid one (held)");
   world.Add(new{TimeMs=t,f.MotionEvidence,Camera=f.Camera,PovKind=m.PovKindAt(rec,t).ToString(),Round=m.RoundAt(t)?.Number});
  }
  Check(clip.SeekWorld(462000).Camera==clip.Seek(462000).Camera,"SeekWorld inside a window uses the same camera as Seek");
  Check(clip.SeekWorld(50500).BoltPresent&&!clip.SeekWorld(50857).BoltPresent&&!clip.SeekWorld(300000).BoltPresent,"SeekWorld keeps the recorded bolt lifetime (50.123-50.856 s)");
  Check(Throws<ArgumentOutOfRangeException>(()=>clip.SeekWorld(-1))&&Throws<ArgumentOutOfRangeException>(()=>clip.SeekWorld(1016007)),"SeekWorld refuses times outside the match");
  var held=clip.SeekWorld(0);Check(held.MotionEvidence.StartsWith("held",StringComparison.Ordinal)&&held.Camera==m.PovCamera(rec,579,held.Camera.Fov),"Before the first sample SeekWorld holds the first recorded POV (579 ms)");
  numbers["SeekWorld"]=world;
  // SeekPov for every player
  var pov=new List<object>();
  foreach(var p in m.Players)
  {
   var longest=m.PovBands(p.Index).Where(b=>b.Kind==PovKind.CameraOnly).MaxBy(b=>b.EndMs-b.StartMs)!;var t=(longest.StartMs+longest.EndMs)/2;
   var f=clip.SeekPov(m,p.Index,t,103);
   Check(f.Pov==PovKind.CameraOnly&&!f.FirstPersonWeapon&&f.Player==p.Index&&f.PovCharacterGuid==p.CharacterGuid&&f.IsOwnPovOf((uint)p.CharacterGuid)&&f.Magazine==-1&&f.Reserve==-1&&f.Camera==m.PovCamera(p.Index,t,103)&&(f.Equipment=="unknown"||f.Equipment.EndsWith("(cosmetic unverified)",StringComparison.Ordinal)),$"SeekPov({p.Label}, {t}) = recorded camera only, no weapon layer, ammo unknown");
   var dead=m.PovBands(p.Index).First(b=>b.Kind==PovKind.None&&b.StartMs>1000);var d=clip.SeekPov(m,p.Index,dead.StartMs,103);
   Check(d.Pov==PovKind.None&&!d.FirstPersonWeapon&&d.Player==p.Index&&d.PovCharacterGuid==p.CharacterGuid&&d.Equipment=="unknown"&&d.MotionEvidence.StartsWith("no POV",StringComparison.Ordinal),$"SeekPov({p.Label}, {dead.StartMs}) reports no POV (dead / between rounds), equipment unknown");
   pov.Add(new{p.Label,CameraOnlyAt=t,f.Equipment,f.ShotOccurred,Camera=f.Camera,NoPovAt=dead.StartMs,Sample=m.Sample(p.Index,t)});
  }
  foreach(var w in clip.SupportedSegments)foreach(var t in new[]{w.StartMs,(w.StartMs+w.EndMs)/2,w.EndMs})
  {var f=clip.SeekPov(m,rec,t,103);var s=clip.Seek(t);Check(f==s with{FirstPersonWeapon=true,Pov=PovKind.CameraAndWeapon,Player=rec,PovCharacterGuid=1510},$"SeekPov(recording, {t}) inside a window equals Seek with the weapon layer");}
  Check(clip.SeekPov(m,rec,100000,103) is {Pov:PovKind.CameraOnly,FirstPersonWeapon:false},"SeekPov(recording) outside the windows has no weapon layer");
  Check(clip.SeekPov(m,rec,120000,103) is {Pov:PovKind.None,Equipment:"unknown"}&&!m.IsAlive(rec,120000),"A dead player's frame reports equipment unknown, not the last equippable");
  var cloveOwn=clip.SeekPov(m,clove,462000,103);
  Check(cloveOwn.Pov==PovKind.CameraOnly&&cloveOwn.IsOwnPovOf(RecordedSecondActor.Guid)&&!clip.SeekPov(m,rec,462000,103).IsOwnPovOf(RecordedSecondActor.Guid)&&!clip.SeekWorld(462000).IsOwnPovOf(RecordedSecondActor.Guid)&&clip.Seek(462000).PovCharacterGuid==-1,
   "Clove #968's own POV frame asks renderers to leave out actor 968; other POVs, SeekWorld and Seek frames do not");
  numbers["SeekPov"]=pov;
  // throughput
  clock.Restart();long hits=0;for(var t=0L;t<m.DurationMs;t+=10)for(var p=0;p<10;p++)if(m.Sample(p,t) is not null)hits++;numbers["SampleAll10PlayersEvery10MsMs"]=clock.Elapsed.TotalMilliseconds;numbers["SampleHits"]=hits;
  // tag projection: synthetic camera and GPU single-precision formula
  var ahead=new CameraPose(0,0,0,0,0,0,90);
  Check(PlayerTagsOverlay.Project(ahead,1280,720,new(0,1000,0)) is { } c&&Math.Abs(c.X-640)<1e-9&&Math.Abs(c.Y-360)<1e-9,"A point straight ahead projects to the image centre");
  Check(PlayerTagsOverlay.Project(ahead,1280,720,new(0,-1000,0)) is null&&PlayerTagsOverlay.Project(ahead,1280,720,new(10,0.5,0)) is null,"Points behind the camera or on the 1 cm near plane are hidden");
  Check(PlayerTagsOverlay.Project(ahead,1280,720,new(1000,1000,0)) is { } edge&&Math.Abs(edge.X-1280)<1e-6&&Math.Abs(edge.Y-360)<1e-6&&PlayerTagsOverlay.Project(ahead,1280,720,new(0,1000,1000*720/1280d)) is { } u&&Math.Abs(u.Y)<1e-6,"Horizontal FOV edge maps to x=width and tanV=tanH*h/w to y=0 (renderer convention)");
  double maxPx=0;var rng=new Random(1510);
  for(var i=0;i<2000;i++)
  {
   var pose=new CameraPose(rng.NextDouble()*2000,rng.NextDouble()*2000,rng.NextDouble()*500,rng.NextDouble()*360-180,rng.NextDouble()*170-85,rng.NextDouble()*60-30,40+rng.NextDouble()*80);var pt=new Point3D(rng.NextDouble()*4000-1000,rng.NextDouble()*4000-1000,rng.NextDouble()*800-200);
   var basis=NativeStage.CameraBasis(pose);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();float tanH=(float)Math.Tan(pose.Fov*Math.PI/360);float tanV=tanH*720/1280;
   float dx=(float)(pt.X-(float)pose.X),dy=(float)(pt.Y-(float)pose.Y),dz=(float)(pt.Z-(float)pose.Z);float depth=dx*(float)basis.Forward.X+dy*(float)basis.Forward.Y+dz*(float)basis.Forward.Z;
   var projected=PlayerTagsOverlay.Project(pose,1280,720,pt);if(depth<=2){if(depth<0.5&&projected is not null)throw new InvalidDataException("Point behind the camera was projected.");continue;}
   float nx=(dx*(float)right.X+dy*(float)right.Y+dz*(float)right.Z)/tanH/depth,ny=(dx*(float)basis.Up.X+dy*(float)basis.Up.Y+dz*(float)basis.Up.Z)/tanV/depth;
   if(Math.Abs(nx)>1||Math.Abs(ny)>1)continue;var gx=(nx+1)/2*1280;var gy=(1-ny)/2*720;maxPx=Math.Max(maxPx,Math.Max(Math.Abs(gx-projected!.Value.X),Math.Abs(gy-projected.Value.Y)));
  }
  numbers["TagProjectionVsShaderMathMaxPx"]=maxPx;Check(maxPx<0.05,"Tag projection matches the renderer's single-precision vertex math within "+maxPx.ToString("0.0000")+" px (2,000 random on-screen points)");
  // real-data overlay at 462.000 s from the recording player's POV (Clove #968 is drawn by the GPU renderer there)
  var frame=clip.SeekPov(m,rec,462000,103);var tags=m.Tags(462000,rec);var overlay=new PlayerTagsOverlay();overlay.Update(frame.Camera,1280,720,tags);
  var cloveTag=overlay.VisibleTags.FirstOrDefault(x=>x.Label.EndsWith("#968",StringComparison.Ordinal));
  Check(tags.Count>=5&&cloveTag.Label is not null&&cloveTag.Screen.X is >0 and <1280&&cloveTag.Screen.Y is >0 and <720,"At 462.000 s the Clove #968 tag projects inside the recording player's view");
  numbers["Tags462000"]=new{All=tags.Select(x=>new{x.Label,x.NativeHeadCm}),Visible=overlay.VisibleTags.Select(x=>new{x.Label,x.Screen.X,x.Screen.Y,x.DepthCm})};
  void SaveOverlay(PlayerTagsOverlay o,string name){o.Measure(new Size(1280,720));o.Arrange(new Rect(0,0,1280,720));o.UpdateLayout();var bitmap=new RenderTargetBitmap(1280,720,96,96,PixelFormats.Pbgra32);bitmap.Render(o);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(output,name),encoder.Save);}
  SaveOverlay(overlay,"tags-overlay-462000.png");
  // decluttering: crowded views from the review (Reyna #760 at 54.250 s, Clove #968 at 462.000 s); no two pills may overlap
  var face=new Typeface(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
  Size Measure(string label,double size){var t=new FormattedText(label,System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,face,size,Brushes.White,1);return new(t.Width,t.Height);}
  var crowd=new List<object>();
  foreach(var (pl,t) in new[]{(m.IndexOfGuid(760),54250L),(clove,462000L),(rec,462000L)})
  {
   var o=new PlayerTagsOverlay();o.Update(clip.SeekPov(m,pl,t,103).Camera,1280,720,m.Tags(t,pl));var lay=o.Layout(1,1,Measure);
   var overlaps=0;for(var i=0;i<lay.Count;i++)for(var j=i+1;j<lay.Count;j++)if(lay[i].Box.IntersectsWith(lay[j].Box))overlaps++;
   Check(overlaps==0&&lay.All(x=>x.Opacity is >=.55 and <=1),$"Tag pills from {m.Players[pl].Label} at {t} ms do not overlap ({lay.Count} tags, {lay.Count(x=>x.Moved)} moved up with a leader)");
   crowd.Add(new{Pov=m.Players[pl].Label,TimeMs=t,Tags=lay.Select(x=>new{x.Tag.Label,x.Anchor,x.Box,x.Opacity,x.Moved})});SaveOverlay(o,$"tags-overlay-{m.Players[pl].CharacterGuid}-{t}.png");
  }
  numbers["TagDeclutter"]=crowd;
  File.WriteAllText(Path.Combine(output,"match-data-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,CheckCount=checks.Count,Numbers=numbers,
   Hashes=new{MatchData.MatchDataSha256,MatchData.TracksSha256,MatchData.GunfireSha256,MatchData.ManifestSha256},Limits=new[]{"Teams, agent display names and round winners are inferred.","Recording player 1510 rests on project evidence, not a decoded owner field.","Tag head height is a presentation estimate; only positions are recorded.","No GPU frame here; see --render-pov."}},indented));
  GC.KeepAlive(again);await Task.CompletedTask;
 }
 // --render-tag-check <new-dir> [ms]: GPU check that PlayerTagsOverlay.Project lands on the pixels the renderer draws. Renders the recovered
 // actor 968 from a camera beside it (world at t vs. the same camera at 457.000 s, where the actor is absent), takes the difference mask and
 // compares its upper-body extent with the projected extent of every actor vertex (same root, facing and feet offset as GpuWorldRenderer).
 public static async Task RenderTagCheckAsync(string output,long timeMs=462000)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Tag check output must be new.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1 or attach a secondary display.");
  if(Environment.GetEnvironmentVariable("MVM_SOURCE_ACTOR_968")!="1")throw new InvalidOperationException("Set MVM_SOURCE_ACTOR_968=1 (the actor is the projection target).");
  Directory.CreateDirectory(output);const int W=1280,H=720;
  var match=MatchData.LoadBundled();var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);var actor=RecordedSecondActor.LoadBundled();
  var a=actor.Seek(timeMs)??throw new InvalidDataException("Actor 968 has no recorded sample at this time.");if(actor.RunPoseIndex(a)!=-1)throw new InvalidDataException("Pick a time with the idle pose.");
  var angle=-a.SourceViewYawDeg*Math.PI/180;var cos=Math.Cos(angle);var sin=Math.Sin(angle);var origin=new Point3D(a.NativeRootCm.X,a.NativeRootCm.Y,a.NativeRootCm.Z-RecordedSecondActor.FeetOffsetCm);
  var verts=actor.Model.Model.Children.OfType<GeometryModel3D>().SelectMany(g=>((MeshGeometry3D)g.Geometry).Positions).Select(p=>new Point3D(cos*p.X-sin*p.Y+origin.X,sin*p.X+cos*p.Y+origin.Y,p.Z+origin.Z)).ToArray();
  var viewer=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);var tries=new List<object>();
  try
  {
   viewer.ShowActivated=false;viewer.ShowInTaskbar=false;viewer.WindowStartupLocation=WindowStartupLocation.Manual;viewer.Left=NativePlacement.Left;viewer.Top=NativePlacement.Top;viewer.Width=1280;viewer.Height=840;viewer.Show();
   var gpu=viewer.GpuViewport??throw new InvalidOperationException("GPU replay preview missing.");for(var n=0;n<200&&gpu.RenderCallbacks<2;n++)await Task.Delay(50);
   var root=a.NativeRootCm;
   for(var k=0;k<8;k++)
   {
    var heading=a.SourceViewYawDeg+k*45;var dirOut=NativeStage.CameraBasis(new CameraPose(0,0,0,CameraMath.Wrap(90+heading),0,0,90)).Forward;
    var cameraAt=root+dirOut*300+new Vector3D(0,0,40);var look=root-cameraAt;look.Normalize();
    var camera=new CameraPose(cameraAt.X,cameraAt.Y,cameraAt.Z,CameraMath.Wrap(Math.Atan2(look.X,look.Y)*180/Math.PI),Math.Asin(look.Z)*180/Math.PI,0,70);
    var lit=await gpu.CaptureExportFrameAsync(clip.SeekWorld(match,timeMs) with{Camera=camera},W,H,CancellationToken.None,false);
    var dark=await gpu.CaptureExportFrameAsync(clip.SeekWorld(match,457000) with{Camera=camera},W,H,CancellationToken.None,false);
    var proj=verts.Select(v=>PlayerTagsOverlay.Project(camera,W,H,v)).ToArray();if(proj.Any(p=>p is null)){tries.Add(new{Heading=heading,Skipped="vertex behind camera"});continue;}
    double pl=proj.Min(p=>p!.Value.X),pr=proj.Max(p=>p!.Value.X),pt=proj.Min(p=>p!.Value.Y),pb=proj.Max(p=>p!.Value.Y);
    var mask=new bool[W*H];var count=0;for(var i=0;i<W*H;i++){var d=Math.Max(Math.Abs(lit[i*4]-dark[i*4]),Math.Max(Math.Abs(lit[i*4+1]-dark[i*4+1]),Math.Abs(lit[i*4+2]-dark[i*4+2])));if(d>12){mask[i]=true;count++;}}
    var band=(int)Math.Clamp(pt+(pb-pt)*.45,0,H-1);int ml=W,mr=-1,mt=H;for(var y=0;y<=band;y++)for(var x=0;x<W;x++)if(mask[y*W+x]){ml=Math.Min(ml,x);mr=Math.Max(mr,x);mt=Math.Min(mt,y);}
    var upper=proj.Where(p=>p!.Value.Y<=band).ToArray();double ul=upper.Min(p=>p!.Value.X),ur=upper.Max(p=>p!.Value.X);
    var inside=pl>2&&pr<W-3&&pt>2&&pb<H-3;var entry=new{Heading=heading,Camera=camera,MaskPixels=count,ProjectedBox=new{Left=pl,Right=pr,Top=pt,Bottom=pb},UpperBandRow=band,MaskUpper=new{Left=ml,Right=mr,Top=mt},ProjectedUpper=new{Left=ul,Right=ur},
     DeltaTopPx=mt-pt,DeltaLeftPx=ml-ul,DeltaRightPx=mr-ur,Inside=inside};tries.Add(entry);
    if(inside&&count>3000&&mr>=0)
    {
     void Save(byte[] bgra,string path){var bitmap=BitmapSource.Create(W,H,96,96,PixelFormats.Bgra32,null,bgra,W*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(path,encoder.Save);}
     Save(lit,Path.Combine(output,"actor-968-tag-check.png"));Save(dark,Path.Combine(output,"actor-968-absent.png"));
     var overlay=new PlayerTagsOverlay();overlay.Update(camera,W,H,match.Tags(timeMs));overlay.Measure(new Size(W,H));overlay.Arrange(new Rect(0,0,W,H));overlay.UpdateLayout();var tb=new RenderTargetBitmap(W,H,96,96,PixelFormats.Pbgra32);
     tb.Render(overlay);var tp=new byte[W*H*4];tb.CopyPixels(tp,W*4,0);var comp=(byte[])lit.Clone();
     for(var i=0;i<W*H;i++){var al=tp[i*4+3];for(var c=0;c<3;c++)comp[i*4+c]=(byte)Math.Min(255,tp[i*4+c]+comp[i*4+c]*(255-al)/255);}
     void Mark(int x,int y,byte r,byte g,byte b){if(x<0||y<0||x>=W||y>=H)return;var o=(y*W+x)*4;comp[o]=b;comp[o+1]=g;comp[o+2]=r;}
     for(var x=(int)pl;x<=(int)pr;x++){Mark(x,(int)pt,255,255,0);Mark(x,(int)pb,255,255,0);}for(var y=(int)pt;y<=(int)pb;y++){Mark((int)pl,y,255,255,0);Mark((int)pr,y,255,255,0);}
     Save(comp,Path.Combine(output,"actor-968-tag-check.tags.png"));
     var ok=Math.Abs(mt-pt)<=3&&Math.Abs(ml-ul)<=3&&Math.Abs(mr-ur)<=3;var ms=match.Sample(match.IndexOfGuid(968),timeMs)!.Value;
     File.WriteAllText(Path.Combine(output,"actor-968-tag-check.json"),JsonSerializer.Serialize(new{Passed=ok,TimeMs=timeMs,Chosen=entry,Tries=tries,RendererActorRoot=gpu.LastSecondActorRoot,RecordedSecondActorRoot=a.NativeRootCm,MatchDataRoot=ms.NativeRootCm,
      MatchDataVsActorTrackCm=(ms.NativeRootCm-a.NativeRootCm).Length,Rule="mask = |frame(t) - frame(457.000 s, actor absent)| > 12 in any channel, same camera; compared above 45% of the projected height (ground shadows excluded)",Tolerance="3 px"},indented));
     if(!ok)throw new InvalidDataException("Projected actor extent does not match the rendered actor pixels.");return;
    }
   }
   File.WriteAllText(Path.Combine(output,"actor-968-tag-check.json"),JsonSerializer.Serialize(new{Passed=false,Tries=tries},indented));throw new InvalidDataException("No unobstructed camera found around actor 968.");
  }
  finally{viewer.Close();}
 }
 // traceSamples > 0 renders the frame with the path tracer (MVM_GL_46) instead of the raster export. When the POV is Clove #968's own, a control
 // frame (the same frame without PovCharacterGuid, i.e. actor 968 drawn) is rendered too, to show the body that the POV leaves out.
 public static async Task RenderPovAsync(string output,int player,long timeMs,int width=1280,int height=720,int traceSamples=0)
 {
  var tagsPath=Path.ChangeExtension(output,".tags.png");var jsonPath=Path.ChangeExtension(output,".json");var controlPath=Path.ChangeExtension(output,".control-body-drawn.png");
  if(!string.Equals(Path.GetExtension(output),".png",StringComparison.OrdinalIgnoreCase)||new[]{output,tagsPath,jsonPath,controlPath}.Any(x=>File.Exists(x)||Directory.Exists(x)))throw new IOException("Frame render outputs (.png, .tags.png, .json, .control-body-drawn.png) must all be new.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1 or attach a secondary display.");
  if(traceSamples is <0 or >65536)throw new ArgumentOutOfRangeException(nameof(traceSamples));
  if(traceSamples>0)Environment.SetEnvironmentVariable("MVM_GL_46","1");// compute + bindless need a 4.3+ context (as --render-pathtraced)
  var match=MatchData.LoadBundled();var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);
  if(player<-1||player>=match.Players.Count)throw new ArgumentOutOfRangeException(nameof(player),"Player index must be 0-9, or -1 for the SeekWorld frame.");
  var frame=player<0?clip.SeekWorld(match,timeMs):GeneralPovWeapon.ForPresentation(clip.SeekPov(match,player,timeMs,match.PovHorizontalFov));var ownBody=frame.IsOwnPovOf(RecordedSecondActor.Guid);
  var viewer=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
  try
  {
   viewer.ShowActivated=false;viewer.ShowInTaskbar=false;viewer.WindowStartupLocation=WindowStartupLocation.Manual;
   viewer.Left=NativePlacement.Left;viewer.Top=NativePlacement.Top;viewer.Width=1280;viewer.Height=840;viewer.Show();
   var gpu=viewer.GpuViewport??throw new InvalidOperationException("GPU replay preview missing.");
   for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
   if(frame.FirstPersonWeapon){((Slider)viewer.FindName("SceneTimeline")).Value=timeMs;var start=gpu.RenderCallbacks;for(var tries=0;tries<100&&gpu.RenderCallbacks<start+5;tries++)await Task.Delay(50);}// as --render-frame
   var clock=Stopwatch.StartNew();
   Task<byte[]> Render(ReplayFrame f)=>traceSamples>0?gpu.CapturePathTracedFrameAsync(f,width,height,traceSamples,null,f.FirstPersonWeapon).WaitAsync(TimeSpan.FromHours(1)):gpu.CaptureExportFrameAsync(f,width,height,CancellationToken.None,includeFirstPersonOverlay:f.FirstPersonWeapon).WaitAsync(TimeSpan.FromSeconds(60));
   var pixels=await Render(frame);var renderSeconds=clock.Elapsed.TotalSeconds;
   var sameFrame=ReferenceEquals(gpu.CurrentFrame,frame);var vmSequence=gpu.ViewmodelAssetSequence;var vmContent=gpu.ViewmodelContent is not null;var actorModels=gpu.LastSecondActorModelsDrawn;
   void Save(byte[] bgra,string path){var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,bgra,width*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(path,encoder.Save);}
   Save(pixels,output);
   var overlay=new PlayerTagsOverlay();overlay.Update(frame.Camera,width,height,match.Tags(timeMs,player));overlay.Measure(new Size(width,height));overlay.Arrange(new Rect(0,0,width,height));overlay.UpdateLayout();
   var tagsBitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);tagsBitmap.Render(overlay);var tagPixels=new byte[width*height*4];tagsBitmap.CopyPixels(tagPixels,width*4,0);
   var composite=(byte[])pixels.Clone();for(var i=0;i<composite.Length;i+=4){var a=tagPixels[i+3];if(a==0)continue;for(var c=0;c<3;c++)composite[i+c]=(byte)Math.Min(255,tagPixels[i+c]+composite[i+c]*(255-a)/255);}
   Save(composite,tagsPath);
   object? control=null;
   if(ownBody&&gpu.PlayersEnabled)
   {
    if(gpu.LastPlayerGuids.Contains((int)RecordedSecondActor.Guid))throw new InvalidDataException("The selected POV player's body was drawn.");
    control=new{Check="Selected character GUID excluded from the shared raster/trace player draw list",PlayerBodies=gpu.LastPlayerBodiesDrawn,PlayerGuids=gpu.LastPlayerGuids};
   }
   else if(ownBody&&traceSamples>0&&Environment.GetEnvironmentVariable("MVM_TRACE_ACTOR_OFF")=="1")control=new{Skipped="MVM_TRACE_ACTOR_OFF=1: the tracer drops actor 968 everywhere, so this run is the actor-free reference for the own-POV trace"};
   else if(ownBody)
   {
    var shown=frame with{PovCharacterGuid=-1};var controlPixels=await Render(shown);var controlModels=gpu.LastSecondActorModelsDrawn;Save(controlPixels,controlPath);
    var changed=0;for(var i=0;i<pixels.Length;i+=4)if(pixels[i]!=controlPixels[i]||pixels[i+1]!=controlPixels[i+1]||pixels[i+2]!=controlPixels[i+2])changed++;
    control=new{File=Path.GetFileName(controlPath),Actor968ModelsDrawn=controlModels,ChangedPixelsVsOwnPov=changed,ChangedFraction=changed/(double)(width*height)};
    if(actorModels!=0||controlModels==0||changed<width*height/50)throw new InvalidDataException($"Own-POV body check failed: own POV drew {actorModels} actor models, control drew {controlModels}, {changed} pixels differ.");
   }
   // The hidden WPF stage (GPU fallback; NativeStageWindow also feeds it every frame in cinematic mode) must take POV/world frames too:
   // no viewmodel without FirstPersonWeapon, the GPU's viewmodel sequence with it. A refusal is recorded in the sidecar, then fails the run.
   bool wpfOk;string wpf;
   try{viewer.Stage.SetReplayFrame(frame);var content=viewer.Stage.ViewmodelContent is not null;wpfOk=frame.FirstPersonWeapon?content&&viewer.Stage.ViewmodelAssetSequence==vmSequence:!content;wpf="accepted; viewmodel "+(content?viewer.Stage.ViewmodelAssetSequence:"none");}
   catch(Exception error){wpfOk=false;wpf="refused: "+error.GetType().Name+": "+error.Message;}
   var sample=player<0?null:match.Sample(player,timeMs);
   NativeStage.WriteAtomicFile(jsonPath,stream=>JsonSerializer.Serialize(stream,new{Player=player<0?null:match.Players[player],Source=player<0?"SeekWorld (shot-camera world frame)":"SeekPov",TimeMs=timeMs,Round=match.RoundAt(timeMs)?.Number,PovKind=frame.Pov.ToString(),frame.FirstPersonWeapon,frame.PovCharacterGuid,frame.Camera,frame.Equipment,frame.Magazine,frame.Reserve,frame.MotionEvidence,frame.ShotOccurred,
    Sample=sample,GpuDrewThisFrame=sameFrame,ViewmodelContentPresent=vmContent,ViewmodelAssetSequence=vmSequence,Width=width,Height=height,Gpu=gpu.GpuName,Renderer=traceSamples>0?$"path traced, {traceSamples} spp":"raster export",RenderSeconds=renderSeconds,
    Actor968Drawn=actorModels>0,OwnBodyHidden=ownBody,OwnBodyControl=control,WpfFallback=new{Accepted=wpfOk,Result=wpf},
    PlayerBodiesDrawn=gpu.LastPlayerBodiesDrawn,PlayerGunsDrawn=gpu.LastPlayerGunsDrawn,RenderedPlayerGuids=gpu.LastPlayerGuids,
    Tags=overlay.VisibleTags.Select(t=>new{t.Label,t.Screen.X,t.Screen.Y,t.DepthCm}),Note=gpu.PlayersEnabled?"Alive players use recorded roots and equipment; animation, facing, attachment and reconstructed POV weapon poses are inferred. The selected POV body is excluded. Tags are a preview overlay, not part of the export.":"Legacy actor-only renderer; tags mark recorded positions and are a preview overlay."},indented));
   if(!sameFrame)throw new InvalidOperationException("The GPU frame was replaced before capture.");
   if(!wpfOk)throw new InvalidDataException("WPF fallback stage did not handle this frame: "+wpf);
  }
  finally{viewer.Close();}
 }
}
