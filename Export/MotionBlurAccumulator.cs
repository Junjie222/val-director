namespace ValorantMvm;

// Multi-subframe temporal motion blur / natural resampling in linear light.
// Each output frame blends N subframes distributed symmetrically across its shutter window
// [center - shutter/2, center + shutter/2] (shutter = frameDt * shutterAngle / 360).
// At 360 degrees with N subframes, consecutive frames tile the timeline seamlessly with no gaps or overlaps,
// producing mathematically exact linear-light resampling (like rendering at N*fps and frame-blending).
static class MotionBlurSettings
{
 public const int MinSamples=1,MaxSamples=64,DefaultSamples=1;
 public const double MinShutterDeg=1,MaxShutterDeg=360,DefaultShutterDeg=180;
 public sealed record Preset(string Key,string Label,int Samples,double ShutterDeg,string Detail);
 public static readonly Preset[] SimplePresets=
 [
  new("off","Off",1,180,"No motion blur (sharpest, fastest)."),
  new("subtle","Subtle",4,180,"Crisp cinematic motion blur (4× GPU blend)."),
  new("natural","Natural",8,270,"Smooth natural motion blur (8× GPU blend)."),
  new("smooth","Smooth",16,360,"Full-frame natural resampling look (16× GPU blend)."),
  new("ultra","Ultra",32,360,"Ultra-smooth resampling for fast flicks (32× GPU blend).")
 ];
 public static int MatchPresetIndex(int samples,double shutterDeg)
 {
  if(samples<=1)return 0;
  var best=1;var bestScore=double.MaxValue;
  for(var i=1;i<SimplePresets.Length;i++)
  {
   var p=SimplePresets[i];
   var score=Math.Abs(Math.Log2(samples)-Math.Log2(p.Samples))*4+Math.Abs(shutterDeg-p.ShutterDeg)/360d;
   if(score<bestScore){bestScore=score;best=i;}
  }
  return best;
 }
 public static string PresetLabel(int samples,double shutterDeg)=>SimplePresets[MatchPresetIndex(samples,shutterDeg)].Label;
 public static void Validate(int samples,double shutterDeg)
 {
  if(samples is <MinSamples or >MaxSamples)throw new ArgumentOutOfRangeException(nameof(samples),$"Motion blur subframes must be {MinSamples}–{MaxSamples}.");
  if(!double.IsFinite(shutterDeg)||shutterDeg is <MinShutterDeg or >MaxShutterDeg)throw new ArgumentOutOfRangeException(nameof(shutterDeg),$"Shutter angle must be {MinShutterDeg}–{MaxShutterDeg} degrees.");
 }
 // Path tracing accumulates all subframes in GPU HDR linear radiance before denoising once,
 // so distributing the frame sample budget cleanly down to 1 sample/subframe keeps render speed near-identical.
 public static int SubframePathSamples(int frameBudget,int blurSamples,bool splitSamples)
 {
  if(frameBudget<=0)return 0;
  if(blurSamples<=1||!splitSamples)return frameBudget;
  return Math.Clamp((int)Math.Ceiling((double)frameBudget/blurSamples),1,RenderSettings.MaximumSampleBudget);
 }
 public static double[] SubframeTimes(double centerMs,double frameReplayDtMs,int samples,double shutterDeg,double minMs,double maxMs)
 {
  Validate(samples,shutterDeg);
  if(samples<=1||frameReplayDtMs<=0||!double.IsFinite(frameReplayDtMs))return [Math.Clamp(centerMs,minMs,maxMs)];
  var shutterMs=frameReplayDtMs*(shutterDeg/360d);
  var result=new double[samples];
  for(var i=0;i<samples;i++)
  {
   var u=(i+.5)/samples-.5;
   result[i]=Math.Clamp(centerMs+u*shutterMs,minMs,maxMs);
  }
  return result;
 }
}

sealed class MotionBlurAccumulator
{
 static readonly double[] Srgb8ToLinear=Enumerable.Range(0,256).Select(i=>DeepOverlays.ToLinear(i/255d)).ToArray();
 static readonly double[] Srgb16ToLinear=Enumerable.Range(0,65536).Select(i=>DeepOverlays.ToLinear(i/65535d)).ToArray();

 readonly int width,height;
 readonly FrameDepth depth;
 readonly bool transparent;
 readonly double[]? accum;
 readonly float[]? linearAccum;
 int count;

 public MotionBlurAccumulator(int width,int height,FrameDepth depth,bool transparent=false)
 {
  if(width<=0||height<=0)throw new ArgumentOutOfRangeException(nameof(width));
  this.width=width;this.height=height;this.depth=depth;this.transparent=transparent;
  var n=checked(width*height*4);
  if(depth==FrameDepth.SceneLinear)linearAccum=new float[n];
  else accum=new double[n];
 }

 public int Count=>count;

 public void AddBgra(byte[] bgra)
 {
  if(depth!=FrameDepth.Display8)throw new InvalidOperationException("Accumulator depth is not Display8.");
  var n=width*height*4;
  if(bgra.Length!=n)throw new ArgumentException("Frame buffer size mismatch.",nameof(bgra));
  var sum=accum!;var w=width;var lut=Srgb8ToLinear;
  Parallel.For(0,height,y=>
  {
   var row=y*w*4;var end=row+w*4;
   for(var i=row;i<end;i+=4)
   {
    sum[i]+=lut[bgra[i]];
    sum[i+1]+=lut[bgra[i+1]];
    sum[i+2]+=lut[bgra[i+2]];
    sum[i+3]+=bgra[i+3]/255d;
   }
  });
  count++;
 }

 public byte[] ResolveBgra()
 {
  if(depth!=FrameDepth.Display8)throw new InvalidOperationException("Accumulator depth is not Display8.");
  if(count<=0)throw new InvalidOperationException("No subframes were accumulated.");
  var sum=accum!;var inv=1d/count;var w=width;var output=new byte[width*height*4];
  Parallel.For(0,height,y=>
  {
   var row=y*w*4;var end=row+w*4;
   for(var i=row;i<end;i+=4)
   {
    output[i]=LinearToSrgb8(sum[i]*inv);
    output[i+1]=LinearToSrgb8(sum[i+1]*inv);
    output[i+2]=LinearToSrgb8(sum[i+2]*inv);
    output[i+3]=(byte)Math.Clamp((int)Math.Round(sum[i+3]*inv*255d),0,255);
   }
  });
  return output;
 }

 public void AddDeep(DeepFrame frame)
 {
  if(frame.Depth!=depth||frame.Width!=width||frame.Height!=height)throw new ArgumentException("Deep frame format or dimensions do not match accumulator.",nameof(frame));
  var w=width;
  if(depth==FrameDepth.SceneLinear)
  {
   var src=frame.Linear!;var sum=linearAccum!;
   Parallel.For(0,height,y=>
   {
    var row=y*w*4;var end=row+w*4;
    for(var i=row;i<end;i++)sum[i]+=src[i];
   });
  }
  else
  {
   var src=frame.Rgba16!;var sum=accum!;var lut=Srgb16ToLinear;var premul=transparent;
   Parallel.For(0,height,y=>
   {
    var row=y*w*4;var end=row+w*4;
    for(var i=row;i<end;i+=4)
    {
     var a=src[i+3]/65535d;
     if(premul)
     {
      sum[i]+=lut[src[i]]*a;
      sum[i+1]+=lut[src[i+1]]*a;
      sum[i+2]+=lut[src[i+2]]*a;
      sum[i+3]+=a;
     }
     else
     {
      sum[i]+=lut[src[i]];
      sum[i+1]+=lut[src[i+1]];
      sum[i+2]+=lut[src[i+2]];
      sum[i+3]+=a;
     }
    }
   });
  }
  count++;
 }

 public DeepFrame ResolveDeep()
 {
  if(count<=0)throw new InvalidOperationException("No subframes were accumulated.");
  var w=width;var inv=1d/count;
  if(depth==FrameDepth.SceneLinear)
  {
   var sum=linearAccum!;var finv=(float)inv;var output=new float[width*height*4];
   Parallel.For(0,height,y=>
   {
    var row=y*w*4;var end=row+w*4;
    for(var i=row;i<end;i++)output[i]=sum[i]*finv;
   });
   return DeepFrame.SceneLinear(output,width,height,transparent);
  }
  else
  {
   var sum=accum!;var output=new ushort[width*height*4];var premul=transparent;
   Parallel.For(0,height,y=>
   {
    var row=y*w*4;var end=row+w*4;
    for(var i=row;i<end;i+=4)
    {
     var a=Math.Clamp(sum[i+3]*inv,0,1);
     if(premul)
     {
      if(a>1e-6)
      {
       var scale=inv/a;
       output[i]=LinearToSrgb16(sum[i]*scale);
       output[i+1]=LinearToSrgb16(sum[i+1]*scale);
       output[i+2]=LinearToSrgb16(sum[i+2]*scale);
      }
      else output[i]=output[i+1]=output[i+2]=0;
      output[i+3]=(ushort)Math.Clamp((int)Math.Round(a*65535d),0,65535);
     }
     else
     {
      output[i]=LinearToSrgb16(sum[i]*inv);
      output[i+1]=LinearToSrgb16(sum[i+1]*inv);
      output[i+2]=LinearToSrgb16(sum[i+2]*inv);
      output[i+3]=(ushort)Math.Clamp((int)Math.Round(a*65535d),0,65535);
     }
    }
   });
   return DeepFrame.Display(output,width,height,transparent);
  }
 }

 static byte LinearToSrgb8(double c)
 {
  c=Math.Clamp(c,0,1);
  var s=c<=.0031308?c*12.92:1.055*Math.Pow(c,1d/2.4)-.055;
  return (byte)Math.Clamp((int)Math.Round(s*255d),0,255);
 }

 static ushort LinearToSrgb16(double c)
 {
  c=Math.Clamp(c,0,1);
  var s=c<=.0031308?c*12.92:1.055*Math.Pow(c,1d/2.4)-.055;
  return (ushort)Math.Clamp((int)Math.Round(s*65535d),0,65535);
 }
}
