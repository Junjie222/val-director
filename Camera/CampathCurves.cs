namespace ValorantMvm;

// Curves of one campath for the graph editor: each channel over time, sampled with the same interpolator playback and renders use
// (CameraMath.Sample), so the graph shows the path as it will be rendered. Yaw and roll are unwrapped for display (a turn through
// 180 degrees is one continuous line). Speed is the camera's travel speed in metres per second, from the sampled positions; it is a
// read-out, not a key value.
internal enum CampathChannel{X,Y,Z,Yaw,Pitch,Roll,Fov,Speed}
internal static class CampathCurves
{
 internal static readonly CampathChannel[] All=[CampathChannel.X,CampathChannel.Y,CampathChannel.Z,CampathChannel.Yaw,CampathChannel.Pitch,CampathChannel.Roll,CampathChannel.Fov,CampathChannel.Speed];
 internal const int MaxSamples=4096;
 internal static bool Editable(CampathChannel c)=>c!=CampathChannel.Speed;
 internal static bool Angle(CampathChannel c)=>c is CampathChannel.Yaw or CampathChannel.Roll;
 internal static string Label(CampathChannel c)=>c==CampathChannel.Fov?"FOV":c.ToString();
 internal static string Format(CampathChannel c,double v)=>c switch
 {
  CampathChannel.X or CampathChannel.Y or CampathChannel.Z=>(v/100).ToString("0.00",System.Globalization.CultureInfo.InvariantCulture)+" m",
  CampathChannel.Speed=>v.ToString("0.00",System.Globalization.CultureInfo.InvariantCulture)+" m/s",
  _=>v.ToString("0.0",System.Globalization.CultureInfo.InvariantCulture)+"°"
 };
 internal static double Value(CameraPose p,CampathChannel c)=>c switch
 {
  CampathChannel.X=>p.X,CampathChannel.Y=>p.Y,CampathChannel.Z=>p.Z,CampathChannel.Yaw=>p.Yaw,CampathChannel.Pitch=>p.Pitch,CampathChannel.Roll=>p.Roll,CampathChannel.Fov=>p.Fov,
  _=>throw new ArgumentOutOfRangeException(nameof(c),"Speed is derived from the path.")
 };
 internal static CameraPose Pose(CameraKey k)=>new(k.X,k.Y,k.Z,k.Yaw,k.Pitch,k.Roll,k.Fov);
 // One channel of a view set to a value inside the bounds every key must keep (CameraMath.ValidatePose): yaw and roll wrap,
 // pitch stops at straight up or down, FOV stays between 1 and 179 degrees, position within the world limit.
 internal static CameraPose With(CameraPose p,CampathChannel c,double v)
 {
  if(!double.IsFinite(v))return p;
  return c switch
  {
   CampathChannel.X=>p with{X=Math.Clamp(v,-1e6,1e6)},CampathChannel.Y=>p with{Y=Math.Clamp(v,-1e6,1e6)},CampathChannel.Z=>p with{Z=Math.Clamp(v,-1e6,1e6)},
   CampathChannel.Yaw=>p with{Yaw=CameraMath.Wrap(v)},CampathChannel.Pitch=>p with{Pitch=Math.Clamp(v,-90,90)},CampathChannel.Roll=>p with{Roll=CameraMath.Wrap(v)},
   CampathChannel.Fov=>p with{Fov=Math.Clamp(v,1,179)},_=>throw new ArgumentOutOfRangeException(nameof(c),"Speed cannot be keyed.")
  };
 }
 // Times: an even grid over the range with every key time inside it merged in, so a key's dot sits exactly on its curve.
 // Values[channel][i]. KeyIndex[k] is the sample index of key k, or -1 when the key lies outside the range.
 internal sealed record Series(long[] Times,double[][] Values,int[] KeyIndex)
 {
  internal (double Min,double Max) Range(CampathChannel c)
  {
   var v=Values[(int)c];if(v.Length==0)return (0,1);var min=v.Min();var max=v.Max();
   var floor=c switch{CampathChannel.X or CampathChannel.Y or CampathChannel.Z=>50d,CampathChannel.Speed=>1d,_=>5d};
   // A flat or nearly flat channel still gets a readable band around its value.
   if(max-min<floor){var mid=(min+max)/2;min=mid-floor/2;max=mid+floor/2;}
   if(c==CampathChannel.Speed)min=Math.Min(min,0);
   var pad=(max-min)*.08;return (c==CampathChannel.Speed?min:min-pad,max+pad);
  }
 }
 internal static Series Sample(CameraShot shot,long startMs,long endMs,int count)
 {
  ArgumentNullException.ThrowIfNull(shot);if(endMs<=startMs)endMs=startMs+1;count=Math.Clamp(count,2,MaxSamples);
  var grid=new SortedSet<long>();for(var i=0;i<count;i++)grid.Add(startMs+(long)Math.Round((endMs-startMs)*(i/(double)(count-1))));
  foreach(var k in shot.Keys)if(k.TimeMs>=startMs&&k.TimeMs<=endMs)grid.Add(k.TimeMs);
  var times=grid.ToArray();var values=new double[All.Length][];for(var c=0;c<values.Length;c++)values[c]=new double[times.Length];
  if(shot.Keys.Count==0)return new(times,values,[]);
  CameraPose At(long t)=>shot.Keys.Count==1?Pose(shot.Keys[0]):CameraMath.SampleUnattached(shot,t);
  var poses=times.Select(At).ToArray();
  // Unwrapping starts from the first key so the drawn angle of a key does not depend on where the view begins.
  var origin=Pose(shot.Keys[0]);double yawTurns=0,rollTurns=0;var previous=origin;
  if(times[0]>shot.Keys[0].TimeMs)
  {
   // Walk the path from the first key to the view start in steps short enough that no step turns more than half a circle.
   var step=Math.Max(1,(times[0]-shot.Keys[0].TimeMs)/Math.Min(2048,Math.Max(1,(times[0]-shot.Keys[0].TimeMs)/16)));
   for(var t=shot.Keys[0].TimeMs+step;t<times[0];t+=step){var p=At(t);yawTurns+=Turn(previous.Yaw,p.Yaw);rollTurns+=Turn(previous.Roll,p.Roll);previous=p;}
  }
  for(var i=0;i<times.Length;i++)
  {
   var p=poses[i];yawTurns+=Turn(previous.Yaw,p.Yaw);rollTurns+=Turn(previous.Roll,p.Roll);previous=p;
   values[0][i]=p.X;values[1][i]=p.Y;values[2][i]=p.Z;values[3][i]=p.Yaw+yawTurns;values[4][i]=p.Pitch;values[5][i]=p.Roll+rollTurns;values[6][i]=p.Fov;
  }
  for(var i=0;i<times.Length;i++)
  {
   var a=Math.Max(0,i-1);var b=Math.Min(times.Length-1,i+1);var dt=(times[b]-times[a])/1000d;
   double dx=poses[b].X-poses[a].X,dy=poses[b].Y-poses[a].Y,dz=poses[b].Z-poses[a].Z;
   values[7][i]=dt<=0?0:Math.Sqrt(dx*dx+dy*dy+dz*dz)/100/dt;
  }
  var keyIndex=shot.Keys.Select(k=>k.TimeMs<startMs||k.TimeMs>endMs?-1:Array.BinarySearch(times,k.TimeMs)).ToArray();
  return new(times,values,keyIndex);
 }
 // Whole turns to add so the next wrapped angle continues from the previous one along the shorter way.
 static double Turn(double from,double to){var d=to-from;return d>180?-360:d<-180?360:0;}
 // A copy of the campath with one key moved in time and one of its channels set; the other keys, the interpolation and the
 // key's identity are kept. Times stay strictly increasing: a time another key holds is nudged by a millisecond, as key moves are.
 internal static CameraShot Draft(CameraShot shot,string keyId,long timeMs,CampathChannel channel,double value,long durationMs)
 {
  var copy=CameraMath.CopyShot(shot);var key=copy.Keys.FirstOrDefault(k=>k.Id==keyId);if(key is null)return copy;
  var pose=With(Pose(key),channel,value);key.X=pose.X;key.Y=pose.Y;key.Z=pose.Z;key.Yaw=pose.Yaw;key.Pitch=pose.Pitch;key.Roll=pose.Roll;key.Fov=pose.Fov;
  var target=Math.Clamp(timeMs,0,durationMs);var occupied=copy.Keys.Where(k=>k!=key).Select(k=>k.TimeMs).ToHashSet();var time=target;
  while(occupied.Contains(time)&&time<durationMs)time++;
  if(occupied.Contains(time)){time=target;while(occupied.Contains(time)&&time>0)time--;}
  if(!occupied.Contains(time))key.TimeMs=time;
  copy.Keys.Sort((a,b)=>a.TimeMs.CompareTo(b.TimeMs));if(copy.Keys.Count>0)copy.Keys[0].Cut=false;return copy;
 }
}
