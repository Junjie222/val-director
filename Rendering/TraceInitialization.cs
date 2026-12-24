using System.Runtime.ExceptionServices;

namespace ValorantMvm;

internal sealed class TraceInitialization
{
 enum Phase { Uninitialized,Initializing,Ready,Failed }
 Phase phase;ExceptionDispatchInfo? failure;
 internal bool IsReady=>phase==Phase.Ready;
 // What Run made was given back: the next Run makes it again. A failed start stays failed, except for want of
 // memory: its buffers were given back and there may be room the next time.
 internal void Reset(){if(phase==Phase.Ready)phase=Phase.Uninitialized;}
 // After a minute without a traced picture when memory is short, after ten minutes otherwise: starting the tracer again costs seconds.
 internal static bool GiveBack(TimeSpan unused,ulong? available)=>unused>=TimeSpan.FromMinutes(10)||unused>=TimeSpan.FromMinutes(1)&&available is { } free&&free<MemoryRelease.ShortBelow;
 internal void Run(Action initialize)
 {
  if(phase==Phase.Ready)return;
  failure?.Throw();
  if(phase==Phase.Initializing)throw new InvalidOperationException("Path tracer initialization cannot re-enter itself.");
  phase=Phase.Initializing;
  try{initialize();phase=Phase.Ready;}
  catch(Exception error)when(LowMemory.Is(error)){phase=Phase.Uninitialized;throw;}
  catch(Exception error)
  {
   phase=Phase.Failed;
   failure=ExceptionDispatchInfo.Capture(new InvalidOperationException($"Path tracer initialization failed: {error.GetBaseException().Message} Close and reopen the viewport before retrying; no further initialization resources will be allocated in this viewport.",error));
   failure.Throw();
  }
 }
}
