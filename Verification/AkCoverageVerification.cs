using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

static class AkCoverageVerification
{
 static bool Refused(ReplayClip clip,long time){try{clip.Seek(time);return false;}catch(InvalidDataException){return true;}}
 static void Check(bool okay,string label,List<string> checks){if(!okay)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
 static void Save(BitmapSource bitmap,string path)
 {var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(path,encoder.Save);}
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("AK verification output must be new.");
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)throw new InvalidOperationException("Verification paused while VALORANT is running.");
  Directory.CreateDirectory(root);var checks=new List<string>();void Require(bool okay,string label)=>Check(okay,label,checks);
  var replay=ReplayViewerLauncher.BundledReplay;var clip=await ReplayClip.OpenReplayAsync(replay);
  Require(clip.SampleCount==22420&&clip.SupportedSegments.Count==16&&clip.StartMs==46927&&clip.EndMs==1006827,
   "Sixteen class-gated windows contain 22,420 owned-replay movement samples");
  Require(clip.SupportedSegments[11]==new ReplaySegment(667211,695527)&&clip.SupportedSegments[13]==new ReplaySegment(859826,870500),
   "Preserved BasePistol intervals remain exactly 667.211-695.527 and 859.826-870.500 s");
  Require(clip.SupportedSegments[4]==new ReplaySegment(458759,470228)&&clip.SupportedSegments[7]==new ReplaySegment(519311,530097)&&
   clip.SupportedSegments[15]==new ReplaySegment(1000134,1006827),"AK source effect and movement boundaries remain exact");
  foreach(var t in new[]{458752L,458758L,470229L,474128L,495067L,519160L,519277L,519302L,530098L,800131L,807174L,980906L,992321L,1000127L,1006835L})
   Require(Refused(clip,t),$"Unsupported equipment, effect or motion time {t} is refused");
  Require(clip.AkShotTimesMs.SequenceEqual(new long[]{462783,462885,521194,521538,525060,525303,528265,1005306,1005603,1005705}),
   "Ten AK shot timestamps retain their source weapon identity");
  Require(clip.ShotTimesMs.Count==9&&clip.ShotTimesMs[0]==50841&&clip.ShotTimesMs[^1]==606417,
   "Nine earlier Compact shots remain separately scoped");
  Require(clip.Seek(458759).Equipment.StartsWith("AK")&&clip.Seek(458759).Equipment.Contains("cosmetic unverified")&&clip.Seek(458759).Magazine==25&&clip.Seek(458759).Reserve==50,
   "AK 7746 opens with recorded class, ammo and unverified cosmetic label");
  Require(clip.Seek(462782).Magazine==25&&clip.Seek(462783).Magazine==24&&clip.Seek(462783).ShotOccurred&&clip.Seek(462885).Magazine==23,
   "Early AK shots consume recorded ammo in order");
  Require(clip.Seek(519311).Magazine==25&&clip.Seek(521194).Magazine==24&&clip.Seek(528265).Magazine==20,
   "Later AK 7746 shots and intervening reload baseline are recorded");
  Require(clip.Seek(800139).Magazine==24&&clip.Seek(980914).Magazine==25&&clip.Seek(1005306).Magazine==24&&clip.Seek(1005705).Magazine==22,
   "AK 17208/23396 instances use their own recorded ammo baselines and late shots");
  var held=clip.Seek(462783);clip.Seek(667211);clip.Seek(606010);clip.Seek(1005306);clip.Seek(800139);
  Require(clip.Seek(462783)==held&&clip.Seek(667211).Equipment.StartsWith("BasePistol")&&clip.Seek(606010).Equipment.StartsWith("Compact"),
   "Cross-class seek is deterministic and retains earlier weapon identities");
  for(var i=0;i<clip.SupportedSegments.Count-1;i++)
   Require(clip.AdvanceSupported(clip.SupportedSegments[i].EndMs,1)==clip.SupportedSegments[i+1].StartMs,
    $"Playback skips unsupported gap after {clip.SupportedSegments[i].EndMs}");
  Require(clip.AdvanceSupported(470227,3)==474137&&clip.AdvanceSupported(530090,9)==577118&&
   clip.AdvanceSupported(clip.StartMs,long.MaxValue)==clip.EndMs,
   "Playback carries elapsed time across gaps and stops at the final source window");
  var scene=await ReplayViewerLauncher.LoadSceneAsync(clip);var ak=scene.ReplayAk??throw new InvalidOperationException("AK source pose missing");
  Require(ak.SequenceName(458759)=="AKIdlePoseInferred"&&ak.SequenceName(460000)=="AKWalkAddInferred"&&ak.SequenceName(462783)=="AKFireInferred"&&ak.FrameIndex(462783)==0,
   "Recorded velocity and AK shots select source idle, walk and fire poses");
  Require(ak.SequenceName(462885)=="AKFireInferred"&&ak.FrameIndex(462885)==0&&ak.SequenceName(1005306)=="AKFireInferred"&&ak.FrameIndex(1005705)==0,
   "Rapid and later AK shots restart the inferred source fire phase");
  var akParts=Environment.GetEnvironmentVariable("MVM_AK_SHOW_OPTIC")=="1"?4:2;// optic hidden unless asked: no ADS state in the replay
  Require(ak.Sample(460000).Children.Count==akParts&&ak.Sample(462783).Children.Count==akParts&&ak.SampleSourceSequence("RunAdd",0).Children.Count==akParts,
   "Recovered arm and AK (plus the S0 reflex parts only with MVM_AK_SHOW_OPTIC=1) keep class-specific topology");
  Require(scene.ReplayBasePistol?.Sample(667211).Children.Count==3&&scene.ReplayAnimation?.IsFiring(606010)==true,
   "BasePistol and Compact pose loaders remain active in the merged viewer");
  var stage=new NativeStage(clip.CameraEnvelope(),scene,true);
  foreach(var (time,name) in new[]{(460000L,"walk"),(462783L,"shot")})
  {
   stage.SetReplayFrame(clip.Seek(time));Require(stage.ViewmodelAssetSequence=="AK"+(name=="walk"?"WalkAdd":"Fire")+"Inferred"&&stage.ViewmodelFireActive==(name=="shot"),$"WPF preview uses the AK {name} source pose and firing state");
   Save(stage.RenderCleanFrame(1280,720),Path.Combine(root,$"ak-{name}-wpf.png"));
  }
  var frameTimes=ReplaySequenceExport.FrameTimes(clip,1);
  Require(frameTimes.Length==199&&frameTimes.Contains(458759)&&frameTimes.Contains(519311)&&frameTimes.Contains(1000134)&&frameTimes[^1]==1006827,
   "One-FPS export schedule covers all sixteen strict windows and final endpoint");
  var nativeImages=new List<object>();string? gpuBlock=null;
  if(NativePlacement.Available)
  {
   var window=await ReplayViewerLauncher.CreateAsync(replay,true);
   try
   {
    var gpu=window.GpuViewport??throw new InvalidOperationException("GPU replay viewport missing.");
    if(!gpu.ProfileGpuViewmodel)throw new InvalidOperationException("Set MVM_PROFILE_GPU_VIEWMODEL=1 for native AK verification.");
    window.ShowActivated=false;window.ShowInTaskbar=false;window.Topmost=true;window.WindowStartupLocation=WindowStartupLocation.Manual;
    window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Width=1280;window.Height=840;window.Show();
    for(var tries=0;tries<100&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
    Require(gpu.RenderCallbacks>=2&&gpu.WorldModels==9271,"Own GPU candidate draws on a secondary display");
    var timeline=(Slider)window.FindName("SceneTimeline");Require(timeline.Maximum==1006827,"Unified native timeline reaches the final AK interval");
    foreach(var (time,name) in new[]{(460000L,"walk"),(462783L,"shot"),(667211L,"basepistol"),(606010L,"compact")})
    {
     timeline.Value=time;var expected=name switch{"walk"=>"AKWalkAddInferred","shot"=>"AKFireInferred","basepistol"=>"BasePistolIdlePoseInferred",_=>"CompactFire"};
     Require(window.CurrentReplayFrame?.TimeMs==time&&gpu.ViewmodelAssetSequence==expected,$"GPU preview selects {expected} at {time}");
     var pixels=await gpu.CaptureExportFrameAsync(window.CurrentReplayFrame!,1280,720,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
     var file=Path.Combine(root,$"native-{name}-{time}.png");Save(BitmapSource.Create(1280,720,96,96,System.Windows.Media.PixelFormats.Bgra32,null,pixels,1280*4),file);
     nativeImages.Add(new{TimeMs=time,Sequence=expected,Image=Path.GetFileName(file),Sha256=ProjectSession.Hash(file)});
    }
    timeline.Value=462783;await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(10));await Task.Delay(120);
    Require(window.CurrentReplayFrame?.TimeMs==462783&&gpu.ViewmodelAssetSequence=="AKFireInferred",
     "Nonactivating native window has presented the AK shot before capture");
    await NativeWindowCapture.SaveAsync(window,Path.Combine(root,"ak-shot-window-native.png"));
    timeline.Value=530090;((Button)window.FindName("PlayPath")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    for(var tries=0;tries<50&&window.CurrentReplayFrame?.TimeMs<577117;tries++)await Task.Delay(20);
    Require(window.IsPlaying&&window.CurrentReplayFrame?.TimeMs>=577117&&window.CurrentReplayFrame.Equipment.StartsWith("Compact"),
     "Native Play crosses the AK-to-Compact gap without stopping");
    ((Button)window.FindName("PausePath")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Require(!window.IsPlaying,"Native Pause stops continuous source-gated playback");
    timeline.Value=530097;((Button)window.FindName("NextSupported")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Require(window.CurrentReplayFrame?.TimeMs==577117,"Next supported crosses AK-to-Compact effect/equipment gap");
    timeline.Value=clip.StartMs;
    foreach(var segment in clip.SupportedSegments.Skip(1))
    {
     ((Button)window.FindName("NextSupported")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
     Require(window.CurrentReplayFrame?.TimeMs==segment.StartMs,$"Next supported reaches source window {segment.StartMs}");
    }
    ((Button)window.FindName("NextSupported")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Require(window.CurrentReplayFrame?.TimeMs==clip.StartMs,"Next supported wraps from the final AK window to the first Compact window");
    var gpuExport=Path.Combine(root,"gpu-export");await ReplaySequenceExport.RunGpuAsync(clip,gpu,gpuExport,1);
    using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(gpuExport,"proof.json"))))
    {
     var frames=proof.RootElement.GetProperty("Frames").EnumerateArray().ToArray();
     Require(frames.Length==199&&frames.All(f=>clip.SegmentAt(f.GetProperty("ReplayTimeMs").GetInt64()) is not null)&&frames[^1].GetProperty("ReplayTimeMs").GetInt64()==1006827,
      "Complete GPU export contains 199 strict in-window frames");
     Require(frames.Any(f=>f.GetProperty("Viewmodel").GetProperty("Sequence").GetString()=="AKFireInferred"&&f.GetProperty("Viewmodel").GetProperty("FireActive").GetBoolean())&&frames.Any(f=>f.GetProperty("State").GetProperty("Equipment").GetString()!.StartsWith("BasePistol")),
      "GPU export preserves AK firing metadata and BasePistol frames");
    }
    gpu.FailForDiagnostic();for(var tries=0;tries<40&&window.Stage.Visibility!=Visibility.Visible;tries++)await Task.Delay(50);
    timeline.Value=462783;Require(window.Stage.Visibility==Visibility.Visible&&window.Stage.ViewmodelAssetSequence=="AKFireInferred",
     "GPU failure preserves AK WPF playback");
   }
   finally{window.Close();}
  }
  else gpuBlock="No secondary display available for a nonactivating native GPU window.";
  var wpfExport=Path.Combine(root,"wpf-export");await ReplaySequenceExport.RunAsync(clip,wpfExport,1);
  using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(wpfExport,"proof.json"))))
  {var frames=proof.RootElement.GetProperty("Frames").EnumerateArray().ToArray();Require(frames.Length==199&&frames.All(f=>clip.SegmentAt(f.GetProperty("ReplayTimeMs").GetInt64()) is not null)&&frames[^1].GetProperty("ReplayTimeMs").GetInt64()==1006827,
   "Complete WPF export contains 199 strict in-window frames");}
  File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,SourceReplaySha256=ProjectSession.Hash(replay),ClipSha256=ProjectSession.Hash(Path.Combine(AppContext.BaseDirectory,"playback-data","owned-replay-clip.json")),AkPoseSha256=ProjectSession.Hash(Path.Combine(AppContext.BaseDirectory,"playback-data","ak-camera-poses.bin")),SupportedSegments=clip.SupportedSegments,TotalSupportedDurationMs=175242,AkDurationMs=67176,MotionSamples=clip.SampleCount,AkSamples=8589,AkMovingSamples=8186,AkShots=10,BasePistolIntervals=new[]{new ReplaySegment(667211,695527),new ReplaySegment(859826,870500)},CosmeticIdentityVerified=false,ReplayBonePoses=false,NativeImages=nativeImages,GpuBlock=gpuBlock},new JsonSerializerOptions{WriteIndented=true}));
 }
}
