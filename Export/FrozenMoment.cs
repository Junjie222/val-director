using System.Text.Json.Serialization;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// A frozen moment in a work-area render: the replay holds still at TimeMs for Seconds of output while the camera orbits OrbitDeg
// around the point it looks at (eased in and out). Positive degrees turn counter-clockwise seen from above.
public sealed record FreezePoint([property:JsonRequired] long TimeMs,[property:JsonRequired] double Seconds,[property:JsonRequired] double OrbitDeg);

// Frozen moments insert held frames into the work-area frame plan (after any time curve). Every held frame renders the same replay time,
// so the world is identical across the hold and only the camera moves (see Pivot and Held).
static class FrozenMoment
{
 internal const int MaxPoints=32;internal const double MinSeconds=.1,MaxSeconds=20;
 internal static readonly (string Name,double Seconds,double Orbit,string Tip)[] Recipes=
 [("Hold 1 s",1,0,"Stop time for one second; the camera stays put"),("Orbit 90° · 2 s",2,90,"Stop time, swing a quarter turn around the moment and back"),
  ("Orbit 180° · 3 s",3,180,"Stop time, swing to the other side and back"),("Full turn · 4 s",4,360,"Stop time and circle the moment once")];
 internal static void Validate(IReadOnlyList<FreezePoint>? points)
 {
  if(points is null)return;if(points.Count is <1 or >MaxPoints)throw new InvalidDataException("Frozen moments: 1 to 32 per project.");
  for(var i=0;i<points.Count;i++)
  {
   var p=points[i];if(p is null||p.TimeMs<0||!double.IsFinite(p.Seconds)||p.Seconds<MinSeconds||p.Seconds>MaxSeconds||!double.IsFinite(p.OrbitDeg)||Math.Abs(p.OrbitDeg)>360)throw new InvalidDataException("Frozen moment "+(i+1)+": hold 0.1–20 s, orbit −360° to 360°.");
   if(i>0&&p.TimeMs<=points[i-1].TimeMs)throw new InvalidDataException("Frozen moments must be in strictly increasing time order.");
  }
 }
 internal static FreezePoint[] Add(IReadOnlyList<FreezePoint>? existing,long at,int recipe)
 {
  var r=Recipes[recipe];var result=(existing??[]).Where(p=>p.TimeMs!=at).Append(new FreezePoint(Math.Max(0,at),r.Seconds,r.Orbit)).OrderBy(p=>p.TimeMs).ToArray();Validate(result);return result;
 }
 // Hold is NaN for a normal frame, else the 0..1 progress through its freeze.
 internal sealed record Plan(long[] Times,double[] Hold,int[] Freeze){internal bool Held(int i)=>!double.IsNaN(Hold[i]);}
 internal static Plan Build(long[] frames,IReadOnlyList<FreezePoint>? freezes,VideoFrameRate rate,long startMs,long endMs)
 {
  if(freezes is not {Count:>0})return new(frames,[..frames.Select(_=>double.NaN)],[..frames.Select(_=>-1)]);
  Validate(freezes);var times=new List<long>();var hold=new List<double>();var owner=new List<int>();var next=0;
  void Insert(int f){var p=freezes[f];var n=Math.Max(1,(int)Math.Round(p.Seconds*rate.Value));for(var k=0;k<n;k++){times.Add(p.TimeMs);hold.Add(n==1?0:k/(n-1d));owner.Add(f);}}
  foreach(var t in frames){while(next<freezes.Count&&freezes[next].TimeMs<=t){if(freezes[next].TimeMs>=startMs&&freezes[next].TimeMs<endMs)Insert(next);next++;}times.Add(t);hold.Add(double.NaN);owner.Add(-1);}
  while(next<freezes.Count){if(freezes[next].TimeMs>=startMs&&freezes[next].TimeMs<endMs)Insert(next);next++;}
  return new([..times],[..hold],[..owner]);
 }
 internal static double Ease(double u)=>u*u*(3-2*u);
 // Turn angle through the hold: a full turn eases once around; a partial orbit swings out and back, so time resumes on the same view.
 internal static double Angle(FreezePoint f,double progress)=>Math.Abs(f.OrbitDeg)>=360?f.OrbitDeg*Ease(progress):f.OrbitDeg*(1-Math.Cos(2*Math.PI*progress))/2;
 static Vector3D Forward(CameraPose c){var y=c.Yaw*Math.PI/180;var p=c.Pitch*Math.PI/180;return new(Math.Sin(y)*Math.Cos(p),Math.Cos(y)*Math.Cos(p),Math.Sin(p));}
 // The point the camera turns around: the nearest living player in front with a clear line (within 30 degrees and 25 m; recorded
 // positions), else the first map surface along the view 1.5 to 6 m away (render geometry, INFERRED), else 4 m ahead.
 internal static Point3D Pivot(CameraPose c,long timeMs,MatchData? match,WorldRays? rays)
 {
  var eye=new Point3D(c.X,c.Y,c.Z);var forward=Forward(c);Point3D? best=null;var bestScore=double.MaxValue;
  if(match is not null)for(var p=0;p<match.Players.Count;p++)
  {
   if(match.Sample(p,timeMs) is not {Alive:true} s)continue;var v=s.NativeRootCm-eye;var d=v.Length;if(d<80||d>2500)continue;
   var angle=Vector3D.AngleBetween(forward,v);if(angle>30)continue;if(rays?.First(eye,v/d,d-40) is not null)continue;var score=angle+d/100;if(score<bestScore){bestScore=score;best=s.NativeRootCm;}
  }
  if(best is { } player)return player;
  return eye+forward*(rays?.First(eye,forward,600) is { } hit?Math.Clamp(hit-20,150,600):400);
 }
 // Rigid turn of the camera about the vertical axis through the pivot: the pivot keeps its place in the frame. scale pulls the camera
 // toward the pivot along its line (a camera arm), which also keeps the pivot in place.
 internal static CameraPose Orbit(CameraPose c,Point3D pivot,double degrees,double scale=1)
 {
  if(degrees==0&&scale==1)return c;var a=degrees*Math.PI/180;var ox=c.X-pivot.X;var oy=c.Y-pivot.Y;var oz=c.Z-pivot.Z;
  return c with{X=pivot.X+(ox*Math.Cos(a)-oy*Math.Sin(a))*scale,Y=pivot.Y+(ox*Math.Sin(a)+oy*Math.Cos(a))*scale,Z=pivot.Z+oz*scale,Yaw=CameraMath.Wrap(c.Yaw-degrees)};
 }
 internal static CameraPose Orbit(CameraPose c,double pivotDistance,double degrees)=>Orbit(c,new Point3D(c.X,c.Y,c.Z)+Forward(c)*pivotDistance,degrees);
 // The held camera at a hold progress: turned about the pivot and pulled in wherever a map surface stands between it and the pivot.
 // Clearance is sampled every 5 degrees and slope-limited, so the arm moves smoothly, never in single-frame jumps.
 const double ArmCmPerDegree=6;
 internal static CameraPose Held(CameraPose start,Point3D pivot,FreezePoint f,double progress,WorldRays? rays)
 {
  var turn=Angle(f,progress);if(turn==0)return start;var radius=(new Point3D(start.X,start.Y,start.Z)-pivot).Length;if(rays is null||radius<1)return Orbit(start,pivot,turn);
  var span=Math.Abs(f.OrbitDeg);var steps=(int)Math.Ceiling(span/5)+1;var clear=new double[steps];
  for(var i=0;i<steps;i++){var probe=Orbit(start,pivot,Math.Sign(f.OrbitDeg)*Math.Min(span,i*5));var v=new Point3D(probe.X,probe.Y,probe.Z)-pivot;var d=v.Length;clear[i]=rays.First(pivot,v/d,d+30) is { } hit?Math.Max(40,hit-30):radius;}
  // Slope limit (both directions): the arm may change by at most 6 cm per degree of turn, so it closes in ahead of a wall.
  for(var i=1;i<steps;i++)clear[i]=Math.Min(clear[i],clear[i-1]+ArmCmPerDegree*5);for(var i=steps-2;i>=0;i--)clear[i]=Math.Min(clear[i],clear[i+1]+ArmCmPerDegree*5);
  var at=Math.Abs(turn)/5;var k=Math.Min((int)Math.Floor(at),steps-1);var frac=at-k;var allowed=k+1<steps?clear[k]+(clear[k+1]-clear[k])*frac:clear[k];
  return Orbit(start,pivot,turn,Math.Min(1,allowed/radius));
 }
 static (CameraPose Start,long Time,FreezePoint Freeze,Point3D Pivot)? lastPivot;
 internal static CameraPose HeldCamera(CameraPose atFreeze,FreezePoint freeze,double progress)
 {
  var rays=WorldRays.Current;Point3D pivot;
  if(lastPivot is { } cached&&cached.Start==atFreeze&&cached.Time==freeze.TimeMs&&cached.Freeze==freeze)pivot=cached.Pivot;
  else{pivot=Pivot(atFreeze,freeze.TimeMs,MatchData.LoadBundled(),rays);lastPivot=(atFreeze,freeze.TimeMs,freeze,pivot);}
  return Held(atFreeze,pivot,freeze,progress,rays);
 }
}
