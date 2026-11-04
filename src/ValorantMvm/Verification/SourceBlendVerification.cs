using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// A separate candidate: verify glTF BLEND draw ordering against the unchanged
// GPU baseline, without changing the cinematic workflow or replay data.
static class SourceBlendVerification
{
 static byte[] Decode(string path)
 {
  var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
  image.UriSource=new Uri(Path.GetFullPath(path));image.EndInit();
  if(image.PixelWidth!=1280||image.PixelHeight!=720)throw new InvalidDataException("Baseline PNG dimensions changed.");
  BitmapSource bgra=image.Format==PixelFormats.Bgra32?image:new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
  var pixels=new byte[1280*720*4];bgra.CopyPixels(pixels,1280*4,0);return pixels;
 }
 static int ChangedPixels(byte[] a,byte[] b)
 {
  if(a.Length!=b.Length)throw new InvalidDataException("Baseline and candidate have different pixel lengths.");
  var count=0;for(var i=0;i<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])count++;return count;
 }
 static void Save(byte[] pixels,string path)
 {
  var bitmap=BitmapSource.Create(1280,720,96,96,PixelFormats.Bgra32,null,pixels,1280*4);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(path,encoder.Save);
 }
 public static async Task RunAsync(string root,string baseline)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Shader verification output must be new.");
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)
   throw new InvalidOperationException("Native shader verification paused while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Secondary display required for native shader verification.");
  Directory.CreateDirectory(root);var baselineProof=Path.Combine(baseline,"gpu-export","proof.json");
  using var proof=JsonDocument.Parse(File.ReadAllText(baselineProof));
  if(proof.RootElement.GetProperty("SourceReplaySha256").GetString()!=ReplayClip.ExpectedReplaySha256||
     proof.RootElement.GetProperty("SceneSha256").GetString()!=ReplayClip.ExpectedSceneSha256)
   throw new InvalidDataException("Baseline is not the same owned replay and partial source scene.");
  var baselineFrames=proof.RootElement.GetProperty("Frames").EnumerateArray()
   .Where(f=>f.GetProperty("ReplayTimeMs").GetInt64() is >=458759 and <=470228)
   .Select(f=>(Time:f.GetProperty("ReplayTimeMs").GetInt64(),Index:f.GetProperty("Index").GetInt32())).ToArray();
  if(baselineFrames.Length<12)throw new InvalidDataException("Baseline does not cover the AK source window at 1 FPS.");
  var window=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
  try
  {
   var gpu=window.GpuViewport??throw new InvalidOperationException("GPU viewport missing.");
   var scene=window.Stage.ImportedScene??throw new InvalidOperationException("Imported source scene missing.");
   if(scene.GpuBlendMaterials.Count!=4)throw new InvalidDataException("Expected four distinct source glTF BLEND materials.");
   window.ShowActivated=false;window.ShowInTaskbar=false;window.Topmost=true;
   window.WindowStartupLocation=WindowStartupLocation.Manual;
   window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;
   window.Width=1280;window.Height=840;window.Show();
   for(var tries=0;tries<120&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
   if(gpu.RenderCallbacks<2||!gpu.ProfileGpuViewmodel||gpu.BlendWorldModels==0)
    throw new InvalidOperationException("Native GPU did not load source BLEND geometry: "+window.StatusText);
   var timeline=(Slider)window.FindName("SceneTimeline");var results=new List<object>();var totalChanges=0;
   var changedFrames=0;var opaqueControls=0;
   foreach(var (time,index) in baselineFrames)
   {
    timeline.Value=time;var state=window.CurrentReplayFrame??throw new InvalidDataException("Replay frame missing.");
    var pixels=await gpu.CaptureExportFrameAsync(state,1280,720,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
    var candidate=Path.Combine(root,$"candidate-{time}.png");Save(pixels,candidate);
    var original=Path.Combine(baseline,"gpu-export",$"frame-{index:0000}.png");
    var changed=ChangedPixels(Decode(original),pixels);totalChanges+=changed;if(changed>0)changedFrames++;
    if(gpu.LastBlendWorldModelsDrawn==0)
    {opaqueControls++;if(changed!=0)throw new InvalidDataException("An opaque-only control frame changed.");}
    results.Add(new{TimeMs=time,BaselineSha256=ProjectSession.Hash(original),CandidateSha256=ProjectSession.Hash(candidate),
     ChangedPixels=changed,VisibleBlendWorldModels=gpu.LastBlendWorldModelsDrawn});
   }
   timeline.Value=462783;await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(15));
   await NativeWindowCapture.SaveAsync(window,Path.Combine(root,"source-blend-native.png"));
   if(changedFrames==0||opaqueControls==0)throw new InvalidOperationException("No visible source BLEND change or opaque-only control frame was verified.");
   var output=new{Passed=true,SourceSceneSha256=ReplayClip.ExpectedSceneSha256,
    SourceReplaySha256=ReplayClip.ExpectedReplaySha256,SourceBlendMaterials=scene.GpuBlendMaterials.Count,
    BlendWorldModels=gpu.BlendWorldModels,ComparedFrames=results.Count,ChangedFrames=changedFrames,
    OpaqueOnlyControlFrames=opaqueControls,ChangedPixels=totalChanges,
    Renderer="OpenGL source glTF BLEND drawn after opaque with depth write off; back-to-front leaf order",
    VisualLimit="A source-backed transparency ordering improvement, not recovered VALORANT shaders, native glass, lighting, fog or sky.",
    Baseline=baseline,Results=results};
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(output,new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
