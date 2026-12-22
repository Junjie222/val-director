using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Which players and scene actors the depth of field can follow, and where their eyes are at a replay time (Camera/FocusTracking.cs).
sealed partial class StudioWindow
{
 Func<int,double,Point3D?>? focusTargetAt;Func<int,string?>? focusTargetName;(int Id,string Name)[] focusTargets=[];
 void WireFocusTracking()
 {
  focusTargetAt=FocusTargetAt;focusTargetName=id=>focusTargets.FirstOrDefault(t=>t.Id==id).Name??(id<FocusTracking.FirstActor&&match.Players.ElementAtOrDefault(id-1) is { } p?p.Label:null);
  FocusTracking.TargetAt=focusTargetAt;FocusTracking.NameOf=focusTargetName;
  Closed+=(s,e)=>{if(ReferenceEquals(FocusTracking.TargetAt,focusTargetAt)){FocusTracking.TargetAt=null;FocusTracking.NameOf=null;}};
 }
 void SyncFocusTargets(IEnumerable<BoneCameraPanel.Target> targets)
 {
  focusTargets=[..targets.Select(t=>(t.ActorId is { } id?FocusTracking.ActorTarget(id):FocusTracking.PlayerTarget(t.Index),t.Label.Split(" — ")[0]))];composition?.SetFocusTargets(focusTargets);
 }
 Point3D? FocusTargetAt(int target,double timeMs)
 {
  var t=(long)Math.Clamp(Math.Round(timeMs),0,match.DurationMs);
  if(target>=FocusTracking.FirstActor)
  {
   var actor=RenderSettings.CompositionAt(t).Objects?.FirstOrDefault(o=>o.Kind=="actor"&&!o.Hidden&&o.Actor is not null&&FocusTracking.ActorTarget(o.Id)==target);if(actor is null)return null;
   var eye=SceneActors.CameraFor(actor,editor.Shots,timeMs,90);return new(eye.X,eye.Y,eye.Z);
  }
  var who=target-1;if(who<0||who>=match.Players.Count)return null;if(match.PovCamera(who,t,90) is { } camera)return new(camera.X,camera.Y,camera.Z);
  // The recorded root is the middle of the body: a standing player's eyes are above it, a fallen one lies below it.
  return match.Sample(who,t) is { } s?s.NativeRootCm+new Vector3D(0,0,!s.Alive?-80:s.Crouched?35:65):null;
 }
}
