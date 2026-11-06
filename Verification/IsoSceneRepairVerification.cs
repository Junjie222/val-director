using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Serial native checks for a fixed Iso-arena regression frame and the scene-authoring workflow.
static class IsoSceneRepairVerification
{
 static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
 {if(root is T item)yield return item;for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;}
 static string Hash(byte[] pixels)=>Convert.ToHexString(SHA256.HashData(pixels)).ToLowerInvariant();
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])n++;return n;}
 static void Save(byte[] pixels,int width,int height,string file)
 {var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);image.Freeze();var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));NativeStage.WriteAtomicFile(file,png.Save);}
 static (int Colours,double Deviation) Region(byte[] pixels,int width,int x0,int y0,int x1,int y1)
 {
  var colours=new HashSet<int>();double sum=0,sum2=0;var count=0;
  for(var y=y0;y<y1;y+=2)for(var x=x0;x<x1;x+=2){var i=(y*width+x)*4;var b=pixels[i];var g=pixels[i+1];var r=pixels[i+2];colours.Add((r>>3)<<10|(g>>3)<<5|b>>3);var l=.2126*r+.7152*g+.0722*b;sum+=l;sum2+=l*l;count++;}
  return(colours.Count,Math.Sqrt(Math.Max(0,sum2/count-Math.Pow(sum/count,2))));
 }
 internal static async Task RunAsync(string root)
 {
  if(File.Exists(root)||Directory.Exists(root))throw new IOException("Use a new Iso/scene verification output directory.");
  if(!NativePlacement.Offscreen)throw new InvalidOperationException("Iso/scene verification requires MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<object>();var frames=new List<object>();var stats=new Dictionary<string,object>();var complete=false;string? failure=null;StudioWindow? window=null;
  void Check(bool condition,string label){checks.Add(new{Passed=condition,Name=label});if(!condition)throw new InvalidDataException(label);}
  try
  {
   SceneEnvironmentVerification.Run(Path.Combine(root,"scene-cpu.json"));
   var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keys");RenderSettings.OpenFolderWhenDone=false;RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.RestoreComposition(new());RenderSettings.Quality=0;RenderSettings.Size=0;
   var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Iso and scene repair acceptance",ReplayViewerLauncher.BundledReplay);var match=MatchData.LoadBundled();var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);window=w;
   w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=1000;w.Show();await PlayerVisibilityVerification.Settle(w);
   Check(w.GpuFailure is null,"The real native studio presents GPU frames.");w.Gpu.ShowCampaths=false;w.SetViewportMode(ViewportDisplayMode.Lit);w.SelectTab(1);w.SelectPlayer(match.Players.Single(p=>p.CharacterGuid==1204).Index);w.SetLens(103);
   foreach(var time in new long[]{522500,524000,525378,525900,526300})
   {
    w.SeekTo(time);var frame=w.Current??throw new InvalidDataException("Iso frame missing.");Check(frame.TimeMs==time&&frame.PovCharacterGuid==1204,"Exact recorded Iso POV at "+time);
    if(time==525378){var info=GeneralPovWeapon.PoseInfo(frame)??throw new InvalidDataException("Recorded skin pose missing.");Check(info.CosmeticKey==CircleHipSightCompatibility.Key&&info.SightCompatibilityRigidTriangles==82,"Actual Studio frame uses the recorded Circle skin and repaired hip geometry.");}
    var pixels=await w.Gpu.CaptureExportFrameAsync(frame,960,540,CancellationToken.None,true,composition:new()).WaitAsync(TimeSpan.FromMinutes(2));Save(pixels,960,540,Path.Combine(root,"iso-"+time+"-raster.png"));
    frames.Add(new{TimeMs=time,frame.Camera,w.Gpu.LastAbilityCoversDrawn,w.Gpu.LastAbilityRealmDrawn,PixelsSha256=Hash(pixels)});
    if(time==525378)
    {
     Check(w.Gpu.LastAbilityCoversDrawn==3&&w.Gpu.LastAbilityRealmDrawn,"The reported frame retains the three recorded cover placements and arena.");
     var region=Region(pixels,960,15,30,340,300);stats["WallRegion"]=new{region.Colours,region.Deviation};Check(region.Colours>24&&region.Deviation>10,"The reported left wall has textured luminance detail rather than a flat purple fill.");
     var full=await w.Gpu.CaptureExportFrameAsync(frame,1920,1080,CancellationToken.None,true,composition:new());Save(full,1920,1080,Path.Combine(root,"iso-525378-raster-1920.png"));
     var previousSight=Environment.GetEnvironmentVariable("MVM_CIRCLE_RIGID_SIGHT_COMPAT_OFF");byte[] raised;
     try{Environment.SetEnvironmentVariable("MVM_CIRCLE_RIGID_SIGHT_COMPAT_OFF","1");raised=await w.Gpu.CaptureExportFrameAsync(frame,1920,1080,CancellationToken.None,true,composition:new());}
     finally{Environment.SetEnvironmentVariable("MVM_CIRCLE_RIGID_SIGHT_COMPAT_OFF",previousSight);}
     Save(raised,1920,1080,Path.Combine(root,"iso-525378-raised-sight-control.png"));Check(Changed(full,raised)>20,"The exact reported first-person image visibly clears the rigid raised post.");
     var trace=await w.Gpu.CapturePathTracedFrameAsync(frame,1920,1080,64,viewmodel:true,composition:new()).WaitAsync(TimeSpan.FromMinutes(4));Save(trace,1920,1080,Path.Combine(root,"iso-525378-traced-1920-64.png"));
     var traceRegion=Region(trace,1920,30,60,680,600);Check(traceRegion.Colours>24&&traceRegion.Deviation>10,"Traced export retains the wall pattern rather than reverting to flat colour.");stats["TracedWallRegion"]=new{traceRegion.Colours,traceRegion.Deviation};
     var realmFog=new CompositionSettings{CustomFog=true,FogEnabled=true,FogHeightCm=frame.Camera.Z,FogDensity=3,FogRed=.65,FogGreen=.7,FogBlue=.8};
     var fogged=await w.Gpu.CaptureExportFrameAsync(frame,960,540,CancellationToken.None,true,composition:realmFog);Check(Changed(pixels,fogged)>100,"Authored fog works at the arena's actual deep world height while native map fog remains excluded.");Save(fogged,960,540,Path.Combine(root,"iso-authored-fog.png"));
    }
   }
   foreach(var probe in new[]{(Name:"ads",Time:274080L),(Name:"inspect",Time:287107L)})
   {
    w.SelectPlayer(3);w.SeekTo(probe.Time);var probeFrame=w.Current!;var actual=await w.Gpu.CaptureExportFrameAsync(probeFrame,960,540,CancellationToken.None,true,composition:new());
    var previous=Environment.GetEnvironmentVariable("MVM_CIRCLE_RIGID_SIGHT_COMPAT_OFF");byte[] control;
    try{Environment.SetEnvironmentVariable("MVM_CIRCLE_RIGID_SIGHT_COMPAT_OFF","1");control=await w.Gpu.CaptureExportFrameAsync(probeFrame,960,540,CancellationToken.None,true,composition:new());}
    finally{Environment.SetEnvironmentVariable("MVM_CIRCLE_RIGID_SIGHT_COMPAT_OFF",previous);}
    Check(actual.SequenceEqual(control),"The rigid hip-fire repair leaves recorded "+probe.Name+" GPU pixels unchanged.");Save(actual,960,540,Path.Combine(root,"sight-"+probe.Name+"-preserved.png"));
   }
   // Main-workspace scene controls must author the scene even with viewport grading disabled.
   w.SelectTab(0);w.SeekTo(390772);w.SetFreePoseForChecks(new(6500,-3064.270945,1167.275710,90,0,0,85));w.SetCompositionForChecks(new(){PreviewEnabled=false});w.Properties.Select("scene");w.SceneEnvironment.SelectElement(0);w.Refresh();await PlayerVisibilityVerification.Settle(w);
   var scene=w.SceneEnvironment;
   T Control<T>(string name) where T:FrameworkElement=>Find<T>(scene).Single(c=>c.Name==name);
   void Click(string name)=>Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   var neutral=await w.Gpu.CaptureGpuPixelsAsync();Click("SceneSunPreset2");var sun=scene.Capture();Check(sun.CustomLighting&&!sun.PreviewEnabled,"A Sun preset enables scene lighting without enabling viewport grading.");w.Refresh();await PlayerVisibilityVerification.Settle(w);var sunPixels=await w.Gpu.CaptureGpuPixelsAsync();Check(Changed(neutral.Pixels,sunPixels.Pixels)>100,"The Sun preset visibly changes the live viewport while Show look is off.");
   var beforeAzimuth=sun.SunAzimuth;var sky=Control<SunPlacementMap>("SceneSunSky");var presentation=PresentationSource.FromVisual(w)??throw new InvalidOperationException("Missing native presentation source.");sky.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,presentation,Environment.TickCount,Key.Right){RoutedEvent=Keyboard.KeyDownEvent});Check(scene.Capture().SunAzimuth!=beforeAzimuth,"The sun placement map responds to a real routed direction key.");
   Click("SceneSunFromCamera");var fromCamera=scene.Capture();var direction=GpuWorldRenderer.EnvironmentSunDirection(fromCamera,new(0,0,-1));var facing=NativeStage.CameraBasis(w.Current!.Camera).Forward;Check(System.Windows.Media.Media3D.Vector3D.DotProduct(-direction,facing)>.999,"Place sun where camera looks uses the actual native camera direction.");
   Click("SceneSunPreset1");await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-scene-sun.png"));
   w.Refresh();await PlayerVisibilityVerification.Settle(w);var beforeFog=await w.Gpu.CaptureGpuPixelsAsync();
   scene.SelectElement(1);Click("SceneFogPreset2");Click("SceneFogAtCamera");var fog=scene.Capture();Check(fog.CustomFog&&fog.FogEnabled&&!fog.PreviewEnabled&&Math.Abs(fog.FogHeightCm-w.Current!.Camera.Z)<.001,"Fog preset and camera-height placement author scene fog independently of grading.");w.Refresh();await PlayerVisibilityVerification.Settle(w);var fogPixels=await w.Gpu.CaptureGpuPixelsAsync();Check(Changed(beforeFog.Pixels,fogPixels.Pixels)>100,"Scene fog visibly changes the live viewport with the same Sun settings.");await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-scene-fog.png"));
   w.Properties.Select("look");w.UpdateLayout();var compositionBefore=scene.Capture();Find<Button>(w.Composition).Single(b=>b.Name=="CompositionReset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(scene.Capture()==SceneEnvironmentEdits.PreserveEnvironment(compositionBefore,new CompositionSettings{PreviewEnabled=false}),"Resetting render composition preserves the authored Sun and Fog.");
   Check(w.SaveProject(),"Scene settings save through the actual project workflow.");var reopened=store.Open(session.PathName,match.DurationMs).Project;Check(CompositionState.Read(reopened.Composition)==scene.Capture(),"Scene Sun/Fog values survive saving and reopening the project.");
   var dialog=new RenderDialog(w,"Work area",100,"Selected player",100,allowBoth:true){ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left+40,Top=NativePlacement.Top+40};dialog.Show();try{dialog.UpdateLayout();var names=Find<FrameworkElement>(dialog).Select(e=>e.Name).ToArray();Check(!names.Contains("CompositionCustomLighting")&&!names.Contains("CompositionCustomFog")&&!names.Contains("SceneSunEnabled"),"Render contains no Sun/Fog authoring controls.");Check(!names.Contains("CompositionExposure")&&names.Contains("RenderConfirm")&&names.Contains("RenderQuality"),"Render holds output settings only; the look is edited live in the workspace.");}finally{dialog.Close();}
   stats["Environment"]=new{Sun=sun,Fog=fog,LiveSunChangedPixels=Changed(neutral.Pixels,sunPixels.Pixels),LiveFogChangedPixels=Changed(beforeFog.Pixels,fogPixels.Pixels)};complete=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   if(window is { } w){w.StopPlayback();w.AbortOpen();}
   NativeStage.WriteAtomicFile(Path.Combine(root,"iso-scene-verification.json"),s=>JsonSerializer.Serialize(s,new{Passed=complete,Complete=complete,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(IsoSceneRepairVerification).Assembly.Location),Checks=checks,Frames=frames,Stats=stats,Scope="Actual offscreen GPU images at reported Iso time and native scene authoring controls; source-derived shader translation remains distinct from native-game pixel parity."},new JsonSerializerOptions{WriteIndented=true}));
  }
 }
}
