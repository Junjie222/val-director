using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Native trial: exact replay root and asset identity; presentation pose/facing
// remain inferred. Comparison uses the same camera, time and source scene.
static class SecondActorVerification
{
 static void Require(bool condition,string message){if(!condition)throw new InvalidDataException(message);}
 static void Save(byte[] pixels,string path)
 {
  var bitmap=BitmapSource.Create(1280,720,96,96,PixelFormats.Bgra32,null,pixels,1280*4);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(path,encoder.Save);
 }
 static int ChangedPixels(byte[] a,byte[] b)
 {
  Require(a.Length==b.Length,"Actor comparison dimensions changed.");var count=0;
  for(var i=0;i<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])count++;
  return count;
 }
 static async Task<NativeStageWindow> OpenAsync(bool actor)
 {
  Environment.SetEnvironmentVariable("MVM_SOURCE_ACTOR_968",actor?"1":null);
  var window=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
  window.ShowActivated=false;window.ShowInTaskbar=false;window.Topmost=true;
  window.WindowStartupLocation=WindowStartupLocation.Manual;
  window.Left=NativePlacement.Left;
  window.Top=NativePlacement.Top;
  window.Width=1280;window.Height=840;window.Show();
  var gpu=window.GpuViewport??throw new InvalidOperationException("Native GPU viewport missing.");
  for(var tries=0;tries<120&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  Require(gpu.RenderCallbacks>=2&&gpu.ProfileGpuViewmodel,"Native GPU replay surface did not start.");
  return window;
 }
 public static async Task RunAsync(string output)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Second-player verification output must be new.");
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)
   throw new InvalidOperationException("Native second-player verification paused while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Secondary display required for native actor verification.");
  Directory.CreateDirectory(output);
  var priorActor=Environment.GetEnvironmentVariable("MVM_SOURCE_ACTOR_968");
  var priorGpu=Environment.GetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL");
  var priorStatic=Environment.GetEnvironmentVariable("MVM_ACTOR_STATIC_POSE");
  Environment.SetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL","1");
  try
  {
   var actor=RecordedSecondActor.LoadBundled();
   Require(actor.SampleCount==1469&&actor.Seek(RecordedSecondActor.StartMs-1) is null&&
    actor.Seek(RecordedSecondActor.EndMs+1) is null,"Actor lifecycle window changed.");
   var sample=actor.Seek(462783)??throw new InvalidDataException("Observed actor sample missing.");
   Require(sample.TimeMs==462783&&Math.Abs(sample.NativeRootCm.X-7842.77)<.01&&
    Math.Abs(sample.NativeRootCm.Y-3832.67)<.01&&Math.Abs(sample.NativeRootCm.Z-350.15)<.01,
    "Observed actor root changed.");
   Require(actor.Seek(462784)==sample&&
    actor.Seek(RecordedSecondActor.StartMs)?.TimeMs==RecordedSecondActor.StartMs&&
    actor.Seek(RecordedSecondActor.EndMs)?.TimeMs==RecordedSecondActor.EndMs&&
    actor.Seek(462783)==sample,
    "Second-player deterministic floor seek changed.");
   var root=sample.NativeRootCm;
   // The inspection lens is deliberately authored around the recorded root.
   // Only the actor transform, identity and timing come from the replay.
   var cameras=new[]{
    new CameraPose(root.X+300,root.Y,root.Z+130,-90,0,0,75),
    new CameraPose(root.X,root.Y-300,root.Z+130,0,0,0,75),
    new CameraPose(root.X-300,root.Y,root.Z+130,90,0,0,75)};
   var baseline=new List<byte[]>();
   var without=await OpenAsync(false);
   try
   {
    var timeline=(Slider)without.FindName("SceneTimeline");timeline.Value=462783;
    var source=without.CurrentReplayFrame??throw new InvalidDataException("Source frame missing.");
    foreach(var camera in cameras)
     baseline.Add(await without.GpuViewport!.CaptureExportFrameAsync(source with{Camera=camera},1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20)));
   }
   finally{without.Close();}
   var with=await OpenAsync(true);
   try
   {
    var timeline=(Slider)with.FindName("SceneTimeline");timeline.Value=462783;
    var source=with.CurrentReplayFrame??throw new InvalidDataException("Source frame missing.");
    var gpu=with.GpuViewport??throw new InvalidDataException("Actor GPU viewport missing.");
    var changes=new List<int>();var candidates=new List<byte[]>();
    for(var i=0;i<cameras.Length;i++)
    {
     var pixels=await gpu.CaptureExportFrameAsync(source with{Camera=cameras[i]},1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
     Require(gpu.LastSecondActorModelsDrawn==5&&gpu.LastSecondActorRoot==root,
      "Native renderer did not draw five meshes at the observed source root.");
     candidates.Add(pixels);changes.Add(ChangedPixels(baseline[i],pixels));
    }
    var selected=Enumerable.Range(0,changes.Count).MaxBy(i=>changes[i]);
    Require(changes[selected]>1000,"Recovered actor is not visibly different in any inspection camera.");
    Require(gpu.LastSecondActorPoseIndex==-1,"Stationary inspection incorrectly selected a running pose.");
    Save(baseline[selected],Path.Combine(output,"same-camera-without-actor.png"));
    Save(candidates[selected],Path.Combine(output,"same-camera-with-actor.png"));
    timeline.Value=606010;
    var unrelated=with.CurrentReplayFrame??throw new InvalidDataException("Later source frame missing.");
    await gpu.CaptureExportFrameAsync(unrelated with{Camera=cameras[selected]},1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
    Require(gpu.LastSecondActorModelsDrawn==0&&gpu.LastSecondActorRoot is null,"Actor leaked outside its recorded window.");
    timeline.Value=462783;
    var repeated=with.CurrentReplayFrame??throw new InvalidDataException("Repeated source frame missing.");
    var again=await gpu.CaptureExportFrameAsync(repeated with{Camera=cameras[selected]},1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
    Require(again.SequenceEqual(candidates[selected]),"Out-of-order timeline seek changed native actor pixels.");
    var motionEvidence=new List<object>();var runIndices=new List<int>();
    foreach(var time in new[]{459000,459150})
    {
     var moving=actor.Seek(time)??throw new InvalidDataException("Moving source sample missing.");
     Require(moving.SourceWindowSpeedCmS>300,"Motion comparison sample is not moving in source track.");
     timeline.Value=time;
     var movingFrame=with.CurrentReplayFrame??throw new InvalidDataException("Moving source frame missing.");
     var movingRoot=moving.NativeRootCm;
     var motionCameras=new[]{
      new CameraPose(movingRoot.X+300,movingRoot.Y,movingRoot.Z+130,-90,0,0,75),
      new CameraPose(movingRoot.X,movingRoot.Y-300,movingRoot.Z+130,0,0,0,75),
      new CameraPose(movingRoot.X-300,movingRoot.Y,movingRoot.Z+130,90,0,0,75)};
     byte[]? bestHeld=null,bestAnimated=null;int changed=0,runIndex=-1,bestCamera=-1;
     for(var cameraIndex=0;cameraIndex<motionCameras.Length;cameraIndex++)
     {
      var inspection=motionCameras[cameraIndex];byte[] held;
      try
      {
       Environment.SetEnvironmentVariable("MVM_ACTOR_STATIC_POSE","1");
       held=await gpu.CaptureExportFrameAsync(movingFrame with{Camera=inspection},1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
       Require(gpu.LastSecondActorPoseIndex==-1&&gpu.LastSecondActorRoot==movingRoot,
        "Static comparison shifted the recorded actor root.");
      }
      finally{Environment.SetEnvironmentVariable("MVM_ACTOR_STATIC_POSE",null);}
      var animated=await gpu.CaptureExportFrameAsync(movingFrame with{Camera=inspection},1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
      var selectedIndex=gpu.LastSecondActorPoseIndex;
      Require(selectedIndex>=0&&gpu.LastSecondActorRoot==movingRoot,"Recovered motion pose or recorded root missing.");
      var pixels=ChangedPixels(held,animated);
      if(pixels>changed){changed=pixels;runIndex=selectedIndex;bestCamera=cameraIndex;bestHeld=held;bestAnimated=animated;}
     }
     if(bestHeld is not null&&bestAnimated is not null)
     {
      Save(bestHeld,Path.Combine(output,$"motion-{time}-held-idle.png"));
      Save(bestAnimated,Path.Combine(output,$"motion-{time}-inferred-run.png"));
     }
     Require(changed>500,"Recovered motion pose is not visibly different from held idle at same source root.");
     if(time==459000)
     {
      timeline.Value=462783;timeline.Value=time;
      var repeatedMoving=with.CurrentReplayFrame??throw new InvalidDataException("Repeated moving source frame missing.");
      var repeatedPixels=await gpu.CaptureExportFrameAsync(repeatedMoving with{Camera=motionCameras[bestCamera]},1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
      Require(repeatedPixels.SequenceEqual(bestAnimated!),"Out-of-order moving seek changed native actor pixels.");
     }
     runIndices.Add(runIndex);
     motionEvidence.Add(new{TimeMs=time,SourceSampleMs=moving.TimeMs,SourceRootCm=new[]{movingRoot.X,movingRoot.Y,movingRoot.Z},
      SourceWindowSpeedCmS=moving.SourceWindowSpeedCmS,RunSampleFrame=RecordedSecondActor.RunFrameNumbers[runIndex],
      SameRootChangedPixels=changed,InspectionCameraIndex=bestCamera});
    }
    Require(runIndices.Distinct().Count()==2,"Two moving times selected the same animation pose.");
    await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(15));
    await NativeWindowCapture.SaveAsync(with,Path.Combine(output,"native-second-player-window.png"));
    var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);
    var takePath=Path.Combine(output,"actor-inspection-camera.mvmshot.json");
    var take=ReplayCinematicTake.Create(clip,460000,takePath);
    var firstRoot=(actor.Seek(460000)??throw new InvalidDataException("Actor take start missing.")).NativeRootCm;
    var lastRoot=(actor.Seek(462000)??throw new InvalidDataException("Actor take end missing.")).NativeRootCm;
    take.Capture(460000,new(firstRoot.X+300,firstRoot.Y,firstRoot.Z+130,-90,0,0,75),false);
    take.Capture(462000,new(lastRoot.X+300,lastRoot.Y+40,lastRoot.Z+130,-90,0,0,75),false);
    var cameraExport=Path.Combine(output,"actor-inspection-camera-export");
    var playerFrameBeforeTake=gpu.CurrentFrame;
    await take.ExportToAsync(with,cameraExport,12).WaitAsync(TimeSpan.FromMinutes(3));
    Require(gpu.CurrentFrame==playerFrameBeforeTake,"Authored inspection export changed the player POV preview state.");
    var exported=Directory.GetFiles(cameraExport,"frame-*.png").Order().ToArray();
    Require(exported.Length==25&&exported.All(path=>new FileInfo(path).Length>100000),
     "Authored source-gated actor inspection take did not export 25 native GPU frames.");
    Require(gpu.LastSecondActorModelsDrawn==5,"Actor was not drawn at the camera export endpoint.");
    Require(ProjectSession.Hash(exported[0])!=ProjectSession.Hash(exported[^1]),
     "Authored camera move did not change the native export.");
    Require(ReplayCinematicTake.Load(clip,takePath).Shot.Keys.Count==2,
     "Source-bound actor camera take did not reopen.");
    var movingTakePath=Path.Combine(output,"actor-moving-camera.mvmshot.json");
    var movingTake=ReplayCinematicTake.Create(clip,458900,movingTakePath);
    var movingStart=(actor.Seek(458900)??throw new InvalidDataException("Moving take start root missing.")).NativeRootCm;
    var movingEnd=(actor.Seek(459500)??throw new InvalidDataException("Moving take end root missing.")).NativeRootCm;
    // Keep the inspection lens fixed across the recorded moving-to-still
    // interval. Following the actor through this narrow map corridor put the
    // previous authored camera inside nearby wall geometry.
    var movingLens=new CameraPose((movingStart.X+movingEnd.X)/2,(movingStart.Y+movingEnd.Y)/2-330,
     movingStart.Z+130,0,0,0,105);
    movingTake.Capture(458900,movingLens,false);
    movingTake.Capture(460900,movingLens,false);
    var movingExport=Path.Combine(output,"actor-moving-camera-export");
    playerFrameBeforeTake=gpu.CurrentFrame;
    await movingTake.ExportToAsync(with,movingExport,20).WaitAsync(TimeSpan.FromMinutes(3));
    Require(gpu.CurrentFrame==playerFrameBeforeTake,"Moving authored export changed the player POV preview state.");
    var movingFrames=Directory.GetFiles(movingExport,"frame-*.png").Order().ToArray();
    Require(movingFrames.Length==41&&movingFrames.All(path=>new FileInfo(path).Length>100000),
     "Source-bound moving-to-still actor take did not export 41 native GPU frames.");
    Require(ReplayCinematicTake.Load(clip,movingTakePath).Shot.Keys.Count==2,
     "Source-bound moving actor take did not reopen.");
    File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
     Passed=true,ActorGuid=RecordedSecondActor.Guid,ActorClass="/Game/Characters/Smonk/Smonk_PC",
     SourceReplaySha256=ReplayClip.ExpectedReplaySha256,TrackSha256=RecordedSecondActor.TrackSha256,
     RecoveredStaticModelSha256=RecordedSecondActor.ModelSha256,SourceTimeMs=462783,
     SourceRootCm=new[]{root.X,root.Y,root.Z},SourceSamples=actor.SampleCount,
     InspectionCamera=cameras[selected],ChangedPixels=changes[selected],AllCandidateChangedPixels=changes,
     DrawnMeshLeaves=gpu.LastSecondActorModelsDrawn,
     DeterministicSeek=true,MotionSeekDeterministic=true,AbsentOutsideSourceWindow=true,
     CameraTake=takePath,CameraTakeSha256=ProjectSession.Hash(takePath),ExportedCameraFrames=exported.Length,
     MovingCameraTake=movingTakePath,MovingCameraTakeSha256=ProjectSession.Hash(movingTakePath),
     ExportedMovingToStillFrames=movingFrames.Length,
     FirstCameraFrameSha256=ProjectSession.Hash(exported[0]),LastCameraFrameSha256=ProjectSession.Hash(exported[^1]),
     MotionEvidence=motionEvidence,MotionPoseIndices=runIndices,
     PoseLimit="Recovered Core RunN lower-body samples chosen by source root speed only before 460000 ms; the stationary 460000-462000 ms inspection remains held Core idle. Replay clip selection/phase, body yaw, facial/cloth motion and exact cosmetic/game shader are unverified.",
     NativeCapture="native-second-player-window.png",ExportCapture="same-camera-with-actor.png"
    },new JsonSerializerOptions{WriteIndented=true}));
   }
   finally{with.Close();}
  }
  finally{Environment.SetEnvironmentVariable("MVM_SOURCE_ACTOR_968",priorActor);
   Environment.SetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL",priorGpu);
   Environment.SetEnvironmentVariable("MVM_ACTOR_STATIC_POSE",priorStatic);}
 }
}
