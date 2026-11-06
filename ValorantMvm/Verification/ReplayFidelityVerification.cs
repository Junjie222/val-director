using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
static class ReplayFidelityVerification
{
 static byte[] Pixels(BitmapSource b){var p=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(p,b.PixelWidth*4,0);return p;}
 static void Save(BitmapSource image,string path){var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write);png.Save(stream);}
 static void Click(NativeStageWindow w,string name)=>((Button)w.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 public static async Task RunAsync(string replay,string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Fidelity verification output must be new.");Directory.CreateDirectory(root);
  var checks=new List<string>();void Check(bool ok,string name){if(!ok)throw new Exception("Failed: "+name);checks.Add(name);}
  var clip=await ReplayClip.OpenReplayAsync(replay);var window=await ReplayViewerLauncher.CreateAsync(replay);
  try
  {
   var camera=clip.Seek(50834).Camera;
   window.Stage.SetReplayFrame(clip.Seek(50850) with{Camera=camera,BoltPresent=false});var a=Pixels(window.Stage.RenderCleanFrame(1280,720));
   window.Stage.SetReplayFrame(clip.Seek(50936) with{Camera=camera,BoltPresent=false});var b=Pixels(window.Stage.RenderCleanFrame(1280,720));
   Check(!a.SequenceEqual(b),"Recovered firing sequence changes first-person mesh pixels with camera and bolt visibility held fixed");
   foreach(var sample in new (long Time,int Frame,bool Active)[]{(50840L,0,false),(50841L,0,true),(50937L,6,true),(51190L,21,true),(51191L,0,false)})
   {window.Stage.SetReplayFrame(clip.Seek(sample.Time) with{Camera=camera,BoltPresent=false});Check(window.Stage.ViewmodelAssetFrame==sample.Frame&&window.Stage.ViewmodelFireActive==sample.Active,"Asset frame/phase boundary at "+sample.Time);}
   window.Stage.SetReplayFrame(clip.Seek(50850) with{Camera=camera,BoltPresent=false});window.Stage.SetReplayFrame(clip.Seek(51190) with{Camera=camera,BoltPresent=false});window.Stage.SetReplayFrame(clip.Seek(48005) with{Camera=camera,BoltPresent=false});window.Stage.SetReplayFrame(clip.Seek(50936) with{Camera=camera,BoltPresent=false});
   Check(b.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(1280,720))),"Backward and random seeks reconstruct byte-identical animated pixels");
   window.Stage.SetReplayFrame(clip.Seek(50840) with{Camera=camera,BoltPresent=false});var resting=Pixels(window.Stage.RenderCleanFrame(640,360));window.Stage.SetReplayFrame(clip.Seek(51191) with{Camera=camera,BoltPresent=false});Check(resting.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(640,360))),"Before and after firing return deterministically to the bound idle-base fallback");
   var slider=(Slider)window.FindName("SceneTimeline");slider.Value=50900;Click(window,"PlayPath");await Task.Delay(100);Click(window,"PausePath");var paused=window.Stage.TimeMs;var pausedFrame=window.Stage.ViewmodelAssetFrame;var pausedPixels=Pixels(window.Stage.RenderCleanFrame(640,360));await Task.Delay(90);
   Check(!window.IsPlaying&&window.Stage.TimeMs==paused&&window.Stage.ViewmodelAssetFrame==pausedFrame&&pausedPixels.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(640,360))),"Pause holds both replay state and animation pixels");Click(window,"PlayPath");await Task.Delay(90);Click(window,"PausePath");Check(window.Stage.TimeMs>paused,"Resume advances animation on the same replay clock");
   slider.Value=50937;var repeated=await ReplayViewerLauncher.CreateAsync(replay);try{((Slider)repeated.FindName("SceneTimeline")).Value=50937;Check(window.CurrentReplayFrame==repeated.CurrentReplayFrame&&window.Stage.ViewmodelAssetFrame==repeated.Stage.ViewmodelAssetFrame&&Pixels(window.Stage.RenderCleanFrame(640,360)).SequenceEqual(Pixels(repeated.Stage.RenderCleanFrame(640,360))),"Repeated load and seek reproduce replay/animation pixels");}finally{repeated.Close();}
   // Original milestone scene: a local provenance copy (MVM_REPLAY_FIDELITY_BEFORE_SCENE, else release/ under the working folder); comparisons never overwrite it.
   var beforePath=Environment.GetEnvironmentVariable("MVM_REPLAY_FIDELITY_BEFORE_SCENE")??Path.GetFullPath(Path.Combine("release","replay-playback-20261015","playback-data","B Site Replay Slice.glb"));
   var oldScene=GltfScene.Load(beforePath,100);Check(oldScene.SourceSha256=="49373e686dfa7466a2df1e1d45c1be80825c77d7539d0730d0c02bafb2d2097b","Before comparison reads the preserved delivered playback scene");
   var beforeStage=new NativeStage(clip.CameraEnvelope(),oldScene,true);var proxyScene=GltfScene.Load(clip.ScenePath,100);var proxyStage=new NativeStage(clip.CameraEnvelope(),proxyScene,true);var fixedFrame=clip.Seek(50834);beforeStage.SetReplayFrame(fixedFrame);proxyStage.SetReplayFrame(fixedFrame);
   Check(!Pixels(beforeStage.RenderCleanFrame(1280,720)).SequenceEqual(Pixels(proxyStage.RenderCleanFrame(1280,720))),"Recovered stone binding changes actual pixels with camera and static pose identical");Save(beforeStage.RenderCleanFrame(1280,720),Path.Combine(root,"material-before-50834.png"));Save(proxyStage.RenderCleanFrame(1280,720),Path.Combine(root,"material-proxy-50834.png"));
   var comparisons=new List<object>();foreach(var time in new[]{50834L,50937L,51000L,51192L}){var frame=clip.Seek(time);beforeStage.SetReplayFrame(frame);window.Stage.SetReplayFrame(frame);var before=Path.Combine(root,$"before-{time}.png");var after=Path.Combine(root,$"after-{time}.png");Save(beforeStage.RenderCleanFrame(1280,720),before);Save(window.Stage.RenderCleanFrame(1280,720),after);comparisons.Add(new{ReplayTimeMs=time,BeforeSha256=ProjectSession.Hash(before),AfterSha256=ProjectSession.Hash(after),AfterAssetFrame=window.Stage.ViewmodelAssetFrame,PhaseReconstructed=true,RecordedBoneMotion=false});}
   var changed=Path.Combine(root,"synthetic-mutated-animation.bin");var bytes=File.ReadAllBytes(clip.AnimationDataPath);bytes[0]^=1;File.WriteAllBytes(changed,bytes);var refused=false;try{ViewmodelAnimation.Load(changed,proxyScene,clip.ShotTimeMs);}catch(InvalidDataException){refused=true;}Check(refused,"Changed animation bytes are refused before decode");
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,CameraAndBoltHeldFixed=true,AssetAnimationChangesActualPixels=true,AssetFrames=22,AssetDurationMs=350,ShotTimeMs=50841,PhaseReconstructed=true,RecordedBoneMotion=false,MaterialProxy=true,NativeLightingParity=false,Comparisons=comparisons,CompleteReplay=false},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
