using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ValorantMvm;

sealed partial class StudioWindow
{
 internal async Task RenderPhotographicStillAsync(PhotographicStillDialog.Selection? selection=null)
 {
  if(rendering||!CommitEnvironmentEdits())return;StopPlayback();
  var selected=selection;if(selected is null){var dialog=new PhotographicStillDialog(this);if(dialog.ShowDialog()!=true||dialog.Selected is not { } accepted)return;selected=accepted;}
  try{PhotographicStorage.ValidateOutputFolder(selected.Folder);}catch(Exception error)when(error is IOException or ArgumentException){status.Text=error.Message;return;}
  var frame=FrameAt(time);if(tab==0)frame=frame with{FirstPersonWeapon=false,PovCharacterGuid=-1,Pov=PovKind.None};var evaluated=RenderSettings.CompositionAt(time);var stamp=DateTime.Now.ToString("yyyyMMdd-HHmmss-fff",System.Globalization.CultureInfo.InvariantCulture);
  var file=Path.Combine(selected.Folder,$"MVM Photographic {stamp} {selected.Width}x{selected.Height}.png");string? scene=null;PhotographicStorage.Job? work=null;
  if(!BeginRender("Photographic still",$"{Clock(time)} · reworked materials · {selected.Width}×{selected.Height} · {selected.Samples} samples","Sample"))return;
  using var preparationPause=AutomaticReplayImport.PauseForRender();var watch=Stopwatch.StartNew();RenderLog? log=null;
  try
  {
   progressOverlay.Hint="Waiting for replay preparation to stop";
   await AutomaticReplayImport.WaitForRenderPreparationIdleAsync(renderCts!.Token);
   progressOverlay.Hint="Checking Blender, Cycles and the GPU device";
   var preflight=await ReleaseReadiness.Default().PhotographicAsync(renderCts!.Token);
   if(!preflight.Ready)throw new InvalidOperationException(preflight.Status.Explanation+" Open Setup on Home for instructions.\n"+preflight.Status.Diagnostics);
   work=PhotographicStorage.Shared.CreateJob();scene=work.SceneDirectory;
   var snapshot=project.Copy();Capture(snapshot);log=RenderLog.Start(file+".render.json",new{Job=new{Kind="photographic_still",Output=file,Frame=frame,SoftCameraFill=selected.SoftFill},Project=snapshot,Renderer=new{Name="Cycles materials with MVM native scene and effects",Samples=selected.Samples,Width=selected.Width,Height=selected.Height,Materials="authored photographic reinterpretation",Finish="native sky, coatings, VFX, fog, lens, exposure, Look and film"},Sources=new{replay.ReplaySha256,SceneSha256=gpu.SourceScene.SourceSha256},Composition=RenderCompositionLog(evaluated),Effects=EffectSwitches.Current,Limitations="Still only. Native-only props and effects do not contribute to Cycles shadows or reflections."});
   if(lookPreview is { } preview)await preview.CancelAndWaitAsync();progressOverlay.Hint="Preparing the photographic scene";
   var exported=await PhotographicSceneExport.ExportLoadedAsync(gpu.SourceScene,match,frame,evaluated,RenderSettings.SceneKeys,scene,selected.Width,selected.Height,selected.Samples,renderCts!.Token,_=>Dispatcher.BeginInvoke(()=>progressOverlay.Report(0,3,"Stage",watch.Elapsed,null,null,0,0)));
   var metadata=JsonNode.Parse(File.ReadAllText(exported.Metadata))!;metadata["lighting"]!["cameraFillPower"]=selected.SoftFill?120:0;File.WriteAllText(exported.Metadata,metadata.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
   PhotographicRender.Result result;gpu.PauseForExternalRenderer(true);
   var baseFile=Path.Combine(exported.Directory,"cycles-base.png");
   try{result=await PhotographicRender.RunAsync(exported.Directory,baseFile,selected.Samples,p=>Dispatcher.BeginInvoke(()=>{var preparing=p.Sample<=1&&p.Stage!="complete";progressOverlay.Hint=preparing?"Preparing the scene and GPU kernels":p.Stage=="complete"?"Applying your MVM scene and effects":"Rendering photographic materials";progressOverlay.Report(preparing?1:p.Sample,preparing?3:p.Total,preparing?"Stage":"Sample",watch.Elapsed,null,null,0,0);}),renderCts.Token,blender:preflight.Blender);}
   finally{gpu.PauseForExternalRenderer(false);}
   progressOverlay.Hint="Applying your MVM lighting, depth of field and effects";progressOverlay.Report(2,3,"Stage",watch.Elapsed,null,null,0,0);
   using var receipt=JsonDocument.Parse(File.ReadAllBytes(result.Receipt));var platePath=baseFile+".scene-linear.rgba32f";
   if(!receipt.RootElement.TryGetProperty("nativeFinishRequired",out var required)||required.ValueKind!=JsonValueKind.True)throw new InvalidDataException("The photographic renderer did not provide a native finishing plate.");
   var plate=await Task.Run(()=>PhotographicPlate.Read(platePath,selected.Width,selected.Height),renderCts.Token);
   if(receipt.RootElement.GetProperty("sceneLinearPlate").GetProperty("sha256").GetString()!=ProjectSession.Hash(platePath))throw new InvalidDataException("The photographic material plate changed before finishing.");
   gpu.AuthoredCamera=tab==0;var pixels=await gpu.CapturePhotographicFrameAsync(frame,plate,renderCts.Token,evaluated,frame.FirstPersonWeapon);renderCts.Token.ThrowIfCancellationRequested();
   NativeStage.WriteAtomicFile(file,stream=>stream.Write(EncodePng(pixels,selected.Width,selected.Height)));
   var measurements=RenderFrameMeasurements(frame,evaluated,false,frame.FirstPersonWeapon,FrameDepth.Display8);
   var finalReceipt=new{schema="mvm-photographic-finished-1",complete=true,output=file,sha256=ProjectSession.Hash(file),width=selected.Width,height=selected.Height,samples=selected.Samples,baseRender=receipt.RootElement.Clone(),nativeFinish=new{Scene=true,Paint=true,Blood=true,NativeVfx=true,Atmosphere=true,Lens=true,Look=true,Film=true,Measurements=measurements}};
   File.WriteAllText(file+".photographic.json",JsonSerializer.Serialize(finalReceipt,new JsonSerializerOptions{WriteIndented=true}));
   work.Complete(file+".photographic.json");
   log.Frame(0,frame.TimeMs,frame,RenderCompositionLog(evaluated),measurements);log.Finish("complete",file,new{FileBytes=new FileInfo(file).Length,RenderSeconds=watch.Elapsed.TotalSeconds,Receipt=finalReceipt,ExportDirectory=exported.Directory});
   LastRenderPath=file;progressOverlay.Report(selected.Samples,selected.Samples,"Sample",watch.Elapsed,TimeSpan.Zero,pixels,selected.Width,selected.Height);EndRender($"Photographic still saved in {Format(watch.Elapsed)}: {file}",true,true);if(RenderSettings.OpenFolderWhenDone)OpenFolder(file);
  }
  catch(OperationCanceledException){try{work?.Cancel();}catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidOperationException){}log?.Finish("cancelled");EndRender("Photographic still cancelled.",false,false);}
  catch(Exception error){try{work?.Fail();if(work is not null)File.WriteAllText(Path.Combine(work.Directory,"error.txt"),error.ToString());}catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidOperationException){}log?.Finish("failed",error:error);EndRender("Photographic still stopped: "+error.Message,false,false);}
  finally{work?.Dispose();}
 }
}
