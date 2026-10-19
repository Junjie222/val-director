using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-native-vfx <new-dir> [all|sova|reyna]: the native ability VFX bundle on recorded actors, off-screen with the real GPU
// renderer. Checks the bundle identity and evaluator determinism, the inferred projectile flight meeting the recorded launch and
// impact, and that native parts draw (raster and traced) where the recorded actors are: Sova's recon bolt in flight, stuck and
// pinging; Reyna's Dismiss body (native material translation) and her first-person Dismiss screen particles. Saves same-camera
// on/off screenshots for review.
static class NativeVfxVerification
{
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>6)n++;return n;}
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static Point3D Native(Point3D ue)=>new(ue.X,-ue.Y,ue.Z);
 static string Signature(IReadOnlyList<NativeVfxScene.Part> parts)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(parts.SelectMany(p=>p.Vertices.SelectMany(BitConverter.GetBytes)).ToArray()));
 // --dump-native-vfx <new.json> <ms>: every recorded actor active at that time, its native components and what each particle
 // system evaluates to (per emitter: kind, live particles, surface), for diagnosing the presentation without the GPU.
 internal static void Dump(string file,long timeMs)
 {
  if(File.Exists(file))throw new IOException("Dump output must be new.");var vfx=NativeVfx.LoadBundled();var data=AbilityData.LoadBundled();var actors=new List<object>();
  foreach(var o in data.WorldObjects.Where(o=>o.Kind is "world_object" or "projectile" or "ability_pawn"&&timeMs>=o.StartMs&&timeMs<o.EndMsExclusive+3000))
  {
   var actor=vfx.ActorFor(o.ClassPath);var comps=new List<object>();
   foreach(var c in actor?.Components??[])
   {
    var system=vfx.System(c.Particle);var age=(timeMs-o.StartMs)/1000d;var stop=(o.EndMsExclusive-o.StartMs)/1000d;
    var emitters=system?.Emitters.Select(e=>{var live=vfx.Evaluate(new(system.Path,[e],0),age,o.ActorGuid,stop);return new{e.Index,e.Name,e.Kind,e.Duration,e.Loops,e.Delay,e.MaxLife,e.KillOnCompleted,e.Material,Surface=vfx.SurfaceFor(e.Material)?.TextureParameter,e.Mesh,Live=live.Count,Alpha=live.Select(x=>x.A).DefaultIfEmpty().Max()};}).ToArray();
    comps.Add(new{c.Name,c.Type,c.Visible,c.AutoActivate,c.Mesh,MeshLoaded=c.Mesh is null?(bool?)null:vfx.Mesh(c.Mesh) is not null,c.Particle,SystemFound=system is not null,Disabled=system?.Disabled,Emitters=emitters});
   }
   actors.Add(new{o.ActorGuid,o.ClassPath,o.Kind,o.StartMs,o.EndMsExclusive,Resolved=actor is not null,Components=comps});
  }
  var hud=new List<object>();
  foreach(var e in data.EquipmentIntervals.Where(e=>e.ClassName=="Ability_Vampire_E_Escape"&&timeMs>=e.StartMs&&timeMs<e.EndMsExclusive+3000))
  {
   if(vfx.ActorFor("/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_E_Escape_Active") is not { } fxc)continue;var age=(timeMs-e.StartMs)/1000d;var stop=(e.EndMsExclusive-e.StartMs)/1000d;
   foreach(var h in fxc.HudParticles)
   {
    var system=vfx.System(h.Particle);
    hud.Add(new{e.Player,h.Component,h.Particle,h.Offset,h.Socket,h.Camera,Found=system is not null,Disabled=system?.Disabled,Emitters=system?.Emitters.Select(x=>{var live=vfx.Evaluate(new(system.Path,[x],0),age,7,stop);return new{x.Name,x.Kind,x.Duration,x.Delay,x.MaxLife,x.Material,Surface=vfx.SurfaceFor(x.Material)?.TextureParameter,x.Mesh,Live=live.Count,Alpha=live.Select(q=>q.A).DefaultIfEmpty().Max(),Size=live.Select(q=>q.Size.X).DefaultIfEmpty().Max()};}).ToArray()});
   }
  }
  var frame=new ReplayFrame(timeMs,new CameraPose(0,0,0,0,0,0,90),0,0,false,false,"dump");var notes=new List<string>();var parts=NativeVfxScene.World(frame,notes);
  File.WriteAllText(file,JsonSerializer.Serialize(new{TimeMs=timeMs,Parts=parts.Count,Sources=parts.GroupBy(p=>p.Source).Select(g=>new{Source=g.Key,Count=g.Count()}).ToArray(),Notes=notes,Hud=hud,Actors=actors},new JsonSerializerOptions{WriteIndented=true,NumberHandling=System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals}));
 }
 // --capture-native-gallery <new-dir>: one same-style frame per recorded ability actor class (first instance; a chase camera beside
 // projectiles, an elevated three-quarter view of world actors), raster and traced, plus gallery.json naming each class's agent,
 // time and what was drawn. For review of every agent's native presentation.
 public static async Task GalleryAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Gallery output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var data=AbilityData.LoadBundled();var vfx=NativeVfx.LoadBundled();var entries=new List<object>();var spp=int.TryParse(Environment.GetEnvironmentVariable("MVM_CAPTURE_SPP"),out var n)?n:48;
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Native VFX gallery",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SetViewportMode(ViewportDisplayMode.Lit);w.SelectTab(0);var index=0;
   foreach(var group in data.WorldObjects.Where(o=>o.Kind is "world_object" or "projectile" or "ability_pawn"&&vfx.ActorFor(o.ClassPath) is {Components.Length:>0}).GroupBy(o=>o.ClassPath).OrderBy(g=>g.Key,StringComparer.Ordinal))
   {
    var o=group.OrderByDescending(x=>x.EndMsExclusive-x.StartMs).First();long t;Point3D target;Point3D from;
    if(o.Kind=="projectile"&&NativeVfxScene.ImpactFor(data,o) is { } impact)
    {
     t=o.StartMs+(long)((impact.StartMs-o.StartMs)*.5);var at=NativeVfxScene.Flight(o,impact,(t-o.StartMs)/1000d);target=Native(at.Position);var dir=Native((Point3D)NativeVfx.RotateUe(new(1,0,0),at.Rotation))-new Point3D();dir.Normalize();
     var side=Vector3D.CrossProduct(dir,new(0,0,1));if(side.LengthSquared<1e-6)side=new(0,1,0);side.Normalize();from=target-dir*110+side*55+new Vector3D(0,0,22);
    }
    else if(o.Kind=="projectile")continue;
    else
    {
     // the owner's recorded POV camera when the ability was placed (it had line of sight), moved to at most 9 m from the actor
     t=o.StartMs+Math.Min(1200,(o.EndMsExclusive-o.StartMs)/2);target=new(o.LocationCm.X,o.LocationCm.Y,o.LocationCm.Z+60);var owner=NativeVfxScene.OwnerOf(o);
     var cast=owner>=0?MatchData.LoadBundled().PovCamera(owner,o.StartMs,90):null;
     if(cast is { } c){var eye=new Point3D(c.X,c.Y,c.Z+40);var away=eye-target;var d=away.Length;if(d>900){away.Normalize();eye=target+away*900;}else if(d<250){away.Normalize();eye=target+away*250;}from=eye;}
     else from=new(o.LocationCm.X+420,o.LocationCm.Y-320,o.LocationCm.Z+300);
    }
    // candidate cameras (owner's cast view or chase cam first, then high diagonals and top-down); keep the one where switching the
    // native effects off changes the most pixels, i.e. where the effect is actually in view
    var candidates=new List<Point3D>{from};if(o.Kind!="projectile")foreach(var (dx,dy,dz) in new[]{(650.0,-500.0,520.0),(-650.0,500.0,520.0),(500.0,650.0,520.0),(-500.0,-650.0,520.0),(120.0,90.0,1300.0)})candidates.Add(new(target.X+dx,target.Y+dy,target.Z+dz));
    var best=(Pose:ReynaKitVerification.LookAt(from,target,70),Changed:-1);
    foreach(var c in candidates)
    {
     var pose=ReynaKitVerification.LookAt(c,target,70);w.SetFreePoseForChecks(pose);Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);w.SeekTo(t);await Settle();var on=await w.Gpu.CaptureGpuPixelsAsync();
     Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF","1");w.SeekTo(t+1);await Settle();var off=await w.Gpu.CaptureGpuPixelsAsync();Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);
     var changed=Changed(on.Pixels,off.Pixels);if(changed>best.Changed)best=(pose,changed);
    }
    w.SeekTo(t);w.SetFreePoseForChecks(best.Pose);await Settle();var raster=await w.Gpu.CaptureGpuPixelsAsync();var name=$"{++index:00}-{o.ClassPath.Split('/')[^1]}";
    Save(raster.Pixels,raster.Width,raster.Height,Path.Combine(root,name+".png"));var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);Save(traced,960,540,Path.Combine(root,name+"-traced.png"));
    entries.Add(new{File=name,o.ClassPath,o.Kind,o.ActorGuid,TimeMs=t,Parts=w.Gpu.LastNativeVfxParts,VisiblePixels=best.Changed,Sources=w.Gpu.LastNativeVfxSources.ToArray()});
   }
  }
  finally{File.WriteAllText(Path.Combine(root,"gallery.json"),JsonSerializer.Serialize(new{Entries=entries,Evidence=NativeVfx.Evidence},new JsonSerializerOptions{WriteIndented=true}));w.StopPlayback();w.AbortOpen();}
 }
 public static async Task RunAsync(string root,string mode)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Native VFX verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  Require(NativeVfx.Available&&NativeVfxScene.Enabled,"The native VFX bundle is present and hash-checked");var vfx=NativeVfx.LoadBundled();
  stats["Bundle"]=new{vfx.ActorCount,vfx.SystemCount,vfx.EmitterCount,vfx.UnsupportedEmitters,vfx.MeshCount};
  var data=AbilityData.LoadBundled();var match=MatchData.LoadBundled();var spp=int.TryParse(Environment.GetEnvironmentVariable("MVM_CAPTURE_SPP"),out var n)?n:64;
  var proj=data.WorldObjects.Where(o=>o.ClassPath.EndsWith("Projectile_Hunter_Q_RevealBolt",StringComparison.Ordinal)).OrderBy(o=>o.StartMs).First(o=>NativeVfxScene.ImpactFor(data,o) is not null);var impact=NativeVfxScene.ImpactFor(data,proj)!;var T=(impact.StartMs-proj.StartMs)/1000d;
  var launch=NativeVfxScene.Flight(proj,impact,0);var land=NativeVfxScene.Flight(proj,impact,T);
  Require((Native(launch.Position)-proj.LocationCm).Length<1&&(Native(land.Position)-impact.LocationCm).Length<1,"The inferred recon-bolt flight starts at the recorded launch and ends at the recorded impact actor at its recorded time");
  Require(Math.Abs(((launch.Rotation.Y-proj.YawDeg)%360+540)%360-180)<4,"The flight leaves along the recorded launch yaw");
  stats["SovaFlight"]=new{proj.ActorGuid,LaunchMs=proj.StartMs,ImpactMs=impact.StartMs,impact.ClassPath,launch.Basis};
  var mid=proj.StartMs+(long)((impact.StartMs-proj.StartMs)*.55);var frameA=new ReplayFrame(mid,new CameraPose(proj.LocationCm.X,proj.LocationCm.Y,proj.LocationCm.Z,0,0,0,90),0,0,false,false,"vfx-check");
  var first=NativeVfxScene.World(frameA);NativeVfxScene.World(frameA with{TimeMs=impact.StartMs+800});NativeVfxScene.World(frameA with{TimeMs=10});
  Require(first.Count>0&&Signature(first)==Signature(NativeVfxScene.World(frameA)),"Native parts exist mid-flight and re-seeking returns byte-identical geometry");
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Native VFX check",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();var passed=false;string? failure=null;
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  async Task<(byte[] On,byte[] Off,int W,int H,int Parts,int PovParts,string[] Sources)> Toggle(string variable)
  {
   // `variable` may name several switches (comma-separated); all are set for the "off" frame.
   var names=variable.Split(',');void Set(string? v){foreach(var n in names)Environment.SetEnvironmentVariable(n,v);}
   var t0=w.TimeMs;Set(null);w.SeekTo(t0);await Settle();var on=await w.Gpu.CaptureGpuPixelsAsync();var parts=w.Gpu.LastNativeVfxParts;var pov=w.Gpu.LastPovNativeVfxParts;var sources=w.Gpu.LastNativeVfxSources.ToArray();
   Set("1");w.SeekTo(t0+1);await Settle();var off=await w.Gpu.CaptureGpuPixelsAsync();Set(null);w.SeekTo(t0);await Settle();return(on.Pixels,off.Pixels,on.Width,on.Height,parts,pov,sources);
  }
  async Task<int> Shot(string name,string toggle,int minimum,string label)
  {
   var r=await Toggle(toggle);Save(r.On,r.W,r.H,Path.Combine(root,name+"-on.png"));Save(r.Off,r.W,r.H,Path.Combine(root,name+"-off.png"));var changed=Changed(r.On,r.Off);
   var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);Save(traced,960,540,Path.Combine(root,name+"-traced.png"));
   stats[name]=new{w.TimeMs,Changed=changed,r.Parts,r.PovParts,Sources=r.Sources};Require(changed>=minimum,label);return changed;
  }
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SetViewportMode(ViewportDisplayMode.Lit);
   if(mode is "all" or "sova")
   {
    // recon bolt in flight, from a chase camera beside its inferred path
    w.SelectTab(0);w.SeekTo(mid);var at=NativeVfxScene.Flight(proj,impact,(mid-proj.StartMs)/1000d);var arrow=Native(at.Position);var dir=Native((Point3D)NativeVfx.RotateUe(new(1,0,0),at.Rotation))-new Point3D();dir.Normalize();
    var side=Vector3D.CrossProduct(dir,new(0,0,1));if(side.LengthSquared<1e-6)side=new(0,1,0);side.Normalize();w.SetFreePoseForChecks(ReynaKitVerification.LookAt(arrow-dir*170+side*110+new Vector3D(0,0,35),arrow,70));
    await Shot("sova-bolt-flight","MVM_NATIVE_VFX_OFF",40,"The recon bolt's native meshes and trail draw on its inferred flight path");
    // stuck bolt right after the recorded impact
    // the longest-lived stuck bolt (its glows fade in over the first second of emitter time)
    var stuck=data.WorldObjects.Where(o=>o.ClassPath.EndsWith("GameObject_Hunter_Q_SonarBolt",StringComparison.Ordinal)).OrderByDescending(o=>o.EndMsExclusive-o.StartMs).First();w.SeekTo(stuck.StartMs+1300);var bolt=stuck.LocationCm;w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(bolt.X+190,bolt.Y-140,bolt.Z+90),new Point3D(bolt.X,bolt.Y,bolt.Z+15),60));
    await Shot("sova-bolt-stuck","MVM_NATIVE_VFX_OFF",40,"The stuck bolt and its native impact effect draw at the recorded impact actor");
    // sonar ping expanding from the bolt
    var ping=data.WorldObjects.Where(o=>o.ClassPath.EndsWith("GameObject_Hunter_Q_SonarPing",StringComparison.Ordinal)&&o.StartMs>=stuck.StartMs).OrderBy(o=>o.StartMs).First();w.SeekTo(ping.StartMs+700);
    w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(ping.LocationCm.X+1500,ping.LocationCm.Y-1100,ping.LocationCm.Z+1600),ping.LocationCm,80));
    await Shot("sova-sonar-ping","MVM_NATIVE_VFX_OFF",400,"The native sonar grid mesh expands from the recorded ping actor");
   }
   if(mode is "all" or "reyna")
   {
    var dismiss=AgentKitStates.All().Where(x=>x.Kind=="dismiss").First(x=>match.Sample(x.Player,(x.StartMs+x.EndMs)/2) is {Alive:true});var t=(dismiss.StartMs+dismiss.EndMs)/2;
    w.SelectTab(0);w.SeekTo(t);var root3=match.Sample(dismiss.Player,t)!.Value.NativeRootCm;w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(root3.X+230,root3.Y+200,root3.Z+110),new Point3D(root3.X,root3.Y,root3.Z+20),60));
    Require(GpuWorldRenderer.DismissFx() is not null,"The native 3P_Vampire_E_FX instance parameters are bundled");stats["DismissMaterial"]=GpuWorldRenderer.DismissFx()!;
    await Shot("reyna-dismiss-3p","MVM_AGENT_STATES_OFF",300,"Reyna's Dismiss body draws with the native material translation inside the recorded window");
    w.SelectPlayer(dismiss.Player);w.SelectTab(1);w.SeekTo(dismiss.StartMs+200);
    await Shot("reyna-dismiss-pov-start","MVM_NATIVE_VFX_OFF,MVM_AGENT_STATES_OFF",2000,"Her POV shows the native Dismiss screen particles as it starts");
    w.SeekTo(dismiss.StartMs+900);await Shot("reyna-dismiss-pov","MVM_NATIVE_VFX_OFF,MVM_AGENT_STATES_OFF",2000,"Her POV keeps the native Dismiss screen effect through the window");
   }
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);Environment.SetEnvironmentVariable("MVM_AGENT_STATES_OFF",null);
   File.WriteAllText(Path.Combine(root,"native-vfx-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Complete=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(NativeVfxVerification).Assembly.Location),Checks=checks,Stats=stats,Evidence=NativeVfx.Evidence},new JsonSerializerOptions{WriteIndented=true}));
   w.StopPlayback();w.AbortOpen();
  }
 }
}
