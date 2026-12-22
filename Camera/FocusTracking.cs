using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Depth of field that stays on a player or a scene actor. The followed eyes are always sharp; when the target changes on a key, the focus
// moves from the one to the other like a pulled lens (critically damped, in 1/distance, so the blur changes evenly). Everything is a
// function of replay time: the viewport, a scrub, a still and every render frame agree.
static class FocusTracking
{
 internal const string Channel="lens.focus-target";
 internal const int FirstActor=1000;
 // The Studio answers where the eyes of a target are and what it is called. No Studio, or a target that is not there: no tracking.
 internal static Func<int,double,Point3D?>? TargetAt {get;set;}
 internal static Func<int,string?>? NameOf {get;set;}
 // Players are 1, 2, …; a scene actor is found again by its id.
 internal static int PlayerTarget(int player)=>player+1;
 internal static int ActorTarget(string id){var hash=2166136261u;foreach(var c in id)hash=(hash^c)*16777619u;return FirstActor+(int)(hash&0xFFFFFF);}
 internal static string Name(int target)=>target==0?"Off":NameOf?.Invoke(target)??"Missing target";
 // The share of a focus pull that is done after a time; 95 % after the pull's length.
 internal static double Pulled(double ms,double seconds){if(ms<0)return 0;if(seconds<=0)return 1;var x=4.744*ms/1000/seconds;return 1-(1+x)*Math.Exp(-x);}
 // What the lens is on at a time: the current target and the ones a running pull is still leaving.
 internal static List<(int Target,double Weight)> Weights(CompositionSettings s,SceneKeyAnimation keys,double timeMs)
 {
  var result=new List<(int Target,double Weight)>();if(keys.Steps(Channel) is not { } steps){result.Add((s.FocusTarget,1));return result;}
  var left=1d;var i=Array.FindLastIndex(steps.Times,t=>t<=timeMs);
  for(;i>0&&left>1e-3;i--)
  {
   // Weight of a target = what its own pull has done, less what the pulls after it have taken away.
   var arrived=Pulled(timeMs-steps.Times[i],s.FocusPullSeconds);var weight=arrived-(1-left);if(weight<=0)continue;Add((int)steps.Values[i],weight);left=1-arrived;
  }
  if(left>1e-3||result.Count==0)Add((int)steps.Values[Math.Max(0,i)],left);return result;
  void Add(int target,double weight){var at=result.FindIndex(r=>r.Target==target);if(at<0)result.Add((target,weight));else result[at]=(target,result[at].Weight+weight);}
 }
 // Forward distance as the lens counts it. A target that leaves the picture sideways or passes behind the camera keeps a sensible distance.
 internal static double Depth(CameraPose camera,Point3D target)
 {
  var to=target-new Point3D(camera.X,camera.Y,camera.Z);return Math.Max(Vector3D.DotProduct(to,NativeStage.CameraBasis(camera).Forward),to.Length*.5);
 }
 internal static double? DistanceCm(CompositionSettings s,SceneKeyAnimation keys,CameraPose camera,double timeMs)
 {
  if(!s.DepthOfField||TargetAt is not { } find)return null;var weights=Weights(s,keys,timeMs);if(weights.All(w=>w.Target==0))return null;
  double sum=0,inverse=0;
  for(var i=0;i<weights.Count;i++)
  {
   var (target,weight)=weights[i];
   double? distance=target!=0?find(target,timeMs) is { } at?Depth(camera,at):null:s.AutoFocus?null:s.FocusDistanceCm;
   // The centre distance is only known on the graphics card, so a pull to continuous focus or to a missing target is a cut.
   if(distance is not { } d){if(i==0)return null;continue;}
   sum+=weight;inverse+=weight/Math.Max(10,d);
  }
  return sum>0?Math.Clamp(sum/inverse,10,100000):null;
 }
 // The settings a lens draws with: a tracked focus is a manual distance for this frame.
 internal static CompositionSettings Apply(CompositionSettings s,CameraPose camera,double timeMs)=>DistanceCm(s,RenderSettings.SceneKeys,camera,timeMs) is { } d?s with{AutoFocus=false,FocusDistanceCm=d}:s;
}
