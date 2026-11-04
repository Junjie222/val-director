using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// --verify-studio <new-dir>: the studio editor's own controls on the bundled replay, off-screen. Gap scrubbing, the
// window-fitted timeline, right-click-to-fly into a shot camera that reuses the live renderer, K / Delete keys, Esc back,
// panel hiding, still renders (draft and path traced) into the chosen folder, and a capture of the Render window.
static class StudioVerification
{
 static void Place(Window window)
 {
  window.ShowActivated=false;window.ShowInTaskbar=false;window.WindowStartupLocation=WindowStartupLocation.Manual;
  window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Width=1600;window.Height=930;window.Show();
 }
 static async Task Ready(NativeStageWindow window)
 {
  for(var tries=0;tries<200&&window.GpuViewport?.RenderCallbacks<2;tries++)await Task.Delay(50);
  if(window.GpuViewport is not {RenderCallbacks:>=2,ProfileGpuViewmodel:true})throw new InvalidOperationException("GPU viewer did not present: "+window.StatusText+" "+window.GpuFailureDetail);
 }
 static void Key(Window window,Key key)
 {
  var source=PresentationSource.FromVisual(window)??throw new InvalidOperationException("No presentation source.");
  window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});
  window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyUpEvent});
 }
 static (int Width,int Height,byte[] Pixels) Png(string path)
 {
  using var stream=File.OpenRead(path);var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
  var bgra=new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);var pixels=new byte[bgra.PixelWidth*bgra.PixelHeight*4];bgra.CopyPixels(pixels,bgra.PixelWidth*4,0);return(bgra.PixelWidth,bgra.PixelHeight,pixels);
 }
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])n++;return n;}
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Studio verification output must be new.");
  if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();void Require(bool okay,string label){if(!okay)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var renders=Path.Combine(root,"renders");RenderSettings.OutputFolder=renders;RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;
  var viewer=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);
  var stats=new Dictionary<string,object>();
  try
  {
   Place(viewer);await Ready(viewer);var timeline=(Slider)viewer.FindName("SceneTimeline");var seq=viewer.SequencerForChecks;
   var w4=clip.SupportedSegments[3];var w5=clip.SupportedSegments[4];
   timeline.Value=200000;Require(viewer.CurrentReplayFrame?.TimeMs==w4.EndMs,"Scrubbing into a gap lands on the nearest recorded window edge instead of jumping elsewhere");
   seq.ScrubForChecks(462000);Require(viewer.CurrentReplayFrame?.TimeMs==462000&&seq.Playhead==462000,"Sequencer drag scrubs the replay to the exact time");
   Require(seq.ViewStart>=w5.StartMs-1000&&seq.ViewEnd<=w5.EndMs+1000,FormattableString.Invariant($"Timeline zooms to the current replay window ({seq.ViewStart/1000:0.0}-{seq.ViewEnd/1000:0.0} s) for fine scrubbing"));
   var frame=viewer.CurrentReplayFrame!;
   // Draft still from the player view: same renderer and weapon layer as a POV export.
   RenderSettings.Quality=0;await viewer.RenderStillAsync();var draftPath=viewer.LastStillPath;
   Require(draftPath is not null&&File.Exists(draftPath)&&Path.GetDirectoryName(draftPath)==renders,"Draft still render writes one PNG into the chosen output folder");
   var draft=Png(draftPath!);var expected=await viewer.GpuViewport!.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None,includeFirstPersonOverlay:true).WaitAsync(TimeSpan.FromSeconds(20));
   Require(draft.Width==1280&&draft.Height==720&&draft.Pixels.SequenceEqual(expected),"Draft still is exactly the export renderer's frame for the current playhead (with weapon)");
   // Path-traced still (Preview quality) of the current frame.
   RenderSettings.Quality=1;var traceWatch=System.Diagnostics.Stopwatch.StartNew();await viewer.RenderStillAsync();traceWatch.Stop();var tracedPath=viewer.LastStillPath;
   Require(tracedPath is not null&&tracedPath!=draftPath&&File.Exists(tracedPath),FormattableString.Invariant($"Path-traced still render (Preview, 64 samples) saves the current frame ({traceWatch.Elapsed.TotalSeconds:0.0} s)"));
   var traced=Png(tracedPath!);Require(traced.Width==1280&&traced.Height==720&&Changed(traced.Pixels,draft.Pixels)>10000,"Path-traced still differs from the draft (different renderer)");stats["TracedStillSeconds"]=traceWatch.Elapsed.TotalSeconds;
   RenderSettings.Quality=0;
   Require(RenderSettings.Qualities.Select(q=>q.Samples).SequenceEqual(RenderSettings.Qualities.Select(q=>q.Samples).Order())&&RenderSettings.Qualities[^1].Detail.Contains("Best",StringComparison.Ordinal),"Render qualities are ranked lowest to highest, with the best one labelled");
   // Right mouse in the player view: opens a shot camera at this exact view, in this window, on the same renderer.
   var surface=viewer.GpuViewport.RenderSurface;var down=new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Right){RoutedEvent=UIElement.MouseRightButtonDownEvent};surface.RaiseEvent(down);
   var take=viewer.ActiveTake;
   Require(take is not null&&ReferenceEquals(take.GpuViewport,viewer.GpuViewport)&&take.CurrentReplayFrame?.TimeMs==462000&&take.CurrentReplayFrame.Camera==frame.Camera,FormattableString.Invariant($"Right-click in the player view opens a shot camera at the same time and view, reusing the renderer ({viewer.LastShotOpenMs:0} ms)"));
   stats["ShotCameraOpenMs"]=viewer.LastShotOpenMs;
   var takeTimeline=(Slider)take!.FindName("SceneTimeline");await Ready(take);
   Require(take.SequencerForChecks.Min<=take.CurrentReplayFrame!.TimeMs&&take.SequencerForChecks.Max>=take.CurrentReplayFrame.TimeMs+2000,"Shot camera timeline covers its editable range");
   takeTimeline.Value=463000;take.LookCamera(90,-20);Require(take.HasUncapturedView,"Mouse look moves the shot camera (not keyed yet)");
   var before=take.CurrentReplayFrame!.Camera;Key(viewer,System.Windows.Input.Key.K);
   Require(!take.HasUncapturedView&&take.CurrentReplayFrame!.TimeMs==463000&&take.CurrentReplayFrame.Camera==before,"K adds a key at the playhead with the current view");
   await UiCapture.CompositeAsync(viewer,Path.Combine(root,"studio-shot-camera.png"));
   Key(viewer,System.Windows.Input.Key.Delete);Require(take.CurrentReplayFrame!.Camera!=before,"Delete removes the key at the playhead (camera returns to the path)");
   Key(viewer,System.Windows.Input.Key.Tab);Require(take.PanelsHidden,"Tab hides the panels for a clean viewport");Key(viewer,System.Windows.Input.Key.Tab);Require(!take.PanelsHidden,"Tab brings the panels back");
   RenderSettings.Quality=0;await take.RenderStillAsync();var takeStill=take.LastStillPath;
   Require(takeStill is not null&&File.Exists(takeStill),"Still render works from the shot camera");
   var takeExpected=await take.GpuViewport!.CaptureExportFrameAsync(take.CurrentReplayFrame!,1280,720,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
   Require(Png(takeStill!).Pixels.SequenceEqual(takeExpected)&&Changed(takeExpected,expected)>1000,"Shot camera still is the clean camera frame (no player weapon layer)");
   Key(viewer,System.Windows.Input.Key.Escape);Require(viewer.ActiveTake is null&&viewer.GpuViewport.FirstPersonOverlayEnabled,"Esc returns to the player view and restores its weapon layer");
   var back=await viewer.GpuViewport.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None,includeFirstPersonOverlay:true).WaitAsync(TimeSpan.FromSeconds(20));Require(back.SequenceEqual(expected),"Player view frame after leaving the shot camera is pixel-identical to before");
   // Render window capture.
   var dialog=new RenderDialog(viewer,"462.000–464.000 s",2000,FormattableString.Invariant($"window 5 ({w5.StartMs/1000d:0.0}–{w5.EndMs/1000d:0.0} s)"),w5.EndMs-w5.StartMs);
   dialog.ShowActivated=false;dialog.WindowStartupLocation=WindowStartupLocation.Manual;dialog.Left=NativePlacement.Left;dialog.Top=NativePlacement.Top;dialog.Show();
   try
   {
    var content=(FrameworkElement)dialog.Content;content.UpdateLayout();await Task.Delay(100);
    var bitmap=new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),(int)Math.Ceiling(content.ActualHeight),96,96,PixelFormats.Pbgra32);var visual=new DrawingVisual();
    using(var dc=visual.RenderOpen()){dc.DrawRectangle(dialog.Background,null,new Rect(0,0,content.ActualWidth,content.ActualHeight));dc.DrawRectangle(new VisualBrush(content),null,new Rect(0,0,content.ActualWidth,content.ActualHeight));}
    bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=new FileStream(Path.Combine(root,"render-window.png"),FileMode.CreateNew);encoder.Save(file);
   }
   finally{dialog.Close();}
   Require(File.Exists(Path.Combine(root,"render-window.png")),"Render window opens as its own window");
  }
  finally{viewer.Close();}
  File.WriteAllText(Path.Combine(root,"studio-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=stats,Scope="Off-screen native window driven through its own controls and routed key/mouse events. Not a physical-input or on-monitor test."},new JsonSerializerOptions{WriteIndented=true}));
 }
}
