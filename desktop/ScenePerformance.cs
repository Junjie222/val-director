using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace ValorantMvm;
static class ScenePerformance
{
 static object Distribution(List<double> values){var sorted=values.Order().ToArray();double P(double p)=>sorted[(int)Math.Clamp(Math.Ceiling(p*sorted.Length)-1,0,sorted.Length-1)];return new{Count=sorted.Length,MinimumMs=sorted[0],MedianMs=P(.5),P90Ms=P(.9),P95Ms=P(.95),P99Ms=P(.99),MaximumMs=sorted[^1],MeanMs=sorted.Average()};}
 public static async Task RunAsync(string scenePath,string reportPath,int width,int height,int fps)
 {
  if(File.Exists(reportPath)||Directory.Exists(reportPath)||width is not (1280 or 1920)||height!=(width==1280?720:1080)||fps is not (24 or 30))throw new InvalidDataException("Benchmark requires a new report, 720p/1080p and 24/30 FPS.");
  using var process=Process.GetCurrentProcess();try{process.PriorityClass=ProcessPriorityClass.BelowNormal;}catch(InvalidOperationException){}process.Refresh();var baseline=process.WorkingSet64;var load=Stopwatch.StartNew();var scene=await Task.Run(()=>GltfScene.Load(scenePath,100));load.Stop();
  var demo=new DemoEntry{Id=new string('a',64),Metadata=new DemoMetadata{DurationMs=2000}};var shot=scene.FrameShot(demo);var stage=new NativeStage(shot,scene);var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);var preview=new List<double>();var times=new List<double>();var root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!,Path.GetFileNameWithoutExtension(reportPath)+"-frames");Directory.CreateDirectory(root);
  for(var i=0;i<5;i++){stage.SetTime(i*50);stage.RenderCleanFrame(bitmap);await Dispatcher.Yield(DispatcherPriority.Background);}
  var previewClock=Stopwatch.StartNew();for(var i=0;i<60;i++){stage.SetTime((i*31)%2001);var watch=Stopwatch.StartNew();stage.RenderCleanFrame(bitmap);watch.Stop();preview.Add(watch.Elapsed.TotalMilliseconds);await Dispatcher.Yield(DispatcherPriority.Background);}previewClock.Stop();
  var export=Stopwatch.StartNew();var count=2*fps+1;for(var i=0;i<count;i++){var time=(long)Math.Round(i*1000d/fps);var watch=Stopwatch.StartNew();stage.SetTime(Math.Min(2000,time));stage.RenderCleanFrame(bitmap);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(root,$"frame-{i:0000}.png"),encoder.Save);watch.Stop();times.Add(watch.Elapsed.TotalMilliseconds);await Dispatcher.Yield(DispatcherPriority.Background);}export.Stop();process.Refresh();
  object? actualSequence=null;
  if(width==1280)
  {
   var entry=ActorFixtureCatalog.Load().First(e=>e.Name=="harbor");var metadata=new DemoMetadata{FileName="harbor.vrf",Sha256=entry.SourceSha256,SizeBytes=589007,DurationMs=entry.DurationMs,Branch=entry.Build,ReplayVersion="5.3.2",MetadataStatus="readable",ParserKnown=true};var knownDemo=new DemoEntry{Id=entry.SourceSha256,RelativePath=Path.Combine("media",entry.SourceSha256+".vrf"),Metadata=metadata};
   var project=ProjectSession.Create(Path.Combine(Path.GetDirectoryName(root)!,Path.GetFileName(root)+"-actual-sequence","Benchmark.mvmproject"));project.Document.Demos.Add(knownDemo);project.Document.SelectedDemoId=knownDemo.Id;project.Save();await project.ImportSceneAsync(scenePath,100);var path=scene.FrameShot(knownDemo);path.Keys[^1].TimeMs=2000;project.EditCamera(state=>{state.Shots.Add(path);state.SelectedShotId=path.Id;});project.Save();var actualTimes=new List<double>();var watch=Stopwatch.StartNew();var previous=0d;var first=0d;var folder=Path.Combine(project.Root,"actual-export");
   await NativeStage.ExportSequenceAsync(project.ManifestPath,folder,24,path.Id,(done,total)=>{var now=watch.Elapsed.TotalMilliseconds;if(done==1)first=now;else actualTimes.Add(now-previous);previous=now;});watch.Stop();actualSequence=new{Api="NativeStage.ExportSequenceAsync",Width=1280,Height=720,Fps=24,SourceDurationMs=2000,Frames=49,TotalMilliseconds=watch.Elapsed.TotalMilliseconds,PrepareAndFirstFrameMilliseconds=first,FollowingFrameIntervals=Distribution(actualTimes),FrameIntervalsMs=actualTimes,RetainedPreviewModel=true,Directory=folder};GC.KeepAlive(stage);
  }
  process.Refresh();
  var evidence=new{OriginalSyntheticScene=false,SourceBoundBsiteArtScene=true,SceneSha256=ProjectSession.Hash(scenePath),Triangles=scene.TriangleCount,Materials=scene.Model.Children.Count,Textures=scene.TexturedMaterials,Width=width,Height=height,OutputFps=fps,SourcePathDurationMs=2000,LoadMilliseconds=load.Elapsed.TotalMilliseconds,PreviewRender=Distribution(preview),PreviewFrameMilliseconds=preview,PreviewTotalMilliseconds=previewClock.Elapsed.TotalMilliseconds,ExportRenderEncodeFlush=Distribution(times),ExportFrameMilliseconds=times,ActualSequence720=actualSequence,ExportFrames=count,ExportTotalMilliseconds=export.Elapsed.TotalMilliseconds,WallSecondsPerSourceSecond=export.Elapsed.TotalSeconds/2,BaselineWorkingSetBytes=baseline,PeakWorkingSetBytes=process.PeakWorkingSet64,WorkingSetAfterBytes=process.WorkingSet64,PrivateBytesAfter=process.PrivateMemorySize64,ManagedBytesAfter=GC.GetTotalMemory(false),ProcessorCount=Environment.ProcessorCount,Is64BitProcess=Environment.Is64BitProcess,OperatingSystem=Environment.OSVersion.ToString(),PreviewMeasurement="Actual native RenderTargetBitmap frame generation offscreen; excludes display refresh/hardware input and does not establish interactive frame rate",ExportMeasurement="Source-backed B Site art static scene, same native renderer, PNG encoder and atomic flush as export; scene-framing camera path, not recorded replay motion",PeakMemory="Process.PeakWorkingSet64 in a fresh benchmark process; includes runtime/import/render/encode",Directory=root,ForegroundWindowShown=false};File.WriteAllText(reportPath,JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));
 }
}


