using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// --render-frame <new.png> <replay-ms> [width height]: the bundled replay's recorded POV at one time, rendered through the
// export path (no UI, viewmodel included, export supersampling). The viewer is seeked first so the viewmodel pose matches.
static class FrameRender
{
 // --render-pathtraced <new.png> <replay-ms> <width> <height> <samples>: offline path-traced world frame plus a stats JSON.
 public static async Task RunTracedAsync(string output,long timeMs,int width,int height,int samples)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Frame render output must be new.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1 or attach a secondary display.");
  Environment.SetEnvironmentVariable("MVM_GL_46","1");// compute + bindless need a 4.3+ context
  var replay=Environment.GetEnvironmentVariable("MVM_TRACE_REPLAY")??ReplayViewerLauncher.BundledReplay;
  InitProfile.Mark("trace probe start");ReplayClip clip;System.Windows.Window viewer;GpuReplayViewport? packGpu=null;
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay));
  if(pack is not null)ReplayPacks.Activate(pack);else PresentationBindings.Configure();
  if(pack is {BuiltIn:false})
  {
   var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Native trace probe needs the replay's own map pack.");
   clip=ReplayClip.MatchOnly(map,replay);InitProfile.Mark("trace probe map import");var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);
   InitProfile.Mark("trace probe map imported");WorldRays.Bind(scene);packGpu=new GpuReplayViewport(scene);viewer=new System.Windows.Window{Content=packGpu,ShowActivated=false};
  }
  else{clip=await ReplayClip.OpenReplayAsync(replay);viewer=await ReplayViewerLauncher.CreateAsync(replay,true);}
  try
  {
   viewer.ShowActivated=false;viewer.ShowInTaskbar=false;viewer.WindowStartupLocation=System.Windows.WindowStartupLocation.Manual;
   ReplayFrame FrameAt(long at)=>int.TryParse(Environment.GetEnvironmentVariable("MVM_TRACE_PLAYER"),out var player)?GeneralPovWeapon.ForPresentation(clip.SeekPov(MatchData.LoadBundled(),player,at,103)):pack is {BuiltIn:false}?clip.SeekWorld(at):clip.Seek(at);
   var frame=FrameAt(timeMs);
   packGpu?.SetReplayFrame(frame);
   viewer.Left=NativePlacement.Left;viewer.Top=NativePlacement.Top;viewer.Width=1280;viewer.Height=840;viewer.Show();
   var gpu=packGpu??(viewer as NativeStageWindow)?.GpuViewport??throw new InvalidOperationException("GPU replay preview missing.");
   for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
   var clock=System.Diagnostics.Stopwatch.StartNew();var progress=Path.ChangeExtension(output,".progress.txt");

   // MVM_TRACE_CAMERA="x,y,z,yaw,pitch,fov" or MVM_TRACE_CAMERA_ANGLES="yaw,pitch,fov" (keeps the recorded position): look-development shots only
   double[]? V(string n)=>Environment.GetEnvironmentVariable(n)?.Split(',').Select(x=>double.Parse(x,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
   if(V("MVM_TRACE_CAMERA") is {Length:6} c)frame=frame with{Camera=new CameraPose(c[0],c[1],c[2],c[3],c[4],0,c[5])};else if(V("MVM_TRACE_CAMERA_ANGLES") is {Length:3} g)frame=frame with{Camera=frame.Camera with{Yaw=g[0],Pitch=g[1],Fov=g[2]}};
   if(Environment.GetEnvironmentVariable("MVM_TRACE_LOW_NOISE")=="1")RenderSettings.Composition=RenderSettings.Composition with{LowNoiseSampling=true};// look-development stills only
   // MVM_TRACE_COMPOSITION=<scene/look json>, MVM_TRACE_RASTER=1 (the export raster renderer instead of the tracer): look-development stills only
   if(Environment.GetEnvironmentVariable("MVM_TRACE_COMPOSITION") is {Length:>0} look)RenderSettings.Composition=System.Text.Json.JsonSerializer.Deserialize<CompositionSettings>(File.ReadAllText(look),new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
   // MVM_TRACE_PROJECT=<project.mvmcine>: that project's look and scene objects (spray paint, lights, props), as the Studio would render
   // them at this time without its scene keys; MVM_TRACE_WHITE=<0..1> then sets White world. Look-development stills only.
   if(Environment.GetEnvironmentVariable("MVM_TRACE_PROJECT") is {Length:>0} project)
   {
    using var doc=System.Text.Json.JsonDocument.Parse(File.ReadAllText(project));var options=new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive=true};
    var composed=doc.RootElement.TryGetProperty("Composition",out var ce)?System.Text.Json.JsonSerializer.Deserialize<CompositionSettings>(ce.GetRawText(),options)!:new CompositionSettings();
    var objects=doc.RootElement.TryGetProperty("SceneObjects",out var oe)&&oe.ValueKind==System.Text.Json.JsonValueKind.Array?System.Text.Json.JsonSerializer.Deserialize<SceneObject[]>(oe.GetRawText(),options):null;
    SceneObjects.Validate(objects);RenderSettings.Composition=composed with{Objects=objects};
   }
   if(double.TryParse(Environment.GetEnvironmentVariable("MVM_TRACE_WHITE"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var whiteWorld))RenderSettings.Composition=RenderSettings.Composition with{WhiteWorldAmount=Math.Clamp(whiteWorld,0,1)};
   // MVM_BENCH_FRAMES=N [MVM_BENCH_FPS=60]: trace N consecutive frames in this one process, as a sequence render does, and record each
   // frame's wall time and tracer breakdown in <output>.bench.json (performance measurement only).
   if(int.TryParse(Environment.GetEnvironmentVariable("MVM_BENCH_FRAMES"),out var benchFrames)&&benchFrames>1)
   {
    var fps=double.TryParse(Environment.GetEnvironmentVariable("MVM_BENCH_FPS"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var benchFps)?benchFps:60;var bench=new List<object>();var whole=System.Diagnostics.Stopwatch.StartNew();
    for(var i=0;i<benchFrames;i++)
    {
     var at=timeMs+(long)Math.Round(i*1000/fps);var f=FrameAt(at);if(V("MVM_TRACE_CAMERA") is {Length:6} bc)f=f with{Camera=new CameraPose(bc[0],bc[1],bc[2],bc[3],bc[4],0,bc[5])};packGpu?.SetReplayFrame(f);
     var one=System.Diagnostics.Stopwatch.StartNew();_=await gpu.CapturePathTracedFrameAsync(f,width,height,samples).WaitAsync(TimeSpan.FromHours(1));bench.Add(new{TimeMs=at,Seconds=one.Elapsed.TotalSeconds,gpu.TraceMetrics});
    }
    File.WriteAllText(output+".bench.json",System.Text.Json.JsonSerializer.Serialize(new{Frames=benchFrames,Fps=fps,Width=width,Height=height,Samples=samples,TotalSeconds=whole.Elapsed.TotalSeconds,gpu.TraceBuildMs,Gpu=gpu.GpuName,PerFrame=bench},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
   }
   InitProfile.Mark("trace probe capture begin");var pixels=Environment.GetEnvironmentVariable("MVM_TRACE_RASTER")=="1"?await gpu.CaptureExportFrameAsync(frame,width,height,CancellationToken.None,composition:RenderSettings.Composition):await gpu.CapturePathTracedFrameAsync(frame,width,height,samples,n=>{try{File.WriteAllText(progress,$"{n}/{samples} {clock.Elapsed.TotalSeconds:F0}s");}catch(IOException){}}).WaitAsync(TimeSpan.FromHours(4));
   var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(output,encoder.Save);
   File.WriteAllText(Path.ChangeExtension(output,".json"),System.Text.Json.JsonSerializer.Serialize(new{TimeMs=timeMs,frame.Camera,Width=width,Height=height,Samples=samples,Seconds=clock.Elapsed.TotalSeconds,gpu.TraceTriangles,gpu.TraceBvhNodes,gpu.TraceBuildMs,gpu.TraceCompileMs,gpu.TraceMetrics,Gpu=gpu.GpuName,BuildSha256=ProjectSession.Hash(typeof(FrameRender).Assembly.Location),SourceReplaySha256=ReplayPacks.Active.ReplaySha256,SceneSha256=gpu.SourceScene.SourceSha256,Flags=new[]{"MVM_RENDER_NO_VIEWMODEL","MVM_SOURCE_SURFACE_ALPHA_OFF","MVM_TRACE_ADAPTIVE_OFF","MVM_TRACE_FAST_BVH","MVM_TRACE_PACKED_TRIANGLES","MVM_TRACE_REGISTER_TRAVERSAL","MVM_TRACE_NEAR_CULL","MVM_TRACE_REGISTER_SHADOW","MVM_TRACE_SPECIALIZE","MVM_TRACE_LOCAL_STACK","MVM_TRACE_LOW_NOISE","MVM_TRACE_WIDE_BVH","MVM_TRACE_SAMPLE_FINISH"}.ToDictionary(n=>n,Environment.GetEnvironmentVariable)},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
  }
  finally{packGpu?.Stop();viewer.Close();}
 }
 // --dump-world-presentation <replay.vrf> <new.json>: CPU only. Every death's corpse placement and every Jett knife path on the real map.
 public static async Task DumpWorldPresentationAsync(string replay,string output)
 {
  if(File.Exists(output))throw new IOException("Output must be new.");var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  var match=MatchData.LoadBundled();var players=RecordedPlayers.LoadBundled();var clock=System.Diagnostics.Stopwatch.StartNew();
  double[] Cam(System.Windows.Media.Media3D.Point3D p,double radius){var c=WorldRays.Current!.ClearView(p,radius);return[c.X,c.Y,c.Z];}
  var deaths=match.Kills.Select(k=>{var s=players.AnimationAt(k.Victim,k.TimeMs+3000)??players.AnimationAt(k.Victim,k.TimeMs+1500);var o=s?.CorpseOffset??default;var r=s is null?default:RecordedPlayers.PresentationRoot(s);var b=players.BoneFrameAt(k.Victim,k.TimeMs+3000,"Spine2")?.Origin??r;return new{BodyX=b.X,BodyY=b.Y,BodyZ=b.Z,k.TimeMs,k.Victim,Agent=match.Players[k.Victim].AgentCodename,Clip=s?.DeathClip,Yaw=s?.Sample.ViewYawDeg??0,RootX=r.X,RootY=r.Y,RootZ=r.Z,OffsetX=o.X,OffsetY=o.Y,OffsetZ=o.Z,Moved=o.Length,Camera=Cam(b,340)};}).ToArray();
  var solve=clock.Elapsed.TotalSeconds;var knives=HavenJettKnives.All().Select(k=>new{k.Index,k.Player,k.StartMs,k.Slot,k.Fan,k.Victim,StartX=k.Start.X,StartY=k.Start.Y,StartZ=k.Start.Z,EndX=k.End.X,EndY=k.End.Y,EndZ=k.End.Z,k.FlightSeconds,k.EndBasis,Camera=Cam(k.At(k.FlightSeconds/2),420)}).ToArray();
  var abilities=RecordedAbilityEffects.LoadBundled().Effects.Where(e=>e.Path.Contains("/Ability_",StringComparison.Ordinal)).Select(e=>new{e,Sample=match.Sample(e.Player,e.TimeMs+350)}).Where(x=>x.Sample is {Alive:true}).GroupBy(x=>match.Players[x.e.Player].AgentCodename+"/"+x.e.Path.Split('/')[^2]).Select(g=>{var x=g.ElementAt(g.Count()/2);var p=x.Sample!.Value.NativeRootCm;return new{Key=g.Key,x.e.Player,x.e.TimeMs,x.e.Path,Count=g.Count(),X=p.X,Y=p.Y,Z=p.Z,Camera=Cam(p,360)};}).ToArray();
  File.WriteAllText(output,System.Text.Json.JsonSerializer.Serialize(new{SolveSeconds=solve,Deaths=deaths,Knives=knives,Abilities=abilities},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
 }
 // Review cameras: for each "player:ms" a clear-view camera on that player's presentation root (look-development stills only).
 public static async Task DumpPlayerCamerasAsync(string replay,string output,string list)
 {
  if(File.Exists(output))throw new IOException("Output must be new.");var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);var players=RecordedPlayers.LoadBundled();
  var rows=list.Split(';',StringSplitOptions.RemoveEmptyEntries).Select(e=>{var p=e.Split(':');var who=int.Parse(p[0],System.Globalization.CultureInfo.InvariantCulture);var t=long.Parse(p[1],System.Globalization.CultureInfo.InvariantCulture);
   var s=players.AnimationAt(who,t);if(s is null)return null;var r=RecordedPlayers.PresentationRoot(s);var chest=r+new System.Windows.Media.Media3D.Vector3D(0,0,120);var c=WorldRays.Current!.ClearView(chest,260);
   return new{Player=who,TimeMs=t,Chest=new[]{chest.X,chest.Y,chest.Z},Camera=new[]{c.X,c.Y,c.Z},s.Sample.ViewYawDeg};}).ToArray();
  File.WriteAllText(output,System.Text.Json.JsonSerializer.Serialize(rows,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
 }
 // Body placement probe for one death (victim, time): recorded feet, the solved offset, and ray distances around the body.
 public static async Task ProbeCorpseAsync(string replay,string output,int victim,long timeMs)
 {
  if(File.Exists(output))throw new IOException("Output must be new.");var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);var rays=WorldRays.Current!;
  var players=RecordedPlayers.LoadBundled();var s=players.AnimationAt(victim,timeMs+3000)!;var feet=RecordedPlayers.PresentationRoot(s)-s.CorpseOffset;
  object Ring(double h){var at=feet+new System.Windows.Media.Media3D.Vector3D(0,0,h);return Enumerable.Range(0,12).Select(i=>{var a=i*Math.PI/6;return rays.First(at,new(Math.Cos(a),Math.Sin(a),0),400);}).ToArray();}
  var down=rays.First(feet+new System.Windows.Media.Media3D.Vector3D(0,0,100),new(0,0,-1),900);var up=rays.First(feet+new System.Windows.Media.Media3D.Vector3D(0,0,5),new(0,0,1),900);
  var root=RecordedPlayers.PresentationRoot(s);var torso=new[]{"Pelvis","Spine1","Spine2","Spine3","Spine4","Neck","Head"}.Select(n=>players.BoneFrameAt(victim,timeMs+3000,n)?.Origin).OfType<System.Windows.Media.Media3D.Point3D>().Select(p=>p-root).ToArray();
  var travel=new System.Windows.Media.Media3D.Vector3D(torso.Average(v=>v.X),torso.Average(v=>v.Y),0);var slide=travel.Length;var dir=travel/Math.Max(slide,1e-6);
  var slideHits=new[]{40d,80d}.Select(h=>rays.First(feet+new System.Windows.Media.Media3D.Vector3D(0,0,h),dir,slide+40)).ToArray();
  File.WriteAllText(output,System.Text.Json.JsonSerializer.Serialize(new{Slide=slide,SlideDir=new[]{dir.X,dir.Y},SlideHits=slideHits,Torso=torso.Select(v=>new[]{v.X,v.Y,v.Z}).ToArray(),Feet=new[]{feet.X,feet.Y,feet.Z},Offset=new[]{s.CorpseOffset.X,s.CorpseOffset.Y,s.CorpseOffset.Z},Ring30=Ring(30),Ring100=Ring(100),Ring60=Ring(60),DownFromCapsule=down,UpFromFeet=up},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
 }
 // Flower bloom placement for every recorded death: sites, rays and bake time, or the reason a death has none.
 public static async Task DumpFlowerBloomAsync(string replay,string output)
 {
  if(File.Exists(output))throw new IOException("Output must be new.");var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  var match=MatchData.LoadBundled();var players=RecordedPlayers.LoadBundled();var settings=new FlowerBloom.Settings{Enabled=true};
  var rows=match.Kills.Select(k=>{var b=FlowerBloom.Bake(WorldRays.Current!,players,k.Victim,k.TimeMs,settings);return new{k.TimeMs,k.Victim,Agent=match.Players[k.Victim].AgentCodename,Sites=b?.Sites.Length??0,Flowers=b?.Sites.Count(s=>s.Kind==0)??0,Climbing=b?.Sites.Count(s=>s.N.Z<.5)??0,Rays=b?.Rays??0,Ms=b?.Milliseconds??0,Reason=b is null?FlowerBloom.LastReason:null};}).ToArray();
  File.WriteAllText(output,System.Text.Json.JsonSerializer.Serialize(new{Deaths=rows,WithSites=rows.Count(r=>r.Sites>0),MeanMs=rows.Where(r=>r.Sites>0).Select(r=>r.Ms).DefaultIfEmpty().Average(),MaxMs=rows.Select(r=>r.Ms).DefaultIfEmpty().Max()},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
 }
 public static async Task RunAsync(string output,long timeMs,int width,int height)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Frame render output must be new.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1 or attach a secondary display.");
  if(width is <16 or >3840||height is <16 or >2160)throw new ArgumentOutOfRangeException(nameof(width),"Frame size must be within 3840x2160.");
  var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);
  var viewer=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
  try
  {
   viewer.ShowActivated=false;viewer.ShowInTaskbar=false;viewer.WindowStartupLocation=System.Windows.WindowStartupLocation.Manual;
   viewer.Left=NativePlacement.Left;viewer.Top=NativePlacement.Top;viewer.Width=1280;viewer.Height=840;viewer.Show();
   var gpu=viewer.GpuViewport??throw new InvalidOperationException("GPU replay preview missing.");
   for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
   ((Slider)viewer.FindName("SceneTimeline")).Value=timeMs;
   var start=gpu.RenderCallbacks;for(var tries=0;tries<100&&gpu.RenderCallbacks<start+5;tries++)await Task.Delay(50);
   var pixels=await gpu.CaptureExportFrameAsync(clip.Seek(timeMs),width,height,CancellationToken.None,includeFirstPersonOverlay:Environment.GetEnvironmentVariable("MVM_RENDER_NO_VIEWMODEL")!="1").WaitAsync(TimeSpan.FromSeconds(60));
   var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
   var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(output,encoder.Save);
  }
  finally{viewer.Close();}
 }
}
