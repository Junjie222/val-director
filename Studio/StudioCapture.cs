using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --capture-studio <new-dir> [replay-ms] [ui|lighting|all|timeline]: opens the studio editor off-screen in a sandboxed project and saves
// full-window screenshots (GPU viewport included) of each properties page, and/or same-camera lighting comparisons (live raster and
// path-traced) for the map sun, the old sun-only custom lighting, the relit custom sun and the sunbeam/dust preset. Never touches the
// user's projects, keybinds or layout.
static class StudioCapture
{
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 public static async Task RunAsync(string root,long timeMs,string mode="ui")
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Studio capture output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
  RenderSettings.OutputFolder=Path.Combine(sandbox,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"UI capture",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1920;w.Height=1080;w.Show();
  var report=new List<object>();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SeekTo(timeMs);
   async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(250);}
   async Task Shot(string name){await Settle();await DollyVerification.CaptureAsync(w,Path.Combine(root,name+".png"));}
   if(mode is "ui" or "all")
   {
    await Shot("studio-default");
    foreach(var section in w.PropertySectionsForChecks){w.ShowPropertySection(section);await Shot("studio-"+section);}
   }
   if(mode=="timeline")await TimelineKeys(w,root,Settle,report);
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
 // timeline mode: the default Studio layout with a 2-key campath and 3, then 5 animated Look properties (2 keys each); each state is a
 // full-window capture plus a crop of the timeline panel, with the lane rows and the scroller's content vs viewport height.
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
