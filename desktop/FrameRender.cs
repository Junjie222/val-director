using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// --render-frame <new.png> <replay-ms> [width height]: the bundled replay's recorded POV at one time, rendered through the
// export path (no UI, viewmodel included, export supersampling). The viewer is seeked first so the viewmodel pose matches.
static class FrameRender
{
 // --render-pathtraced <new.png> <replay-ms> <width> <height> <samples>: offline path-traced world frame plus a stats JSON.
 public static async Task RunTracedAsync(string output,long timeMs,int width,int height,int samples)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Frame render output must be new.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1 or attach a secondary display.");
  Environment.SetEnvironmentVariable("MVM_GL_46","1");// compute + bindless need a 4.3+ context
  var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);
  var viewer=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
  try
  {
   viewer.ShowActivated=false;viewer.ShowInTaskbar=false;viewer.WindowStartupLocation=System.Windows.WindowStartupLocation.Manual;
   viewer.Left=NativePlacement.Left;viewer.Top=NativePlacement.Top;viewer.Width=1280;viewer.Height=840;viewer.Show();
   var gpu=viewer.GpuViewport??throw new InvalidOperationException("GPU replay preview missing.");
   for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
   var clock=System.Diagnostics.Stopwatch.StartNew();var progress=Path.ChangeExtension(output,".progress.txt");
   var frame=clip.Seek(timeMs);
   // MVM_TRACE_CAMERA="x,y,z,yaw,pitch,fov" or MVM_TRACE_CAMERA_ANGLES="yaw,pitch,fov" (keeps the recorded position): look-development shots only
   double[]? V(string n)=>Environment.GetEnvironmentVariable(n)?.Split(',').Select(x=>double.Parse(x,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
   if(V("MVM_TRACE_CAMERA") is {Length:6} c)frame=frame with{Camera=new CameraPose(c[0],c[1],c[2],c[3],c[4],0,c[5])};else if(V("MVM_TRACE_CAMERA_ANGLES") is {Length:3} g)frame=frame with{Camera=frame.Camera with{Yaw=g[0],Pitch=g[1],Fov=g[2]}};
   var pixels=await gpu.CapturePathTracedFrameAsync(frame,width,height,samples,n=>{try{File.WriteAllText(progress,$"{n}/{samples} {clock.Elapsed.TotalSeconds:F0}s");}catch(IOException){}}).WaitAsync(TimeSpan.FromHours(4));
   var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(output,encoder.Save);
   File.WriteAllText(Path.ChangeExtension(output,".json"),System.Text.Json.JsonSerializer.Serialize(new{TimeMs=timeMs,frame.Camera,Width=width,Height=height,Samples=samples,Seconds=clock.Elapsed.TotalSeconds,gpu.TraceTriangles,gpu.TraceBvhNodes,gpu.TraceBuildMs,gpu.TraceMetrics,Gpu=gpu.GpuName,BuildSha256=ProjectSession.Hash(typeof(FrameRender).Assembly.Location),SourceReplaySha256=ReplayClip.ExpectedReplaySha256,SceneSha256=gpu.SourceScene.SourceSha256,Flags=new[]{"MVM_RENDER_NO_VIEWMODEL","MVM_SOURCE_SURFACE_ALPHA_OFF","MVM_TRACE_ADAPTIVE_OFF","MVM_TRACE_FAST_BVH","MVM_TRACE_PACKED_TRIANGLES"}.ToDictionary(n=>n,Environment.GetEnvironmentVariable)},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
  }
  finally{viewer.Close();}
 }
 public static async Task RunAsync(string output,long timeMs,int width,int height)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Frame render output must be new.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1 or attach a secondary display.");
  if(width is <16 or >3840||height is <16 or >2160)throw new ArgumentOutOfRangeException(nameof(width),"Frame size must be within 3840x2160.");
  var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);
  var viewer=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
  try
  {
   viewer.ShowActivated=false;viewer.ShowInTaskbar=false;viewer.WindowStartupLocation=System.Windows.WindowStartupLocation.Manual;
   viewer.Left=NativePlacement.Left;viewer.Top=NativePlacement.Top;viewer.Width=1280;viewer.Height=840;viewer.Show();
   var gpu=viewer.GpuViewport??throw new InvalidOperationException("GPU replay preview missing.");
   for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
   ((Slider)viewer.FindName("SceneTimeline")).Value=timeMs;
   var start=gpu.RenderCallbacks;for(var tries=0;tries<100&&gpu.RenderCallbacks<start+5;tries++)await Task.Delay(50);
   var pixels=await gpu.CaptureExportFrameAsync(clip.Seek(timeMs),width,height,CancellationToken.None,includeFirstPersonOverlay:Environment.GetEnvironmentVariable("MVM_RENDER_NO_VIEWMODEL")!="1").WaitAsync(TimeSpan.FromSeconds(60));
   var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(output,encoder.Save);
  }
  finally{viewer.Close();}
 }
}
