using System.Text.Json;
using System.Windows;
namespace ValorantMvm;
// --capture-lit-artifacts <new-dir> <project.mvmcine> <replay-ms> <pose>... : opens a COPY of a saved project off-screen (its composition, sun,
// clouds, fog and look are used as saved) and, per camera, writes the Lit viewport, the Material viewport and the fast raster export
// (1280x720), each also with MVM_MASK_CUTOUT_OFF=1 / MVM_RELIGHT_SEAM_OFF=1 / both, plus lightmap-debug and bake-only diagnostics.
// A pose is x,y,z,yaw,pitch,fov or look:eyeX,eyeY,eyeZ,targetX,targetY,targetZ,fov; prefix "neutral:" captures that camera with
// CustomLighting and clouds off (the control). Toggles are set in-process, so a build without them renders those variants unchanged.
static class LitArtifactCapture
{
 static readonly string[] MaskOff=["MVM_MASK_CUTOUT_OFF"],SeamOff=["MVM_RELIGHT_SEAM_OFF"],BothOff=["MVM_MASK_CUTOUT_OFF","MVM_RELIGHT_SEAM_OFF"],None=[];
 static CameraPose Parse(string text)
 {
  var inv=System.Globalization.CultureInfo.InvariantCulture;var look=text.StartsWith("look:",StringComparison.Ordinal);var v=(look?text[5..]:text).Split(',').Select(x=>double.Parse(x,inv)).ToArray();
  if(!look)return v.Length==6?new CameraPose(v[0],v[1],v[2],v[3],v[4],0,v[5]):throw new FormatException("A camera is x,y,z,yaw,pitch,fov.");
  if(v.Length!=7)throw new FormatException("look: needs eye, target and fov.");var dx=v[3]-v[0];var dy=v[4]-v[1];var dz=v[5]-v[2];
  return new(v[0],v[1],v[2],Math.Atan2(dx,dy)*180/Math.PI,Math.Atan2(dz,Math.Sqrt(dx*dx+dy*dy))*180/Math.PI,0,v[6]);
 }
 static void SavePng(byte[] px,int width,int height,string file){var image=System.Windows.Media.Imaging.BitmapSource.Create(width,height,96,96,System.Windows.Media.PixelFormats.Bgra32,null,px,width*4);image.Freeze();var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));NativeStage.WriteAtomicFile(file,png.Save);}
 static string Hash(byte[] px)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(px)).ToLowerInvariant();
 static void Env(string[] names,bool on){foreach(var n in names){var eq=n.IndexOf('=');Environment.SetEnvironmentVariable(eq<0?n:n[..eq],on?(eq<0?"1":n[(eq+1)..]):null);}}
 public static async Task RunAsync(string root,string project,long timeMs,IReadOnlyList<string> poses)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Lit artifact capture output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var sandbox=Path.Combine(root,"sandbox");var projects=Path.Combine(sandbox,"Projects");Directory.CreateDirectory(projects);
  var copy=Path.Combine(projects,Path.GetFileName(project));File.Copy(project,copy);// the source project is only read
  var store=new CineProjectStore(projects,Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");RenderSettings.OutputFolder=Path.Combine(sandbox,"renders");RenderSettings.OpenFolderWhenDone=false;
  var saved=CineProjectStore.Read(copy);var pack=ReplayPacks.ForSha(saved.Demo.Sha256)??throw new InvalidDataException("No replay pack for the project's demo "+saved.Demo.Sha256);ReplayPacks.Activate(pack);
  var session=store.Open(copy,pack.DurationMs);var w=await StudioLauncher.CreateAsync(pack.ReplayPath,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  var report=new List<object>();var quality=RenderSettings.Quality;
  try
  {
   for(var i=0;i<1200&&w.Gpu.RenderCallbacks<2&&w.GpuFailure is null;i++)await Task.Delay(50);if(w.GpuFailure is not null||w.Gpu.RenderCallbacks<2)throw new InvalidOperationException("The studio drew no GPU frames.");
   RenderSettings.Quality=0;w.Gpu.ShowCampaths=false;var user=RenderSettings.Composition with{};
   File.WriteAllText(Path.Combine(root,"composition.json"),JsonSerializer.Serialize(user,new JsonSerializerOptions{WriteIndented=true}));
   async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<200&&w.Gpu.RenderCallbacks<start+3;i++)await Task.Delay(30);await Task.Delay(300);}
   for(var k=0;k<poses.Count;k++)
   {
    var neutral=poses[k].StartsWith("neutral:",StringComparison.Ordinal);var pose=Parse(neutral?poses[k][8..]:poses[k]);var name=(neutral?"neutral":"view")+k;
    var baseLook=neutral?user with{CustomLighting=false,Clouds=false}:user;
    async Task<object> Shot(string label,CompositionSettings look,string[] env,ViewportDisplayMode mode,bool export)
    {
     Env(env,true);
     try
     {
      w.SetCompositionForChecks(look);w.SetViewportMode(mode);w.SelectTab(0);w.SeekTo(timeMs);w.SetFreePoseForChecks(pose);await Settle();await Settle();
      byte[] px;int width,height;if(export){width=1280;height=720;px=await w.Gpu.CaptureExportFrameAsync(w.Current!,1280,720,CancellationToken.None,false,composition:look).WaitAsync(TimeSpan.FromSeconds(90));}
      else{var c=await w.Gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(30));px=c.Pixels;width=c.Width;height=c.Height;}
      var file=$"{name}-{label}.png";SavePng(px,width,height,Path.Combine(root,file));
      return new{File=file,Width=width,Height=height,Sha256=Hash(px),Env=env,Mode=mode.ToString(),Export=export,Camera=w.Current?.Camera,w.Gpu.LastWorldDrawn};
     }
     finally{Env(env,false);}
    }
    var shots=new List<object>();
    if(neutral)
    {
     foreach(var (label,env) in new[]{("lit",None),("lit-repeat",None),("lit-bothoff",BothOff)})shots.Add(await Shot(label,baseLook,env,ViewportDisplayMode.Lit,false));
     foreach(var (label,env) in new[]{("export",None),("export-bothoff",BothOff)})shots.Add(await Shot(label,baseLook,env,ViewportDisplayMode.Lit,true));
    }
    else
    {
     foreach(var (label,env) in new[]{("lit",None),("lit-repeat",None),("lit-maskoff",MaskOff),("lit-seamoff",SeamOff),("lit-bothoff",BothOff)})shots.Add(await Shot(label,baseLook,env,ViewportDisplayMode.Lit,false));
     foreach(var (label,env) in new[]{("material",None),("material-maskoff",MaskOff)})shots.Add(await Shot(label,baseLook,env,ViewportDisplayMode.Material,false));
     foreach(var (label,env) in new[]{("export",None),("export-repeat",None),("export-maskoff",MaskOff),("export-seamoff",SeamOff),("export-bothoff",BothOff)})shots.Add(await Shot(label,baseLook,env,ViewportDisplayMode.Lit,true));
     // Diagnostics: grey-albedo lighting (MVM_LIGHTMAP_DEBUG=1) with and without the seam fix, and the bake alone (no relight).
     var nodof=baseLook with{DepthOfField=false};
     shots.Add(await Shot("lit-nodof",nodof,None,ViewportDisplayMode.Lit,false));shots.Add(await Shot("lit-nodof-maskoff",nodof,MaskOff,ViewportDisplayMode.Lit,false));
     var debugLook=baseLook with{DepthOfField=false,GrainAmount=0,LensFlare=false,RainIntensity=0};
     Environment.SetEnvironmentVariable("MVM_LIGHTMAP_DEBUG","1");
     try
     {
      shots.Add(await Shot("lmdebug",debugLook,None,ViewportDisplayMode.Lit,true));shots.Add(await Shot("lmdebug-seamoff",debugLook,SeamOff,ViewportDisplayMode.Lit,true));
      shots.Add(await Shot("lmdebug-bake",debugLook with{CustomLighting=false,Clouds=false},None,ViewportDisplayMode.Lit,true));
      Environment.SetEnvironmentVariable("MVM_SOURCE_SHADOWS_OFF","1");try{shots.Add(await Shot("lmdebug-noshadowmap",debugLook,None,ViewportDisplayMode.Lit,true));}finally{Environment.SetEnvironmentVariable("MVM_SOURCE_SHADOWS_OFF",null);}
     }
     finally{Environment.SetEnvironmentVariable("MVM_LIGHTMAP_DEBUG",null);}
     // Relight diagnostic (builds with the seam guard): raw R = bake/recorded sun x0.5, G = live map, B = subtracted visibility.
     var raw=baseLook with{PreviewEnabled=false,ShaftAmount=0,DustAmount=0,RainIntensity=0};
     foreach(var (label,env) in new[]{("relightdebug",new[]{"MVM_LIGHTMAP_DEBUG=3"}),("relightdebug-seamoff",new[]{"MVM_LIGHTMAP_DEBUG=3","MVM_RELIGHT_SEAM_OFF"})})shots.Add(await Shot(label,raw,env,ViewportDisplayMode.Lit,false));
    }
    report.Add(new{Name=name,Pose=pose,Neutral=neutral,Shots=shots});
   }
  }
  finally
  {
   RenderSettings.Quality=quality;
   File.WriteAllText(Path.Combine(root,"capture.json"),JsonSerializer.Serialize(new{Project=Path.GetFileName(project),Replay=pack.Id,TimeMs=timeMs,Views=report},new JsonSerializerOptions{WriteIndented=true}));
   w.AbortOpen();await Task.Delay(300);
  }
 }
}
