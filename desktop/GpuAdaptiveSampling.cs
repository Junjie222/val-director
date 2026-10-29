using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 const string TraceStatisticsShader="""
  #version 460
  layout(local_size_x=16,local_size_y=16) in;
  layout(r32f,binding=0) uniform readonly image2D uSampleCounts;
  layout(rgba32f,binding=1) uniform readonly image2D uVariance;
  layout(std430,binding=0) buffer Summary{uint totalLow;uint totalHigh;uint activePixels;uint minimumSamples;uint maximumSamples;};
  uniform ivec2 uSize;
  shared uint counts[256];shared uint unfinished[256];shared uint smallest[256];shared uint largest[256];
  void main(){
   uint i=gl_LocalInvocationIndex;ivec2 px=ivec2(gl_GlobalInvocationID.xy);bool valid=all(lessThan(px,uSize));uint n=valid?uint(imageLoad(uSampleCounts,px).r):0u;
   counts[i]=n;unfinished[i]=valid&&imageLoad(uVariance,px).a>=0.0?1u:0u;smallest[i]=valid?n:0xffffffffu;largest[i]=n;barrier();
   for(uint step=128u;step>0u;step>>=1u){if(i<step){counts[i]+=counts[i+step];unfinished[i]+=unfinished[i+step];smallest[i]=min(smallest[i],smallest[i+step]);largest[i]=max(largest[i],largest[i+step]);}barrier();}
   if(i==0u){uint before=atomicAdd(totalLow,counts[0]);if(before>0xffffffffu-counts[0])atomicAdd(totalHigh,1u);atomicAdd(activePixels,unfinished[0]);atomicMin(minimumSamples,smallest[0]);atomicMax(maximumSamples,largest[0]);}
  }
  """;
 int adaptiveTraceProgram,sampleCountsTex,varianceTex,traceStatisticsProgram,traceStatisticsBuffer;
 bool traceAdaptiveSampling;double traceNoiseThreshold;int traceMinimumSamples;
 long tracePixelSamples,traceConvergedPixels;int traceMinPixelSamples,traceMaxPixelSamples;
 readonly uint[] traceSummaryData=new uint[5];
 public bool TraceConverged {get;private set;}
 public sealed record AdaptiveTraceStatistics(bool Enabled,double NoiseThreshold,int MinimumSamples,int SampleIterations,long PixelSamples,double MeanSamplesPerPixel,int MinimumSamplesPerPixel,int MaximumSamplesPerPixel,long ConvergedPixels,long TotalPixels);
 public AdaptiveTraceStatistics TraceAdaptiveStatistics=>new(traceAdaptiveSampling,traceNoiseThreshold,traceMinimumSamples,TraceSamplesDone,traceAdaptiveSampling?tracePixelSamples:(long)traceW*traceH*TraceSamplesDone,traceAdaptiveSampling?tracePixelSamples/Math.Max(1d,(double)traceW*traceH):TraceSamplesDone,traceAdaptiveSampling?traceMinPixelSamples:TraceSamplesDone,traceAdaptiveSampling?traceMaxPixelSamples:TraceSamplesDone,traceAdaptiveSampling?traceConvergedPixels:0,(long)traceW*traceH);
 void ReadAdaptiveStatistics()
 {
  if(!traceAdaptiveSampling)return;
  if(traceStatisticsBuffer==0){traceStatisticsBuffer=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,traceStatisticsBuffer);GL.BufferData(BufferTarget.ShaderStorageBuffer,traceSummaryData.Length*sizeof(uint),IntPtr.Zero,BufferUsageHint.DynamicRead);}
  traceSummaryData[0]=traceSummaryData[1]=traceSummaryData[2]=traceSummaryData[4]=0;traceSummaryData[3]=uint.MaxValue;
  GL.BindBuffer(BufferTarget.ShaderStorageBuffer,traceStatisticsBuffer);GL.BufferSubData(BufferTarget.ShaderStorageBuffer,IntPtr.Zero,traceSummaryData.Length*sizeof(uint),traceSummaryData);GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,0,traceStatisticsBuffer);
  GL.UseProgram(traceStatisticsProgram);GL.Uniform2(TraceUniform(traceStatisticsProgram,"uSize"),traceW,traceH);GL.BindImageTexture(0,sampleCountsTex,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.R32f);GL.BindImageTexture(1,varianceTex,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);
  GL.DispatchCompute((traceW+15)/16,(traceH+15)/16,1);GL.MemoryBarrier(MemoryBarrierFlags.ShaderStorageBarrierBit|MemoryBarrierFlags.BufferUpdateBarrierBit);GL.BindBuffer(BufferTarget.ShaderStorageBuffer,traceStatisticsBuffer);GL.GetBufferSubData(BufferTarget.ShaderStorageBuffer,IntPtr.Zero,traceSummaryData.Length*sizeof(uint),traceSummaryData);
  tracePixelSamples=checked((long)(((ulong)traceSummaryData[1]<<32)|traceSummaryData[0]));traceConvergedPixels=(long)traceW*traceH-traceSummaryData[2];traceMinPixelSamples=checked((int)traceSummaryData[3]);traceMaxPixelSamples=checked((int)traceSummaryData[4]);TraceConverged=traceSummaryData[2]==0;
  var pixels=(long)traceW*traceH;if(traceConvergedPixels<0||traceConvergedPixels>pixels||traceMinPixelSamples<1||traceMaxPixelSamples>TraceSamplesDone||traceMinPixelSamples>traceMaxPixelSamples||tracePixelSamples<pixels*traceMinPixelSamples||tracePixelSamples>pixels*traceMaxPixelSamples)throw new InvalidDataException("Adaptive GPU sample statistics are inconsistent.");
 }
}
