using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Own-process, secondary-display diagnostics. Screen samples refer only to this
// replay window; the color marker is inserted into the GPU framebuffer itself.
static class NativeUsabilityProbe
{
 [StructLayout(LayoutKind.Sequential)]struct ScreenPoint{public int X,Y;public ScreenPoint(int x,int y){X=x;Y=y;}}
 [DllImport("user32.dll")]static extern nint GetForegroundWindow();
 [DllImport("user32.dll")]static extern nint WindowFromPoint(ScreenPoint point);
 [DllImport("user32.dll")]static extern nint GetAncestor(nint window,uint flags);
 [DllImport("user32.dll")]static extern nint GetDC(nint window);
 [DllImport("user32.dll")]static extern int ReleaseDC(nint window,nint dc);
 [DllImport("gdi32.dll")]static extern uint GetPixel(nint dc,int x,int y);
 sealed record PixelSample(double WallMs,uint Color);
 static void Click(NativeStageWindow window,string name)=>((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 static async Task Until(Func<bool> condition,int timeoutMs,string reason)
 {var watch=Stopwatch.StartNew();while(!condition()){if(watch.ElapsedMilliseconds>timeoutMs)throw new TimeoutException(reason);await Task.Delay(50);}}
 static bool Marker(uint color)=>((color>>16)&255)==123&&((color>>8)&255) is >0 and <=250&&(color&255) is >0 and <=250;
 static int MarkerId(uint color)=>(int)((color&255)-1+(((color>>8)&255)-1)*250);
 internal static void Guard(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Diagnostic output must be a new path.");
  if(Process.GetProcesses().Any(p=>p.Id!=Environment.ProcessId&&p.ProcessName.StartsWith("VALORANT",StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("Native usability probe skipped while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Native usability probe requires the secondary display.");
  Directory.CreateDirectory(root);
 }
 internal static async Task<NativeStageWindow> OpenAsync()
 {
  var window=await ReplayViewerLauncher.CreateReconstructedAsync(ReplayViewerLauncher.BundledReplay,true);
  window.ShowActivated=false;window.ShowInTaskbar=false;window.Topmost=true;window.WindowStartupLocation=WindowStartupLocation.Manual;
  window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Width=1280;window.Height=840;
  window.Show();await Until(()=>window.GpuViewport?.RenderCallbacks>=2,30000,"Own GPU replay window did not present initial frames.");
  return window;
 }
 public static async Task GpuViewmodelParityAsync(string root)
 {
  Guard(root);var window=await OpenAsync();
  try
  {
   var gpu=window.GpuViewport??throw new InvalidOperationException("GPU viewport missing.");
   if(!gpu.ProfileGpuViewmodel)throw new InvalidOperationException("Set MVM_PROFILE_GPU_VIEWMODEL=1 for this visual comparison.");
   var timeline=(Slider)window.FindName("SceneTimeline");var frames=new List<object>();
   foreach(var time in new[]{50840L,54709L,54917L,55310L,58238L,58738L,59238L,59745L})
   {
    timeline.Value=time;
    var (pixels,width,height)=await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(10));
    var gpuPath=Path.Combine(root,$"gpu-{time}.png");var wpfPath=Path.Combine(root,$"wpf-{time}.png");
    var source=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(source));NativeStage.WriteAtomicFile(gpuPath,encoder.Save);
    var frame=window.CurrentReplayFrame??throw new InvalidOperationException("Replay frame missing.");window.Stage.SetReplayFrame(frame);
    var reference=window.Stage.RenderCleanFrame(width,height);encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(reference));NativeStage.WriteAtomicFile(wpfPath,encoder.Save);
    frames.Add(new{ReplayTimeMs=time,frame.Equipment,frame.AnimationRule,Width=width,Height=height,ViewmodelFov=gpu.ViewmodelFov,GpuPng=Path.GetFileName(gpuPath),WpfPng=Path.GetFileName(wpfPath),GpuSha256=ProjectSession.Hash(gpuPath),WpfSha256=ProjectSession.Hash(wpfPath)});
   }
   File.WriteAllText(Path.Combine(root,"parity.json"),JsonSerializer.Serialize(new{Complete=true,Source="Same normalized replay frame and sampled reconstructed viewmodel pose, GPU preview framebuffer versus WPF clean export",PixelExactParityExpected=false,WorldFovDegrees=103,Frames=frames},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
 public static async Task CadenceAsync(string root,int limitSeconds)
 {
  if(limitSeconds<2||limitSeconds>45)throw new InvalidDataException("Cadence probe duration must be 2-45 seconds.");Guard(root);
  Environment.SetEnvironmentVariable("MVM_PROFILE_TICKS","1");
  var window=await OpenAsync();using var canceled=new CancellationTokenSource();Task? sampler=null;var wpfRenderEvents=0;
  var screenClock=Stopwatch.StartNew();var wpfTimes=new List<double>();
  EventHandler rendering=(sender,args)=>{wpfRenderEvents++;wpfTimes.Add(screenClock.Elapsed.TotalMilliseconds);};
  try
  {
   var gpu=window.GpuViewport??throw new InvalidOperationException("GPU viewport missing.");gpu.PresentationClock=screenClock;gpu.EnablePresentationProbe();
   await Until(()=>gpu.PresentationProbeDraws>=1,5000,"GPU framebuffer probe did not draw.");
   var corner=gpu.RenderSurface.PointToScreen(new Point(8,8));var x=(int)Math.Round(corner.X);var y=(int)Math.Round(corner.Y);
   var hwnd=new WindowInteropHelper(window).Handle;
   if(GetAncestor(WindowFromPoint(new ScreenPoint(x,y)),2)!=hwnd)throw new InvalidOperationException("Presentation sample does not belong to the own replay window.");
   var foregroundBefore=GetForegroundWindow();var screenSamples=new ConcurrentQueue<PixelSample>();
   sampler=Task.Run(()=>
   {
    var dc=GetDC(0);if(dc==0)throw new IOException("Screen sampling DC unavailable.");
    try{while(!canceled.IsCancellationRequested){screenSamples.Enqueue(new(screenClock.Elapsed.TotalMilliseconds,GetPixel(dc,x,y)));Thread.Sleep(4);}}
    finally{ReleaseDC(0,dc);}
   });
   var firstReplay=window.CurrentReplayFrame?.TimeMs??throw new InvalidOperationException("Initial replay frame missing.");var before=gpu.RenderCallbacks;
   System.Windows.Media.CompositionTarget.Rendering+=rendering;
   Click(window,"PlayPath");if(!window.IsPlaying)throw new InvalidOperationException("Play control did not start replay.");
   var playback=Stopwatch.StartNew();while(window.IsPlaying&&playback.Elapsed.TotalSeconds<limitSeconds)await Task.Delay(25);
   var reachedEnd=!window.IsPlaying&&window.CurrentReplayFrame?.TimeMs==80987;
   if(window.IsPlaying)Click(window,"PausePath");playback.Stop();System.Windows.Media.CompositionTarget.Rendering-=rendering;canceled.Cancel();await sampler;sampler=null;
   var samples=screenSamples.ToArray();var visible=new List<(double WallMs,int Id)>();var valid=0;var last=-1;
   foreach(var sample in samples)
   {
    if(!Marker(sample.Color))continue;valid++;var id=MarkerId(sample.Color);
    if(id!=last){visible.Add((sample.WallMs,id));last=id;}
   }
   if(visible.Count<2)throw new InvalidOperationException("GPU marker transitions were not visible in the secondary-display framebuffer.");
   var gaps=visible.Zip(visible.Skip(1),(a,b)=>b.WallMs-a.WallMs).Order().ToArray();
   double Percentile(double p)=>gaps[(int)Math.Clamp(Math.Ceiling(p*gaps.Length)-1,0,gaps.Length-1)];
   var perSecond=Enumerable.Range(0,(int)Math.Ceiling(playback.Elapsed.TotalSeconds)).Select(i=>visible.Count(v=>v.WallMs>=i*1000&&v.WallMs<(i+1)*1000)).ToArray();
   var drawTimes=gpu.PresentationDraws.ToArray();var draws=drawTimes.ToDictionary(d=>d.Id,d=>d.WallMs);
   var lags=visible.Where(v=>draws.ContainsKey(v.Id)).Select(v=>v.WallMs-draws[v.Id]).Where(v=>v>=0).Order().ToArray();
   static object GapTimes(double[] values){var gaps=values.Zip(values.Skip(1),(a,b)=>b-a).Order().ToArray();return new{Count=gaps.Length,MedianMs=gaps.Length==0?0:gaps[gaps.Length/2],P95Ms=gaps.Length==0?0:gaps[(int)Math.Clamp(Math.Ceiling(.95*gaps.Length)-1,0,gaps.Length-1)],MaximumMs=gaps.Length==0?0:gaps[^1]};}
   var endReplay=window.CurrentReplayFrame?.TimeMs??0;
   static object Timing(List<double> source){var sorted=source.Order().ToArray();return new{Count=sorted.Length,MedianMs=sorted.Length==0?0:sorted[sorted.Length/2],P95Ms=sorted.Length==0?0:sorted[(int)Math.Clamp(Math.Ceiling(.95*sorted.Length)-1,0,sorted.Length-1)],MaximumMs=sorted.Length==0?0:sorted[^1]};}
   var report=new{Complete=true,Source="Visible secondary-display framebuffer sampled at an 8x8 GPU-drawn marker within this own WPF window",NotMonitorScanout=true,
    DurationLimitSeconds=limitSeconds,ReachedSupportedEnd=reachedEnd,FirstReplayTimeMs=firstReplay,LastReplayTimeMs=endReplay,ReplayAdvanceMs=endReplay-firstReplay,
    PlaybackWallMs=playback.Elapsed.TotalMilliseconds,ReplayToWallRatio=(endReplay-firstReplay)/playback.Elapsed.TotalMilliseconds,
    ScreenSamples=samples.Length,ValidMarkerSamples=valid,VisibleMarkerTransitions=visible.Count,VisibleTransitionsPerWallSecond=visible.Count/playback.Elapsed.TotalSeconds,
    MarkerGapMedianMs=Percentile(.5),MarkerGapP95Ms=Percentile(.95),MarkerGapP99Ms=Percentile(.99),MarkerLongestGapMs=gaps[^1],TransitionsPerWallSecondBucket=perSecond,
    GpuRenderCallbacksDuringPlayback=gpu.RenderCallbacks-before,GpuProbeDraws=gpu.PresentationProbeDraws,WpfRenderEvents=wpfRenderEvents,WpfRenderingGaps=GapTimes(wpfTimes.ToArray()),GpuCallbackGaps=GapTimes(drawTimes.Select(d=>d.WallMs).ToArray()),MatchedVisibleLagMedianMs=lags.Length==0?0:lags[lags.Length/2],MatchedVisibleLagP95Ms=lags.Length==0?0:lags[(int)Math.Clamp(Math.Ceiling(.95*lags.Length)-1,0,lags.Length-1)],RenderedMarkerIdsNeverObserved=drawTimes.Count(d=>!visible.Any(v=>v.Id==d.Id)),ReplayTimerTicks=window.DiagnosticTickCount,ReplayRenderingAdvances=window.DiagnosticRenderingAdvances,ProfileRenderingClock=window.ProfileRenderingClock,ReplayTimerPriority=window.DiagnosticTimerPriority,ReplayTimerIntervalMs=window.DiagnosticTimerIntervalMs,ReplayTickWallCost=Timing(window.DiagnosticTickDurations),PoseSampling=Timing(gpu.PoseSamples),CpuDrawSubmission=Timing(gpu.CpuDrawSamples),WorldModels=gpu.WorldModels,ProfileFreezeViewmodel=gpu.ProfileFreezeViewmodel,ProfileHideViewmodel=gpu.ProfileHideViewmodel,ProfileSkipWorld=gpu.ProfileSkipWorld,ProfileGlContinuous=gpu.ProfileGlContinuous,ProfileGpuViewmodel=gpu.ProfileGpuViewmodel,ForegroundUnchanged=foregroundBefore==GetForegroundWindow(),
    FirstTransitions=visible.Take(10).Select(v=>new{v.WallMs,v.Id}).ToArray(),LastTransitions=visible.TakeLast(10).Select(v=>new{v.WallMs,v.Id}).ToArray(),
    Limits="Screen-color transitions are evidence of visible framebuffer updates, not exact monitor scanout or a full-frame FPS count. A missed sample can skip a transition. GPU draw callbacks alone are not presentation."};
   File.WriteAllText(Path.Combine(root,"cadence.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
   File.WriteAllText(Path.Combine(root,"handoff-trace.json"),JsonSerializer.Serialize(new{GpuDraws=drawTimes.Select(d=>new{d.WallMs,d.Id}),WpfRenderingEvents=wpfTimes,VisibleMarkers=visible.Select(v=>new{v.WallMs,v.Id})},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{System.Windows.Media.CompositionTarget.Rendering-=rendering;canceled.Cancel();if(sampler is not null)await sampler;window.Close();}
 }
 public static async Task WeaponSlicesAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Weapon motion slice output must be a new path.");
  if(Process.GetProcesses().Any(p=>p.Id!=Environment.ProcessId&&p.ProcessName.StartsWith("VALORANT",StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("Weapon slice render skipped while VALORANT is running.");
  Directory.CreateDirectory(root);
  var clip=await ReplayClip.OpenReconstructedAsync(ReplayViewerLauncher.BundledReplay);
  var scene=await ReplayViewerLauncher.LoadSceneAsync(clip);var stage=new NativeStage(clip.CameraEnvelope(),scene,true);var bitmap=new RenderTargetBitmap(1280,720,96,96,PixelFormats.Pbgra32);
  var windows=new[]{(Name:"oni2-equip",Start:54709L,End:55310L),(Name:"rogue-reload",Start:58238L,End:59745L)};
  var groups=new List<object>();
  foreach(var part in windows)
  {
   var dir=Path.Combine(root,part.Name);Directory.CreateDirectory(dir);var rows=new List<object>();var total=(int)Math.Ceiling((part.End-part.Start)*24d/1000)+1;
   for(var i=0;i<total;i++)
   {
    var time=Math.Min(part.End,part.Start+(long)Math.Round(i*1000d/24));var frame=clip.Seek(time);stage.SetReplayFrame(frame);stage.RenderCleanFrame(bitmap);
    var path=Path.Combine(dir,$"frame-{i:0000}.png");var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(path,png.Save);
    rows.Add(new{Index=i,ReplayTimeMs=time,frame.AnimationRule,frame.AnimationConfidence,stage.ViewmodelAssetSequence,stage.ViewmodelAssetFrame,Sha256=ProjectSession.Hash(path)});
   }
   groups.Add(new{Name=part.Name,part.Start,part.End,Fps=24,Frames=rows});
  }
  File.WriteAllText(Path.Combine(root,"weapon-motion-slices.json"),JsonSerializer.Serialize(new{Complete=true,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,
   SceneSha256=ReplayClip.ExpectedSceneSha256,SourcePoseSha256=ReconstructionAnimation.ExpectedPoseSha256,Mode="deterministic reconstructed replay-time sequence",
   ActualDesktopCapture=false,SourceDerivedPose=true,InferredMontagePhase=true,Groups=groups,
   Limits="Each PNG is rendered at its listed replay timestamp from source-derived candidate poses. Runtime weapon-bone motion and exact montage phase are unavailable. Video encoding must keep frames in index order at 24 fps."},new JsonSerializerOptions{WriteIndented=true}));
 }
 public static async Task ControlsAsync(string root)
 {
  Guard(root);var window=await OpenAsync();
  try
  {
   var ready=new{ProcessId=Environment.ProcessId,WindowHandle=new WindowInteropHelper(window).Handle.ToInt64(),window.Title,StartReplayTimeMs=window.CurrentReplayFrame?.TimeMs,
    Target="Own offscreen WPF replay viewer; external Windows UI Automation may invoke named controls without foreground activation"};
   File.WriteAllText(Path.Combine(root,"ready.json"),JsonSerializer.Serialize(ready,new JsonSerializerOptions{WriteIndented=true}));
   var done=Path.Combine(root,"ui-automation-complete.flag");var clock=Stopwatch.StartNew();
   while(!File.Exists(done)&&clock.Elapsed.TotalSeconds<90)await Task.Delay(100);
   File.WriteAllText(Path.Combine(root,"controls-result.json"),JsonSerializer.Serialize(new{CompletedSignal=File.Exists(done),window.IsPlaying,
    ReplayTimeMs=window.CurrentReplayFrame?.TimeMs,window.StatusText,GpuDraws=window.GpuViewport?.RenderCallbacks,
    WaitedSeconds=clock.Elapsed.TotalSeconds},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
