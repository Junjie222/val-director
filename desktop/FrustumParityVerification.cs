using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Pixel-audit every supported replay timestamp against the prior uncullled build.
static class FrustumParityVerification
{
 static byte[] Decode(string path)
 {
  var image=BitmapDecoder.Create(new Uri(path),BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
  if(image.PixelWidth!=1280||image.PixelHeight!=720)throw new InvalidDataException("Reference dimensions changed: "+path);
  BitmapSource bgra=image.Format==PixelFormats.Bgra32?image:new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
  var pixels=new byte[1280*720*4];bgra.CopyPixels(pixels,1280*4,0);return pixels;
 }
 public static async Task RunAsync(string baselineDirectory,string root)
 {
  NativeUsabilityProbe.Guard(root);var watch=Stopwatch.StartNew();
  using var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(baselineDirectory,"proof.json")));
  var reference=proof.RootElement.GetProperty("Frames").EnumerateArray().ToArray();
  var window=await NativeUsabilityProbe.OpenAsync();
  try
  {
   var gpu=window.GpuViewport??throw new InvalidOperationException("GPU viewport missing.");
   if(!gpu.ProfileGpuViewmodel)throw new InvalidOperationException("GPU viewmodel profile required.");
   var clip=await ReplayClip.OpenReconstructedAsync(ReplayViewerLauncher.BundledReplay);
   var times=ReplaySequenceExport.FrameTimes(clip,24);
   if(times.Length!=819||reference.Length!=times.Length)throw new InvalidDataException("Reference and supported frame counts differ.");
   var drawn=new int[times.Length];
   for(var i=0;i<times.Length;i++)
   {
    var path=Path.Combine(baselineDirectory,$"frame-{i:0000}.png");
    if(reference[i].GetProperty("ReplayTimeMs").GetInt64()!=times[i]||reference[i].GetProperty("Sha256").GetString()!=ProjectSession.Hash(path))throw new InvalidDataException("Reference proof mismatch at "+i);
    var actual=await gpu.CaptureExportFrameAsync(clip.Seek(times[i]),1280,720,CancellationToken.None);
    drawn[i]=gpu.LastWorldModelsDrawn;
    var expected=Decode(path);
    if(!actual.AsSpan().SequenceEqual(expected))
    {
     var differingPixels=0;for(var p=0;p<expected.Length;p+=4)if(actual[p]!=expected[p]||actual[p+1]!=expected[p+1]||actual[p+2]!=expected[p+2]||actual[p+3]!=expected[p+3])differingPixels++;
     throw new InvalidDataException($"Frame {i}, replay {times[i]} ms: {differingPixels} pixels differ from uncullled reference; drew {drawn[i]} of {gpu.WorldModels} world meshes.");
    }
    if((i+1)%50==0||i+1==times.Length)File.AppendAllText(Path.Combine(root,"progress.txt"),$"{DateTime.UtcNow:O} {i+1}/{times.Length}, drawn {drawn[i]}/{gpu.WorldModels}{Environment.NewLine}");
   }
   File.WriteAllText(Path.Combine(root,"frustum-parity.json"),JsonSerializer.Serialize(new{Complete=true,Reference=baselineDirectory,ReplaySha256=ReplayClip.ExpectedReplaySha256,SceneSha256=ReplayClip.ExpectedSceneSha256,Fps=24,Frames=times.Length,FirstTimeMs=times[0],LastTimeMs=times[^1],Dimensions="1280x720",EveryReferencePngHashVerified=true,EveryBgraPixelIdentical=true,WorldModels=gpu.WorldModels,DrawnMin=drawn.Min(),DrawnMax=drawn.Max(),DrawnMean=drawn.Average(),DrawnMedian=drawn.Order().ElementAt(drawn.Length/2),WorldDrawCallReductionMean=1-drawn.Average()/gpu.WorldModels,DrawnPerFrame=drawn,ElapsedSeconds=watch.Elapsed.TotalSeconds},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
