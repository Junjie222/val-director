using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
namespace ValorantMvm;
static class RenderProfiling
{
 static object Distribution(List<double> values)
 {var sorted=values.Order().ToArray();double P(double p)=>sorted[(int)Math.Clamp(Math.Ceiling(p*sorted.Length)-1,0,sorted.Length-1)];return new{Count=sorted.Length,MinimumMs=sorted[0],MedianMs=P(.5),P95Ms=P(.95),MaximumMs=sorted[^1],MeanMs=sorted.Average()};}
 public static async Task RunAsync(string scenePath,string reportPath)
 {
  if(File.Exists(reportPath)||Directory.Exists(reportPath))throw new IOException("Profile report must be new.");
  using var process=Process.GetCurrentProcess();process.PriorityClass=ProcessPriorityClass.BelowNormal;
  var loadTiming=new SceneLoadTiming();var clock=Stopwatch.StartNew();var scene=await Task.Run(()=>GltfScene.LoadProfiled(scenePath,100,loadTiming));var loadMs=clock.Elapsed.TotalMilliseconds;
  var demo=new DemoEntry{Id=new string('a',64),Metadata=new DemoMetadata{DurationMs=2000}};var shot=scene.FrameShot(demo);clock.Restart();var stage=new NativeStage(shot,scene);var stageMs=clock.Elapsed.TotalMilliseconds;
  var bitmap=new RenderTargetBitmap(1280,720,96,96,PixelFormats.Pbgra32);var pixels=new byte[1280*720*4];using var encoded=new MemoryStream();
  var stages=new Dictionary<string,List<double>>();void Measure(string name,double ms){if(!stages.TryGetValue(name,out var values))stages[name]=values=[];values.Add(ms);}
  var root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!,Path.GetFileNameWithoutExtension(reportPath)+"-frames");Directory.CreateDirectory(root);
  for(var i=0;i<5;i++){stage.SetTime(i*50);stage.RenderCleanFrame(bitmap);await Dispatcher.Yield(DispatcherPriority.Background);}
  var frames=new List<object>();var total=Stopwatch.StartNew();
  for(var i=0;i<49;i++)
  {
   var time=(long)Math.Round(i*1000d/24);clock.Restart();stage.SetTime(time);Measure("Camera",clock.Elapsed.TotalMilliseconds);
   stage.RenderCleanFrame(bitmap,Measure);
   // Explicit readback is an additional probe, not a claim that export calls CopyPixels.
   clock.Restart();bitmap.CopyPixels(pixels,1280*4,0);Measure("ExplicitReadbackProbe",clock.Elapsed.TotalMilliseconds);
   clock.Restart();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));Measure("BitmapFrame",clock.Elapsed.TotalMilliseconds);
   encoded.SetLength(0);clock.Restart();encoder.Save(encoded);Measure("PngEncodeToMemory",clock.Elapsed.TotalMilliseconds);
   var path=Path.Combine(root,$"frame-{i:0000}.png");encoded.Position=0;clock.Restart();NativeStage.WriteAtomicFile(path,output=>encoded.CopyTo(output));Measure("DiskWriteFlushMove",clock.Elapsed.TotalMilliseconds);
   clock.Restart();var hash=ProjectSession.Hash(path);Measure("Sha256",clock.Elapsed.TotalMilliseconds);frames.Add(new{Index=i,TimeMs=time,Sha256=hash,Pose=stage.CurrentPose});await Dispatcher.Yield(DispatcherPriority.Background);
  }
  total.Stop();process.Refresh();
  var meshes=scene.Model.Children.Cast<GeometryModel3D>().Select(m=>(MeshGeometry3D)m.Geometry).ToArray();
  var report=new{OriginalSyntheticFixture=true,SceneSha256=ProjectSession.Hash(scenePath),Triangles=scene.TriangleCount,NativeVertices=meshes.Sum(m=>m.Positions.Count),Materials=scene.Model.Children.Count,Width=1280,Height=720,Fps=24,Frames=49,LoadMilliseconds=loadMs,GeometryConstructionMilliseconds=loadTiming.GeometryMilliseconds,MaterialConstructionMilliseconds=loadTiming.MaterialMilliseconds,StageConstructionMilliseconds=stageMs,PerFrameMeshMaterialReconstruction=false,StageDistributions=stages.ToDictionary(pair=>pair.Key,pair=>Distribution(pair.Value)),RawStageMilliseconds=stages,TotalMilliseconds=total.Elapsed.TotalMilliseconds,PeakWorkingSetBytes=process.PeakWorkingSet64,ManagedBytesAfter=GC.GetTotalMemory(false),Directory=root,FrameProof=frames,Measurement="Offscreen WPF. Explicit CopyPixels and memory-encoding are diagnostic probes; production export streams PNG encoding directly to an atomic file. No display FPS measurement."};
  File.WriteAllText(reportPath,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
 }
}
