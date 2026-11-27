using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace ValorantMvm;
// What a campath export's renderFrame draws and where its per-frame world state comes from. renderFrame is opaque to the export,
// so proof.json records these exactly as the caller declares them (integration: the match data identity, the scene the GPU renderer
// drew and any raster overlay). Nothing is filled in on the caller's behalf: Default declares neither renderer nor world, and an
// undeclared scene stays null.
public sealed record CampathRenderInfo(string Renderer,string WorldSource,string? WorldSourceSha256=null,IReadOnlyList<string>? OverlayLayers=null,
 bool FirstPersonWeapon=false,string? CameraTakeSha256=null,string? SceneSha256=null)
{
 public static CampathRenderInfo Default{get;}=new("caller_supplied_renderer_undeclared","caller_supplied_world_state_undeclared");
 // Optional studio provenance supplied by the same caller that samples the objects and keys in renderFrame.
 internal IReadOnlyList<SceneObject>? SceneObjects{get;init;}
 internal IReadOnlyList<SceneKeyTrack>? SceneKeys{get;init;}
 [System.Text.Json.Serialization.JsonIgnore] internal Func<int,long,string,BoneCameraFrame?>? BoneFrameAt {get;init;}
 internal static bool Sha256(string? v)=>v is {Length:64}&&v.All(c=>c is >='0' and <='9' or >='a' and <='f');
 static bool Hex(string? v)=>v is null||Sha256(v);
 internal void Validate()
 {
  if(string.IsNullOrWhiteSpace(Renderer)||string.IsNullOrWhiteSpace(WorldSource)||!Hex(WorldSourceSha256)||!Hex(CameraTakeSha256)||!Hex(SceneSha256)||OverlayLayers?.Any(string.IsNullOrWhiteSpace)==true)
   throw new InvalidDataException("Campath render provenance needs a renderer, a world source and lowercase SHA-256 identities.");
 }
}
static class ReplaySequenceExport
{
 internal static long[] FrameTimes(ReplayClip clip,int fps)
 {
  if(fps<1||fps>60)throw new InvalidDataException("Replay export frame rate must be 1-60 FPS.");
  return clip.SupportedSegments.SelectMany(segment=>segment.StartMs==segment.EndMs?[segment.StartMs]:CampathFrameTimes(segment.StartMs,segment.EndMs,fps)).ToArray();
 }
 public static async Task RunAsync(ReplayClip clip,string directory,int fps=24,Action<int,int>? progress=null,CancellationToken cancellation=default)
 {
  if(fps<1||fps>60)throw new InvalidDataException("Replay export frame rate must be 1-60 FPS.");if(Directory.Exists(directory)||File.Exists(directory))throw new IOException("Replay export output must be new.");
  cancellation.ThrowIfCancellationRequested();var scene=await ReplayViewerLauncher.LoadSceneAsync(clip);cancellation.ThrowIfCancellationRequested();
  var stage=new NativeStage(clip.CameraEnvelope(),scene,true);var bitmap=new RenderTargetBitmap(1280,720,96,96,PixelFormats.Pbgra32);
  await RunCoreAsync(clip,directory,fps,stage,"wpf_clean_frame",(frame,token)=>{stage.RenderCleanFrame(bitmap);return Task.FromResult<BitmapSource>(bitmap);},progress,cancellation);
 }
 public static async Task RunGpuAsync(ReplayClip clip,GpuReplayViewport viewport,string directory,int fps=24,Action<int,int>? progress=null,CancellationToken cancellation=default,ReplaySegment? only=null)
 {
  if(!viewport.ProfileGpuViewmodel)throw new InvalidOperationException("GL replay export requires the GPU viewmodel preview.");
  var stage=new NativeStage(clip.CameraEnvelope(),viewport.SourceScene,true);
  viewport.BeginExposureSequence(1d/Math.Max(1,fps));try{await RunCoreAsync(clip,directory,fps,stage,"opengl_preview_renderer_offscreen",async(frame,token)=>
  {
   int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;var pixels=await viewport.CaptureExportFrameAsync(frame,w,h,token);
   return BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
  },progress,cancellation,only);}finally{viewport.EndExposureSequence();}
 }
 public static async Task RunGpuCinematicAsync(ReplayClip clip,GpuReplayViewport viewport,CameraShot source,string takePath,
  string directory,int fps=24,Action<int,int>? progress=null,CancellationToken cancellation=default)
 {
  if(!viewport.ProfileGpuViewmodel)throw new InvalidOperationException("A live native GPU preview is required for camera take export.");
  if(fps<1||fps>60)throw new InvalidDataException("Camera take frame rate must be 1-60 FPS.");
  if(Directory.Exists(directory)||File.Exists(directory))throw new IOException("Camera take output must be new.");
  var shot=CameraMath.CopyShot(source);var start=shot.Keys[0].TimeMs;var end=shot.Keys[^1].TimeMs;
  var sourceWindow=clip.SegmentAt(start);
  if(sourceWindow is null||clip.SegmentAt(end)!=sourceWindow||end-start>10_000)
   throw new InvalidDataException("Camera take must remain in one validated replay window for at most ten seconds.");
  cancellation.ThrowIfCancellationRequested();var times=CampathFrameTimes(start,end,fps);var count=times.Length;
  var previousFrame=viewport.CurrentFrame;int width=RenderSettings.ExportWidth,height=RenderSettings.ExportHeight;viewport.BeginExposureSequence(1d/fps);
  try
  {
  var frames=new List<object>();Directory.CreateDirectory(directory);
  for(var index=0;index<count;index++)
  {
   cancellation.ThrowIfCancellationRequested();var time=times[index];
   var pose=CameraMath.Sample(shot,time);var recorded=clip.Seek(time);var frame=recorded with{Camera=pose};
   var pixels=await viewport.CaptureExportFrameAsync(frame,width,height,cancellation,includeFirstPersonOverlay:false);cancellation.ThrowIfCancellationRequested();
   var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
   var file=Path.Combine(directory,$"frame-{index:0000}.png");NativeStage.WriteAtomicFile(file,encoder.Save);
   frames.Add(new{Index=index,ReplayTimeMs=time,SourceWindow=sourceWindow,RecordedEquipment=recorded.Equipment,
    RecordedMagazine=recorded.Magazine,RecordedCamera=recorded.Camera,AuthoredCamera=pose,
    FirstPersonOverlay=false,ViewmodelSequence=(string?)null,Sha256=ProjectSession.Hash(file)});
   progress?.Invoke(index+1,count);await Dispatcher.Yield(DispatcherPriority.Background);
  }
  cancellation.ThrowIfCancellationRequested();NativeStage.WriteAtomicFile(Path.Combine(directory,"proof.json"),stream=>JsonSerializer.Serialize(stream,new{
   Complete=true,Kind="exported_authored_camera_motion_over_owned_replay",LiveCapture=false,
   Renderer="opengl_preview_renderer_offscreen",SourceReplaySha256=ReplayClip.ExpectedReplaySha256,
   SourceClipSha256=ReplayClip.ExpectedClipSha256,SceneSha256=ReplayClip.ExpectedSceneSha256,
   CameraTakeSha256=ProjectSession.Hash(takePath),SourceWindow=sourceWindow,Shot=shot,Fps=fps,
   Width=width,Height=height,Shading=RenderSettings.PathTraced?$"path_traced_{RenderSettings.Samples}spp_denoised":"raster",Overlays=false,FirstPersonOverlay=false,CameraMode="independent_authored",
   ReplayBoneMotion=false,CosmeticIdentityVerified=false,Frames=frames
  },new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{viewport.EndExposureSequence();if(previousFrame is not null)viewport.SetReplayFrame(previousFrame);}
 }
 // Whole-match campath frames (Dolly pass): the fps grid start+round(i*1000/fps) below the last key, then the last key itself, so
 // times are strictly increasing for any span. Replay windows and native/take exports share this endpoint policy.
 internal static long[] CampathFrameTimes(long start,long end,int fps)
 {
  if(fps<1||fps>60)throw new InvalidDataException("Campath frame rate must be 1-60 FPS.");if(start<0||end<=start)throw new InvalidDataException("A campath render needs two keys at different times.");
  if((end-start)*(double)fps/1000>1_000_000)throw new InvalidDataException("A campath render is limited to 1,000,000 frames.");
  var times=new List<long>();for(var i=0;;i++){var t=start+(long)Math.Round(i*1000d/fps);if(t>=end)break;times.Add(t);}times.Add(end);return times.ToArray();
 }
 // The caller supplies the world state (any match time) and the renderer; this layer only swaps in the authored camera, writes
 // each PNG atomically and hashes it. Cancellation keeps committed frames and never writes the completion proof.
 public static async Task RunCampathAsync(CameraShot source,Func<long,ReplayFrame> worldAt,Func<ReplayFrame,Task<byte[]>> renderFrame,string directory,
  int fps,int width,int height,CampathRenderInfo info,Action<int,int>? progress=null,CancellationToken cancellation=default)
 {
  ArgumentNullException.ThrowIfNull(info);info.Validate();if(Directory.Exists(directory)||File.Exists(directory))throw new IOException("Campath output must be new.");
  if(width<16||height<16||width>8192||height>8192)throw new InvalidDataException("Campath render size is unsupported.");
  var shot=CameraMath.CopyShot(source);if(shot.Keys.Count<2)throw new InvalidDataException("Add at least two keys to this campath before rendering.");
  CameraMath.ValidateDraft(shot,86_400_000);if(!CampathRenderInfo.Sha256(shot.DemoId))throw new InvalidDataException("A campath render needs the replay's lowercase SHA-256 identity.");var times=CampathFrameTimes(shot.Keys[0].TimeMs,shot.Keys[^1].TimeMs,fps);
  var digits=Math.Max(4,(times.Length-1).ToString(System.Globalization.CultureInfo.InvariantCulture).Length);var pattern="frame-"+new string('0',digits);
  var boneFrameAt=info.BoneFrameAt??(shot.BoneAttachment is null?null:BoneCameraPath.CaptureProvider(shot.BoneAttachment));
  cancellation.ThrowIfCancellationRequested();Directory.CreateDirectory(directory);var frames=new List<object>();
  for(var index=0;index<times.Length;index++)
  {
   cancellation.ThrowIfCancellationRequested();var time=times[index];var world=worldAt(time);var pose=BoneCameraPath.Sample(shot,time,world.Camera,boneFrameAt,out var attached);var frame=world with{Camera=pose};
   var pixels=await renderFrame(frame);cancellation.ThrowIfCancellationRequested();
   if(pixels is null||pixels.Length!=width*height*4)throw new InvalidDataException($"The renderer returned {pixels?.Length??0} bytes; {width}x{height} BGRA needs {width*height*4}.");
   var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
   var file=Path.Combine(directory,"frame-"+index.ToString(new string('0',digits),System.Globalization.CultureInfo.InvariantCulture)+".png");NativeStage.WriteAtomicFile(file,encoder.Save);
   frames.Add(new{Index=index,ReplayTimeMs=time,AuthoredCamera=pose,WorldTimeMs=world.TimeMs,WorldEvidence=world.MotionEvidence,Equipment=world.Equipment,BoneCameraResolved=shot.BoneAttachment is null?(bool?)null:attached,Sha256=ProjectSession.Hash(file)});
   progress?.Invoke(index+1,times.Length);await Dispatcher.Yield(DispatcherPriority.Background);
  }
  cancellation.ThrowIfCancellationRequested();SceneObjectProof.Write(Path.Combine(directory,"proof.json"),new{
   Complete=true,Kind="exported_authored_campath_over_owned_replay",LiveCapture=false,Renderer=info.Renderer,SourceReplaySha256=shot.DemoId,
   SceneSha256=info.SceneSha256,WorldSource=info.WorldSource,WorldSourceSha256=info.WorldSourceSha256,
   CameraTakeSha256=info.CameraTakeSha256,ShotId=shot.Id,ShotName=shot.Name,Interpolation=shot.Interpolation.ToString(),
   Shot=shot,StartMs=times[0],EndMs=times[^1],Fps=fps,Width=width,Height=height,FrameCount=times.Length,FramePattern=pattern+".png",
   Shading=RenderSettings.PathTraced?$"path_traced_{RenderSettings.Samples}spp_denoised":"raster",Overlays=info.OverlayLayers is {Count:>0},OverlayLayers=info.OverlayLayers??[],
   FirstPersonOverlay=info.FirstPersonWeapon,CameraMode=shot.BoneAttachment is null?"independent_authored":"bone_attached_authored",ProvenanceDeclaredByCaller=true,
   ReplayBoneMotion=false,CosmeticIdentityVerified=false,WorldState="Supplied per frame by WorldSource; each frame's WorldEvidence says whether its state (Equipment included) is recorded, held or inferred",Frames=frames
  },info.SceneObjects,info.SceneKeys);
 }
 static async Task RunCoreAsync(ReplayClip clip,string directory,int fps,NativeStage stage,string renderer,Func<ReplayFrame,CancellationToken,Task<BitmapSource>> render,Action<int,int>? progress,CancellationToken cancellation,ReplaySegment? only=null)
 {
  if(fps<1||fps>60)throw new InvalidDataException("Replay export frame rate must be 1-60 FPS.");if(Directory.Exists(directory)||File.Exists(directory))throw new IOException("Replay export output must be new.");
  cancellation.ThrowIfCancellationRequested();var frames=new List<object>();
  var times=FrameTimes(clip,fps).Where(t=>only is null||t>=only.StartMs&&t<=only.EndMs).ToArray();// Studio renders one replay window at a time
  var count=times.Length;Directory.CreateDirectory(directory);
  for(var i=0;i<count;i++)
  {
   cancellation.ThrowIfCancellationRequested();var time=times[i];var frame=clip.Seek(time);stage.SetReplayFrame(frame);var image=await render(frame,cancellation);cancellation.ThrowIfCancellationRequested();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));var path=Path.Combine(directory,$"frame-{i:0000}.png");NativeStage.WriteAtomicFile(path,encoder.Save);var selection=ReconstructionRules.ForRule(frame.AnimationRule);frames.Add(new{Index=i,ReplayTimeMs=time,SupportedSegment=clip.SegmentAt(time),State=frame,Viewmodel=new{AssetFrame=stage.ViewmodelAssetFrame,Sequence=stage.ViewmodelAssetSequence,SourceAsset=selection?.Asset??stage.ViewmodelAssetSequence,CosmeticNote=selection?.CosmeticNote??(clip.IsReconstructed?"Base Compact mesh; Rogue cosmetic mismatch":frame.Equipment.StartsWith("AK",StringComparison.Ordinal)?"AK S0 source mesh; replay cosmetic identity unverified":frame.Equipment.StartsWith("BasePistol",StringComparison.Ordinal)?"BasePistol S0 source mesh; replay cosmetic identity unverified":frame.Equipment.Contains("cosmetic unverified",StringComparison.Ordinal)?"Compact class source mesh; replay cosmetic identity unverified":""),PhaseRule=frame.AnimationRule,PhaseConfidence=frame.AnimationConfidence,FireActive=stage.ViewmodelFireActive,BaseSelectionInferred=!stage.ViewmodelFireActive,LocomotionAdded=stage.ViewmodelAssetSequence?.Contains("WalkAdd")==true,AdditivePhaseInferred=!stage.ViewmodelFireActive,NativeBlendWeightVerified=false,ReloadEnabled=clip.IsReconstructed,BlendPolicy=clip.IsReconstructed?"Authored source poses mapped linearly to observed effect windows; runtime montage phase/rate unknown":"Class-specific source pose selection from recorded movement; native phase and blend mapping unavailable",PhaseReconstructed=true,RecordedBoneMotion=false},Sha256=ProjectSession.Hash(path)});progress?.Invoke(i+1,count);await Dispatcher.Yield(DispatcherPriority.Background);
  }
  cancellation.ThrowIfCancellationRequested();NativeStage.WriteAtomicFile(Path.Combine(directory,"proof.json"),stream=>JsonSerializer.Serialize(stream,new{Complete=true,CompleteReplay=false,Mode=clip.IsReconstructed?"reconstructed_animation_preview":"strict_segmented",Renderer=renderer,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,SourceClipSha256=clip.IsReconstructed?ReplayClip.ExpectedReconstructedClipSha256:ReplayClip.ExpectedClipSha256,SceneSha256=ReplayClip.ExpectedSceneSha256,SourcePoseSha256=clip.IsReconstructed?ReconstructionAnimation.ExpectedPoseSha256:null,Provenance=clip.IsReconstructed?"Observed owned-replay actor movement and state across 46.927-80.987 s; recorded Oni2 and Rogue effect identities; source-derived candidate pose frames with inferred time normalization; recovered Oni2 v3 sword and Rogue Lv3 geometry/albedo only in source effect windows; other Compact states use base fallback; eye/glass/VFX shading approximate; no replay bone pose, montage phase/rate or exact effect-260 start":"Recorded actor movement, class-gated Compact, BasePistol and AK equipment, ammo and 19 class-scoped shots in sixteen effect-bounded windows. The early AK movement discontinuity and equipment/effect gaps are omitted. Class-specific first-person meshes and source poses use inferred phase; weapon cosmetic identity unverified. Approximate eye offset, material and lighting; no replay bone pose.",ScopeNote=clip.ScopeNote,ReplayStartMs=clip.StartMs,ReplayEndMs=clip.EndMs,SupportedSegments=clip.SupportedSegments,MotionSamples=clip.SampleCount,Width=1280,Height=720,Fps=fps,Overlays=false,Frames=frames},new JsonSerializerOptions{WriteIndented=true}));
 }
}
