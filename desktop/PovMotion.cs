using System.IO;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Presentation reconstruction from recorded horizontal travel, not a recovered native gait graph.
// The shared 300 cm stride, speed blend ranges and 120 ms filter are explicit estimates. Source
// Run/Walk/CrouchWalk clips keep a common normalized cycle; their different durations do not reset it.
internal sealed class PovMotion
{
 internal readonly record struct Plan(double IdleSeconds,double Cycle,double IdleWeight,double WalkWeight,double RunWeight,double CrouchWeight,long SegmentStartMs,double SpeedCmPerSecond);
 const double FilterSeconds=.120,StrideCm=300;
 readonly Segment[][] segments;

 sealed class Segment
 {
  public readonly long Start,End;
  readonly double[] time,distance,area,secondArea;
  readonly Weights[] weights;
  readonly record struct Weights(double Walk,double Run,double Crouch,double WalkArea,double RunArea,double CrouchArea);
  readonly record struct Node(long Time,Point3D Root,bool Crouched);
  readonly double startPhase;
  public Segment(MatchData match,int player,long start,long end,IReadOnlyList<int> samples,int first,int last)
  {
   Start=start;End=end;
   Node Read(long at)
   {
    var s=match.Sample(player,at)??throw new InvalidDataException("POV motion segment crosses a recorded coverage cut.");
    return new(at,s.NativeRootCm,s.Crouched);
   }
   var nodes=new List<Node>{Read(start)};
   void Add(long at)
   {
    var current=Read(at);var previous=nodes[^1];
    if(previous.Crouched!=current.Crouched)
    {
     // Crouch toggles have finer timing than movement samples. Resolve the recorded boolean
     // edge through MatchData rather than delaying it to the next movement row.
     var lo=previous.Time+1;var hi=at;
     while(lo<hi){var mid=(lo+hi)>>1;if(Read(mid).Crouched==previous.Crouched)lo=mid+1;else hi=mid;}
     if(lo<at)nodes.Add(Read(lo));
    }
    nodes.Add(current);
   }
   for(var i=first;i<=last;i++)if(samples[i]>start&&samples[i]<end)Add(samples[i]);
   if(end>start)Add(end);
   var n=nodes.Count;time=new double[n];distance=new double[n];area=new double[n];secondArea=new double[n];weights=new Weights[n];
   for(var i=1;i<n;i++)
   {
    var current=nodes[i];var previous=nodes[i-1];time[i]=(current.Time-start)/1000d;
    var dt=time[i]-time[i-1];var dx=current.Root.X-previous.Root.X;var dy=current.Root.Y-previous.Root.Y;
    var length=Math.Sqrt(dx*dx+dy*dy);var speed=length/dt;
    distance[i]=distance[i-1]+length;
    area[i]=area[i-1]+distance[i-1]*dt+speed*dt*dt/2;
    secondArea[i]=secondArea[i-1]+area[i-1]*dt+distance[i-1]*dt*dt/2+speed*dt*dt*dt/6;
    var moving=Smooth(8,80,speed);var running=Smooth(190,360,speed);var c=previous.Crouched?moving:0;
    var walk=previous.Crouched?0:moving*(1-running);var run=previous.Crouched?0:moving*running;var w=weights[i-1];
    weights[i]=new(w.Walk+walk*dt,w.Run+run*dt,w.Crouch+c*dt,
     w.WalkArea+w.Walk*dt+walk*dt*dt/2,w.RunArea+w.Run*dt+run*dt*dt/2,w.CrouchArea+w.Crouch*dt+c*dt*dt/2);
   }
   startPhase=Filtered(0).Phase;
  }

  // Exact primitives of piecewise linear distance and bounded gait targets. Motion is zero outside
  // this segment. Filters consequently cannot borrow another life,
  // a teleport, a round, or the far side of a missing-data interval.
  (double Area,double SecondArea,double WalkArea,double RunArea,double CrouchArea) Primitives(double t)
  {
   if(t<0)return(0,0,0,0,0);
   var i=Array.BinarySearch(time,t);if(i<0)i=~i-1;i=Math.Min(i,time.Length-1);
   var dt=t-time[i];var speed=i+1<time.Length?(distance[i+1]-distance[i])/(time[i+1]-time[i]):0;
   var w=weights[i];var next=i+1<time.Length?weights[i+1]:w;var divisor=i+1<time.Length?time[i+1]-time[i]:1;
   return(area[i]+distance[i]*dt+speed*dt*dt/2,
    secondArea[i]+area[i]*dt+distance[i]*dt*dt/2+speed*dt*dt*dt/6,
    w.WalkArea+w.Walk*dt+(next.Walk-w.Walk)/divisor*dt*dt/2,
    w.RunArea+w.Run*dt+(next.Run-w.Run)/divisor*dt*dt/2,
    w.CrouchArea+w.Crouch*dt+(next.Crouch-w.Crouch)/divisor*dt*dt/2);
  }
  (double Speed,double Phase,double Walk,double Run,double Crouch) Filtered(double t)
  {
   var a=Primitives(t-FilterSeconds);var b=Primitives(t);var c=Primitives(t+FilterSeconds);var w2=FilterSeconds*FilterSeconds;
   return(Math.Max(0,(c.Area-2*b.Area+a.Area)/w2),
    (c.SecondArea-2*b.SecondArea+a.SecondArea)/w2,
    Math.Clamp((c.WalkArea-2*b.WalkArea+a.WalkArea)/w2,0,1),
    Math.Clamp((c.RunArea-2*b.RunArea+a.RunArea)/w2,0,1),
    Math.Clamp((c.CrouchArea-2*b.CrouchArea+a.CrouchArea)/w2,0,1));
  }
  public Plan Sample(long timeMs)
  {
   var t=(timeMs-Start)/1000d;var f=Filtered(t);
   // Filter the bounded targets themselves: a very large recorded speed cannot collapse an
   // idle/move transition into a few milliseconds after a nonlinear speed-to-weight mapping.
   var sum=f.Walk+f.Run+f.Crouch;var normalize=Math.Max(1,sum);
   return new(t,Math.Max(0,f.Phase-startPhase)/StrideCm,Math.Max(0,1-sum),
    f.Walk/normalize,f.Run/normalize,f.Crouch/normalize,Start,f.Speed);
  }
 }

 public PovMotion(MatchData match)
 {
  ArgumentNullException.ThrowIfNull(match);segments=new Segment[match.Players.Count][];
  for(var player=0;player<segments.Length;player++)
  {
   var times=match.SampleTimes(player);var coverage=new List<(long Start,long End)>();var start=(long)times[0];
   foreach(var cut in match.Cuts(player)){coverage.Add((start,cut.Prev));start=cut.Next;}
   coverage.Add((start,times[^1]));var list=new List<Segment>();var first=0;
   foreach(var range in coverage)
   foreach(var alive in match.AliveIntervals(player))
   {
    var a=Math.Max(range.Start,alive.Start);var b=Math.Min(range.End,alive.End);
    if(a>b||match.Sample(player,a) is not {Alive:true}||match.Sample(player,b) is not {Alive:true})continue;
    while(first<times.Count&&times[first]<a)first++;
    var last=first;while(last+1<times.Count&&times[last+1]<=b)last++;
    list.Add(new Segment(match,player,a,b,times,first,last));
   }
   segments[player]=list.ToArray();
  }
 }
 static double Smooth(double a,double b,double value){var x=Math.Clamp((value-a)/(b-a),0,1);return x*x*(3-2*x);}
 public Plan Sample(int player,long timeMs)
 {
  if(player<0||player>=segments.Length)throw new ArgumentOutOfRangeException(nameof(player));
  var list=segments[player];var lo=0;var hi=list.Length;
  while(lo<hi){var mid=(lo+hi)>>1;if(list[mid].Start<=timeMs)lo=mid+1;else hi=mid;}
  return lo>0&&timeMs<=list[lo-1].End?list[lo-1].Sample(timeMs):new(0,0,1,0,0,0,timeMs,0);
 }
}
