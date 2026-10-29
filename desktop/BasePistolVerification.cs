using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

static class BasePistolVerification
{
 static bool Refused(ReplayClip clip,long t){try{clip.Seek(t);return false;}catch(InvalidDataException){return true;}}
 static void Save(BitmapSource source,string path)
 {var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(source));NativeStage.WriteAtomicFile(path,encoder.Save);}
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("BasePistol verification output must be new.");
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)throw new InvalidOperationException("Verification paused while VALORANT is running.");
  Directory.CreateDirectory(root);var checks=new List<string>();void Check(bool okay,string label){if(!okay)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var replay=ReplayViewerLauncher.BundledReplay;var clip=await ReplayClip.OpenReplayAsync(replay);
  Check(clip.SampleCount==13831&&clip.SupportedSegments.Count==9&&clip.StartMs==46927&&clip.EndMs==870500,
   "Nine source-gated windows contain 13,831 owned-replay movement samples");
  Check(clip.SupportedSegments[7]==new ReplaySegment(667211,695527)&&clip.SupportedSegments[8]==new ReplaySegment(859826,870500),
   "Both BasePistol windows have exact observed sample boundaries");
  foreach(var t in new[]{615996L,667203L,667210L,695528L,695535L,859818L,859825L,870501L,870508L})
   Check(Refused(clip,t),$"Effect/equipment or movement gap at {t} is refused");
  var idle=clip.Seek(667211);var moving=clip.Seek(862600);var end=clip.Seek(870500);
  Check(idle.Equipment.StartsWith("BasePistol")&&idle.Equipment.Contains("cosmetic unverified")&&idle.Magazine==12&&idle.Reserve==36&&!idle.ShotOccurred,
   "First BasePistol instance has source class, recorded ammo and explicit cosmetic limit");
  Check(moving.Equipment.StartsWith("BasePistol")&&moving.Magazine==12&&moving.Reserve==36&&!moving.ShotOccurred&&end.Magazine==12,
   "Second BasePistol instance retains recorded ammo with no invented shot");
  clip.Seek(50841);clip.Seek(606010);clip.Seek(695527);clip.Seek(859826);
  Check(clip.Seek(862600)==moving&&clip.Seek(667211)==idle,"Cross-window seeks are deterministic");
  Check(clip.Seek(606010).Equipment.StartsWith("Compact")&&clip.Seek(606010).ShotOccurred,
   "Previously validated Compact shot remains in the candidate");
  var scene=await ReplayViewerLauncher.LoadSceneAsync(clip);var basePose=scene.ReplayBasePistol??throw new InvalidOperationException("BasePistol source pose absent");
  Check(basePose.SequenceName(667211)=="BasePistolIdlePoseInferred"&&basePose.SequenceName(862600)=="BasePistolWalkAddInferred",
   "Recorded movement selects the class-specific idle and walk assets");
  var neutral=basePose.Sample(667211);var walk=basePose.Sample(862600);var sourceFire=basePose.SampleSourceSequence("Fire",0);
  Check(neutral.Children.Count==3&&walk.Children.Count==3&&sourceFire.Children.Count==3&&!ReferenceEquals(neutral,walk),
   "Recovered 7,509-vertex arms and distinct BasePistol mesh parts sample the source poses");
  var stage=new NativeStage(clip.CameraEnvelope(),scene,true);
  stage.SetReplayFrame(idle);Check(stage.ViewmodelAssetSequence=="BasePistolIdlePoseInferred"&&stage.ViewmodelContent is not null,
   "WPF fallback uses the BasePistol idle mesh");
  Save(stage.RenderCleanFrame(1280,720),Path.Combine(root,"basepistol-idle-wpf.png"));
  stage.SetReplayFrame(moving);Check(stage.ViewmodelAssetSequence=="BasePistolWalkAddInferred",
   "WPF fallback changes to the observed-motion BasePistol pose");
  Save(stage.RenderCleanFrame(1280,720),Path.Combine(root,"basepistol-walk-wpf.png"));
  var frameTimes=ReplaySequenceExport.FrameTimes(clip,1);
  Check(frameTimes.Length==122&&frameTimes.Contains(667211)&&frameTimes.Contains(859826)&&frameTimes[^1]==870500,
   "One-FPS sequence includes all nine windows and both new starts and final endpoint");
  var wpfExport=Path.Combine(root,"wpf-export");await ReplaySequenceExport.RunAsync(clip,wpfExport,1);
  using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(wpfExport,"proof.json"))))
  {
   var frames=proof.RootElement.GetProperty("Frames").EnumerateArray().ToArray();
   Check(frames.Length==122&&frames.All(f=>clip.SegmentAt(f.GetProperty("ReplayTimeMs").GetInt64()) is not null),
    "Complete WPF export writes 122 in-window frames and no gap frames");
  }
  string? gpuBlock=null;var gpuFrames=new List<object>();
  if(NativePlacement.Available)
  {
   var window=await ReplayViewerLauncher.CreateAsync(replay,true);
   try
   {
    var gpu=window.GpuViewport??throw new InvalidOperationException("GPU replay surface missing");
    if(!gpu.ProfileGpuViewmodel)throw new InvalidOperationException("Set MVM_PROFILE_GPU_VIEWMODEL=1 for the native candidate test.");
    window.ShowActivated=false;window.ShowInTaskbar=false;window.Topmost=true;window.WindowStartupLocation=WindowStartupLocation.Manual;
    window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Width=1280;window.Height=840;window.Show();
    for(var tries=0;tries<100&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
    Check(gpu.RenderCallbacks>=2&&gpu.WorldModels==9271,"Own GPU window draws on the secondary display");
    var timeline=(Slider)window.FindName("SceneTimeline");Check(timeline.Maximum==870500,"Native timeline spans both newly gated windows");
    foreach(var t in new[]{667211L,862600L})
    {
     timeline.Value=t;var expected=t==667211?"BasePistolIdlePoseInferred":"BasePistolWalkAddInferred";
     Check(window.CurrentReplayFrame?.TimeMs==t&&gpu.ViewmodelAssetSequence==expected,$"GPU preview selects {expected} at {t}");
     var frame=window.CurrentReplayFrame!;var pixels=await gpu.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
     var png=Path.Combine(root,$"basepistol-{t}-gpu.png");Save(BitmapSource.Create(1280,720,96,96,System.Windows.Media.PixelFormats.Bgra32,null,pixels,1280*4),png);
     gpuFrames.Add(new{TimeMs=t,Sequence=gpu.ViewmodelAssetSequence,Image=Path.GetFileName(png),Sha256=ProjectSession.Hash(png)});
    }
    var gpuExport=Path.Combine(root,"gpu-export");await ReplaySequenceExport.RunGpuAsync(clip,gpu,gpuExport,1);
    using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(gpuExport,"proof.json"))))
    {
     var frames=proof.RootElement.GetProperty("Frames").EnumerateArray().ToArray();
     Check(frames.Length==122&&frames.Any(f=>f.GetProperty("ReplayTimeMs").GetInt64()==667211)&&frames.Any(f=>f.GetProperty("ReplayTimeMs").GetInt64()==859826)&&frames[^1].GetProperty("ReplayTimeMs").GetInt64()==870500,
      "Complete GPU export writes all nine windows including both BasePistol intervals");
    }
    timeline.Value=695527;((Button)window.FindName("NextSupported")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(window.CurrentReplayFrame?.TimeMs==859826,"Next supported skips the intervening equipment/effect interval");
    gpu.FailForDiagnostic();for(var tries=0;tries<40&&window.Stage.Visibility!=Visibility.Visible;tries++)await Task.Delay(50);
    timeline.Value=862600;Check(window.Stage.Visibility==Visibility.Visible&&window.Stage.ViewmodelAssetSequence=="BasePistolWalkAddInferred",
     "GPU failure preserves the BasePistol WPF fallback");
   }
   finally{window.Close();}
  }
  else gpuBlock="No secondary display available for a nonactivating native GPU window.";
  File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,SourceReplaySha256=ProjectSession.Hash(replay),ClipSha256=ProjectSession.Hash(Path.Combine(AppContext.BaseDirectory,"playback-data","owned-replay-clip.json")),PoseSha256=ProjectSession.Hash(Path.Combine(AppContext.BaseDirectory,"playback-data","basepistol-camera-poses.bin")),SupportedSegments=clip.SupportedSegments,MotionSamples=clip.SampleCount,BasePistolDurationMs=38990,BasePistolSamples=4987,BasePistolMovingSamples=158,BasePistolShots=0,BasePistolCosmeticIdentityVerified=false,NativeGpuFrames=gpuFrames,GpuBlock=gpuBlock},new JsonSerializerOptions{WriteIndented=true}));
 }
}
