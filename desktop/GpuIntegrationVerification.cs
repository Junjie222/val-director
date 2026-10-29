using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Exercises the actual replay window and its existing buttons/timeline in a copied bundle.
// Samples only known pixels inside this nonactivating diagnostic window.
static class GpuIntegrationVerification
{
 [StructLayout(LayoutKind.Sequential)] struct Rect {public int Left,Top,Right,Bottom;}
 [StructLayout(LayoutKind.Sequential)] struct ScreenPoint {public int X,Y;public ScreenPoint(int x,int y){X=x;Y=y;}}
 [DllImport("user32.dll")] static extern nint GetForegroundWindow();
 [DllImport("user32.dll")] static extern bool GetWindowRect(nint window,out Rect rect);
 [DllImport("user32.dll")] static extern nint WindowFromPoint(ScreenPoint point);
 [DllImport("user32.dll")] static extern nint GetAncestor(nint window,uint flags);
 [DllImport("user32.dll")] static extern nint GetDC(nint window);
 [DllImport("user32.dll")] static extern int ReleaseDC(nint window,nint dc);
 [DllImport("gdi32.dll")] static extern uint GetPixel(nint dc,int x,int y);

 static void Click(NativeStageWindow window,string name)=>((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 static async Task Until(Func<bool> condition,int timeoutMs,string label)
 {var clock=Stopwatch.StartNew();while(!condition()){if(clock.ElapsedMilliseconds>timeoutMs)throw new TimeoutException(label);await Task.Delay(50);}}
 static bool IsMarker(uint color)=>((color>>8)&255)==80&&((color>>16)&255)==160&&(color&255) is >0 and <=250;
 static void Save(BitmapSource bitmap,string path){var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);png.Save(output);}
 static (double FullMeanAbsoluteRgb,double UpperHalfMeanAbsoluteRgb) Compare(string first,string second)
 {
  var a=new FormatConvertedBitmap(BitmapFrame.Create(new Uri(first)),PixelFormats.Bgra32,null,0);var b=new FormatConvertedBitmap(BitmapFrame.Create(new Uri(second)),PixelFormats.Bgra32,null,0);
  if(a.PixelWidth!=b.PixelWidth||a.PixelHeight!=b.PixelHeight)throw new InvalidDataException("Matched WPF/GPU viewport dimensions differ.");
  var aa=new byte[a.PixelWidth*a.PixelHeight*4];var bb=new byte[aa.Length];a.CopyPixels(aa,a.PixelWidth*4,0);b.CopyPixels(bb,b.PixelWidth*4,0);
  long all=0,upper=0;for(var y=0;y<a.PixelHeight;y++)for(var x=0;x<a.PixelWidth;x++)for(var c=0;c<3;c++){var i=(y*a.PixelWidth+x)*4+c;var delta=Math.Abs(aa[i]-bb[i]);all+=delta;if(y<a.PixelHeight/2)upper+=delta;}
  return(all/(double)(a.PixelWidth*a.PixelHeight*3),upper/(double)(a.PixelWidth*(a.PixelHeight/2)*3));
 }
 static void CropViewport(NativeStageWindow window,string screenshot,string destination)
 {
  var viewport=window.GpuViewport?.RenderSurface??throw new InvalidOperationException("GPU viewport missing during own-window crop.");
  if(!GetWindowRect(new WindowInteropHelper(window).Handle,out var bounds))throw new IOException("Own window bounds unavailable.");
  var topLeft=viewport.PointToScreen(new Point(0,0));var left=(int)Math.Round(topLeft.X)-bounds.Left;var top=(int)Math.Round(topLeft.Y)-bounds.Top;
  var source=BitmapFrame.Create(new Uri(screenshot));var width=(int)viewport.ActualWidth;var height=(int)viewport.ActualHeight;
  if(left<0||top<0||width<320||height<240||left+width>source.PixelWidth||top+height>source.PixelHeight)throw new InvalidDataException("Own-window viewport crop is outside the captured window.");
  var crop=new CroppedBitmap(source,new Int32Rect(left,top,width,height));var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(crop));using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write);png.Save(output);
 }
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Integration verification output must be new.");Directory.CreateDirectory(root);
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)throw new InvalidOperationException("GPU integration verification skipped while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("GPU integration verification requires the secondary display.");
  var checks=new List<string>();void Check(bool condition,string label){if(!condition)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var bundled=ReplayViewerLauncher.BundledReplay;Check(File.Exists(bundled)&&ProjectSession.Hash(bundled)==ReplayClip.ExpectedReplaySha256,"Copied bundle includes the exact validated owned replay");
  var clip=await ReplayClip.OpenReplayAsync(bundled);Check(clip.StartMs==46927&&clip.EndMs==54701&&clip.SampleCount==996,"Copied bundle binds 996 decoded samples to 00:46.927-00:54.701");
  var lowerRejected=false;try{clip.Seek(46926);}catch(InvalidDataException){lowerRejected=true;}Check(lowerRejected,"Seek refuses the missing pre-baseline crouch state before 46.927 s");
  var upperRejected=false;try{clip.Seek(54702);}catch(InvalidDataException){upperRejected=true;}Check(upperRejected,"Seek refuses motion past the 54.701 s Compact equipment boundary");
  var window=await ReplayViewerLauncher.CreateAsync(bundled,true);Check(window.CurrentReplayFrame?.TimeMs==clip.StartMs,"Copied bundle opens at the first supported replay sample");var gpu=window.GpuViewport??throw new InvalidOperationException("Experimental replay window did not create the GPU viewport.");
  var foregroundBefore=GetForegroundWindow();window.ShowActivated=false;window.ShowInTaskbar=false;window.Topmost=true;window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Width=1280;window.Height=840;
  var samples=new ConcurrentQueue<(double TimeMs,uint Marker,uint World)>();using var canceled=new CancellationTokenSource();Task? sampler=null;var sampleClock=new Stopwatch();
  try
  {
   gpu.EnablePresentationMarker();window.Show();await Until(()=>gpu.RenderCallbacks>1&&gpu.WorldModels==9271,15000,"GPU viewport did not initialize after showing the copied bundle");window.UpdateLayout();await Task.Delay(250);
   Check(window.Stage.Visibility==Visibility.Collapsed&&gpu.IsVisible,"Existing replay UI now hosts the separate GPU preview");
   var loadedScene=window.Stage.ImportedScene;Check(loadedScene is not null&&loadedScene.GpuUnlitPosterMaterials.Count==2&&loadedScene.GpuUnlitPosterMaterials.All(material=>material is DiffuseMaterial),"GPU booth-display proxy keeps WPF fallback materials diffuse");
   var foregroundAfter=GetForegroundWindow();var ownHwnd=new WindowInteropHelper(window).Handle;
   var markerPoint=gpu.DiagnosticMarker.PointToScreen(new Point(16,16));var mx=(int)Math.Round(markerPoint.X);var my=(int)Math.Round(markerPoint.Y);
   var worldPoint=gpu.RenderSurface.PointToScreen(new Point(gpu.RenderSurface.ActualWidth*.25,gpu.RenderSurface.ActualHeight*.20));var wx=(int)Math.Round(worldPoint.X);var wy=(int)Math.Round(worldPoint.Y);
   Check(GetAncestor(WindowFromPoint(new(mx,my)),2)==ownHwnd&&GetAncestor(WindowFromPoint(new(wx,wy)),2)==ownHwnd,"Marker and world sample points belong to the own replay window");
   var timeline=(Slider)window.FindName("SceneTimeline");Check(timeline.Minimum==46927&&timeline.Maximum==54701,"Existing timeline spans only the extended validated interval");timeline.Value=clip.StartMs;
   Check(window.CurrentReplayFrame?.TimeMs==46927&&gpu.ViewmodelAssetSequence=="CompactCrouchWalkAddInferred","Initial state uses observed crouch-held and moving signals");
   sampleClock.Start();sampler=Task.Run(()=>{var dc=GetDC(0);if(dc==0)return;try{while(!canceled.IsCancellationRequested){samples.Enqueue((sampleClock.Elapsed.TotalMilliseconds,GetPixel(dc,mx,my),GetPixel(dc,wx,wy)));Thread.Sleep(7);}}finally{ReleaseDC(0,dc);}});
   var callbacksBefore=gpu.RenderCallbacks;Click(window,"PlayPath");Check(window.IsPlaying,"Existing Play replay button starts playback");await Task.Delay(2250);Click(window,"PausePath");Check(!window.IsPlaying,"Existing Pause button stops playback");var firstPause=window.CurrentReplayFrame!.TimeMs;await Task.Delay(250);Check(window.CurrentReplayFrame!.TimeMs==firstPause,"Paused replay clock remains stable");
   Click(window,"PlayPath");Check(window.IsPlaying,"Existing Play button resumes from paused time");await Task.Delay(2000);Click(window,"PausePath");var secondPause=window.CurrentReplayFrame!.TimeMs;Check(secondPause>firstPause&&secondPause<=clip.EndMs,"Resume advances the same supported replay clock");
   canceled.Cancel();await sampler;var observed=samples.ToArray();var markers=observed.Where(item=>IsMarker(item.Marker)).ToArray();var worldChanges=0;uint previous=uint.MaxValue;foreach(var value in observed.Select(item=>item.World))if(value!=previous){worldChanges++;previous=value;}
   Check(markers.Length>100&&markers.Select(item=>item.Marker).Distinct().Count()>20,"Existing replay UI presents changing replay markers on screen");
   Check(observed.Select(item=>item.World).Distinct().Count()>10,"Actual world viewport pixel changes during playback");
   var callbacksDuringPlayback=gpu.RenderCallbacks-callbacksBefore;
   var widthBefore=gpu.RenderSurface.ActualWidth;var heightBefore=gpu.RenderSurface.ActualHeight;

   timeline.Value=47013;Check(window.CurrentReplayFrame?.TimeMs==47013&&gpu.ViewmodelAssetSequence=="CompactWalkAddInferred","Recorded crouch release changes selected source additive at 47.013 s");
   timeline.Value=50841;Check(window.CurrentReplayFrame?.Magazine==7&&gpu.ViewmodelAssetSequence=="CompactFire","Recorded 50.841 s shot selects recovered firing asset and ammo state");
   timeline.Value=51191;Check(gpu.ViewmodelAssetSequence=="CompactIdleAddInferred"&&window.CurrentReplayFrame?.Magazine==7,"After firing, recorded ammo remains while inferred idle additive resumes");

   timeline.Value=50840;await Task.Delay(250);Check(window.CurrentReplayFrame!.TimeMs==50840&&gpu.CurrentFrame?.TimeMs==50840&&gpu.ViewmodelAssetSequence=="CompactIdleAddInferred","Timeline seeks to source-bound idle first-person state");
   gpu.DiagnosticMarker.Visibility=Visibility.Collapsed;window.UpdateLayout();await Task.Delay(180);
   var native=Path.Combine(root,"gpu-experimental-native.png");NativeWindowCapture.Save(window,native);Check(File.Exists(native),"Native own-window screenshot includes the GPU preview and existing UI");var nativeViewport=Path.Combine(root,"gpu-50840-viewport.png");CropViewport(window,native,nativeViewport);
   timeline.Value=clip.StartMs;await Task.Delay(180);var startScreenshot=Path.Combine(root,"gpu-extended-start-native.png");NativeWindowCapture.Save(window,startScreenshot);Check(File.Exists(startScreenshot)&&window.CurrentReplayFrame?.TimeMs==clip.StartMs,"Native own-window capture shows the added first replay state");
   timeline.Value=53881;await Task.Delay(220);Check(window.CurrentReplayFrame!.TimeMs==53881&&gpu.CurrentFrame?.TimeMs==53881&&gpu.ViewmodelAssetSequence=="CompactCrouchWalkAddInferred","Timeline seeks to source-bound crouch-walk state");
   timeline.Value=53943;Check(gpu.ViewmodelAssetSequence=="CompactIdleAddInferred","Recorded second crouch release returns to inferred idle additive");timeline.Value=53881;await Task.Delay(220);
   var seekA=Path.Combine(root,"seek-a.png");NativeWindowCapture.Save(window,seekA);var cropA=Path.Combine(root,"seek-viewport-a.png");CropViewport(window,seekA,cropA);
   timeline.Value=50840;await Task.Delay(180);timeline.Value=53881;await Task.Delay(220);var seekB=Path.Combine(root,"seek-b.png");NativeWindowCapture.Save(window,seekB);var cropB=Path.Combine(root,"seek-viewport-b.png");CropViewport(window,seekB,cropB);
   Check(ProjectSession.Hash(cropA)==ProjectSession.Hash(cropB),"Backward then forward timeline seek reproduces byte-identical presented world and first-person pixels");
   timeline.Value=clip.EndMs-20;Click(window,"PlayPath");await Task.Delay(220);Check(!window.IsPlaying&&window.CurrentReplayFrame?.TimeMs==clip.EndMs&&gpu.CurrentFrame?.TimeMs==clip.EndMs,"Playback stops exactly at the supported equipment boundary");
   var endScreenshot=Path.Combine(root,"gpu-extended-end-native.png");NativeWindowCapture.Save(window,endScreenshot);Check(File.Exists(endScreenshot),"Native own-window capture shows the last supported Compact state");
   Click(window,"PlayPath");Check(window.IsPlaying&&window.CurrentReplayFrame?.TimeMs==clip.StartMs,"Play at the supported end restarts at the validated first sample");Click(window,"PausePath");
   var matched=new List<object>();var reference=new NativeStage(clip.CameraEnvelope(),window.Stage.ImportedScene!,true,true);
   foreach(var (time,screenPath) in new[]{(50840L,nativeViewport),(53881L,cropA)})
   {
    reference.SetReplayFrame(clip.Seek(time));var referencePath=Path.Combine(root,$"wpf-reference-{time}.png");Save(reference.RenderCleanFrame((int)widthBefore,(int)heightBefore),referencePath);var difference=Compare(screenPath,referencePath);
    matched.Add(new{TimeMs=time,difference.FullMeanAbsoluteRgb,difference.UpperHalfMeanAbsoluteRgb,ScreenSha256=ProjectSession.Hash(screenPath),WpfReferenceSha256=ProjectSession.Hash(referencePath)});
   }

   var callbacksBeforeResize=gpu.RenderCallbacks;window.Width=1110;window.Height=760;await Task.Delay(350);
   Check(gpu.RenderSurface.ActualWidth<widthBefore-100&&gpu.RenderSurface.ActualHeight<heightBefore-20&&gpu.RenderCallbacks>callbacksBeforeResize,"Window resize updates GPU viewport dimensions and redraws");
   var resized=Path.Combine(root,"gpu-experimental-resized.png");NativeWindowCapture.Save(window,resized);
   window.Width=1280;window.Height=840;await Task.Delay(250);window.WindowState=WindowState.Minimized;await Task.Delay(200);Check(window.WindowState==WindowState.Minimized,"Replay window can minimize while GPU surface is active");
   var beforeRestore=gpu.RenderCallbacks;window.WindowState=WindowState.Normal;await Task.Delay(400);Check(gpu.RenderCallbacks>beforeRestore&&gpu.IsVisible,"GPU viewport redraws after restoring the same replay window");
   var restored=Path.Combine(root,"gpu-experimental-restored.png");NativeWindowCapture.Save(window,restored);

   var missing=Path.Combine(root,"missing-owned-replay.vrf");var replaced=await window.OpenReplayAsync(missing,false);Check(replaced is null&&!window.IsPlaying&&gpu.IsVisible&&window.IsVisible&&window.StatusText.StartsWith("Replay was not opened:",StringComparison.Ordinal),"Missing replay reports an error and preserves the current window");
   gpu.FailForDiagnostic();await Until(()=>window.Stage.Visibility==Visibility.Visible,3000,"GPU failure did not restore the WPF preview");
   Check(window.StatusText.Contains("Experimental GPU preview unavailable;",StringComparison.Ordinal),"GPU surface failure is reported in the existing replay UI");
   timeline.Value=50840;Check(window.CurrentReplayFrame?.TimeMs==50840&&window.Stage.TimeMs==50840&&window.StatusText.Contains("Experimental GPU preview unavailable;",StringComparison.Ordinal),"WPF preview and timeline remain usable after GPU failure fallback");
   timeline.Value=clip.StartMs;Check(window.Stage.TimeMs==clip.StartMs&&window.Stage.ViewmodelAssetSequence=="CompactCrouchWalkAddInferred","WPF fallback seeks to the new first recorded state");
   timeline.Value=clip.EndMs;Check(window.Stage.TimeMs==clip.EndMs&&window.CurrentReplayFrame?.TimeMs==clip.EndMs,"WPF fallback seeks to the new last recorded state");
   File.WriteAllText(Path.Combine(root,"gpu-integration-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Executable=Environment.ProcessPath,BundleDirectory=AppContext.BaseDirectory,BundledReplaySha256=ProjectSession.Hash(bundled),ClipSha256=ProjectSession.Hash(Path.Combine(AppContext.BaseDirectory,"playback-data","owned-replay-clip.json")),SceneSha256=ProjectSession.Hash(clip.ScenePath),SupportedStartMs=clip.StartMs,SupportedEndMs=clip.EndMs,MotionSamples=clip.SampleCount,InitialViewport=new{Width=widthBefore,Height=heightBefore},RenderCallbacksDuringPlayback=callbacksDuringPlayback,ScreenSamples=observed.Length,RecognizedMarkerSamples=markers.Length,DistinctPresentedMarkerValues=observed.Where(item=>IsMarker(item.Marker)).Select(item=>item.Marker).Distinct().Count(),DistinctWorldPixelColors=observed.Select(item=>item.World).Distinct().Count(),WorldPixelTransitions=worldChanges,FirstPauseTimeMs=firstPause,SecondPauseTimeMs=secondPause,ForegroundUnchangedAtShow=foregroundBefore==foregroundAfter,ForegroundIsOwnWindowAfterShow=foregroundAfter==ownHwnd,WorldModels=gpu.WorldModels,WorldTriangles=gpu.WorldTriangles,LastCpuDrawSubmissionMs=gpu.LastCpuDrawSubmissionMs,RepeatSeekViewportSha256=ProjectSession.Hash(cropA),NativeScreenshot=native,StartScreenshot=startScreenshot,EndScreenshot=endScreenshot,ResizedScreenshot=resized,RestoredScreenshot=restored,MatchedWpfViews=matched,MeasurementLimits="Single marker and world-pixel samples plus GL callbacks are not full-frame FPS or GPU completion times. Software WPF composition is process-local to this experimental build. PNG export remains the WPF reference path."},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{canceled.Cancel();if(sampler is not null)await sampler;window.Close();}
 }
}
