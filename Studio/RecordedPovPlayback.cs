namespace ValorantMvm;

// Imported actor motion has its own clock inside the host replay. Its last pose is held outside the captured interval.
readonly record struct RecordedPovPlayback(long StartMs,long EndMs)
{
 internal static RecordedPovPlayback? For(SceneObject? actor,IReadOnlyList<CameraShot> shots,long duration)
 {
  if(actor?.Actor is null)return null;
  var span=SceneActors.TrackSpan(actor);
  if(span is null)
  {
   // Older Source exports store the recorded POV as a single actor-bound camera path.
   foreach(var shot in shots)
   {
    if(shot.PovActorId!=actor.Id||shot.Keys.Count<2)continue;
    if(span is not null)return null; // Multiple authored paths have independent playback ranges.
    span=(shot.Keys[0].TimeMs,shot.Keys[^1].TimeMs);
   }
  }
  if(span is not { } bounds)return null;
  var end=Math.Min(duration,bounds.EndMs);
  return bounds.StartMs<end?new(bounds.StartMs,end):null;
 }

 internal bool ContainsFrame(long time)=>time>=StartMs&&time<=EndMs;

 internal long Restart(ReplayWorkArea? workArea)=>
  workArea is { } area&&area.StartMs>=StartMs&&area.StartMs<EndMs?area.StartMs:StartMs;

 internal ReplayWorkArea? IntersectLoop(ReplayWorkArea? loop)
 {
  if(loop is null)return null;
  if(loop.StartMs>=StartMs&&loop.EndMs<=EndMs)return loop;
  var start=Math.Max(StartMs,loop.StartMs);
  var end=Math.Min(EndMs,loop.EndMs);
  return PlaybackLoop.Usable(start,end)?new(start,end):null;
 }

 internal long StartPlaying(long time,ReplayWorkArea? workArea,ReplayWorkArea? activeLoop)
 {
  var loop=IntersectLoop(activeLoop);
  if(time<StartMs||time>=EndMs)return loop?.StartMs??Restart(workArea);
  return loop is not null&&time>=loop.EndMs?loop.StartMs:time;
 }
}
