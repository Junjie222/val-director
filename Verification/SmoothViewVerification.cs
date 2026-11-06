using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-smooth-view <new-dir>: Smooth View and the true-aim crosshair.
// CPU: the span model reproduces ReplayClip.SeekPov's recorded camera; spans never cross a death, round start or coverage cut and the view
// equals the recording at every reset; linear motion passes with zero lag; jitter is attenuated without phase shift; the shown view stays
// continuous; recorded ADS/scope bypasses it; results are bit-identical in any seek order; strafe tilt and the projection maths are exact.
// GPU (off-screen studio, sandboxed store and keybinds): UI controls, H toggle, scrub = render, crosshair raster/WPF parity with an offset,
// the recorded aim found by patch matching in rendered smoothed frames, stills/POV/work-area renders with proofs, persistence, screenshots.
static class SmoothViewVerification
{
 static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;var n=VisualTreeHelper.GetChildrenCount(root);for(var i=0;i<n;i++)foreach(var c in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return c;}
 static (byte[] Px,int W,int H) Png(string path){using var s=File.OpenRead(path);var f=BitmapDecoder.Create(s,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var b=new FormatConvertedBitmap(f,PixelFormats.Bgra32,null,0);var px=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(px,b.PixelWidth*4,0);return(px,b.PixelWidth,b.PixelHeight);}
 static void SavePng(BitmapSource b,string file){var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static BitmapSource Bitmap(byte[] bgra,int w,int h){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();return b;}
 static byte[] Flat(int w,int h,byte v){var p=new byte[w*h*4];for(var i=0;i<p.Length;i+=4){p[i]=p[i+1]=p[i+2]=v;p[i+3]=255;}return p;}
 // Bounding box centre (pixel-centre coordinates) of every pixel that differs between two frames.
 static (double X,double Y,int N)? DiffCentre(byte[] a,byte[] b,int w,int h)
 {
  int x0=int.MaxValue,y0=int.MaxValue,x1=-1,y1=-1,n=0;
  for(var y=0;y<h;y++)for(var x=0;x<w;x++){var i=(y*w+x)*4;if(a[i]==b[i]&&a[i+1]==b[i+1]&&a[i+2]==b[i+2])continue;n++;x0=Math.Min(x0,x);y0=Math.Min(y0,y);x1=Math.Max(x1,x);y1=Math.Max(y1,y);}
  return n==0?null:((x0+x1)/2d,(y0+y1)/2d,n);
 }
 static double Gray(byte[] p,int w,int x,int y){var i=(y*w+x)*4;return .114*p[i]+.587*p[i+1]+.299*p[i+2];}
 static double Bilinear(byte[] p,int w,double x,double y){var x0=(int)Math.Floor(x);var y0=(int)Math.Floor(y);var fx=x-x0;var fy=y-y0;return(Gray(p,w,x0,y0)*(1-fx)+Gray(p,w,x0+1,y0)*fx)*(1-fy)+(Gray(p,w,x0,y0+1)*(1-fx)+Gray(p,w,x0+1,y0+1)*fx)*fy;}
 // Pixel (centre convention: pixel u covers [u,u+1), ndc = (u+0.5)/W*2-1) of camera `from` seen by camera `to`, same eye; GpuWorldRenderer's projection.
 static (double X,double Y)? MapPixel(CameraPose from,CameraPose to,int w,int h,double u,double v)
 {
  var bf=NativeStage.CameraBasis(from);var rf=Vector3D.CrossProduct(bf.Forward,bf.Up);rf.Normalize();var bt=NativeStage.CameraBasis(to);var rt=Vector3D.CrossProduct(bt.Forward,bt.Up);rt.Normalize();
  var tanH=Math.Tan(from.Fov*Math.PI/360);var tanV=tanH*h/w;var x=(u+.5)/w*2-1;var y=1-(v+.5)/h*2;var d=bf.Forward+rf*(x*tanH)+bf.Up*(y*tanV);
  var depth=Vector3D.DotProduct(d,bt.Forward);if(depth<=1e-9)return null;var th=Math.Tan(to.Fov*Math.PI/360);var tv=th*h/w;
  return((Vector3D.DotProduct(d,rt)/(th*depth)+1)/2*w-.5,(1-Vector3D.DotProduct(d,bt.Up)/(tv*depth))/2*h-.5);
 }
 // Warps frame A (camera ca) into frame B (camera cb) and finds the sub-pixel shift of B that best matches (SSD on grey, 4 px grid over the
 // central 70%); also the mean absolute difference aligned and without the warp (a plain same-pixel comparison).
 static (double Sx,double Sy,double Mad,double MadIdentity,int Samples) Align(byte[] a,byte[] b,CameraPose ca,CameraPose cb,int w,int h)
 {
  var samples=new List<(int U,int V,double G)>();double identity=0;
  for(var v=(int)(h*.15);v<h*.85;v+=4)for(var u=(int)(w*.15);u<w*.85;u+=4){if(MapPixel(cb,ca,w,h,u,v) is not { } q||q.X<1||q.Y<1||q.X>w-3||q.Y>h-3)continue;samples.Add((u,v,Bilinear(a,w,q.X,q.Y)));identity+=Math.Abs(Gray(a,w,u,v)-Gray(b,w,u,v));}
  var cache=new Dictionary<(int,int),double>();
  double Ssd(int sx,int sy){if(cache.TryGetValue((sx,sy),out var c))return c;double s=0;foreach(var (u,v,g) in samples){var d=Gray(b,w,u+sx,v+sy)-g;s+=d*d;}return cache[(sx,sy)]=s;}
  var best=(X:0,Y:0);for(var sy=-4;sy<=4;sy++)for(var sx=-4;sx<=4;sx++)if(Ssd(sx,sy)<Ssd(best.X,best.Y))best=(sx,sy);
  double Sub(double m,double c,double q){var den=m-2*c+q;return den>1e-9?Math.Clamp((m-q)/(2*den),-.5,.5):0;}
  var fx=best.X+Sub(Ssd(best.X-1,best.Y),Ssd(best.X,best.Y),Ssd(best.X+1,best.Y));var fy=best.Y+Sub(Ssd(best.X,best.Y-1),Ssd(best.X,best.Y),Ssd(best.X,best.Y+1));
  double mad=0;foreach(var (u,v,g) in samples)mad+=Math.Abs(Gray(b,w,u+best.X,v+best.Y)-g);
  return(fx,fy,mad/Math.Max(1,samples.Count),identity/Math.Max(1,samples.Count),samples.Count);
 }
 static SmoothView.Span Synth(Func<double,(double X,double Y,double Yaw,double Pitch)> f,long a,long b,int step)
 {
  var t=new List<long>();for(var x=a;x<b;x+=step)t.Add(x);t.Add(b);var n=t.Count;var s=new SmoothView.Span{Start=a,End=b,T=t.ToArray(),X=new double[n],Y=new double[n],Z=new double[n],Yaw=new double[n],Pitch=new double[n],StartReason="synthetic",EndReason="synthetic"};
  for(var i=0;i<n;i++){var v=f(t[i]/1000d);s.X[i]=v.X;s.Y[i]=v.Y;s.Yaw[i]=v.Yaw;s.Pitch[i]=v.Pitch;}return s;
 }
 public static async Task RunAsync(string root,bool cpuOnly=false)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Smooth View verification output must be new.");if(!cpuOnly&&!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();var sw=System.Diagnostics.Stopwatch.StartNew();
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  void Write(bool passed,string? failure)=>File.WriteAllText(Path.Combine(root,"smooth-view-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Failure=failure,Checks=checks,Stats=stats,Seconds=sw.Elapsed.TotalSeconds,
   Scope="Smooth View is a presentation filter over the recorded view angles; nothing here claims the game smooths views. Projection checks use the renderer's own camera maths and its rendered pixels (off-screen, routed input, software WPF composition)."},new JsonSerializerOptions{WriteIndented=true}));
  try
  {
   // ================= CPU =================
   var match=MatchData.LoadBundled();var clip=ReplayClip.Load(ReplayClip.DataDirectory);var sv=new SmoothView(match,clip);var rng=new Random(20261019);var on=SmoothViewSettings.Default with{Enabled=true};
   stats["DefaultSigmaMs"]=on.SigmaMs;stats["SigmaRangeMs"]=new[]{SmoothView.SigmaMs(1),SmoothView.SigmaMs(0)};
   Require(Math.Abs(SmoothView.SigmaMs(0)-400)<1e-9&&Math.Abs(SmoothView.SigmaMs(1)-8)<1e-9&&SmoothView.SigmaMs(.25)>SmoothView.SigmaMs(.75),"Aim tightness maps 0-100% to a 400-8 ms kernel, tighter = narrower");
   // span model = SeekPov
   var buildMs=new double[match.Players.Count];for(var p=0;p<match.Players.Count;p++){var watch=System.Diagnostics.Stopwatch.StartNew();sv.Spans(p);buildMs[p]=watch.Elapsed.TotalMilliseconds;}stats["SpanBuildMs"]=buildMs;
   double maxPos=0,maxAng=0;int povProbes=0,uncovered=0,spanWithoutPov=0;var spanRows=new List<object>();var reasons=new Dictionary<string,int>();
   for(var p=0;p<match.Players.Count;p++)
   {
    var spans=sv.Spans(p);foreach(var sp in spans){reasons[sp.StartReason]=reasons.GetValueOrDefault(sp.StartReason)+1;}
    spanRows.Add(new{Player=p,match.Players[p].Label,Spans=spans.Count,Nodes=spans.Sum(x=>x.T.Length),CoveredSeconds=spans.Sum(x=>x.End-x.Start)/1000d,MedianNodeSpacingMs=spans.SelectMany(x=>x.T.Zip(x.T.Skip(1),(a,b)=>b-a)).Order().ElementAtOrDefault(spans.Sum(x=>x.T.Length-1)/2)});
    for(var i=0;i<400;i++)
    {
     var t=(long)(rng.NextDouble()*match.DurationMs);var f=clip.SeekPov(match,p,t,103);var span=sv.Find(p,t);
     if(f.Pov!=PovKind.None)povProbes++;
     if(span is null){if(f.Pov!=PovKind.None)uncovered++;continue;}
     if(f.Pov==PovKind.None)spanWithoutPov++;
     maxAng=Math.Max(maxAng,Math.Max(Math.Abs(CameraMath.Wrap(span.At(span.Yaw,t)-f.Camera.Yaw)),Math.Abs(span.At(span.Pitch,t)-f.Camera.Pitch)));
     maxPos=Math.Max(maxPos,Math.Max(Math.Abs(span.At(span.X,t)-f.Camera.X),Math.Max(Math.Abs(span.At(span.Y,t)-f.Camera.Y),Math.Abs(span.At(span.Z,t)-f.Camera.Z))));
    }
   }
   stats["Spans"]=spanRows;stats["SpanStartReasons"]=reasons;stats["SpanModel"]=new{PovProbes=povProbes,Uncovered=uncovered,MaxAngleErrorDeg=maxAng,MaxPositionErrorCm=maxPos};
   Require(spanWithoutPov==0,"A span only exists where the Player camera has a recorded POV");
   Require(maxAng<1e-6&&maxPos<1e-6,$"Span nodes reproduce ReplayClip.SeekPov's recorded camera exactly at 4,000 random probes (max {maxAng:E1}°, {maxPos:E1} cm)");
   Require(povProbes>1000&&uncovered<=povProbes/200,$"Spans cover the recorded POV ({uncovered} of {povProbes} POV probes outside a span: isolated samples and one-sample pieces)");
   // resets
   int crossings=0,ends=0;double endErr=0;
   for(var p=0;p<match.Players.Count;p++)foreach(var sp in sv.Spans(p))
   {
    if(match.Rounds.Any(r=>r.StartMs>sp.Start&&r.StartMs<=sp.End)||match.Kills.Any(k=>k.Victim==p&&k.TimeMs>sp.Start&&k.TimeMs<=sp.End)||match.Cuts(p).Any(c=>c.Prev>=sp.Start&&c.Next<=sp.End))crossings++;
    foreach(var sigma in new[]{8d,on.SigmaMs,400}){foreach(var t in new[]{sp.Start,sp.End}){var (y,pi)=SmoothView.Smoothed(sp,t,sigma);endErr=Math.Max(endErr,Math.Max(Math.Abs(y-sp.At(sp.Yaw,t)),Math.Abs(pi-sp.At(sp.Pitch,t))));ends++;}}
   }
   stats["Resets"]=new{SpanEndsChecked=ends,MaxEndErrorDeg=endErr};
   Require(crossings==0,"No span crosses a recorded death, round start or coverage cut (gap, tick reset or teleport): smoothing resets at each");
   Require(endErr<1e-9,$"At every reset point the smoothed view equals the recorded view exactly ({ends} span ends x 3 widths, max {endErr:E1}°)");
   // synthetic: zero lag, attenuation, phase, tilt
   var line=Synth(t=>(0,0,10+25*t,-5+3*t),0,4000,8);double lineErr=0;foreach(var sigma in new[]{8d,on.SigmaMs,400})for(long t=0;t<=4000;t++){var (y,pi)=SmoothView.Smoothed(line,t,sigma);lineErr=Math.Max(lineErr,Math.Max(Math.Abs(y-(10+25*t/1000d)),Math.Abs(pi-(-5+3*t/1000d))));}
   Require(lineErr<1e-9,$"Zero lag: linear view motion passes unchanged everywhere, including at both span ends ({lineErr:E1}°)");
   // 0.25 Hz, 30 degree turn + 12 Hz, 2 degree jitter; projections over 1-9 s (whole periods of both) give each component's gain and phase.
   var noisy=Synth(t=>(0,0,30*Math.Sin(2*Math.PI*.25*t)+2*Math.Sin(2*Math.PI*12*t),0),0,10000,8);
   (double Gain,double PhaseDeg) Component(double hz,double amplitude){double sn=0,cs=0;var n=0;for(long t=1000;t<9000;t++){var y=SmoothView.Smoothed(noisy,t,on.SigmaMs).Yaw;sn+=y*Math.Sin(2*Math.PI*hz*t/1000);cs+=y*Math.Cos(2*Math.PI*hz*t/1000);n++;}sn*=2d/n;cs*=2d/n;return(Math.Sqrt(sn*sn+cs*cs)/amplitude,Math.Atan2(cs,sn)*180/Math.PI);}
   var slow=Component(.25,30);var jitter=Component(12,2);
   stats["Synthetic"]=new{LinearMaxErrorDeg=lineErr,SlowGain=slow.Gain,SlowPhaseDeg=slow.PhaseDeg,JitterGain=jitter.Gain,SigmaMs=on.SigmaMs};
   Require(jitter.Gain<.01&&slow.Gain>.98&&Math.Abs(slow.PhaseDeg)<.05,$"Default tightness removes a 12 Hz, 2° jitter ({jitter.Gain:P2} left) and keeps a 0.25 Hz, 30° turn ({slow.Gain:P1}) with zero phase shift ({slow.PhaseDeg:0.0000}°)");
   var strafe=Synth(t=>(0,-675*t,90,0),0,3000,8);var v=SmoothView.Velocity(strafe,1500,on.SigmaMs);var roll=SmoothView.TiltRoll(4,v.X,v.Y,90);var rollLeft=SmoothView.TiltRoll(4,-v.X,-v.Y,90);
   Require(Math.Abs(v.Y+675)<1e-6&&Math.Abs(v.X)<1e-9&&Math.Abs(roll-4)<1e-6&&Math.Abs(rollLeft+4)<1e-6,$"Strafe tilt: recorded velocity is exact for steady motion and full run speed to the right leans {roll:0.###}° right (left leans the other way)");
   var basis=NativeStage.CameraBasis(new CameraPose(0,0,0,90,0,4,103));var right=Vector3D.CrossProduct(basis.Forward,basis.Up);Require(Vector3D.DotProduct(basis.Up,new Vector3D(0,-1,0))>0&&right.Length>0,"Positive roll tips the camera's up vector toward its right (leans into a rightward strafe)");
   // identity when off or inactive
   var probe=GeneralPovWeapon.ForPresentation(clip.SeekPov(match,match.RecordingPlayer,462000,103));
   Require(ReferenceEquals(sv.Apply(probe,match.RecordingPlayer,SmoothViewSettings.Default),probe)&&ReferenceEquals(sv.Apply(probe,match.RecordingPlayer,on with{Stabilization=0}),probe),"Off (or zero stabilization without tilt) returns the presented frame itself: old projects and renders are unchanged");
   // real data: continuity, jitter, ADS bypass, determinism, projection
   var players=new[]{match.RecordingPlayer}.Concat(Enumerable.Range(0,match.Players.Count).Where(i=>i!=match.RecordingPlayer).Take(2)).ToArray();var continuity=new List<object>();
   foreach(var p in players)
   {
    var sp=sv.Spans(p).Where(x=>x.End-x.Start>25000).OrderByDescending(x=>x.End-x.Start).First();var a=sp.Start+1000;var b=a+20000;
    var rawY=new double[b-a+1];var rawP=new double[b-a+1];var shY=new double[b-a+1];var shP=new double[b-a+1];
    for(var t=a;t<=b;t++){var f=clip.SeekPov(match,p,t,103);var r=sv.Evaluate(f,p,on);var i=(int)(t-a);rawY[i]=sp.At(sp.Yaw,t);rawP[i]=f.Camera.Pitch;shY[i]=rawY[i]+r.DeltaYaw;shP[i]=rawP[i]+r.DeltaPitch;}
    double MaxStep(double[] x){double m=0;for(var i=1;i<x.Length;i++)m=Math.Max(m,Math.Abs(x[i]-x[i-1]));return m;}
    double Jerk(double[] x){double j=0;for(var i=8;i<x.Length-8;i+=8){var d=x[i+8]-2*x[i]+x[i-8];j+=d*d;}return j;}
    var rawStep=Math.Max(MaxStep(rawY),MaxStep(rawP));var shownStep=Math.Max(MaxStep(shY),MaxStep(shP));var jerk=(Jerk(shY)+Jerk(shP))/Math.Max(1e-12,Jerk(rawY)+Jerk(rawP));
    continuity.Add(new{Player=p,match.Players[p].Label,StartMs=a,EndMs=b,RawMaxStepDegPerMs=rawStep,ShownMaxStepDegPerMs=shownStep,JerkRatio=jerk,MaxDeviationDeg=Enumerable.Range(0,shY.Length).Max(i=>Math.Max(Math.Abs(shY[i]-rawY[i]),Math.Abs(shP[i]-rawP[i])))});
    Require(shownStep<=rawStep*1.05+.05,$"{match.Players[p].Label}: the shown view is continuous over 20 s at 1 ms steps (largest step {shownStep:0.###}°, recorded {rawStep:0.###}°)");
    Require(jerk<.5,$"{match.Players[p].Label}: view jerk (8 ms second differences) drops to {jerk:P0} of the recording at the default settings");
   }
   stats["Continuity"]=continuity;
   int scoped=0,partial=0;double scopedErr=0;var flicks=new List<(int P,long T,double Px)>();
   foreach(var p in Enumerable.Range(0,match.Players.Count))foreach(var sp in sv.Spans(p))for(var t=sp.Start+250;t<sp.End-250;t+=50)
   {
    var f=clip.SeekPov(match,p,t,103);var r=sv.Evaluate(f,p,on);
    if(r.Bypass>=1){var shown=sv.Apply(f,p,on);scopedErr=Math.Max(scopedErr,Math.Abs(CameraMath.Wrap(shown.Camera.Yaw-f.Camera.Yaw))+Math.Abs(shown.Camera.Pitch-f.Camera.Pitch));if(!(shown.Camera==f.Camera))scopedErr=Math.Max(scopedErr,1e-300);scoped++;}
    else if(r.Bypass>0)partial++;
    else if((t-sp.Start)%1000==250){var shown=sv.Apply(f,p,on);if(SmoothView.AimPixels(shown,1280,720) is { } o){var d=Math.Sqrt(o.X*o.X+o.Y*o.Y);if(d>=30&&d<=260)flicks.Add((p,t,d));}}
   }
   stats["AdsBypass"]=new{FullyAimedProbes=scoped,PartialProbes=partial,MaxDeviationDeg=scopedErr};
   Require(scoped>=20&&scopedErr==0,$"Recorded ADS / scope bypasses Smooth View: the shown camera is the recorded camera exactly at all {scoped} fully aimed probes");
   Require(partial>0,$"The ADS hand-over is gradual ({partial} probes inside the ±{SmoothView.BypassHalfWindowMs:0} ms ramp)");
   var times=new List<(int P,long T)>();foreach(var p in players){var spans=sv.Spans(p);for(var i=0;i<200;i++){var sp=spans[rng.Next(spans.Count)];times.Add((p,sp.Start+(long)(rng.NextDouble()*(sp.End-sp.Start))));}}
   CameraPose Shown(SmoothView s,(int P,long T) x)=>s.Apply(clip.SeekPov(match,x.P,x.T,103),x.P,on with{StrafeTiltDeg=3}).Camera;
   var forward=times.Select(x=>Shown(sv,x)).ToArray();var backward=times.AsEnumerable().Reverse().Select(x=>Shown(sv,x)).Reverse().ToArray();var fresh=new SmoothView(match,clip);var order=Enumerable.Range(0,times.Count).OrderBy(_=>rng.Next()).ToArray();var shuffled=new CameraPose[times.Count];foreach(var i in order)shuffled[i]=Shown(fresh,times[i]);
   var frames=times.Select(x=>(x.P,F:clip.SeekPov(match,x.P,x.T,103))).ToArray();var timer=System.Diagnostics.Stopwatch.StartNew();foreach(var (p,f) in frames)sv.Apply(f,p,on with{StrafeTiltDeg=3});stats["ApplyMicroseconds"]=timer.Elapsed.TotalMilliseconds*1000/frames.Length;
   Require(forward.SequenceEqual(backward)&&forward.SequenceEqual(shuffled),$"Deterministic and seekable: {times.Count} views are bit-identical forward, backward and shuffled on a fresh instance (scrubbing = rendering)");
   double projErr=0,roundErr=0;var projected=0;
   foreach(var x in times)
   {
    var f=sv.Apply(clip.SeekPov(match,x.P,x.T,103),x.P,on with{StrafeTiltDeg=3});if(f.AimCamera is not { } aim||SmoothView.AimNdc(f.Camera,aim,1280,720) is not { } n)continue;
    var b=NativeStage.CameraBasis(f.Camera);var r=Vector3D.CrossProduct(b.Forward,b.Up);r.Normalize();var tanH=Math.Tan(f.Camera.Fov*Math.PI/360);var tanV=tanH*720/1280;
    var d=b.Forward+r*(n.X*tanH)+b.Up*(n.Y*tanV);d.Normalize();var want=NativeStage.CameraBasis(aim).Forward;projErr=Math.Max(projErr,Vector3D.AngleBetween(d,want));projected++;
    if(SmoothView.AimPixels(f,1280,720) is { } o)roundErr=Math.Max(roundErr,Math.Max(Math.Abs(o.X-n.X*640),Math.Abs(o.Y+n.Y*360)));
   }
   stats["Projection"]=new{Frames=projected,MaxAngleErrorDeg=projErr,MaxRoundingPx=roundErr};
   Require(projected>500&&projErr<1e-7&&roundErr<=.5,$"True-aim projection inverts exactly through the renderer's camera maths at {projected} frames, with roll ({projErr:E1}°), and rounds to the nearest pixel");
   // persistence
   var cp=CineProject.CreateNew("Smooth",ReplayClip.ExpectedReplaySha256,"demo.vrf",new DateTimeOffset(2026,10,19,0,0,0,TimeSpan.Zero));var plain=CineProjectStore.Serialize(cp);
   Require(!System.Text.Encoding.UTF8.GetString(plain).Contains("SmoothView",StringComparison.Ordinal)&&CineProjectStore.Parse(plain).SmoothView is null,"A project that never used Smooth View has no SmoothView field and reads back without it");
   cp.SmoothView=new(){Enabled=true,Tightness=.3,Stabilization=.8,StrafeTilt=-2.5,TrueAimCrosshair=false};var back=CineProjectStore.Parse(CineProjectStore.Serialize(cp)).SmoothView;
   Require(back is {Enabled:true,Tightness:.3,Stabilization:.8,StrafeTilt:-2.5,TrueAimCrosshair:false},"Smooth View settings round-trip through the project file");
   cp.SmoothView.Tightness=1.5;var refused=false;try{CineProjectStore.Validate(cp);}catch(InvalidDataException){refused=true;}Require(refused,"Out-of-range Smooth View settings are refused, not repaired");
   // how far the shown view strays from the recorded aim, by tightness (all players, every 200 ms of every span, ADS bypass included)
   var spread=new List<object>();
   foreach(var tight in new[]{.2,.4,.55,.7,.85})
   {
    var dev=new List<double>();var settings=on with{Tightness=tight};var offFrame=0;
    for(var p=0;p<match.Players.Count;p++)foreach(var sp in sv.Spans(p))for(var t=sp.Start;t<=sp.End;t+=200){var f=sv.Apply(clip.SeekPov(match,p,t,103),p,settings);if(f.AimCamera is { } aim){dev.Add(Vector3D.AngleBetween(NativeStage.CameraBasis(aim).Forward,NativeStage.CameraBasis(f.Camera).Forward));if(SmoothView.AimPixels(f,1280,720) is null)offFrame++;}}
    dev.Sort();double Q(double q)=>dev.Count==0?0:dev[(int)Math.Min(dev.Count-1,Math.Round(q*(dev.Count-1)))];
    spread.Add(new{Tightness=tight,SigmaMs=SmoothView.SigmaMs(tight),Samples=dev.Count,MedianDeg=Q(.5),P90Deg=Q(.9),P99Deg=Q(.99),MaxDeg=Q(1),AimOffFrame=offFrame});
   }
   stats["DeviationFromRecordedAim"]=spread;var limits=SmoothView.DeviationLimitsDeg(103);
   Require(spread.All(x=>(int)(x.GetType().GetProperty("AimOffFrame")!.GetValue(x)!)==0),$"The soft limits (yaw {limits.Yaw:0.#}°, pitch {limits.Pitch:0.#}°) keep the recorded aim inside the 16:9 frame at every sampled time and tightness");
   stats["FlickCandidates"]=flicks.Count;Require(flicks.Count>=6,$"Recorded flicks give true-aim offsets of 30-260 px at 720p ({flicks.Count} found)");
   if(cpuOnly){Write(true,"CPU checks only (no GPU part requested)");return;}
   Write(false,"CPU checks passed; GPU checks running");
   // ================= GPU / studio =================
   await StudioAsync(root,Require,stats,match,flicks.OrderByDescending(f=>f.Px).ToList());
   Write(true,null);
  }
  catch(Exception error){Write(false,error.Message);throw;}
 }
 static async Task StudioAsync(string root,Action<bool,string> Require,Dictionary<string,object> stats,MatchData match,List<(int P,long T,double Px)> flicks)
 {
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;RenderSettings.Video=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Smooth view check",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);RenderSettings.Video=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  void Press(Key key){var source=PresentationSource.FromVisual(w)!;w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyUpEvent});}
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2,"Studio presents GPU frames off-screen");
   w.ShowPropertySection("camera");w.UpdateLayout();var named=Find<FrameworkElement>(w).ToArray();
   var toggle=named.OfType<CheckBox>().Single(c=>c.Name=="SmoothViewEnabled");var aimBox=named.OfType<CheckBox>().Single(c=>c.Name=="SmoothViewTrueAim");var fields=named.OfType<ValueField>().Where(f=>f.Name.StartsWith("SmoothView",StringComparison.Ordinal)).ToDictionary(f=>f.Name);
   Require(named.OfType<Expander>().Any(e=>e.Name=="SmoothViewSection"&&e.Header?.ToString()=="Smooth View")&&fields.Keys.Order().SequenceEqual(new[]{"SmoothViewStabilization","SmoothViewStrafeTilt","SmoothViewTightness"})&&named.Any(e=>e.Name=="SmoothViewReadout"),"The Camera page has a Smooth View section: toggle, Aim tightness, Stabilization, Strafe tilt, Crosshair on true aim and a live readout");
   Require(w.Project.SmoothView is null&&toggle.IsChecked==false&&!fields["SmoothViewTightness"].IsEnabled&&w.SmoothReadoutText.StartsWith("Off",StringComparison.Ordinal),"A new project starts with Smooth View off (no project field) and its value fields disabled");
   var (fp,ft,_)=flicks[0];w.SelectTab(1);w.SelectPlayer(fp);w.SeekTo(ft);await Settle();
   var raw=w.Current!;Require(raw.AimCamera is null&&!w.ModeChipText.Contains("SMOOTHED",StringComparison.Ordinal)&&w.CrosshairOffset==(0,0),"Off: the Player camera is the recorded presentation and the crosshair is centred");
   toggle.IsChecked=true;await Settle();var smoothFrame=w.Current!;
   Require(w.Project.SmoothView is {Enabled:true}&&w.Dirty&&smoothFrame.AimCamera==raw.Camera&&smoothFrame.Camera!=raw.Camera&&w.ModeChipText.EndsWith("· SMOOTHED",StringComparison.Ordinal)&&w.ReplayInfoText.Contains("Smooth View: smoothed presentation of the recorded view angles",StringComparison.Ordinal),"The toggle turns Smooth View on: the view is smoothed, the recorded camera is kept as the aim, and the viewport and camera note say SMOOTHED");
   Require(fields["SmoothViewTightness"].IsEnabled&&w.SmoothReadoutText.Contains("recorded aim",StringComparison.Ordinal)&&w.SmoothReadoutText.Contains("° away",StringComparison.Ordinal),"With it on the controls enable and the readout reports the live distance to the recorded aim ("+w.SmoothReadoutText+")");
   var devicePx=w.CrosshairDevicePixels;var expectedOverlay=SmoothView.AimPixels(smoothFrame,devicePx.Width,devicePx.Height);
   Require(w.CrosshairShown&&expectedOverlay is { } eo&&(eo.X!=0||eo.Y!=0)&&w.CrosshairOffset==expectedOverlay,$"The viewport crosshair moves to the true aim ({w.CrosshairOffset} px at {devicePx.Width}x{devicePx.Height})");
   aimBox.IsChecked=false;await Settle();Require(w.CrosshairOffset==(0,0)&&w.Project.SmoothView!.TrueAimCrosshair==false,"Crosshair on true aim off: the crosshair returns to the centre of the smoothed view");aimBox.IsChecked=true;await Settle();
   Press(Key.H);Require(w.Project.SmoothView is {Enabled:false}&&w.Current!.AimCamera is null&&Keybinds.Describe(KeyAction.ToggleSmoothView)=="H",$"The rebindable Smooth View key ({Keybinds.Describe(KeyAction.ToggleSmoothView)}) turns it off");Press(Key.H);Require(w.Project.SmoothView is {Enabled:true},"and on again");
   fields["SmoothViewTightness"].TypeForChecks("10");Require(Math.Abs(w.Project.SmoothView!.Tightness-.1)<1e-9&&Math.Abs(w.SmoothSettings.SigmaMs-SmoothView.SigmaMs(.1))<1e-9,"Typing an Aim tightness updates the project and the kernel");fields["SmoothViewTightness"].TypeForChecks("40");
   // scrub = render
   var mismatches=0;foreach(var dt in new long[]{-1500,-700,-120,-33,0,17,250,900,1600}){w.SeekTo(ft+dt);if(!(w.Current==w.PovFrame(fp,ft+dt)))mismatches++;}
   w.SeekTo(ft-800);w.TogglePlay();await Task.Delay(500);w.StopPlayback();if(!(w.Current==w.PovFrame(fp,w.TimeMs)))mismatches++;
   Require(mismatches==0,"Scrubbing, playback and the render path give the same Player camera frame at every tested time");
   // crosshair raster / WPF parity with an offset (and clipping)
   var parity=new List<object>();
   foreach(var (dyaw,dpitch) in new[]{(2.0,-1.0),(-25.0,8.0),(51.2,-3.0),(-60.0,0.0)})
   {
    var bg=Flat(1280,720,128);var shown=new CameraPose(0,0,0,0,0,0,103);var aim=new CameraPose(0,0,0,dyaw,dpitch,0,103);var px=SmoothView.AimPixels(shown,aim,1280,720);
    var image=new Image{Source=Bitmap(bg,1280,720),Stretch=Stretch.None,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top};var overlay=new CrosshairOverlay{DeviceScale=1,TrueAim=(shown,aim)};
    var host=new Grid{Width=1280,Height=720,ClipToBounds=true,Children={image,overlay}};host.Measure(new Size(1280,720));host.Arrange(new Rect(0,0,1280,720));host.UpdateLayout();var rtb=new RenderTargetBitmap(1280,720,96,96,PixelFormats.Pbgra32);rtb.Render(host);var wpf=new byte[1280*720*4];rtb.CopyPixels(wpf,1280*4,0);
    var expect=(byte[])bg.Clone();if(px is { } o)CrosshairRaster.Draw(expect,1280,720,CrosshairStyle.ValorantDefault,o.X,o.Y);var same=wpf.SequenceEqual(expect);var sprite=CrosshairRaster.Sprite(1280,720,CrosshairStyle.ValorantDefault);
    var clipped=px is { } cl&&(sprite.X+cl.X<0||sprite.Y+cl.Y<0||sprite.X+sprite.Width+cl.X>1280||sprite.Y+sprite.Height+cl.Y>720);var changed=expect.Where((x,i)=>x!=bg[i]).Count();
    parity.Add(new{AimDeltaYawPitchDeg=new[]{dyaw,dpitch},Offset=px is { } q?new[]{q.X,q.Y}:null,OverlayOffset=overlay.LastOffset is { } l?new[]{l.X,l.Y}:null,WpfEqualsRaster=same,Clipped=clipped,ChangedBytes=changed});
    Require(same&&overlay.LastOffset==px&&(px is null?wpf.SequenceEqual(bg):changed>0)&&(dyaw>0==(px?.X>0)||px is null),$"Crosshair at a true aim {dyaw}°/{dpitch}° off: WPF overlay and export raster are bit-identical ({(px is null?"hidden, off-frame":clipped?"clipped at the frame edge":$"offset {px}")})");
   }
   stats["CrosshairParity"]=parity;
   // the recorded aim's pixel in rendered frames (patch matching), and the burnt-in crosshair
   // Rendered projection: the recorded-camera frame A is warped into the smoothed frame B through the renderer's own projection (a pure
   // rotation, same eye) and aligned with B by a sub-pixel shift search over the whole central image. A shift near zero means the rendered
   // pixels obey the mapping that places the true-aim crosshair; A's centre maps to SmoothView.AimNdc. World-only frames: screen-attached
   // effects (native VFX, agent POV states, muzzle sprites) follow the camera, not the world, so they are off for this measurement.
   var projection=new List<object>();var tested=0;string[] worldOnly=["MVM_NATIVE_VFX_OFF","MVM_AGENT_STATES_OFF","MVM_NATIVE_MUZZLES_OFF"];var saved=worldOnly.Select(Environment.GetEnvironmentVariable).ToArray();
   try
   {
    foreach(var k in worldOnly)Environment.SetEnvironmentVariable(k,"1");
    foreach(var (p,t,_) in flicks)
    {
     if(tested>=6)break;var f=w.PovFrame(p,t);if(f.AimCamera is not { } aim||SmoothView.AimNdc(f.Camera,aim,1280,720) is not { } n||n.X*n.X+n.Y*n.Y<.0025)continue;
     var rawFrame=f with{Camera=aim,AimCamera=null};var a=await w.Gpu.CaptureExportFrameAsync(rawFrame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false);var b=await w.Gpu.CaptureExportFrameAsync(f,1280,720,CancellationToken.None,includeFirstPersonOverlay:false);
     var al=Align(a,b,aim,f.Camera,1280,720);var mappedCentre=MapPixel(aim,f.Camera,1280,720,639.5,359.5);var aimPx=(X:640+n.X*640-.5,Y:360-n.Y*360-.5);
     var mapErr=mappedCentre is { } cm?Math.Sqrt(Math.Pow(cm.X-aimPx.X,2)+Math.Pow(cm.Y-aimPx.Y,2)):double.NaN;var shift=Math.Sqrt(al.Sx*al.Sx+al.Sy*al.Sy);
     projection.Add(new{Player=p,match.Players[p].Label,TimeMs=t,AimOffsetPx=new[]{n.X*640,-n.Y*360},AlignmentShiftPx=new[]{al.Sx,al.Sy},MeanAbsDiffAligned=al.Mad,MeanAbsDiffUnwarped=al.MadIdentity,al.Samples,CentreMapErrorPx=mapErr});stats["RenderedProjection"]=projection;
     if(tested<2||shift>.5){SavePng(Bitmap(a,1280,720),Path.Combine(root,$"aim-{tested+1}-{t}-recorded-camera.png"));SavePng(Bitmap(b,1280,720),Path.Combine(root,$"aim-{tested+1}-{t}-smoothed-camera.png"));}
     Require(shift<=.5&&al.Mad<al.MadIdentity*.5&&mapErr<1e-6&&al.Samples>10000,$"Rendered check at {match.Players[p].Label} {t} ms: the recorded-camera frame, warped by the projection, lines up with the smoothed frame to {shift:0.00} px ({al.Samples} samples); the true aim sits {Math.Sqrt(n.X*n.X*640*640+n.Y*n.Y*360*360):0} px off-centre");tested++;
    }
   }
   finally{for(var i=0;i<worldOnly.Length;i++)Environment.SetEnvironmentVariable(worldOnly[i],saved[i]);}
   Require(tested>=4,$"The rendered projection check ran on {tested} flick frames (world only)");
   w.SelectPlayer(fp);w.SeekTo(ft);await Settle();
   await w.RenderStillAsync(false);var still=Png(w.LastRenderPath!);await w.RenderStillAsync(true);var crossed=Png(w.LastRenderPath!);var expected=SmoothView.AimPixels(w.Current!,1280,720)!.Value;var centre=DiffCentre(still.Px,crossed.Px,1280,720);
   var flat=Flat(1280,720,128);var reference=(byte[])flat.Clone();CrosshairRaster.Draw(reference,1280,720,CrosshairStyle.ValorantDefault,expected.X,expected.Y);var want=DiffCentre(flat,reference,1280,720)!.Value;
   Require(centre is { } c&&Math.Abs(c.X-want.X)<=1&&Math.Abs(c.Y-want.Y)<=1&&Math.Abs(want.X-639-expected.X)<=.5&&Math.Abs(want.Y-359-expected.Y)<=.5,$"The still burns the crosshair in at the true aim (changed-pixel centre {centre?.X:0.#},{centre?.Y:0.#}; offset {expected} from the 720p centre)");
   stats["Still"]=new{Offset=new[]{expected.X,expected.Y},Centre=centre is { } cc?new[]{cc.X,cc.Y}:null,Pixels=centre?.N};
   RenderSettings.StillFormat=ExportFormat.Png16;
   await w.RenderStillAsync(false);var deepStill=Png(w.LastRenderPath!);await w.RenderStillAsync(true);var deepCrossed=Png(w.LastRenderPath!);var deepCentre=DiffCentre(deepStill.Px,deepCrossed.Px,1280,720);
   Require(deepCentre is { } dc&&Math.Abs(dc.X-want.X)<=1&&Math.Abs(dc.Y-want.Y)<=1,"The 16-bit still burns the crosshair at the same true aim as the 8-bit still");
   RenderSettings.StillFormat=ExportFormat.Png8;
   var pov=await w.RenderPovAsync(ft-100,ft+100,true);Require(pov is not null,"Player POV render with Smooth View completes");
   using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(pov!,"proof.json"))))
   {
    var e=proof.RootElement;var frames=e.GetProperty("Frames").EnumerateArray().ToArray();var good=frames.All(fr=>{var t=fr.GetProperty("TimeMs").GetInt64();var want=SmoothView.AimPixels(w.PovFrame(fp,t),1280,720);var got=fr.GetProperty("AimOffsetPx");return want is { } x?got.ValueKind==JsonValueKind.Array&&got[0].GetInt32()==x.X&&got[1].GetInt32()==x.Y:got.ValueKind==JsonValueKind.Null;});
    Require(e.GetProperty("SmoothView").GetProperty("Kind").GetString()=="smoothed_presentation_of_recorded_view_angles"&&frames.Length>=2&&good,$"The POV render's proof labels it smoothed and records each frame's true-aim offset ({frames.Length} frames)");
   }
   var again=await w.RenderPovAsync(ft-100,ft+100,true);Require(again is not null&&Directory.GetFiles(pov!,"frame-*.png").Order().Select(File.ReadAllBytes).Zip(Directory.GetFiles(again!,"frame-*.png").Order().Select(File.ReadAllBytes)).All(x=>x.First.SequenceEqual(x.Second)),"Rendering the same smoothed range twice gives byte-identical PNGs (deterministic export)");
   w.Timeline.SetWorkArea(new ReplayWorkArea(ft-60,ft+60),true);var area=await w.RenderSequenceAsync(false,true);Require(area is not null&&File.Exists(Path.Combine(area,"proof.json")),"Work-area Player render (PNG sequence) with Smooth View completes");
   using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(area!,"proof.json"))))Require(proof.RootElement.TryGetProperty("SmoothView",out _)&&proof.RootElement.GetProperty("AimOffsetsPx").GetArrayLength()==proof.RootElement.GetProperty("FrameTimesMs").GetArrayLength(),"Its proof carries the Smooth View label and one aim offset per frame");
   Require(w.SaveProject(),"The project saves");var reopened=CineProjectStore.Read(session.PathName,match.DurationMs).SmoothView;Require(reopened is {Enabled:true,TrueAimCrosshair:true}&&Math.Abs(reopened.Tightness-.4)<1e-9,"Smooth View settings persist in the saved project");
   // screenshots: studio UI with Smooth View, then a review sheet
   // screenshot time: among moderate flicks, the one whose recorded view shows the most scene structure (not a wall close-up)
   var candidates=flicks.Where(x=>x.Px is >=60 and <=200).ToList();var picks=Enumerable.Range(0,Math.Min(10,candidates.Count)).Select(i=>candidates[i*candidates.Count/Math.Min(10,candidates.Count)]).ToList();(int P,long T,double Score) show=(fp,ft,-1);
   foreach(var (p,t,_) in picks){var f=w.PovFrame(p,t);if(f.AimCamera is null)continue;var px=await w.Gpu.CaptureExportFrameAsync(f with{Camera=f.AimCamera,AimCamera=null},640,360,CancellationToken.None,includeFirstPersonOverlay:false);double m=0,m2=0;for(var y=0;y<360;y+=2)for(var x=0;x<640;x+=2){var g=Gray(px,640,x,y);m+=g;m2+=g*g;}m/=57600;var score=Math.Sqrt(Math.Max(0,m2/57600-m*m));if(score>show.Score)show=(p,t,score);}
   stats["Showcase"]=new{Player=show.P,match.Players[show.P].Label,TimeMs=show.T,GreyStd=show.Score};
   w.ProgressOverlay.Hide();w.SelectPlayer(show.P);w.SeekTo(show.T);w.Dispatch(KeyAction.FitTimeline);await Settle();await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-smooth-view.png"));
   // the same frame with Smooth View off (its key), for a before / after pair
   w.Dispatch(KeyAction.ToggleSmoothView);await Settle();Require(w.Current!.AimCamera is null&&w.CrosshairOffset==(0,0),"The showcase frame with Smooth View off is the recorded view with a centred crosshair");await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-smooth-off.png"));w.Dispatch(KeyAction.ToggleSmoothView);await Settle();Require(w.Current!.AimCamera is not null,"and back on");
   await ReviewSheetAsync(root,w,show.P,show.T,match);w.SelectPlayer(fp);w.SeekTo(ft);
   w.SetSmoothViewForChecks(SmoothViewSettings.Default);await Settle();var offPov=await w.RenderPovAsync(ft-50,ft+50,true);
   using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(offPov!,"proof.json"))))Require(!proof.RootElement.TryGetProperty("SmoothView",out _)&&!proof.RootElement.GetProperty("Frames")[0].TryGetProperty("AimOffsetPx",out _),"With Smooth View off the POV proof keeps its previous fields exactly (no Smooth View entries)");
   Require(w.Current==GeneralPovWeapon.ForPresentation(w.ClipForChecks.SeekPov(match,fp,ft,w.PlayerCameraFov)),"With Smooth View off the Player camera is the unchanged recorded presentation");
  }
  finally{w.AbortOpen();}
 }
 // Side-by-side recorded vs smoothed frames (crosshair centred vs at the true aim) and yaw/pitch over +-2.5 s with reset marks.
 static async Task ReviewSheetAsync(string root,StudioWindow w,int player,long t,MatchData match)
 {
  var f=w.PovFrame(player,t);var rawFrame=f with{Camera=f.AimCamera!,AimCamera=null};
  var a=await w.Gpu.CaptureExportFrameAsync(rawFrame,1280,720,CancellationToken.None,includeFirstPersonOverlay:rawFrame.FirstPersonWeapon);CrosshairRaster.Draw(a,1280,720,CrosshairStyle.ValorantDefault);
  var b=await w.Gpu.CaptureExportFrameAsync(f,1280,720,CancellationToken.None,includeFirstPersonOverlay:f.FirstPersonWeapon);if(SmoothView.AimPixels(f,1280,720) is { } o)CrosshairRaster.Draw(b,1280,720,CrosshairStyle.ValorantDefault,o.X,o.Y);
  const int W=1600,H=1060;var v=new DrawingVisual();var ui=new Typeface("Segoe UI");var dpi=1.0;
  FormattedText T(string s,double size,Brush brush)=>new(s,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,ui,size,brush,dpi);
  var raw=new List<(long T,double Yaw,double Pitch)>();var shown=new List<(long T,double Yaw,double Pitch)>();
  var yaw0=(f.AimCamera??f.Camera).Yaw;double Rel(double yaw)=>CameraMath.Wrap(yaw-yaw0);
  for(var x=t-2500;x<=t+2500;x+=5){var fr=w.PovFrame(player,x);if(fr.Pov==PovKind.None)continue;var basis=fr.AimCamera??fr.Camera;raw.Add((x,Rel(basis.Yaw),basis.Pitch));shown.Add((x,Rel(fr.Camera.Yaw),fr.Camera.Pitch));}
  using(var dc=v.RenderOpen())
  {
   dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(24,24,24)),null,new Rect(0,0,W,H));var label=Brushes.Gainsboro;var muted=new SolidColorBrush(Color.FromRgb(150,150,150));
   dc.DrawText(T($"Smooth View · {match.Players[player].Label} · {t/1000d:0.000} s · tightness {w.SmoothSettings.Tightness*100:0}% (σ {w.SmoothSettings.SigmaMs:0} ms) · stabilization {w.SmoothSettings.Stabilization*100:0}%",18,label),new Point(20,14));
   dc.DrawImage(Bitmap(a,1280,720),new Rect(20,50,770,433));dc.DrawImage(Bitmap(b,1280,720),new Rect(810,50,770,433));
   // 4x insets around each crosshair (nearest neighbour)
   void Inset(byte[] px,double cx,double cy,Rect at){var crop=new CroppedBitmap(Bitmap(px,1280,720),new Int32Rect((int)Math.Clamp(cx-24,0,1280-48),(int)Math.Clamp(cy-24,0,720-48),48,48));var g=new DrawingGroup();RenderOptions.SetBitmapScalingMode(g,BitmapScalingMode.NearestNeighbor);g.Children.Add(new ImageDrawing(crop,at));dc.DrawDrawing(g);dc.DrawRectangle(null,new Pen(Brushes.White,1),at);}
   var o2=SmoothView.AimPixels(f,1280,720)??(0,0);Inset(a,640,360,new Rect(30,60,192,192));Inset(b,640+o2.X,360+o2.Y,new Rect(820,60,192,192));
   dc.DrawText(T("Recorded view · crosshair at the centre (the recorded aim)",13,muted),new Point(20,488));dc.DrawText(T("Smooth View · crosshair at the true aim (recorded aim projected into the smoothed view)",13,muted),new Point(810,488));
   void Plot(Rect area,string title,Func<(long T,double Yaw,double Pitch),double> value)
   {
    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(32,32,32)),new Pen(new SolidColorBrush(Color.FromRgb(60,60,60)),1),area);dc.DrawText(T(title,13,label),new Point(area.X+8,area.Y+6));
    var all=raw.Select(value).Concat(shown.Select(value)).ToArray();if(all.Length==0)return;var lo=all.Min();var hi=all.Max();if(hi-lo<1){lo-=.5;hi+=.5;}
    double X(long x)=>area.X+(x-(t-2500))/5000d*area.Width;double Y(double y)=>area.Bottom-8-(y-lo)/(hi-lo)*(area.Height-36);
    dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(120,240,163,48)),1),new Point(X(t),area.Y+24),new Point(X(t),area.Bottom));
    foreach(var sp in w.SmoothForChecks.Spans(player))foreach(var edge in new[]{sp.Start,sp.End})if(edge>t-2500&&edge<t+2500)dc.DrawLine(new Pen(Brushes.IndianRed,1){DashStyle=DashStyles.Dash},new Point(X(edge),area.Y+24),new Point(X(edge),area.Bottom));
    void Line(List<(long T,double Yaw,double Pitch)> series,Brush brush,double width){for(var i=1;i<series.Count;i++)if(series[i].T-series[i-1].T<=5&&Math.Abs(value(series[i])-value(series[i-1]))<90)dc.DrawLine(new Pen(brush,width),new Point(X(series[i-1].T),Y(value(series[i-1]))),new Point(X(series[i].T),Y(value(series[i]))));}
    Line(raw,new SolidColorBrush(Color.FromRgb(200,200,200)),1);Line(shown,new SolidColorBrush(Color.FromRgb(76,194,90)),2);
    dc.DrawText(T($"{hi:0.#}°",11,muted),new Point(area.Right-60,area.Y+22));dc.DrawText(T($"{lo:0.#}°",11,muted),new Point(area.Right-60,area.Bottom-22));
   }
    Plot(new Rect(20,515,1560,250),"Yaw relative to this frame's recorded yaw (degrees) · grey = recorded · green = Smooth View · orange = this frame · red dashed = reset (span end)",x=>x.Yaw);
   Plot(new Rect(20,780,1560,250),"Pitch (degrees)",x=>x.Pitch);
   dc.DrawText(T(SmoothView.Note,11,muted),new Point(20,1036));
  }
  var bmp=new RenderTargetBitmap(W,H,96,96,PixelFormats.Pbgra32);bmp.Render(v);SavePng(bmp,Path.Combine(root,"smooth-view-review.png"));
 }
}
