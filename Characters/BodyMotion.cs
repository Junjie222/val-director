namespace ValorantMvm;

// Presentation motion derived only from the recorded source path. This timeline is immutable:
// seeking, pausing and visiting frames in a different order produce the same pose inputs.
internal sealed class BodyMotion
{
 internal readonly record struct State(double SpeedCmPerSecond,double DirectionDegrees,double GaitCycles,double CrouchWeight,long SegmentStartMs,double CapsuleWeight=0,int RawMovementMode=0,string AirKind="",long AirStartMs=0,long LandStartMs=0,double VerticalCmPerSecond=0);
 const long VelocityWindowMs=120,CrouchWindowMs=120,CapsuleWindowMs=275;
 readonly Segment[][] players;
 readonly MatchData match;readonly RecordedMovementState? movement;

 readonly record struct Node(long TimeMs,double X,double Y,bool Crouched,double CrouchArea,double Distance,double Cycles);
 sealed class Segment(Node[] nodes)
 {
  internal readonly Node[] Nodes=nodes;
  internal long StartMs=>Nodes[0].TimeMs;
  internal long EndMs=>Nodes[^1].TimeMs;
 }

 internal BodyMotion(MatchData match)
 {
  ArgumentNullException.ThrowIfNull(match);this.match=match;movement=RecordedMovementState.Available?RecordedMovementState.LoadBundled():null;
  players=new Segment[match.Players.Count][];
  for(var player=0;player<players.Length;player++)
  {
   var times=match.SampleTimes(player);var segments=new List<Segment>();
   // Cuts include adjacent milliseconds as well as larger gaps. Intersect their raw
   // coverage with exact life and round intervals, so dead rows never feed a revival.
   foreach(var (rawStart,rawEnd) in ContinuousRanges(match,player,times))
   foreach(var (lifeStart,lifeEnd) in match.AliveIntervals(player))
   {
    var aliveStart=Math.Max(rawStart,lifeStart);var aliveEnd=Math.Min(rawEnd,lifeEnd);
    if(aliveStart>aliveEnd)continue;
    foreach(var round in match.Rounds)
    {
     var start=Math.Max(aliveStart,round.StartMs);var end=Math.Min(aliveEnd,round.EndMs);
     if(start>end)continue;
     if(BuildSegment(match,player,times,start,end) is { } segment)segments.Add(segment);
    }
   }
   players[player]=segments.OrderBy(s=>s.StartMs).ToArray();
  }
 }

 static IEnumerable<(long Start,long End)> ContinuousRanges(MatchData match,int player,IReadOnlyList<int> times)
 {
  if(times.Count==0)yield break;
  long start=times[0];
  foreach(var cut in match.Cuts(player))
  {
   yield return(start,cut.Prev);start=cut.Next;
  }
  yield return(start,times[^1]);
 }

 static int Lower(IReadOnlyList<int> values,long time)
 {
  var lo=0;var hi=values.Count;
  while(lo<hi){var mid=lo+(hi-lo)/2;if(values[mid]<time)lo=mid+1;else hi=mid;}
  return lo;
 }

 static Segment? BuildSegment(MatchData match,int player,IReadOnlyList<int> times,long start,long end)
 {
  // Resolve deliberately rejects isolated round-start rows. They are not a path.
  if(match.Sample(player,start) is not {Alive:true} first||match.Sample(player,end) is not {Alive:true} last)return null;
  var samples=new List<(long Time,PlayerSample Sample)>{(start,first)};
  for(var i=Lower(times,start+1);i<times.Count&&times[i]<end;i++)
   if(match.Sample(player,times[i]) is {Alive:true} observed)samples.Add((times[i],observed));
  if(end>start)samples.Add((end,last));

  // A crouch toggle can fall between transform samples. Locate a changed held flag
  // within that continuous interval, keeping the 120 ms blend causal at arbitrary seeks.
  var expanded=new List<(long Time,PlayerSample Sample)>(samples.Count);
  for(var i=0;i<samples.Count;i++)
  {
   var current=samples[i];
   if(i>0&&samples[i-1].Sample.Crouched!=current.Sample.Crouched)
   {
    var previous=samples[i-1];var lo=previous.Time+1;var hi=current.Time;
    while(lo<hi)
    {
     var mid=lo+(hi-lo)/2;
     if(match.Sample(player,mid) is { } probe&&probe.Crouched==previous.Sample.Crouched)lo=mid+1;else hi=mid;
    }
    if(lo<current.Time&&match.Sample(player,lo) is {Alive:true} toggle)expanded.Add((lo,toggle));
   }
   expanded.Add(current);
  }

  var nodes=new Node[expanded.Count];
  for(var i=0;i<nodes.Length;i++)
  {
   var (time,sample)=expanded[i];var root=sample.NativeRootCm;
   var area=0d;var distance=0d;
   if(i>0)
   {
    var before=nodes[i-1];area=before.CrouchArea+(before.Crouched?time-before.TimeMs:0);
    distance=before.Distance+PlanarDistance(root.X-before.X,root.Y-before.Y);
   }
   nodes[i]=new(time,root.X,root.Y,sample.Crouched,area,distance,0);
  }
  var result=new Segment(nodes);
  for(var i=1;i<nodes.Length;i++)
  {
   var previous=nodes[i-1];var current=nodes[i];var distance=current.Distance-previous.Distance;
   var speed=distance*1000/(current.TimeMs-previous.TimeMs);
   var crouch=CrouchAt(result,previous.TimeMs+(current.TimeMs-previous.TimeMs)/2);
   nodes[i]=current with{Cycles=previous.Cycles+distance/Stride(speed,crouch)};
  }
  return result;
 }

 internal State At(int player,long timeMs,PlayerSample sample)
 {
  if(player<0||player>=players.Length)throw new ArgumentOutOfRangeException(nameof(player));
  var segments=players[player];var lo=0;var hi=segments.Length;
  while(lo<hi){var mid=lo+(hi-lo)/2;if(segments[mid].StartMs<=timeMs)lo=mid+1;else hi=mid;}
  if(!sample.Alive||lo==0||timeMs>segments[lo-1].EndMs)return new(0,0,0,sample.Crouched?1:0,timeMs,sample.Crouched?1:0);

  var segment=segments[lo-1];var nodes=segment.Nodes;var index=Floor(nodes,timeMs);var node=nodes[index];
  var cycles=node.Cycles;
  if(index+1<nodes.Length)
  {
   var next=nodes[index+1];var edgeDistance=next.Distance-node.Distance;
   // Use distance along this source edge, never elapsed wall time. A stationary
   // source edge freezes phase even while its trailing speed blend settles to zero.
   if(edgeDistance>0)
   {
    var distance=PlanarDistance(sample.NativeRootCm.X-node.X,sample.NativeRootCm.Y-node.Y);
    cycles+=(next.Cycles-node.Cycles)*Math.Clamp(distance/edgeDistance,0,1);
   }
  }

  var from=Math.Max(segment.StartMs,timeMs-VelocityWindowMs);var elapsed=timeMs-from;
  var speed=0d;var direction=0d;
  if(elapsed>0)
  {
   var before=PositionAt(segment,from);var dx=sample.NativeRootCm.X-before.X;var dy=sample.NativeRootCm.Y-before.Y;
   // A bounded trailing velocity also smooths transform quantization without
   // retaining state from the last rendered frame or crossing a source boundary.
   speed=PlanarDistance(dx,dy)*1000/elapsed;direction=Direction(dx,dy,sample.ViewYawDeg);
  }
  // The observed capsule-center Z moves 20 cm over about 275 ms after CrouchHeld;
  // keep its height compensation separate from the quicker authored-pose transition.
  var air=AirAt(player,timeMs,sample,segment.StartMs);
  return new(speed,direction,cycles,CrouchAt(segment,timeMs),segment.StartMs,CrouchAt(segment,timeMs,CapsuleWindowMs),air.Raw,air.Kind,air.AirStart,air.LandStart,air.Vertical);
 }

 (int Raw,string Kind,long AirStart,long LandStart,double Vertical) AirAt(int player,long time,PlayerSample sample,long segmentStart)
 {
  if(movement?.At(player,time) is not { } observed)return(0,"",0,0,0);var from=Math.Max(segmentStart,time-80);var previous=match.Sample(player,from);var vertical=previous is {Alive:true} p&&time>from?(sample.NativeRootCm.Z-p.NativeRootCm.Z)*1000/(time-from):0;
  if(observed.RawMode==3&&observed.StartMs>=segmentStart&&match.Sample(player,observed.StartMs) is {Alive:true} anchor&&(Math.Abs(vertical)>5||Math.Abs(sample.NativeRootCm.Z-anchor.NativeRootCm.Z)>3))return(3,vertical>5?"Jump":"Falling",observed.StartMs,0,vertical);
  if(observed.RawMode==1&&observed.StartMs>segmentStart&&movement.At(player,observed.StartMs-1) is {RawMode:3} falling&&falling.StartMs>=segmentStart&&match.Sample(player,observed.StartMs-1) is {Alive:true}&&time-observed.StartMs<667)return(1,"Landing",falling.StartMs,observed.StartMs,vertical);
  return(observed.RawMode,"",0,0,vertical);
 }

 static int Floor(Node[] nodes,long time)
 {
  var lo=0;var hi=nodes.Length;
  while(lo<hi){var mid=lo+(hi-lo)/2;if(nodes[mid].TimeMs<=time)lo=mid+1;else hi=mid;}
  return Math.Max(0,lo-1);
 }

 static Point PositionAt(Segment segment,long time)
 {
  var nodes=segment.Nodes;var index=Floor(nodes,time);var node=nodes[index];
  if(index+1==nodes.Length)return new(node.X,node.Y);
  var next=nodes[index+1];var alpha=(double)(time-node.TimeMs)/(next.TimeMs-node.TimeMs);
  return new(node.X+(next.X-node.X)*alpha,node.Y+(next.Y-node.Y)*alpha);
 }

 readonly record struct Point(double X,double Y);

 static double CrouchAreaAt(Segment segment,long time)
 {
  var node=segment.Nodes[Floor(segment.Nodes,time)];
  return node.CrouchArea+(node.Crouched?time-node.TimeMs:0);
 }

 static double CrouchAt(Segment segment,long time,long window=CrouchWindowMs)
 {
  var from=Math.Max(segment.StartMs,time-window);var padding=Math.Max(0,window-(time-segment.StartMs));
  var area=CrouchAreaAt(segment,time)-CrouchAreaAt(segment,from)+(segment.Nodes[0].Crouched?padding:0);
  return Math.Clamp(area/window,0,1);
 }

 static double PlanarDistance(double dx,double dy)=>Math.Sqrt(dx*dx+dy*dy);

 // Source yaw remains UE yaw while NativeRootCm has reflected Y. GPU body rotation
 // is -yaw; native +X is forward and native -Y is right at source yaw zero.
 internal static double Direction(double dx,double dy,double sourceYawDegrees)
 {
  if(!double.IsFinite(dx)||!double.IsFinite(dy)||!double.IsFinite(sourceYawDegrees)||dx*dx+dy*dy<1e-12)return 0;
  var yaw=sourceYawDegrees*Math.PI/180;var c=Math.Cos(yaw);var s=Math.Sin(yaw);
  var forward=dx*c-dy*s;var right=-dx*s-dy*c;
  return Math.Atan2(right,forward)*180/Math.PI;
 }

 // Inferred full gait-cycle distances in cm; smooth speed blending avoids a phase
 // rate step between walk and run, and full crouch converges to its shorter stride.
 internal static double Stride(double speedCmPerSecond,double crouchWeight)
 {
  var speed=double.IsFinite(speedCmPerSecond)?Math.Max(0,speedCmPerSecond):0;
  var crouch=double.IsFinite(crouchWeight)?Math.Clamp(crouchWeight,0,1):0;
  var run=Smooth(250,500,speed);
  return (225+45*run)*(1-crouch)+202*crouch;
 }

 internal static double Smooth(double lo,double hi,double value)
 {
  if(hi<=lo)return value<lo?0:1;
  var t=Math.Clamp((value-lo)/(hi-lo),0,1);return t*t*(3-2*t);
 }

 // Each recorded shot owns a bounded native additive phase. A later shot starts at zero
 // weight instead of replacing the previous phase at its first frame. Blend timing is inferred.
 internal static double FireImpulseWeight(long ageMs,double clipSeconds)
 {
  var length=clipSeconds*1000;if(ageMs<=0||!double.IsFinite(length)||length<=0||ageMs>=length)return 0;
  var attack=Smooth(0,Math.Min(18,length*.2),ageMs);var release=1-Smooth(Math.Max(0,length-90),length,ageMs);return attack*release;
 }
}
