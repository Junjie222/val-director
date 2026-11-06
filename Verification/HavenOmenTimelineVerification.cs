using System.Text.Json;
namespace ValorantMvm;

// CPU-only acceptance for recorded Shrouded Step discontinuities. The four short
// Haven teleports below passed the older 10 m displacement heuristic, causing the
// body and POV to sweep across 5.9-8.9 m between two 7-8 ms recorded samples.
internal static class HavenOmenTimelineVerification
{
 internal static int Run(string output)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Use a new Omen verification output directory.");
  Directory.CreateDirectory(output);var failures=new List<string>();var checks=new List<object>();
  void Check(bool value,string message){checks.Add(new{Passed=value,Message=message});if(!value)failures.Add(message);}
  Check(!HavenOmenTimeline.ContainsBoundary([100L],99,100)&&HavenOmenTimeline.ContainsBoundary([100L],100,108)&&!HavenOmenTimeline.ContainsBoundary([100L],101,108),"Arrival marks the outgoing recorded sample interval; the incoming interval and later motion remain unchanged");
  Check(!HavenOmenTimeline.ContainsBoundary([],100,108)&&!HavenOmenTimeline.ContainsBoundary([100L],100,100)&&!HavenOmenTimeline.ContainsBoundary([100L],108,100),"Missing arrivals, exact samples and reversed intervals do not create a teleport");
  var pack=ReplayPacks.Active;Check(pack.ReplaySha256=="bd16ef1952fa90771513dca590873197b05d03986731677dff6a3b31ca480946","The active replay is the recorded Haven acceptance source");
  var match=MatchData.LoadBundled();var player=match.Players.SingleOrDefault(p=>p.AgentCodename=="Wraith");
  Check(player is {CharacterGuid:1114,Index:5},"Omen is resolved by agent identity and its recorded character GUID");
  var rows=new List<object>();
  if(player is not null)
  {
   var arrivalRecords=RecordedAbilityEffects.LoadBundled().Effects.Where(e=>e.CharacterGuid==player.CharacterGuid&&e.Path==HavenOmenTimeline.ShortTeleportArrive).ToArray();
   Check(arrivalRecords.Length==12&&arrivalRecords.All(e=>e.Kind=="oneshot"&&e.Basis=="recorded"),"Twelve source-recorded Arrive one-shots are separate from continuous Depart effects and twenty-two equipment selections");
   var arrivals=arrivalRecords.Where(e=>e.Kind=="oneshot"&&e.Basis=="recorded").ToArray();
   var times=match.SampleTimes(player.Index);var intervals=new List<(long Prev,long Next)>();
   var clip=ReplayClip.MatchOnly(ReplayPacks.ActiveMap??ReplayPacks.Pitt,"Omen recorded teleport boundary verification");
   foreach(var e in arrivals)
   {
    var before=times.LastOrDefault(t=>t<=e.TimeMs);var after=times.FirstOrDefault(t=>t>e.TimeMs);intervals.Add((before,after));var middle=before+(after-before)/2;
    var endpoints=match.Sample(player.Index,before) is not null&&match.Sample(player.Index,after) is not null;
    var cut=HavenOmenTimeline.HasTeleportCut(player.CharacterGuid,before,after);var body=match.Sample(player.Index,middle) is null;var pov=match.PovCamera(player.Index,middle,103) is null;
    Check(cut&&endpoints&&body&&pov,$"Recorded arrival {e.TimeMs} preserves both observed endpoints and never interpolates body or POV between them");
    var sourceCamera=match.PovCamera(player.Index,before,103);var destinationCamera=match.PovCamera(player.Index,after,103);var beforeFallback=match.PovCameraOrLastValid(player.Index,before,103);var afterFallback=match.PovCameraOrLastValid(player.Index,after,103);
    Check(sourceCamera is not null&&destinationCamera is not null&&beforeFallback.Live&&afterFallback.Live&&beforeFallback.Pose==sourceCamera&&afterFallback.Pose==destinationCamera,$"POV fallback preserves live observed cameras before and after arrival {e.TimeMs}");
    var fallback=match.PovCameraOrLastValid(player.Index,middle,103);var seek=clip.SeekPov(match,player.Index,middle,103);
    Check(sourceCamera is not null&&!fallback.Live&&fallback.Pose==sourceCamera&&seek.Camera==sourceCamera&&seek.Pov==PovKind.None&&!seek.FirstPersonWeapon,$"POV fallback and SeekPov hold the exact observed source camera across arrival {e.TimeMs}, without throwing or fabricating a live view");
    if(match.PovCamera(player.Index,before-1,103) is { } normal){var unchanged=match.PovCameraOrLastValid(player.Index,before-1,103);Check(unchanged.Live&&unchanged.Pose==normal,$"Ordinary movement immediately before arrival {e.TimeMs} retains its original live camera");}
    rows.Add(new{e.TimeMs,e.Kind,e.Basis,PreviousSample=before,NextSample=after,Middle=middle,EndpointsPreserved=endpoints,BeforeCameraLive=beforeFallback.Live,AfterCameraLive=afterFallback.Live,HeldInteriorCameraLive=fallback.Live,HeldInteriorMatchesSource=sourceCamera is not null&&fallback.Pose==sourceCamera,SeekPovKind=seek.Pov.ToString(),NoBodyBetween=body,NoPovBetween=pov});
   }
   var shortPairs=new[]{(162585L,162593L),(508681L,508689L),(1164886L,1164893L),(1668406L,1668414L)};
   Check(shortPairs.All(p=>intervals.Contains(p)),"All four recorded teleports below the older 10 m heuristic are covered");
   var order=shortPairs.Select(p=>HavenOmenTimeline.HasTeleportCut(player.CharacterGuid,p.Item1,p.Item2)).ToArray();
   Check(order.SequenceEqual(shortPairs.Reverse().Select(p=>HavenOmenTimeline.HasTeleportCut(player.CharacterGuid,p.Item1,p.Item2)).Reverse()),"Reverse queries produce the same teleport boundaries");
   Check(!HavenOmenTimeline.HasTeleportCut(match.Players.First(p=>p.Index!=player.Index).CharacterGuid,162585,162593),"Omen's recorded arrival never cuts another player's track");
   foreach(var other in match.Players.Where(p=>p.Index!=player.Index))
   {
    var observed=match.SampleTimes(other.Index).FirstOrDefault(t=>match.PovCamera(other.Index,t,103) is not null);var normal=match.PovCamera(other.Index,observed,103);var unchanged=match.PovCameraOrLastValid(other.Index,observed,103);
    Check(normal is not null&&unchanged.Live&&unchanged.Pose==normal,$"Player {other.Index}'s supported observed camera remains live and unchanged");
   }
  }
  File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{Passed=failures.Count==0,Checks=checks,Failures=failures,Rows=rows,Scope="CPU recorded Omen arrival boundaries only. Native dissolve, animation and pixels require separate acceptance."},new JsonSerializerOptions{WriteIndented=true}));
  return failures.Count==0?0:1;
 }
}
