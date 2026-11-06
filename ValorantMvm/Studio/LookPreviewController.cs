namespace ValorantMvm;

// A render preview is an explicit paused-frame command. Ordinary frame/settings notifications only clear stale results.
sealed class LookPreviewController : IDisposable
{
 readonly GpuReplayViewport gpu;readonly Func<bool> canPreview;readonly Action<string,bool> status;
 ReplayFrame? lastFrame;CompositionSettings? lastGlobalSettings;int revision;bool active,activeTrace,disposed;
 CancellationTokenSource? cancellation;Action<string,bool>? statusSink;Task operation=Task.CompletedTask;TaskCompletionSource<bool>? completion;
 internal bool IsVisible {get;private set;}
 internal int CompletedPreviews {get;private set;}
 internal Task LastCompletion=>completion?.Task??Task.CompletedTask;
 internal LookPreviewController(GpuReplayViewport gpu,Func<bool> canPreview,Action<string,bool> status)
 {this.gpu=gpu;this.canPreview=canPreview;this.status=status;}
 void Publish(string message,bool busy,Action<string,bool>? sink=null){status(message,busy);sink?.Invoke(message,busy);}
 internal void Request(ReplayFrame frame,bool force=false)
 {
  if(disposed||lastFrame is null)return;
  if(!force&&lastFrame==frame&&lastGlobalSettings==RenderSettings.Composition&&canPreview())return;
  var sink=statusSink;Cancel();Publish("Preview cleared after a scene or setting change. Preview render to update.",false,sink);
 }
 internal Task RequestExplicit(ReplayFrame frame,RenderPreviewRequest request,Action<string,bool>? statusSink=null,Action<byte[],int,int>? pixelsSink=null)
 {
  ArgumentNullException.ThrowIfNull(request);if(disposed)return Task.CompletedTask;
  var previous=operation;Cancel();this.statusSink=statusSink;completion=new(TaskCreationOptions.RunContinuationsAsynchronously);var done=completion;
  if(!canPreview()){Publish("Pause playback and stop camera movement to preview this frame.",false,statusSink);done.TrySetResult(false);return Task.CompletedTask;}
  lastFrame=frame;lastGlobalSettings=RenderSettings.CaptureComposition();var generation=revision;var source=new CancellationTokenSource();cancellation=source;
  Publish("Preparing "+request.Description+"…",true,statusSink);operation=RunAsync(previous,frame,request,generation,source,done,statusSink,pixelsSink);return operation;
 }
 async Task RunAsync(Task previous,ReplayFrame frame,RenderPreviewRequest request,int generation,CancellationTokenSource source,TaskCompletionSource<bool> done,Action<string,bool>? sink,Action<byte[],int,int>? pixelsSink)
 {
  try
  {
   // Cancellation may still be unwinding the preceding raster request. Its cleanup must finish before a new capture owns the surface.
   await previous;if(disposed||generation!=revision||!canPreview()){done.TrySetResult(false);return;}source.Token.ThrowIfCancellationRequested();
   active=true;activeTrace=request.Samples>0;
   var pixels=await gpu.CapturePreviewFrameAsync(frame,request,source.Token,n=>{if(generation==revision&&!disposed)Publish(request.Samples>0?$"Preview {n}/{request.Samples} samples · {request.Width} × {request.Height}":"Rendering "+request.Description+"…",true,sink);});
   if(disposed||generation!=revision||!canPreview()){done.TrySetResult(false);return;}
   if(pixelsSink is null){gpu.SetLookPreview(pixels,request.Width,request.Height);IsVisible=true;}else{pixelsSink(pixels,request.Width,request.Height);IsVisible=false;}CompletedPreviews++;Publish("Rendered preview · "+request.Description,false,sink);done.TrySetResult(true);
  }
  catch(OperationCanceledException){done.TrySetResult(false);}
  catch(Exception error){if(generation==revision&&!disposed){lastFrame=null;lastGlobalSettings=null;Publish("Preview unavailable: "+error.Message,false,sink);}done.TrySetResult(false);}
  finally{if(generation==revision){active=activeTrace=false;if(ReferenceEquals(cancellation,source))cancellation=null;}source.Dispose();}
 }
 internal void Cancel()
 {
  revision++;var sink=statusSink;statusSink=null;lastFrame=null;lastGlobalSettings=null;if(IsVisible)gpu.SetLookPreview(null,0,0);IsVisible=false;
  cancellation?.Cancel();cancellation=null;if(active&&activeTrace)gpu.CancelTrace();active=activeTrace=false;completion?.TrySetResult(false);Publish("Live gameplay view. Preview render is optional.",false,sink);
 }
 internal async Task CancelAndWaitAsync(){Cancel();await operation;}
 public void Dispose(){if(disposed)return;Cancel();disposed=true;}
}
