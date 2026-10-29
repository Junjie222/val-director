using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Uses only the bundled, already-validated owned-replay excerpt in our own secondary-display window.
static class OffscreenGlExportVerification
{
 static void Save(string path,byte[] pixels,int width,int height)
 {
  var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
  NativeStage.WriteAtomicFile(path,encoder.Save);
 }
 static double MeanRgbError(byte[] left,byte[] right)
 {
  if(left.Length!=right.Length)throw new InvalidDataException("Preview and export pixel dimensions differ.");
  double sum=0;for(var i=0;i<left.Length;i+=4)for(var c=0;c<3;c++)sum+=Math.Abs(left[i+c]-right[i+c]);
  return sum/(left.Length/4*3);
 }
 public static async Task RunAsync(string root)
 {
  NativeUsabilityProbe.Guard(root);var window=await NativeUsabilityProbe.OpenAsync();
  try
  {
   var gpu=window.GpuViewport??throw new InvalidOperationException("GPU preview missing.");
   if(!gpu.ProfileGpuViewmodel)throw new InvalidOperationException("Set MVM_PROFILE_GPU_VIEWMODEL=1 for GL export verification.");
   var timeline=(Slider)window.FindName("SceneTimeline");var comparisons=new List<object>();
   foreach(var time in new[]{50840L,59238L})
   {
    timeline.Value=time;var frame=window.CurrentReplayFrame??throw new InvalidOperationException("Replay frame missing.");
    var (preview,width,height)=await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(30));
    var offscreen=await gpu.CaptureExportFrameAsync(frame,width,height,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
    var previewAgain=await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(30));
    var error=MeanRgbError(preview,offscreen);var restored=MeanRgbError(preview,previewAgain.Pixels);
    if(error>5||restored>1)throw new InvalidDataException($"GL export/preview mismatch at {time}: offscreen MAE={error:0.###}, restored MAE={restored:0.###}.");
    Save(Path.Combine(root,$"preview-{time}.png"),preview,width,height);
    Save(Path.Combine(root,$"offscreen-{time}.png"),offscreen,width,height);
    comparisons.Add(new{TimeMs=time,Width=width,Height=height,OffscreenMeanRgbError=error,RestoredPreviewMeanRgbError=restored});
   }
   timeline.Value=50840;var repeatedFrame=window.CurrentReplayFrame??throw new InvalidOperationException("Replay frame missing.");
   var first=await gpu.CaptureExportFrameAsync(repeatedFrame,1280,720,CancellationToken.None);
   timeline.Value=59238;timeline.Value=50840;repeatedFrame=window.CurrentReplayFrame??throw new InvalidOperationException("Replay frame missing.");
   var repeated=await gpu.CaptureExportFrameAsync(repeatedFrame,1280,720,CancellationToken.None);
   if(!first.AsSpan().SequenceEqual(repeated))throw new InvalidDataException("Repeated fixed-time GL export changed its pixels.");
   Save(Path.Combine(root,"export-1280x720.png"),first,1280,720);

   var clip=await ReplayClip.OpenReconstructedAsync(ReplayViewerLauncher.BundledReplay);
   var fullCadence=ReplaySequenceExport.FrameTimes(clip,24);
   if(fullCadence.Length<800||fullCadence[0]!=46927||fullCadence[^1]!=80987||!fullCadence.SequenceEqual(ReplaySequenceExport.FrameTimes(clip,24))||fullCadence.Zip(fullCadence.Skip(1),(a,b)=>b>a).Any(increasing=>!increasing))throw new InvalidDataException("24 FPS replay timestamp generation is not monotone, bounded and repeatable.");
   var sequence=Path.Combine(root,"complete-sequence");
   await ReplaySequenceExport.RunGpuAsync(clip,gpu,sequence,1);
   var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(sequence,"proof.json"))).RootElement;
   var records=proof.GetProperty("Frames").EnumerateArray().ToArray();
   var expected=clip.SupportedSegments.SelectMany(segment=>Enumerable.Range(0,(int)Math.Ceiling((segment.EndMs-segment.StartMs)/1000d)+1).Select(i=>Math.Min(segment.EndMs,segment.StartMs+i*1000L))).ToArray();
   if(records.Length!=expected.Length||records.Where((item,i)=>item.GetProperty("ReplayTimeMs").GetInt64()!=expected[i]).Any())throw new InvalidDataException("GL export frame timestamps do not match the supported replay interval.");
   if(proof.GetProperty("Width").GetInt32()!=1280||proof.GetProperty("Height").GetInt32()!=720||!proof.GetProperty("Complete").GetBoolean()||proof.GetProperty("Renderer").GetString()!="opengl_preview_renderer_offscreen")throw new InvalidDataException("GL export proof renderer, dimensions or completion invalid.");
   foreach(var record in records)
   {
    var path=Path.Combine(sequence,$"frame-{record.GetProperty("Index").GetInt32():0000}.png");
    var decoded=BitmapDecoder.Create(new Uri(path),BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
    if(decoded.PixelWidth!=1280||decoded.PixelHeight!=720||record.GetProperty("Sha256").GetString()!=ProjectSession.Hash(path))throw new InvalidDataException("GL PNG dimension or frame hash differs from its proof.");
   }
   var cancel=Path.Combine(root,"canceled-sequence");using var cancellation=new CancellationTokenSource();
   try{await ReplaySequenceExport.RunGpuAsync(clip,gpu,cancel,24,(done,total)=>{if(done==2)cancellation.Cancel();},cancellation.Token);throw new InvalidDataException("GL export did not honor cancellation.");}
   catch(OperationCanceledException){}
   var partial=Directory.GetFiles(cancel,"frame-*.png").Length;
   if(partial!=2||File.Exists(Path.Combine(cancel,"proof.json")))throw new InvalidDataException("Canceled GL export did not retain exactly two frames without complete proof.");
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Complete=true,Renderer="Same GL world, source-viewmodel and material path as preview; offscreen 1280x720 framebuffer",Comparisons=comparisons,RepeatableFixedTimePixels=true,FullCadence24FpsTimestamps=fullCadence.Length,FullCadenceTimestampsMonotoneAndRepeatable=true,SequenceFrames=records.Length,FirstReplayTimeMs=expected[0],LastReplayTimeMs=expected[^1],CanceledFrames=partial,CanceledHasCompleteProof=false},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
