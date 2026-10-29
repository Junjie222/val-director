using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Native A/B of the recovered height fog at identical replay time, camera, actor root, sun, shadows and
// MRA. Only MVM_SOURCE_FOG_OFF differs; the off frames must equal the MRA build.
static class SourceFogVerification
{
 // MRA build (199b7e10...) fixed frames: sun + shadows + MRA, no fog.
 const string PriorSun460000Sha256="5a684e3dc8e16e575dafceee98a34fe67086be60ec71227bdb269326feb7907e",PriorSun459000Sha256="6a4bb0861c492e3fde0c2ef16896fe7187318dd66fd59c6348343a4b50117117";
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
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Source fog verification output must be new.");
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)throw new InvalidOperationException("Native comparison paused while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1 or attach a secondary display.");
  Directory.CreateDirectory(output);
  var names=new[]{"MVM_SOURCE_ACTOR_968","MVM_PROFILE_GPU_VIEWMODEL","MVM_WALLPANEL_NORMAL_OFF","MVM_SOURCE_NORMALS_OFF","MVM_SOURCE_SUN_OFF","MVM_SOURCE_SHADOWS_OFF","MVM_SOURCE_MRA_OFF","MVM_SOURCE_FOG_OFF"};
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
     Environment.SetEnvironmentVariable("MVM_SOURCE_FOG_OFF",shadows?null:"1");
     try{var pixels=await gpu.CaptureExportFrameAsync(frame,1280,720,CancellationToken.None,includeFirstPersonOverlay:false).WaitAsync(TimeSpan.FromSeconds(20));Require(gpu.SourceSunEnabled&&gpu.SourceShadowsEnabled&&gpu.SourceMraEnabled&&gpu.SourceFogEnabled==shadows,"Fog toggle did not apply.");return pixels;}
     finally{Environment.SetEnvironmentVariable("MVM_SOURCE_FOG_OFF",null);}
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
    Require(ranked.Count>0&&ranked[0].Changed>1000,"Height fog has no visible effect.");
    var best=candidates[ranked[0].Index];var bestFrame=clip.Seek(best.Time) with{Camera=best.Camera};
    Require((await Capture(bestFrame,true)).AsSpan().SequenceEqual(ranked[0].After)&&(await Capture(bestFrame,false)).AsSpan().SequenceEqual(ranked[0].Before),"Fog comparison is not deterministic.");
    var pairs=new List<object>();
    foreach(var r in ranked){var stem=$"{r.Index:00}-{candidates[r.Index].Time}";Save(r.Before,Path.Combine(output,stem+"-no-fog.png"));Save(r.After,Path.Combine(output,stem+"-fog.png"));pairs.Add(new{Candidate=r.Index,candidates[r.Index].Time,ChangedPixels=r.Changed,Before=stem+"-no-fog.png",After=stem+"-fog.png"});}
    // These two stills are the fixed review cameras requested for material fidelity (wall, actor corridor).
    foreach(var (time,camera,label) in new[]{(460000L,clip.Seek(460000).Camera,"460000-pov"),(459000L,fixedLens,"459000-actor-lens")})
    {var frame=clip.Seek(time) with{Camera=camera};Save(await Capture(frame,false),Path.Combine(output,$"fixed-{label}-no-fog.png"));Save(await Capture(frame,true),Path.Combine(output,$"fixed-{label}-fog.png"));}
    var controlHash=ProjectSession.Hash(Path.Combine(output,"fixed-460000-pov-no-fog.png"));var controlHash2=ProjectSession.Hash(Path.Combine(output,"fixed-459000-actor-lens-no-fog.png"));
    Require(controlHash==PriorSun460000Sha256&&controlHash2==PriorSun459000Sha256,$"Fog-off path no longer matches the MRA build ({controlHash}, {controlHash2}).");
    File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{
     Passed=true,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,SceneSha256=ReplayClip.ExpectedSceneSha256,
     SunJsonSha256=SourceLighting.SunSha256,SkyJsonSha256=SourceLighting.SkySha256,
     SourceSun=new{light.Pitch,light.Yaw,light.Roll,Hex=light.SunHex,DirectionNative=new[]{light.SunDirectionNative.X,light.SunDirectionNative.Y,light.SunDirectionNative.Z},Tint=new[]{light.SunTint.R,light.SunTint.G,light.SunTint.B}},
     SourceSky=new{Hex=light.SkyHex,Tint=new[]{light.SkyTint.R,light.SkyTint.G,light.SkyTint.B}},
     FogOffMatchesMraBuild=true,FogSha256=SourceFog.FogSha256,Fog=gpu.Fog is { } f?new{f.Density,f.HeightFalloff,f.MaxOpacity,f.StartDistanceCm,f.FogHeightCm,f.InscatteringHex,f.DirectionalHex}:null,PriorControlSha256=new[]{PriorSun460000Sha256,PriorSun459000Sha256},ShadowMap=new{Size=GpuWorldRenderer.ShadowSize,GpuWorldRenderer.ShadowHalfCm,GpuWorldRenderer.ShadowDepthCm},Candidates=candidates.Count,StrongestDeterministic=true,
     Pairs=pairs,Observations=observations,
     Inferred="UE4 public exponential height-fog line integral (density and falloff /1000 per cm, exp2), display-space sRGB fog colours, directional inscattering exponent 4 and start 10000 cm (UE defaults; not in export). Fog applies to world, actor and bolt geometry, not to the clear-colour background.",
     Limit="No volumetric fog, sky/atmosphere, Ares fog shader, bloom or tonemapping (the post-process volume only pins exposure to 1). Viewmodel and WPF fallback unchanged."
    },new JsonSerializerOptions{WriteIndented=true}));
   }
   finally{window.Close();}
  }
  finally{foreach(var (name,value) in prior)Environment.SetEnvironmentVariable(name,value);}
 }
}
