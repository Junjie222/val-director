using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --verify-atmosphere <new-dir>: sky clouds, moon night and rain weather. --atmosphere-shots <new-dir> <spec.json>: development stills
// (raster and traced) for any set of Scene settings and camera poses, used to tune the looks.
static partial class AtmosphereVerification
{
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static async Task<(StudioWindow Window,Func<Task> Settle,CineProjectStore Store,CineProjectSession Session)> OpenStudio(string root,string name)
 {
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");LookPresets.Folder=Path.Combine(sandbox,"presets");
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,name,ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);if(w.Gpu.RenderCallbacks<2)throw new InvalidOperationException("Studio did not present GPU frames off-screen.");
  return (w,Settle,store,session);
 }
 static CompositionSettings Apply(CompositionSettings s,JsonObject? values)
 {
  if(values is null)return s;var merged=JsonNode.Parse(JsonSerializer.Serialize(s))!.AsObject();foreach(var p in values)merged[p.Key]=p.Value?.DeepClone();
  var read=JsonSerializer.Deserialize<CompositionSettings>(merged.ToJsonString())!;read.Validate();return read;
 }
 // The shot camera (Shot camera tab, authored pose): an explicit pose, or the recorded player camera at that time, optionally re-pitched.
 static async Task<CameraPose> ShotPose(StudioWindow w,Func<Task> settle,long t,JsonObject shot)
 {
   var pov=(bool?)shot["Pov"]??false;if(pov){w.SelectTab(1);w.SeekTo(t);await settle();}
  CameraPose pose;if(shot["Pose"] is JsonArray pa)pose=Pose(pa);else{w.SelectTab(1);w.SeekTo(t);await settle();pose=w.Current!.Camera;if(shot["PovPitch"] is JsonNode pp)pose=pose with{Pitch=(double)pp};if(shot["PovYaw"] is JsonNode py)pose=pose with{Yaw=(double)py};if(shot["Fov"] is JsonNode fv)pose=pose with{Fov=(double)fv};}
   if(pov)return pose;
  w.SelectTab(0);w.SetFreePoseForChecks(pose);w.SeekTo(t);await settle();return w.Current!.Camera;
 }
 static CameraPose Pose(JsonArray a)=>new((double)a[0]!,(double)a[1]!,(double)a[2]!,(double)a[3]!,(double)a[4]!,(double)a[5]!,(double)a[6]!);
 // Spec: {"Width":960,"Height":540,"Shots":[{"Name":"x","TimeMs":462000,"Pose":[x,y,z,yaw,pitch,roll,fov] | null,"Pov":true,"PovPitch":-12,
  //  "Settings":{...},"Traced":0|spp,"Format":"png8"|"png16"|"exr"}]}. "Pov" uses the recorded player camera at TimeMs, optionally re-pitched.
  static async Task<DeepFrame> CaptureShotDeep(GpuReplayViewport gpu,ReplayFrame frame,int width,int height,int spp,bool pov,CompositionSettings settings,FrameDepth depth)
  {
   var quality=RenderSettings.Quality;var trace=Environment.GetEnvironmentVariable("MVM_EXPORT_PATHTRACE");var samples=Environment.GetEnvironmentVariable("MVM_EXPORT_SPP");
   try
   {
    // Use the same deep capture as the Still command, with this isolated proof's explicit per-shot sample budget.
    Environment.SetEnvironmentVariable("MVM_EXPORT_PATHTRACE",spp>0?"1":null);Environment.SetEnvironmentVariable("MVM_EXPORT_SPP",spp.ToString(System.Globalization.CultureInfo.InvariantCulture));RenderSettings.Quality=spp<=0?0:spp<=16?RenderSettings.CinematicLiteQuality:spp<=64?1:spp<=256?2:3;
    return await gpu.CaptureDeepFrameAsync(frame,width,height,depth,CancellationToken.None,pov,composition:settings);
   }
   finally{RenderSettings.Quality=quality;Environment.SetEnvironmentVariable("MVM_EXPORT_PATHTRACE",trace);Environment.SetEnvironmentVariable("MVM_EXPORT_SPP",samples);}
  }
 public static async Task RunShotsAsync(string root,string specPath)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Atmosphere shots output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  var spec=JsonNode.Parse(File.ReadAllText(specPath))!.AsObject();Directory.CreateDirectory(root);var log=new JsonArray();StudioWindow? w=null;
  try
  {
   var (win,settle,_,_)=await OpenStudio(root,"Atmosphere shots");w=win;var width=(int?)spec["Width"]??960;var height=(int?)spec["Height"]??540;
   foreach(var shot in spec["Shots"]!.AsArray().Select(x=>x!.AsObject()))
   {
     var name=(string)shot["Name"]!;var t=(long)shot["TimeMs"]!;var pose=await ShotPose(w,settle,t,shot);var pov=(bool?)shot["Pov"]??false;var frame=w.Current! with{Camera=pose};var settings=Apply(new CompositionSettings(),shot["Settings"] as JsonObject);var spp=(int?)shot["Traced"]??0;var clock=System.Diagnostics.Stopwatch.StartNew();
     if(pov&&(!frame.FirstPersonWeapon||w.Gpu.ViewmodelContent is null))throw new InvalidOperationException("POV atmosphere proof needs a visible recorded first-person weapon: "+name);
      var format=((string?)shot["Format"]??"png8").ToLowerInvariant();JsonObject? precision=null;string file;
      if(format is "png16" or "exr")
      {
       var deep=await CaptureShotDeep(w.Gpu,frame,width,height,spp,pov,settings,format=="exr"?FrameDepth.SceneLinear:FrameDepth.Display16);file=name+(format=="exr"?".exr":".png");
       var encoded=format=="exr"?OpenExr.Encode(deep.Linear!,width,height,[("comments","Bounded atmosphere still proof"),("mvmReplayMs",t.ToString(System.Globalization.CultureInfo.InvariantCulture))]):Png16.Encode(deep.Rgba16!,width,height,deep.Transparent);NativeStage.WriteAtomicFile(Path.Combine(root,file),s=>s.Write(encoded));
       var preview=deep.PreviewBgra();Save(preview.Bgra,preview.Width,preview.Height,Path.Combine(root,name+"-preview.png"));
       precision=new JsonObject{["Depth"]=deep.Depth.ToString(),["EncodedBytes"]=encoded.Length};
       if(deep.Rgba16 is { } rgba)precision["SamplesBeyond8BitGrid"]=rgba.Count(v=>v%257!=0);
       if(deep.Linear is { } linear){precision["AllFinite"]=linear.All(float.IsFinite);precision["SamplesAboveOne"]=linear.Count(v=>v>1);precision["Minimum"]=linear.Min();precision["Maximum"]=linear.Max();}
      }
      else
      {
       if(format is not ("png8" or "png"))throw new InvalidDataException("Unknown atmosphere shot format: "+format);
       var px=spp>0?await w.Gpu.CapturePathTracedFrameAsync(frame,width,height,spp,null,pov,settings):await w.Gpu.CaptureExportFrameAsync(frame,width,height,CancellationToken.None,pov,null,settings);file=name+".png";Save(px,width,height,Path.Combine(root,file));
      }
      var r=w.Gpu.Renderer;log.Add(new JsonObject{["Name"]=name,["File"]=file,["Format"]=format,["Precision"]=precision,["Pose"]=new JsonArray(pose.X,pose.Y,pose.Z,pose.Yaw,pose.Pitch,pose.Roll,pose.Fov),["TimeMs"]=t,["Traced"]=spp,["Pov"]=pov,["FirstPersonWeapon"]=frame.FirstPersonWeapon,["Viewmodel"]=pov?w.Gpu.ViewmodelAssetSequence:null,["Ms"]=clock.Elapsed.TotalMilliseconds,["RainParticles"]=r?.LastRainParticles,["SplashCells"]=r?.LastSplashCells,["CoverRenders"]=r?.CoverRenders});
   }
  }
  finally{File.WriteAllText(Path.Combine(root,"shots.json"),log.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));w?.Close();}
 }
}
