using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;
namespace ValorantMvm;

// Path-traced render passes (RenderPasses.cs). The MVM_PASS_AOVS trace variant accumulates, per pixel, beside the beauty's own
// samples: [0] primary-visibility sample counts per layer group (world, players, first-person, effects; the rest is sky),
// [1] planar depth sums per group, [2] camera-space normal sum + count, [3] additive light from effects materials and [4] from
// player materials (both already inside the primary additive buffer). Nothing else in the trace changes.
sealed partial class GpuWorldRenderer
{
 internal const int PassAovVec4=5;
 bool tracePassAovs;int tracePassAov,traceMatGroups,passTraceProgram,passAdaptiveTraceProgram,traceDynamicMaterials;long tracePassAovBytes;
 internal bool TracePassAovs=>tracePassAovs;
 // Shared by ordinary tracing and AOV tracing: a small per-material classification buffer, never a per-pixel allocation.
 void EnsureTraceMaterialGroups()
 {
  if(traceMatGroups==0){traceMatGroups=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,traceMatGroups);var zero=new uint[worldMats+DynMats];GL.BufferData(BufferTarget.ShaderStorageBuffer,zero.Length*4,zero,BufferUsageHint.DynamicDraw);}
 }
 // Call after BeginTrace and before SetTraceDynamics. BeginTrace itself switches the AOV kernel off, so an abandoned pass job can
 // never leave an ordinary trace running the AOV variant.
 internal void BeginTracePasses(int width,int height)
 {
  InitializeTracer();
  EnsureTraceMaterialGroups();
  var bytes=(long)width*height*PassAovVec4*16;
  if(tracePassAov==0||tracePassAovBytes!=bytes){if(tracePassAov!=0)GL.DeleteBuffer(tracePassAov);tracePassAov=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,tracePassAov);GL.BufferData(BufferTarget.ShaderStorageBuffer,(IntPtr)bytes,IntPtr.Zero,BufferUsageHint.DynamicCopy);tracePassAovBytes=bytes;}
  GL.BindBuffer(BufferTarget.ShaderStorageBuffer,tracePassAov);GL.ClearBufferData(BufferTarget.ShaderStorageBuffer,PixelInternalFormat.R32f,GlPixelFormat.Red,PixelType.Float,IntPtr.Zero);
  tracePassAovs=true;
 }
 internal void EndTracePasses(){tracePassAovs=false;if(tracePassAov!=0){GL.DeleteBuffer(tracePassAov);tracePassAov=0;tracePassAovBytes=0;}}
 // CPU-only half of EndTracePasses for callers outside the GL callback (cancel, failure): the buffer is released on the next frame.
 internal void DisableTracePasses()=>tracePassAovs=false;
 internal long TracePassAovBytes=>tracePassAov==0?0:tracePassAovBytes;
 internal float[] ReadTracePassAovs()
 {
  var data=new float[traceW*traceH*PassAovVec4*4];GL.MemoryBarrier(MemoryBarrierFlags.BufferUpdateBarrierBit|MemoryBarrierFlags.ShaderStorageBarrierBit);
  GL.BindBuffer(BufferTarget.ShaderStorageBuffer,tracePassAov);GL.GetBufferSubData(BufferTarget.ShaderStorageBuffer,IntPtr.Zero,data.Length*4,data);return data;
 }
 internal float[] ReadTraceSampleCounts()
 {
  var n=new float[traceW*traceH];if(!traceAdaptiveSampling){Array.Fill(n,(float)TraceSamplesDone);return n;}
  GL.MemoryBarrier(MemoryBarrierFlags.TextureUpdateBarrierBit);GL.BindTexture(TextureTarget.Texture2D,sampleCountsTex);GL.GetTexImage(TextureTarget.Texture2D,0,GlPixelFormat.Red,PixelType.Float,n);return n;
 }
 // The same resolve with the effects' (and optionally players') additive light taken out of the primary additive buffer; the
 // buffer is restored afterwards, so the Everything resolve is untouched.
 internal byte[] ResolveTraceWithout(float[] aov,bool effects,bool players,CompositionSettings composition)
 {
  var original=new float[traceW*traceH*4];GL.MemoryBarrier(MemoryBarrierFlags.TextureUpdateBarrierBit);GL.BindTexture(TextureTarget.Texture2D,primaryAdditiveTex);GL.GetTexImage(TextureTarget.Texture2D,0,GlPixelFormat.Rgba,PixelType.Float,original);
  var reduced=(float[])original.Clone();
  Parallel.For(0,traceW*traceH,i=>{for(var c=0;c<3;c++){var v=reduced[i*4+c];if(effects)v-=aov[(i*PassAovVec4+3)*4+c];if(players)v-=aov[(i*PassAovVec4+4)*4+c];reduced[i*4+c]=v;}});
  void Upload(float[] data){GL.BindTexture(TextureTarget.Texture2D,primaryAdditiveTex);GL.TexSubImage2D(TextureTarget.Texture2D,0,0,0,traceW,traceH,GlPixelFormat.Rgba,PixelType.Float,data);}
  Upload(reduced);try{return ResolveTrace(composition);}finally{Upload(original);}
 }
}
