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
 static async Task<(StudioWindow Window,Func<Task> Settle)> OpenStudio(string root,string name)
 {
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");LookPresets.Folder=Path.Combine(sandbox,"presets");
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,name,ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);if(w.Gpu.RenderCallbacks<2)throw new InvalidOperationException("Studio did not present GPU frames off-screen.");
  return (w,Settle);
 }
 static CompositionSettings Apply(CompositionSettings s,JsonObject? values)
 {
  if(values is null)return s;var merged=JsonNode.Parse(JsonSerializer.Serialize(s))!.AsObject();foreach(var p in values)merged[p.Key]=p.Value?.DeepClone();
  var read=JsonSerializer.Deserialize<CompositionSettings>(merged.ToJsonString())!;read.Validate();return read;
 }
 // The shot camera (Shot camera tab, authored pose): an explicit pose, or the recorded player camera at that time, optionally re-pitched.
 static async Task<CameraPose> ShotPose(StudioWindow w,Func<Task> settle,long t,JsonObject shot)
 {
  CameraPose pose;if(shot["Pose"] is JsonArray pa)pose=Pose(pa);else{w.SelectTab(1);w.SeekTo(t);await settle();pose=w.Current!.Camera;if(shot["PovPitch"] is JsonNode pp)pose=pose with{Pitch=(double)pp};if(shot["PovYaw"] is JsonNode py)pose=pose with{Yaw=(double)py};if(shot["Fov"] is JsonNode fv)pose=pose with{Fov=(double)fv};}
  w.SelectTab(0);w.SetFreePoseForChecks(pose);w.SeekTo(t);await settle();return w.Current!.Camera;
 }
 static CameraPose Pose(JsonArray a)=>new((double)a[0]!,(double)a[1]!,(double)a[2]!,(double)a[3]!,(double)a[4]!,(double)a[5]!,(double)a[6]!);
 // Spec: {"Width":960,"Height":540,"Shots":[{"Name":"x","TimeMs":462000,"Pose":[x,y,z,yaw,pitch,roll,fov] | null,"Pov":true,"PovPitch":-12,
 //  "Settings":{...},"Traced":0|spp,"Look":false}]}. "Pov" uses the recorded player camera at TimeMs (Player camera tab), optionally re-pitched.
 public static async Task RunShotsAsync(string root,string specPath)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Atmosphere shots output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  var spec=JsonNode.Parse(File.ReadAllText(specPath))!.AsObject();Directory.CreateDirectory(root);var log=new JsonArray();StudioWindow? w=null;
  try
  {
   var (win,settle)=await OpenStudio(root,"Atmosphere shots");w=win;var width=(int?)spec["Width"]??960;var height=(int?)spec["Height"]??540;
   foreach(var shot in spec["Shots"]!.AsArray().Select(x=>x!.AsObject()))
   {
    var name=(string)shot["Name"]!;var t=(long)shot["TimeMs"]!;var pose=await ShotPose(w,settle,t,shot);var frame=w.Current!;var settings=Apply(new CompositionSettings(),shot["Settings"] as JsonObject);var spp=(int?)shot["Traced"]??0;var clock=System.Diagnostics.Stopwatch.StartNew();
    var px=spp>0?await w.Gpu.CapturePathTracedFrameAsync(frame,width,height,spp,null,false,settings):await w.Gpu.CaptureExportFrameAsync(frame,width,height,CancellationToken.None,false,null,settings);
    Save(px,width,height,Path.Combine(root,name+".png"));var r=w.Gpu.Renderer;
    log.Add(new JsonObject{["Name"]=name,["Pose"]=new JsonArray(pose.X,pose.Y,pose.Z,pose.Yaw,pose.Pitch,pose.Roll,pose.Fov),["TimeMs"]=t,["Traced"]=spp,["Ms"]=clock.Elapsed.TotalMilliseconds,["RainParticles"]=r?.LastRainParticles,["SplashCells"]=r?.LastSplashCells,["CoverRenders"]=r?.CoverRenders});
   }
  }
  finally{File.WriteAllText(Path.Combine(root,"shots.json"),log.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));w?.Close();}
 }
}
static partial class AtmosphereVerification
{
 public static Task RunAsync(string root)=>throw new NotImplementedException("Atmosphere verification is being written.");
}
