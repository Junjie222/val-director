using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using OpenTK.Wpf;

namespace ValorantMvm;

static class GpuReplayPrototype
{
 [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
 [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd,IntPtr hdc);
 [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr hdc,int x,int y);
 [StructLayout(LayoutKind.Sequential)] struct ScreenPoint {public int X,Y;public ScreenPoint(int x,int y){X=x;Y=y;}}
 [DllImport("user32.dll")] static extern nint WindowFromPoint(ScreenPoint point);
 [DllImport("user32.dll")] static extern nint GetAncestor(nint window,uint flags);
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window,out uint processId);
 [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
 [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint window,uint attribute,out int value,uint size);
 static double Median(IEnumerable<double> values){var sorted=values.Order().ToArray();return sorted.Length==0?0:sorted[sorted.Length/2];}
 static void Save(BitmapSource bitmap,string path){var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(path,png.Save);}
 static void SaveBgra(byte[] pixels,int width,int height,string path)=>Save(BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4),path);
 static (double MeanAbsoluteRgb,double ForegroundIntersectionOverUnion,long ForegroundUnion) Compare(string first,string second)
 {
  var a=new FormatConvertedBitmap(BitmapFrame.Create(new Uri(first)),PixelFormats.Bgra32,null,0);var b=new FormatConvertedBitmap(BitmapFrame.Create(new Uri(second)),PixelFormats.Bgra32,null,0);
  if(a.PixelWidth!=b.PixelWidth||a.PixelHeight!=b.PixelHeight)throw new InvalidDataException("Reference and GPU viewport sizes differ.");
  var aa=new byte[a.PixelWidth*a.PixelHeight*4];var bb=new byte[aa.Length];a.CopyPixels(aa,a.PixelWidth*4,0);b.CopyPixels(bb,b.PixelWidth*4,0);
  long error=0,intersection=0,union=0,count=0;
  for(var y=0;y<a.PixelHeight;y++)for(var x=0;x<a.PixelWidth;x++)
  {
   if(x<40&&y<40)continue;var i=(y*a.PixelWidth+x)*4;
   var worldA=Math.Abs(aa[i]-208)+Math.Abs(aa[i+1]-203)+Math.Abs(aa[i+2]-191)>12;
   var worldB=Math.Abs(bb[i]-208)+Math.Abs(bb[i+1]-203)+Math.Abs(bb[i+2]-191)>12;
   if(worldA||worldB)union++;if(worldA&&worldB)intersection++;
   for(var c=0;c<3;c++)error+=Math.Abs(aa[i+c]-bb[i+c]);count+=3;
  }
  return(error/(double)count,union==0?0:intersection/(double)union,union);
 }
 public static async Task RunAsync(string replay,string root)
 {
  var softwareWpf=Environment.GetEnvironmentVariable("MVM_GPU_HARDWARE_WPF")!="1";
  if(softwareWpf)RenderOptions.ProcessRenderMode=RenderMode.SoftwareOnly;
  if(Directory.Exists(root))throw new IOException("GPU replay output must be new.");Directory.CreateDirectory(root);
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)throw new InvalidOperationException("GPU prototype skipped while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("GPU prototype needs the secondary display.");
  var clip=await ReplayClip.OpenReplayAsync(replay);var scene=await ReplayViewerLauncher.LoadSceneAsync(clip);
  var gpu=new GpuWorldRenderer(scene);var control=new GLWpfControl();var layers=new Grid();layers.RowDefinitions.Add(new RowDefinition{Height=new GridLength(40)});layers.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});Grid.SetRow(control,1);layers.Children.Add(control);
  var vmCamera=new PerspectiveCamera{Position=new(0,0,0),LookDirection=new(1,0,0),UpDirection=new(0,0,1),NearPlaneDistance=.05,FarPlaneDistance=1000};
  var vm=new Viewport3D{Camera=vmCamera,IsHitTestVisible=false};var vmLight=new Model3DGroup();vmLight.Children.Add(new AmbientLight(Color.FromRgb(90,90,90)));vmLight.Children.Add(new DirectionalLight(Color.FromRgb(190,190,190),new(1,0,0)));vm.Children.Add(new ModelVisual3D{Content=vmLight});var vmVisual=new ModelVisual3D();vm.Children.Add(vmVisual);Grid.SetRow(vm,1);layers.Children.Add(vm);
  var markerBrush=new SolidColorBrush(Color.FromRgb(0,80,160));var marker=new Border{Width=32,Height=32,Background=markerBrush,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Margin=new(4),IsHitTestVisible=false};Grid.SetRow(marker,0);layers.Children.Add(marker);
  var window=new Window{Title="Valorant Director isolated GPU replay prototype - closes automatically",Content=layers,Width=1280,Height=760,WindowStyle=WindowStyle.SingleBorderWindow,ResizeMode=ResizeMode.NoResize,ShowActivated=false,ShowInTaskbar=false,Topmost=true,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top};
  var loaded=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);TaskCompletionSource<byte[]>? readback=null;Exception? renderError=null;var current=clip.Seek(clip.StartMs);var drawMs=new List<double>();var renderCallbacks=0;var palette=new HashSet<uint>();var samples=new ConcurrentQueue<uint>();var worldSamples=new ConcurrentQueue<uint>();var states=new List<object>();var markerId=0;
  void State(long time)
  {
   current=clip.Seek(time);vmCamera.FieldOfView=current.Camera.Fov;
   var firing=scene.ReplayAnimation!.IsFiring(time);vmVisual.Content=firing?scene.ReplayAnimation.Sample(time):scene.ReplayAdditive!.Sample(time);
   var sequence=firing?scene.ReplayAnimation.SequenceName(time):scene.ReplayAdditive!.SequenceName(time);var frame=firing?scene.ReplayAnimation.FrameIndex(time):scene.ReplayAdditive!.FrameIndex(time);
   markerId++;var color=Color.FromRgb((byte)(markerId%250+1),80,160);markerBrush.Color=color;palette.Add((uint)(color.R|(color.G<<8)|(color.B<<16)));
   states.Add(new{TimeMs=time,Sequence=sequence,AssetFrame=frame,Camera=current.Camera});
  }
  control.Render+=delta=>
  {
   if(renderError is not null)return;
   try
   {
    if(gpu.WorldModels==0){gpu.Initialize();loaded.TrySetResult(true);}
    var clock=Stopwatch.StartNew();var width=Math.Max(1,(int)control.ActualWidth);var height=Math.Max(1,(int)control.ActualHeight);gpu.Draw(current,width,height);if(readback is { } requested){readback=null;requested.SetResult(gpu.ReadbackBgra(width,height));}clock.Stop();drawMs.Add(clock.Elapsed.TotalMilliseconds);renderCallbacks++;
   }
   catch(Exception error){renderError=error;loaded.TrySetException(error);}
  };
  using var canceled=new CancellationTokenSource();Task? sampler=null;
  try
  {
   State(clip.StartMs);control.Start(new GLWpfControlSettings{MajorVersion=4,MinorVersion=1,RenderContinuously=false});window.Show();control.InvalidateVisual();await loaded.Task.WaitAsync(TimeSpan.FromSeconds(90));window.UpdateLayout();await Task.Delay(250);
   if(renderError is not null)throw renderError;
   var screen=marker.PointToScreen(new Point(16,16));var px=(int)Math.Round(screen.X);var py=(int)Math.Round(screen.Y);var worldPoint=control.PointToScreen(new Point(control.ActualWidth*.25,control.ActualHeight*.20));var wx=(int)Math.Round(worldPoint.X);var wy=(int)Math.Round(worldPoint.Y);
   sampler=Task.Run(()=>{var hdc=GetDC(IntPtr.Zero);if(hdc==IntPtr.Zero)return;try{while(!canceled.IsCancellationRequested){samples.Enqueue(GetPixel(hdc,px,py));worldSamples.Enqueue(GetPixel(hdc,wx,wy));Thread.Sleep(7);}}finally{ReleaseDC(IntPtr.Zero,hdc);}});
   var clock=Stopwatch.StartNew();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(1000d/30)};timer.Tick+=(sender,args)=>{State(Math.Min(clip.EndMs,clip.StartMs+clock.ElapsedMilliseconds));control.InvalidateVisual();};timer.Start();await Task.Delay(6250);timer.Stop();canceled.Cancel();await sampler;
   var colors=samples.ToArray();var recognized=colors.Where(palette.Contains).ToArray();var presented=recognized.Distinct().Count();var shownWorld=worldSamples.ToArray();var worldDistinct=shownWorld.Distinct().Count();var worldTransitions=0;uint previousWorld=uint.MaxValue;foreach(var color in shownWorld)if(color!=previousWorld){worldTransitions++;previousWorld=color;}var liveMs=clock.Elapsed.TotalMilliseconds;
   var ownHwnd=new WindowInteropHelper(window).Handle;var hitHwnd=WindowFromPoint(new(px,py));var hitRoot=GetAncestor(hitHwnd,2);GetWindowThreadProcessId(hitRoot,out var hitProcessId);DwmGetWindowAttribute(ownHwnd,14,out var cloak,4);var expected=markerBrush.Color;
   var gridColors=new List<uint>();var screenDc=GetDC(IntPtr.Zero);try{for(var yy=py-32;yy<=py+32;yy+=4)for(var xx=px-32;xx<=px+32;xx+=4)gridColors.Add(GetPixel(screenDc,xx,yy));}finally{ReleaseDC(IntPtr.Zero,screenDc);}var expectedPixel=(uint)(expected.R|(expected.G<<8)|(expected.B<<16));
   var visual=new RenderTargetBitmap((int)layers.ActualWidth,(int)layers.ActualHeight,96,96,PixelFormats.Pbgra32);visual.Render(layers);Save(visual,Path.Combine(root,"wpf-window-offscreen.png"));
   File.WriteAllText(Path.Combine(root,"gpu-live-preflight.json"),JsonSerializer.Serialize(new{SceneSha256=scene.SourceSha256,SoftwareWpfComposition=softwareWpf,GpuVendor=gpu.Vendor,GpuRenderer=gpu.Renderer,WorldModelsUploaded=gpu.WorldModels,WorldTrianglesUploaded=gpu.WorldTriangles,TexturedMaterialsUploaded=gpu.TexturedMaterials,MaximumFloatPositionErrorCm=gpu.MaximumFloatPositionErrorCm,ElapsedMs=liveMs,ReplayStateUpdates=states.Count,RenderCallbacks=renderCallbacks,MedianCpuDrawSubmissionMs=Median(drawMs),ScreenSamples=colors.Length,WorldPixelX=wx,WorldPixelY=wy,DistinctWorldPixelColors=worldDistinct,WorldPixelTransitions=worldTransitions,RecognizedMarkerSamples=recognized.Length,DistinctPresentedMarkerValues=presented,WindowVisible=window.IsVisible,Win32Visible=IsWindowVisible(ownHwnd),DwmCloaked=cloak!=0,OwnWindowHandle=ownHwnd.ToInt64(),HitWindowHandle=hitRoot.ToInt64(),HitProcessId=hitProcessId,OwnProcessId=Environment.ProcessId,ExpectedMarkerColor=expected.ToString(),MarkerActualWidth=marker.ActualWidth,MarkerActualHeight=marker.ActualHeight,MarkerIsVisible=marker.IsVisible,MarkerArrangeValid=marker.IsArrangeValid,NearbyScreenSamples=gridColors.Count,NearbyExactMarkerColorPixels=gridColors.Count(c=>c==expectedPixel),NearbyColors=gridColors.GroupBy(c=>c).OrderByDescending(g=>g.Count()).Take(8).Select(g=>new{Color=g.Key,Count=g.Count()}),WindowLeft=window.Left,WindowTop=window.Top,MarkerX=px,MarkerY=py,SampleColorCounts=colors.GroupBy(c=>c).OrderByDescending(g=>g.Count()).Take(8).Select(g=>new{Color=g.Key,Count=g.Count()}),ViewportWidth=control.ActualWidth,ViewportHeight=control.ActualHeight},new JsonSerializerOptions{WriteIndented=true}));
   var captures=new List<object>();var screenCaptures=new List<object>();var paths=new Dictionary<long,string>();var captureWidth=(int)control.ActualWidth;var captureHeight=(int)control.ActualHeight;
   foreach(var time in new long[]{50840,53881,50840})
   {
    State(time);readback=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);control.InvalidateVisual();var pixels=await readback.Task.WaitAsync(TimeSpan.FromSeconds(10));var suffix=paths.ContainsKey(time)?"-repeat":"";var path=Path.Combine(root,$"gpu-{time}{suffix}.png");SaveBgra(pixels,captureWidth,captureHeight,path);paths[time]=path;
    captures.Add(new{TimeMs=time,Sequence=states[^1].GetType().GetProperty("Sequence")?.GetValue(states[^1]),GpuPngSha256=ProjectSession.Hash(path)});
    if(softwareWpf&&suffix.Length==0)
    {
     if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)throw new InvalidOperationException("Own-window presentation capture skipped while VALORANT is running.");
     await Task.Delay(180);var probes=new List<object>();var dc=GetDC(IntPtr.Zero);
     try
     {
      foreach(var (fx,fy) in new[]{(.25,.20),(.50,.20),(.75,.20),(.50,.45)})
      {
       var x=(int)(fx*captureWidth);var y=(int)(fy*captureHeight);var spot=control.PointToScreen(new Point(x,y));var sx=(int)Math.Round(spot.X);var sy=(int)Math.Round(spot.Y);var offset=(y*captureWidth+x)*4;
       var expectedColor=(uint)(pixels[offset+2]|(pixels[offset+1]<<8)|(pixels[offset]<<16));var actualColor=GetPixel(dc,sx,sy);var owner=GetAncestor(WindowFromPoint(new(sx,sy)),2);var difference=Math.Abs((int)(actualColor&255)-(int)(expectedColor&255))+Math.Abs((int)((actualColor>>8)&255)-(int)((expectedColor>>8)&255))+Math.Abs((int)((actualColor>>16)&255)-(int)((expectedColor>>16)&255));
       probes.Add(new{ViewportX=x,ViewportY=y,ScreenX=sx,ScreenY=sy,ExpectedGpuColor=expectedColor,ActualScreenColor=actualColor,RgbDifference=difference,OwnWindowAtPixel=owner==ownHwnd});
      }
     }
     finally{ReleaseDC(IntPtr.Zero,dc);}
     string? screenshot=null;string? captureError=null;try{screenshot=NativeWindowCapture.Save(window,Path.Combine(root,$"screen-{time}.png"));}catch(IOException error){captureError=error.Message;}
     screenCaptures.Add(new{TimeMs=time,Probes=probes,Screenshot=screenshot,CaptureError=captureError});
    }
   }
   window.Hide();var reference=new NativeStage(clip.CameraEnvelope(),scene,true,true);var comparisons=new List<object>();
   foreach(var time in new long[]{50840,53881})
   {reference.SetReplayFrame(clip.Seek(time));var path=Path.Combine(root,$"wpf-{time}.png");Save(reference.RenderCleanFrame(captureWidth,captureHeight),path);var gpuPath=Path.Combine(root,$"gpu-{time}.png");var metrics=Compare(path,gpuPath);comparisons.Add(new{TimeMs=time,metrics.MeanAbsoluteRgb,metrics.ForegroundIntersectionOverUnion,metrics.ForegroundUnion,ReferencePngSha256=ProjectSession.Hash(path),GpuPngSha256=ProjectSession.Hash(gpuPath)});}
   var repeatSame=ProjectSession.Hash(Path.Combine(root,"gpu-50840.png"))==ProjectSession.Hash(Path.Combine(root,"gpu-50840-repeat.png"));
   var report=new{Completed=true,SceneSha256=scene.SourceSha256,SoftwareWpfComposition=softwareWpf,GpuVendor=gpu.Vendor,GpuRenderer=gpu.Renderer,WorldModelsUploaded=gpu.WorldModels,WorldTrianglesUploaded=gpu.WorldTriangles,TexturedMaterialsUploaded=gpu.TexturedMaterials,MaximumFloatPositionErrorCm=gpu.MaximumFloatPositionErrorCm,Live=new{ElapsedMs=liveMs,RequestedPlaybackHz=30,ReplayStateUpdates=states.Count,RenderCallbacks=renderCallbacks,MedianCpuDrawSubmissionMs=Median(drawMs),ScreenSamples=colors.Length,WorldPixelX=wx,WorldPixelY=wy,DistinctWorldPixelColors=worldDistinct,WorldPixelTransitions=worldTransitions,RecognizedMarkerSamples=recognized.Length,DistinctPresentedMarkerValues=presented,ViewportWidth=control.ActualWidth,ViewportHeight=control.ActualHeight},Captures=captures,ScreenCaptures=screenCaptures,Comparisons=comparisons,RepeatSeekPngByteIdentical=repeatSame,SourceBoundAnimation=true,Limits="Experimental OpenGL world shader approximates WPF lighting and brush mapping. GPU PNGs use framebuffer readback; screen pixel probes and PrintWindow captures are reported separately. WPF reference also includes the viewmodel overlay. Not a production replacement or exact parity claim."};
   File.WriteAllText(Path.Combine(root,"gpu-replay-prototype.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{canceled.Cancel();if(sampler is not null)await sampler;window.Close();}
 }
}
