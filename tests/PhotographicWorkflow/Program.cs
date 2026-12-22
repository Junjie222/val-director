using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using ValorantMvm;

static class Program
{
 static readonly List<string> checks=[];
 static void Check(string name,bool value){if(!value)throw new InvalidDataException(name);checks.Add(name);Console.WriteLine("PASS "+name);}
 [STAThread] static int Main(string[] args)
 {
  try
  {
   foreach(var (w,h,x,y) in new[]{(3840,2160,960,540),(1920,1200,864,540),(1080,1920,304,540),(641,359,641,359),(1921,1080,960,540)})
   {var actual=PhotographicRequest.ProofSize(w,h);Check($"Proof fits {w}x{h}",actual==(x,y));}
   var project=new CineProject{Name="captured",SceneKeys=[new(){Property="sun.intensity",Keys=[new(){TimeMs=1,Value=[2]}]}]};
   var points=new double[]{1,2,3};var objects=new List<SceneObject>{new(){Name="captured light",Paint=new(){Strokes=[new(){Points=points}]}}};var skins=new List<CineSkinOverride>{new(1,"weapon","captured")};
   var frame=new ReplayFrame(123,new(1,2,3,4,5,6,13),1,2,false,false,"fixture"){WorldSkins=skins};
   var full=new PhotographicStillDialog.Selection(3840,2160,512,args[0],false);
   var request=new PhotographicRequest(full,project,frame,new(){Objects=objects},true,false,"replay","scene",new{Value=2});
   points[0]=99;project.Name="changed";project.SceneKeys![0].Keys[0].Value[0]=9;objects[0]=objects[0] with{Name="changed"};skins[0]=new(1,"weapon","changed");
   Check("Request freezes project and nested key values",request.Project.Name=="captured"&&request.Project.SceneKeys![0].Keys[0].Value[0]==2);
   Check("Request freezes composition objects and frame skins",request.Composition.Objects![0].Name=="captured light"&&request.Frame.WorldSkins![0].CosmeticKey=="captured");
   Check("Request freezes nested paint arrays",request.Composition.Objects![0].Paint!.Strokes![0].Points[0]==1);
   request.Composition.Objects![0].Paint!.Strokes![0].Points[0]=77;
   Check("Reading composition cannot mutate retry paint",request.Composition.Objects![0].Paint!.Strokes![0].Points[0]==1);
   request.Project.SceneKeys![0].Keys[0].Value[0]=7;
   Check("Reading request cannot mutate retry snapshot",request.Project.SceneKeys![0].Keys[0].Value[0]==2);
   var proof=full.AsProof();Check("Proof leaves full selection unchanged",proof.Width==960&&proof.Height==540&&proof.Samples==32&&proof.IsProof&&full.Width==3840&&full.Samples==512&&!full.IsProof);
   var priorKeys=RenderSettings.SceneKeys;var priorEffects=EffectSwitches.Current;
   var capturedKeys=new SceneKeyAnimation(request.Project.SceneKeys!);var capturedEffects=new EffectSwitches{Muzzle=new(false,0)};
   try{using var draw=new PhotographicDrawState(capturedKeys,capturedEffects).Enter();Check("Native finish uses captured actor keys and effects",ReferenceEquals(RenderSettings.SceneKeys,capturedKeys)&&ReferenceEquals(EffectSwitches.Current,capturedEffects));throw new IOException("fixture");}catch(IOException){}
   Check("Native finish scope restores editor settings after failure",ReferenceEquals(RenderSettings.SceneKeys,priorKeys)&&ReferenceEquals(EffectSwitches.Current,priorEffects));
   var priorMedia=ScreenMedia.ProjectFolder;var priorAgentOverride=Environment.GetEnvironmentVariable("MVM_AGENT_STATES_OFF");
   try
   {
    Environment.SetEnvironmentVariable("MVM_AGENT_STATES_OFF",null);
    var liveEffects=new EffectSwitches{AgentStates=new(false,0)};EffectSwitches.Current=liveEffects;
    var liveMedia=Path.Combine(args[0],"live-media");ScreenMedia.ProjectFolder=liveMedia;
    var capturedMedia=Path.Combine(args[0],"captured-media");var exportState=new PhotographicDrawState(capturedKeys,new(){AgentStates=new(true,1)},capturedMedia);
    var writer=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);var sampledCapturedState=false;
    var exporting=exportState.Capture(()=>{sampledCapturedState=EffectSwitches.AgentStatesOn&&ReferenceEquals(RenderSettings.SceneKeys,capturedKeys)&&ScreenMedia.ProjectFolder==capturedMedia;return writer.Task;});
    Check("Export capture uses frozen Agent States after an editor change",sampledCapturedState);
    Check("Export restores editor state before its writer is awaited",!exporting.IsCompleted&&ReferenceEquals(EffectSwitches.Current,liveEffects)&&ReferenceEquals(RenderSettings.SceneKeys,priorKeys)&&ScreenMedia.ProjectFolder==liveMedia);
    writer.SetResult(1);Check("Export continues with its captured writer task",exporting.GetAwaiter().GetResult()==1);
    try{exportState.Capture<int>(()=>throw new IOException("capture failed"));}catch(IOException){}
    Check("Failed export capture restores current editor state",ReferenceEquals(EffectSwitches.Current,liveEffects)&&ReferenceEquals(RenderSettings.SceneKeys,priorKeys)&&ScreenMedia.ProjectFolder==liveMedia);
   }
   finally{EffectSwitches.Current=priorEffects;ScreenMedia.ProjectFolder=priorMedia;Environment.SetEnvironmentVariable("MVM_AGENT_STATES_OFF",priorAgentOverride);}
   var escaped=false;try{PhotographicAcceptance.Contained(args[0],Path.Combine(args[0],"..","outside"));}catch(IOException){escaped=true;}Check("Acceptance rejects paths outside explicit sandbox",escaped);
   var overlay=new RenderProgressOverlay();var retried=0;var diagnosed=0;
   overlay.Begin("one","","Sample");var generation=overlay.JobGeneration;
   overlay.SetFailureActions(generation,()=>retried++,()=>diagnosed++);
   Check("Running jobs never expose failure actions",!overlay.RetryAvailable&&!overlay.DiagnosticsAvailable);
   overlay.End("failed",false,false);overlay.SetFailureActions(generation,()=>retried++,()=>diagnosed++);
   Check("Failure exposes supported actions",overlay.RetryAvailable&&overlay.DiagnosticsAvailable);
   var stale=overlay.FailureActionForChecks(true);overlay.RequestDiagnostics();overlay.RequestRetry();overlay.RequestRetry();
   Check("Retry is consumed once and diagnostics works",retried==1&&diagnosed==1&&!overlay.RetryAvailable);
   overlay.Begin("two","","Sample");stale();overlay.SetFailureActions(generation,()=>retried++,()=>diagnosed++);
   Check("Old callbacks cannot retry or attach to another generation",retried==1&&!overlay.RetryAvailable&&!overlay.DiagnosticsAvailable);
   var cancelled=0;overlay.CancelRequested+=()=>cancelled++;overlay.RequestCancel();overlay.RequestCancel();overlay.End("cancelled",false,false);
   Check("Cancellation signals once and has no unsupported actions",cancelled==1&&!overlay.RetryAvailable&&!overlay.DiagnosticsAvailable);
   Directory.CreateDirectory(args[0]);File.WriteAllText(Path.Combine(args[0],"results.json"),System.Text.Json.JsonSerializer.Serialize(new{Passed=true,Checks=checks}));return 0;
  }
  catch(Exception e){Console.Error.WriteLine(e);return 1;}
 }
}
