using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace ValorantMvm;

// Exercises the bundled owned replay through the actual native controls, then
// exports an independently saved camera take through the same renderer as preview.
static class CinematicWorkflowVerification
{
 static void Click(NativeStageWindow window,string name)=>
  ((Button)(window.FindName(name)??throw new InvalidOperationException("Missing control: "+name)))
   .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 static void Check(bool okay,string label,List<string> checks)
 {if(!okay)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
 static int ChangedPixels(byte[] a,byte[] b)
 {
  if(a.Length!=b.Length)throw new InvalidDataException("Camera-mode comparison dimensions changed.");
  var count=0;for(var i=0;i<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])count++;
  return count;
 }
 static async Task Ready(NativeStageWindow window)
 {
  for(var tries=0;tries<120&&window.GpuViewport?.RenderCallbacks<2;tries++)await Task.Delay(50);
  if(window.GpuViewport is not {RenderCallbacks:>=2,ProfileGpuViewmodel:true})
   throw new InvalidOperationException("Native GPU viewmodel did not present: "+window.StatusText+" "+window.GpuFailureDetail);
 }
 static void Place(NativeStageWindow window)
 {
  window.ShowActivated=false;window.ShowInTaskbar=false;window.Topmost=true;
  window.WindowStartupLocation=WindowStartupLocation.Manual;
  window.Left=NativePlacement.Left;
  window.Top=NativePlacement.Top;
  window.Width=1280;window.Height=840;window.Show();
 }
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Cinematic verification output must be new.");
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)
   throw new InvalidOperationException("Verification paused while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Secondary display required for nonintrusive native verification.");
  Directory.CreateDirectory(root);var checks=new List<string>();void Require(bool okay,string label)=>Check(okay,label,checks);
  var replay=ReplayViewerLauncher.BundledReplay;var replayHash=ProjectSession.Hash(replay);
  var clip=await ReplayClip.OpenReplayAsync(replay);var sceneHash=ProjectSession.Hash(clip.ScenePath);
  Require(replayHash==ReplayClip.ExpectedReplaySha256&&sceneHash==ReplayClip.ExpectedSceneSha256,
   "Bundled owned replay and partial scene hashes match validated inputs");
  var viewer=await ReplayViewerLauncher.CreateAsync(replay,true);
  try
  {
   Place(viewer);await Ready(viewer);
   Require(viewer.GpuViewport!.WorldModels==9271&&viewer.CurrentReplayFrame?.TimeMs==clip.StartMs,
    "Native first-person replay viewport draws the validated partial world");
   var timeline=(Slider)viewer.FindName("SceneTimeline");timeline.Value=460000;
   Require(viewer.CurrentReplayFrame?.TimeMs==460000&&viewer.GpuViewport.ViewmodelAssetSequence=="AKWalkAddInferred",
    "Replay slider scrubs deterministically into the AK source window");
   Click(viewer,"PlayPath");await Task.Delay(250);Require(viewer.IsPlaying&&viewer.CurrentReplayFrame!.TimeMs>460000,
    "Replay Play advances source-gated time");Click(viewer,"PausePath");var paused=viewer.CurrentReplayFrame!.TimeMs;
   await Task.Delay(100);Require(!viewer.IsPlaying&&viewer.CurrentReplayFrame!.TimeMs==paused,"Replay Pause holds the same frame");
   timeline.Value=460000;var sourceFrame=clip.Seek(460000);
   var pov=await viewer.GpuViewport.CaptureExportFrameAsync(sourceFrame,1280,720,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
   var cleanFromPov=await viewer.GpuViewport.CaptureExportFrameAsync(sourceFrame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
   Click(viewer,"CameraTools");
   var opened=viewer.ActiveTake;
   Require(opened is not null&&opened.IsCinematicReplay&&opened.IsEmbedded&&ReferenceEquals(viewer.Content is Grid host?host.Children[^1]:null,opened.EmbeddedRootForChecks)&&!Application.Current.Windows.OfType<NativeStageWindow>().Any(w=>w!=viewer&&w.IsVisible&&w.IsCinematicReplay),"Camera tools opens a replay-bound camera take inside the same window, not a second window");
   var authoredWindow=opened!;await Ready(authoredWindow);var authoredGpu=authoredWindow.GpuViewport!;
   Require(ReferenceEquals(authoredGpu,viewer.GpuViewport)&&viewer.LastShotOpenMs<2000,FormattableString.Invariant($"Shot camera reuses the open GPU renderer instead of building a second one (opened in {viewer.LastShotOpenMs:0} ms)"));
   Require(!authoredGpu.FirstPersonOverlayEnabled&&authoredGpu.ViewmodelContent is null&&
    authoredGpu.ViewmodelAssetSequence is null&&!authoredWindow.Stage.HasViewmodel,
    "Independent camera preview and WPF fallback contain no player POV weapon layer");
   var clean=await authoredGpu.CaptureExportFrameAsync(authoredWindow.CurrentReplayFrame!,1280,720,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
   Require(clean.SequenceEqual(cleanFromPov),"Explicit independent-camera export matches authored preview without hidden overlay state");
   Require(ChangedPixels(pov,clean)>1000,"Recorded player POV still draws its weapon while independent camera omits it");
   viewer.ExitTake();Require(viewer.ActiveTake is null&&viewer.GpuViewport.FirstPersonOverlayEnabled,"Back to replay closes the embedded camera take");
   var povAgain=await viewer.GpuViewport.CaptureExportFrameAsync(sourceFrame,1280,720,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
   Require(pov.SequenceEqual(povAgain),"Independent-camera export does not leak its overlay choice into player POV");
   await NativeWindowCapture.SaveAsync(viewer,Path.Combine(root,"replay-viewer-native.png"));
  }
  finally{viewer.Close();}

  // The test take writes only under the requested verification output directory.
  var scene=await ReplayViewerLauncher.LoadSceneAsync(clip);
  var takePath=Path.Combine(root,"camera-take.mvmshot.json");
  var (window,take)=ReplayViewerLauncher.CreateCinematic(clip,scene,460000,takePath);
  try
  {
   Place(window);await Ready(window);
   var gpu=window.GpuViewport!;var timeline=(Slider)window.FindName("SceneTimeline");
   var start=take.Shot.Keys[0].TimeMs;var end=take.Shot.Keys[^1].TimeMs;
   Require(start==460000&&end==462000&&clip.SegmentAt(start)==clip.SegmentAt(end),
    "Two-second take remains within one validated AK source window");
   Require(!gpu.FirstPersonOverlayEnabled&&gpu.ViewmodelAssetSequence is null&&gpu.ViewmodelContent is null&&
    !window.Stage.HasViewmodel&&window.CurrentReplayFrame?.Equipment.StartsWith("AK")==true,
    "Authored camera retains recorded AK state without a player POV weapon overlay");
   Click(window,"MoveForward");Require(window.HasUncapturedView,"Camera movement creates an uncaptured view");
   Click(window,"CaptureKey");Require(!window.HasUncapturedView,"Existing Capture key records first camera pose");
   timeline.Value=end;Click(window,"MoveRight");window.LookCamera(100,-25);
   var lens=(Slider)window.FindName("PreviewFov");lens.Value=Math.Min(120,lens.Value+8);
   Require(window.HasUncapturedView,"Existing movement, look and FOV controls change the end pose");
   Click(window,"CaptureKey");var authored=take.Shot;
   Require(!window.HasUncapturedView&&authored.Keys.Count==2&&
    CameraMath.Sample(authored,start)!=CameraMath.Sample(authored,end),"Captured endpoints make a real camera move");
   timeline.Value=start;var gcPause=GC.GetTotalPauseDuration();var gen2=GC.CollectionCount(2);window.GpuViewport!.MaxCpuDrawSubmissionMs=0;var playWall=Stopwatch.StartNew();Click(window,"PlayPath");var clickMs=playWall.ElapsedMilliseconds;
   for(var tries=0;tries<40&&window.CurrentReplayFrame?.TimeMs<=start;tries++)await Task.Delay(20);
   Require(window.IsPlaying&&window.CurrentReplayFrame!.TimeMs>start&&window.CurrentReplayFrame.TimeMs<end,
    $"Play take previews authored camera motion over advancing replay state (playing={window.IsPlaying}, time={window.CurrentReplayFrame?.TimeMs}, status={window.StatusText}, start={start}, end={end}, requestedFrom={window.DiagnosticPlayRequestedFromMs}, resume={window.DiagnosticPlayResumeMs}, clockMs={window.DiagnosticPlayClockMs}, slider={timeline.Value}, clickMs={clickMs}, wallMs={playWall.ElapsedMilliseconds}, gcPauseMs={(GC.GetTotalPauseDuration()-gcPause).TotalMilliseconds:0}, gen2={GC.CollectionCount(2)-gen2}, maxDrawMs={window.GpuViewport!.MaxCpuDrawSubmissionMs:0})");
   Click(window,"PausePath");var hold=window.CurrentReplayFrame!.TimeMs;
   await Task.Delay(90);Require(!window.IsPlaying&&window.CurrentReplayFrame!.TimeMs==hold,"Pause take holds camera and replay time");
   timeline.Value=start+1000;var middle=window.CurrentReplayFrame!;
   Require(middle.Camera==CameraMath.Sample(authored,start+1000)&&middle.Equipment==clip.Seek(start+1000).Equipment,
    "Scrub samples saved camera path and recorded weapon state at the same replay time");
   timeline.Value=end;timeline.Value=start+1000;
   Require(window.CurrentReplayFrame!.Camera==middle.Camera,"Repeated seek produces the same authored camera pose");
   Click(window,"SaveCapturedProject");
   Require(File.Exists(takePath)&&ReplayCinematicTake.Load(clip,takePath).Shot.Keys.Count==2,
    "Save project creates a reloadable source-bound camera-only take");
   var reopened=await ReplayViewerLauncher.OpenCinematicAsync(takePath);
   try{Require(reopened.IsCinematicReplay&&reopened.CurrentReplayFrame?.TimeMs==start&&
    reopened.CurrentReplayFrame.Camera==CameraMath.Sample(authored,start)&&
    reopened.GpuViewport is {FirstPersonOverlayEnabled:false,ViewmodelContent:null}&&
    !reopened.Stage.HasViewmodel,
    "Saved take reopens through the native launcher with the same first camera key");}
   finally{reopened.Close();}
   await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(15));await Task.Delay(100);
   await NativeWindowCapture.SaveAsync(window,Path.Combine(root,"authored-camera-native.png"));
   var output=Path.Combine(root,"exported-camera-sequence");
   var previewBeforeExport=gpu.CurrentFrame;
   await take.ExportToAsync(window,output,12).WaitAsync(TimeSpan.FromMinutes(3));
   Require(gpu.CurrentFrame==previewBeforeExport&&gpu.CurrentFrame?.TimeMs==window.CurrentReplayFrame?.TimeMs,
    "Authored export restores the selected preview frame without changing camera mode");
   var frameFiles=Directory.GetFiles(output,"frame-*.png").OrderBy(x=>x).ToArray();
   Require(frameFiles.Length==25&&frameFiles.All(f=>new FileInfo(f).Length>100000),
    "Actual native renderer exports 25 nonempty 1280x720 PNG frames at 12 FPS");
   using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"proof.json"))))
   {
    var rootElement=proof.RootElement;var frames=rootElement.GetProperty("Frames").EnumerateArray().ToArray();
    Require(rootElement.GetProperty("Complete").GetBoolean()&&
     rootElement.GetProperty("Kind").GetString()=="exported_authored_camera_motion_over_owned_replay"&&
     !rootElement.GetProperty("LiveCapture").GetBoolean()&&frames.Length==25,
     "Proof labels exported renderer motion rather than live capture");
    Require(frames.All(f=>clip.SegmentAt(f.GetProperty("ReplayTimeMs").GetInt64())==clip.SegmentAt(start))&&
     frames[0].GetProperty("ReplayTimeMs").GetInt64()==start&&frames[^1].GetProperty("ReplayTimeMs").GetInt64()==end,
     "Every exported frame stays inside the owned replay window and reaches both endpoints");
    Require(rootElement.GetProperty("CameraMode").GetString()=="independent_authored"&&
     !rootElement.GetProperty("FirstPersonOverlay").GetBoolean()&&
     frames.All(f=>f.GetProperty("RecordedEquipment").GetString()!.StartsWith("AK")&&
      !f.GetProperty("FirstPersonOverlay").GetBoolean()&&
      f.GetProperty("ViewmodelSequence").ValueKind==JsonValueKind.Null),
     "Export keeps recorded AK class while omitting first-person pose and pixels");
   }
   Require(ProjectSession.Hash(frameFiles[0])!=ProjectSession.Hash(frameFiles[12])&&
    ProjectSession.Hash(frameFiles[12])!=ProjectSession.Hash(frameFiles[^1]),
    "Start, middle and end have distinct rendered image hashes");
   Require(ProjectSession.Hash(replay)==replayHash&&ProjectSession.Hash(clip.ScenePath)==sceneHash,
    "Export leaves the owned replay and partial source scene unchanged");
   gpu.FailForDiagnostic();
   for(var tries=0;tries<120&&window.Stage.Visibility!=Visibility.Visible;tries++)await Task.Delay(50);
   Require(window.Stage.Visibility==Visibility.Visible&&!window.Stage.HasViewmodel&&
    window.Stage.ViewmodelContent is null&&window.CurrentReplayFrame?.Equipment.StartsWith("AK")==true,
    "GPU fallback retains recorded AK state and keeps the authored camera free of POV weapon geometry");
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{
    Passed=true,Checks=checks,ReplaySha256=replayHash,SceneSha256=sceneHash,
    CameraTakePath=takePath,CameraTakeSha256=ProjectSession.Hash(takePath),
    ExportProofPath=Path.Combine(output,"proof.json"),FrameCount=frameFiles.Length,
    NativeViewerScreenshot=Path.Combine(root,"replay-viewer-native.png"),
    NativeTakeScreenshot=Path.Combine(root,"authored-camera-native.png"),
    FirstFrameSha256=ProjectSession.Hash(frameFiles[0]),MiddleFrameSha256=ProjectSession.Hash(frameFiles[12]),
    LastFrameSha256=ProjectSession.Hash(frameFiles[^1]),
    Scope="Native UI control events and GPU captures on a secondary display; exported motion is an offscreen renderer sequence, not a live screen recording. Weapon pose phase, exact cosmetic and full match scene remain unverified."
   },new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
