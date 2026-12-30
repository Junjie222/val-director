using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ValorantMvm;

sealed partial class StudioWindow
{
 internal PhotographicOutcome? LastPhotographicOutcome {get;private set;}
 internal Task<PhotographicOutcome>? PhotographicAttemptTask {get;private set;}
 internal Action<PhotographicStage>? PhotographicStageObserved {get;set;}
 internal async Task<PhotographicOutcome> RenderPhotographicStillAsync(PhotographicStillDialog.Selection? selection=null)
 {
  Dispatcher.VerifyAccess();
  PhotographicOutcome Reject(string reason)=>new(Guid.NewGuid().ToString("N"),PhotographicState.Rejected,Error:reason);
  if(rendering||!CommitEnvironmentEdits())return Reject("Another render is running or a scene value is invalid.");StopPlayback();
  var selected=selection;if(selected is null){var dialog=new PhotographicStillDialog(this);if(dialog.ShowDialog()!=true||dialog.Selected is not { } accepted)return Reject("No render selected.");selected=accepted;}
  try
  {
   var frame=FrameAt(time);if(tab==0&&frame.ActorView is null)frame=frame with{FirstPersonWeapon=false,PovCharacterGuid=-1,Pov=PovKind.None};frame=OutputFraming.Reframe(frame,selected.Width,selected.Height);
   var snapshot=project.Copy();Capture(snapshot);
   var request=new PhotographicRequest(selected,snapshot,frame,RenderSettings.CompositionAt(time),tab==0&&frame.ActorView is null,selected.OpenFolder??RenderSettings.OpenFolderWhenDone,replay.ReplaySha256,gpu.SourceScene.SourceSha256,RenderMovementLog(time),ScreenMedia.ProjectFolder);
   return await (PhotographicAttemptTask=RunPhotographicRequestAsync(request,project));
  }
  catch(Exception error)when(error is IOException or ArgumentException){status.Text=error.Message;return Reject(error.Message);}
 }
 async Task<PhotographicOutcome> RunPhotographicRequestAsync(PhotographicRequest request,CineProject origin)
 {
  Dispatcher.VerifyAccess();var attempt=Guid.NewGuid().ToString("N");
  PhotographicOutcome Reject(string reason)=>new(attempt,PhotographicState.Rejected,Error:reason);
  if(rendering)return Reject("Another render is running.");
  if(!ReferenceEquals(project,origin)||replay.ReplaySha256!=request.ReplaySha||gpu.SourceScene.SourceSha256!=request.SceneSha)return Reject("The source project changed. Render again from the current project.");
  var selected=request.Selection;var frame=request.Frame;var evaluated=request.Composition;var snapshot=request.Project;var keys=new SceneKeyAnimation(snapshot.SceneKeys??[]);
  var stamp=DateTime.Now.ToString("yyyyMMdd-HHmmss-fff",System.Globalization.CultureInfo.InvariantCulture);
  var file=Path.Combine(selected.Folder,$"Photographic {stamp} {attempt[..8]} {selected.Width}x{selected.Height}.png");PhotographicStorage.Job? work=null;
  if(!BeginRender(selected.IsProof?"Photographic proof":"Photographic still",$"{Clock(frame.TimeMs)} | {selected.Width}x{selected.Height} | {selected.Samples} samples","Sample"))return Reject("The render could not start.");
  var generation=progressOverlay.JobGeneration;var cancellation=renderCts!.Token;var sourceScene=gpu.SourceScene;var sourceMatch=match;
  bool Current()=>rendering&&progressOverlay.JobGeneration==generation;
  void Stage(string stage,int sample=0,int total=0,int? processId=null,DateTime? processStartedUtc=null,JsonElement? device=null)
  {
   if(!Current())return;
   try{PhotographicStageObserved?.Invoke(new(attempt,stage,work?.Directory,sample,total,processId,processStartedUtc,device));}catch(Exception observerError){Trace.WriteLine(observerError);}
  }
  void Progress(Action update){Dispatcher.BeginInvoke(()=>{if(Current())update();});}
  var outcome=new PhotographicOutcome(attempt,PhotographicState.Failed);string? diagnostics=null;
  using var preparationPause=AutomaticReplayImport.PauseForRender();var watch=Stopwatch.StartNew();RenderLog? log=null;
  try
  {
   PhotographicStorage.ValidateOutputFolder(selected.Folder);
   Stage("waiting");progressOverlay.Hint="Waiting for replay preparation to stop";
   await AutomaticReplayImport.WaitForRenderPreparationIdleAsync(cancellation);
   Stage("preflight");progressOverlay.Hint="Checking Blender and GPU";
   var preflight=await ReleaseReadiness.Default().PhotographicAsync(cancellation);
   if(!preflight.Ready){diagnostics=preflight.Status.Diagnostics;throw new InvalidOperationException(preflight.Status.Explanation+" Check Setup on the start screen.");}
   work=PhotographicStorage.Shared.CreateJob();var scene=work.SceneDirectory;
   log=RenderLog.Start(file+".render.json",new{Job=new{Kind=selected.IsProof?"photographic_proof":"photographic_still",Attempt=attempt,Output=file,Frame=frame,SoftCameraFill=selected.SoftFill},Project=snapshot,Renderer=new{Name="Cycles materials with MVM native scene and effects",Samples=selected.Samples,Width=selected.Width,Height=selected.Height,Materials="authored photographic reinterpretation",Finish="native sky, coatings, VFX, fog, lens, exposure, Look and film"},Sources=new{ReplaySha256=request.ReplaySha,SceneSha256=request.SceneSha},Composition=RenderCompositionLog(evaluated),Effects=snapshot.Effects??EffectSwitches.Default,Limitations="Still only. Native-only props and effects do not contribute to Cycles shadows or reflections."});
   if(lookPreview is { } preview)await preview.CancelAndWaitAsync();Stage("exporting");progressOverlay.Hint="Preparing the photographic scene";
   var drawState=new PhotographicDrawState(keys,snapshot.Effects??EffectSwitches.Default,request.ProjectFolder);
   var exporting=drawState.Capture(()=>PhotographicSceneExport.ExportLoadedAsync(sourceScene,sourceMatch,frame,evaluated,keys,scene,selected.Width,selected.Height,selected.Samples,cancellation,_=>Progress(()=>progressOverlay.Report(0,3,"Stage",watch.Elapsed,null,null,0,0))));
   var exported=await exporting;
   var metadata=JsonNode.Parse(File.ReadAllText(exported.Metadata))!;metadata["lighting"]!["cameraFillPower"]=selected.SoftFill?120:0;File.WriteAllText(exported.Metadata,metadata.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
   PhotographicRender.Result result;gpu.PauseForExternalRenderer(true);
   var baseFile=Path.Combine(exported.Directory,"cycles-base.png");
   try{result=await PhotographicRender.RunAsync(exported.Directory,baseFile,selected.Samples,p=>Progress(()=>{Stage(p.Stage,p.Sample,p.Total,p.ProcessId,p.ProcessStartedUtc,p.Device);var preparing=p.Sample<=1&&p.Stage!="complete";progressOverlay.Hint=preparing?"Preparing the scene and GPU kernels":p.Stage=="complete"?"Applying your MVM scene and effects":"Rendering photographic materials";progressOverlay.Report(preparing?1:p.Sample,preparing?3:p.Total,preparing?"Stage":"Sample",watch.Elapsed,null,null,0,0);}),cancellation,blender:preflight.Blender);}
   finally{gpu.PauseForExternalRenderer(false);}
   cancellation.ThrowIfCancellationRequested();Stage("native-finish");progressOverlay.Hint="Finishing scene and effects";progressOverlay.Report(2,3,"Stage",watch.Elapsed,null,null,0,0);
   using var receipt=JsonDocument.Parse(File.ReadAllBytes(result.Receipt));var platePath=baseFile+".scene-linear.rgba32f";
   if(!receipt.RootElement.TryGetProperty("nativeFinishRequired",out var required)||required.ValueKind!=JsonValueKind.True)throw new InvalidDataException("The photographic renderer did not provide a native finishing plate.");
   var plate=await Task.Run(()=>PhotographicPlate.Read(platePath,selected.Width,selected.Height),cancellation);
   if(receipt.RootElement.GetProperty("sceneLinearPlate").GetProperty("sha256").GetString()!=ProjectSession.Hash(platePath))throw new InvalidDataException("The photographic material plate changed before finishing.");
   gpu.AuthoredCamera=request.AuthoredCamera;var pixels=await gpu.CapturePhotographicFrameAsync(frame,plate,cancellation,evaluated,frame.FirstPersonWeapon,drawState);cancellation.ThrowIfCancellationRequested();
   NativeStage.WriteAtomicFile(file,stream=>stream.Write(EncodePng(pixels,selected.Width,selected.Height)));
   var measurements=RenderFrameMeasurements(frame,evaluated,false,frame.FirstPersonWeapon,FrameDepth.Display8,request.Movement);
   var finalReceipt=new{schema="mvm-photographic-finished-1",attempt,proof=selected.IsProof,complete=true,output=file,sha256=ProjectSession.Hash(file),width=selected.Width,height=selected.Height,samples=selected.Samples,baseRender=receipt.RootElement.Clone(),nativeFinish=new{Scene=true,Paint=true,Blood=true,NativeVfx=true,Atmosphere=true,Lens=true,Look=true,Film=true,Measurements=measurements}};
   NativeStage.WriteAtomicFile(file+".photographic.json",stream=>JsonSerializer.Serialize(stream,finalReceipt,new JsonSerializerOptions{WriteIndented=true}));
   work.Complete(file+".photographic.json");
   log.Frame(0,frame.TimeMs,frame,RenderCompositionLog(evaluated),measurements);log.Finish("complete",file,new{FileBytes=new FileInfo(file).Length,RenderSeconds=watch.Elapsed.TotalSeconds,Receipt=finalReceipt,ExportDirectory=exported.Directory});
   LastRenderPath=file;progressOverlay.Report(selected.Samples,selected.Samples,"Sample",watch.Elapsed,TimeSpan.Zero,pixels,selected.Width,selected.Height);
   outcome=new(attempt,PhotographicState.Complete,file,file+".photographic.json",work.Directory);
  }
  catch(OperationCanceledException){try{work?.Cancel();}catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidOperationException){}log?.Finish("cancelled");outcome=new(attempt,PhotographicState.Cancelled,WorkDirectory:work?.Directory);}
  catch(Exception error){diagnostics=error+"\n"+diagnostics;try{work?.Fail();if(work is not null)File.WriteAllText(Path.Combine(work.Directory,"error.txt"),diagnostics);}catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidOperationException){}log?.Finish("failed",error:error);outcome=new(attempt,PhotographicState.Failed,WorkDirectory:work?.Directory,Error:error.Message);}
  finally{work?.Dispose();}
  // Retire owned work before enabling Retry or releasing the render lock.
  LastPhotographicOutcome=outcome;
  var success=outcome.State==PhotographicState.Complete;
  EndRender(success?$"Photographic still saved: {file}":outcome.State==PhotographicState.Cancelled?"Photographic still cancelled.":"Photographic still stopped: "+outcome.Error,success,success);
  if(!success)
  {
   var detail=diagnostics??"Photographic still cancelled.";
   progressOverlay.SetFailureActions(generation,()=>
   {
    if(rendering||progressOverlay.JobGeneration!=generation)return;
    if(!ReferenceEquals(project,origin)){status.Text="The source project changed. Render again from the current project.";return;}
    (PhotographicAttemptTask=RunPhotographicRequestAsync(request,origin)).Forget(this);
   },()=>System.Windows.MessageBox.Show(this,detail,"Photographic diagnostics",System.Windows.MessageBoxButton.OK,System.Windows.MessageBoxImage.Information));
  }
  else if(request.OpenFolder)OpenFolder(file);
  return outcome;
 }
}
