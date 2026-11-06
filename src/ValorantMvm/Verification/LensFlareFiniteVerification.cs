using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// CPU-only reproduction of the black traced export: a zero-luminance neighbourhood
// must not inject NaN into flare maps or remove otherwise visible image content.
static class LensFlareFiniteVerification
{
 internal static void Run(string output)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Lens flare verification output must be new.");
  Directory.CreateDirectory(output);var watch=Stopwatch.StartNew();var checks=new List<string>();var failures=new List<string>();var fixtures=new List<object>();
  void Require(bool condition,string message){if(condition)checks.Add(message);else failures.Add(message);}
  // Image-finishing settings from the failed 80.884 s, 1920x1080 still. Scene and
  // camera settings cannot affect these CPU stages, so no replay assets are needed.
  var settings=new CompositionSettings{ExposureEv=.5,Temperature=.09,Contrast=1.04,Saturation=.86,Bloom=0,Vignette=.16,LetterboxAspect=2.35,
   GrainAmount=.19,GrainSizePx=1.5,GrainColour=false,GrainSeed=86126,LensFlare=true,FlareIntensity=1,FlareThreshold=.85,FlareGhosts=5,
   FlareHalo=.5,FlareStreak=.8,FlareStreakLength=.6,FlareSun=1,FlareTint=5,FlareStreakTint=4};
  var look=new LookFrame(80884,null,null);var gradeParameters=CompositionProcessor.Params(settings,settings.ExposureEv);
  Require(float.IsFinite(LensFlareMath.Smooth(0,0,0)),"A zero-width smooth threshold returns a finite value at zero.");
  Require(CompositionProcessor.RequireFiniteDisplayColour(0)==0,"A valid zero display colour is accepted without changing it.");
  foreach(var invalid in new[]{float.NaN,float.NegativeInfinity,float.PositiveInfinity})
  {
   var refused=false;try{CompositionProcessor.RequireFiniteDisplayColour(invalid);}catch(InvalidDataException){refused=true;}
   Require(refused,"Non-finite display colour is rejected before encoding: "+invalid+".");
   foreach(var type in new[]{typeof(CompositionProcessor),typeof(DeepLook)})
   {
    refused=false;try{type.GetMethod("Quantize",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[invalid]);}catch(TargetInvocationException error)when(error.InnerException is InvalidDataException){refused=true;}
    Require(refused,type.Name+" quantization refuses "+invalid+" instead of encoding black.");
   }
  }
  foreach(var size in new[]{(Width:64,Height:36),(Width:1920,Height:1080)})
  foreach(var fixture in new[]{"uniform-bright","black-left-half","black-center","all-black"})
  {
   var(width,height)=size;var label=$"{width}x{height} {fixture}";var source=Fixture(width,height,fixture);var original=(byte[])source.Clone();
   (float R,float G,float B) Grade(int x,int y){var i=(y*width+x)*4;return CompositionProcessor.GradeF(CompositionProcessor.LinearF[source[i+2]],CompositionProcessor.LinearF[source[i+1]],CompositionProcessor.LinearF[source[i]],gradeParameters);}
   var maps=LensFlareMath.Compute(width,height,Grade,settings,null);
   var badBright=maps.Bright.Count(v=>!float.IsFinite(v));var badSource=maps.Source.Count(v=>!float.IsFinite(v));var badGhost=maps.Ghost.Count(v=>!float.IsFinite(v));var badStreak=maps.Streak.Count(v=>!float.IsFinite(v));
   Require(badBright+badSource+badGhost+badStreak==0&&float.IsFinite(maps.Budget),label+": every flare map and its budget remain finite.");
   byte[]? graded=null,finished=null;string? error=null;int dimmed=0;int? deepDimmed=null;
   try
   {
    graded=CompositionProcessor.ApplyBgra(source,width,height,settings,look);var control=CompositionProcessor.ApplyBgra(source,width,height,settings with{LensFlare=false},look);
    for(var i=0;i<graded.Length;i+=4)for(var channel=0;channel<3;channel++)if(graded[i+channel]+1<control[i+channel])dimmed++;
    Require(dimmed==0,label+": screen-blended flare never removes existing light (one-byte tolerance).");
    finished=CompositionProcessor.ApplyFilm(graded,width,height,settings,look.FrameKey);
    Require(PngRoundtrip(finished,width,height).SequenceEqual(finished),label+": PNG decoding returns the same BGRA pixels.");
    Require(Enumerable.Range(0,width*height).All(i=>finished[i*4+3]==255),label+": finishing preserves opaque alpha.");
    if(fixture=="all-black")Require(Enumerable.Range(0,width*height).All(i=>graded[i*4]==0&&graded[i*4+1]==0&&graded[i*4+2]==0),label+": a genuinely black frame remains valid and black before grain.");
    if(fixture=="black-left-half")
    {
     var rgba16=new ushort[source.Length];for(var i=0;i<source.Length;i+=4){rgba16[i]=(ushort)(source[i+2]*257);rgba16[i+1]=(ushort)(source[i+1]*257);rgba16[i+2]=(ushort)(source[i]*257);rgba16[i+3]=65535;}
     var deep=DeepLook.Compose(rgba16,width,height,settings,look);var deepControl=DeepLook.Compose(rgba16,width,height,settings with{LensFlare=false},look);deepDimmed=0;
     for(var i=0;i<deep.Length;i+=4)for(var c=0;c<3;c++)if(deep[i+c]+1<deepControl[i+c])deepDimmed++;
     Require(deepDimmed==0,label+": native16 flare also preserves existing light beside zero regions.");
    }
   }
   catch(Exception failure){error=failure.GetType().Name+": "+failure.Message;Require(false,label+": valid dark/bright input must finish without error ("+error+").");}
   Require(source.SequenceEqual(original),label+": finishing leaves the source readback untouched.");
   fixtures.Add(new{width,height,fixture,nonfinite=new{bright=badBright,source=badSource,ghost=badGhost,streak=badStreak},dimmedChannels=dimmed,deepDimmedChannels=deepDimmed,input=Measure(source),grade=graded is null?null:Measure(graded),film=finished is null?null:Measure(finished),error});
  }
  File.WriteAllText(Path.Combine(output,"lens-flare-finite-verification.json"),JsonSerializer.Serialize(new{Complete=failures.Count==0,CpuOnly=true,Seconds=watch.Elapsed.TotalSeconds,Checks=checks,Failures=failures,Fixtures=fixtures},new JsonSerializerOptions{WriteIndented=true}));
  if(failures.Count!=0)throw new InvalidDataException($"Lens flare finite verification failed {failures.Count} checks: {failures[0]}");
 }
 static byte[] Fixture(int width,int height,string kind)
 {
  var data=new byte[checked(width*height*4)];for(var y=0;y<height;y++)for(var x=0;x<width;x++)
  {
   var i=(y*width+x)*4;var black=kind=="all-black"||kind=="black-left-half"&&x<width/2||kind=="black-center"&&x>width/3&&x<width*2/3&&y>height/3&&y<height*2/3;
   data[i]=black?(byte)0:(byte)64;data[i+1]=black?(byte)0:(byte)128;data[i+2]=black?(byte)0:(byte)192;data[i+3]=255;
  }
  return data;
 }
 static byte[] PngRoundtrip(byte[] bgra,int width,int height)
 {
  var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,bgra,width*4);bitmap.Freeze();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
  using var stream=new MemoryStream();encoder.Save(stream);stream.Position=0;var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
  var decoded=new byte[bgra.Length];frame.CopyPixels(decoded,width*4,0);return decoded;
 }
 static object Measure(byte[] data)
 {
  long sum=0,nonzero=0;byte maximum=0;for(var i=0;i<data.Length;i+=4)for(var c=0;c<3;c++){var value=data[i+c];sum+=value;maximum=Math.Max(maximum,value);if(value!=0)nonzero++;}
  return new{MeanRgb=sum/(data.Length/4d*3),MaximumRgb=maximum,NonzeroRgbChannels=nonzero};
 }
}
