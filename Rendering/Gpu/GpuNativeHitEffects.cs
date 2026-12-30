using System.Windows.Media.Media3D;
namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 internal static bool NativeHitsEnabled=>NativeHitPresentation.Available&&Environment.GetEnvironmentVariable("MVM_NATIVE_HITS_OFF")!="1";
 // The game pulls hit particles up to a metre toward the viewer, so the body does not hide them. A Follow camera held close by a wall, or a
 // free camera beside the player, would have the glow on its lens and the whole picture in one colour: at most this share of the way is used
 // (authored limit; from three metres on the game's own value applies).
 internal const double NearPull=.35;
 internal static Vector3D CameraPull(Point3D center,Point3D eye,double offsetCm)
 {
  var toCamera=eye-center;var distance=toCamera.Length;if(offsetCm==0||distance<1e-4)return default;
  return toCamera*(Math.Min(offsetCm,distance*NearPull)/distance);
 }
 internal static IReadOnlyList<ShotEffectPart> NativeWorldHitGeometry(ReplayFrame frame,ShotEvents events,MatchData match)
 {
  if(!NativeHitsEnabled)return [];var native=NativeHitPresentation.LoadBundled();var result=new List<ShotEffectPart>();var eye=new Point3D(frame.Camera.X,frame.Camera.Y,frame.Camera.Z);
  var camera=NativeStage.CameraBasis(frame.Camera);var cameraRight=Vector3D.CrossProduct(camera.Forward,camera.Up);cameraRight.Normalize();var cameraBasis=new MuzzleBasis(camera.Forward,cameraRight,camera.Up);
  // Recorded damage is authoritative even when its weapon art or the shooter's sampled
  // pose is unavailable. Detached particles retain their complete source burst window.
  foreach(var shot in events.All.Where(s=>s.TimeMs<=frame.TimeMs&&frame.TimeMs-s.TimeMs<native.MaximumLookbackMs))
  {
   var shooterView=frame.Pov!=PovKind.None&&frame.PovBodyGuid>0&&frame.PovBodyGuid==shot.ShooterGuid;
   foreach(var impact in shot.Impacts.Where(i=>i.VictimPlayer>=0&&!frame.HidesPlayer(i.VictimPlayer)))
   {
    var point=ShotEvents.OnBody(impact,shot.TimeMs,(player,time)=>match.Sample(player,time)?.NativeRootCm);var sampled=native.Sample(shot,impact,frame.TimeMs,eye,shooterView,null,point);var basis=MuzzleAxes(sampled.Direction);
    foreach(var particle in sampled.Particles)
    {
     var sprite=particle.Sprite;var anchor=point;var center=anchor+basis.Map(sprite.OffsetCm);
     anchor+=CameraPull(center,eye,particle.CameraOffsetCm);
     var placement="native character hit: "+sampled.Selection!.Table+" / "+sampled.Selection.Key+"; source orientation "+sampled.Selection.Orientation+"; native distance scale "+sampled.DistanceScale.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+"; "+string.Join("; ",sampled.Diagnostics);
     if(NativeSpriteQuad(sprite,shot.EffectId,impact.Killed?"kill-impact":"impact",anchor,basis,eye,placement,null,cameraBasis) is{} part)
      result.Add(part with{RecordedEndpoint=true,NativeAnchor=point});
    }
   }
  }
  return result;
 }
}
