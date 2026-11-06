using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Native A/B of baked light-volume lighting on actor 968 (and, outside exports, the viewmodel) at identical replay time,
// camera and everything else. Only MVM_SOURCE_VOLUME_OFF differs; off frames must equal the lightmaps build.
static class SourceVolumeVerification
{
 // Lightmaps build (21bc8b07...) fixed export frames with every prior feature on.
 const string PriorSun460000Sha256="5a0048a2cbfae4ff138391025f8c32801b18139bbd92b263d2193e8a50c9c527",PriorSun459000Sha256="e45e3551621d3b69b36f849129ca100591bb96b2124161f3c144da0f85f2e089";
 static void Require(bool okay,string message){if(!okay)throw new InvalidDataException(message);}
 static int ChangedPixels(byte[] a,byte[] b){Require(a.Length==b.Length,"Comparison dimensions changed.");var count=0;for(var i=0;i<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])count++;return count;}
 static double MeanLuma(byte[] p){double sum=0;for(var i=0;i<p.Length;i+=4)sum+=.0722*p[i]+.7152*p[i+1]+.2126*p[i+2];return sum/(p.Length/4);}
 static void Save(byte[] pixels,string path)
 {
  var bitmap=BitmapSource.Create(1280,720,96,96,PixelFormats.Bgra32,null,pixels,1280*4);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(path,encoder.Save);
 }
 public static async Task RunAsync(string output)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Source volume verification output must be new.");
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)throw new InvalidOperationException("Native comparison paused while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1 or attach a secondary display.");
  Directory.CreateDirectory(output);
  var names=new[]{"MVM_SOURCE_ACTOR_968","MVM_PROFILE_GPU_VIEWMODEL","MVM_WALLPANEL_NORMAL_OFF","MVM_SOURCE_NORMALS_OFF","MVM_SOURCE_SUN_OFF","MVM_SOURCE_SHADOWS_OFF","MVM_SOURCE_MRA_OFF","MVM_SOURCE_FOG_OFF","MVM_SOURCE_ALPHA_OFF","MVM_SOURCE_IBL_OFF","MVM_SOURCE_TEXTURES_OFF","MVM_GPU_ANISO_OFF","MVM_GPU_MSAA","MVM_GPU_EXPORT_SSAA","MVM_SOURCE_LIGHTMAPS_OFF","MVM_LIGHTMAP_DEBUG","MVM_SOURCE_VOLUME_OFF","MVM_ACTOR_ROOT_AS_FEET"};
  var prior=names.ToDictionary(x=>x,Environment.GetEnvironmentVariable);
  Environment.SetEnvironmentVariable("MVM_SOURCE_ACTOR_968","1");Environment.SetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL","1");
  foreach(var name in names.Skip(2))Environment.SetEnvironmentVariable(name,null);Environment.SetEnvironmentVariable("MVM_ACTOR_ROOT_AS_FEET","1");
  try
  {
   var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);var actor=RecordedSecondActor.LoadBundled();
   var window=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
   try
   {
    window.ShowActivated=false;window.ShowInTaskbar=false;window.WindowStartupLocation=WindowStartupLocation.Manual;
    window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Width=1280;window.Height=840;window.Show();
    var gpu=window.GpuViewport??throw new InvalidOperationException("GPU replay preview missing.");
    for(var tries=0;tries<120&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
    var light=gpu.SourceLight??throw new InvalidDataException($"Source sun was not loaded (status={window.StatusText}, failure={window.GpuFailureDetail}).");
    var first=actor.Seek(458900)!.Value.NativeRootCm;var last=actor.Seek(459500)!.Value.NativeRootCm;
    var fixedLens=new CameraPose((first.X+last.X)/2,(first.Y+last.Y)/2-330,first.Z+130,0,0,0,105);
    var at462783=actor.Seek(462783)!.Value.NativeRootCm;
    var candidates=new List<(long Time,CameraPose Camera,string Kind)>{
     (459000,fixedLens,"actor-fixed-lens"),(460900,fixedLens,"actor-fixed-lens"),
     (462783,new CameraPose(at462783.X+300,at462783.Y,at462783.Z+130,-90,0,0,75),"actor-side"),(460000,clip.Seek(460000).Camera,"wallpanel-pov")};
    foreach(var segment in clip.SupportedSegments)
     for(var k=0;k<4;k++){var time=segment.StartMs+(segment.EndMs-segment.StartMs)*k/4;candidates.Add((time,clip.Seek(time).Camera,"recorded-pov"));}
    async Task<byte[]> Capture(ReplayFrame frame,bool shadows)
    {
     Environment.SetEnvironmentVariable("MVM_SOURCE_VOLUME_OFF",shadows?null:"1");
     try{var pixels=await gpu.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));Require(gpu.SourceFogEnabled&&gpu.SourceAlphaEnabled&&gpu.SourceIblEnabled&&gpu.SourceLightmapsEnabled&&gpu.SourceVolumeEnabled==shadows,"Volume toggle did not apply.");return pixels;}
     finally{Environment.SetEnvironmentVariable("MVM_SOURCE_VOLUME_OFF",null);}
    }
    var observations=new List<object>();var ranked=new List<(int Changed,int Index,byte[] Before,byte[] After)>();
    for(var index=0;index<candidates.Count;index++)
    {
     var c=candidates[index];var frame=clip.Seek(c.Time) with{Camera=c.Camera};
     var before=await Capture(frame,false);var after=await Capture(frame,true);
     Require(gpu.LastSecondActorRoot==actor.Seek(c.Time)?.NativeRootCm,"Actor 968 root changed during shadow comparison.");
     var changed=ChangedPixels(before,after);
     observations.Add(new{c.Time,c.Kind,Camera=c.Camera,ChangedPixels=changed,MeanLumaBefore=MeanLuma(before),MeanLumaAfter=MeanLuma(after)});
     ranked.Add((changed,index,before,after));ranked=ranked.OrderByDescending(x=>x.Changed).Take(4).ToList();
    }
    Require(ranked.Count>0&&ranked[0].Changed>500,"Volume lighting has no visible effect.");
    var best=candidates[ranked[0].Index];var bestFrame=clip.Seek(best.Time) with{Camera=best.Camera};
    Require((await Capture(bestFrame,true)).AsSpan().SequenceEqual(ranked[0].After)&&(await Capture(bestFrame,false)).AsSpan().SequenceEqual(ranked[0].Before),"Volume comparison is not deterministic.");
    var pairs=new List<object>();
    foreach(var r in ranked){var stem=$"{r.Index:00}-{candidates[r.Index].Time}";Save(r.Before,Path.Combine(output,stem+"-no-volume.png"));Save(r.After,Path.Combine(output,stem+"-volume.png"));pairs.Add(new{Candidate=r.Index,candidates[r.Index].Time,ChangedPixels=r.Changed,Before=stem+"-no-volume.png",After=stem+"-volume.png"});}
    // These two stills are the fixed review cameras requested for material fidelity (wall, actor corridor).
    foreach(var (time,camera,label) in new[]{(460000L,clip.Seek(460000).Camera,"460000-pov"),(459000L,fixedLens,"459000-actor-lens")})
    {var frame=clip.Seek(time) with{Camera=camera};Save(await Capture(frame,false),Path.Combine(output,$"fixed-{label}-no-volume.png"));Save(await Capture(frame,true),Path.Combine(output,$"fixed-{label}-volume.png"));}
    var controlHash=ProjectSession.Hash(Path.Combine(output,"fixed-460000-pov-no-volume.png"));var controlHash2=ProjectSession.Hash(Path.Combine(output,"fixed-459000-actor-lens-no-volume.png"));
    Require(controlHash==PriorSun460000Sha256&&controlHash2==PriorSun459000Sha256,$"Volume-off path no longer matches the lightmaps build ({controlHash}, {controlHash2}).");
    Environment.SetEnvironmentVariable("MVM_ACTOR_ROOT_AS_FEET",null);var floorFrames=new List<string>();
    foreach(var (time,camera,label) in new[]{(459000L,fixedLens,"459000-actor-lens"),(462783L,candidates[2].Camera,"462783-actor-side")})
    {var frame=clip.Seek(time) with{Camera=camera};var name=$"floor-fixed-{label}.png";Save(await Capture(frame,true),Path.Combine(output,name));floorFrames.Add(name);}
    File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
     Passed=true,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,SceneSha256=ReplayClip.ExpectedSceneSha256,
     SunJsonSha256=SourceLighting.SunSha256,SkyJsonSha256=SourceLighting.SkySha256,
     SourceSun=new{light.Pitch,light.Yaw,light.Roll,Hex=light.SunHex,DirectionNative=new[]{light.SunDirectionNative.X,light.SunDirectionNative.Y,light.SunDirectionNative.Z},Tint=new[]{light.SunTint.R,light.SunTint.G,light.SunTint.B}},
     SourceSky=new{Hex=light.SkyHex,Tint=new[]{light.SkyTint.R,light.SkyTint.G,light.SkyTint.B}},
     VolumeOffMatchesLightmapsBuild=true,ActorFloorFix=new{RecordedSecondActor.CapsuleHalfHeightCm,MeasuredFloorCm=250.0,RecordedRootZCm=350.15,Frames=floorFrames,Note="A/B frames use MVM_ACTOR_ROOT_AS_FEET=1 (prior placement) for byte parity; floor-fixed frames draw the body 100.15 cm lower."},VolumeSha256=GpuWorldRenderer.VolumeSha256,VolumeSamples=gpu.VolumeSamples,ActorVolumeShAt459000=gpu.LastActorVolumeSh,BindingsSha256=SourceLightmaps.BindingsSha256,LightmappedWorldModels=gpu.LightmappedWorldModels,WorldModels=gpu.WorldModels,LightmapTextures=gpu.LightmapTextures,Atlas=new{gpu.LightmapAtlasSize.Width,gpu.LightmapAtlasSize.Height},Exposure=GpuWorldRenderer.LightmapExposure,PriorControlSha256=new[]{PriorSun460000Sha256,PriorSun459000Sha256},ShadowMap=new{Size=GpuWorldRenderer.ShadowSize,GpuWorldRenderer.ShadowHalfCm,GpuWorldRenderer.ShadowDepthCm},Candidates=candidates.Count,StrongestDeterministic=true,
     Pairs=pairs,Observations=observations,
     Source="Precomputed light volume HighQualitySamples (SH3 RGB incident lighting, static sun and sky included) from the Pitt BuiltData registries.",
     Inferred="Inverse-distance blend of the 8 nearest samples (the game uses its own volume interpolation); actor sampled at root + 90 cm, viewmodel at the camera; standard cosine-lobe SH transfer; same tonemap/exposure assumptions as the lightmaps build.",
     Limit="Diffuse from the volume and sky-only reflections; no per-pixel volume interpolation, no dynamic shadows on the actor or viewmodel."
    },new JsonSerializerOptions{WriteIndented=true}));
   }
   finally{window.Close();}
  }
  finally{foreach(var (name,value) in prior)Environment.SetEnvironmentVariable(name,value);}
 }
}
