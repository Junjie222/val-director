using System.Windows.Threading;
namespace ValorantMvm;

// When a recovery copy is due: once an edit has settled (no change between two looks a second apart), and at least every ten seconds
// while edits keep coming.
internal sealed class CheckpointPace(Func<long> changes,Func<TimeSpan> clock)
{
 internal static readonly TimeSpan Look=TimeSpan.FromSeconds(1),Longest=TimeSpan.FromSeconds(10);
 long written=changes(),seen=changes();TimeSpan? since;
 internal bool Due()
 {
  var now=changes();if(now==written)return false;var at=clock();since??=at;var settled=now==seen;seen=now;return settled||at-since>=Longest;
 }
 internal void Written(){written=seen;since=null;}
}
// The adapter is dispatcher-only; storage runs on a worker and never dispatches back during shutdown.
internal sealed class StudioCheckpoints:IDisposable
{
 internal static readonly TimeSpan Interval=TimeSpan.FromSeconds(60);
 readonly Dispatcher dispatcher;
 readonly ProjectCheckpoints store;
 readonly Func<bool> eligible;
 readonly Func<CheckpointCapture> capture;
 readonly DispatcherTimer? timer;
 readonly bool enabled;
 sealed record Status(CheckpointGeneration Generation,string? Error=null,bool Disposed=false);
 Status state;
 Task writer=Task.CompletedTask,retirement=Task.CompletedTask;
 bool closing;
 internal string? LastError=>Volatile.Read(ref state).Error;
 internal Action? BeforeStatusPublish {get;set;}
 internal Task Pending=>Task.WhenAll(writer,retirement);
 readonly CheckpointPace? pace;
 // changes: a number that grows with every edit. Without it a copy is written every minute.
 internal StudioCheckpoints(Dispatcher dispatcher,ProjectCheckpoints store,Func<bool> eligible,Func<CheckpointCapture> capture,bool offscreen=false,bool force=false,Func<long>? changes=null)
 {
  this.dispatcher=dispatcher;this.store=store;this.eligible=eligible;this.capture=capture;state=new(store.NewGeneration());
  if(force&&!store.InjectedRoot)throw new ArgumentException("Forced checkpoint tests require an explicit sandbox root.");
  enabled=!offscreen||force;if(!enabled)return;
  if(changes is not null){var clock=System.Diagnostics.Stopwatch.StartNew();pace=new(changes,()=>clock.Elapsed);}
  timer=new DispatcherTimer(DispatcherPriority.Background,dispatcher){Interval=pace is null?Interval:CheckpointPace.Look};timer.Tick+=OnTick;timer.Start();
 }
 void OnTick(object? sender,EventArgs args){if(pace is null){_=TickAsync();return;}if(!writer.IsCompleted||!eligible()||!pace.Due())return;pace.Written();_=TickAsync();}
 internal Task TickAsync()
 {
  dispatcher.VerifyAccess();if(state.Disposed||closing||!enabled||!writer.IsCompleted||!eligible())return writer;
  var owner=state.Generation;
  try{writer=Observe(store.WriteAsync(owner,capture()),owner);}catch(Exception e){PublishStatus(owner,e.Message);}
  return writer;
 }
 async Task Observe(Task work,CheckpointGeneration? owner=null)
 {
  string? error=null;try{await work.ConfigureAwait(false);}catch(Exception e){error=e.Message;}
  if(owner is not null)PublishStatus(owner,error);
 }
 void PublishStatus(CheckpointGeneration owner,string? error)
 {
  var current=Volatile.Read(ref state);if(current.Disposed||!ReferenceEquals(current.Generation,owner))return;
  BeforeStatusPublish?.Invoke();
  // Reset/dispose replace this immutable state; an already-validated old completion cannot overwrite either.
  Interlocked.CompareExchange(ref state,current with{Error=error},current);
 }
 internal Task Reset()
 {
  dispatcher.VerifyAccess();if(state.Disposed||!enabled)return Task.CompletedTask;
  retirement=Task.WhenAll(retirement,store.RetireAsync(state.Generation));_=Observe(retirement);
  Volatile.Write(ref state,new(store.NewGeneration()));
  return retirement;
 }
 internal async Task<bool> DrainForCloseAsync(TimeSpan timeout)
 {
  dispatcher.VerifyAccess();if(state.Disposed||!enabled)return true;
  timer?.Stop();closing=true;
  try{await Reset().WaitAsync(timeout).ConfigureAwait(false);return true;}
  catch(Exception e){PublishStatus(Volatile.Read(ref state).Generation,e is TimeoutException?"Checkpoint cleanup did not finish before closing.":e.Message);return false;}
 }
 public void Dispose()
 {
  dispatcher.VerifyAccess();if(state.Disposed)return;timer?.Stop();if(timer is not null)timer.Tick-=OnTick;
  if(!closing)Reset();Volatile.Write(ref state,state with{Disposed=true}); // no synchronous wait or worker callback into a closing dispatcher
 }
}
