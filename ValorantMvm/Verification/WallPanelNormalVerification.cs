using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Native A/B comparison of one recovered normal map at identical camera,
// recorded replay time, actor root, base color and existing lighting.
static class WallPanelNormalVerification
{
 static void Require(bool okay,string message){if(!okay)throw new InvalidDataException(message);}
 static int ChangedPixels(byte[] a,byte[] b)
 {
  Require(a.Length==b.Length,"Normal-map comparison dimensions changed.");
  var count=0;for(var i=0;i<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])count++;
  return count;
 }
 static void Save(byte[] pixels,string path)
 {
  var bitmap=BitmapSource.Create(1280,720,96,96,PixelFormats.Bgra32,null,pixels,1280*4);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
  NativeStage.WriteAtomicFile(path,encoder.Save);
 }
 public static async Task RunAsync(string output)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Normal-map verification output must be new.");
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)
   throw new InvalidOperationException("Native material comparison paused while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Secondary display required for native material comparison.");
  Directory.CreateDirectory(output);
  var priorActor=Environment.GetEnvironmentVariable("MVM_SOURCE_ACTOR_968");
  var priorGpu=Environment.GetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL");
  var priorOff=Environment.GetEnvironmentVariable("MVM_WALLPANEL_NORMAL_OFF");
  Environment.SetEnvironmentVariable("MVM_SOURCE_ACTOR_968","1");
  Environment.SetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL","1");
  Environment.SetEnvironmentVariable("MVM_WALLPANEL_NORMAL_OFF",null);
  try
  {
   var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);
   var actor=RecordedSecondActor.LoadBundled();
   var window=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
   try
   {
    window.ShowActivated=false;window.ShowInTaskbar=false;window.Topmost=true;
    window.WindowStartupLocation=WindowStartupLocation.Manual;
    window.Left=NativePlacement.Left;
    window.Top=NativePlacement.Top;
    window.Width=1280;window.Height=840;window.Show();
    var gpu=window.GpuViewport??throw new InvalidOperationException("GPU replay preview missing.");
    for(var tries=0;tries<120&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
    Require(gpu.RenderCallbacks>=2&&gpu.NormalMappedWorldModels>0,
     $"Recovered normal map was not bound to any source world mesh (renders={gpu.RenderCallbacks}, mapped={gpu.NormalMappedWorldModels}, status={window.StatusText}, failure={window.GpuFailureDetail}).");
    var first=actor.Seek(458900)!.Value.NativeRootCm;
    var last=actor.Seek(459500)!.Value.NativeRootCm;
    var fixedLens=new CameraPose((first.X+last.X)/2,(first.Y+last.Y)/2-330,first.Z+130,0,0,0,105);
    var at462783=actor.Seek(462783)!.Value.NativeRootCm;
    var candidates=new[]{
     (Time:459000,Camera:fixedLens),
     (Time:460900,Camera:fixedLens),
     (Time:462783,Camera:new CameraPose(at462783.X+300,at462783.Y,at462783.Z+130,-90,0,0,75)),
     (Time:460000,Camera:clip.Seek(460000).Camera)};
    var observations=new List<object>();int bestChanged=-1,bestIndex=-1;
    byte[]? bestBefore=null,bestAfter=null;
    for(var index=0;index<candidates.Length;index++)
    {
     var candidate=candidates[index];var source=clip.Seek(candidate.Time);
     var frame=source with{Camera=candidate.Camera};
     Environment.SetEnvironmentVariable("MVM_WALLPANEL_NORMAL_OFF","1");
     var before=await gpu.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
     Environment.SetEnvironmentVariable("MVM_WALLPANEL_NORMAL_OFF",null);
     var after=await gpu.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
     var drawn=gpu.LastNormalMappedModelsDrawn;
     var root=gpu.LastSecondActorRoot??throw new InvalidDataException("Actor root missing after material capture.");
     var expected=actor.Seek(candidate.Time)?.NativeRootCm;
     Require(root==expected&&gpu.LastSecondActorModelsDrawn==5,"Actor 968 was not drawn at its recorded root during material comparison.");
     var changed=ChangedPixels(before,after);
     observations.Add(new{candidate.Time,Camera=candidate.Camera,ChangedPixels=changed,
      NormalMappedWorldMeshesDrawn=drawn,SourceActorRootCm=new[]{root.X,root.Y,root.Z}});
     if(changed>bestChanged){bestChanged=changed;bestIndex=index;bestBefore=before;bestAfter=after;}
    }
    Require(bestIndex>=0&&bestChanged>100&&bestBefore is not null&&bestAfter is not null,
     "Recovered wall-panel normal map has no visible effect in the captured scene.");
    Save(bestBefore!,Path.Combine(output,"wall-panel-before.png"));
    Save(bestAfter!,Path.Combine(output,"wall-panel-after.png"));
    File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
     Passed=true,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,
     SceneSha256=ReplayClip.ExpectedSceneSha256,
     NormalTextureSha256="ca3fc2ae2e612b638a2512c1a3083b95fce4ef6269e3d5555740b8d07a0622fc",
     MaterialParametersSha256="14afd6d6a113b4b34b9c8e53ec5c0c2c91cc7750035eaa221c4f0c2dbeff55f6",
     NormalMappedWorldModels=gpu.NormalMappedWorldModels,SelectedCandidate=bestIndex,
     SelectedChangedPixels=bestChanged,Observations=observations,
     BeforeSha256=ProjectSession.Hash(Path.Combine(output,"wall-panel-before.png")),
     AfterSha256=ProjectSession.Hash(Path.Combine(output,"wall-panel-after.png")),
     Limit="One recovered WallPanelA tangent-space normal map under the existing approximate camera light; no original game shader, roughness response or lighting match claimed."
    },new JsonSerializerOptions{WriteIndented=true}));
   }
   finally{window.Close();}
  }
  finally
  {
   Environment.SetEnvironmentVariable("MVM_SOURCE_ACTOR_968",priorActor);
   Environment.SetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL",priorGpu);
   Environment.SetEnvironmentVariable("MVM_WALLPANEL_NORMAL_OFF",priorOff);
  }
 }
}
