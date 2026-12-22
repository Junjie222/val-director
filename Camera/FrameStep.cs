namespace ValorantMvm;
// Frame stepping with the camera held: the playhead moves one render frame or one recorded track row; the camera is the caller's business.
// Render frame n sits at anchor + floor(n·1000·den·speed/num) ms, the exact expression VideoFrameRate.FrameTimes uses from the work-area
// start, continued below n = 0 so stepping before the work area keeps the same cadence. Below 1 ms per frame (high rates in slow motion)
// several frames share a millisecond: a step goes to the next distinct time and reports the first frame there. Inside the work area
// a speed ramp has its own frame plan (StudioWindow.StepPlan); callers pass 1x outside it.
static class FrameStep
{
 internal readonly record struct Stop(long TimeMs,long Index);
 // Index: the frame number from the anchor (negative before it). Null when the step would leave [0, durationMs].
 internal static Stop? RenderFrame(long timeMs,int direction,VideoFrameRate rate,double speed,long anchorMs,long durationMs)
 {
  rate.Validate();if(!ReplaySpeed.Valid(speed))throw new InvalidDataException(ReplaySpeed.Range);
  var step=(decimal)speed;long At(long n)=>anchorMs+(long)decimal.Floor(n*1000m*rate.Denominator*step/rate.Numerator);
  // smallest n whose frame is at or after target: an estimate from the frame length, then corrected against At itself
  long First(long target){var n=(long)decimal.Ceiling((target-anchorMs)*(decimal)rate.Numerator/(1000m*rate.Denominator*step));while(At(n-1)>=target)n--;while(At(n)<target)n++;return n;}
  Stop Make(long n){var t=At(n);return new(t,First(t));}
  var stop=direction>0?Make(First(timeMs+1)):Make(First(timeMs)-1);
  return stop.TimeMs<0||stop.TimeMs>durationMs?null:stop;
 }
 // samples: one player's recorded track times, strictly increasing. Index: the row (0-based).
 internal static Stop? RecordedSample(IReadOnlyList<int> samples,long timeMs,int direction,long durationMs)
 {
  var lo=0;var hi=samples.Count;while(lo<hi){var mid=(lo+hi)>>1;if(direction>0?samples[mid]<=timeMs:samples[mid]<timeMs)lo=mid+1;else hi=mid;}
  var i=direction>0?lo:lo-1;return i<0||i>=samples.Count||samples[i]<0||samples[i]>durationMs?null:new Stop(samples[i],i);
 }
}
