using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --capture-studio <new-dir> [replay-ms] [parts] [replay.vrf of a prepared match]; parts: [ui|lighting|all|timeline|speed|focus|shapes|views|clips|shader[=name]|editing|titles|tour|play|aim[=gun+gun]|movie[=seconds], or several with commas]: opens the studio editor off-screen in a sandboxed project and saves
// full-window screenshots (GPU viewport included) of each properties page, and/or same-camera lighting comparisons (live raster and
// path-traced) for the map sun, the old sun-only custom lighting, the relit custom sun and the sunbeam/dust preset. Never touches the
// user's projects, keybinds or layout.
static partial class StudioCapture
{
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 public static async Task RunAsync(string root,long timeMs,string mode="ui",string? replayPath=null)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Studio capture output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  if(mode=="photographic-production")PhotographicAcceptance.Validate(root);
  Directory.CreateDirectory(root);var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
  RenderSettings.OutputFolder=Path.Combine(sandbox,"renders");RenderSettings.OpenFolderWhenDone=false;
  if(mode=="photographic-production")ScreenMedia.CacheFolder=Path.Combine(sandbox,"screen-cache");
  var replay=replayPath??ReplayViewerLauncher.BundledReplay;CineProjectSession session;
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
   for(var i=0;i<(mode=="photographic-production"?1200:400)&&w.Gpu.RenderCallbacks<2&&w.GpuFailure is null;i++)await Task.Delay(50);if(mode!="photographic-production")w.RequireGpu();await MemoryRelease.AfterOpeningAsync();w.SeekTo(timeMs);
   async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(250);}
   async Task Shot(string name){await Settle();await DollyVerification.CaptureAsync(w,Path.Combine(root,name+".png"));}
   if(mode is "ui" or "all")
   {
    await Shot("studio-default");
    foreach(var section in w.PropertySectionsForChecks){w.ShowPropertySection(section);await Shot("studio-"+section);}
    w.ShowPropertySection("camera");w.SelectTab(1);await Shot("player-camera");w.Properties.Collapsed=true;await Shot("player-folded");w.SelectTab(0);await Shot("shot-folded");w.Properties.Collapsed=false;w.PlayersPart.Folded=true;await Shot("players-minimized");w.PlayersPart.Folded=false;w.PlayerRows.Fold('B',true);await Shot("team-minimized");w.PlayerRows.Fold('B',false);
   }
   IEnumerable<T> Find<T>(DependencyObject d) where T:DependencyObject{for(var i=0;i<VisualTreeHelper.GetChildrenCount(d);i++){var c=VisualTreeHelper.GetChild(d,i);if(c is T t)yield return t;foreach(var deeper in Find<T>(c))yield return deeper;}}
   if(mode=="open")
    foreach(var (cameraTab,section) in new[]{(1,"camera"),(0,"camera"),(1,"look"),(1,"scene"),(1,"objects"),(1,"skins"),(1,"overlays"),(1,"sound")})
    {
     w.SelectTab(cameraTab);w.ShowPropertySection(section);w.UpdateLayout();foreach(var e in Find<System.Windows.Controls.Expander>(w.Properties))e.IsExpanded=true;w.UpdateLayout();await Settle();
     var page=(FrameworkElement)Find<System.Windows.Controls.ScrollViewer>(w.Properties).First(s=>s.Name=="PropertiesScroller").Content;var width=(int)Math.Ceiling(page.ActualWidth);var height=(int)Math.Ceiling(page.ActualHeight);
     var ground=new DrawingVisual();using(var dc=ground.RenderOpen()){dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(28,28,28)),null,new(0,0,width,height));dc.DrawRectangle(new VisualBrush(page){Stretch=Stretch.None,AlignmentX=AlignmentX.Left,AlignmentY=AlignmentY.Top},null,new(0,0,width,height));}
     var image=new RenderTargetBitmap(width*2,height*2,192,192,PixelFormats.Pbgra32);image.Render(ground);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));using(var file=new FileStream(Path.Combine(root,$"open-{(cameraTab==0?"shot-":"")}{section}.png"),FileMode.CreateNew))png.Save(file);
     if(cameraTab==1&&section is "camera" or "look")await Shot("window-open-"+section);
    }
   if(mode=="photographic-production")await PhotographicAcceptance.RunAsync(w,session.Project,root,timeMs,report);
   if(mode=="timeline")await TimelineKeys(w,root,Settle,report);
   var parts=mode.Split(',');
   if(parts.Contains("shapes"))await Shapes(w,root,Shot,timeMs,report);
   if(parts.Contains("speed"))await SpeedPlayback(w,Shot,timeMs,report);
   if(parts.Contains("focus"))await FocusFollows(w,Shot,timeMs,report);
   if(parts.Contains("roster")){await Gaps(w,root,report);await Roster(w,Shot,timeMs,report);}
   if(parts.Contains("views"))await PlayerViews(w,root,Shot,timeMs,report);
   if(parts.FirstOrDefault(p=>p=="shader"||p.StartsWith("shader="))is { } looks)await Shaders(w,root,Shot,Settle,timeMs,looks.Split('=').ElementAtOrDefault(1),report);
   if(parts.Contains("titles"))await Titles(w,root,Shot,report);
   if(parts.Contains("lookat"))await LooksAt(w,Shot,timeMs,report);
   if(parts.Contains("animations"))await Animations(w,root,Shot,timeMs,report);
   if(parts.Contains("editing"))await KeyEditing(w,Shot,timeMs,report);
   if(parts.Contains("rendermenu")){await Shot("render-menu-window");RenderMenuPicture(w,Path.Combine(root,"render-menu.png"));}
   if(parts.Contains("clips"))await RenderedClips(w,root,timeMs,report);
   if(parts.Contains("play"))await WholeMatch(w,Shot,report);
   if(parts.FirstOrDefault(p=>p=="aim"||p.StartsWith("aim="))is { } aim)await Aimed(w,root,aim.Split('=').ElementAtOrDefault(1),report);
   if(parts.FirstOrDefault(p=>p=="movie"||p.StartsWith("movie="))is { } movie)await Movie(w,timeMs,movie.Split('=').ElementAtOrDefault(1),report);
   if(parts.FirstOrDefault(p=>p=="tour"||p.StartsWith("tour="))is { } tour)await StudioTour.RunAsync(w,root,timeMs,tour.Split('=').ElementAtOrDefault(1),report);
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
 // The Render options and each of their lists side by side, drawn without opening a popup (Windows would move one onto the user's screen).
 static void RenderMenuPicture(StudioWindow w,string file)
 {
  static ContextMenu Laid(IEnumerable<MenuItem> items){var m=new ContextMenu();foreach(var i in items)m.Items.Add(i);m.Measure(new(double.PositiveInfinity,double.PositiveInfinity));m.Arrange(new(m.DesiredSize));m.UpdateLayout();return m;}
  var menus=new List<ContextMenu>{Laid(w.RenderOptionItems())};foreach(var option in w.RenderOptionItems()){var items=option.Items.OfType<MenuItem>().ToArray();option.Items.Clear();menus.Add(Laid(items));}
  var width=menus.Sum(m=>m.ActualWidth+16)+16;var height=menus.Max(m=>m.ActualHeight)+32;var v=new DrawingVisual();
  using(var dc=v.RenderOpen()){dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(20,20,20)),null,new(0,0,width,height));var x=16d;foreach(var m in menus){dc.DrawRectangle(new VisualBrush(m){Stretch=Stretch.None},null,new(x,16,m.ActualWidth,m.ActualHeight));x+=m.ActualWidth+16;}}
  var b=new RenderTargetBitmap((int)(width*1.5),(int)(height*1.5),144,144,PixelFormats.Pbgra32);b.Render(v);var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);
 }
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
 // What the match shows and what it lacks: the rows, the panel that lists them and the line in the Render window.
 static async Task Gaps(StudioWindow w,string root,List<object> report)
 {
  report.Add(new{Kind="gaps",Line=MatchGaps.Line(MatchGaps.Rows),Rows=MatchGaps.Rows.Select(g=>new{g.Kind,g.Text,Mark=MatchGaps.Label(g.Mark),g.Note})});
  foreach(var (name,window) in new (string,Window)[]{("gaps-panel",new MatchGapsWindow(w)),("gaps-render-dialog",new RenderDialog(w,"Shot 1",4000,"Player",6000){PresetPrompt=_=>null})})
  {
   window.ShowActivated=false;window.ShowInTaskbar=false;window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Show();
   try{await Task.Delay(300);SaveWindow(window,Path.Combine(root,name+".png"));}finally{window.Close();}
  }
 }
 // The Player camera outside the body: Follow, Follow from the front and Wide of the player whose kill is nearest to the asked time.
 // Managed = live objects and garbage not collected yet; Private also holds the graphics driver's and native memory.
 static object MemoryMb(){using var p=System.Diagnostics.Process.GetCurrentProcess();return new{Managed=GC.GetTotalMemory(false)>>20,Heap=GC.GetGCMemoryInfo().TotalCommittedBytes>>20,Private=p.PrivateMemorySize64>>20,WorkingSet=p.WorkingSet64>>20,Peak=p.PeakWorkingSet64>>20};}
 // Every player of the open match through their own camera, then the shot camera beside one of them: roster, strip, bodies, arms and map.
 static async Task Roster(StudioWindow w,Func<string,Task> shot,long at,List<object> report)
 {
  var match=w.MatchForChecks;var map=ReplayPacks.MapFor(w.Replay)!;
  report.Add(new{Kind="match",Players=match.Players.Count,Rounds=match.Rounds.Count,Kills=match.Kills.Count,w.Replay.MapName,FlatMap=map.Flat,MissingAgents=w.Replay.StandIns?.Agents,w.Replay.VersionTested,Note=StudioLauncher.StandInNote(w.Replay,map),Memory=MemoryMb()});
  foreach(var player in match.Players)
  {
   var alive=match.AliveIntervals(player.Index).Where(a=>a.End-a.Start>2000).OrderBy(a=>Math.Abs((a.Start+a.End)/2-at)).FirstOrDefault();if(alive.End==0){report.Add(new{Kind="roster",player.Index,player.AgentCodename,Seen=false});continue;}
   w.SelectTab(1);w.SelectPlayer(player.Index);w.SeekTo((alive.Start+alive.End)/2);await shot($"player-{player.Index}");
   report.Add(new{Kind="roster",player.Index,player.AgentCodename,player.Team,Seen=true,w.TimeMs,Equipment=match.EquipmentAt(player.Index,w.TimeMs),Strip=w.PlayerRows.RowRectForChecks(player.Index) is not null,Frame=w.Current is not null,Memory=MemoryMb()});
  }
  var kill=match.Kills.OrderBy(k=>Math.Abs(k.TimeMs-at)).FirstOrDefault();if(kill is null)return;
  w.SelectTab(1);w.SelectPlayer(kill.Victim);w.SeekTo(kill.TimeMs-1500);w.SetPlayerView(PlayerView.Follow);await shot("follow-victim");w.SelectPlayer(kill.Killer);w.SeekTo(kill.TimeMs-300);await shot("follow-killer");
 }
 static async Task PlayerViews(StudioWindow w,string root,Func<string,Task> shot,long at,List<object> report)
 {
  var kill=w.ClipSource().Kills.OrderBy(k=>Math.Abs(k.StartMs-at)).First();w.SelectTab(1);w.SelectPlayer(kill.Player);w.SeekTo(kill.StartMs-120);w.ShowPropertySection("camera");
  foreach(var (name,view,angle) in new[]{("follow",PlayerView.Follow,0d),("follow-front",PlayerView.Follow,180d),("wide",PlayerView.Wide,-35d)})
  {
   w.SetPlayerView(view);w.EditPlayerView(PlayerViewOffsets.DefaultOf(view) with{AngleDeg=angle},null);var frame=w.Current!;var eye=MatchData.LoadBundled().PovCameraOrLastValid(kill.Player,w.TimeMs,90).Pose;
   report.Add(new{Kind="player_view",View=name,kill.Player,w.TimeMs,frame.FollowedGuid,EyeToCameraCm=Math.Round(Math.Sqrt(Math.Pow(frame.Camera.X-eye.X,2)+Math.Pow(frame.Camera.Y-eye.Y,2)+Math.Pow(frame.Camera.Z-eye.Z,2)),1)});await shot("view-"+name);
   var picture=await w.Gpu.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false);Save(picture,1280,720,Path.Combine(root,$"view-{name}-export.png"));
  }
  // Every frame of the seconds around the kill: how far the camera moves between two of them at 60 fps.
  foreach(var view in new[]{PlayerView.Follow,PlayerView.Wide})
  {
   w.SetPlayerView(view);double worst=0,turn=0;CameraPose? last=null;var watch=Stopwatch.StartNew();var frames=0;
   for(var t=kill.StartMs-2000d;t<kill.StartMs+1000;t+=1000/60d){var c=w.OutsideFrame(kill.Player,t)!.Camera;frames++;if(last is { } l){worst=Math.Max(worst,Math.Sqrt(Math.Pow(c.X-l.X,2)+Math.Pow(c.Y-l.Y,2)+Math.Pow(c.Z-l.Z,2)));turn=Math.Max(turn,Math.Abs(Math.IEEERemainder(c.Yaw-l.Yaw,360)));}last=c;}
   report.Add(new{Kind="player_view_motion",View=view.ToString(),Frames=frames,WorstStepCm=Math.Round(worst,1),WorstTurnDeg=Math.Round(turn,2),MsPerFrame=Math.Round(watch.Elapsed.TotalMilliseconds/frames,2)});
  }
  w.SetPlayerView(PlayerView.FirstPerson);await shot("view-first-person");
 }
 // Every included look shader on the player camera (with its gun) in the viewport, an export and one traced frame; then a saved edit, an edit
 // with a mistake in it, and undo back to the picture from before.
 static async Task Shaders(StudioWindow w,string root,Func<string,Task> shot,Func<Task> settle,long at,string? only,List<object> report)
 {
  static double Difference(byte[] a,byte[] b){double sum=0;for(var i=0;i<a.Length;i+=4)sum+=Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2]);return sum/(a.Length/4*3d);}
  async Task Wait(Func<bool> done){for(var i=0;i<100&&!done();i++){w.Gpu.Invalidate();await Task.Delay(50);}}
  RenderSettings.Quality=0;w.SelectTab(1);w.SeekTo(at);w.ShowPropertySection("look");async Task<byte[]> Export()=>await w.Gpu.CaptureExportFrameAsync(w.Current!,1280,720,CancellationToken.None,includeFirstPersonOverlay:true);
  await settle();var plain=await Export();Save(plain,1280,720,Path.Combine(root,"shader-none-export.png"));var plainTrace=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,640,360,16);Save(plainTrace,640,360,Path.Combine(root,"shader-none-traced.png"));
  foreach(var name in LookShaders.List().Where(n=>only is null||n==only))
  {
   w.SetLookShader(new(name));await settle();if(LookShaders.Error is { } bad)throw new InvalidDataException(name+" does not compile: "+bad);var live=w.Gpu.LastLookStages;await shot("shader-"+name);
   var picture=await Export();Save(picture,1280,720,Path.Combine(root,$"shader-{name}-export.png"));var exported=w.Gpu.LastLookStages;var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,640,360,16);Save(traced,640,360,Path.Combine(root,$"shader-{name}-traced.png"));
   report.Add(new{Kind="shader",Name=name,Viewport=live,Export=exported,Traced=w.Gpu.LastLookStages,ExportDifference=Math.Round(Difference(plain,picture),2),TracedDifference=Math.Round(Difference(plainTrace,traced),2),Fields=LookShaders.Current!.Params.Count});
   if(live is null||exported!=live)throw new InvalidDataException(name+" was not drawn the same way everywhere.");
  }
  if(only is not null){w.SetLookShader(null);return;}w.SetLookShader(new("noir"));await settle();var noir=await Export();var file=LookShaders.PathOf("noir");var source=File.ReadAllText(file);var compiled=LookShaders.SourceVersion;
  File.WriteAllText(file,source.Replace("return col;","return vec3(0.0,1.0,0.0);"));await Wait(()=>LookShaders.SourceVersion!=compiled);await settle();var green=await Export();
  compiled=LookShaders.SourceVersion;File.WriteAllText(file,source.Replace("return col;","return colour_that_is_not_there;"));await Wait(()=>LookShaders.Error is not null);await settle();var kept=await Export();var message=LookShaders.Error;await shot("shader-mistake");
  File.WriteAllText(file,source);await Wait(()=>LookShaders.Error is null);await settle();var back=await Export();
  report.Add(new{Kind="shader_edit",SavedEditDifference=Math.Round(Difference(noir,green),2),MistakeKeepsLastPicture=green.AsSpan().SequenceEqual(kept),Message=message,RestoredSame=noir.AsSpan().SequenceEqual(back)});
  if(message is null||!green.AsSpan().SequenceEqual(kept)||!noir.AsSpan().SequenceEqual(back))throw new InvalidDataException("Editing the shader file did not behave as expected.");
  w.SetLookShader(null);await settle();var none=await Export();report.Add(new{Kind="shader_off",Same=plain.AsSpan().SequenceEqual(none)});if(!plain.AsSpan().SequenceEqual(none))throw new InvalidDataException("Without a shader the picture is not the one from before.");
 }
 // The kill feed and a caption in the viewport, in a wide and a vertical render frame, and a short faded clip.
 static async Task Titles(StudioWindow w,string root,Func<string,Task> shot,List<object> report)
 {
  var kills=w.MatchForChecks.Kills;var busiest=kills.OrderByDescending(k=>kills.Count(o=>o.TimeMs<=k.TimeMs&&o.TimeMs>k.TimeMs-FrameTitles.FeedMs+700)).First();var at=busiest.TimeMs+250;RenderSettings.Quality=0;w.SelectTab(1);w.SelectPlayer(busiest.Killer);w.SeekTo(at);w.ShowPropertySection("overlays");
  w.SetTitles(new(){KillFeed=true,Caption="Round 4  Match point"},"Titles set by a check.");await shot("titles-viewport");var rows=w.TitlesOverlayForChecks!.RowsShown;
  async Task Still(string name,int width,int height){w.SetOutputSize((width,height));await w.RenderStillAsync(false);File.Move(w.LastRenderPath!,Path.Combine(root,name+".png"));}
  await Still("titles-wide",1920,1080);await Still("titles-vertical",1080,1920);w.SetOutputSize((1920,1080));
  report.Add(new{Kind="titles",At=at,Rows=rows.Select(r=>new{r.Kill.KillerName,r.Kill.VictimName,r.Kill.Weapon,r.Kill.Gun,r.Kill.Headshot,r.Kill.Wallbang,Alpha=Math.Round(r.Alpha,3),Top=Math.Round(r.Top,3)})});if(rows.Length==0)throw new InvalidDataException("No kill feed rows were shown.");
  w.SetTitles(CineTitles.None,"Titles removed by a check.");w.ProgressOverlay.Hide();
 }
 // "Find a command", then four campath keys: two of them dragged together, copied and pasted, and undone.
 static async Task KeyEditing(StudioWindow w,Func<string,Task> shot,long at,List<object> report)
 {
  w.SelectTab(0);foreach(var ms in new[]{-3000L,-1500,1000,2500}){w.SeekTo(at+ms);w.AddKey();}w.Timeline.Fit(at-5000,at+9000);w.SeekTo(at);
  w.FindCommand();var search=w.CommandSearchForChecks??throw new InvalidOperationException("Find a command did not open.");search.Type("depth");await shot("find-command");var found=search.Results.Select(r=>r.Path+" › "+r.Label).ToArray();search.Type("round 5");search.RunFirst();var went=w.TimeMs;var round=w.MatchForChecks.Rounds.First(r=>r.Number==5).StartMs;w.SeekTo(at);
  var keys=w.Editor.Active.Keys.ToArray();long[] Times()=>[..w.Editor.Active.Keys.Select(k=>k.TimeMs)];var before=Times();w.Timeline.SelectCameraKeys([keys[0].Id,keys[1].Id]);w.CopyCameraKeys();w.SeekTo(at+4000);w.PasteCameraKeys();var pasted=Times();await shot("keys-pasted");w.UndoAny();var undone=Times();
  w.Timeline.SelectCameraKeys([keys[2].Id,keys[3].Id]);w.Editor.MoveKeys([keys[2].Id,keys[3].Id],1500);await shot("keys-moved");var moved=Times();w.UndoAny();
  report.Add(new{Kind="editing",Found=found,WentTo=went,Round=round,Before=before,Pasted=pasted,Moved=moved,Commands=w.CommandsForChecks});
  if(found.Length==0||went!=round||!undone.SequenceEqual(before)||!Times().SequenceEqual(before)||pasted.Length!=6||pasted[4]!=at+4000||moved[3]!=at+4000)throw new InvalidDataException("Editing several camera keys did not behave as expected.");
 }
 // A campath that keeps a running player in view, in the middle and then to the left.
 static async Task LooksAt(StudioWindow w,Func<string,Task> shot,long at,List<object> report)
 {
  var match=w.MatchForChecks;System.Windows.Media.Media3D.Point3D Place(int p,long ms)=>match.Sample(p,at+ms)!.Value.NativeRootCm;var who=Enumerable.Range(0,match.Players.Count).Where(p=>p!=match.RecordingPlayer&&match.Sample(p,at) is {Alive:true}&&match.Sample(p,at+3000) is {Alive:true}).OrderByDescending(p=>(Place(p,3000)-Place(p,0)).Length).First();
  w.SelectTab(0);var start=Place(who,0);var end=Place(who,3000);foreach(var (ms,p,side) in new[]{(0L,start,-420d),(3000L,end,420d)}){w.SeekTo(at+ms);w.SetFreePoseForChecks(new(p.X+side,p.Y+300,p.Z+160,0,0,0,70));w.AddKey();}
  w.SetLookAt(new(){Target=FocusTracking.PlayerTarget(who)});w.ShowPropertySection("camera");var places=new List<object>();foreach(var ms in new[]{0L,1500,3000}){w.SeekTo(at+ms);await shot("lookat-"+ms);places.Add(new{Ms=ms,Camera=w.Current!.Camera});}
  w.SetLookAt(w.Editor.Active.LookAt! with{X=-.25});w.SeekTo(at+1500);await shot("lookat-left");report.Add(new{Kind="lookat",Player=who,Moved=(end-start).Length,Places=places,Status=w.StatusText});w.UndoAny();w.UndoAny();if(w.Editor.Active.LookAt is not null)throw new InvalidDataException("Look at was not undone.");
 }
 // The animation library on an actor in front of the camera: searching, previewing, adding, holding longer and replacing. A still rendered
 // while a preview runs must be the still without it.
 static async Task Animations(StudioWindow w,string root,Func<string,Task> shot,long at,List<object> report)
 {
  RenderSettings.Quality=0;w.SelectTab(0);w.SeekTo(at);var actor=w.ObjectPanel.AddActor()??throw new InvalidDataException("No actor could be added.");w.SetOutputSize((960,540));
  async Task<byte[]> Still(){await w.RenderStillAsync(false);w.ProgressOverlay.Hide();return File.ReadAllBytes(w.LastRenderPath!);}
  var plain=await Still();w.OpenAnimations();var library=w.AnimationsForChecks??throw new InvalidDataException("The animation library did not open.");library.ShowFitting=true;var fits=library.Shown.Count;await shot("animations-open");
  library.ShowFitting=false;var all=library.Shown.Count;var pictures=new List<string>();
  foreach(var (find,clip,seconds) in new[]{("orb","orb",1.5),("ability","TP_Core_Grenade_Idle_UB",1.0),("defuse","defuse",3.0),("resurrect","TP_Phoenix_S0_X_Resurrect",.5),("heavy","TP_Core_Death_Body_Front_LG",1.2),("knife heavy","TP_Core_Melee_S0_Alt_Attack_UB",.7)})
  {library.Search(find);if(library.Shown.FirstOrDefault(e=>e.Clip==clip) is not { } entry){pictures.Add("missing "+clip);continue;}library.Pick(entry);library.ShowAt(seconds);await shot("animations-"+pictures.Count);pictures.Add(entry.Label+(entry.For is { } f?" for "+f:""));}
  library.Search("orb");library.Pick(library.Shown.First(e=>e.Clip=="orb"));library.ShowAt(1);var during=await Still();
  library.SetLength(6);library.Put(false);ActorAction[] Actions()=>[..w.ObjectPanel.Selected!.Actor!.Actions??[]];var added=Actions();library.Search("flinch");library.Pick(library.Shown[0]);library.Put(true);var replaced=Actions();w.UndoAny();var undone=Actions();w.SeekTo(at+3000);library.Close();await shot("animations-held");
  report.Add(new{Kind="animations",Fits=fits,All=all,Previews=pictures,SameStill=plain.AsSpan().SequenceEqual(during),Added=added,Replaced=replaced,Undone=undone});
  if(!plain.AsSpan().SequenceEqual(during))throw new InvalidDataException("The preview changed a rendered still.");if(added is not [{Clip:"orb"} one]||one.EndMs!=one.TimeMs+6000||replaced.Length!=1||replaced[0].TimeMs!=one.TimeMs||replaced[0].Clip=="orb"||!undone.SequenceEqual(added)||fits<20||all<=fits||SceneActors.Preview is not null)throw new InvalidDataException("The animation library did not behave as expected.");
 }
 // The Render clips window, then two short clips through it: slowed down, seen from behind and joined.
 static async Task RenderedClips(StudioWindow w,string root,long at,List<object> report)
 {
  var source=w.ClipSource();foreach(var pick in new[]{null,source.Moments.FirstOrDefault()})
  {
   var dialog=new ClipsDialog(w,source,pick){ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top};
   dialog.Show();try{await Task.Delay(300);SaveWindow(dialog,Path.Combine(root,pick is null?"clips-window.png":"clips-window-moment.png"));}finally{dialog.Close();}
  }
  var kills=source.Kills.OrderBy(k=>Math.Abs(k.StartMs-at)).DistinctBy(k=>k.Player).Take(2).ToArray();var plan=ClipPlanner.Build(kills,.3,.2,source.FirstMs,source.LastMs);
  string State(){var p=w.SnapshotForChecks();return JsonSerializer.Serialize(new{p.PlayerView,p.SelectedActorId,p.SelectedPlayer,Curve=RenderSettings.TimeCurve,RenderSettings.ExportWidth,RenderSettings.ExportHeight,Fps=RenderSettings.FrameRate.ToString(),Format=RenderSettings.Format.ToString(),w.TimeMs});}
  var before=State();var watch=Stopwatch.StartNew();var files=await w.RenderClipsAsync(new ClipsDialog.Request(plan,PlayerView.Follow,false,1,true,new("Small",640,360,"30","h264")));var after=State();
  report.Add(new{Kind="clips",Files=files.Select(Path.GetFileName),Seconds=Math.Round(watch.Elapsed.TotalSeconds,1),Folder=files.Count==0?null:Directory.GetFiles(Path.GetDirectoryName(files[0])!).Select(f=>new{Name=Path.GetFileName(f),new FileInfo(f).Length}),Restored=before==after,Before=before,After=after,Status=w.StatusText});
  if(files.Count!=plan.Length)throw new InvalidDataException("Not every clip was rendered: "+w.StatusText);if(before!=after)throw new InvalidDataException("Rendering clips changed the project or the render settings.");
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
