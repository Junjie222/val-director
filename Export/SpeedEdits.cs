namespace ValorantMvm;

// Edits behind the timeline's speed lane: moving, adding and deleting speed points and frozen moments. Every function returns new
// arrays that pass the project's own validation (null once nothing is left) and never touches its input, so undo can keep references.
static class SpeedEdits
{
 internal const long GapMs=1;
 // Speeds a drag stops at; a typed speed can be anything ReplaySpeed accepts.
 internal static readonly double[] Steps=[.01,.02,.03,.05,.08,.1,.12,.15,.2,.25,.3,.35,.4,.5,.6,.7,.8,.9,1,1.25,1.5,1.75,2,2.5,3,3.5,4];
 internal static double Snap(double speed){var best=Steps[0];foreach(var s in Steps)if(Math.Abs(Math.Log(s/speed))<Math.Abs(Math.Log(best/speed)))best=s;return best;}
 // The neighbours that share a flat stretch with a point: a drag up or down moves the whole stretch, so a held slow motion stays flat.
 internal static (int First,int Last) Flat(IReadOnlyList<TimeCurvePoint> p,int index)
 {
  var a=index;var b=index;while(a>0&&p[a-1].Speed==p[index].Speed)a--;while(b<p.Count-1&&p[b+1].Speed==p[index].Speed)b++;
  // The 1x points between two ramps belong to different ramps: only the point itself moves.
  return p[index].Speed==1?(index,index):(a,b);
 }
 // The points of the ramp around a point: from the 1x point before it to the 1x point after it.
 internal static (int First,int Last) Ramp(IReadOnlyList<TimeCurvePoint> p,int index)
 {
  if(p[index].Speed==1){if(index+1<p.Count&&p[index+1].Speed!=1)index++;else if(index>0&&p[index-1].Speed!=1)index--;else return(index,index);}
  var a=index;var b=index;while(a>0&&p[a].Speed!=1)a--;while(b<p.Count-1&&p[b].Speed!=1)b++;return(a,b);
 }
 internal static TimeCurvePoint[] SetSpeed(IReadOnlyList<TimeCurvePoint> p,int index,double speed)
 {
  if(!ReplaySpeed.Valid(speed))throw new InvalidDataException(ReplaySpeed.Range);var (a,b)=Flat(p,index);var next=p.ToArray();for(var i=a;i<=b;i++)next[i]=next[i] with{Speed=speed};TimeCurve.Validate(next);return next;
 }
 // Moves points first..last together. They stop at their neighbours and at the replay's ends, so the order never changes.
 internal static TimeCurvePoint[] Shift(IReadOnlyList<TimeCurvePoint> p,int first,int last,long deltaMs,long maxMs)
 {
  var low=(first>0?p[first-1].TimeMs+GapMs:0)-p[first].TimeMs;var high=(last<p.Count-1?p[last+1].TimeMs-GapMs:maxMs)-p[last].TimeMs;
  var d=Math.Clamp(deltaMs,Math.Min(low,0),Math.Max(high,0));var next=p.ToArray();for(var i=first;i<=last;i++)next[i]=next[i] with{TimeMs=next[i].TimeMs+d};TimeCurve.Validate(next);return next;
 }
 internal static TimeCurvePoint[] Add(IReadOnlyList<TimeCurvePoint>? p,long at,double speed)
 {
  var next=(p??[]).Where(x=>x.TimeMs!=at).Append(new TimeCurvePoint(at,speed)).OrderBy(x=>x.TimeMs).ToArray();if(next.Length>TimeCurve.MaxPoints)throw new InvalidDataException("A time curve has at most 64 points.");TimeCurve.Validate(next);return next;
 }
 // What is left once no speed differs from 1x is no curve at all.
 internal static TimeCurvePoint[]? Delete(IReadOnlyList<TimeCurvePoint> p,int first,int last){var next=p.Where((_,i)=>i<first||i>last).ToArray();return TimeCurve.Active(next)?next:null;}
 internal static FreezePoint[] MoveFreeze(IReadOnlyList<FreezePoint> f,int index,long toMs,long maxMs)
 {
  var low=index>0?f[index-1].TimeMs+GapMs:0;var high=index<f.Count-1?f[index+1].TimeMs-GapMs:maxMs;var next=f.ToArray();next[index]=next[index] with{TimeMs=Math.Clamp(toMs,low,Math.Max(low,high))};FrozenMoment.Validate(next);return next;
 }
 internal static FreezePoint[] SetFreeze(IReadOnlyList<FreezePoint> f,int index,double seconds,double orbitDeg){var next=f.ToArray();next[index]=next[index] with{Seconds=seconds,OrbitDeg=orbitDeg};FrozenMoment.Validate(next);return next;}
 internal static FreezePoint[]? DeleteFreeze(IReadOnlyList<FreezePoint> f,int index){var next=f.Where((_,i)=>i!=index).ToArray();return next.Length==0?null:next;}
}
