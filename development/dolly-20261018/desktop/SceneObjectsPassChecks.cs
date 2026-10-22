namespace ValorantMvm;
static partial class SceneObjectsVerification
{
 static async Task DeepLookChecks(StudioWindow w,string root)
 {
  var frame=w.Current!;var plain=new CompositionSettings();var film=plain with{GrainAmount=1,GrainSeed=31};
  var off=await w.Gpu.CaptureDeepFrameAsync(frame,640,360,FrameDepth.Display16,CancellationToken.None,false,composition:plain);
  var on=await w.Gpu.CaptureDeepFrameAsync(frame,640,360,FrameDepth.Display16,CancellationToken.None,false,composition:film);
  var changed=off.Rgba16!.Zip(on.Rgba16!).Count(p=>p.First!=p.Second);stats["DeepFilmChangedComponents"]=changed;
  Check(changed>640*360,"16-bit raster output retains film grain at native precision");
  var ordinary=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,false,composition:film);
  var q=on.QuantizedBgra();var within=0;for(var i=0;i<q.Length;i+=4)for(var c=0;c<3;c++)if(Math.Abs(q[i+c]-ordinary[i+c])<=2)within++;
  Check(within>640*360*3*.98,"16-bit raster film matches 8-bit export on the same output grid and frame seed");
  var passes=await w.Gpu.CapturePassesAsync(frame,640,360,new RenderPassSettings().With(RenderLayer.Everything,RenderPass.Beauty,true),CancellationToken.None,false,null,film);
  Check(passes.Layers[RenderLayer.Everything].Beauty!.SequenceEqual(ordinary),"Everything beauty retains film grain exactly like the ordinary export");
  var lens=film with{AutoExposure=true,ChromaticAberration=.7,LensFlare=true,FlareIntensity=.5};
  var preciseLens=await w.Gpu.CaptureDeepFrameAsync(frame,640,360,FrameDepth.Display16,CancellationToken.None,false,composition:lens with{GrainAmount=0});
  var precise=preciseLens.Rgba16!.Where((v,i)=>i%4!=3).Count(v=>v%257!=0);stats["DeepLensNativePrecisionComponents"]=precise;
  Check(precise>640*360,"16-bit lens processing retains values between 8-bit code values");
  var deepLens=await w.Gpu.CaptureDeepFrameAsync(frame,640,360,FrameDepth.Display16,CancellationToken.None,false,composition:lens);
  var byteLens=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,false,composition:lens);
  var lensQ=deepLens.QuantizedBgra();var lensWithin=0;for(var i=0;i<lensQ.Length;i+=4)for(var c=0;c<3;c++)if(Math.Abs(lensQ[i+c]-byteLens[i+c])<=3)lensWithin++;
  stats["DeepLensParity"]=lensWithin/(640d*360*3);
  Check(lensWithin>640*360*3*.98,"16-bit raster retains auto exposure, aberration, flare and film on the same frame");
  var lensPass=await w.Gpu.CapturePassesAsync(frame,640,360,new RenderPassSettings().With(RenderLayer.Everything,RenderPass.Beauty,true),CancellationToken.None,false,null,lens);
  Check(lensPass.Layers[RenderLayer.Everything].Beauty!.SequenceEqual(byteLens),"Everything beauty retains lens, exposure and film exactly like the ordinary export");

 }
 static async Task IntegrationPassChecks(StudioWindow w,string root)
 {
  w.SelectTab(1);w.SeekTo(462000);var pose=w.Current!.Camera with{Pitch=35};w.SelectTab(0);w.SetFreePoseForChecks(pose);w.SeekTo(462000);
  var settings=new RenderPassSettings();foreach(var layer in RenderPassNames.Layers)foreach(var pass in new[]{RenderPass.Depth,RenderPass.Normal,RenderPass.Matte})settings=settings.With(layer,pass,true);
  var plain=new CompositionSettings();var weather=plain with{Clouds=true,CloudCoverage=.8,Weather=1,RainIntensity=1,Wetness=1,Puddles=.8};
  var before=await w.Gpu.CapturePassesAsync(w.Current!,640,360,settings,CancellationToken.None,false,null,plain);
  var after=await w.Gpu.CapturePassesAsync(w.Current!,640,360,settings,CancellationToken.None,false,null,weather);
  Save(before.Layers[RenderLayer.Everything].Beauty!,640,360,Path.Combine(root,"passes-weather-off.png"));Save(after.Layers[RenderLayer.Everything].Beauty!,640,360,Path.Combine(root,"passes-weather-on.png"));
  Check(Changed(before.Layers[RenderLayer.Everything].Beauty!,after.Layers[RenderLayer.Everything].Beauty!)>100,"weather changes beauty while data AOVs retain geometry");
  foreach(var layer in RenderPassNames.Layers)
  {
   var a=before.Layers[layer];var b=after.Layers[layer];
   var changedDepth=a.Depth!.Zip(b.Depth!).Count(p=>p.First!=p.Second);var changedNormal=a.Normal!.Zip(b.Normal!).Count(p=>p.First!=p.Second);var changedSurface=a.Surface!.Zip(b.Surface!).Count(p=>p.First!=p.Second);
   stats["WeatherData"+layer]=new{ChangedDepth=changedDepth,ChangedNormal=changedNormal,ChangedSurface=changedSurface};
   Check(changedDepth==0&&changedNormal==0&&changedSurface==0,"authored sky/rain/SSR leave "+layer+" depth, normals and opaque surface IDs unchanged");
  }
 }
}
