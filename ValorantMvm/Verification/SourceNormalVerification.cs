using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Native A/B comparison of the seven further source-bound normal maps at identical replay time,
// camera, actor root, base color and existing light. Only MVM_SOURCE_NORMALS_OFF differs between
// the two frames; WallPanelA keeps its own binding in both.
static class SourceNormalVerification
{
 static void Require(bool okay,string message){if(!okay)throw new InvalidDataException(message);}
 static int ChangedPixels(byte[] a,byte[] b)
 {
  Require(a.Length==b.Length,"Normal-map comparison dimensions changed.");
  var count=0;for(var i=0;i<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])count++;
  return count;
 }
 static void Save(byte[] pixels,string path)
 {
  var bitmap=BitmapSource.Create(1280,720,96,96,PixelFormats.Bgra32,null,pixels,1280*4);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
  NativeStage.WriteAtomicFile(path,encoder.Save);
 }
 public static async Task RunAsync(string output)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Source normal verification output must be new.");
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)
   throw new InvalidOperationException("Native material comparison paused while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Secondary display required for native material comparison.");
  Directory.CreateDirectory(output);
  var names=new[]{"MVM_SOURCE_ACTOR_968","MVM_PROFILE_GPU_VIEWMODEL","MVM_WALLPANEL_NORMAL_OFF","MVM_SOURCE_NORMALS_OFF"};
  var prior=names.ToDictionary(x=>x,Environment.GetEnvironmentVariable);
  Environment.SetEnvironmentVariable("MVM_SOURCE_ACTOR_968","1");
  Environment.SetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL","1");
  Environment.SetEnvironmentVariable("MVM_WALLPANEL_NORMAL_OFF",null);
  Environment.SetEnvironmentVariable("MVM_SOURCE_NORMALS_OFF",null);
  try
  {
   var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);
   var actor=RecordedSecondActor.LoadBundled();
   var window=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
   try
   {
    window.ShowActivated=false;window.ShowInTaskbar=false;window.Topmost=true;
    window.WindowStartupLocation=WindowStartupLocation.Manual;
    window.Left=NativePlacement.Left;
    window.Top=NativePlacement.Top;
    window.Width=1280;window.Height=840;window.Show();
    var gpu=window.GpuViewport??throw new InvalidOperationException("GPU replay preview missing.");
    for(var tries=0;tries<120&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
    Require(gpu.RenderCallbacks>=2&&gpu.SourceNormalWorldModels>0,
     $"Source normal maps were not bound to any world mesh (renders={gpu.RenderCallbacks}, mapped={gpu.SourceNormalWorldModels}, status={window.StatusText}, failure={window.GpuFailureDetail}).");
    var first=actor.Seek(458900)!.Value.NativeRootCm;var last=actor.Seek(459500)!.Value.NativeRootCm;
    var fixedLens=new CameraPose((first.X+last.X)/2,(first.Y+last.Y)/2-330,first.Z+130,0,0,0,105);
    var at462783=actor.Seek(462783)!.Value.NativeRootCm;
    var candidates=new List<(long Time,CameraPose Camera,string Kind)>{
     (459000,fixedLens,"actor-fixed-lens"),(460900,fixedLens,"actor-fixed-lens"),
     (462783,new CameraPose(at462783.X+300,at462783.Y,at462783.Z+130,-90,0,0,75),"actor-side"),(460000,clip.Seek(460000).Camera,"wallpanel-pov")};
    foreach(var segment in clip.SupportedSegments)
     for(var k=0;k<4;k++){var time=segment.StartMs+(segment.EndMs-segment.StartMs)*k/4;candidates.Add((time,clip.Seek(time).Camera,"recorded-pov"));}
    var observations=new List<object>();var bestByMaterial=new Dictionary<string,(int Changed,int Index,byte[] Before,byte[] After)>(StringComparer.Ordinal);
    int unmappedFrames=0,unmappedChanged=0,totalChanged=0;int bestIndex=-1,bestChanged=-1;
    for(var index=0;index<candidates.Count;index++)
    {
     var candidate=candidates[index];var frame=clip.Seek(candidate.Time) with{Camera=candidate.Camera};
     Environment.SetEnvironmentVariable("MVM_SOURCE_NORMALS_OFF","1");
     var before=await gpu.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
     Require(gpu.LastSourceNormalModelsDrawn==0,"Source normal maps were drawn while disabled.");
     var wallPanelOff=gpu.LastNormalMappedModelsDrawn;
     Environment.SetEnvironmentVariable("MVM_SOURCE_NORMALS_OFF",null);
     var after=await gpu.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
     var drawn=gpu.LastSourceNormalModelsDrawn;var byMaterial=gpu.LastSourceNormalDrawsByMaterial.ToDictionary(x=>x.Key,x=>x.Value);
     Require(gpu.LastNormalMappedModelsDrawn==wallPanelOff+drawn,"WallPanelA binding changed when source normals were toggled.");
     var changed=ChangedPixels(before,after);totalChanged+=changed;
     if(drawn==0){unmappedFrames++;if(changed!=0)unmappedChanged++;}
     var actorRoot=gpu.LastSecondActorRoot;var expected=actor.Seek(candidate.Time)?.NativeRootCm;
     Require(actorRoot==expected,"Actor 968 root changed during material comparison.");
     observations.Add(new{candidate.Time,candidate.Kind,Camera=candidate.Camera,ChangedPixels=changed,SourceNormalMeshesDrawn=drawn,
      WallPanelMeshesDrawn=wallPanelOff,SourceNormalDrawsByMaterial=byMaterial,ActorDrawn=actorRoot is not null});
     if(changed>bestChanged){bestChanged=changed;bestIndex=index;}
     foreach(var name in byMaterial.Keys)
      if(!bestByMaterial.TryGetValue(name,out var best)||changed>best.Changed)bestByMaterial[name]=(changed,index,before,after);
    }
    Require(unmappedChanged==0,$"{unmappedChanged} frames changed although no source normal mesh was drawn.");
    Require(bestChanged>1000,"Source normal maps have no visible effect in any candidate frame.");
    // Determinism: the strongest candidate re-renders byte-identically in both states after all other seeks.
    var bestCandidate=candidates[bestIndex];var bestFrame=clip.Seek(bestCandidate.Time) with{Camera=bestCandidate.Camera};
    Environment.SetEnvironmentVariable("MVM_SOURCE_NORMALS_OFF","1");
    var againBefore=await gpu.CaptureExportFrameAsync(bestFrame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
    Environment.SetEnvironmentVariable("MVM_SOURCE_NORMALS_OFF",null);
    var againAfter=await gpu.CaptureExportFrameAsync(bestFrame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));
    var pairs=new List<object>();
    foreach(var (name,best) in bestByMaterial.OrderByDescending(x=>x.Value.Changed))
    {
     var stem=$"{best.Index:00}-{name}";Save(best.Before,Path.Combine(output,stem+"-before.png"));Save(best.After,Path.Combine(output,stem+"-after.png"));
     if(best.Index==bestIndex)Require(best.Before.AsSpan().SequenceEqual(againBefore)&&best.After.AsSpan().SequenceEqual(againAfter),"Strongest source-normal comparison was not deterministic.");
     pairs.Add(new{Material=name,Candidate=best.Index,ChangedPixels=best.Changed,Before=stem+"-before.png",After=stem+"-after.png",
      BeforeSha256=ProjectSession.Hash(Path.Combine(output,stem+"-before.png")),AfterSha256=ProjectSession.Hash(Path.Combine(output,stem+"-after.png"))});
    }
    // Controls for comparison with the prior build's wall-panel evidence (MVM_SOURCE_NORMALS_OFF=1).
    var wallFrame=clip.Seek(460000);
    Environment.SetEnvironmentVariable("MVM_SOURCE_NORMALS_OFF","1");Environment.SetEnvironmentVariable("MVM_WALLPANEL_NORMAL_OFF","1");
    Save(await gpu.CaptureExportFrameAsync(wallFrame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false),Path.Combine(output,"control-460000-all-normals-off.png"));
    Environment.SetEnvironmentVariable("MVM_WALLPANEL_NORMAL_OFF",null);
    Save(await gpu.CaptureExportFrameAsync(wallFrame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false),Path.Combine(output,"control-460000-wallpanel-only.png"));
    Environment.SetEnvironmentVariable("MVM_SOURCE_NORMALS_OFF",null);
    File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
     Passed=true,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,SceneSha256=ReplayClip.ExpectedSceneSha256,
     BindingManifestSha256=SourceNormalBindings.ManifestSha256,BoundMaterials=SourceNormalBindings.Materials.Order().ToArray(),
     SourceNormalWorldModels=gpu.SourceNormalWorldModels,TotalNormalMappedWorldModels=gpu.NormalMappedWorldModels,
     Candidates=candidates.Count,UnmappedFrames=unmappedFrames,UnmappedFramesChanged=unmappedChanged,TotalChangedPixels=totalChanged,
     StrongestCandidate=bestIndex,StrongestChangedPixels=bestChanged,StrongestDeterministic=true,
     MaterialsObserved=bestByMaterial.Keys.Order().ToArray(),MaterialsNeverDrawn=SourceNormalBindings.Materials.Except(bestByMaterial.Keys).Order().ToArray(),
     Pairs=pairs,Observations=observations,
     Limit="Seven recovered tangent-space normal maps under the existing approximate camera light. No original VALORANT shader, normal intensity curve, roughness/MRA response, fog or lighting match is claimed; the WPF fallback stays diffuse-only."
    },new JsonSerializerOptions{WriteIndented=true}));
   }
   finally{window.Close();}
  }
  finally{foreach(var (name,value) in prior)Environment.SetEnvironmentVariable(name,value);}
 }
}
