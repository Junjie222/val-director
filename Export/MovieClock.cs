namespace ValorantMvm;

// Playback's replay clock while speed ramps or frozen moments are on: real elapsed time goes in, the replay time to show comes out.
// It follows the rules of the render's frame plan (TimeCurve.FrameTimes and FrozenMoment.Build): a constant span is stepped exactly, a
// ramp by its midpoint, and the clock stands at a frozen moment for its whole hold before the replay goes on. One instance is one run
// from a starting time; a seek, a loop or an edit starts a new one.
sealed class MovieClock
{
 internal readonly record struct Stop(double ReplayMs,double Speed,FreezePoint? Freeze,double Hold){internal long TimeMs=>(long)Math.Floor(ReplayMs+1e-7);}
 const double RampStepMs=4;
 readonly IReadOnlyList<TimeCurvePoint>? curve;readonly IReadOnlyList<FreezePoint> freezes;double replay,held;int next;
 internal MovieClock(IReadOnlyList<TimeCurvePoint>? curve,IReadOnlyList<FreezePoint>? freezes,double startMs)
 {
  TimeCurve.Validate(curve);if(freezes is {Count:>0})FrozenMoment.Validate(freezes);this.curve=TimeCurve.Active(curve)?curve:null;this.freezes=freezes??[];replay=startMs;
  while(next<this.freezes.Count&&this.freezes[next].TimeMs<startMs)next++;
 }
 internal static bool Wanted(IReadOnlyList<TimeCurvePoint>? curve,IReadOnlyList<FreezePoint>? freezes)=>TimeCurve.Active(curve)||freezes is {Count:>0};
 // Hold is the 0..1 progress through Freeze, whose orbit the camera follows.
 internal Stop Current=>next<freezes.Count&&replay>=freezes[next].TimeMs&&held>0?new(replay,1,freezes[next],Math.Clamp(held/(freezes[next].Seconds*1000),0,1)):new(replay,curve is null?1:TimeCurve.SpeedAt(curve,replay),null,0);
 internal Stop Advance(double movieMs)
 {
  var left=Math.Max(0,movieMs);
  while(left>1e-9)
  {
   if(next<freezes.Count&&replay>=freezes[next].TimeMs)
   {
    var need=freezes[next].Seconds*1000-held;if(left<need){held+=left;break;}
    left-=need;held=0;next++;continue;
   }
   var limit=next<freezes.Count?(double)freezes[next].TimeMs:double.PositiveInfinity;
   var (speed,end)=curve is null?(1d,double.PositiveInfinity):TimeCurve.Constant(curve,replay)??(0d,0d);
   if(speed>0)
   {
    var to=Math.Min(end,limit);if(replay+left*speed<to){replay+=left*speed;break;}
    left-=(to-replay)/speed;replay=to;continue;
   }
   var step=Math.Min(left,RampStepMs);var middle=TimeCurve.SpeedAt(curve!,replay+step*TimeCurve.SpeedAt(curve!,replay)/2);
   if(replay+step*middle>=limit){left-=(limit-replay)/middle;replay=limit;continue;}
   replay+=step*middle;left-=step;
  }
  return Current;
 }
}
