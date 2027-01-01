using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
namespace ValorantMvm;

// A demo the loader can list. Facts come from the caller (recorded header data); unsupported demos are shown, never loaded.
// DurationMs (optional, recorded match length) bounds the campath and playhead times when the loader previews a project for this
// demo, the same bound the caller passes to CineProjectStore.Open; 0 = the store's 24 h limit.
sealed record DemoInfo(string Path,string Title,string Subtitle,IReadOnlyList<(string Label,string Value)> Facts,bool Supported,string? UnsupportedReason)
{public long DurationMs {get;init;} public string? Sha256 {get;init;} public string? Map {get;init;} public bool InspectionPending {get;init;} public ReplayPreparationState? PreparationState {get;init;}
 // What a ready replay brings: movement, shots, abilities, deaths, sounds.
 public IReadOnlyList<(string Label,bool Present)> Layers {get;init;}=[];
 // What stands in for something this PC does not have, and what to do about it.
 public string? Note {get;init;}
 // An installed pack made by an older version, with its replay at hand.
 public bool CanPrepareAgain {get;init;}
 // The replay itself is fine; only its map or agents are not on this PC.
 public bool NeedsAssets {get;init;}
 // This copy has no replay tools, so the replay has not been read at all (a source build without them).
 public bool NeedsTools {get;init;}
 // Replay tools are ready, waiting for the user to choose Read replay instead of decoding every demo automatically.
 public bool NeedsRead {get;init;}
 // Nothing of this match is left to prepare. null = being looked at. ToPrepare says how much is left (MatchReadiness.cs).
 public bool? Prepared {get;init;}=true;public string? ToPrepare {get;init;}
 public bool CanStart=>Supported&&Prepared==true;
 // A match that was read before and is only checked again, for example after new skins were made. Nothing about it is waiting for the user.
 public bool Rechecked {get;init;}
 public bool IsChecking=>InspectionPending||Rechecked&&PreparationState is ReplayPreparationState.WaitingForFile or ReplayPreparationState.Queued;
 internal static string Count(IReadOnlyCollection<DemoInfo> demos)
 {
  if(demos.Count==0)return"";
  static string Kind(DemoInfo d)=>d.Supported?d.Prepared switch{true=>"ready",false=>"unprepared",_=>"checking"}:d.IsChecking?"checking":d.NeedsTools?"tools":d.NeedsRead?"unread":d.NeedsAssets?"map":d.PreparationState switch
  {
   ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets=>"map",
   ReplayPreparationState.WaitingForFile or ReplayPreparationState.Queued or ReplayPreparationState.Preparing or ReplayPreparationState.WaitingForResources or ReplayPreparationState.Ready=>"preparing",
   ReplayPreparationState.Failed=>"failed",ReplayPreparationState.Cancelled=>"cancelled",_=>"not supported"
  };
  var kinds=demos.CountBy(Kind).ToDictionary();int Of(string kind)=>kinds.GetValueOrDefault(kind);
  (string Kind,string Text)[] rest=[("checking","checking"),("preparing","preparing"),("unread","not read"),("unprepared","to prepare"),("tools",Of("tools")==1?"needs replay tools":"need replay tools"),("map",Of("map")==1?"needs its map":"need their map"),("failed","failed"),("cancelled","cancelled"),("not supported","not supported")];
  return string.Join("  ·  ",rest.Where(r=>Of(r.Kind)>0).Select(r=>$"{Of(r.Kind)} {r.Text}").Prepend($"{Of("ready")} ready"));
 }}
// ProjectPath set = open that project; NewProjectName+NewProjectFolder set = create it (StudioStartup.CreateProject writes it before the demo loads).
sealed record LoaderChoice(string DemoPath,string? ProjectPath,string? NewProjectName,string? NewProjectFolder);
// One loading step: expected seconds (its weight in the bar) and the InitProfile marks that complete it.
sealed record LoaderStep(string Label,double Seconds,params string[] Marks);

// Loading progress driven by InitProfile marks. A known mark completes its step (and any skipped before it); an unknown mark
// still advances the bar inside the current step. Between marks the bar creeps inside the active step (up to 92% of it). Once
// that step runs past its expected time (a later step without a mark of its own may be running), the bar may creep past the
// step's end into the remaining steps, up to 60% of their weight. Steps only tick on real marks, and the bar only reaches 100%
// on Complete. The shown fraction never goes backwards. Bound: (done + 0.92*active + 0.6*remaining) / total.
sealed class LoaderProgress
{
 public LoaderProgress(IReadOnlyList<LoaderStep> steps,double startSeconds)
 {if(steps.Count==0)throw new ArgumentException("At least one step is needed.",nameof(steps));Steps=steps;Started=stepStart=startSeconds;Durations=Enumerable.Repeat(double.NaN,steps.Count).ToArray();}
 public IReadOnlyList<LoaderStep> Steps {get;}
 public double Started {get;}
 public int Current {get;private set;}
 public double[] Durations {get;}
 public string? LastMark {get;private set;}
 public double LastMarkSeconds {get;private set;}
 public int Unknown {get;private set;}
 public bool Done=>Current>=Steps.Count;
 double stepStart,partial,shown,forced=-1;
 double Weight(int i)=>Math.Max(0.05,Steps[i].Seconds);
 // Where the active step ends on the bar (the bar may pass it once that step is overdue).
 public double ActiveEnd{get{if(Done)return 1;double total=0,end=0;for(var i=0;i<Steps.Count;i++){total+=Weight(i);if(i<=Current)end+=Weight(i);}return end/total;}}
 // The most the bar can show before the next mark (see the class comment).
 public double Bound{get{if(Done)return 1;double total=0,done=0;for(var i=0;i<Steps.Count;i++){total+=Weight(i);if(i<Current)done+=Weight(i);}var own=Weight(Current);return(done+0.92*own+0.6*(total-done-own))/total;}}
 public bool Mark(string name,double seconds)
 {
  LastMark=name;LastMarkSeconds=seconds;var index=-1;
  for(var i=Current;i<Steps.Count&&index<0;i++)if(Steps[i].Marks.Any(m=>string.Equals(m,name,StringComparison.OrdinalIgnoreCase)))index=i;
  if(index<0){Unknown++;partial+=(1-partial)*0.3;return false;}
  Durations[index]=Math.Max(0,seconds-stepStart);Current=index+1;stepStart=seconds;partial=0;return true;
 }
 public void Complete(double seconds){if(!Done)Durations[Current]=Math.Max(0,seconds-stepStart);Current=Steps.Count;shown=1;}
 // For the headless capture only: hold the bar at a fixed fraction with the step that contains it active.
 internal void Force(double fraction)
 {
  forced=Math.Clamp(fraction,0,1);var total=Enumerable.Range(0,Steps.Count).Sum(Weight);double sum=0;Current=0;
  while(Current<Steps.Count&&(sum+Weight(Current))/total<=forced){Durations[Current]=Steps[Current].Seconds;sum+=Weight(Current);Current++;}
 }
 public double Fraction(double now)
 {
  if(forced>=0)return forced;if(Done)return shown=1;
  double total=0,done=0;for(var i=0;i<Steps.Count;i++){total+=Weight(i);if(i<Current)done+=Weight(i);}
  var own=Weight(Current);var rest=total-done-own;var t=Math.Max(0,now-stepStart);
  // Inside the step: up to 85% of its weight over its expected time. Once it is overdue (a later step without a mark of its
  // own may be running), creep into the remaining steps too, up to 60% of them. Steps still only tick on real marks.
  var inner=Math.Min(0.92,Math.Max(partial,0.85*(1-Math.Exp(-t/own))));var overflow=t>own&&rest>0?0.6*(1-Math.Exp(-(t-own)/Math.Max(rest,own))):0;
  shown=Math.Max(shown,(done+own*inner+rest*overflow)/total);return shown;
 }
}

// The start screen and loading screen on their own STA thread, so they keep animating while the main thread is blocked by
// scene import and renderer initialisation. Every member is thread-safe; window work is marshalled to the loader dispatcher.
static class LoaderLaunch
{
 // Marks of the sequential launcher, the studio launcher ("match data loaded", which has no "scene loaded") and the parallel-load
 // startup pass; any other mark ("map textures decoded", "world leaves converted", "renderer world uploaded", ...) only nudges the
 // bar inside the active step. Weights sit between the measured sequential launch (about 22 s) and the parallel one (about 10 s).
 public static IReadOnlyList<LoaderStep> DefaultSteps {get;}=[
  new("Checking replay",1.2,"replay opened"),
  new("Reading map",4.0,"glb parsed"),
  new("Weapons and animation",0.8,"scene loaded","match data loaded"),
  new("Building the viewer",2.4,"viewer built","window built","stage built","renderer start","renderer started"),
  new("Uploading map to the GPU",3.5,"renderer initialized"),
  new("First frame",0.3,"first frame","first frame presented","first frame drawn")];
 // What the Loading page footer says for a mark: plain words, never the internal mark name (an unknown mark reads "Working").
 static readonly Dictionary<string,string> friendly=new(StringComparer.OrdinalIgnoreCase){
  ["open replay"]="Opening the replay",["replay opened"]="Replay checked",["loads started"]="Loading started",["map file read"]="Map file read",
  ["map glTF parsed"]="Map layout read",["map geometry built"]="Map geometry built",["map textures decoded"]="Map textures decoded",["map scene assembled"]="Map assembled",
  ["glb parsed"]="Map read",["match data loaded"]="Match data checked",["viewmodels loaded"]="Weapons loaded",["actor 968 meshes loaded"]="Player model loaded",["scene loaded"]="Scene ready",["match data loaded"]="Match data loaded",
  ["world leaves converted"]="Map prepared for the GPU",["renderer inputs prefetched"]="Textures prefetched",["viewer built"]="Viewer built",["window built"]="Viewer built",
  ["stage built"]="Viewer built",["renderer start"]="Renderer started",["renderer started"]="Renderer started",["renderer lighting uploaded"]="Lighting uploaded",
  ["renderer world uploaded"]="Map uploaded",["renderer initialized"]="Renderer ready",["actor 968 uploaded"]="Player model uploaded",
  ["first frame"]="First frame drawn",["first frame presented"]="First frame drawn",["first frame drawn"]="First frame drawn"};
 public static string Friendly(string mark)=>friendly.TryGetValue(mark,out var text)?text:"Working";
 // Injected by checks (sandbox roots); read each time Home is shown.
 public static CineProjectStore Store {get{lock(gate)return store;}set{lock(gate)store=value;}}
 // The loader window closed without Finish (the user closed it). Raised on the loader thread after a pending ShowAsync returned null.
 public static event Action? Closed;
 // Checks only: replaces the window constructor, to simulate a start screen that cannot be built.
 internal static Func<LoaderWindow>? Factory {get{lock(gate)return factory;}set{lock(gate)factory=value;}}
 static readonly object gate=new();
 static CineProjectStore store=CineProjectStore.Default;
 static Func<LoaderWindow>? factory;
 static Dispatcher? dispatcher,broken;
 static Exception? brokenError;
 static Thread? thread,lastThread;
 static LoaderWindow? window;
 static nint handle;
 static TaskCompletionSource<LoaderChoice?>? pending;
 static LoaderChoice? queued;
 static (Window Viewer,bool Activate)? reveal;
 static bool subscribed;
 // A loader window closed (Finish or the user). Until the next ShowAsync, BeginLoading and Fail are no-ops: they never pop a new
 // start screen over a running viewer. endedBy remembers how that loader's dispatcher ended, for a ShowAsync that raced the close.
 static bool ended;
 static (Dispatcher D,bool ByFinish)? endedBy;
 // Checks only: runs inside ShowAsync between opening the loader and taking the gate, to reproduce a close in that window.
 internal static Action? BeforeShowGate {get{lock(gate)return beforeShowGate;}set{lock(gate)beforeShowGate=value;}}
 static Action? beforeShowGate;
 // Set by the editor before it closes, so the start screen opens on Play yourself.
 static PlayRequest? playRequest;
 internal static void RequestPlay(PlayRequest request){lock(gate)playRequest=request;}
 internal static PlayRequest? TakePlayRequest(){lock(gate){var r=playRequest;playRequest=null;return r;}}
 public static bool IsOpen{get{lock(gate)return dispatcher is not null;}}
 // The loader window's HWND, 0 while no loader window is shown.
 public static nint Handle{get{lock(gate)return handle;}}
 internal static Thread? UiThread{get{lock(gate)return thread;}}
 // The most recent loader thread, kept after it ends (checks join it).
 internal static Thread? LastUiThread{get{lock(gate)return lastThread;}}
 static LoaderWindow? Current{get{lock(gate)return window;}}
 // reopen: ShowAsync (always opens a loader). Otherwise null once a loader has ended (see ended).
 static Dispatcher? Ensure(bool reopen)
 {
  lock(gate)
  {
   if(reopen)ended=false;else if(ended)return null;
   if(dispatcher is {HasShutdownStarted:false})return dispatcher;
   Dispatcher? created=null;using var ready=new ManualResetEventSlim();
   var ui=new Thread(()=>
   {
    created=Dispatcher.CurrentDispatcher;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(created));
    created.UnhandledException+=(_,e)=>{e.Handled=true;if(CrashReporter.Enabled(NativePlacement.Offscreen,CrashReporter.Installed))CrashReporter.Report(e.Exception,"Unhandled exception on the start screen",false);try{Current?.ShowError("The start screen hit an unexpected problem: "+e.Exception.Message,e.Exception.ToString(),"Start screen error");}catch(Exception){}};
    ready.Set();Dispatcher.Run();
   }){IsBackground=true,Name="MVM loader UI"};
   ui.SetApartmentState(ApartmentState.STA);ui.Start();ready.Wait();
   dispatcher=created!;thread=lastThread=ui;var d=dispatcher;var make=factory;
   d.BeginInvoke(()=>Create(d,make));
   if(!subscribed){InitProfile.Marked+=OnMarked;subscribed=true;}
   return d;
  }
 }
 // Builds and shows the window on the loader thread. If that throws, a pending ShowAsync faults with the reason instead of
 // waiting forever, the loader thread shuts down, and the next call starts a fresh one.
 static void Create(Dispatcher d,Func<LoaderWindow>? make)
 {
  LoaderWindow? w=null;
  try
  {
   w=make is null?new LoaderWindow():make();var built=w;w.Chosen+=OnChosen;w.Closed+=(_,_)=>OnWindowClosed(built,d);
   lock(gate)window=w;w.Present();var h=new WindowInteropHelper(w).Handle;lock(gate)if(window==w)handle=h;
  }
  catch(Exception error)
  {
   TaskCompletionSource<LoaderChoice?>? waiting;
   lock(gate){if(window==w)window=null;handle=0;if(dispatcher==d){dispatcher=null;thread=null;}broken=d;brokenError=error;waiting=pending;pending=null;queued=null;}
   try{w?.Close();}catch(Exception){}
   waiting?.TrySetException(Unavailable(error));d.BeginInvokeShutdown(DispatcherPriority.Background);
  }
 }
 static InvalidOperationException Unavailable(Exception error)=>new("The start screen could not open: "+error.Message,error);
 static void OnMarked(string step,double seconds){Dispatcher? d;lock(gate)d=dispatcher;d?.BeginInvoke(()=>Current?.OnMark(step,seconds));}
 static void OnChosen(LoaderChoice choice)
 {
  TaskCompletionSource<LoaderChoice?>? waiting;lock(gate){waiting=pending;pending=null;if(waiting is null)queued=choice;}
  waiting?.TrySetResult(choice);
 }
 static void OnWindowClosed(LoaderWindow closed,Dispatcher d)
 {
  TaskCompletionSource<LoaderChoice?>? waiting;(Window Viewer,bool Activate)? next;
  lock(gate){if(window!=closed)return;window=null;handle=0;waiting=pending;pending=null;queued=null;next=reveal;reveal=null;ended=true;endedBy=(d,closed.ClosingByFinish);if(dispatcher==d){dispatcher=null;thread=null;}}
  // null strictly means the user closed the start screen; a ShowAsync still pending when Finish closes the window is cancelled.
  if(closed.ClosingByFinish)waiting?.TrySetCanceled();else waiting?.TrySetResult(null);
  if(!closed.ClosingByFinish)try{Closed?.Invoke();}catch(Exception){}
  // The viewer that waited below the loader takes over the loader's activation (never taken from another app, never off-screen).
  else if(next is {Activate:true} r&&closed.WasActive&&!NativePlacement.Offscreen)r.Viewer.Dispatcher.BeginInvoke(()=>{if(r.Viewer.IsVisible)r.Viewer.Activate();});
  d.BeginInvokeShutdown(DispatcherPriority.Background);
 }
 // Shows Home (or keeps the Error page until the user presses Back). Resolves with the user's choice, or null when the user closes
 // the window. A call replaced by a newer ShowAsync, or still pending when Finish closes the window, is cancelled
 // (OperationCanceledException), so null only ever means "the user closed the start screen". Faults with
 // InvalidOperationException if the window cannot be created. It is the only call that opens a loader again after Finish or
 // after the user closed one. If that window closes before the call registers (a close racing the call), the call resolves as
 // that close did: null for the user, cancelled for Finish.
 // inspectDemo runs on a thread-pool thread when the user browses to a demo, so it must not touch WPF objects.
 public static Task<LoaderChoice?> ShowAsync(IReadOnlyList<DemoInfo> demos,Func<string,DemoInfo> inspectDemo,DemoInfo? requestedDemo=null)
 {
  ArgumentNullException.ThrowIfNull(demos);ArgumentNullException.ThrowIfNull(inspectDemo);
  var d=Ensure(true)!;var result=new TaskCompletionSource<LoaderChoice?>(TaskCreationOptions.RunContinuationsAsynchronously);
  BeforeShowGate?.Invoke();
  TaskCompletionSource<LoaderChoice?>? previous=null;LoaderChoice? ready=null;Exception? failed;bool raced=false,byFinish=false;
  lock(gate)
  {
   failed=broken==d?brokenError:null;
   if(failed is null&&dispatcher!=d){raced=true;byFinish=endedBy is { } e&&e.D==d&&e.ByFinish;}
   else if(failed is null){previous=pending;ready=queued;queued=null;pending=ready is null?result:null;}
  }
  if(failed is not null){result.TrySetException(Unavailable(failed));return result.Task;}
  if(raced){if(byFinish)result.TrySetCanceled();else result.TrySetResult(null);return result.Task;}
  previous?.TrySetCanceled();
  var list=demos.ToList();d.BeginInvoke(()=>Current?.SetDemos(list,inspectDemo,ready is null,requestedDemo));
  if(ready is not null)result.TrySetResult(ready);
  return result.Task;
 }
 // Switches to the Loading page. Call it before the load starts: marks raised before this call are not shown. Opens the loader if
 // none was ever shown; after Finish or a user close it is a no-op (only ShowAsync opens a loader again).
 public static void BeginLoading(string title)=>BeginLoading(title,null,null);
 public static void BeginLoading(string title,string? subtitle,IReadOnlyList<LoaderStep>? steps)
 {var d=Ensure(false);var start=InitProfile.Seconds;var s=steps??DefaultSteps;d?.BeginInvoke(()=>Current?.ShowLoading(title,subtitle,s,start));}
 // Call on the viewer's thread before viewer.Show(): the viewer then opens directly below the loader instead of over it, so the
 // fill to 100% and the slide-out stay visible, and the viewer is shown without activation. After Finish the viewer takes the
 // loader's activation if the loader had it. No-op while no loader window is shown.
 public static void KeepAbove(Window viewer,bool activateAfterFinish=true)
 {
  ArgumentNullException.ThrowIfNull(viewer);viewer.VerifyAccess();if(Handle==0)return;
  viewer.ShowActivated=false;lock(gate)reveal=(viewer,activateAfterFinish);var helper=new WindowInteropHelper(viewer);
  void Place(){var loader=Handle;if(helper.Handle!=0&&loader!=0)SetWindowPos(helper.Handle,loader,0,0,0,0,NoSize|NoMove|NoActivate|NoOwnerZOrder);}
  if(helper.Handle!=0)Place();else viewer.SourceInitialized+=(_,_)=>Place();
 }
 const uint NoSize=0x1,NoMove=0x2,NoActivate=0x10,NoOwnerZOrder=0x200;
 [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] static extern bool SetWindowPos(nint hwnd,nint insertAfter,int x,int y,int cx,int cy,uint flags);
 public static void Finish()=>_=FinishAsync();
 // Fills the bar, slides the window out and closes it; completes when the loader thread has closed the window.
 public static Task FinishAsync(){Dispatcher? d;lock(gate)d=dispatcher;return d is null?Task.CompletedTask:d.InvokeAsync(async()=>{if(Current is { } w)await w.FinishAsync();}).Task.Unwrap();}
 // Shows the Error page (Back returns Home). Like BeginLoading, a no-op after Finish or a user close: once the viewer runs, report
 // its errors in the viewer (IsOpen tells whether a loader is shown). details: optional extra text for "Copy details".
 public static void Fail(string message)=>Fail(message,null);
 public static void Fail(string message,string? details){var d=Ensure(false);d?.BeginInvoke(()=>Current?.ShowError(message,details));}
 // Checks only: run work on the loader thread against the live window (never opens one).
 static Dispatcher Open(){lock(gate)return dispatcher??throw new InvalidOperationException("The loader window is not open.");}
 internal static Task<T> OnLoaderAsync<T>(Func<LoaderWindow,T> work)=>Open().InvokeAsync(()=>work(Current??throw new InvalidOperationException("The loader window is not open."))).Task;
 internal static Task OnLoaderAsync(Func<LoaderWindow,Task> work)=>Open().InvokeAsync(()=>work(Current??throw new InvalidOperationException("The loader window is not open."))).Task.Unwrap();
 internal static Task<T> OnLoaderAsync<T>(Func<LoaderWindow,Task<T>> work)=>Open().InvokeAsync(()=>work(Current??throw new InvalidOperationException("The loader window is not open."))).Task.Unwrap();
}
