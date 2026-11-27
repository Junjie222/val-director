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
  var pixels=values.Length/4;
  var invScale=1d/fullScale;
  if(values is byte[] bytes)
  {
   long sumInt=0,nonzero=0;byte maxByte=0,minA=255,maxA=0;
   var gate=new object();
   var chunks=Math.Clamp(Environment.ProcessorCount,1,16);
   var chunkPixels=(pixels+chunks-1)/chunks;
   Parallel.For(0,chunks,c=>
   {
    var start=c*chunkPixels*4;var end=Math.Min(bytes.Length,(c+1)*chunkPixels*4);
    long ls=0,ln=0;byte lmax=0,lmina=255,lmaxa=0;
    for(var i=start;i<end;i+=4)
    {
     byte b0=bytes[i],b1=bytes[i+1],b2=bytes[i+2],a=bytes[i+3];
     ls+=b0+b1+b2;
     if(b0>lmax)lmax=b0;if(b1>lmax)lmax=b1;if(b2>lmax)lmax=b2;
     if(b0!=0)ln++;if(b1!=0)ln++;if(b2!=0)ln++;
     if(a<lmina)lmina=a;if(a>lmaxa)lmaxa=a;
    }
    lock(gate){sumInt+=ls;nonzero+=ln;if(lmax>maxByte)maxByte=lmax;if(lmina<minA)minA=lmina;if(lmaxa>maxA)maxA=lmaxa;}
   });
   var minAlpha=minA*invScale;var maxAlpha=maxA*invScale;
   if(opaque&&(minAlpha!=1||maxAlpha!=1))throw new InvalidDataException("The GPU did not return a complete opaque image. This frame was not completed.");
   return new(sumInt*invScale/(pixels*3d),maxByte*invScale,nonzero,minAlpha,maxAlpha);
  }
  if(values is ushort[] ushorts)
  {
   long sumInt=0,nonzero=0;ushort maxU=0,minA=65535,maxA=0;
   var gate=new object();
   var chunks=Math.Clamp(Environment.ProcessorCount,1,16);
   var chunkPixels=(pixels+chunks-1)/chunks;
   Parallel.For(0,chunks,c=>
   {
    var start=c*chunkPixels*4;var end=Math.Min(ushorts.Length,(c+1)*chunkPixels*4);
    long ls=0,ln=0;ushort lmax=0,lmina=65535,lmaxa=0;
    for(var i=start;i<end;i+=4)
    {
     ushort b0=ushorts[i],b1=ushorts[i+1],b2=ushorts[i+2],a=ushorts[i+3];
     ls+=b0+b1+b2;
     if(b0>lmax)lmax=b0;if(b1>lmax)lmax=b1;if(b2>lmax)lmax=b2;
     if(b0!=0)ln++;if(b1!=0)ln++;if(b2!=0)ln++;
     if(a<lmina)lmina=a;if(a>lmaxa)lmaxa=a;
    }
    lock(gate){sumInt+=ls;nonzero+=ln;if(lmax>maxU)maxU=lmax;if(lmina<minA)minA=lmina;if(lmaxa>maxA)maxA=lmaxa;}
   });
   var minAlpha=minA*invScale;var maxAlpha=maxA*invScale;
   if(opaque&&(minAlpha!=1||maxAlpha!=1))throw new InvalidDataException("The GPU did not return a complete opaque image. This frame was not completed.");
   return new(sumInt*invScale/(pixels*3d),maxU*invScale,nonzero,minAlpha,maxAlpha);
  }
  double sum=0,maximum=0,minAlphaF=double.PositiveInfinity,maxAlphaF=double.NegativeInfinity;long nonzeroF=0;
  for(var i=0;i<values.Length;i+=4)
  {
   for(var c=0;c<4;c++)
   {
    var value=double.CreateChecked(values[i+c])*invScale;
    if(!double.IsFinite(value))throw new InvalidDataException("The GPU image readback contains a non-finite value. This frame was not completed.");
    if(c==3){minAlphaF=Math.Min(minAlphaF,value);maxAlphaF=Math.Max(maxAlphaF,value);}
    else{sum+=value;maximum=Math.Max(maximum,value);if(value!=0)nonzeroF++;}
   }
  }
  if(opaque&&(minAlphaF!=1||maxAlphaF!=1))throw new InvalidDataException("The GPU did not return a complete opaque image. This frame was not completed.");
  return new(sum/(pixels*3d),maximum,nonzeroF,minAlphaF,maxAlphaF);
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
