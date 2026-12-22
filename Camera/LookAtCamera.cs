using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Look at: a campath whose camera keeps turning toward a player or a scene actor while its keys move it. Target ids are those of
// FocusTracking (players 1, 2, …; actors by their id). Height is measured from the eyes; X and Y put the target off the middle of the
// picture, as a share of its width and height.
public sealed record CameraLookAt
{
 public int Target {get;init;}public double SmoothingSeconds {get;init;}=.3;public double HeightCm {get;init;}=-20;public double X {get;init;}public double Y {get;init;}
 internal void Validate()
 {
  static bool In(double v,double low,double high)=>double.IsFinite(v)&&v>=low&&v<=high;
  if(Target<1||!In(SmoothingSeconds,0,3)||!In(HeightCm,-300,300)||!In(X,-.45,.45)||!In(Y,-.45,.45))throw new InvalidDataException("The campath's Look at settings are out of range.");
 }
}
// A function of replay time alone, so a scrub, a still and every render frame agree. The recording also knows what comes next, so the
// target is averaged evenly before and after the moment: the turn is smooth without trailing behind.
static class LookAtCamera
{
 const int Side=8;const double LostMs=5000;
 internal static CameraPose Apply(CameraLookAt? look,CameraPose pose,double timeMs,Func<int,double,Point3D?>? targetAt=null)
 {
  if(look is null||(targetAt??FocusTracking.TargetAt) is not { } find||Center(look,timeMs,find) is not { } at)return pose;
  return Toward(pose,at+new Vector3D(0,0,look.HeightCm),look.X*OutputFraming.Scale,look.Y);
 }
 internal static Point3D? Center(CameraLookAt look,double timeMs,Func<int,double,Point3D?> find)
 {
  // Someone who is gone for a moment is still looked at where they were last seen.
  if(find(look.Target,timeMs) is not { } now){for(var back=100d;back<=LostMs;back+=100)if(timeMs>=back&&find(look.Target,timeMs-back) is { } seen)return seen;return null;}
  // The places are read at fixed times and only their weights slide, so even a teleport becomes one even turn.
  var reach=look.SmoothingSeconds*1000;if(reach<=0)return now;var step=reach/Side;double x=0,y=0,z=0,sum=0;
  for(var i=(long)Math.Ceiling((timeMs-reach)/step);i*step<timeMs+reach;i++)
  {
   var t=i*step;if(t<0||find(look.Target,t) is not { } p)continue;var weight=.5+.5*Math.Cos(Math.PI*(t-timeMs)/reach);x+=p.X*weight;y+=p.Y*weight;z+=p.Z*weight;sum+=weight;
  }
  return sum>1e-6?new(x/sum,y/sum,z/sum):now;
 }
 // Turns the camera so the point sits at (x, y) of the picture, measured from its middle; the position, roll and lens stay.
 internal static CameraPose Toward(CameraPose pose,Point3D point,double x,double y)
 {
  var to=point-new Point3D(pose.X,pose.Y,pose.Z);if(to.Length<15)return pose;to.Normalize();
  var yaw=Math.Atan2(to.X,to.Y)*180/Math.PI;var pitch=Math.Asin(Math.Clamp(to.Z,-1,1))*180/Math.PI;
  if(x!=0||y!=0)
  {
   var wide=Math.Tan(pose.Fov*Math.PI/360);var across=Math.Atan(2*x*wide);var up=Math.Atan(2*y*wide*9/16);
   for(var i=0;i<8;i++)
   {
    var b=NativeStage.CameraBasis(pose with{Yaw=yaw,Pitch=pitch,Roll=0});var right=Vector3D.CrossProduct(b.Forward,b.Up);var ahead=Math.Max(1e-3,Vector3D.DotProduct(to,b.Forward));
    yaw+=(Math.Atan(Vector3D.DotProduct(to,right)/ahead)-across)*180/Math.PI/Math.Max(.1,Math.Cos(pitch*Math.PI/180));pitch=Math.Clamp(pitch+(Math.Atan(Vector3D.DotProduct(to,b.Up)/ahead)-up)*180/Math.PI,-89.5,89.5);
   }
  }
  return pose with{Yaw=CameraMath.Wrap(yaw),Pitch=Math.Clamp(pitch,-89.5,89.5)};
 }
}
