using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace ValorantMvm;
static class ReplaySequenceExport
{
 public static async Task RunAsync(ReplayClip clip,string directory,int fps=24,Action<int,int>? progress=null,CancellationToken cancellation=default)
 {
  if(fps<1||fps>60)throw new InvalidDataException("Replay export frame rate must be 1-60 FPS.");if(Directory.Exists(directory)||File.Exists(directory))throw new IOException("Replay export output must be new.");
  cancellation.ThrowIfCancellationRequested();var scene=await ReplayViewerLauncher.LoadSceneAsync(clip);cancellation.ThrowIfCancellationRequested();
  var stage=new NativeStage(clip.CameraEnvelope(),scene,true);var bitmap=new RenderTargetBitmap(1280,720,96,96,PixelFormats.Pbgra32);var frames=new List<object>();var count=(int)Math.Ceiling((clip.EndMs-clip.StartMs)*fps/1000d)+1;Directory.CreateDirectory(directory);
  for(var i=0;i<count;i++)
  {
   cancellation.ThrowIfCancellationRequested();var time=Math.Min(clip.EndMs,clip.StartMs+(long)Math.Round(i*1000d/fps));var frame=clip.Seek(time);stage.SetReplayFrame(frame);stage.RenderCleanFrame(bitmap);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));var path=Path.Combine(directory,$"frame-{i:0000}.png");NativeStage.WriteAtomicFile(path,encoder.Save);frames.Add(new{Index=i,ReplayTimeMs=time,State=frame,Viewmodel=new{AssetFrame=stage.ViewmodelAssetFrame,Sequence=stage.ViewmodelAssetSequence,FireActive=stage.ViewmodelFireActive,BaseSelectionInferred=!stage.ViewmodelFireActive,LocomotionAdded=stage.ViewmodelAssetSequence?.Contains("WalkAdd")==true,AdditivePhaseInferred=!stage.ViewmodelFireActive,NativeBlendWeightVerified=false,ReloadEnabled=false,BlendPolicy="Direct source-additive selection on explicit Compact base; native blend mapping unavailable",PhaseReconstructed=true,RecordedBoneMotion=false},Sha256=ProjectSession.Hash(path)});progress?.Invoke(i+1,count);await Dispatcher.Yield(DispatcherPriority.Background);
  }
  cancellation.ThrowIfCancellationRequested();NativeStage.WriteAtomicFile(Path.Combine(directory,"proof.json"),stream=>JsonSerializer.Serialize(stream,new{Complete=true,CompleteReplay=false,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,SourceClipSha256=ReplayClip.ExpectedClipSha256,SceneSha256=ReplayClip.ExpectedSceneSha256,Provenance="Recorded owned-replay movement and ammo/bolt state in a partial static map; approximate first-person camera; recovered source-bound Compact idle/walk/crouch-walk additives with inferred direct selection and phase; recovered firing asset poses with reconstructed event timing; stone base-layer proxy with linear-space tint; reload unavailable",ScopeNote=clip.ScopeNote,ReplayStartMs=clip.StartMs,ReplayEndMs=clip.EndMs,MotionSamples=clip.SampleCount,Width=1280,Height=720,Fps=fps,Overlays=false,Frames=frames},new JsonSerializerOptions{WriteIndented=true}));
 }
}
