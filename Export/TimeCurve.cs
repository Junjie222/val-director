using System.Text.Json.Serialization;
namespace ValorantMvm;

// A speed point on the replay clock for rendered output (Time curve). Speed is replay ms per real ms, 0.01x to 4x.
public sealed record TimeCurvePoint([property:JsonRequired] long TimeMs,[property:JsonRequired] double Speed);

// Time curve: speed ramps for rendered output. Before the first point and after the last the end speeds hold; between two points the
// speed eases on a log scale. Frame times integrate the inverse speed, so a 0.2x span gives five output frames per normal frame.
// Constant spans use the exact frame-rate expression of VideoFrameRate.FrameTimes, so a flat 1x curve reproduces it to the millisecond.
// Replay times are whole milliseconds: below fps/1000 x (0.06x at 60 fps) neighbouring frames repeat the same replay time.
static class TimeCurve
{
 internal const int MaxPoints=64;internal const long MaxFrames=2_000_000;
 internal static readonly string[] Recipes=["Snap","Slam","Drift"];
 internal static void Validate(IReadOnlyList<TimeCurvePoint>? points)
 {
  if(points is null)return;if(points.Count is <1 or >MaxPoints)throw new InvalidDataException("A time curve has 1 to 64 points.");
  for(var i=0;i<points.Count;i++)
  {
   if(points[i] is null||points[i].TimeMs<0||!ReplaySpeed.Valid(points[i].Speed))throw new InvalidDataException("Time curve point "+(i+1)+": "+ReplaySpeed.Range);
   if(i>0&&points[i].TimeMs<=points[i-1].TimeMs)throw new InvalidDataException("Time curve points must be in strictly increasing time order.");
  }
 }
 internal static bool Active(IReadOnlyList<TimeCurvePoint>? points)=>points is {Count:>0}&&points.Any(p=>p.Speed!=1);
 internal static double SpeedAt(IReadOnlyList<TimeCurvePoint> p,double t)
 {
  if(t<=p[0].TimeMs)return p[0].Speed;if(t>=p[^1].TimeMs)return p[^1].Speed;
  var i=0;while(p[i+1].TimeMs<t)i++;var a=p[i];var b=p[i+1];if(a.Speed==b.Speed)return a.Speed;
  var u=(t-a.TimeMs)/(b.TimeMs-a.TimeMs);u=u*u*(3-2*u);return Math.Exp(Math.Log(a.Speed)+(Math.Log(b.Speed)-Math.Log(a.Speed))*u);
 }
 // The constant-speed span that contains t: its speed and where it ends (exclusive), or null inside a ramp.
 internal static (double Speed,double End)? Constant(IReadOnlyList<TimeCurvePoint> p,double t)
 {
  if(t<p[0].TimeMs)return (p[0].Speed,p[0].TimeMs);if(t>=p[^1].TimeMs)return (p[^1].Speed,double.PositiveInfinity);
  var i=0;while(p[i+1].TimeMs<=t)i++;return p[i].Speed==p[i+1].Speed?(p[i].Speed,p[i+1].TimeMs):null;
 }
 // Work-area end is exclusive, as VideoFrameRate.FrameTimes.
 internal static long[] FrameTimes(IReadOnlyList<TimeCurvePoint> points,VideoFrameRate rate,long startMs,long endMs)
 {
  rate.Validate();Validate(points);if(startMs<0||endMs<=startMs)throw new InvalidDataException("The render work area must have an end after its start.");
  var frames=new List<long>();var dt=1000d*rate.Denominator/rate.Numerator;double t=startMs;
  const double Eps=1e-7;
  void Add(double x){if(frames.Count>=MaxFrames)throw new InvalidDataException("The time curve makes the work area too long to render.");frames.Add((long)Math.Floor(x+Eps));}
  while(t+Eps<endMs)
  {
   if(Constant(points,t) is { } span)
   {
    // Closed form inside a constant span (no accumulated rounding); integer anchors reproduce VideoFrameRate exactly.
    var anchor=t;var step=(decimal)span.Speed;
    for(long k=0;;k++){var x=anchor+(double)(k*1000m*rate.Denominator*step/rate.Numerator);if(x+Eps>=endMs||x+Eps>=span.End){t=x;break;}Add(x);}
   }
   else{Add(t);var s1=SpeedAt(points,t);var s2=SpeedAt(points,t+dt*s1/2);t+=dt*s2;}
  }
  return [..frames];
 }
 internal static double MovieSeconds(IReadOnlyList<TimeCurvePoint> points,VideoFrameRate rate,long startMs,long endMs)=>FrameTimes(points,rate,startMs,endMs).Length/rate.Value;
 // Ramp recipes around a moment (usually a kill), on the replay clock. A new ramp replaces the points inside its own span.
 internal static TimeCurvePoint[] Ramp(IReadOnlyList<TimeCurvePoint>? existing,long at,int recipe)
 {
  (long Offset,double Speed)[] shape=recipe switch
  {
   0=>[(-450,1),(-120,.2),(280,.2),(650,1)],              // Snap: a quick dip into slow motion and straight back
   1=>[(-200,1),(-30,.08),(260,.08),(700,1.6),(1100,1)],   // Slam: near freeze on the kill, then a fast burst out
   2=>[(-1400,1),(-300,.35),(500,.35),(1900,1)],           // Drift: a long, gentle glide through the moment
   _=>throw new ArgumentOutOfRangeException(nameof(recipe)),
  };
  var added=shape.Select(s=>new TimeCurvePoint(Math.Max(0,at+s.Offset),s.Speed)).DistinctBy(p=>p.TimeMs).ToArray();var from=added[0].TimeMs;var to=added[^1].TimeMs;
  var kept=(existing??[]).Where(p=>p.TimeMs<from||p.TimeMs>to);var result=kept.Concat(added).OrderBy(p=>p.TimeMs).ToArray();
  if(result.Length>MaxPoints)throw new InvalidDataException("A time curve has at most 64 points.");Validate(result);return result;
 }
 internal static string Describe(IReadOnlyList<TimeCurvePoint>? points)=>!Active(points)?"Off":$"{points!.Count} points · {ReplaySpeed.Display(points.Min(p=>p.Speed))} slowest";
}
