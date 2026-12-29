using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;

namespace ValorantMvm;

// --measure-freecam <new.json> [replay-ms]: opens the Studio off-screen at 1920x1080 on the bundled replay, holds Move forward through the
// real presentation timer for 4 s per case (Solid/Lit, paused/playing) and reports presented frames per second, frame gaps, fly ticks and
// where UI-thread time goes per tick. Measurement only.
static class FreecamMeasure
{
 // Per-tick UI-thread accumulators, filled by StudioWindow only while a measurement runs.
 internal static int TextureUploads,PoseMisses,WeaponLoads,MaterialBuilds;internal static double TextureMs,GlobalsMs,WeaponModelMs,WeaponPartsMs,MaterialMs;
 internal static bool Active;internal static int Ticks;internal static double FlyMs,TagsMs,ReadoutsMs,LookMs,TraceMs,PoseMs;
 internal static void Reset(){Ticks=0;FlyMs=TagsMs=ReadoutsMs=LookMs=TraceMs=PoseMs=0;Sections.Clear();lapClock.Restart();}
 // Frame-section CPU submission time: each Lap adds the time since the previous Lap on this thread to its name.
 internal static readonly Dictionary<string,double> Sections=[];static readonly Stopwatch lapClock=new();
 internal static void Lap(string name){if(!Active)return;var t=lapClock.Elapsed.TotalMilliseconds;lapClock.Restart();Sections[name]=Sections.GetValueOrDefault(name)+t;}
 public static async Task RunAsync(string output,long timeMs)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Measurement output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  var root=output+".sandbox";var store=new CineProjectStore(Path.Combine(root,"Projects"),Path.Combine(root,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(root,"keybinds");
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Freecam measure",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1920;w.Height=1080;w.Show();
  var cases=new List<object>();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SeekTo(timeMs);await Task.Delay(1500);
   foreach(var (mode,play) in new[]{(ViewportDisplayMode.Solid,false),(ViewportDisplayMode.Solid,true),(ViewportDisplayMode.Lit,false),(ViewportDisplayMode.Lit,true)})
   {
    w.SetViewportMode(mode);w.SeekTo(timeMs);await Task.Delay(800);
    var gaps=new List<double>();var cpu=new List<double>();var gpuMs=new List<double>();var last=-1.0;var clock=Stopwatch.StartNew();var renders0=w.Gpu.RenderCallbacks;
    void OnRendering(object? s,EventArgs e){var now=clock.Elapsed.TotalMilliseconds;if(w.Gpu.RenderCallbacks!=renders0){if(last>=0)gaps.Add(now-last);last=now;renders0=w.Gpu.RenderCallbacks;cpu.Add(w.Gpu.LastCpuDrawSubmissionMs);if(w.Gpu.LastGpuFrameMs>0)gpuMs.Add(w.Gpu.LastGpuFrameMs);}}
    Reset();Active=true;var startRenders=w.Gpu.RenderCallbacks;var z=w.FreePose;
    System.Windows.Media.CompositionTarget.Rendering+=OnRendering;
    if(play&&!w.IsPlaying)w.TogglePlay();w.HeldForChecks=a=>a==KeyAction.MoveForward;w.StartFly();clock.Restart();
    await Task.Delay(4000);var seconds=clock.Elapsed.TotalSeconds;
    System.Windows.Media.CompositionTarget.Rendering-=OnRendering;Active=false;w.HeldForChecks=_=>false;w.FlyStep(.05);w.HeldForChecks=null;w.StopFly();if(w.IsPlaying)w.TogglePlay();
    double Med(List<double> v)=>v.Count==0?0:Math.Round(v.Order().ElementAt(v.Count/2),2);double P95(List<double> v)=>v.Count==0?0:Math.Round(v.Order().ElementAt(Math.Min(v.Count-1,(int)(v.Count*.95))),2);
    var moved=Math.Sqrt(Math.Pow(w.FreePose.X-z.X,2)+Math.Pow(w.FreePose.Y-z.Y,2)+Math.Pow(w.FreePose.Z-z.Z,2));
    cases.Add(new{Mode=mode.ToString(),Playing=play,Seconds=Math.Round(seconds,2),FramesPerSecond=Math.Round((w.Gpu.RenderCallbacks-startRenders)/seconds,1),FlyTicksPerSecond=Math.Round(Ticks/seconds,1),
     MedianFrameGapMs=Med(gaps),P95FrameGapMs=P95(gaps),MaxFrameGapMs=gaps.Count==0?0:Math.Round(gaps.Max(),1),MedianCpuDrawMs=Med(cpu),MedianGpuFrameMs=Med(gpuMs),P95GpuFrameMs=P95(gpuMs),MovedCm=Math.Round(moved),
     FrameSectionMs=Sections.Where(k=>k.Key!="before-world-draw").ToDictionary(k=>k.Key,k=>Math.Round(k.Value/Math.Max(1,w.Gpu.RenderCallbacks-startRenders),3)),PerTickMs=Ticks==0?null:new{Fly=Math.Round(FlyMs/Ticks,3),Pose=Math.Round(PoseMs/Ticks,3),Tags=Math.Round(TagsMs/Ticks,3),Readouts=Math.Round(ReadoutsMs/Ticks,3),LookPreview=Math.Round(LookMs/Ticks,3),ViewportTrace=Math.Round(TraceMs/Ticks,3)}});
    await Task.Delay(500);
   }
  }
  finally{Active=false;w.Close();}
  File.WriteAllText(output,JsonSerializer.Serialize(new{TimeMs=timeMs,Gpu=w.Gpu.GpuName,Width=1920,Height=1080,Cases=cases},new JsonSerializerOptions{WriteIndented=true}));
 }
 // --measure-freecam-input <new.json> [replay-ms]: the real keyboard path. Key down/up events for W are queued at Input priority from a
 // background clock (as Windows delivers them) in a press 1.2 s / release 0.6 s pattern for 16 s per case. Reports each event's queue
 // latency, how far and how long the camera keeps moving after each release, every frame gap over 100 ms with the GC collections and
 // pause time inside it, and every dispatcher operation over 50 ms by method. Measurement only.
 public static async Task RunInputAsync(string output,long timeMs)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Measurement output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  var root=output+".sandbox";var store=new CineProjectStore(Path.Combine(root,"Projects"),Path.Combine(root,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(root,"keybinds");
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Freecam input measure",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1920;w.Height=1080;w.Show();
  var cases=new List<object>();var dispatcher=w.Dispatcher;var clock=Stopwatch.StartNew();double warmSeconds=0;var warmCount=0;
  var methodField=typeof(System.Windows.Threading.DispatcherOperation).GetField("_method",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
  var started=new Dictionary<System.Windows.Threading.DispatcherOperation,double>();double caseStart=0;var slowOps=new List<object>();
  void OpStarted(object? s,System.Windows.Threading.DispatcherHookEventArgs e){started[e.Operation]=clock.Elapsed.TotalMilliseconds;}
  void OpCompleted(object? s,System.Windows.Threading.DispatcherHookEventArgs e)
  {
   if(!started.Remove(e.Operation,out var t0))return;var ms=clock.Elapsed.TotalMilliseconds-t0;if(ms<50||slowOps.Count>400)return;
   var d=methodField?.GetValue(e.Operation) as Delegate;slowOps.Add(new{AtMs=Math.Round(t0-caseStart),Ms=Math.Round(ms,1),e.Operation.Priority,Method=d is null?"?":d.Method.DeclaringType?.Name+"."+d.Method.Name});
  }
  KeyEventArgs Key(System.Windows.Input.Key k,bool down)=>new(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w)!,0,k){RoutedEvent=down?Keyboard.PreviewKeyDownEvent:Keyboard.PreviewKeyUpEvent};
  var physical=new HashSet<System.Windows.Input.Key>();StudioWindow.PhysicalKeyForChecks=k=>{lock(physical)return physical.Contains(k);};
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SeekTo(timeMs);await Task.Delay(1500);
   // Idle warm-up, as after opening a project: wait until the weapon cosmetics and their materials are ready (bounded).
   var warm=Stopwatch.StartNew();while(!w.PrewarmComplete&&warm.Elapsed.TotalSeconds<90&&Environment.GetEnvironmentVariable("MVM_PREWARM_OFF")!="1")await Task.Delay(100);
   warmSeconds=warm.Elapsed.TotalSeconds;warmCount=w.Gpu.PlayerSource?.PrewarmedWeaponCount??0;
   dispatcher.Hooks.OperationStarted+=OpStarted;dispatcher.Hooks.OperationCompleted+=OpCompleted;
   foreach(var (mode,play) in new[]{(ViewportDisplayMode.Lit,true),(ViewportDisplayMode.Lit,false),(ViewportDisplayMode.Solid,true)})
   {
    w.SetViewportMode(mode);w.SeekTo(timeMs);if(play&&!w.IsPlaying)w.TogglePlay();await Task.Delay(1000);
    slowOps.Clear();caseStart=clock.Elapsed.TotalMilliseconds;var t0=clock.Elapsed.TotalMilliseconds;var hitches=new List<object>();var gaps=new List<double>();double last=-1;var g0=GC.CollectionCount(0);var g1=GC.CollectionCount(1);var g2=GC.CollectionCount(2);var pause0=GC.GetTotalPauseDuration();
    int fg0=g0,fg1=g1,fg2=g2;var fpause=pause0;var renders=w.Gpu.RenderCallbacks;var poses=new List<(double T,CameraPose P)>();Reset();Active=true;var prevSections=new Dictionary<string,double>();var prevFly=0.0;int prevTex=TextureUploads,prevMiss=PoseMisses,prevWeapons=WeaponLoads,prevMats=MaterialBuilds;double prevTexMs=TextureMs,prevGlobals=GlobalsMs,prevWModel=WeaponModelMs,prevWParts=WeaponPartsMs,prevMatMs=MaterialMs;
    void OnRendering(object? s,EventArgs e)
    {
     var now=clock.Elapsed.TotalMilliseconds;poses.Add((now,w.FreePose));if(w.Gpu.RenderCallbacks==renders)return;renders=w.Gpu.RenderCallbacks;
     var frameSections=Sections.Select(k=>(k.Key,V:k.Value-prevSections.GetValueOrDefault(k.Key))).Where(k=>k.V>20).OrderByDescending(k=>k.V).Select(k=>k.Key+"="+Math.Round(k.V)).ToArray();prevSections=new(Sections);var flyDelta=FlyMs-prevFly;prevFly=FlyMs;
     if(last>=0){var gap=now-last;gaps.Add(gap);if(gap>100&&hitches.Count<200)hitches.Add(new{AtMs=Math.Round(now-t0),GapMs=Math.Round(gap,1),CpuDrawMs=Math.Round(w.Gpu.LastCpuDrawSubmissionMs,1),GpuMs=Math.Round(w.Gpu.LastGpuFrameMs,1),FlyMs=Math.Round(flyDelta,1),Sections=frameSections,Textures=TextureUploads-prevTex,TextureMs=Math.Round(TextureMs-prevTexMs,1),PoseMisses=PoseMisses-prevMiss,GlobalsMs=Math.Round(GlobalsMs-prevGlobals,1),WeaponLoads=WeaponLoads-prevWeapons,WeaponModelMs=Math.Round(WeaponModelMs-prevWModel,1),WeaponPartsMs=Math.Round(WeaponPartsMs-prevWParts,1),Materials=MaterialBuilds-prevMats,MaterialMs=Math.Round(MaterialMs-prevMatMs,1),Gen0=GC.CollectionCount(0)-fg0,Gen1=GC.CollectionCount(1)-fg1,Gen2=GC.CollectionCount(2)-fg2,GcPauseMs=Math.Round((GC.GetTotalPauseDuration()-fpause).TotalMilliseconds,1)});}
     prevTex=TextureUploads;prevTexMs=TextureMs;prevMiss=PoseMisses;prevGlobals=GlobalsMs;prevWeapons=WeaponLoads;prevWModel=WeaponModelMs;prevWParts=WeaponPartsMs;prevMats=MaterialBuilds;prevMatMs=MaterialMs;last=now;fg0=GC.CollectionCount(0);fg1=GC.CollectionCount(1);fg2=GC.CollectionCount(2);fpause=GC.GetTotalPauseDuration();
    }
    System.Windows.Media.CompositionTarget.Rendering+=OnRendering;
    var events=new List<(string Kind,double Queued,double Ran)>();var lockObj=new object();t0=clock.Elapsed.TotalMilliseconds;
    // Background clock: queue key events at Input priority on schedule, regardless of how busy the UI thread is.
    var schedule=new List<(double At,bool Down)>();for(double t=500;t<16000;t+=1800){schedule.Add((t,true));schedule.Add((t+1200,false));}
    var pump=Task.Run(async()=>
    {
     foreach(var (at,down) in schedule)
     {
      var wait=t0+at-clock.Elapsed.TotalMilliseconds;if(wait>0)await Task.Delay(TimeSpan.FromMilliseconds(wait));var queued=clock.Elapsed.TotalMilliseconds;
      // The physical key changes now; its message reaches the UI thread whenever the dispatcher gets to it.
      lock(physical){if(down)physical.Add(System.Windows.Input.Key.W);else physical.Remove(System.Windows.Input.Key.W);}
      _=dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,new Action(()=>{var ran=clock.Elapsed.TotalMilliseconds;w.RaiseEvent(Key(System.Windows.Input.Key.W,down));lock(lockObj)events.Add((down?"down":"up",queued,ran));}));
     }
    });
    await pump;await Task.Delay(1500);
    System.Windows.Media.CompositionTarget.Rendering-=OnRendering;Active=false;w.StopFly();if(w.IsPlaying)w.TogglePlay();
    // After each release: how long the camera kept changing (pose differs between consecutive frames) and how far it went from the queued release.
    var releases=new List<object>();
    foreach(var up in events.Where(e=>e.Kind=="up"))
    {
     var after=poses.Where(p=>p.T>=up.Queued).ToList();if(after.Count<2)continue;var start=after[0].P;double stopAt=after[0].T;
     for(var i=1;i<after.Count;i++){var a=after[i-1].P;var b=after[i].P;if(Math.Abs(a.X-b.X)+Math.Abs(a.Y-b.Y)+Math.Abs(a.Z-b.Z)>.01)stopAt=after[i].T;else if(after[i].T-stopAt>300)break;}
     var end=after.LastOrDefault(p=>p.T<=stopAt).P;var dist=Math.Sqrt(Math.Pow(end.X-start.X,2)+Math.Pow(end.Y-start.Y,2)+Math.Pow(end.Z-start.Z,2));
     releases.Add(new{QueuedMs=Math.Round(up.Queued-t0),HandledAfterMs=Math.Round(up.Ran-up.Queued,1),KeptMovingMs=Math.Round(stopAt-up.Queued),DistanceAfterReleaseCm=Math.Round(dist,1)});
    }
    double Med(List<double> v)=>v.Count==0?0:Math.Round(v.Order().ElementAt(v.Count/2),2);
    cases.Add(new{Mode=mode.ToString(),Playing=play,FlySpeedCmS=Keybinds.FlySpeedCmS,Frames=gaps.Count,MedianFrameGapMs=Med(gaps),MaxFrameGapMs=gaps.Count==0?0:Math.Round(gaps.Max(),1),
     Gen0=GC.CollectionCount(0)-g0,Gen1=GC.CollectionCount(1)-g1,Gen2=GC.CollectionCount(2)-g2,GcPauseMs=Math.Round((GC.GetTotalPauseDuration()-pause0).TotalMilliseconds,1),
     KeyEvents=events.Select(e=>new{e.Kind,QueuedMs=Math.Round(e.Queued-t0),HandledAfterMs=Math.Round(e.Ran-e.Queued,1)}).ToArray(),Releases=releases,Hitches=hitches,SlowDispatcherOps=slowOps.ToArray()});
    await Task.Delay(800);
   }
  }
  finally{StudioWindow.PhysicalKeyForChecks=null;dispatcher.Hooks.OperationStarted-=OpStarted;dispatcher.Hooks.OperationCompleted-=OpCompleted;w.Close();}
  File.WriteAllText(output,JsonSerializer.Serialize(new{TimeMs=timeMs,WarmSeconds=Math.Round(warmSeconds,1),PrewarmedWeapons=warmCount,Gpu=w.Gpu.GpuName,HeapMb=GC.GetTotalMemory(false)/1048576,Gc=new{System.Runtime.GCSettings.IsServerGC,System.Runtime.GCSettings.LatencyMode},Cases=cases},new JsonSerializerOptions{WriteIndented=true}));
 }
 // --measure-freecam-keys <new.json> [replay-ms]: flies forward and turns while the replay plays and presses the middle mouse button every
 // 400 ms on the viewport, with no, few and many keys in the camera. Reports what one press costs on the UI thread, the frame gaps with and
 // without presses, and how far the flight falls behind its own speed. Measurement only.
 public static async Task RunKeysAsync(string output,long timeMs)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Measurement output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  var root=output+".sandbox";var store=new CineProjectStore(Path.Combine(root,"Projects"),Path.Combine(root,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(root,"keybinds");
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Freecam keys measure",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1920;w.Height=1080;w.Show();
  var cases=new List<object>();var clock=Stopwatch.StartNew();
  var methodField=typeof(System.Windows.Threading.DispatcherOperation).GetField("_method",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
  var started=new Dictionary<System.Windows.Threading.DispatcherOperation,double>();var ops=new List<(string Name,double At,double Ms)>();
  void OpStarted(object? s,System.Windows.Threading.DispatcherHookEventArgs e)=>started[e.Operation]=clock.Elapsed.TotalMilliseconds;
  void OpCompleted(object? s,System.Windows.Threading.DispatcherHookEventArgs e){if(!started.Remove(e.Operation,out var t0))return;var ms=clock.Elapsed.TotalMilliseconds-t0;if(ms<4||ops.Count>20000)return;var d=methodField?.GetValue(e.Operation) as Delegate;ops.Add((d is null?"?":d.Method.DeclaringType?.Name+"."+d.Method.Name,t0,ms));}
  static double At(List<double> v,double q)=>v.Count==0?0:Math.Round(v.Order().ElementAt(Math.Min(v.Count-1,(int)(v.Count*q))),1);
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SeekTo(timeMs);
   var warm=Stopwatch.StartNew();while(!w.PrewarmComplete&&warm.Elapsed.TotalSeconds<60)await Task.Delay(100);
   w.Dispatcher.Hooks.OperationStarted+=OpStarted;w.Dispatcher.Hooks.OperationCompleted+=OpCompleted;
   foreach(var (existing,press) in new[]{(0,false),(0,true),(40,false),(40,true),(200,true)})
   {
    w.Editor.NewShot();var origin=w.FreePose;w.SeekTo(timeMs);
    for(var i=0;i<existing;i++)w.Editor.Capture(10_000+i*1000,origin with{X=origin.X+i*30,Yaw=CameraMath.Wrap(i*7)});
    if(!w.IsPlaying)w.TogglePlay();var held=true;w.HeldForChecks=a=>held&&a is KeyAction.MoveForward or KeyAction.LookRight&&held;w.StartFly();await Task.Delay(900);
    ops.Clear();var frames=new List<(double T,CameraPose P)>();var presses=new List<(double T,double Ms)>();var renders=w.Gpu.RenderCallbacks;
    void OnRendering(object? s,EventArgs e){if(w.Gpu.RenderCallbacks==renders)return;renders=w.Gpu.RenderCallbacks;frames.Add((clock.Elapsed.TotalMilliseconds,w.FreePose));}
    System.Windows.Media.CompositionTarget.Rendering+=OnRendering;var t0=clock.Elapsed.TotalMilliseconds;
    var pump=Task.Run(async()=>
    {
     for(var i=0;i<15;i++)
     {
      var wait=t0+200+i*400-clock.Elapsed.TotalMilliseconds;if(wait>0)await Task.Delay(TimeSpan.FromMilliseconds(wait));
      _=w.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,new Action(()=>
      {var a=clock.Elapsed.TotalMilliseconds;if(press)w.Gpu.RenderSurface.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Middle){RoutedEvent=Mouse.PreviewMouseDownEvent});presses.Add((a,clock.Elapsed.TotalMilliseconds-a));}));
     }
    });
    await pump;await Task.Delay(500);System.Windows.Media.CompositionTarget.Rendering-=OnRendering;
    held=false;w.FlyStep(.05);w.HeldForChecks=null;w.StopFly();if(w.IsPlaying)w.TogglePlay();
    var gaps=frames.Zip(frames.Skip(1),(a,b)=>(b.T,Gap:b.T-a.T,Path:Math.Sqrt(Math.Pow(b.P.X-a.P.X,2)+Math.Pow(b.P.Y-a.P.Y,2)+Math.Pow(b.P.Z-a.P.Z,2)))).ToList();
    var near=presses.Select(p=>gaps.Where(g=>g.T>=p.T&&g.T<p.T+250).Select(g=>g.Gap).DefaultIfEmpty(0).Max()).ToList();
    var seconds=gaps.Sum(g=>g.Gap)/1000;var still=gaps.Count(g=>g.Path<.01);
    cases.Add(new{ExistingKeys=existing,Pressed=press,Presses=press?presses.Count:0,FirstPressMs=press?Math.Round(presses[0].Ms,1):0,KeysAfter=w.Editor.Active.Keys.Count,Frames=frames.Count,FramesPerSecond=Math.Round(frames.Count/Math.Max(.001,seconds),1),
     PressMs=new{Median=At([..presses.Select(p=>p.Ms)],.5),Max=At([..presses.Select(p=>p.Ms)],1)},FrameGapMs=new{Median=At([..gaps.Select(g=>g.Gap)],.5),P95=At([..gaps.Select(g=>g.Gap)],.95),Max=At([..gaps.Select(g=>g.Gap)],1)},
     LongestGapAfterPressMs=new{Median=At(near,.5),Max=At(near,1)},FramesWithoutMovement=still,FlownOfExpected=Math.Round(gaps.Sum(g=>g.Path)/Math.Max(1,Keybinds.FlySpeedCmS*seconds),3),
     SlowWork=ops.GroupBy(o=>o.Name).Select(g=>new{Name=g.Key,Count=g.Count(),MedianMs=At([..g.Select(o=>o.Ms)],.5),MaxMs=At([..g.Select(o=>o.Ms)],1)}).OrderByDescending(g=>g.Count*g.MedianMs).Take(8).ToArray()});
    await Task.Delay(400);
   }
  }
  finally{w.HeldForChecks=null;w.Dispatcher.Hooks.OperationStarted-=OpStarted;w.Dispatcher.Hooks.OperationCompleted-=OpCompleted;w.Close();}
  File.WriteAllText(output,JsonSerializer.Serialize(new{TimeMs=timeMs,Gpu=w.Gpu.GpuName,Cases=cases},new JsonSerializerOptions{WriteIndented=true}));
 }
}
