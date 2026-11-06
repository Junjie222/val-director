namespace ValorantMvm;

// A job-local rolling estimate. The first completed unit establishes a baseline: its
// elapsed time can include loading, shader compilation and audio/encoder setup.
// Observe only completed units; elapsed itself always remains the real job clock.
sealed class RenderEta
{
 const int Window=8;
 readonly Queue<(double Seconds,int Units)> intervals=new();
 int done,total;double completedAt;bool baseline;
 public double? SecondsPerUnit
 {
  get
  {
   var units=0;double seconds=0;
   foreach(var interval in intervals){units+=interval.Units;seconds+=interval.Seconds;}
   return units>0&&seconds>0?seconds/units:null;
  }
 }
 public void Reset(){intervals.Clear();done=total=0;completedAt=0;baseline=false;}
 public void Observe(int completed,int count,TimeSpan elapsed)
 {
  var seconds=Math.Max(0,elapsed.TotalSeconds);completed=count>0?Math.Clamp(completed,0,count):Math.Max(0,completed);
  // A count/clock rewind represents a different stream (e.g. samples -> saved frame).
  if(completed<done||seconds<completedAt)Reset();
  total=count;
  if(completed<=done)return;
  if(baseline&&seconds>completedAt)
  {
   intervals.Enqueue((seconds-completedAt,completed-done));
   while(intervals.Count>Window)intervals.Dequeue();
  }
  baseline=true;done=completed;completedAt=seconds;
 }
 public TimeSpan? Remaining(TimeSpan elapsed)
 {
  if(total<=0)return null;
  if(done>=total)return TimeSpan.Zero;
  if(SecondsPerUnit is not { } each)return null;
  var age=Math.Max(0,elapsed.TotalSeconds-completedAt);
  // No new completion means no evidence of progress. Keep the current unit in
  // the estimate, and grow it if overdue instead of counting down to "almost done".
  var seconds=each*(total-done-1)+Math.Max(each,age);
  return TimeSpan.FromSeconds(Math.Min(seconds,TimeSpan.MaxValue.TotalSeconds-1));
 }
}
