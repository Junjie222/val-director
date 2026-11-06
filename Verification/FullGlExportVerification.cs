using System.Diagnostics;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// End-to-end audit of every actual 24 FPS PNG for the bundled, validated owned-replay excerpt.
static class FullGlExportVerification
{
 static byte[] Pixels(string path)
 {
  var decoded=BitmapDecoder.Create(new Uri(path),BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
  if(decoded.PixelWidth!=1280||decoded.PixelHeight!=720)throw new InvalidDataException("Exported PNG is not 1280 x 720: "+path);
  BitmapSource image=decoded.Format==PixelFormats.Bgra32?decoded:new FormatConvertedBitmap(decoded,PixelFormats.Bgra32,null,0);
  var pixels=new byte[1280*720*4];image.CopyPixels(pixels,1280*4,0);return pixels;
 }
 static double MeanRgbError(byte[] left,byte[] right)
 {
  if(left.Length!=right.Length)throw new InvalidDataException("Preview and export pixel dimensions differ.");
  double sum=0;for(var i=0;i<left.Length;i+=4)for(var c=0;c<3;c++)sum+=Math.Abs(left[i+c]-right[i+c]);
  return sum/(left.Length/4*3);
 }
 static void Progress(string root,string pass,int done,int total)
 {
  if(done%50==0||done==total)File.AppendAllText(Path.Combine(root,"progress.txt"),$"{DateTime.UtcNow:O} {pass} {done}/{total}{Environment.NewLine}");
 }
 public static async Task RunAsync(string root)
 {
  NativeUsabilityProbe.Guard(root);var watch=Stopwatch.StartNew();var window=await NativeUsabilityProbe.OpenAsync();
  try
  {
   var gpu=window.GpuViewport??throw new InvalidOperationException("GPU preview missing.");
   if(!gpu.ProfileGpuViewmodel)throw new InvalidOperationException("The full audit requires the opt-in GPU viewmodel preview.");
   var clip=await ReplayClip.OpenReconstructedAsync(ReplayViewerLauncher.BundledReplay);
   var first=Path.Combine(root,"first-24fps");var second=Path.Combine(root,"repeat-24fps");
   await ReplaySequenceExport.RunGpuAsync(clip,gpu,first,24,(done,total)=>Progress(root,"first",done,total));
   await ReplaySequenceExport.RunGpuAsync(clip,gpu,second,24,(done,total)=>Progress(root,"repeat",done,total));
   await AuditAsync(root,window,clip,watch,false);
  }
  finally{window.Close();}
 }
 public static async Task AuditExistingAsync(string root)
 {
  if(!Directory.Exists(Path.Combine(root,"first-24fps"))||!Directory.Exists(Path.Combine(root,"repeat-24fps")))throw new DirectoryNotFoundException("Two completed 24 FPS export directories are required.");
  NativeUsabilityProbe.Guard(Path.Combine(root,"audit-safety-"+Guid.NewGuid().ToString("N")));
  var watch=Stopwatch.StartNew();var window=await NativeUsabilityProbe.OpenAsync();
  try{await AuditAsync(root,window,await ReplayClip.OpenReconstructedAsync(ReplayViewerLauncher.BundledReplay),watch,true);}
  finally{window.Close();}
 }
 static async Task AuditAsync(string root,NativeStageWindow window,ReplayClip clip,Stopwatch watch,bool auditOnly)
 {
   var gpu=window.GpuViewport??throw new InvalidOperationException("GPU preview missing.");
   if(!gpu.ProfileGpuViewmodel)throw new InvalidOperationException("The full audit requires the opt-in GPU viewmodel preview.");
   var expected=ReplaySequenceExport.FrameTimes(clip,24);
   if(expected.Length!=819||expected[0]!=46927||expected[^1]!=80987)throw new InvalidDataException("Supported 24 FPS clip bounds changed.");
   var first=Path.Combine(root,"first-24fps");var second=Path.Combine(root,"repeat-24fps");
   using var firstProof=JsonDocument.Parse(File.ReadAllText(Path.Combine(first,"proof.json")));
   using var secondProof=JsonDocument.Parse(File.ReadAllText(Path.Combine(second,"proof.json")));
   var a=firstProof.RootElement;var b=secondProof.RootElement;
   if(!a.GetProperty("Complete").GetBoolean()||!b.GetProperty("Complete").GetBoolean()||a.GetProperty("Renderer").GetString()!="opengl_preview_renderer_offscreen"||b.GetProperty("Renderer").GetString()!="opengl_preview_renderer_offscreen"||a.GetProperty("Fps").GetInt32()!=24||b.GetProperty("Fps").GetInt32()!=24)throw new InvalidDataException("Full export proofs are incomplete or identify the wrong renderer or frame rate.");
   var rowsA=a.GetProperty("Frames").EnumerateArray().ToArray();var rowsB=b.GetProperty("Frames").EnumerateArray().ToArray();
   if(rowsA.Length!=expected.Length||rowsB.Length!=expected.Length||Directory.GetFiles(first,"frame-*.png").Length!=expected.Length||Directory.GetFiles(second,"frame-*.png").Length!=expected.Length)throw new InvalidDataException("Full export PNG or proof frame count differs from the schedule.");
   for(var i=0;i<expected.Length;i++)
   {
    var pathA=Path.Combine(first,$"frame-{i:0000}.png");var pathB=Path.Combine(second,$"frame-{i:0000}.png");
    if(rowsA[i].GetProperty("Index").GetInt32()!=i||rowsB[i].GetProperty("Index").GetInt32()!=i||rowsA[i].GetProperty("ReplayTimeMs").GetInt64()!=expected[i]||rowsB[i].GetProperty("ReplayTimeMs").GetInt64()!=expected[i])throw new InvalidDataException("Frame index or actual proof timestamp differs from schedule at "+i);
    var hashA=ProjectSession.Hash(pathA);var hashB=ProjectSession.Hash(pathB);
    if(rowsA[i].GetProperty("Sha256").GetString()!=hashA||rowsB[i].GetProperty("Sha256").GetString()!=hashB||hashA!=hashB)throw new InvalidDataException("Actual PNG or repeat hash differs at frame "+i);
    // Decode every actual output PNG in both passes, rather than trusting proof headers alone.
    _=Pixels(pathA);_=Pixels(pathB);
    if((i+1)%100==0||i+1==expected.Length)Progress(root,"audited",i+1,expected.Length);
   }
   var timeline=(Slider)window.FindName("SceneTimeline");var samples=new List<object>();
   foreach(var index in new[]{0,94,186,187,272,296,500,818})
   {
    var time=expected[index];timeline.Value=time;var frame=clip.Seek(time);gpu.SetReplayFrame(frame);
    var (preview,width,height)=await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(30));
    var equalSize=await gpu.CaptureExportFrameAsync(frame,width,height,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
    var fullSize=await gpu.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
    var previewError=MeanRgbError(preview,equalSize);
    var outputError=MeanRgbError(fullSize,Pixels(Path.Combine(first,$"frame-{index:0000}.png")));
    if(previewError>1||outputError>1)throw new InvalidDataException($"Preview or PNG pixel mismatch at frame {index}: {previewError:0.###}, {outputError:0.###}");
    samples.Add(new{Index=index,ReplayTimeMs=time,PreviewWidth=width,PreviewHeight=height,PreviewMeanRgbError=previewError,ExportPngMeanRgbError=outputError});
   }
   File.WriteAllText(Path.Combine(root,"full-verification.json"),JsonSerializer.Serialize(new{Complete=true,Renderer="opengl_preview_renderer_offscreen",FramesPerPass=expected.Length,Passes=2,ActualPngFilesDecoded=expected.Length*2,EveryTimestampMatched=true,EveryDimensionDecoded=true,EveryProofHashMatched=true,RepeatedPngHashesIdentical=true,FirstTimeMs=expected[0],LastTimeMs=expected[^1],PreviewAndPngSamples=samples,AuditReusedExistingExports=auditOnly,ElapsedSeconds=watch.Elapsed.TotalSeconds},new JsonSerializerOptions{WriteIndented=true}));
 }
}
