using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Smooth View settings (Player camera and its renders). Tightness 0..1 maps to the kernel width (SigmaMs); Stabilization 0..1 blends the
// recorded and smoothed angles; StrafeTiltDeg -10..10 is an authored roll from recorded lateral speed (0 = off); TrueAimCrosshair moves
// the crosshair to the recorded aim instead of the centre of the smoothed view.
internal sealed record SmoothViewSettings(bool Enabled,double Tightness,double Stabilization,double StrafeTiltDeg,bool TrueAimCrosshair)
{
 internal static readonly SmoothViewSettings Default=new(false,.4,1,0,true);
 internal bool Active=>Enabled&&(Stabilization>0||StrafeTiltDeg!=0);
 internal double SigmaMs=>SmoothView.SigmaMs(Tightness);
 internal static void Validate(double tightness,double stabilization,double tilt)
 {if(!double.IsFinite(tightness)||!double.IsFinite(stabilization)||!double.IsFinite(tilt)||tightness is <0 or >1||stabilization is <0 or >1||Math.Abs(tilt)>SmoothView.MaxTiltDeg)throw new InvalidDataException("Smooth View settings are out of range (tightness and stabilization 0-1, strafe tilt -10 to 10 degrees).");}
}

// Smooth View: presentation smoothing of a player's recorded view angles, labelled "smoothed" and never written back as recorded data.
// Stateless and seekable: the view at a time depends only on (player, time, settings), so scrubbing, playback, stills and exports show the
// same camera. A zero-phase Gaussian kernel (the symmetric, lag-free class that forward-backward filtering belongs to) is evaluated directly
// at the playhead over the recorded samples of one continuous view span. Spans end at every recorded death, round start, coverage cut
// (MatchData: gap > 250 ms, server tick not advancing, teleport > 10 m), POV gap, teleport and view snap; the signal is oddly reflected at
// span ends, so the view equals the recorded view exactly at every reset and linear motion passes through unchanged. Recorded ADS / scope
// (zoom level >= 0, its exact +-60 ms mean, so the hand-over is continuous) fades smoothing and tilt out. Soft (tanh) limits keep the
// shown view within about 31 degrees (yaw) and 21 degrees (pitch) of the recorded aim, so the true aim stays in frame. Position is never smoothed. The true aim is the unsmoothed presented camera's screen centre (AimCamera) projected into the shown camera with the renderer's projection.
internal sealed class SmoothView
{
 internal const double LooseSigmaMs=400,TightSigmaMs=8,RunSpeedCmS=675,MaxTiltDeg=10,TeleportCm=500,TeleportSpeedCmS=5000,SnapDeg=90,BypassHalfWindowMs=60;
 internal const string Label="Smooth View";
 internal const string Note="Smooth View is a presentation filter: the shown view angles are smoothed from the recorded ones (zero-phase kernel, resets at deaths, round starts, cuts and teleports, off while the recording shows ADS or a scope, soft-limited so the recorded aim stays in frame). The true-aim crosshair marks the recorded aim.";
 const int Taps=64;
 static readonly double[] weights=Enumerable.Range(-Taps,2*Taps+1).Select(k=>Math.Exp(-.5*(3d*k/Taps)*(3d*k/Taps))).ToArray();
 internal static double SigmaMs(double tightness)=>LooseSigmaMs*Math.Pow(TightSigmaMs/LooseSigmaMs,Math.Clamp(double.IsFinite(tightness)?tightness:0,0,1));
 // One continuous recorded view: nodes are the recorded samples (plus the span ends), yaw unwrapped, native camera coordinates.
 internal sealed class Span
 {
  public required long Start,End;public required long[] T;public required double[] X,Y,Z,Yaw,Pitch;public required string StartReason,EndReason;
  internal double At(double[] v,double x)
  {
   if(x<=T[0])return v[0];if(x>=T[^1])return v[^1];var lo=0;var hi=T.Length-1;
   while(hi-lo>1){var mid=(lo+hi)>>1;if(T[mid]<=x)lo=mid;else hi=mid;}
   return v[lo]+(v[hi]-v[lo])*((x-T[lo])/(T[hi]-T[lo]));
  }
  // Odd reflection about each end: continuous, slope-preserving, and the kernel average at an end is exactly the end value.
  internal double Ext(double[] v,double x)
  {
   if(x<Start)return 2*v[0]-At(v,Math.Min(2d*Start-x,End));
   if(x>End)return 2*v[^1]-At(v,Math.Max(2d*End-x,Start));
   return At(v,x);
  }
 }
 readonly MatchData match;readonly ReplayClip clip;readonly Span[]?[] spans;readonly object gate=new();
 internal SmoothView(MatchData match,ReplayClip clip){this.match=match;this.clip=clip;spans=new Span[match.Players.Count][];}
 internal IReadOnlyList<Span> Spans(int player){if(player<0||player>=spans.Length)throw new ArgumentOutOfRangeException(nameof(player));lock(gate)return spans[player]??=Build(player);}
 internal Span? Find(int player,long t){var list=Spans(player);var lo=0;var hi=list.Count;while(lo<hi){var mid=(lo+hi)>>1;if(list[mid].Start<=t)lo=mid+1;else hi=mid;}return lo>0&&t<=list[lo-1].End?list[lo-1]:null;}
 // Exactly the camera ReplayClip.SeekPov shows wherever a span exists (FOV aside): the recorder's validated windows read the clip.
 CameraPose? Raw(int player,long t,bool fromClip)=>fromClip?clip.MotionPose(t).Pose:match.PovCamera(player,t,103);
 IEnumerable<(long Start,long End)> Coverage(int player)
 {var times=match.SampleTimes(player);long start=times[0];foreach(var (prev,next) in match.Cuts(player)){yield return(start,prev);start=next;}yield return(start,times[^1]);}
 bool Boundary(int player,long after,long upTo)=>match.Rounds.Any(r=>r.StartMs>after&&r.StartMs<=upTo)||match.Deaths.Any(k=>k.Victim==player&&k.TimeMs>after&&k.TimeMs<=upTo);
 static bool Continuous(CameraPose? a,CameraPose? b)=>a is not null&&b is not null&&Math.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y)+(a.Z-b.Z)*(a.Z-b.Z))<=30&&Math.Abs(CameraMath.Wrap(a.Yaw-b.Yaw))<=3&&Math.Abs(a.Pitch-b.Pitch)<=3;
 Span[] Build(int player)
 {
  var rec=player==match.RecordingPlayer;var pieces=new List<(long A,long B,bool Clip)>();var coverage=Coverage(player).ToArray();
  foreach(var band in match.PovBands(player))
  {
   if(band.Kind==PovKind.None)continue;
   if(band.Kind==PovKind.CameraAndWeapon&&rec&&clip.SegmentAt(band.StartMs) is not null&&clip.SegmentAt(band.EndMs) is not null){pieces.Add((band.StartMs,band.EndMs,true));continue;}
   foreach(var (s,e) in match.AliveIntervals(player))foreach(var (cs,ce) in coverage){var a=Math.Max(band.StartMs,Math.Max(s,cs));var b=Math.Min(band.EndMs,Math.Min(e,ce));if(b>a)pieces.Add((a,b,false));}
  }
  pieces.Sort((x,y)=>x.A.CompareTo(y.A));
  // Adjacent POV bands (e.g. the recorder's camera-only band and a validated weapon window) join only when the recorded view is continuous.
  var groups=new List<List<(long A,long B,bool Clip)>>();
  foreach(var p in pieces)
  {
   if(groups.Count>0){var last=groups[^1][^1];if(p.A-last.B is >0 and <=1&&!Boundary(player,last.B,p.A)&&Continuous(Raw(player,last.B,last.Clip),Raw(player,p.A,p.Clip))){groups[^1].Add(p);continue;}}
   groups.Add([p]);
  }
  var times=match.SampleTimes(player);var result=new List<Span>();
  foreach(var group in groups)
  {
   var t=new List<long>();var poses=new List<CameraPose>();
   void Add(long x,bool fromClip){if(t.Count>0&&x<=t[^1])return;var pose=Raw(player,x,fromClip)??throw new InvalidDataException($"Smooth View: player {player} has no recorded camera at {x} ms inside a POV span.");t.Add(x);poses.Add(pose);}
   foreach(var (a,b,fromClip) in group)
   {
    Add(a,fromClip);
    if(fromClip){foreach(var x in clip.MotionTimes(a+1,b-1))Add(x,true);}
    else{var lo=0;var hi=times.Count;while(lo<hi){var mid=(lo+hi)>>1;if(times[mid]<=a)lo=mid+1;else hi=mid;}for(var i=lo;i<times.Count&&times[i]<b;i++)Add(times[i],false);}
    Add(b,fromClip);
   }
   var first=0;var startReason=StartReason(player,group[0].A);
   for(var i=1;i<=t.Count;i++)
   {
    string? cut=null;
    if(i<t.Count)
    {
     var p=poses[i-1];var q=poses[i];var dt=(t[i]-t[i-1])/1000d;var move=Math.Sqrt((q.X-p.X)*(q.X-p.X)+(q.Y-p.Y)*(q.Y-p.Y)+(q.Z-p.Z)*(q.Z-p.Z));
     if(Boundary(player,t[i-1],t[i]))cut=match.Rounds.Any(r=>r.StartMs>t[i-1]&&r.StartMs<=t[i])?"round start":"death";
     else if(move>TeleportCm+TeleportSpeedCmS*dt)cut="teleport";
     else if(Math.Abs(CameraMath.Wrap(q.Yaw-p.Yaw))>SnapDeg||Math.Abs(q.Pitch-p.Pitch)>SnapDeg)cut="view snap";
    }
    if(i<t.Count&&cut is null)continue;
    if(i-1>first)result.Add(Make(t,poses,first,i-1,startReason,cut??EndReason(player,t[i-1])));
    first=i;startReason=cut??"";
   }
  }
  return result.ToArray();
 }
 string StartReason(int player,long a)=>match.Rounds.Any(r=>a>=r.StartMs&&a-r.StartMs<=3000)?"round start":match.AliveIntervals(player).Any(x=>x.Start==a)?"alive":match.Cuts(player).Any(c=>c.Next==a)?"coverage cut":"POV start";
 string EndReason(int player,long b)=>match.Deaths.Any(k=>k.Victim==player&&k.TimeMs>b&&k.TimeMs-b<=1)?"death":match.Rounds.Any(r=>r.EndMs==b)?"round end":match.Cuts(player).Any(c=>c.Prev==b)?"coverage cut":"POV end";
 static Span Make(List<long> t,List<CameraPose> poses,int a,int b,string startReason,string endReason)
 {
  var n=b-a+1;var s=new Span{Start=t[a],End=t[b],T=new long[n],X=new double[n],Y=new double[n],Z=new double[n],Yaw=new double[n],Pitch=new double[n],StartReason=startReason,EndReason=endReason};
  for(var i=0;i<n;i++){var p=poses[a+i];s.T[i]=t[a+i];s.X[i]=p.X;s.Y[i]=p.Y;s.Z[i]=p.Z;s.Pitch[i]=p.Pitch;s.Yaw[i]=i==0?p.Yaw:s.Yaw[i-1]+CameraMath.Wrap(p.Yaw-poses[a+i-1].Yaw);}
  return s;
 }
 // Kernel average of the reflected signal; the width shrinks for spans shorter than three sigma so a short life is never over-smoothed.
 internal static (double Yaw,double Pitch) Smoothed(Span s,double t,double sigmaMs)
 {
  var sigma=Math.Min(sigmaMs,(s.End-s.Start)/3d);if(sigma<1)return(s.At(s.Yaw,t),s.At(s.Pitch,t));
  var h=3*sigma/Taps;double sw=0,sy=0,sp=0;
  for(var k=-Taps;k<=Taps;k++){var w=weights[k+Taps];var x=t+k*h;sw+=w;sy+=w*s.Ext(s.Yaw,x);sp+=w*s.Ext(s.Pitch,x);}
  return(sy/sw,sp/sw);
 }
 // Derivative-of-Gaussian velocity (cm/s) of the recorded position, normalized so linear motion is exact; at least 60 ms wide.
 internal static (double X,double Y) Velocity(Span s,double t,double sigmaMs)
 {
  var sigma=Math.Min(Math.Max(sigmaMs,60),(s.End-s.Start)/3d);if(sigma<1)return(0,0);
  var h=3*sigma/Taps;double su=0,vx=0,vy=0;
  for(var k=-Taps;k<=Taps;k++){var u=k*h;var w=weights[k+Taps]*u;var x=t+u;su+=w*u;vx+=w*s.Ext(s.X,x);vy+=w*s.Ext(s.Y,x);}
  return(vx/su*1000,vy/su*1000);
 }
 // Recorded ADS / scope fraction: 1 = fully aimed, smoothing off.
 internal static double Bypass(ReplayFrame f,long durationMs)
 {
  // Exact mean over [t-60, t+60] ms of the recorded ADS fraction sampled on the absolute 5 ms grid and joined linearly, so the hand-over
  // changes continuously with t (at most 1/120 of the bypass per ms) and a fully aimed window gives exactly 1.
  if(GeneralPovWeapon.AdsSelector is not { } ads)return 0;const long step=5;var a=f.TimeMs-(long)BypassHalfWindowMs;var b=f.TimeMs+(long)BypassHalfWindowMs;
  var g0=(long)Math.Floor(a/(double)step)*step;var n=(int)((b-g0+step-1)/step)+1;var v=new double[n];for(var i=0;i<n;i++)v[i]=Math.Clamp(ads(f with{TimeMs=Math.Clamp(g0+i*step,0,durationMs)})??0,0,1);
  double sum=0;for(var i=0;i+1<n;i++){var g=g0+i*step;var lo=Math.Max(a,g);var hi=Math.Min(b,g+step);if(hi<=lo)continue;sum+=(hi-lo)*(v[i]+(v[i+1]-v[i])*((lo+hi)/2d-g)/step);}
  return sum/(b-a);
 }
 // Per-axis soft limits: 60% of the horizontal and vertical half fields of view at 16:9 (about 31 and 21 degrees at the native 103-degree lens).
 internal static (double Yaw,double Pitch) DeviationLimitsDeg(double fov){var h=Math.Clamp(fov,1,175)*Math.PI/360;return(.6*Math.Min(h,OutputFraming.Fov(fov,OutputFraming.Scale)*Math.PI/360)*180/Math.PI,.6*Math.Atan(Math.Tan(h)*9/16)*180/Math.PI);}
 static double Soft(double x,double limit)=>limit*Math.Tanh(x/limit);
 // Roll (degrees, + = lean right) from native velocity: the speed along the view's horizontal right (cos yaw, -sin yaw), full tilt at run speed.
 internal static double TiltRoll(double tiltDeg,double vx,double vy,double yawDeg){var yaw=yawDeg*Math.PI/180;var side=vx*Math.Cos(yaw)-vy*Math.Sin(yaw);return Math.Clamp(tiltDeg,-MaxTiltDeg,MaxTiltDeg)*Math.Clamp(side/RunSpeedCmS,-1,1);}
 internal readonly record struct Result(double DeltaYaw,double DeltaPitch,double Roll,double Bypass,double Mix,Span? Span);
 internal Result Evaluate(ReplayFrame f,int player,SmoothViewSettings s)
 {
  if(!s.Active||f.Pov==PovKind.None||player<0||player>=spans.Length||Find(player,f.TimeMs) is not { } span)return default;
  var bypass=Bypass(f,match.DurationMs);var keep=1-bypass;var mix=Math.Clamp(s.Stabilization,0,1)*keep;double dyaw=0,dpitch=0,roll=0;
  if(mix>0)
  {
   var (sy,sp)=Smoothed(span,f.TimeMs,s.SigmaMs);dyaw=mix*(sy-span.At(span.Yaw,f.TimeMs));dpitch=mix*(sp-span.At(span.Pitch,f.TimeMs));
   // Soft limits (tanh, each axis on its own so a yaw flick never reshapes pitch) keep a fast flick's true aim inside the frame.
   var limits=DeviationLimitsDeg(f.Camera.Fov);var cos=Math.Max(.05,Math.Cos(f.Camera.Pitch*Math.PI/180));dyaw=Soft(dyaw*cos,limits.Yaw)/cos;dpitch=Soft(dpitch,limits.Pitch);
  }
  if(s.StrafeTiltDeg!=0&&keep>0){var (vx,vy)=Velocity(span,f.TimeMs,s.SigmaMs);roll=TiltRoll(s.StrafeTiltDeg,vx,vy,f.Camera.Yaw+dyaw)*keep;}
  return new(dyaw,dpitch,roll,bypass,mix,span);
 }
 // The Player camera's presented frame (GeneralPovWeapon.ForPresentation) with smoothed view angles. Unchanged when Smooth View is off,
 // the frame has no POV or no span covers the time. AimCamera keeps the unsmoothed presented camera for the true-aim crosshair.
 internal ReplayFrame Apply(ReplayFrame f,int player,SmoothViewSettings s)=>Apply(f,player,s,Evaluate(f,player,s));
 internal ReplayFrame Apply(ReplayFrame f,int player,SmoothViewSettings s,Result r)
 {
  if(!s.Active||f.Pov==PovKind.None||r.Span is null)return f;var c=f.Camera;
  var shown=r.DeltaYaw==0&&r.DeltaPitch==0&&r.Roll==0?c:c with{Yaw=CameraMath.Wrap(c.Yaw+r.DeltaYaw),Pitch=Math.Clamp(c.Pitch+r.DeltaPitch,-89.9,89.9),Roll=CameraMath.Wrap(c.Roll+r.Roll)};
  var note=string.Create(System.Globalization.CultureInfo.InvariantCulture,$"; Smooth View: smoothed presentation of the recorded view angles (zero-phase kernel sigma {s.SigmaMs:0} ms, mix {r.Mix*100:0}%")+(r.Bypass>0?string.Create(System.Globalization.CultureInfo.InvariantCulture,$", recorded ADS/scope {r.Bypass*100:0}% bypass"):"")+(r.Roll!=0?", authored strafe tilt":"")+")";
  return f with{Camera=shown,AimCamera=c,MotionEvidence=f.MotionEvidence+note};
 }
 // The recorded aim (AimCamera's screen centre) in the shown camera, with GpuWorldRenderer's projection: x = dot(d,right)/(tanH*depth),
 // y = dot(d,up)/(tanV*depth), tanV = tanH*height/width. Null when it is behind the camera.
 internal static (double X,double Y)? AimNdc(CameraPose shown,CameraPose aim,double width,double height)
 {
  var d=NativeStage.CameraBasis(aim).Forward;var b=NativeStage.CameraBasis(shown);var right=Vector3D.CrossProduct(b.Forward,b.Up);right.Normalize();var depth=Vector3D.DotProduct(d,b.Forward);if(depth<=1e-6)return null;
  var tanH=Math.Tan(shown.Fov*Math.PI/360);var tanV=tanH*height/width;return(Vector3D.DotProduct(d,right)/(tanH*depth),Vector3D.DotProduct(d,b.Up)/(tanV*depth));
 }
 // Whole-pixel offset of the crosshair centre from the frame centre (x right, y down); (0,0) without Smooth View, null when off-frame.
 internal static (int X,int Y)? AimPixels(ReplayFrame f,int width,int height,bool trueAim=true)=>trueAim?AimPixels(f.Camera,f.AimCamera,width,height):(0,0);
 internal static (int X,int Y)? AimPixels(CameraPose shown,CameraPose? aim,int width,int height)
 {
  if(aim is null)return(0,0);if(AimNdc(shown,aim,width,height) is not { } n||Math.Abs(n.X)>1||Math.Abs(n.Y)>1)return null;
  return((int)Math.Round(n.X*width/2,MidpointRounding.AwayFromZero),(int)Math.Round(-n.Y*height/2,MidpointRounding.AwayFromZero));
 }
}
