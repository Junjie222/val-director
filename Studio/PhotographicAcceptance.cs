using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace ValorantMvm;

// Opt-in offscreen acceptance orchestration. Every attempt enters the normal Studio method;
// this code does not export a scene, launch Blender, finish a plate or publish a render.
static class PhotographicAcceptance
{
 internal static string Required(string name)=>Environment.GetEnvironmentVariable(name) is {Length:>0} value?Path.GetFullPath(value):throw new InvalidOperationException("Set "+name+" for photographic production acceptance.");
 internal static void Contained(string root,string path)
 {
  root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));path=Path.GetFullPath(path);
  if(!path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("Acceptance path must be inside its explicit root: "+path);
  for(string? at=path;at is not null;at=Path.GetDirectoryName(at))if((Directory.Exists(at)||File.Exists(at))&&(File.GetAttributes(at)&FileAttributes.ReparsePoint)!=0)throw new IOException("Acceptance paths cannot be redirected: "+at);
 }
 internal static void Validate(string output)
 {
  var repository=Required("MVM_REPOSITORY_ROOT");var sandbox=Required("MVM_PHOTOGRAPHIC_ACCEPTANCE_ROOT");Contained(repository,sandbox);Contained(sandbox,output);Contained(sandbox,AppContext.BaseDirectory);
  foreach(var name in new[]{"MVM_PHOTOGRAPHIC_NATIVE_PROJECT","MVM_PHOTOGRAPHIC_NATIVE_REPLAY","MVM_PHOTOGRAPHIC_WORK","MVM_WORKSPACE_ROOT","MVM_KEYBINDS_DIR","MVM_PRESETS_DIR","MVM_CHECKPOINT_ROOT"})Contained(sandbox,Required(name));
  foreach(var name in new[]{"TEMP","TMP"})Contained(repository,Required(name));
  if(Environment.GetEnvironmentVariable("MVM_BLENDER_EXE") is not {Length:>0})throw new InvalidOperationException("Set MVM_BLENDER_EXE explicitly.");
  if(Environment.GetEnvironmentVariable("MVM_DATA_ROOTS") is not {Length:>0})throw new InvalidOperationException("Set the explicit replay pack root.");
  if(Environment.GetEnvironmentVariable("MVM_CRASH_REPORTS_OFF")!="1"||Environment.GetEnvironmentVariable("MVM_STARTUP_CHECKS_OFF")!="1")throw new InvalidOperationException("Disable normal crash/startup policies for the isolated acceptance process.");
 }
 internal static async Task RunAsync(StudioWindow window,CineProject project,string root,long timeMs,List<object> report)
 {
  if(window.GpuFailure is not null||window.Gpu.RenderCallbacks<2)throw new InvalidOperationException("The native viewport did not start.");
  var shot=project.Shots.Single(s=>s.Id==project.ActiveShotId);
  // This explicit acceptance case requires an authored key at the requested time. ApplyProject
  // starts in free-camera mode; copying a project alone does not select its saved authored view.
  var key=shot.Keys.Single(k=>k.TimeMs==timeMs);var camera=new CameraPose(key.X,key.Y,key.Z,key.Yaw,key.Pitch,key.Roll,key.Fov);
  window.SelectTab(0);window.SeekTo(timeMs);window.SetFreePoseForChecks(camera);
  if(window.Current?.Camera!=camera)throw new InvalidDataException("Acceptance camera differs from the captured project key.");
  var stages=new List<PhotographicStage>();var cancelAtRender=false;var cancellationObserved=false;
  window.PhotographicStageObserved=stage=>{stages.Add(stage);if(cancelAtRender&&stage.Stage=="rendering"){cancelAtRender=false;cancellationObserved=true;window.ProgressOverlay.RequestCancel();}};
  async Task<PhotographicOutcome> Await(Task<PhotographicOutcome> task)
  {
   try{return await task.WaitAsync(TimeSpan.FromSeconds(300));}
   catch(TimeoutException){window.ProgressOverlay.RequestCancel();await task.WaitAsync(TimeSpan.FromSeconds(10));throw;}
  }
  async Task Verify(PhotographicOutcome outcome,PhotographicState expected)
  {
   report.Add(new{Kind="photographic_production_attempt",Outcome=outcome,Stages=stages.Where(s=>s.Attempt==outcome.Attempt).ToArray()});
   if(outcome.State!=expected)throw new InvalidDataException("Production photographic outcome: "+outcome.State+". "+outcome.Error);
   if(!stages.Any(s=>s.Attempt==outcome.Attempt&&s.Stage=="rendering"&&s.Device is { } device&&device.TryGetProperty("hardwareAccelerated",out var hardware)&&hardware.ValueKind==JsonValueKind.True&&device.TryGetProperty("backend",out var backend)&&backend.GetString() is "OPTIX" or "CUDA"))throw new InvalidDataException("Actual rendering did not report a hardware backend.");
   if(window.IsRendering||window.GpuFailure is not null)throw new InvalidDataException("Studio did not recover after the photographic attempt.");
   foreach(var child in stages.Where(s=>s.Attempt==outcome.Attempt&&s.ProcessId is not null))
   {
    try{using var process=Process.GetProcessById(child.ProcessId!.Value);if(!process.HasExited&&process.StartTime.ToUniversalTime()==child.ProcessStartedUtc)throw new InvalidDataException("Owned photographic process is still running.");}catch(ArgumentException){}
   }
   var callbacks=window.Gpu.RenderCallbacks;window.Gpu.Invalidate();var deadline=Stopwatch.StartNew();while(window.Gpu.RenderCallbacks<=callbacks&&deadline.Elapsed<TimeSpan.FromSeconds(10))await Task.Delay(30);
   if(window.Gpu.RenderCallbacks<=callbacks)throw new InvalidDataException("The viewport did not resume.");
   if(outcome.WorkDirectory is null)throw new InvalidDataException("No owned photographic job was created.");
   using var marker=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(outcome.WorkDirectory,PhotographicStorage.MarkerName)));
   if(marker.RootElement.GetProperty("State").GetString()!=(expected==PhotographicState.Complete?"completed":"cancelled"))throw new InvalidDataException("Owned job marker does not match the terminal outcome.");
   if(expected==PhotographicState.Cancelled){if(outcome.Output is not null||outcome.Receipt is not null)throw new InvalidDataException("Cancellation published a final outcome.");return;}
   using var receipt=JsonDocument.Parse(File.ReadAllBytes(outcome.Receipt!));var r=receipt.RootElement;
   if(!r.GetProperty("complete").GetBoolean()||r.GetProperty("schema").GetString()!="mvm-photographic-finished-1"||r.GetProperty("sha256").GetString()!=ProjectSession.Hash(outcome.Output!)||r.GetProperty("width").GetInt32()!=640||r.GetProperty("height").GetInt32()!=360||r.GetProperty("samples").GetInt32()!=32)throw new InvalidDataException("Fresh completed proof receipt is invalid.");
   foreach(var name in new[]{"Scene","Paint","Blood","NativeVfx","Atmosphere","Lens","Look","Film"})if(!r.GetProperty("nativeFinish").GetProperty(name).GetBoolean())throw new InvalidDataException("Native finish was not completed: "+name);
   using var log=JsonDocument.Parse(File.ReadAllBytes(outcome.Output+".render.json"));var l=log.RootElement;
   if(l.GetProperty("Status").GetString()!="complete"||l.GetProperty("Settings").GetProperty("Job").GetProperty("Frame").GetProperty("Camera").Deserialize<CameraPose>()!=camera)throw new InvalidDataException("Production log did not retain the authored camera and completion.");
   foreach(var name in new[]{"scene.gltf","scene.bin","scene.json","blender.stdout.log","blender.stderr.log","cycles-base.png.scene-linear.rgba32f"})if(!File.Exists(Path.Combine(outcome.WorkDirectory,"scene",name)))throw new InvalidDataException("Fresh production artifact is missing: "+name);
  }
  try
  {
   var success=await Await(window.RenderPhotographicStillAsync(new(640,360,32,Path.Combine(root,"success"),false,true)));await Verify(success,PhotographicState.Complete);
   cancelAtRender=true;var cancelled=await Await(window.RenderPhotographicStillAsync(new(640,360,32,Path.Combine(root,"retry"),false,true)));await Verify(cancelled,PhotographicState.Cancelled);
   if(!cancellationObserved)throw new InvalidDataException("Cancellation did not occur during actual Cycles rendering.");
   var previous=window.PhotographicAttemptTask;window.ProgressOverlay.RequestRetry();var retry=window.PhotographicAttemptTask;
   if(retry is null||ReferenceEquals(previous,retry))throw new InvalidDataException("The production Retry action did not start an attempt.");
   var retried=await Await(retry);await Verify(retried,PhotographicState.Complete);
   if(new[]{success.Attempt,cancelled.Attempt,retried.Attempt}.Distinct().Count()!=3||new[]{success.WorkDirectory,cancelled.WorkDirectory,retried.WorkDirectory}.Distinct().Count()!=3)throw new InvalidDataException("Attempts reused a job identity.");
  }
  finally{window.PhotographicStageObserved=null;File.WriteAllText(Path.Combine(root,"photographic-stages.json"),JsonSerializer.Serialize(stages,new JsonSerializerOptions{WriteIndented=true}));}
 }
}
