using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace ValorantMvm;

// Uses the copied local bundle and the existing replay controls. No game process
// or parser is launched; interval changes come only from recorded source data.
static class SegmentedReplayVerification
{
 static void Click(NativeStageWindow window,string name)=>((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 static bool Refused(ReplayClip clip,long t){try{clip.Seek(t);return false;}catch(InvalidDataException){return true;}}
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Segment verification output must be new.");Directory.CreateDirectory(root);
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)throw new InvalidOperationException("Verification skipped while VALORANT is running.");
  var checks=new List<string>();void Check(bool condition,string label){if(!condition)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var bundled=ReplayViewerLauncher.BundledReplay;
  Check(File.Exists(bundled)&&ProjectSession.Hash(bundled)==ReplayClip.ExpectedReplaySha256,"Copied bundle contains the validated owned replay");
  var clip=await ReplayClip.OpenReplayAsync(bundled);
  Check(clip.StartMs==46927&&clip.EndMs==615995&&clip.SampleCount==8844&&clip.SupportedSegments.SequenceEqual(new[]{new ReplaySegment(46927,54701),new ReplaySegment(59746,80987),new ReplaySegment(82505,84858),new ReplaySegment(86382,89460),new ReplaySegment(577117,592205),new ReplaySegment(594929,606635),new ReplaySegment(608159,615995)}),"8844 observed samples form seven source-gated Compact windows");
  foreach(var t in new[]{46926L,54702L,54709L,57272L,58238L,59081L,59745L,80988L,80995L,82498L,84866L,85710L,86374L,89468L,95008L,109523L,173857L,553730L,577109L,592213L,594171L,594921L,606643L,607487L,608151L,616002L})Check(Refused(clip,t),$"Unsupported movement, equipment or effect time {t} is refused");
  Check(clip.NextSegmentStart(54701)==59746&&clip.NextSegmentStart(80987)==82505&&clip.NextSegmentStart(84858)==86382&&clip.NextSegmentStart(89460)==577117&&clip.NextSegmentStart(592205)==594929&&clip.NextSegmentStart(606635)==608159&&clip.NextSegmentStart(615995) is null,"Transitions advance only to the next validated Compact window");
  Check(clip.Seek(54701).Magazine==7&&clip.Seek(54701).Reserve==24&&clip.Seek(59746).Magazine==8&&clip.Seek(59746).Reserve==23,"Recorded ammo increase in omitted effect interval is present at second-window baseline");
  Check(clip.Seek(71996).Magazine==8&&clip.Seek(71997).Magazine==7&&clip.Seek(72357).Magazine==6,"Second-window shots update the recorded Compact ammo state");
  Check(clip.Seek(79602).Magazine==5&&clip.Seek(79891).Magazine==4&&clip.Seek(80305).Magazine==3,"Later Compact shots preserve their ordered ammo changes");
  Check(clip.Seek(82505).Magazine==8&&clip.Seek(82505).Reserve==18&&clip.Seek(83473).Magazine==8&&clip.Seek(83474).Magazine==7&&clip.Seek(83474).ShotOccurred,"Third window carries recorded reload baseline and 83.474 s Compact shot");
  Check(clip.Seek(86382).Magazine==8&&clip.Seek(86382).Reserve==17&&clip.Seek(89460).Magazine==8,"Fourth window carries the later recorded ammo baseline");
  Check(clip.Seek(577117).Magazine==8&&clip.Seek(577117).Reserve==24&&clip.Seek(577117).Equipment.Contains("cosmetic unverified"),"Same-class later Compact has source ammo baseline and explicitly unverified cosmetic");
  Check(clip.Seek(606009).Magazine==8&&clip.Seek(606010).Magazine==7&&clip.Seek(606010).ShotOccurred&&clip.Seek(606417).Magazine==6&&clip.Seek(606417).ShotOccurred,"Later same-class Compact shots update recorded ammo and firing state");
  Check(clip.Seek(608159).Magazine==8&&clip.Seek(608159).Reserve==22&&clip.Seek(615995).Magazine==8,"Post-effect window uses recorded 13032 reload baseline without rendering the effect");
  Check(clip.Seek(50841).ShotOccurred&&!clip.Seek(51191).ShotOccurred&&clip.Seek(71997).ShotOccurred&&!clip.Seek(72356).ShotOccurred,"Firing state is bounded to each recorded shot, not latched through the gap");
  var point=clip.Seek(606010);clip.Seek(46927);clip.Seek(89460);clip.Seek(610971);Check(clip.Seek(606010)==point,"Seek remains deterministic across early and late windows");
  var scene=await ReplayViewerLauncher.LoadSceneAsync(clip);
  Check(scene.ReplayAnimation is not null&&scene.ReplayAdditive is not null&&scene.ReplayAnimation.IsFiring(71997)&&scene.ReplayAnimation.FrameIndex(71997)==0,"Recovered Compact firing asset restarts at the second-window shot");
  Check(scene.ReplayAnimation!.IsFiring(79891)&&scene.ReplayAnimation.FrameIndex(79891)==0&&scene.ReplayAnimation.FrameIndex(79890)>0,"Closely spaced shots restart the source firing asset at the newer event");
  Check(scene.ReplayAnimation.IsFiring(83474)&&scene.ReplayAnimation.FrameIndex(83474)==0&&!scene.ReplayAnimation.IsFiring(83824),"Recovered firing asset starts at the new observed shot and ends after its bounded duration");
  Check(scene.ReplayAdditive!.CrouchHeld(67325)&&!scene.ReplayAdditive.CrouchHeld(67387)&&scene.ReplayAdditive.CrouchHeld(79508)&&scene.ReplayAdditive.CrouchHeld(89202)&&!scene.ReplayAdditive.CrouchHeld(89241),"Observed crouch transitions extend into the fourth window");
  Check(scene.ReplayAdditive.SequenceName(82505)=="CompactWalkAddInferred"&&scene.ReplayAdditive.SequenceName(89202)=="CompactCrouchWalkAddInferred"&&scene.ReplayAdditive.SequenceName(89241)=="CompactWalkAddInferred","Existing source-derived pose sequences select from observed velocity and crouch state in new windows");
  Check(scene.ReplayAnimation.IsFiring(606010)&&scene.ReplayAnimation.FrameIndex(606010)==0&&scene.ReplayAnimation.IsFiring(606417)&&scene.ReplayAnimation.FrameIndex(606417)==0,"Same-class later recorded shots restart the source Compact firing asset");
  Check(scene.ReplayAdditive.SequenceName(580000)=="CompactIdleAddInferred"&&scene.ReplayAdditive.CrouchHeld(610971)&&scene.ReplayAdditive.SequenceName(610971)=="CompactCrouchWalkAddInferred","Later source velocity and crouch input select existing Compact additive assets");

  var window=await ReplayViewerLauncher.CreateAsync(bundled,true);string? screenshotBlock=null;string? firstScreenshot=null;string? secondScreenshot=null;string? endpointScreenshot=null;string? shotScreenshot=null;string? crouchScreenshot=null;string? lateIdleScreenshot=null;string? lateShotScreenshot=null;string? lateCrouchScreenshot=null;string? gpuExport=null;
  try
  {
   var gpu=window.GpuViewport??throw new InvalidOperationException("Copied build did not create GPU preview");
   Check(window.CurrentReplayFrame?.TimeMs==46927&&!window.IsPlaying,"Repeated copied-bundle load opens paused at the first supported sample");
   var timeline=(Slider)window.FindName("SceneTimeline");Check(timeline.Minimum==46927&&timeline.Maximum==615995,"Replay timeline spans all seven recorded windows");
   timeline.Value=54709;Check(window.CurrentReplayFrame?.TimeMs==46927&&window.StatusText.Contains("unsupported",StringComparison.OrdinalIgnoreCase),"Scrubbing into melee state preserves the last valid POV and explains the gap");
   timeline.Value=54701;Click(window,"PlayPath");Check(window.CurrentReplayFrame?.TimeMs==59746&&window.IsPlaying,"Play at the first window boundary starts the next validated Compact window");
   Click(window,"PausePath");var held=window.CurrentReplayFrame!.TimeMs;await Task.Delay(100);Check(!window.IsPlaying&&window.CurrentReplayFrame!.TimeMs==held,"Pause holds the second-window replay state");
   Click(window,"PlayPath");await Task.Delay(150);Click(window,"PausePath");Check(window.CurrentReplayFrame!.TimeMs>held&&window.CurrentReplayFrame.TimeMs<=80987,"Resume advances within the second supported window");
   timeline.Value=71997;Check(window.CurrentReplayFrame?.Magazine==7&&gpu.ViewmodelAssetSequence=="CompactFire","GPU preview shows second-window Compact shot and ammo");
   timeline.Value=72357;Check(window.CurrentReplayFrame?.Magazine==6&&gpu.ViewmodelAssetSequence=="CompactFire","GPU preview selects the following recorded shot");
   timeline.Value=79891;Check(window.CurrentReplayFrame?.Magazine==4&&gpu.ViewmodelAssetSequence=="CompactFire","GPU preview restarts firing animation for closely spaced shots");
   timeline.Value=80975;Click(window,"PlayPath");await Task.Delay(200);Check(!window.IsPlaying&&window.CurrentReplayFrame?.TimeMs==80987,"Playback pauses before the next unsupported effect interval");
   Click(window,"NextSupported");Check(window.CurrentReplayFrame?.TimeMs==82505,"Next supported skips effect 368 to the third Compact window");
   timeline.Value=83474;Check(window.CurrentReplayFrame?.Magazine==7&&window.CurrentReplayFrame.ShotOccurred&&gpu.ViewmodelAssetSequence=="CompactFire","GPU preview selects the new recorded Compact shot and ammo state");
   timeline.Value=84858;Click(window,"PlayPath");Check(window.CurrentReplayFrame?.TimeMs==86382&&window.IsPlaying,"Play skips effect 400 to the fourth Compact window");Click(window,"PausePath");
   timeline.Value=85710;Check(window.CurrentReplayFrame?.TimeMs==86382&&window.StatusText.Contains("unsupported",StringComparison.OrdinalIgnoreCase),"Scrub into omitted reload effect leaves the fourth-window view intact");
   timeline.Value=89202;Check(window.CurrentReplayFrame?.TimeMs==89202&&gpu.ViewmodelAssetSequence=="CompactCrouchWalkAddInferred","GPU preview selects the source-derived crouch-walk additive in the fourth window");
   timeline.Value=89445;Click(window,"PlayPath");await Task.Delay(200);Check(!window.IsPlaying&&window.CurrentReplayFrame?.TimeMs==89460,"Playback pauses before the melee equip boundary");
   Click(window,"NextSupported");Check(window.CurrentReplayFrame?.TimeMs==577117,"Next supported skips unsupported equipment and movement to the later same-class Compact round");
   timeline.Value=580000;Check(window.CurrentReplayFrame?.TimeMs==580000&&window.CurrentReplayFrame.Magazine==8&&gpu.ViewmodelAssetSequence=="CompactIdleAddInferred","GPU preview shows source movement and ammo in the fifth window");
   timeline.Value=592205;Click(window,"PlayPath");Check(window.CurrentReplayFrame?.TimeMs==594929&&window.IsPlaying,"Play skips the later melee/effect interval to the sixth Compact window");Click(window,"PausePath");
   timeline.Value=606010;Check(window.CurrentReplayFrame?.Magazine==7&&window.CurrentReplayFrame.ShotOccurred&&gpu.ViewmodelAssetSequence=="CompactFire","GPU preview shows the later recorded same-class shot");
   timeline.Value=606635;Click(window,"PlayPath");Check(window.CurrentReplayFrame?.TimeMs==608159&&window.IsPlaying,"Play skips the later reload effect to the seventh Compact window");Click(window,"PausePath");
   timeline.Value=607487;Check(window.CurrentReplayFrame?.TimeMs==608159&&window.StatusText.Contains("unsupported",StringComparison.OrdinalIgnoreCase),"Scrub into the omitted later reload leaves the seventh-window view intact");
   timeline.Value=610971;Check(window.CurrentReplayFrame?.TimeMs==610971&&window.CurrentReplayFrame.Magazine==8&&gpu.ViewmodelAssetSequence=="CompactCrouchWalkAddInferred","GPU preview shows the later observed crouch-walk state and reload baseline");
   timeline.Value=615980;Click(window,"PlayPath");await Task.Delay(200);Check(!window.IsPlaying&&window.CurrentReplayFrame?.TimeMs==615995,"Playback pauses before the next later melee/equipment boundary");
   Click(window,"NextSupported");Check(window.CurrentReplayFrame?.TimeMs==46927,"Next supported wraps from the seventh boundary to the first window");
   Click(window,"NextSupported");Check(window.CurrentReplayFrame?.TimeMs==59746,"Next supported jumps directly over the unavailable equipment/effect interval");
   timeline.Value=72357;var before=window.CurrentReplayFrame;var missing=Path.Combine(root,"missing.vrf");Check(await window.OpenReplayAsync(missing,false) is null&&window.CurrentReplayFrame==before,"Missing replay load leaves the valid second-window view intact");
   if(NativePlacement.Available)
   {
    window.ShowActivated=false;window.ShowInTaskbar=false;window.Topmost=true;window.WindowStartupLocation=WindowStartupLocation.Manual;
    window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Width=1280;window.Height=840;window.Show();
    for(var tries=0;tries<100&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
    Check(gpu.RenderCallbacks>=2&&gpu.WorldModels==9271&&gpu.WorldTriangles==2949894,$"Copied GPU bundle draws the source-expanded static scene in the later window; callbacks={gpu.RenderCallbacks}, models={gpu.WorldModels}, triangles={gpu.WorldTriangles}");
    firstScreenshot=Path.Combine(root,"first-window-native.png");timeline.Value=50840;await Task.Delay(220);NativeWindowCapture.Save(window,firstScreenshot);
    secondScreenshot=Path.Combine(root,"second-window-native.png");timeline.Value=72357;await Task.Delay(220);NativeWindowCapture.Save(window,secondScreenshot);
    endpointScreenshot=Path.Combine(root,"endpoint-80987-native.png");timeline.Value=80987;await Task.Delay(220);NativeWindowCapture.Save(window,endpointScreenshot);
    shotScreenshot=Path.Combine(root,"shot-83474-native.png");timeline.Value=83474;await Task.Delay(220);NativeWindowCapture.Save(window,shotScreenshot);
    crouchScreenshot=Path.Combine(root,"crouch-89202-native.png");timeline.Value=89202;await Task.Delay(220);NativeWindowCapture.Save(window,crouchScreenshot);
    lateIdleScreenshot=Path.Combine(root,"same-class-idle-580000-native.png");timeline.Value=580000;await Task.Delay(220);NativeWindowCapture.Save(window,lateIdleScreenshot);
    lateShotScreenshot=Path.Combine(root,"same-class-shot-606010-native.png");timeline.Value=606010;await Task.Delay(220);NativeWindowCapture.Save(window,lateShotScreenshot);
    lateCrouchScreenshot=Path.Combine(root,"same-class-crouch-610971-native.png");timeline.Value=610971;await Task.Delay(220);NativeWindowCapture.Save(window,lateCrouchScreenshot);
    Check(File.Exists(firstScreenshot)&&File.Exists(secondScreenshot)&&File.Exists(endpointScreenshot)&&File.Exists(shotScreenshot)&&File.Exists(crouchScreenshot)&&File.Exists(lateIdleScreenshot)&&File.Exists(lateShotScreenshot)&&File.Exists(lateCrouchScreenshot),"Actual native captures show early and later same-class Compact windows");
    gpuExport=Path.Combine(root,"gpu-export");await ReplaySequenceExport.RunGpuAsync(clip,gpu,gpuExport,1);
    using(var gpuProof=JsonDocument.Parse(File.ReadAllText(Path.Combine(gpuExport,"proof.json"))))
    {var gpuFrames=gpuProof.RootElement.GetProperty("Frames").EnumerateArray().ToArray();Check(gpuFrames.Length==80&&gpuFrames.Any(f=>f.GetProperty("ReplayTimeMs").GetInt64()==577117)&&gpuFrames.Any(f=>f.GetProperty("ReplayTimeMs").GetInt64()==594929)&&gpuFrames.Any(f=>f.GetProperty("ReplayTimeMs").GetInt64()==608159)&&gpuFrames[^1].GetProperty("ReplayTimeMs").GetInt64()==615995,"GL export writes all seven windows, later boundaries and a complete proof");}
   }
   else screenshotBlock="No secondary display available for nonactivating own-window capture.";
   gpu.FailForDiagnostic();for(var tries=0;tries<40&&window.Stage.Visibility!=Visibility.Visible;tries++)await Task.Delay(50);
   Check(window.Stage.Visibility==Visibility.Visible&&window.StatusText.Contains("Experimental GPU preview unavailable;",StringComparison.Ordinal),"GPU failure recovers to existing WPF preview");
   timeline.Value=59746;Check(window.Stage.TimeMs==59746&&window.Stage.ViewmodelAssetSequence is not null,"WPF fallback seeks to the second segment start");
   timeline.Value=83474;Check(window.Stage.TimeMs==83474&&window.CurrentReplayFrame?.Magazine==7&&window.Stage.ViewmodelAssetSequence=="CompactFire","WPF fallback renders the new observed shot");
   timeline.Value=89202;Check(window.Stage.TimeMs==89202&&window.Stage.ViewmodelAssetSequence=="CompactCrouchWalkAddInferred","WPF fallback renders the fourth-window crouch state");
   timeline.Value=606010;Check(window.Stage.TimeMs==606010&&window.CurrentReplayFrame?.Magazine==7&&window.Stage.ViewmodelAssetSequence=="CompactFire","WPF fallback renders the later same-class Compact shot");
   timeline.Value=610971;Check(window.Stage.TimeMs==610971&&window.Stage.ViewmodelAssetSequence=="CompactCrouchWalkAddInferred","WPF fallback renders the later crouch-walk state");
  }
  finally{window.Close();}

  var repeated=await ReplayViewerLauncher.CreateAsync(bundled,true);
  try{Check(repeated.CurrentReplayFrame==clip.Seek(46927)&&repeated.GpuViewport is not null,"Second independent copied-bundle load reconstructs the same first replay frame");}
  finally{repeated.Close();}

  var export=Path.Combine(root,"segmented-export");await ReplaySequenceExport.RunAsync(clip,export,1);
  using var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(export,"proof.json")));
  var frames=proof.RootElement.GetProperty("Frames").EnumerateArray().ToArray();
  Check(frames.Length==80&&frames[0].GetProperty("ReplayTimeMs").GetInt64()==46927&&frames[^1].GetProperty("ReplayTimeMs").GetInt64()==615995,"WPF export contains all seven supported windows and final endpoint at 1 FPS");
  Check(frames.All(f=>clip.SegmentAt(f.GetProperty("ReplayTimeMs").GetInt64()) is not null)&&frames.Any(f=>f.GetProperty("ReplayTimeMs").GetInt64()==577117)&&frames.Any(f=>f.GetProperty("ReplayTimeMs").GetInt64()==594929)&&frames.Any(f=>f.GetProperty("ReplayTimeMs").GetInt64()==608159),"Export proof has no invented frames in omitted equipment/effect or movement-gap intervals");
  File.WriteAllText(Path.Combine(root,"segment-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Executable=Environment.ProcessPath,BundledReplaySha256=ProjectSession.Hash(bundled),ClipSha256=ProjectSession.Hash(Path.Combine(AppContext.BaseDirectory,"playback-data","owned-replay-clip.json")),SceneSha256=ProjectSession.Hash(clip.ScenePath),SupportedSegments=clip.SupportedSegments,MotionSamples=clip.SampleCount,ExportFrames=frames.Length,GpuExport=gpuExport,FirstNativeScreenshot=firstScreenshot,SecondNativeScreenshot=secondScreenshot,EndpointNativeScreenshot=endpointScreenshot,NewShotNativeScreenshot=shotScreenshot,NewCrouchNativeScreenshot=crouchScreenshot,LaterIdleNativeScreenshot=lateIdleScreenshot,LaterShotNativeScreenshot=lateShotScreenshot,LaterCrouchNativeScreenshot=lateCrouchScreenshot,ScreenshotBlock=screenshotBlock,Limits="No other-weapon/melee/ability/reload/effect pose, other actors, native effects or full-match coverage. Later Compact cosmetic identity is unverified. Source-bound Compact asset phase remains inferred. 30 FPS not measured."},new JsonSerializerOptions{WriteIndented=true}));
 }
}
