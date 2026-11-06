using System.Runtime.ExceptionServices;

namespace ValorantMvm;

internal sealed class TraceInitialization
{
 enum Phase { Uninitialized,Initializing,Ready,Failed }
 Phase phase;ExceptionDispatchInfo? failure;
 internal bool IsReady=>phase==Phase.Ready;
 internal void Run(Action initialize)
 {
  if(phase==Phase.Ready)return;
  failure?.Throw();
  if(phase==Phase.Initializing)throw new InvalidOperationException("Path tracer initialization cannot re-enter itself.");
  phase=Phase.Initializing;
  try{initialize();phase=Phase.Ready;}
  catch(Exception error)
  {
   phase=Phase.Failed;
   failure=ExceptionDispatchInfo.Capture(new InvalidOperationException($"Path tracer initialization failed: {error.GetBaseException().Message} Close and reopen the viewport before retrying; no further initialization resources will be allocated in this viewport.",error));
   failure.Throw();
  }
 }
}
