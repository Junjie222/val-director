namespace ValorantMvm;
static partial class SceneObjectsVerification
{
 static async Task ExrSidecarChecks(StudioWindow w,string root)
 {
  var quality=RenderSettings.Quality;var verdicts=new List<(bool Ok,string Label)>();
  try
  {
   w.SelectTab(1);w.SeekTo(462000);var frame=w.Current!;
   var frames=new[]{frame with{Camera=frame.Camera with{Pitch=-75}},frame with{Camera=frame.Camera with{Pitch=65}},frame with{Camera=frame.Camera with{Pitch=65}}};
   var adapting=new CompositionSettings{AutoExposure=true,AutoExposureSpeed=2,AdaptiveSampling=false};
   foreach(var traced in new[]{false,true})
   {
    RenderSettings.Quality=traced?1:0;var runs=new List<byte[][]>();var evs=new List<double?[]>();
    foreach(var combined in new[]{false,true})
    {
     var pixels=new List<byte[]>();var exposure=new List<double?>();w.Gpu.BeginExposureSequence(1/30d);
     try{foreach(var f in frames)
     {
      var pass=await w.Gpu.CapturePassesAsync(f,320,240,new(),CancellationToken.None,false,composition:adapting,preserveExposure:combined&&StudioWindow.SidecarsPreserveExposure(FrameDepth.SceneLinear));
      pixels.Add(pass.Layers[RenderLayer.Everything].Beauty!);exposure.Add(w.Gpu.LastExportExposureEv);
      if(combined)await w.Gpu.CaptureDeepFrameAsync(f,320,240,FrameDepth.SceneLinear,CancellationToken.None,false,composition:adapting);
     }}finally{w.Gpu.EndExposureSequence();}runs.Add(pixels.ToArray());evs.Add(exposure.ToArray());
    }
    var changed=runs[0].Zip(runs[1]).Select(p=>Changed(p.First,p.Second)).ToArray();var mode=traced?"Traced":"Raster";
    stats[mode+"ExrSidecarExposure"]=new{RasterPassOnlyEv=traced?null:evs[0],RasterWithExrEv=traced?null:evs[1],ChangedPixels=changed};
    for(var i=0;i<frames.Length;i++){Save(runs[0][i],320,240,Path.Combine(root,mode.ToLowerInvariant()+"-pass-only-"+i+".png"));Save(runs[1][i],320,240,Path.Combine(root,mode.ToLowerInvariant()+"-exr-sidecar-"+i+".png"));}
    verdicts.Add((runs[0].Zip(runs[1]).All(p=>p.First.SequenceEqual(p.Second)),mode+" EXR display sidecars advance exposure once per frame and match pass-only adaptation across a floor-to-sky cut"));
   }
  }finally{RenderSettings.Quality=quality;}
  foreach(var v in verdicts)Check(v.Ok,v.Label);
 }
 static async Task DeepLookChecks(StudioWindow w,string root)
 {
  var frame=w.Current!;var plain=new CompositionSettings();var film=plain with{GrainAmount=1,GrainSeed=31};
  {
   var skyFrame=frame with{Camera=frame.Camera with{Z=20000,Pitch=75}};var clouds=plain with{Clouds=true,CloudCoverage=.7};
   var display=await w.Gpu.CaptureDeepFrameAsync(skyFrame,640,360,FrameDepth.Display16,CancellationToken.None,false,composition:clouds);
   var linear=await w.Gpu.CaptureDeepFrameAsync(skyFrame,640,360,FrameDepth.SceneLinear,CancellationToken.None,false,composition:clouds);
   double error=0;for(var i=0;i<linear.Linear!.Length;i+=4)for(var c=0;c<3;c++)error+=Math.Abs(linear.Linear[i+c]-DeepOverlays.ToLinear(display.Rgba16![i+c]/65535d));error/=640*360*3;stats["AuthoredSkyLinearMeanError"]=error;
   Check(error<.002,"Authored raster sky stores linear scene values in EXR rather than sRGB code values");if(Environment.GetEnvironmentVariable("MVM_OBJECTS_HDR_ONLY")=="1")return;
  }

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
  var preciseLens=await w.Gpu.CaptureDeepFrameAsync(frame,640,360,FrameDepth.Display16,CancellationToken.None,false,composition:plain with{ChromaticAberration=.7});
  var precise=preciseLens.Rgba16!.Where((v,i)=>i%4==1).Count(v=>Math.Min(v%257,257-v%257)>1);stats["DeepLensNativePrecisionComponents"]=precise;
  Check(precise>640*360*.5,"16-bit aberration retains native precision in its undisplaced green channel");
  var deepLens=await w.Gpu.CaptureDeepFrameAsync(frame,640,360,FrameDepth.Display16,CancellationToken.None,false,composition:lens);
  var byteLens=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,false,composition:lens);
  var lensQ=deepLens.QuantizedBgra();var lensWithin=0;for(var i=0;i<lensQ.Length;i+=4)for(var c=0;c<3;c++)if(Math.Abs(lensQ[i+c]-byteLens[i+c])<=3)lensWithin++;
  stats["DeepLensParity"]=lensWithin/(640d*360*3);
  Check(lensWithin>640*360*3*.98,"16-bit raster retains auto exposure, aberration, flare and film on the same frame");
  var lensPass=await w.Gpu.CapturePassesAsync(frame,640,360,new RenderPassSettings().With(RenderLayer.Everything,RenderPass.Beauty,true),CancellationToken.None,false,null,lens);
  Check(lensPass.Layers[RenderLayer.Everything].Beauty!.SequenceEqual(byteLens),"Everything beauty retains lens, exposure and film exactly like the ordinary export");
  var adapting=plain with{AutoExposure=true,AutoExposureSpeed=2};var frames=new[]{frame with{Camera=frame.Camera with{Pitch=-75}},frame with{Camera=frame.Camera with{Pitch=65}}};
  var sequences=new List<byte[][]>();
  foreach(var route in new[]{"ordinary","passes","deep","combined"})
  {
   var sequence=new List<byte[]>();w.Gpu.BeginExposureSequence(1/30d);
   try{foreach(var f in frames){if(route=="combined")await w.Gpu.CapturePassesAsync(f,640,360,new(),CancellationToken.None,false,null,adapting,preserveExposure:true);sequence.Add(route=="ordinary"?await w.Gpu.CaptureExportFrameAsync(f,640,360,CancellationToken.None,false,composition:adapting):route=="passes"?(await w.Gpu.CapturePassesAsync(f,640,360,new(),CancellationToken.None,false,null,adapting)).Layers[RenderLayer.Everything].Beauty!:(await w.Gpu.CaptureDeepFrameAsync(f,640,360,FrameDepth.Display16,CancellationToken.None,false,composition:adapting)).QuantizedBgra());}}
   finally{w.Gpu.EndExposureSequence();}sequences.Add(sequence.ToArray());
  }
  Check(sequences[0].Zip(sequences[1]).All(p=>p.First.SequenceEqual(p.Second)),"Raster pass output preserves sequence exposure adaptation across a floor-to-sky cut");
  var exposureWithin=0;for(var f=0;f<2;f++)for(var i=0;i<sequences[0][f].Length;i+=4)for(var c=0;c<3;c++)if(Math.Abs(sequences[0][f][i+c]-sequences[2][f][i+c])<=3)exposureWithin++;
  Check(exposureWithin>2*640*360*3*.98,"Deep raster output preserves sequence exposure adaptation across a floor-to-sky cut");
  Check(sequences[2].Zip(sequences[3]).All(p=>p.First.SequenceEqual(p.Second)),"Requesting pass sidecars with a deep main sequence advances exposure once per output frame");
  var quality=RenderSettings.Quality;RenderSettings.Quality=1;
  try
  {
   var traced=new List<byte[][]>();
   foreach(var route in new[]{"ordinary","passes"})
   {
    var seq=new List<byte[]>();w.Gpu.BeginExposureSequence(1/30d);
    try{foreach(var f in frames)seq.Add(route=="ordinary"?await w.Gpu.CapturePathTracedFrameAsync(f,320,240,RenderSettings.Samples,viewmodel:false,composition:adapting):(await w.Gpu.CapturePassesAsync(f,320,240,new(),CancellationToken.None,false,composition:adapting)).Layers[RenderLayer.Everything].Beauty!);}
    finally{w.Gpu.EndExposureSequence();}traced.Add(seq.ToArray());
   }
   Check(traced[0].Zip(traced[1]).All(p=>p.First.SequenceEqual(p.Second)),"Traced pass output preserves sequence exposure adaptation across a floor-to-sky cut");
  }
  finally{RenderSettings.Quality=quality;}



 }
 static async Task ObjectPassChecks(StudioWindow w,ReplayFrame frame,CompositionSettings plain,SceneObject prop,string root)
 {
  const int width=320,height=240;var settings=new RenderPassSettings();foreach(var l in new[]{RenderLayer.Everything,RenderLayer.World})foreach(var pass in new[]{RenderPass.Matte,RenderPass.Depth,RenderPass.Normal})settings=settings.With(l,pass,true);
  var quality=RenderSettings.Quality;
  try{foreach(var traced in new[]{false,true})
  {
   RenderSettings.Quality=traced?1:0;var off=await w.Gpu.CapturePassesAsync(frame,width,height,settings,CancellationToken.None,false,composition:plain);
   var on=await w.Gpu.CapturePassesAsync(frame,width,height,settings,CancellationToken.None,false,composition:plain with{Objects=[prop with{ScaleX=1.4,ScaleY=.7,ScaleZ=1.2}]});
   var e=on.Layers[RenderLayer.Everything];var b=off.Layers[RenderLayer.Everything];var world=on.Layers[RenderLayer.World];var pixels=0;var unit=0;var grouped=0;
   for(var i=0;i<width*height;i++)
   {
    if(e.Surface![i]!=255||e.Depth![i]>=400||!(b.Depth![i]>e.Depth[i]+.5f))continue;pixels++;var n=e.Normal!;var length=Math.Sqrt(n[i*3]*n[i*3]+n[i*3+1]*n[i*3+1]+n[i*3+2]*n[i*3+2]);if(Math.Abs(length-1)<.001)unit++;
    if(on.EverythingGroups![i*4]==255&&world.Surface![i]==255&&Math.Abs(world.Depth![i]-e.Depth[i])<.05)grouped++;
   }
   var mode=traced?"traced":"raster";stats["ObjectData-"+mode]=new{Pixels=pixels,UnitNormals=unit,WorldGroup=grouped};
   File.WriteAllBytes(Path.Combine(root,"spike-"+mode+"-normals.png"),PassEncoders.Normal16(e.Normal!,e.Surface!,width,height));File.WriteAllBytes(Path.Combine(root,"spike-"+mode+"-depth.png"),PassEncoders.Depth16(e.Depth!,width,height,10000));File.WriteAllBytes(Path.Combine(root,"spike-"+mode+"-world-mask.png"),PassEncoders.Gray8(world.Surface!,width,height));
   Check(pixels>15&&unit>=pixels*.99&&grouped>=pixels*.99,"Nonuniform native prop "+mode+" exports unit normals, finite depth and World group/mask through the combined pass format");
  }}finally{RenderSettings.Quality=quality;}
 }
 static async Task WeatherEffectsChecks(StudioWindow w,string root)
 {
  var quality=RenderSettings.Quality;RenderSettings.Quality=1;
  try
  {
   var f=w.Current!;const int width=320,height=240;var rain=new CompositionSettings{Weather=1,RainIntensity=1,RainWind=0,Wetness=.7,Puddles=.5,Ripples=0,Splashes=1,AdaptiveSampling=false};
   var wind=rain with{RainWind=10,RainWindDirection=180};var passes=new RenderPassSettings().With(RenderLayer.World,RenderPass.Beauty,true).With(RenderLayer.Effects,RenderPass.Beauty,true);
   var still=await w.Gpu.CapturePassesAsync(f,width,height,passes,CancellationToken.None,false,composition:rain);
   var gust=await w.Gpu.CapturePassesAsync(f,width,height,passes,CancellationToken.None,false,composition:wind);
   var world=Changed(still.Layers[RenderLayer.World].Beauty!,gust.Layers[RenderLayer.World].Beauty!);var effects=Changed(still.Layers[RenderLayer.Effects].Beauty!,gust.Layers[RenderLayer.Effects].Beauty!);
   stats["TracedWeatherLayers"]=new{WorldChanged=world,EffectsChanged=effects};Save(gust.Layers[RenderLayer.Effects].Beauty!,width,height,Path.Combine(root,"traced-weather-effects.png"));Save(gust.Layers[RenderLayer.Everything].Beauty!,width,height,Path.Combine(root,"traced-weather-everything.png"));Save(gust.Layers[RenderLayer.World].Beauty!,width,height,Path.Combine(root,"traced-weather-world.png"));
   Check(world==0,"Traced World excludes authored rain/splash particles while preserving the same wet surface and sky treatment");
   Check(effects>30,"Traced Effects includes authored rain/splash radiance as the rain wind changes");
   var ordinary=await w.Gpu.CapturePathTracedFrameAsync(f,width,height,RenderSettings.Samples,viewmodel:false,composition:wind);
   Check(ordinary.SequenceEqual(gust.Layers[RenderLayer.Everything].Beauty!),"Routing traced weather into Effects preserves Everything pixels exactly");
  }
  finally{RenderSettings.Quality=quality;}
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
