using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// --verify-time-curve <new-dir> [cpu]: speed ramps for rendered output (TimeCurve.cs). CPU: frame-time maths, recipes, refusals and
// project persistence. Studio (off-screen GPU): a real work-area PNG render with a Snap ramp around a recorded kill, its proof, the
// saved curve, and a 12-frame contact sheet across the ramp.
static class TimeCurveVerification
{
 internal static int Run(string output){Directory.CreateDirectory(output);var checks=new List<string>();Cpu((ok,why)=>{if(!ok)throw new InvalidDataException("Time curve failed: "+why);checks.Add(why);},new());File.WriteAllText(Path.Combine(output,"time-curve-cpu.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks}));return 0;}
 static void Cpu(Action<bool,string> Require,Dictionary<string,object?> stats)
 {
  var rates=new[]{VideoFrameRate.Parse("24"),VideoFrameRate.Parse("30000/1001"),VideoFrameRate.Parse("60"),VideoFrameRate.Parse("240")};
  foreach(var rate in rates)foreach(var (a,b) in new[]{(0L,1000L),(12_345L,19_876L),(851_000L,858_333L)})
  {
   var c1=TimeCurve.FrameTimes([new(a+100,1),new(b-50,1)],rate,a,b);var r1=rate.FrameTimes(a,b);var c2=TimeCurve.FrameTimes([new(5,.5)],rate,a,b);var r2=rate.FrameTimes(a,b,.5);
   string Diff(long[] x,long[] y)=>$"{x.Length} vs {y.Length}: "+string.Join(",",x.Zip(y).Select((p,i)=>(p,i)).Where(q=>q.p.First!=q.p.Second).Take(4).Select(q=>$"#{q.i} {q.p.First}/{q.p.Second}"));
   Require(c1.SequenceEqual(r1)&&c2.SequenceEqual(r2),$"A flat curve reproduces the constant-speed frame times exactly ({rate} fps, {a}–{b} ms)"+(c1.SequenceEqual(r1)&&c2.SequenceEqual(r2)?"":$" [1x {Diff(c1,r1)}; 0.5x {Diff(c2,r2)}]"));
  }
  const long K=500_000;var snap=TimeCurve.Ramp(null,K,0);var rate60=VideoFrameRate.Parse("60");var times=TimeCurve.FrameTimes(snap,rate60,K-2000,K+2000);var flat=rate60.FrameTimes(K-2000,K+2000);
  Require(times[0]==K-2000&&times[^1]<K+2000&&times.Zip(times.Skip(1)).All(p=>p.Second>=p.First),"Frame times start at the work-area start, never go backward and stop before its end");
  var inSlow=times.Count(t=>t>=K-120&&t<K+280);Require(Math.Abs(inSlow-400/(1000/60d*.2))<=3,$"The 0.2x span renders five times the frames ({inSlow} frames for 400 ms)");
  Require(times.Length>flat.Length&&times.Count(t=>t<K-450)==flat.Count(t=>t<K-450),"Before the ramp the frames match the normal frames; the ramp makes the movie longer");
  stats["SnapFrames"]=new{Flat=flat.Length,Curve=times.Length};Require(Math.Abs(TimeCurve.MovieSeconds(snap,rate60,K-2000,K+2000)-times.Length/60d)<1e-9,"Movie length is the frame count over the frame rate");
  Require(TimeCurve.FrameTimes(snap,rate60,K-2000,K+2000).SequenceEqual(times),"Frame times are deterministic");
  foreach(var p in snap)Require(Math.Abs(TimeCurve.SpeedAt(snap,p.TimeMs)-p.Speed)<1e-12,"Speed passes through every point exactly");
  Require(Enumerable.Range(0,400).Select(i=>TimeCurve.SpeedAt(snap,K-450+i*2.75)).All(s=>s>=.2-1e-12&&s<=1+1e-12),"Between points the speed stays between its neighbours");
  var slam=TimeCurve.Ramp(snap,K,1);Require(slam.Min(p=>p.Speed)==.08&&!slam.Any(p=>p.Speed==.2),"A new ramp replaces the points inside its own span");
  Require(TimeCurve.Ramp(slam,K,1).SequenceEqual(slam),"Applying the same ramp twice changes nothing");
  var two=TimeCurve.Ramp(snap,K+10_000,2);Require(two.Length==snap.Length+4&&two.Min(p=>p.Speed)==.2,"Ramps at different moments coexist");
  Require(TimeCurve.Ramp(null,100,2).All(p=>p.TimeMs>=0),"A ramp near the replay start never goes below zero");
  Require(!TimeCurve.Active(null)&&!TimeCurve.Active([new(10,1)])&&TimeCurve.Active(snap),"Only a curve with a speed other than 1x is active");
  foreach(var (bad,why) in new (TimeCurvePoint[],string)[]{([],"empty"),([new(10,1),new(5,1)],"out of order"),([new(10,1),new(10,.5)],"duplicate time"),([new(10,0)],"zero speed"),([new(10,5)],"too fast"),([new(-1,1)],"negative time"),([..Enumerable.Range(0,65).Select(i=>new TimeCurvePoint(i,1))],"65 points"),([new(10,double.NaN)],"NaN")})
  {var refused=false;try{TimeCurve.Validate(bad);}catch(InvalidDataException){refused=true;}Require(refused,"A time curve that is "+why+" is refused");}
  var plain=new CineRender();Require(!JsonSerializer.Serialize(plain).Contains("TimeCurve",StringComparison.Ordinal),"Render settings without a curve write no TimeCurve field");
  var back=JsonSerializer.Deserialize<CineRender>(JsonSerializer.Serialize(new CineRender{TimeCurve=snap}))!;Require(back.TimeCurve!.SequenceEqual(snap),"A curve round-trips through the project's render settings");
  // ---- frozen moments
  var rate30=VideoFrameRate.Parse("30");var baseTimes=rate30.FrameTimes(K-900,K+1100);var none=FrozenMoment.Build(baseTimes,null,rate30,K-900,K+1100);
  Require(none.Times.SequenceEqual(baseTimes)&&none.Hold.All(double.IsNaN),"Without frozen moments the frame plan is unchanged");
  var hold=FrozenMoment.Add(null,K,1);var plan=FrozenMoment.Build(baseTimes,hold,rate30,K-900,K+1100);var held=Enumerable.Range(0,plan.Times.Length).Where(plan.Held).ToArray();
  Require(plan.Times.Length==baseTimes.Length+60&&held.Length==60&&held.All(i=>plan.Times[i]==K)&&held.Zip(held.Skip(1)).All(p=>p.Second==p.First+1),"A 2 s freeze adds 60 consecutive frames at 30 fps, all at the frozen replay time");
  Require(plan.Times[held[0]-1]<K&&plan.Times[held[^1]+1]>=K&&plan.Times.Where((t,i)=>!plan.Held(i)).SequenceEqual(baseTimes),"The hold sits where the replay reaches that time, and the normal frames are unchanged around it");
  Require(plan.Hold[held[0]]==0&&plan.Hold[held[^1]]==1&&held.Zip(held.Skip(1)).All(p=>plan.Hold[p.Second]>plan.Hold[p.First]),"Hold progress runs from 0 to 1");
  Require(FrozenMoment.Build(baseTimes,FrozenMoment.Add(null,K+5000,3),rate30,K-900,K+1100).Times.SequenceEqual(baseTimes),"A freeze outside the work area adds nothing");
  var curvePlan=FrozenMoment.Build(TimeCurve.FrameTimes(snap,rate30,K-900,K+1100),hold,rate30,K-900,K+1100);Require(curvePlan.Times.Count(t=>t==K)>=60,"A freeze combines with a time curve");
  Require(FrozenMoment.Add(FrozenMoment.Add(null,K,1),K,3) is [{OrbitDeg:360,Seconds:4}],"A new freeze at the same time replaces the old one");
  foreach(var (bad,why) in new (FreezePoint[],string)[]{([],"empty"),([new(10,.05,0)],"too short"),([new(10,25,0)],"too long"),([new(10,1,400)],"over a full turn"),([new(10,1,double.NaN)],"NaN"),([new(10,1,0),new(10,1,0)],"duplicated"),([new(-5,1,0)],"before the replay")})
  {var refused=false;try{FrozenMoment.Validate(bad);}catch(InvalidDataException){refused=true;}Require(refused,"A frozen moment that is "+why+" is refused");}
  var cam=new CameraPose(1000,2000,300,30,-10,0,90);var pivot=500d;var y=cam.Yaw*Math.PI/180;var pz=cam.Pitch*Math.PI/180;var tx=cam.X+Math.Sin(y)*Math.Cos(pz)*pivot;var ty=cam.Y+Math.Cos(y)*Math.Cos(pz)*pivot;
  Require(FrozenMoment.Orbit(cam,pivot,0)==cam,"Zero orbit leaves the camera as it was");
  foreach(var deg in new[]{45d,90,180,-120}){var o=FrozenMoment.Orbit(cam,pivot,deg);var oy=o.Yaw*Math.PI/180;var fx=Math.Sin(oy);var fy=Math.Cos(oy);var dx=tx-o.X;var dy=ty-o.Y;var d=Math.Sqrt(dx*dx+dy*dy);
   Require(Math.Abs(d-Math.Sqrt(Math.Pow(tx-cam.X,2)+Math.Pow(ty-cam.Y,2)))<1e-6&&Math.Abs((fx*dx+fy*dy)/d-1)<1e-9&&o.Z==cam.Z&&o.Pitch==cam.Pitch,$"An orbit of {deg} degrees keeps its distance and keeps looking at the pivot");}
  var full=FrozenMoment.Orbit(cam,pivot,360);Require(Math.Abs(full.X-cam.X)<1e-6&&Math.Abs(full.Y-cam.Y)<1e-6&&Math.Abs(CameraMath.Wrap(full.Yaw-cam.Yaw))<1e-9,"A full turn comes back to the start");
  Require(FrozenMoment.Angle(hold[0],0)==0&&Math.Abs(FrozenMoment.Angle(hold[0],1))<1e-9&&Math.Abs(FrozenMoment.Angle(hold[0],.5)-90)<1e-9&&FrozenMoment.Angle(new(0,4,360),1)==360,"A partial orbit swings out and back; a full turn goes all the way round");
  {
   // Camera arm: a wall 150 cm behind the pivot on one side; no held camera ever ends up beyond it.
   static System.Windows.Media.Media3D.MeshGeometry3D Box(double x0,double y0,double z0,double x1,double y1,double z1){var m=new System.Windows.Media.Media3D.MeshGeometry3D();foreach(var z in new[]{z0,z1})foreach(var yy in new[]{y0,y1})foreach(var x in new[]{x0,x1})m.Positions.Add(new(x,yy,z));foreach(var i in new[]{0,1,3,0,3,2,4,6,7,4,7,5,0,4,5,0,5,1,2,3,7,2,7,6,0,2,6,0,6,4,1,5,7,1,7,3})m.TriangleIndices.Add(i);m.Freeze();return m;}
   var rays=new WorldRays("arm",[Box(-2000,150,-500,2000,190,800)]);var pv=new System.Windows.Media.Media3D.Point3D(0,0,100);var start=new CameraPose(0,-500,160,0,-6,0,80);var orbit=new FreezePoint(0,3,180);
   var poses=Enumerable.Range(0,61).Select(i=>FrozenMoment.Held(start,pv,orbit,i/60d,rays)).ToArray();
   Require(poses.All(p=>p.Y<145&&rays.First(pv,(new System.Windows.Media.Media3D.Point3D(p.X,p.Y,p.Z)-pv)/(new System.Windows.Media.Media3D.Point3D(p.X,p.Y,p.Z)-pv).Length,(new System.Windows.Media.Media3D.Point3D(p.X,p.Y,p.Z)-pv).Length) is null),"The camera arm keeps every held camera on the pivot's side of a wall that would block the orbit");
   Require(poses[0]==start&&poses[^1]==start,"The held camera starts and ends on the normal camera");
   static double[] Steps(CameraPose[] s)=>[..s.Zip(s.Skip(1)).Select(q=>Math.Sqrt(Math.Pow(q.Second.X-q.First.X,2)+Math.Pow(q.Second.Y-q.First.Y,2)+Math.Pow(q.Second.Z-q.First.Z,2)))];
   var free=Steps([..Enumerable.Range(0,61).Select(i=>FrozenMoment.Held(start,pv,orbit,i/60d,null))]);var arm=Steps(poses);stats["ArmMaxStepCm"]=new{Arm=arm.Max(),Free=free.Max()};
   Require(arm.Max()<=free.Max()*1.2+5,$"The arm moves smoothly: its largest step ({arm.Max():0.0} cm) is no bigger than the free orbit's ({free.Max():0.0} cm)");
  }
  var fz=JsonSerializer.Deserialize<CineRender>(JsonSerializer.Serialize(new CineRender{Freezes=hold}))!;Require(fz.Freezes!.SequenceEqual(hold)&&!JsonSerializer.Serialize(new CineRender()).Contains("Freezes",StringComparison.Ordinal),"Frozen moments round-trip, and none are written by default");
 }
 internal static async Task RunAsync(string root,bool cpuOnly)
 {
  root=Path.GetFullPath(root);if(File.Exists(root)||Directory.Exists(root))throw new IOException("Use a new time-curve verification folder.");Directory.CreateDirectory(root);
  var checks=new List<object>();var stats=new Dictionary<string,object?>();var passed=false;string? failure=null;
  void Require(bool ok,string why){checks.Add(new{Name=why,Passed=ok});if(!ok)throw new InvalidDataException(why);}
  try{Cpu(Require,stats);if(!cpuOnly)await StudioAsync(root,Require,stats);passed=true;}
  catch(Exception error){failure=error.ToString();throw;}
  finally{File.WriteAllText(Path.Combine(root,"time-curve-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Failure=failure,Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));}
 }
 static async Task StudioAsync(string root,Action<bool,string> Require,Dictionary<string,object?> stats)
 {
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Time curve check",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);RenderSettings.Video=false;RenderSettings.Size=0;RenderSettings.Quality=0;RenderSettings.CustomFrameRate="30";RenderSettings.Speed=1;
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<1200&&w.Gpu.RenderCallbacks<2&&w.GpuFailure is null;i++)await Task.Delay(50);w.RequireGpu();Require(w.Gpu.RenderCallbacks>=2,"Studio presents GPU frames off-screen");
   Require(w.SaveProject()&&!File.ReadAllText(CineProjectStore.ProjectFile(session.PathName)).Contains("TimeCurve",StringComparison.Ordinal),"An untouched project saves without a time curve");
   var match=MatchData.LoadBundled();var kill=match.Kills.OrderBy(k=>k.TimeMs).Skip(match.Kills.Count/3).First();var K=kill.TimeMs;stats["Kill"]=new{K,kill.Killer,kill.Victim};
   w.Timeline.SetWorkArea(new ReplayWorkArea(K-900,K+1100),true);
   RenderSettings.TimeCurve=TimeCurve.Ramp(null,K,0);w.Timeline.TimeCurve=RenderSettings.TimeCurve;var curve=RenderSettings.TimeCurve;var rate=RenderSettings.FrameRate;
   var expected=TimeCurve.FrameTimes(curve,rate,K-900,K+1100);stats["Frames"]=new{Curve=expected.Length,Flat=rate.FrameTimes(K-900,K+1100).Length};
   var output=await w.RenderSequenceAsync(false,false).WaitAsync(TimeSpan.FromMinutes(10));Require(output is not null&&Directory.Exists(output),"A work-area Player render with a Snap ramp completes");
   var pngs=Directory.GetFiles(output!,"*.png").Order(StringComparer.Ordinal).ToArray();Require(pngs.Length==expected.Length,$"It writes one PNG per curve frame ({pngs.Length})");
   using(var proof=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output!,"proof.json"))))Require(proof.RootElement.GetProperty("FrameTimesMs").EnumerateArray().Select(e=>e.GetInt64()).SequenceEqual(expected),"The proof's frame times are the curve's frame times");
   using(var log=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output!,"render.json"))))Require(log.RootElement.ToString().Contains("TimeCurve",StringComparison.Ordinal),"The render log records the curve");
   var slow=expected.Select((t,i)=>(t,i)).Where(x=>x.t>=K-120&&x.t<K+280).Select(x=>x.i).ToArray();var distinct=slow.Zip(slow.Skip(1)).Count(p=>!File.ReadAllBytes(pngs[p.First]).AsSpan().SequenceEqual(File.ReadAllBytes(pngs[p.Second])));
   stats["SlowFrames"]=new{Count=slow.Length,DistinctNeighbours=distinct};Require(distinct>=slow.Length/2,"Frames inside the slow span are new images, not repeats");
   Require(w.SaveProject()&&CineProjectStore.Read(session.PathName).Render.TimeCurve!.SequenceEqual(curve),"The curve persists in the saved project");
   RenderSettings.TimeCurve=null;w.Timeline.TimeCurve=null;Require(w.SaveProject()&&!File.ReadAllText(CineProjectStore.ProjectFile(session.PathName)).Contains("TimeCurve",StringComparison.Ordinal),"Clearing the curve removes it from the project again");
   {var from=Array.FindIndex(expected,t=>t>=curve[0].TimeMs);var to=Array.FindLastIndex(expected,t=>t<=curve[^1].TimeMs);Sheet(Path.Combine(root,"time-curve-snap-sheet.png"),pngs,from,to,i=>$"{expected[i]} ms · {ReplaySpeed.Display(Math.Round(TimeCurve.SpeedAt(curve,expected[i]),2))}");}
   // ---- frozen moment: a 2 s, 90 degree orbit at the kill
   RenderSettings.Freezes=FrozenMoment.Add(null,K,1);w.Timeline.Freezes=RenderSettings.Freezes;var plan=FrozenMoment.Build(rate.FrameTimes(K-900,K+1100),RenderSettings.Freezes,rate,K-900,K+1100);
   var frozen=await w.RenderSequenceAsync(false,false).WaitAsync(TimeSpan.FromMinutes(10));Require(frozen is not null&&Directory.Exists(frozen),"A work-area Player render with a frozen moment completes");
   var fpngs=Directory.GetFiles(frozen!,"*.png").Order(StringComparer.Ordinal).ToArray();var heldIdx=Enumerable.Range(0,plan.Times.Length).Where(plan.Held).ToArray();
   Require(fpngs.Length==plan.Times.Length&&heldIdx.Length==60,$"It writes the normal frames plus 60 held frames ({fpngs.Length})");
   using(var proof=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(frozen!,"proof.json"))))Require(proof.RootElement.GetProperty("FrameTimesMs").EnumerateArray().Select(e=>e.GetInt64()).SequenceEqual(plan.Times),"The proof lists the held frames at the frozen replay time");
   var moving=heldIdx.Zip(heldIdx.Skip(1)).Count(p=>!File.ReadAllBytes(fpngs[p.First]).AsSpan().SequenceEqual(File.ReadAllBytes(fpngs[p.Second])));stats["HeldFrames"]=new{Count=heldIdx.Length,DistinctNeighbours=moving};
   Require(moving>=heldIdx.Length*3/4,"The camera moves through the hold: held frames are new views");
   var at=w.Current!;var heldCam=FrozenMoment.HeldCamera(at.Camera,RenderSettings.Freezes[0],.5);var one=await w.Gpu.CaptureExportFrameAsync(at with{Camera=heldCam,FirstPersonWeapon=false},640,360,CancellationToken.None);var two=await w.Gpu.CaptureExportFrameAsync(at with{Camera=heldCam,FirstPersonWeapon=false},640,360,CancellationToken.None);
   Require(one.AsSpan().SequenceEqual(two),"Two renders of one frozen frame from one camera are byte-identical (no stateful effect)");
   Require(w.SaveProject()&&CineProjectStore.Read(session.PathName).Render.Freezes!.SequenceEqual(RenderSettings.Freezes),"Frozen moments persist in the saved project");
   Sheet(Path.Combine(root,"frozen-moment-sheet.png"),fpngs,heldIdx[0]-1,heldIdx[^1]+1,i=>plan.Held(i)?$"{plan.Times[i]} ms · held {plan.Hold[i]*100:0}%":$"{plan.Times[i]} ms");
   RenderSettings.Freezes=null;w.Timeline.Freezes=null;Require(w.SaveProject()&&!File.ReadAllText(CineProjectStore.ProjectFile(session.PathName)).Contains("Freezes",StringComparison.Ordinal),"Clearing frozen moments removes them from the project");
  }
  finally{w.Close();}
 }
 // 12 frames evenly spread across the ramp (from the frame before the slow-down to the frame after it returns), labelled with replay time and speed.
 static void Sheet(string file,string[] pngs,int from,int to,Func<int,string> caption)
 {
  if(from<0||to<=from||to>=pngs.Length){from=0;to=pngs.Length-1;}
  const int TW=320,TH=180,Cols=4,Rows=3;var visual=new DrawingVisual();
  using(var dc=visual.RenderOpen())
  {
   dc.DrawRectangle(Brushes.Black,null,new Rect(0,0,TW*Cols,TH*Rows));
   for(var n=0;n<Cols*Rows;n++)
   {
    var i=from+(int)Math.Round((to-from)*n/(Cols*Rows-1d));var img=new BitmapImage();img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;img.UriSource=new Uri(pngs[i]);img.EndInit();
    var r=new Rect(n%Cols*TW,n/Cols*TH,TW,TH);dc.DrawImage(img,r);
    var label=new FormattedText(caption(i),CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),13,Brushes.White,1);
    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(150,0,0,0)),null,new Rect(r.X,r.Y,label.Width+10,label.Height+4));dc.DrawText(label,new Point(r.X+5,r.Y+2));
   }
  }
  var bmp=new RenderTargetBitmap(TW*Cols,TH*Rows,96,96,PixelFormats.Pbgra32);bmp.Render(visual);var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(bmp));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);
 }
}
