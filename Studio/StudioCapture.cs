using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --capture-studio <new-dir> [replay-ms] [ui|lighting|all|timeline|speed|focus|shapes, or several with commas]: opens the studio editor off-screen in a sandboxed project and saves
// full-window screenshots (GPU viewport included) of each properties page, and/or same-camera lighting comparisons (live raster and
// path-traced) for the map sun, the old sun-only custom lighting, the relit custom sun and the sunbeam/dust preset. Never touches the
// user's projects, keybinds or layout.
static class StudioCapture
{
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 public static async Task RunAsync(string root,long timeMs,string mode="ui")
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Studio capture output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  if(mode=="photographic-production")PhotographicAcceptance.Validate(root);
  Directory.CreateDirectory(root);var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
  RenderSettings.OutputFolder=Path.Combine(sandbox,"renders");RenderSettings.OpenFolderWhenDone=false;
  if(mode=="photographic-production")ScreenMedia.CacheFolder=Path.Combine(sandbox,"screen-cache");
  var replay=ReplayViewerLauncher.BundledReplay;CineProjectSession session;
  if(mode is "photographic-finish" or "photographic-production")
  {
   var project=Environment.GetEnvironmentVariable("MVM_PHOTOGRAPHIC_NATIVE_PROJECT")??throw new InvalidOperationException("Native finish check needs a project snapshot.");replay=Environment.GetEnvironmentVariable("MVM_PHOTOGRAPHIC_NATIVE_REPLAY")??throw new InvalidOperationException("Native finish check needs the replay.");Directory.CreateDirectory(store.ProjectsFolder);var copy=Path.Combine(store.ProjectsFolder,"photographic-check.mvmcine");File.Copy(project,copy);session=store.Open(copy);
   if(mode=="photographic-production"&&(ProjectSession.Hash(project)!=ProjectSession.Hash(copy)||session.Project.Demo.Sha256!=ProjectSession.Hash(replay)))throw new InvalidDataException("Acceptance project or replay hash does not match.");
  }
  else session=StudioStartup.CreateProject(store,store.ProjectsFolder,"UI capture",replay);
  var w=await StudioLauncher.CreateAsync(replay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1920;w.Height=1080;w.Show();
  var report=new List<object>();
  try
  {
   for(var i=0;i<(mode=="photographic-production"?1200:400)&&w.Gpu.RenderCallbacks<2&&w.GpuFailure is null;i++)await Task.Delay(50);if(mode!="photographic-production")w.RequireGpu();w.SeekTo(timeMs);
   async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(250);}
   async Task Shot(string name){await Settle();await DollyVerification.CaptureAsync(w,Path.Combine(root,name+".png"));}
   if(mode is "ui" or "all")
   {
    await Shot("studio-default");
    foreach(var section in w.PropertySectionsForChecks){w.ShowPropertySection(section);await Shot("studio-"+section);}
   }
   if(mode=="photographic-production")await PhotographicAcceptance.RunAsync(w,session.Project,root,timeMs,report);
   if(mode=="timeline")await TimelineKeys(w,root,Settle,report);
   var parts=mode.Split(',');
   if(parts.Contains("shapes"))await Shapes(w,root,Shot,timeMs,report);
   if(parts.Contains("speed"))await SpeedPlayback(w,Shot,timeMs,report);
   if(parts.Contains("focus"))await FocusFollows(w,Shot,timeMs,report);
   if(mode=="photographic-finish")
   {
    if(w.GpuFailure is { } initialFailure)throw new InvalidOperationException("Native photographic check viewport failed.",initialFailure);
    var frameFile=Environment.GetEnvironmentVariable("MVM_PHOTOGRAPHIC_NATIVE_FRAME")??throw new InvalidOperationException("Native finish check needs its frame snapshot.");var plateFile=Environment.GetEnvironmentVariable("MVM_PHOTOGRAPHIC_NATIVE_PLATE")??throw new InvalidOperationException("Native finish check needs its linear plate.");
    var dimensions=(Environment.GetEnvironmentVariable("MVM_PHOTOGRAPHIC_NATIVE_SIZE")??"640,360").Split(',').Select(int.Parse).ToArray();var width=dimensions[0];var height=dimensions[1];var plate=PhotographicPlate.Read(plateFile,width,height);
    var frame=JsonSerializer.Deserialize<ReplayFrame>(File.ReadAllText(frameFile),new JsonSerializerOptions{IncludeFields=true})??throw new InvalidDataException("Frame snapshot is empty.");var settings=RenderSettings.CompositionAt(frame.TimeMs);using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(2));
    var restored=await w.Gpu.CapturePhotographicFrameAsync(frame,plate,deadline.Token,settings,frame.FirstPersonWeapon);Save(restored,width,height,Path.Combine(root,"photographic-mvm-look.png"));var exposure=w.Gpu.LastExportExposureEv;var sun=w.Gpu.LastExportSun;
    var neutral=settings with{ExposureEv=0,AutoExposure=false,Temperature=0,Tint=0,Contrast=1,Saturation=1,Bloom=0,Vignette=0,DepthOfField=false,GrainAmount=0,LensFlare=false,CustomFog=true,FogEnabled=false,ShaftAmount=0,DustAmount=0,Clouds=false,Blood=false,Objects=settings.Objects?.Where(o=>o.Kind!="paint").ToArray()};
    var control=await w.Gpu.CapturePhotographicFrameAsync(frame,plate,deadline.Token,neutral,frame.FirstPersonWeapon);Save(control,width,height,Path.Combine(root,"photographic-effects-off.png"));
    var reference=await w.Gpu.CapturePreviewFrameAsync(frame,RenderPreviewRequest.Create(settings,0,width,height),deadline.Token);Save(reference,width,height,Path.Combine(root,"native-look-reference.png"));
    var changed=Enumerable.Range(0,width*height).Count(i=>restored[i*4]!=control[i*4]||restored[i*4+1]!=control[i*4+1]||restored[i*4+2]!=control[i*4+2]);if(changed<width*height/100)throw new InvalidDataException("The native Look did not affect the photographic plate.");
    report.Add(new{Kind="photographic_native_finish",Passed=true,Width=width,Height=height,ChangedPixels=changed,ExposureEv=exposure,Sun=sun,SourceScene=w.Gpu.SourceScene.SourceSha256,Frame=frame,Composition=settings,RendererAfterFinishHealthy=w.GpuFailure is null});
    await Shot("studio-after-native-finish");
   }
   // Bounded integration check: keep the native Studio alive while its external still backend runs. No desktop input.
   if(mode=="photographic")
   {
    report.Add(new{Kind="photographic_native_start",Callbacks=w.Gpu.RenderCallbacks,Failure=w.GpuFailure?.ToString()});
    if(w.GpuFailure is { } initialFailure)throw new InvalidOperationException("Native viewport failed before photographic rendering.",initialFailure);
    if(w.Gpu.RenderCallbacks<2)throw new InvalidOperationException("Native viewport did not present before photographic rendering.");
    var source=Environment.GetEnvironmentVariable("MVM_PHOTOGRAPHIC_TEST_SCENE")??throw new InvalidOperationException("Photographic integration check needs a scene directory.");
    var output=Path.Combine(root,"photographic-coexist.png");var callbacks=w.Gpu.RenderCallbacks;w.Gpu.PauseForExternalRenderer(true);
    try
    {
     using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(5));var result=await PhotographicRender.RunAsync(source,output,32,cancellation:deadline.Token);
     if(w.Gpu.RenderCallbacks!=callbacks)throw new InvalidDataException("The native viewport kept drawing during external rendering.");
     report.Add(new{Kind="photographic_studio_coexist",Passed=true,NativeViewportPaused=true,result.Output,result.Receipt,result.Elapsed});
    }
    finally{w.Gpu.PauseForExternalRenderer(false);}
    await Settle();report.Add(new{Kind="photographic_native_resume",Callbacks=w.Gpu.RenderCallbacks,Failure=w.GpuFailure?.ToString()});
    if(w.GpuFailure is { } resumedFailure)throw new InvalidOperationException("Native viewport failed after photographic rendering.",resumedFailure);
    if(w.Gpu.RenderCallbacks<=callbacks)throw new InvalidOperationException("Native viewport did not resume after photographic rendering.");
    await Shot("studio-after-photographic");var settings=new PhotographicStillDialog(w);settings.ShowActivated=false;settings.ShowInTaskbar=false;settings.WindowStartupLocation=WindowStartupLocation.Manual;settings.Left=NativePlacement.Left;settings.Top=NativePlacement.Top;settings.Show();await Task.Delay(150);
    try
    {
     var body=(FrameworkElement)settings.Content;body.UpdateLayout();var bitmap=new RenderTargetBitmap((int)Math.Ceiling(body.ActualWidth),(int)Math.Ceiling(body.ActualHeight),96,96,PixelFormats.Pbgra32);var visual=new DrawingVisual();
     using(var drawing=visual.RenderOpen()){var bounds=new Rect(0,0,body.ActualWidth,body.ActualHeight);drawing.DrawRectangle(settings.Background,null,bounds);drawing.DrawRectangle(new VisualBrush(body),null,bounds);}bitmap.Render(visual);
     var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=new FileStream(Path.Combine(root,"photographic-dialog.png"),FileMode.CreateNew);encoder.Save(file);
    }
    finally{settings.Close();}
   }
   if(mode is "lighting" or "all")
   {
    var pose=Environment.GetEnvironmentVariable("MVM_CAPTURE_POSE") is {Length:>0} text?text.Split(',').Select(v=>double.Parse(v,System.Globalization.CultureInfo.InvariantCulture)).ToArray():null;
    if(pose is {Length:7})w.SetFreePoseForChecks(new CameraPose(pose[0],pose[1],pose[2],pose[3],pose[4],pose[5],pose[6]));
    var map=new CompositionSettings();var custom=SceneEnvironmentEdits.SunPreset(map,w.FreePose,1) with{SunAzimuth=map.SunAzimuth+40,SunElevation=38};
    var beams=SceneEnvironmentEdits.PlaceSun(custom,w.FreePose,12,18) with{ShaftAmount=3,ShaftScatter=.85,ShaftRangeM=60,DustAmount=1.5,DustBrightness=8,DustRangeM=8};
    var spp=int.TryParse(Environment.GetEnvironmentVariable("MVM_CAPTURE_SPP"),out var n)?n:96;
    foreach(var (name,settings,relightOff) in new[]{("map-sun",map,false),("custom-sun-old",custom,true),("custom-sun-relit",custom,false),("sunbeams-dust",beams,false)})
    {
     Environment.SetEnvironmentVariable("MVM_RELIGHT_OFF",relightOff?"1":null);w.SetCompositionForChecks(settings);w.Refresh();await Settle();
     var raster=await w.Gpu.CaptureGpuPixelsAsync();Save(raster.Pixels,raster.Width,raster.Height,Path.Combine(root,$"light-{name}-raster.png"));
     var clock=System.Diagnostics.Stopwatch.StartNew();var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,1280,720,spp,composition:settings);Save(traced,1280,720,Path.Combine(root,$"light-{name}-traced.png"));
     report.Add(new{Name=name,RelightOff=relightOff,settings.CustomLighting,settings.SunAzimuth,settings.SunElevation,settings.ShaftAmount,settings.DustAmount,Samples=spp,TracedSeconds=clock.Elapsed.TotalSeconds,w.Gpu.TraceMetrics});
    }
    Environment.SetEnvironmentVariable("MVM_RELIGHT_OFF",null);
    // Rendered viewport: progressive trace of the still frame, shown in the actual workspace
    w.SetCompositionForChecks(beams);w.SetViewportMode(ViewportDisplayMode.Rendered);w.RestartViewportTraceForChecks();
    for(var i=0;i<600&&!w.Gpu.ViewportTraceDone;i++)await Task.Delay(100);await Shot("studio-rendered-view");
    report.Add(new{Name="rendered-view",Done=w.Gpu.ViewportTraceDone,Shown=w.Gpu.ViewportTraceShown});
   }
  }
  finally{File.WriteAllText(Path.Combine(root,"capture.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));w.AbortOpen();}
 }
 // A window that is not shown on a desktop, drawn as it would look.
 internal static void SaveWindow(Window window,string file)
 {
  var body=(FrameworkElement)window.Content;body.UpdateLayout();var bitmap=new RenderTargetBitmap((int)Math.Ceiling(body.ActualWidth),(int)Math.Ceiling(body.ActualHeight),96,96,PixelFormats.Pbgra32);var visual=new DrawingVisual();
  using(var drawing=visual.RenderOpen()){var bounds=new Rect(0,0,body.ActualWidth,body.ActualHeight);drawing.DrawRectangle(window.Background,null,bounds);drawing.DrawRectangle(new VisualBrush(body),null,bounds);}bitmap.Render(visual);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=new FileStream(file,FileMode.CreateNew);encoder.Save(stream);
 }
 // Every frame shape in the viewport, a vertical picture against the middle of the wide one, and the Render window's size and preset rows.
 static async Task Shapes(StudioWindow w,string root,Func<string,Task> shot,long at,List<object> report)
 {
  static double Difference(byte[] a,int aw,byte[] b,int bw,int height,int width)
  {double sum=0;var left=(aw-width)/2;var other=(bw-width)/2;for(var y=0;y<height;y++)for(var x=0;x<width;x++)for(var c=0;c<3;c++)sum+=Math.Abs(a[(y*aw+left+x)*4+c]-b[(y*bw+other+x)*4+c]);return sum/(width*height*3d);}
  var plain=RenderSettings.Composition;w.SetCompositionForChecks(plain with{Vignette=0,GrainAmount=0,Bloom=0});
  foreach(var tab in new[]{0,1})
  {
   w.SelectTab(tab);w.SeekTo(at);w.SetFrameShape(0);var wide=await w.Gpu.CaptureExportFrameAsync(w.Current!,1280,720,CancellationToken.None,includeFirstPersonOverlay:tab==1);
   foreach(var (width,name) in new[]{(404,"vertical"),(720,"square"),(1720,"ultrawide")})
   {
    var picture=await w.Gpu.CaptureExportFrameAsync(OutputFraming.Reframe(w.Current!,width,720),width,720,CancellationToken.None,includeFirstPersonOverlay:tab==1);Save(picture,width,720,Path.Combine(root,$"shape-{name}-{(tab==0?"shot":"player")}.png"));
    var difference=Difference(picture,width,wide,1280,720,Math.Min(width,1280));report.Add(new{Kind="shape",Shape=name,Camera=tab==0?"shot":"player",MeanDifference=Math.Round(difference,3)});
    if(difference>3)throw new InvalidDataException($"The {name} picture is not the middle of the wide one ({difference:0.0} of 255 per channel).");
   }
  }
  w.SetCompositionForChecks(plain);foreach(var i in new[]{1,2,4}){w.SetFrameShape(i);w.ShowPropertySection("camera");await shot("shape-studio-"+i);}
  w.SelectTab(0);var fov=w.FreePose.Fov;if(Math.Abs(w.ShownFovForChecks-fov)>1e-6)throw new InvalidDataException("The lens panel does not show the stored field of view.");w.SetFrameShape(1);
  var dialog=new RenderDialog(w,"Shot 1",4000,"Player",6000,thumbnailAvailable:true,photographicAvailable:true){PresetPrompt=_=>null,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top};
  dialog.Show();try{await Task.Delay(300);SaveWindow(dialog,Path.Combine(root,"shape-render-dialog.png"));}finally{dialog.Close();}w.SetFrameShape(0);
 }
 // timeline mode: the default Studio layout with a 2-key campath and 3, then 5 animated Look properties (2 keys each); each state is a
 // full-window capture plus a crop of the timeline panel, with the lane rows and the scroller's content vs viewport height.
 // Depth of field that follows one player, then another, then a pull between them seen half way.
 static async Task FocusFollows(StudioWindow w,Func<string,Task> shot,long at,List<object> report)
 {
  static IEnumerable<T> Find<T>(DependencyObject d) where T:DependencyObject{for(var i=0;i<VisualTreeHelper.GetChildrenCount(d);i++){var c=VisualTreeHelper.GetChild(d,i);if(c is T t)yield return t;foreach(var x in Find<T>(c))yield return x;}}
  w.SelectTab(0);w.SeekTo(at);var match=MatchData.LoadBundled();var eyes=match.Players.Select(p=>(p.Index,Eye:match.PovCamera(p.Index,at,90))).Where(p=>p.Eye is not null).Select(p=>(p.Index,At:new System.Windows.Media.Media3D.Point3D(p.Eye!.X,p.Eye.Y,p.Eye.Z))).ToArray();
  // The two living players that stand furthest apart in depth, seen from behind the nearer one.
  var pair=(from a in eyes from b in eyes where a.Index!=b.Index orderby Math.Abs((a.At-b.At).Length-900) select (a,b)).First();var line=pair.b.At-pair.a.At;line.Normalize();var side=new System.Windows.Media.Media3D.Vector3D(-line.Y,line.X,0);var eye=pair.a.At-line*260+side*70;
  w.SetFreePoseForChecks(new(eye.X,eye.Y,eye.Z+10,Math.Atan2(line.X,line.Y)*180/Math.PI,0,0,40));
  int A=FocusTracking.PlayerTarget(pair.a.Index),B=FocusTracking.PlayerTarget(pair.b.Index);
  w.ShowPropertySection("look");w.UpdateLayout();foreach(var e in Find<System.Windows.Controls.Expander>(w))e.IsExpanded=e.Header?.ToString()=="Depth of field"||e.IsExpanded&&e.Name=="MomentsSection";
  foreach(var (name,target) in new[]{("focus-near",A),("focus-far",B)})
  {
   w.SetCompositionForChecks(RenderSettings.Composition with{DepthOfField=true,FocusTarget=target,ApertureFStop=1.4,BlurStrength=6});
   var frame=w.FrameAtForChecks(at);report.Add(new{Kind="focus_follow",Target=FocusTracking.Name(target),DistanceCm=FocusTracking.DistanceCm(RenderSettings.CompositionAt(at),RenderSettings.SceneKeys,frame.Camera,at)});await shot(name);
  }
  w.SceneKeys.Put([(FocusTracking.Channel,new double[]{A})],at-1500);w.SceneKeys.Put([(FocusTracking.Channel,new double[]{B})],at-200);var half=w.FrameAtForChecks(at);
  report.Add(new{Kind="focus_pull",DistanceCm=FocusTracking.DistanceCm(RenderSettings.CompositionAt(at),RenderSettings.SceneKeys,half.Camera,at)});w.Timeline.Fit(at-3000,at+3000);await shot("focus-pull");
 }
 // The Speed lane, then real playback through a slam and a hold: the replay may only be where the ramp puts it at that moment.
 static async Task SpeedPlayback(StudioWindow w,Func<string,Task> shot,long at,List<object> report)
 {
  w.SelectTab(0);w.SeekTo(at-3000);w.AddKey();w.SeekTo(at+3000);w.AddKey();w.Timeline.SetWorkArea(new(at-3000,at+3000),true);
  w.EditSpeedForChecks(TimeCurve.Ramp(null,at,0),FrozenMoment.Add(null,at+1500,0));w.SeekTo(at);w.Timeline.Fit(at-4000,at+4000);await shot("studio-speed-lane");
  w.SeekTo(at-1500);var clock=new MovieClock(RenderSettings.TimeCurve,RenderSettings.Freezes,at-1500);var watch=Stopwatch.StartNew();w.TogglePlay();if(!w.IsPlaying||!w.FollowsRampsForChecks)throw new InvalidOperationException("Playback does not follow the ramp.");
  var last=0L;double worst=0;var samples=0;var held=0;var frames=w.PlaybackFramesForChecks;
  while(w.TimeMs<at+2200&&watch.ElapsedMilliseconds<30000)
  {
   await Task.Delay(15);var now=watch.ElapsedMilliseconds;var want=clock.Advance(now-last).TimeMs;last=now;samples++;if(w.HeldMomentForChecks is not null)held++;
   worst=Math.Max(worst,Math.Abs(want-w.TimeMs));
  }
  var seconds=watch.Elapsed.TotalSeconds;w.TogglePlay();var drawn=w.PlaybackFramesForChecks-frames;
  report.Add(new{Kind="speed_playback",Samples=samples,HeldSamples=held,Seconds=Math.Round(seconds,2),FramesPerSecond=Math.Round(drawn/seconds,1),WorstMs=worst,Passed=held>0&&watch.ElapsedMilliseconds<30000});
  if(held==0||w.TimeMs<at+2200)throw new InvalidOperationException("Playback did not hold the frozen moment or did not get past it.");
  await shot("studio-speed-after");
 }
 static async Task TimelineKeys(StudioWindow w,string root,Func<Task> settle,List<object> report)
 {
  static IEnumerable<T> Find<T>(DependencyObject d) where T:DependencyObject{for(var i=0;i<VisualTreeHelper.GetChildrenCount(d);i++){var c=VisualTreeHelper.GetChild(d,i);if(c is T t)yield return t;foreach(var x in Find<T>(c))yield return x;}}
  var scroller=Find<System.Windows.Controls.ScrollViewer>(w).First(s=>s.Name=="TimelineScroller");var panel=Find<FrameworkElement>(w).First(e=>e.Name=="TimelinePanel");
  const long a=462000,b=466000;w.SelectTab(0);w.SeekTo(a);w.AddKey();w.SeekTo(b);w.AddKey();
  string[] ids=["look.exposure","look.saturation","look.contrast","look.vignette","look.bloom"];var added=0;
  void Animate(int count){for(;added<count;added++){var c=SceneKeyCatalog.Get(ids[added]);w.SceneKeys.Put([(c.Id,Enumerable.Repeat(c.Min+(c.Max-c.Min)*.3,c.Components).ToArray())],a+500);w.SceneKeys.Put([(c.Id,Enumerable.Repeat(c.Min+(c.Max-c.Min)*.6,c.Components).ToArray())],b-500);}}
  async Task State(string name)
  {
   w.SeekTo((a+b)/2);w.Timeline.Fit(a-2000,b+2000);scroller.ScrollToVerticalOffset(0);w.UpdateLayout();await settle();w.UpdateLayout();
   var full=Path.Combine(root,name+".png");await DollyVerification.CaptureAsync(w,full);
   var box=panel.TransformToAncestor((Visual)w.Content).TransformBounds(new Rect(panel.RenderSize));BitmapSource src;using(var s=File.OpenRead(full))src=BitmapFrame.Create(s,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
   var crop=new CroppedBitmap(src,new Int32Rect((int)Math.Round(box.X),(int)Math.Round(box.Y),Math.Min(src.PixelWidth-(int)Math.Round(box.X),(int)Math.Round(box.Width)),Math.Min(src.PixelHeight-(int)Math.Round(box.Y),(int)Math.Round(box.Height))));
   var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(crop));using(var f=new FileStream(Path.Combine(root,name+"-timeline-crop.png"),FileMode.CreateNew))enc.Save(f);
   var rows=w.Timeline.RowsForChecks;var keyRows=rows.Where(r=>r.Lane is "Keys" or "Scene" or "SceneProperty").ToArray();var keyBottom=keyRows.Length==0?0:keyRows.Max(r=>r.Top+r.Height);var contentBottom=rows.Count==0?0:rows.Max(r=>r.Top+r.Height);
   report.Add(new{Name=name,Properties=w.Timeline.SceneLaneCountForChecks,CampathKeys=w.Editor.Active.Keys.Count,w.Timeline.SceneExpanded,PropertyLanesShown=rows.Count(r=>r.Lane=="SceneProperty"),TimelinePanelHeight=panel.ActualHeight,
    ViewportHeight=scroller.ViewportHeight,ExtentHeight=scroller.ExtentHeight,ScrollableHeight=scroller.ScrollableHeight,ContentRowsBottom=contentBottom,DesiredHeight=w.Timeline.DesiredSize.Height,KeyframeLanesBottom=keyBottom,
    KeyframeLanesVisibleWithoutScrolling=keyBottom<=scroller.ViewportHeight+.5,NeedsScrollToReachKeyframes=Math.Max(0,keyBottom-scroller.ViewportHeight),Rows=rows.Select(r=>new{r.Lane,r.Top,r.Height,r.Index})});
  }
  Animate(3);await State("timeline-3-properties");Animate(5);await State("timeline-5-properties");
  w.Timeline.ClickSceneHeaderForChecks();await State("timeline-5-properties-header-clicked");
 }
}
