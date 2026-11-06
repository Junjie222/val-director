using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// --capture-ui <new.png> [replay-ms] [camera-tools]: opens the real bundled replay viewer with
// NativePlacement (off-screen under MVM_OFFSCREEN=1), seeks, and saves a headless composite
// capture. With "camera-tools" it opens Camera tools from that time and captures that window too
// (as <name>-camera-tools.png). Nothing is activated, nothing is captured from other windows.
// Headless composite: WPF renders the window's real content tree to a bitmap, with the GPU
// viewport's own read-back frame inserted as an Image directly above the GL surface (overlays
// stay on top). No screen pixels are read, so it works off-screen. The OS title bar is absent.
static class UiCapture
{
 static void Place(Window window)
 {
  window.ShowActivated=false;window.ShowInTaskbar=false;window.WindowStartupLocation=WindowStartupLocation.Manual;
  window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Width=1600;window.Height=930;window.Show();
 }
 static async Task Ready(NativeStageWindow window)
 {
  for(var tries=0;tries<200&&window.GpuViewport?.RenderCallbacks<2;tries++)await Task.Delay(50);
  if(window.GpuViewport is not {RenderCallbacks:>=2})throw new InvalidOperationException("GPU viewer did not present: "+window.StatusText+" "+window.GpuFailureDetail);
 }
 static async Task Settle(NativeStageWindow window)
 {
  var start=window.GpuViewport!.RenderCallbacks;
  for(var tries=0;tries<100&&window.GpuViewport.RenderCallbacks<start+3;tries++)await Task.Delay(50);
  await window.GpuViewport.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(15));await Task.Delay(150);
 }
 internal static async Task CompositeAsync(NativeStageWindow window,string path)
 {
  var gpu=window.ActiveTake?.GpuViewport??window.GpuViewport!;var frame=await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(15));
  var gpuImage=BitmapSource.Create(frame.Width,frame.Height,96,96,PixelFormats.Bgra32,null,frame.Pixels,frame.Width*4);gpuImage.Freeze();
  static UIElement? Find(Panel panel){foreach(UIElement child in panel.Children){if(child.GetType().Name=="GLWpfControl")return child;if(child is Panel inner&&Find(inner) is { } found)return found;}return null;}
  var surface=Find(gpu)??throw new InvalidOperationException("GL surface not found.");var host=(Panel)VisualTreeHelper.GetParent(surface);
  var image=new Image{Source=gpuImage,Stretch=Stretch.Fill,IsHitTestVisible=false};
  Grid.SetRow(image,Grid.GetRow(surface));Grid.SetColumn(image,Grid.GetColumn(surface));Grid.SetRowSpan(image,Grid.GetRowSpan(surface));Grid.SetColumnSpan(image,Grid.GetColumnSpan(surface));
  host.Children.Insert(host.Children.IndexOf(surface)+1,image);
  try
  {
   var root=(FrameworkElement)window.Content;root.UpdateLayout();
   var bitmap=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),(int)Math.Ceiling(root.ActualHeight),96,96,PixelFormats.Pbgra32);
   var visual=new DrawingVisual();using(var dc=visual.RenderOpen()){dc.DrawRectangle(window.Background??Brushes.Black,null,new Rect(0,0,root.ActualWidth,root.ActualHeight));dc.DrawRectangle(new VisualBrush(root),null,new Rect(0,0,root.ActualWidth,root.ActualHeight));}
   bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
   using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);encoder.Save(file);
  }
  finally{host.Children.Remove(image);}
 }
 public static async Task RunAsync(string output,long? timeMs,bool cameraTools)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("UI capture output must be new.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1 or attach a secondary display for UI capture.");
  var viewer=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
  try
  {
   Place(viewer);await Ready(viewer);
   if(timeMs is { } time){((Slider)viewer.FindName("SceneTimeline")).Value=time;}
   if(Environment.GetEnvironmentVariable("MVM_UI_CAPTURE_INFO")=="1"){viewer.ToggleInfo();viewer.UpdateLayout();}
   await Settle(viewer);await CompositeAsync(viewer,output);
   if(!cameraTools)return;
   var button=(System.Windows.Controls.Primitives.ButtonBase)viewer.FindName("CameraTools");
   button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   var tools=viewer.ActiveTake??throw new InvalidOperationException("Camera tools did not open in the viewer window.");
   try{await Ready(tools);if(Environment.GetEnvironmentVariable("MVM_UI_CAPTURE_INFO")=="1"){tools.ToggleInfo();tools.UpdateLayout();}await Settle(tools);
    await CompositeAsync(viewer,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,Path.GetFileNameWithoutExtension(output)+"-camera-tools.png"));}
   finally{viewer.ExitTake();}
  }
  finally{viewer.Close();}
 }
}
