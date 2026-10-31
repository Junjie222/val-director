using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 public sealed record TraceTextureStorage(string Stage,int Texture,int Width,int Height,string Format);
 readonly List<TraceTextureStorage> traceTextureStorage=[];
 public IReadOnlyList<TraceTextureStorage> TraceTextureAllocations=>traceTextureStorage.ToArray();
 public sealed record TracePixelSummary(double MeanRgb,double MaximumRgb,long NonzeroRgbChannels,double MinimumAlpha,double MaximumAlpha);
 public sealed record TraceOutputReadback(string Stage,int Samples,string Depth,TracePixelSummary Pixels);
 readonly List<TraceOutputReadback> traceOutputReadbacks=[];
 string traceReadbackStage="resolve";
 public IReadOnlyList<TraceOutputReadback> TraceOutputReadbacks=>traceOutputReadbacks.ToArray();
 // RGB black is a valid image. An untouched zero array is not a valid opaque
 // resolve: that shader explicitly writes alpha one at every output pixel.
 internal static TracePixelSummary MeasureTraceReadback<T>(T[] values,double fullScale,bool opaque) where T:unmanaged,System.Numerics.INumberBase<T>
 {
  if(values.Length==0||values.Length%4!=0||!double.IsFinite(fullScale)||fullScale<=0)throw new InvalidDataException("The GPU image readback has an invalid layout.");
  double sum=0,maximum=0,minAlpha=double.PositiveInfinity,maxAlpha=double.NegativeInfinity;long nonzero=0;
  for(var i=0;i<values.Length;i+=4)
  {
   for(var c=0;c<4;c++)
   {
    var value=double.CreateChecked(values[i+c])/fullScale;
    if(!double.IsFinite(value))throw new InvalidDataException("The GPU image readback contains a non-finite value. This frame was not completed.");
    if(c==3){minAlpha=Math.Min(minAlpha,value);maxAlpha=Math.Max(maxAlpha,value);}
    else{sum+=value;maximum=Math.Max(maximum,value);if(value!=0)nonzero++;}
   }
  }
  if(opaque&&(minAlpha!=1||maxAlpha!=1))throw new InvalidDataException("The GPU did not return a complete opaque image. This frame was not completed.");
  return new(sum/(values.Length/4d*3),maximum,nonzero,minAlpha,maxAlpha);
 }
 void RecordTraceReadback<T>(T[] values,double fullScale,string depth,bool opaque,string? stage=null) where T:unmanaged,System.Numerics.INumberBase<T>
 {
  var measured=MeasureTraceReadback(values,fullScale,opaque);
  if(traceOutputReadbacks.Count==16)traceOutputReadbacks.RemoveAt(0);
  traceOutputReadbacks.Add(new(stage??traceReadbackStage,TraceSamplesDone,depth,measured));
 }
 internal void RecordTraceComposition(byte[] pixels,bool preflight=false)
  =>RecordTraceReadback(pixels,byte.MaxValue,"display-8",true,preflight?"first-sample composition preflight":"final composition");
 internal object ValidateTraceOutput(CompositionSettings composition,FrameDepth depth,bool transparentSky)
 {
  traceReadbackStage="first-sample preflight";
  try{return ResolveTraceCore(composition,depth,transparentSky);}
  finally{traceReadbackStage="resolve";}
 }
 static void RequireTraceCommand(string stage)
 {
  var errors=new List<string>();for(var i=0;i<16;i++){var error=GL.GetError();if(error==ErrorCode.NoError)break;errors.Add(error.ToString());}
  if(errors.Count!=0)throw new InvalidOperationException($"The GPU rejected {stage}: {string.Join(", ",errors)}. This frame was not completed.");
 }
 void RequireTraceTextureStorage(int texture,int width,int height,string stage)
 {
  GL.BindTexture(TextureTarget.Texture2D,texture);
  GL.GetTexLevelParameter(TextureTarget.Texture2D,0,GetTextureParameter.TextureWidth,out int actualWidth);
  GL.GetTexLevelParameter(TextureTarget.Texture2D,0,GetTextureParameter.TextureHeight,out int actualHeight);
  GL.GetTexLevelParameter(TextureTarget.Texture2D,0,GetTextureParameter.TextureInternalFormat,out int format);
  var errors=new List<string>();
  for(var i=0;i<16;i++){var error=GL.GetError();if(error==ErrorCode.NoError)break;errors.Add(error.ToString());}
  if(actualWidth!=width||actualHeight!=height||errors.Count!=0)
   throw new InvalidOperationException($"The GPU could not allocate the {stage} render target ({width}×{height}; allocated {actualWidth}×{actualHeight}; {string.Join(", ",errors)}). No samples were accepted for this target. Try a smaller render resolution or free GPU memory.");
  traceTextureStorage.RemoveAll(item=>item.Stage==stage);
  traceTextureStorage.Add(new(stage,texture,actualWidth,actualHeight,((SizedInternalFormat)format).ToString()));
 }
}
