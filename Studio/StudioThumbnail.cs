using System.Diagnostics;
namespace ValorantMvm;

// Render > Output > Thumbnail in the Studio (ThumbnailStill.cs): the current frame at the dialog's quality and size, through the render
// pass machinery (Everything beauty + Players matte from one render), into one new folder. Returns the folder, or null when it stopped.
sealed partial class StudioWindow
{
 internal async Task<string?> RenderThumbnailAsync()
 {
  var frame=FrameAt(time);var stillTab=tab;var stillTime=time;int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;var spp=RenderSettings.Samples;var traced=RenderSettings.PathTraced;
  var subject=ThumbnailStill.Subject(project.HiddenPlayers,match.Players.Count);var subjectLabel=subject is int s?match.Players[s].Label:null;
  if(!BeginRender("Rendering thumbnail",$"{Clock(stillTime)} · {(stillTab==0?editor.Active.Name:match.Players[player].Label)} · {w}×{h} · {RenderLabel}",traced?"Sample":"Frame"))return null;
  var watch=Stopwatch.StartNew();RenderLog? renderLog=null;
  try
  {
   var weapon=stillTab==1&&frame.FirstPersonWeapon;gpu.AuthoredCamera=!weapon&&stillTab==0;
   var evaluated=RenderSettings.CompositionAt(stillTime);Directory.CreateDirectory(RenderSettings.OutputFolder);
   var who=subject is int one?" "+string.Concat(TimelineInk.Agent(match.Players[one].Label).Where(c=>!Path.GetInvalidFileNameChars().Contains(c))):"";
   var folder=Path.Combine(RenderSettings.OutputFolder,string.Create(System.Globalization.CultureInfo.InvariantCulture,$"Thumbnail {stillTime/1000d:0.000}s {(stillTab==0?"Shot":"POV")}{who} {RenderSettings.Qualities[RenderSettings.Quality].Label} {w}x{h} {DateTime.Now:yyyyMMdd-HHmmss-fff}"));
   ThumbnailStill.CreateFolder(folder);
   var job=new{Kind="thumbnail",Output=folder,TimeMs=stillTime,Camera=stillTab==0?"shot":"player",Player=player,PlayerLabel=match.Players[player].Label,Subject=subject,SubjectLabel=subjectLabel,HiddenPlayers=project.HiddenPlayers,Frame=frame,Composition=RenderCompositionLog(evaluated),IncludeFirstPersonOverlay=weapon,Crosshair=false};
   renderLog=BeginRenderLog(Path.Combine(folder,ThumbnailStill.LogFile),job);
   if(lookPreview is { } preview)await preview.CancelAndWaitAsync();
   progressOverlay.Report(0,1,traced?"Sample":"Frame",watch.Elapsed,null,null,0,0);
   // Raster: the plate is the ordinary export frame (a pass render's Everything beauty skips the raster lens: shafts, dust, depth of
   // field), then the Players matte pass of the same frame. Traced: one trace gives both, so the matte shares the plate's samples.
   var plate=traced?null:await gpu.CaptureExportFrameAsync(frame,w,h,renderCts!.Token,includeFirstPersonOverlay:weapon,composition:evaluated);
   var passes=await gpu.CapturePassesAsync(frame,w,h,ThumbnailStill.Passes,renderCts!.Token,weapon,traced?n=>Dispatcher.BeginInvoke(()=>progressOverlay.Report(n,spp,"Sample",watch.Elapsed,Remaining(watch.Elapsed,n,spp),null,0,0)):null,evaluated,preserveExposure:true);
   if(plate is not null)passes.Layer(RenderLayer.Everything).Beauty=plate;
   var result=await Task.Run(()=>ThumbnailStill.Write(folder,passes,EncodePng,subject,subjectLabel,new{Kind="thumbnail",Camera=stillTab==0?"shot":"player",TimeMs=stillTime,Renderer=traced?"path_traced":"raster",Samples=traced?spp:(int?)null,Quality=RenderSettings.Qualities[RenderSettings.Quality].Label,Composition=RenderSettings.CaptureComposition(),Effects=EffectSwitches.Current}),renderCts.Token);
   renderLog.Frame(0,stillTime,frame,RenderCompositionLog(evaluated),RenderFrameMeasurements(frame,evaluated,traced,weapon,FrameDepth.Display8));renderLog.Finish("complete",folder,new{result.CoveredPixels,result.SolidPixels,RenderSeconds=watch.Elapsed.TotalSeconds});
   LastRenderPath=folder;var shown=ThumbnailStill.Cutout(passes.Layers[RenderLayer.Everything].Beauty!,passes.Layers[RenderLayer.Players].Matte!);progressOverlay.Report(1,1,"Frame",watch.Elapsed,TimeSpan.Zero,shown,w,h);
   var note=result.CoveredPixels==0?" · no visible player is in this frame, so the cut-out is empty":subjectLabel is null?"":" · cut-out: "+TimelineInk.Agent(subjectLabel);
   EndRender($"Thumbnail saved in {Format(watch.Elapsed)}: {folder}{note}"+RenderLogWarning(renderLog),true,true);if(RenderSettings.OpenFolderWhenDone)OpenFolder(folder);return folder;
  }
  catch(OperationCanceledException){gpu.CancelTrace();gpu.CancelTracePasses();renderLog?.Finish("cancelled");EndRender("Thumbnail render cancelled."+RenderLogWarning(renderLog),false,false);return null;}
  catch(Exception error){renderLog?.Finish("failed",error:error);EndRender("Thumbnail render stopped: "+LowMemory.Plain(error)+RenderLogWarning(renderLog),false,false);return null;}
 }
}
