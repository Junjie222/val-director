using System.Numerics;
using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Sunbeam visibility map. Every traced sample sent one shadow ray per pixel from a random point on the camera ray toward the sun; on the
// measured Haven shot that was 35% of sampling time. All those points lie within the beam range (plus lens) of the eye, so once per
// export/preview frame a pass traces, for each texel of four nested sun-facing square grids around the eye, the sunward-most blocker a
// shadow ray along that texel's line would meet (same triangles, cutouts, culling and skipped particles/glass as transmit()). A sample then
// reads its scattering point's texel, jittered by up to half a texel (a tent filter between texel lines): lit when the blocker is no
// farther sunward than transmit()'s 0.01 cm self-hit margin. Tinted-glass shadows, the live Rendered viewport and the stack traversals keep
// the exact ray. MVM_TRACE_SHAFT_MAP_OFF=1 = exact ray every sample; MVM_TRACE_SHAFT_MAP_SIZE = texels per grid side (default 2048).
sealed partial class GpuWorldRenderer
{
 int shaftMapTex,shaftMapSize,shaftMapQuery;Vector3 traceWorldMin,traceWorldMax;
 internal static int ShaftMapSize=>int.TryParse(Environment.GetEnvironmentVariable("MVM_TRACE_SHAFT_MAP_SIZE"),out var n)?Math.Clamp(n,256,4096):2048;
 // Nested grid half-widths (ratio 3); the outer one holds every scattering point.
 internal static float[] ShaftMapRadii(double shaftMaxCm,double lensRadiusCm){var outer=(float)(Math.Max(shaftMaxCm,0)+Math.Max(lensRadiusCm,0)+50);return [outer/27,outer/9,outer/3,outer];}
 // Distance along the sun direction from the eye to the map rays' start plane: sunward of the whole world box and of every covered point.
 internal static float ShaftMapStart(Vector3 worldMin,Vector3 worldMax,Vector3 eye,Vector3 towardSun,float outerRadius)
 {
  var far=outerRadius;for(var i=0;i<8;i++){var k=new Vector3((i&1)!=0?worldMax.X:worldMin.X,(i&2)!=0?worldMax.Y:worldMin.Y,(i&4)!=0?worldMax.Z:worldMin.Z);far=Math.Max(far,Vector3.Dot(k-eye,towardSun));}
  return far+10000;
 }
 internal static bool ShaftMapWanted(bool shafts,bool glassShadows,bool interactive,bool registerShadows,bool fastBvh)=>shafts&&!glassShadows&&!interactive&&registerShadows&&fastBvh&&Environment.GetEnvironmentVariable("MVM_TRACE_SHAFT_MAP_OFF")!="1";
 void MeasureTraceWorld(float[] vertexArray)
 {
  var lo=new Vector3(float.MaxValue);var hi=new Vector3(float.MinValue);
  for(var i=0;i+2<vertexArray.Length;i+=12){var p=new Vector3(vertexArray[i],vertexArray[i+1],vertexArray[i+2]);lo=Vector3.Min(lo,p);hi=Vector3.Max(hi,p);}
  if(lo.X>hi.X)lo=hi=Vector3.Zero;(traceWorldMin,traceWorldMax)=(lo,hi);
 }
 // Before sample 0 (and its timer query) is dispatched. The pass is its own program (the sample's variant plus MVM_SHAFT_MAP_BUILD), so the
 // sample program carries only the map lookup. False while that program compiles in the background: the caller retries on a later frame.
 bool BuildShaftMap(TraceVariantKey sampleKey,int sampleProgram,Vector3 eye,Vector3 sunDir,float[] radii,float cullSign)
 {
  var key=sampleKey with{Prefix=sampleKey.Prefix+"\n#define MVM_SHAFT_MAP_BUILD\n"};if(!traceVariants.TryGetValue(key,out var build))build=StartVariant(key);if(!VariantReady(key,build,!traceParallelCompile))return false;
  var program=build.Program;GL.UseProgram(program);int U(string name)=>TraceUniform(program,name);
  var n=ShaftMapSize;
  if(shaftMapTex==0||shaftMapSize!=n)
  {
   if(shaftMapTex!=0)GL.DeleteTexture(shaftMapTex);shaftMapTex=GL.GenTexture();shaftMapSize=n;GL.BindTexture(TextureTarget.Texture2D,shaftMapTex);GL.TexStorage2D(TextureTarget2d.Texture2D,1,SizedInternalFormat.R32f,n,4*n);
   RequireTraceCommand("sunbeam map storage");
  }
  var start=ShaftMapStart(traceWorldMin,traceWorldMax,eye,-Vector3.Normalize(sunDir),radii[3]);
  GL.BindImageTexture(2,shaftMapTex,0,false,0,TextureAccess.ReadWrite,SizedInternalFormat.R32f);
  GL.Uniform3(U("uEye"),eye.X,eye.Y,eye.Z);GL.Uniform3(U("uSunDir"),sunDir.X,sunDir.Y,sunDir.Z);GL.Uniform1(U("uDynRoot"),WideActive?dynWideRoot:dynRoot);GL.Uniform1(U("uWorldRoot"),WideActive?worldWideRoot:worldTraceRoot);GL.Uniform1(U("uPackedTriangles"),tracePackedTriangles?1:0);
  GL.Uniform1(U("uShaftMapN"),n);GL.Uniform4(U("uShaftMapR"),radii[0],radii[1],radii[2],radii[3]);GL.Uniform1(U("uShaftMapStart"),start);
  // The map rays run from the sun toward the scene: the reversed cull sign makes tri() keep or cull each triangle as a ray toward the sun would.
  GL.Uniform1(U("uCullSign"),-cullSign);
  if(shaftMapQuery==0)shaftMapQuery=GL.GenQuery();GL.BeginQuery(QueryTarget.TimeElapsed,shaftMapQuery);
  const int band=256;for(var row=0;row<4*n;row+=band){GL.Uniform1(U("uRowOffset"),row);GL.DispatchCompute((n+7)/8,(Math.Min(band,4*n-row)+7)/8,1);}
  GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit);GL.EndQuery(QueryTarget.TimeElapsed);
  GL.UseProgram(sampleProgram);
  GL.GetQueryObject(shaftMapQuery,GetQueryObjectParam.QueryResult,out long ns);traceShaftMapMs=ns/1e6;traceGpuSamplingMs+=traceShaftMapMs;
  RequireTraceCommand("sunbeam map");return true;
 }
}
