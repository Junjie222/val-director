using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Exact-time parity for the new owned-replay shot and crouch-walk observations.
static class CompactExtensionExportVerification
{
 static void Save(string path,byte[] pixels,int width,int height)
 {
  var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
  NativeStage.WriteAtomicFile(path,encoder.Save);
 }
 static double Error(byte[] a,byte[] b)
 {
  if(a.Length!=b.Length)throw new InvalidDataException("GL frame size changed.");
  double sum=0;for(var i=0;i<a.Length;i+=4)for(var c=0;c<3;c++)sum+=Math.Abs(a[i+c]-b[i+c]);
  return sum/(a.Length/4*3);
 }
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Output must be a new directory.");
  if(Process.GetProcesses().Any(p=>p.Id!=Environment.ProcessId&&p.ProcessName.StartsWith("VALORANT",StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("Native parity skipped while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Native parity requires the secondary display.");
  Directory.CreateDirectory(root);
  var window=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
  try
  {
   window.ShowActivated=false;window.ShowInTaskbar=false;window.Topmost=true;window.WindowStartupLocation=WindowStartupLocation.Manual;
   window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Width=1280;window.Height=840;window.Show();
   var gpu=window.GpuViewport??throw new InvalidOperationException("GPU replay viewport missing.");
   for(var i=0;i<100&&gpu.RenderCallbacks<2;i++)await Task.Delay(50);
   if(gpu.RenderCallbacks<2||!gpu.ProfileGpuViewmodel)throw new InvalidOperationException("GPU viewmodel preview did not start.");
   var timeline=(Slider)window.FindName("SceneTimeline");var comparisons=new List<object>();byte[]? firstShot=null;
   var probes=new[]{(Time:83474L,Magazine:7,Sequence:"CompactFire",Shot:true),
                    (Time:89202L,Magazine:8,Sequence:"CompactCrouchWalkAddInferred",Shot:false),
                    (Time:580000L,Magazine:8,Sequence:"CompactIdleAddInferred",Shot:false),
                    (Time:606010L,Magazine:7,Sequence:"CompactFire",Shot:true),
                    (Time:610971L,Magazine:8,Sequence:"CompactCrouchWalkAddInferred",Shot:false)};
   foreach(var probe in probes)
   {
    var time=probe.Time;
    timeline.Value=time;await Task.Delay(220);
    var frame=window.CurrentReplayFrame??throw new InvalidDataException("Native replay frame missing.");
    if(frame.TimeMs!=time||frame.Magazine!=probe.Magazine||frame.ShotOccurred!=probe.Shot||gpu.ViewmodelAssetSequence!=probe.Sequence)throw new InvalidDataException("Recorded event or source pose selection changed.");
    var (preview,width,height)=await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(30));
    var offscreen=await gpu.CaptureExportFrameAsync(frame,width,height,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
    var clean=await gpu.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
    var restored=await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(30));
    var parity=Error(preview,offscreen);var restoration=Error(preview,restored.Pixels);
    if(parity>1||restoration>1)throw new InvalidDataException($"GL preview/export pixel mismatch at {time}: {parity:0.###}, {restoration:0.###}");
    var previewPath=Path.Combine(root,$"preview-{time}.png");var exportPath=Path.Combine(root,$"clean-export-{time}.png");
    Save(previewPath,preview,width,height);Save(exportPath,clean,1280,720);
    comparisons.Add(new{TimeMs=time,Sequence=gpu.ViewmodelAssetSequence,Magazine=frame.Magazine,Shot=frame.ShotOccurred,Width=width,Height=height,PreviewExportMeanRgbError=parity,RestoredPreviewMeanRgbError=restoration,PreviewSha256=ProjectSession.Hash(previewPath),CleanExportSha256=ProjectSession.Hash(exportPath)});
    if(time==83474)firstShot=clean;
   }
   timeline.Value=83474;await Task.Delay(200);
   var repeated=await gpu.CaptureExportFrameAsync(window.CurrentReplayFrame!,1280,720,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
   if(firstShot is null||!firstShot.AsSpan().SequenceEqual(repeated))throw new InvalidDataException("83.474 s export changed after seeking through the fourth window.");
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,SourceClipSha256=ReplayClip.ExpectedClipSha256,SceneSha256=ReplayClip.ExpectedSceneSha256,Comparisons=comparisons,ExactTimeRepeatable=true,RecordedBoneMotion=false,AdditivePhaseInferred=true},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
