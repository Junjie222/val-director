using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Native A/B of the recovered HQ lightmaps (+ the ACES fitted tonemap on lightmapped leaves) at identical replay time,
// camera and everything else. Only MVM_SOURCE_LIGHTMAPS_OFF differs; off frames must equal the AA build.
static class SourceLightmapVerification
{
 // AA build (e29ddb29...) fixed export frames with every prior feature on.
 const string PriorSun460000Sha256="4b4d972cfe9e6dc8a6116b30e4dd7e15ff5fa18120205c4b36f265b06ab6d308",PriorSun459000Sha256="9d538a1bb0b273364d06544ea35ef07c67ef3fc85378fc5af27b433592f53a9b";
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
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Source lightmap verification output must be new.");
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)throw new InvalidOperationException("Native comparison paused while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1 or attach a secondary display.");
  Directory.CreateDirectory(output);
  SourceLightmapLoadVerification.Run(Path.Combine(output,"atlas-load"));
  var names=new[]{"MVM_SOURCE_ACTOR_968","MVM_PROFILE_GPU_VIEWMODEL","MVM_WALLPANEL_NORMAL_OFF","MVM_SOURCE_NORMALS_OFF","MVM_SOURCE_SUN_OFF","MVM_SOURCE_SHADOWS_OFF","MVM_SOURCE_MRA_OFF","MVM_SOURCE_FOG_OFF","MVM_SOURCE_ALPHA_OFF","MVM_SOURCE_IBL_OFF","MVM_SOURCE_TEXTURES_OFF","MVM_GPU_ANISO_OFF","MVM_GPU_MSAA","MVM_GPU_EXPORT_SSAA","MVM_SOURCE_LIGHTMAPS_OFF","MVM_LIGHTMAP_DEBUG"};
  var prior=names.ToDictionary(x=>x,Environment.GetEnvironmentVariable);
  Environment.SetEnvironmentVariable("MVM_SOURCE_ACTOR_968","1");Environment.SetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL","1");
  foreach(var name in names.Skip(2))Environment.SetEnvironmentVariable(name,null);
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
     Environment.SetEnvironmentVariable("MVM_SOURCE_LIGHTMAPS_OFF",shadows?null:"1");
     try{var pixels=await gpu.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));Require(gpu.SourceFogEnabled&&gpu.SourceAlphaEnabled&&gpu.SourceIblEnabled&&gpu.SourceLightmapsEnabled==shadows&&(!shadows||gpu.LastLightmappedModelsDrawn>0),"Lightmap toggle did not apply.");return pixels;}
     finally{Environment.SetEnvironmentVariable("MVM_SOURCE_LIGHTMAPS_OFF",null);}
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
    Require(ranked.Count>0&&ranked[0].Changed>1000,"Lightmaps have no visible effect.");
    var best=candidates[ranked[0].Index];var bestFrame=clip.Seek(best.Time) with{Camera=best.Camera};
    Require((await Capture(bestFrame,true)).AsSpan().SequenceEqual(ranked[0].After)&&(await Capture(bestFrame,false)).AsSpan().SequenceEqual(ranked[0].Before),"Lightmap comparison is not deterministic.");
    var pairs=new List<object>();
    foreach(var r in ranked){var stem=$"{r.Index:00}-{candidates[r.Index].Time}";Save(r.Before,Path.Combine(output,stem+"-no-lightmaps.png"));Save(r.After,Path.Combine(output,stem+"-lightmaps.png"));pairs.Add(new{Candidate=r.Index,candidates[r.Index].Time,ChangedPixels=r.Changed,Before=stem+"-no-lightmaps.png",After=stem+"-lightmaps.png"});}
    // These two stills are the fixed review cameras requested for material fidelity (wall, actor corridor).
    foreach(var (time,camera,label) in new[]{(460000L,clip.Seek(460000).Camera,"460000-pov"),(459000L,fixedLens,"459000-actor-lens")})
    {var frame=clip.Seek(time) with{Camera=camera};Save(await Capture(frame,false),Path.Combine(output,$"fixed-{label}-no-lightmaps.png"));Save(await Capture(frame,true),Path.Combine(output,$"fixed-{label}-lightmaps.png"));}
    var controlHash=ProjectSession.Hash(Path.Combine(output,"fixed-460000-pov-no-lightmaps.png"));var controlHash2=ProjectSession.Hash(Path.Combine(output,"fixed-459000-actor-lens-no-lightmaps.png"));
    Require(controlHash==PriorSun460000Sha256&&controlHash2==PriorSun459000Sha256,$"Lightmaps-off path no longer matches the AA build ({controlHash}, {controlHash2}).");
    File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
     Passed=true,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,SceneSha256=ReplayClip.ExpectedSceneSha256,
     SunJsonSha256=SourceLighting.SunSha256,SkyJsonSha256=SourceLighting.SkySha256,
     SourceSun=new{light.Pitch,light.Yaw,light.Roll,Hex=light.SunHex,DirectionNative=new[]{light.SunDirectionNative.X,light.SunDirectionNative.Y,light.SunDirectionNative.Z},Tint=new[]{light.SunTint.R,light.SunTint.G,light.SunTint.B}},
     SourceSky=new{Hex=light.SkyHex,Tint=new[]{light.SkyTint.R,light.SkyTint.G,light.SkyTint.B}},
     LightmapsOffMatchesAaBuild=true,BindingsSha256=SourceLightmaps.BindingsSha256,LightmappedWorldModels=gpu.LightmappedWorldModels,WorldModels=gpu.WorldModels,LightmapTextures=gpu.LightmapTextures,Atlas=new{gpu.LightmapAtlasSize.Width,gpu.LightmapAtlasSize.Height},Exposure=GpuWorldRenderer.LightmapExposure,PriorControlSha256=new[]{PriorSun460000Sha256,PriorSun459000Sha256},ShadowMap=new{Size=GpuWorldRenderer.ShadowSize,GpuWorldRenderer.ShadowHalfCm,GpuWorldRenderer.ShadowDepthCm},Candidates=candidates.Count,StrongestDeterministic=true,
     Pairs=pairs,Observations=observations,
     Source="Lightmap texels (raw DXT5 blocks), per-mesh lightmap UV channel and LightMapCoordinateIndex, MapBuildDataId -> MeshBuildData scale/add vectors, coordinate scale/bias and per-instance bias, fixed auto exposure (min = max brightness 1).",
     Inferred="HQ lightmap decode written from the published encoding (not bit-verified against the game); display tonemap is the ACES fitted curve (Stephen Hill, BakingLab, MIT), not the game's; exposure 1.0 assumed from the volume settings; texture colours treated as sRGB; sky-only reflections scaled by lightmap/sky luminance; default roughness 0.7 where no MRA is bound.",
     Limit="Lightmapped world leaves only. Unbound leaves, the viewmodel, actor 968 and the WPF fallback keep the prior shading. No reflection captures, SSAO, bloom or volumetric lightmap for dynamic objects."
    },new JsonSerializerOptions{WriteIndented=true}));
   }
   finally{window.Close();}
  }
  finally{foreach(var (name,value) in prior)Environment.SetEnvironmentVariable(name,value);}
 }
}
