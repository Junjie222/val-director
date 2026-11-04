using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 // The interactive tracer submits one small band, then yields until its fence signals. A completed sample
 // is the only point at which a resolve may read accumulation: partial samples have unequal pixel counts.
 IntPtr traceChunkFence;
 int traceChunkRow,traceChunkEnd,traceChunkRows=8;
 internal static int InteractiveTraceRows(int completedRows,double gpuMs)
  =>Math.Clamp((int)(completedRows*6/Math.Max(gpuMs,.05)/8)*8,8,64);
 internal bool TraceSampleInProgress=>traceChunkFence!=IntPtr.Zero||traceChunkRow>0;
 internal bool StepTraceSample(ReplayFrame frame,int maxBounces=5,CompositionSettings? composition=null)
  =>TraceSampleCore(frame,maxBounces,composition,true);
 internal void CancelTraceChunks()
 {
  if(traceChunkFence!=IntPtr.Zero){GL.DeleteSync(traceChunkFence);traceChunkFence=IntPtr.Zero;}
  traceChunkRow=traceChunkEnd=0;traceChunkRows=8;
 }
 bool CompleteTraceChunk()
 {
  var ready=GL.ClientWaitSync(traceChunkFence,ClientWaitSyncFlags.None,0);
  if(ready==WaitSyncStatus.TimeoutExpired)return false;
  if(ready==WaitSyncStatus.WaitFailed)throw new InvalidOperationException("The interactive trace fence failed.");
  GL.GetQueryObject(traceSampleQuery,GetQueryObjectParam.QueryResultAvailable,out int timingReady);
  if(timingReady==0)return false;
  GL.DeleteSync(traceChunkFence);traceChunkFence=IntPtr.Zero;
  GL.GetQueryObject(traceSampleQuery,GetQueryObjectParam.QueryResult,out long ns);var ms=ns/1e6;traceGpuSamplingMs+=ms;
  // Aim for six milliseconds of GPU work, always aligned to the shader's eight-row workgroup.
  // A conservative cap also bounds a suddenly more expensive view after the first band.
  traceChunkRows=InteractiveTraceRows(traceChunkEnd-traceChunkRow,ms);
  traceChunkRow=traceChunkEnd;
  if(traceChunkRow<traceH)return false;
  traceChunkRow=traceChunkEnd=0;TraceSamplesDone++;
  if(traceAdaptiveSampling&&TraceSamplesDone%32==0)ReadAdaptiveStatistics();
  return true;
 }
}
