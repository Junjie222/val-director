using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-native-vfx <new-dir> [all|sova|reyna]: the native ability VFX bundle on recorded actors, off-screen with the real GPU
// renderer. Checks the bundle identity and evaluator determinism, the inferred projectile flight meeting the recorded launch and
// impact, and that native parts draw (raster and traced) where the recorded actors are: Sova's recon bolt in flight, stuck and
// pinging; Reyna's Dismiss body (native material translation) and her first-person Dismiss screen particles; mesh vertex colours
// (StaticMeshColor/Alpha_aToggle) and the recon bolt's native blend override. Saves same-camera on/off screenshots for review.
// Modes: all, sova, reyna, vertex-colour, smokes, smoke-modes (NativeSmokeVerification.cs).
static partial class NativeVfxVerification
{
 static int Changed(byte[] a,byte[] b,int threshold=6){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>threshold)n++;return n;}
 // BGRA pixels of `a` that differ from `b` (by more than threshold) and pass test(r,g,b) on `a`.
 static int ChangedWhere(byte[] a,byte[] b,Func<int,int,int,bool> test,int threshold=6){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>threshold&&test(a[i+2],a[i+1],a[i]))n++;return n;}
 static int Count(byte[] a,Func<int,int,int,bool> test){var n=0;for(var i=0;i<a.Length;i+=4)if(test(a[i+2],a[i+1],a[i]))n++;return n;}
 static bool Blue(int r,int g,int b)=>b-r>=60&&b>=120;
 static bool WhiteHot(int r,int g,int b)=>Math.Min(r,Math.Min(g,b))>=235;
 // A synthetic vertex-colour probe surface (white texture, no assets): unlit translucent unless told otherwise.
 static NativeVfx.Surface Probe(bool colour,bool alpha,string blend="EBlendMode::BLEND_Translucent",string shading="EMaterialShadingModel::MSM_Unlit")
  =>new("white","/Verification/VertexColourProbe",blend,shading,1,1,[255,255,255,255],1,1,new(1,1,1),false,"",colour,alpha);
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
    var emitters=system?.Emitters.Select(e=>{var live=vfx.Evaluate(new(system.Path,[e],0),age,o.ActorGuid,stop);var meshSections=vfx.Mesh(e.Mesh)?.Sections.Select(s=>{var mat=s.Slot<vfx.Mesh(e.Mesh)!.Slots.Length?vfx.Mesh(e.Mesh)!.Slots[s.Slot]:null;var sf=vfx.SurfaceFor(mat);return new{s.Slot,Material=mat,sf?.Blend,sf?.Shading,ColourStream=s.Colors is not null,sf?.VertexColor,sf?.VertexAlpha};}).ToArray();return new{e.Index,e.Name,e.Kind,e.Duration,e.Loops,e.Delay,e.MaxLife,e.KillOnCompleted,e.Material,Surface=vfx.SurfaceFor(e.Material)?.TextureParameter,e.Mesh,MeshSections=meshSections,Live=live.Count,Alpha=live.Select(x=>x.A).DefaultIfEmpty().Max()};}).ToArray();
    var sections=vfx.Mesh(c.Mesh)?.Sections.Select(s=>{var mesh=vfx.Mesh(c.Mesh)!;var mat=s.Slot<c.Materials.Length&&c.Materials[s.Slot] is { } over?over:s.Slot<mesh.Slots.Length?mesh.Slots[s.Slot]:null;var sf=vfx.SurfaceFor(mat);return new{s.Slot,Material=mat,sf?.Blend,sf?.Shading,ColourStream=s.Colors is not null,sf?.VertexColor,sf?.VertexAlpha};}).ToArray();
    comps.Add(new{c.Name,c.Type,c.Visible,c.AutoActivate,c.Mesh,MeshLoaded=c.Mesh is null?(bool?)null:vfx.Mesh(c.Mesh) is not null,Sections=sections,c.Particle,SystemFound=system is not null,Disabled=system?.Disabled,Emitters=emitters});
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
  File.WriteAllText(file,JsonSerializer.Serialize(new{TimeMs=timeMs,Parts=parts.Count,Sources=parts.GroupBy(p=>p.Source).Select(g=>new{Source=g.Key,Count=g.Count()}).ToArray(),Notes=notes,Hud=hud,Smokes=NativeVfxScene.SmokeReport(timeMs),Actors=actors},new JsonSerializerOptions{WriteIndented=true,NumberHandling=System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals}));
 }
 // --capture-native-gallery <new-dir>: one same-style frame per recorded ability actor class (longest-lived instance; a chase camera beside
 // projectiles, an elevated three-quarter view of world actors), raster and traced, plus gallery.json naming each class's agent,
 // time and what was drawn. For review of every agent's native presentation. Smoke zones and projectile cosmetic effects draw only for the
 // class's own instance (NativeVfxScene.SmokeOnly), so a nearby recorded smoke does not take over another class's camera choice; a smoke
 // zone is shown inside its intro loop, once formed, from the best of up to four recorded instances.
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
    // smoke zones are often thrown into cramped spots: up to four recorded instances are tried and the instance and camera that show the
    // most smoke win; other classes use their longest-lived instance
    var zone=vfx.ActorFor(group.Key) is { } za&&NativeVfxScene.IsSmokeZone(za)?za:null;var ordered=group.OrderByDescending(x=>x.EndMsExclusive-x.StartMs).ThenBy(x=>x.StartMs).ToList();
    (AbilityData.Object O,long T,CameraPose Pose,int Changed)? best=null;
    foreach(var o in zone is null?ordered.Take(1):ordered.Take(4))
    {
     long t;Point3D target;Point3D from;NativeVfxScene.SmokeOnly=o.ActorGuid;
     if(o.Kind=="projectile"&&NativeVfxScene.ImpactFor(data,o) is { } impact)
     {
      t=o.StartMs+(long)((impact.StartMs-o.StartMs)*.5);var at=NativeVfxScene.Flight(o,impact,(t-o.StartMs)/1000d);target=Native(at.Position);var dir=Native((Point3D)NativeVfx.RotateUe(new(1,0,0),at.Rotation))-new Point3D();dir.Normalize();
      var side=Vector3D.CrossProduct(dir,new(0,0,1));if(side.LengthSquared<1e-6)side=new(0,1,0);side.Normalize();from=target-dir*110+side*55+new Vector3D(0,0,22);
     }
     else if(o.Kind=="projectile")continue;
     else
     {
      // the owner's recorded POV camera when the ability was placed (it had line of sight), moved to at most 9 m from the actor;
      // smoke zones: inside the intro loop (SmokeDelayTime + up to 3 s), where the smoke has formed
      var into=zone is null?1200:(long)((zone.Scalars["SmokeDelayTime"]+Math.Min(zone.Scalars["SmokeDuration"]/2,3))*1000);
      t=o.StartMs+Math.Min(into,(o.EndMsExclusive-o.StartMs)/2);target=new(o.LocationCm.X,o.LocationCm.Y,o.LocationCm.Z+60);var owner=NativeVfxScene.OwnerOf(o);
      var cast=owner>=0?MatchData.LoadBundled().PovCamera(owner,o.StartMs,90):null;
      if(cast is { } c){var eye=new Point3D(c.X,c.Y,c.Z+40);var away=eye-target;var d=away.Length;if(d>900){away.Normalize();eye=target+away*900;}else if(d<250){away.Normalize();eye=target+away*250;}from=eye;}
      else from=new(o.LocationCm.X+420,o.LocationCm.Y-320,o.LocationCm.Z+300);
     }
     // candidate cameras (owner's cast view or chase cam first, then high diagonals and top-down; smoke zones also the lower diagonals of
     // the smoke review); keep the one where switching the native effects off changes the most pixels, i.e. where the effect is in view
     var candidates=new List<Point3D>{from};if(o.Kind!="projectile")foreach(var (dx,dy,dz) in new[]{(650.0,-500.0,520.0),(-650.0,500.0,520.0),(500.0,650.0,520.0),(-500.0,-650.0,520.0),(120.0,90.0,1300.0)})candidates.Add(new(target.X+dx,target.Y+dy,target.Z+dz));
     if(zone is not null)foreach(var (dx,dy,dz) in new[]{(650.0,-500.0,240.0),(-650.0,500.0,240.0),(500.0,650.0,240.0),(-500.0,-650.0,240.0)})candidates.Add(new(target.X+dx,target.Y+dy,target.Z+dz));
     foreach(var c in candidates)
     {
      var pose=ReynaKitVerification.LookAt(c,target,70);w.SetFreePoseForChecks(pose);Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);w.SeekTo(t);await Settle();var on=await w.Gpu.CaptureGpuPixelsAsync();
      Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF","1");w.SeekTo(t+1);await Settle();var off=await w.Gpu.CaptureGpuPixelsAsync();Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);
      var changed=Changed(on.Pixels,off.Pixels);if(best is null||changed>best.Value.Changed)best=(o,t,pose,changed);
     }
    }
    if(best is not { } b)continue;NativeVfxScene.SmokeOnly=b.O.ActorGuid;
    w.SeekTo(b.T);w.SetFreePoseForChecks(b.Pose);await Settle();var raster=await w.Gpu.CaptureGpuPixelsAsync();var name=$"{++index:00}-{group.Key.Split('/')[^1]}";
    Save(raster.Pixels,raster.Width,raster.Height,Path.Combine(root,name+".png"));var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);Save(traced,960,540,Path.Combine(root,name+"-traced.png"));
    entries.Add(new{File=name,b.O.ClassPath,b.O.Kind,b.O.ActorGuid,TimeMs=b.T,Parts=w.Gpu.LastNativeVfxParts,VisiblePixels=b.Changed,Sources=w.Gpu.LastNativeVfxSources.ToArray()});
   }
  }
  finally{NativeVfxScene.SmokeOnly=0;File.WriteAllText(Path.Combine(root,"gallery.json"),JsonSerializer.Serialize(new{Entries=entries,Evidence=NativeVfx.Evidence},new JsonSerializerOptions{WriteIndented=true}));w.StopPlayback();w.AbortOpen();}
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
  // Same-camera close-up: raster native on/off plus traced native on/off; white-hot (min channel >= 235) and blue-dominant pixel
  // counts are native-on minus native-off.
  async Task<(int Changed,int WhiteHot,int TracedBlue)> CloseUp(string name)
  {
   var r=await Toggle("MVM_NATIVE_VFX_OFF");Save(r.On,r.W,r.H,Path.Combine(root,name+"-on.png"));Save(r.Off,r.W,r.H,Path.Combine(root,name+"-off.png"));
   var tracedOn=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);Save(tracedOn,960,540,Path.Combine(root,name+"-traced.png"));byte[] tracedOff;
   Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF","1");try{tracedOff=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);}finally{Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);}
   Save(tracedOff,960,540,Path.Combine(root,name+"-traced-off.png"));
   var result=(Changed(r.On,r.Off),Count(r.On,WhiteHot)-Count(r.Off,WhiteHot),Count(tracedOn,Blue)-Count(tracedOff,Blue));
   stats[name]=new{w.TimeMs,Changed=result.Item1,WhiteHot=result.Item2,TracedBlue=result.Item3,TracedWhiteHot=Count(tracedOn,WhiteHot)-Count(tracedOff,WhiteHot),r.Parts,Sources=r.Sources};return result;
  }
  // Mesh vertex colours: 0_GenericA01_MAT's StaticMeshColor_aToggle/StaticMeshAlpha_aToggle (default false) multiply by the mesh
  // vertex colour (inferred from the switch names; the graph is not exported). CPU: which bundle meshes carry a colour stream, which
  // materials switch it on, whether any drawable pair combines them, and the vertex encoding. GPU: synthetic vertex-coloured quads (no
  // assets) through raster and traced output. Same-camera close-ups of the recon bolt, whose look depends on its instance blend
  // override (Opaque), not on vertex colour: none of its meshes has a colour stream.
  async Task VertexColourAsync()
  {
   const string core="/Game/Characters/Hunter/S0/Ability_X/1P/Materials/Hunter_Q_Emissive_MI",shell="/Game/Characters/Hunter/S0/VFX/Models/Hunter_Q_Arrow_MI",boltMesh="/Game/Characters/Hunter/S0/VFX/Models/Hunter_Q_FX_Base_S0_Staticmesh";
   w.SelectTab(0);
   var stuck=data.WorldObjects.Where(o=>o.ClassPath.EndsWith("GameObject_Hunter_Q_SonarBolt",StringComparison.Ordinal)).OrderByDescending(o=>o.EndMsExclusive-o.StartMs).First();var bolt=stuck.LocationCm;
   // (a) colour streams
   var meshes=vfx.MeshPaths.Select(p=>(Path:p,Mesh:vfx.Mesh(p))).Where(m=>m.Mesh is not null).ToList();
   var coloured=meshes.Where(m=>m.Mesh!.Sections.Any(s=>s.Colors is not null)).Select(m=>m.Path).OrderBy(p=>p,StringComparer.Ordinal).ToArray();
   static bool Unorm(System.Numerics.Vector4 c)=>c.X is>=0 and<=1&&c.Y is>=0 and<=1&&c.Z is>=0 and<=1&&c.W is>=0 and<=1;
   var bubble=vfx.Mesh("/Game/Characters/AggroBot/S0/Ability_4/1P/Models/AB_AggroBot_S0_4_Bubbletov_Skelmesh");
   stats["VertexColourMeshes"]=new{Meshes=meshes.Count,WithColourStream=coloured.Length,Coloured=coloured,BubbleFirst=bubble?.Sections.FirstOrDefault()?.Colors?.FirstOrDefault().ToString(),BoltSections=vfx.Mesh(boltMesh)?.Sections.Length};
   Require(coloured.Length>0&&coloured.Length<meshes.Count&&meshes.All(m=>m.Mesh!.Sections.All(s=>s.Colors is null||s.Colors.Length==s.Positions.Length&&s.Colors.All(Unorm))),
    "Mesh COLOR_0 loads as UNORM vertex colour; an all-zero stream (CUE4Parse's placeholder for a mesh without colours) reads as absent, i.e. white");
   Require(bubble is not null&&bubble.Sections.All(s=>s.Colors?.All(c=>c==new System.Numerics.Vector4(0,1,0,1))==true)&&vfx.Mesh(boltMesh)?.Sections.All(s=>s.Colors is null)==true,
    "Gekko's Thrash bubble keeps its exported colour (0,1,0,1); the recon bolt mesh has no colour stream");
   // (b) materials that switch it on (bundle switches hold the instance overrides; the parent default is false)
   bool On(string m,string name)=>vfx.MaterialData(m) is { } d&&NativeVfx.Field(d,"switches") is {ValueKind:JsonValueKind.Object} s&&s.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.True;
   var toggled=vfx.MaterialPaths.Where(m=>On(m,"StaticMeshColor_aToggle")||On(m,"StaticMeshAlpha_aToggle")).OrderBy(m=>m,StringComparer.Ordinal).ToArray();
   Require(toggled.Contains(core)&&toggled.All(m=>vfx.SurfaceFor(m) is { } s&&s.VertexColor==On(m,"StaticMeshColor_aToggle")&&s.VertexAlpha==On(m,"StaticMeshAlpha_aToggle"))&&vfx.SurfaceFor(shell) is {VertexColor:false,VertexAlpha:false},
    "Materials translate the StaticMeshColor/StaticMeshAlpha switches (instance value, else the parent default false)");
   // (c) drawable mesh/material pairs that combine a colour stream with the switches: components (slot or override material) and mesh emitters
   var pairs=new SortedSet<string>(StringComparer.Ordinal);
   void Pair(string? meshPath,Func<NativeVfx.MeshSection,NativeVfx.MeshData,string?> material){if(vfx.Mesh(meshPath) is not { } mesh)return;foreach(var s in mesh.Sections)if(s.Colors is not null&&material(s,mesh) is { } m&&toggled.Contains(m))pairs.Add(meshPath+" / "+m);}
   static string? Slot(NativeVfx.MeshSection s,NativeVfx.MeshData mesh)=>s.Slot<mesh.Slots.Length?mesh.Slots[s.Slot]:null;
   foreach(var a in vfx.ActorPaths)if(vfx.ActorFor(a) is { } actor)foreach(var c in actor.Components)Pair(c.Mesh,(s,mesh)=>s.Slot<c.Materials.Length&&c.Materials[s.Slot] is { } over?over:Slot(s,mesh));
   foreach(var sp in vfx.SystemPaths)if(vfx.System(sp) is { } system)foreach(var e in system.Emitters.Where(e=>e.Kind=="mesh")){Pair(e.Mesh,(_,_)=>e.Material);Pair(e.Mesh,Slot);}
   var ping=data.WorldObjects.Where(o=>o.ClassPath.EndsWith("GameObject_Hunter_Q_SonarPing",StringComparison.Ordinal)&&o.StartMs>=stuck.StartMs).OrderBy(o=>o.StartMs).First();
   var probeFrame=new ReplayFrame(mid,new CameraPose(proj.LocationCm.X,proj.LocationCm.Y,proj.LocationCm.Z,0,0,0,90),0,0,false,false,"vfx-check");
   var drawn=new[]{mid,stuck.StartMs+1300,ping.StartMs+700}.SelectMany(t=>NativeVfxScene.World(probeFrame with{TimeMs=t})).ToList();
   Require(pairs.Count>0||drawn.All(p=>!p.VertexColor),"No bundled mesh with a colour stream uses a vertex-colour material, so no drawn part is vertex-coloured (the switches multiply by white)");
   // (d) vertex encoding (no assets): colour in slots 8..10, -1-alpha in slot 11; absent stream, switches off or lit -> (u,v,0,-1)
   var tri=new NativeVfx.MeshSection([new(0,0,0),new(10,0,0),new(0,10,0)],[new(0,0,1),new(0,0,1),new(0,0,1)],[new(.1,.2),new(.3,.4),new(.5,.6)],[0,1,2],0,[new(.25f,.5f,1,.5f),new(.25f,.5f,1,.5f),new(.25f,.5f,1,.5f)]);
   var enc=new List<NativeVfxScene.Part>();void Encode(NativeVfx.MeshSection s,NativeVfx.Surface f)=>NativeVfxScene.AddMesh(enc,s,Matrix3D.Identity,f,1,1,1,1,"check",new(0,0,-100),false,"check");
   Encode(tri,Probe(true,true));Encode(tri,Probe(false,false));Encode(tri,Probe(true,false));Encode(tri with{Colors=null},Probe(true,true));Encode(tri,Probe(true,true,"EBlendMode::BLEND_Opaque","EMaterialShadingModel::MSM_DefaultLit"));
   static float[] Aux(NativeVfxScene.Part p)=>p.Vertices[8..12];
   Require(Aux(enc[0]) is [.25f,.5f,1f,-1.5f]&&enc[0].VertexColor&&Aux(enc[1]) is [.1f,.2f,0f,-1f]&&!enc[1].VertexColor&&Aux(enc[2]) is [.25f,.5f,1f,-2f]&&enc[2].VertexColor
    &&Aux(enc[3]) is [.1f,.2f,0f,-1f]&&!enc[3].VertexColor&&Aux(enc[4]) is [.1f,.2f,0f,-1f]&&!enc[4].VertexColor&&enc[4].Lit,
    "Vertex-coloured unlit mesh parts encode colour in slots 8..10 and -1-alpha in slot 11; other parts keep (u,v,0,-1)");
   // same-camera close-ups (before/after evidence under any bundle): the bolt in flight, then the stuck bolt
   var at=NativeVfxScene.Flight(proj,impact,(mid-proj.StartMs)/1000d);var arrow=Native(at.Position);var dir=Native((Point3D)NativeVfx.RotateUe(new(1,0,0),at.Rotation))-new Point3D();dir.Normalize();
   var side=Vector3D.CrossProduct(dir,new(0,0,1));if(side.LengthSquared<1e-6)side=new(0,1,0);side.Normalize();w.SeekTo(mid);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(arrow-dir*45+side*30+new Vector3D(0,0,12),arrow,50));
   var flight=await CloseUp("sova-bolt-core");Require(flight.Changed>=40,"A same-camera close-up of the recon bolt in flight shows its native parts");
   w.SeekTo(stuck.StartMs+1300);var closePose=ReynaKitVerification.LookAt(new Point3D(bolt.X+57,bolt.Y-42,bolt.Z+27),new Point3D(bolt.X,bolt.Y,bolt.Z+5),50);w.SetFreePoseForChecks(closePose);
   var stuckCore=await CloseUp("sova-bolt-stuck-core");Require(stuckCore.Changed>=40,"A same-camera close-up of the stuck bolt shows its native impact parts");
   // (e) synthetic quads 30 cm in front of the stuck-bolt close-up camera: left white-emissive with vertex colour (0.1,1,0.1,1) -> green
   // (a hue absent from the blue-lit scene behind); right orange-emissive with vertex colour (1,1,1,0) -> hidden by vertex alpha.
   // Switches off: left white, right orange and opaque.
   var basis=NativeStage.CameraBasis(closePose);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var eyeN=new Point3D(closePose.X,closePose.Y,closePose.Z);
   static Point3D Ue(Point3D p)=>new(p.X,-p.Y,p.Z);
   NativeVfxScene.Part Quad(double offset,System.Numerics.Vector4 colour,bool switches,double r,double g,double b)
   {
    var c=eyeN+basis.Forward*30+right*offset;const double h=4;var nf=-basis.Forward;var nu=new Vector3D(nf.X,-nf.Y,nf.Z);var list=new List<NativeVfxScene.Part>();
    NativeVfxScene.AddMesh(list,new([Ue(c-right*h-basis.Up*h),Ue(c+right*h-basis.Up*h),Ue(c+right*h+basis.Up*h),Ue(c-right*h+basis.Up*h)],[nu,nu,nu,nu],[new(0,1),new(1,1),new(1,0),new(0,0)],[0,1,2,0,2,3],0,[colour,colour,colour,colour]),Matrix3D.Identity,Probe(switches,switches),r,g,b,1,"/Verification/VertexColourProbe",Ue(eyeN),false,"check");
    return list[0];
   }
   var green=new System.Numerics.Vector4(.1f,1,.1f,1);var clear=new System.Numerics.Vector4(1,1,1,0);
   static bool Orange(int r,int g,int b)=>r-b>=60&&r>=120;static bool Green(int r,int g,int b)=>g>=150&&g-r>=40&&g-b>=40;
   async Task<(byte[] Raster,byte[] Traced)> Capture(Func<ReplayFrame,IEnumerable<NativeVfxScene.Part>>? extra,string? name)
   {
    NativeVfxScene.CheckParts=extra;
    try{await Settle();var raster=await w.Gpu.CaptureGpuPixelsAsync();var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,Math.Min(spp,16));if(name is not null){Save(raster.Pixels,raster.Width,raster.Height,Path.Combine(root,name+".png"));Save(traced,960,540,Path.Combine(root,name+"-traced.png"));}return(raster.Pixels,traced);}
    finally{NativeVfxScene.CheckParts=null;}
   }
   var on=await Capture(_=>[Quad(-7,green,true,1,1,1),Quad(7,clear,true,1,.2,.05)],"vertex-colour-probe-on");var off=await Capture(_=>[Quad(-7,green,false,1,1,1),Quad(7,clear,false,1,.2,.05)],"vertex-colour-probe-switches-off");var none=await Capture(null,"vertex-colour-probe-none");
   int Delta(byte[] x,byte[] y,Func<int,int,int,bool> test)=>Count(x,test)-Count(y,test);
   int rOnGreen=Delta(on.Raster,none.Raster,Green),rOnOrange=Delta(on.Raster,none.Raster,Orange),rOffGreen=Delta(off.Raster,none.Raster,Green),rOffOrange=Delta(off.Raster,none.Raster,Orange);
   int tOnGreen=Delta(on.Traced,none.Traced,Green),tOnOrange=Delta(on.Traced,none.Traced,Orange),tOffGreen=Delta(off.Traced,none.Traced,Green),tOffOrange=Delta(off.Traced,none.Traced,Orange);
   stats["VertexColour"]=new{Meshes=meshes.Count,WithColourStream=coloured.Length,ColourStreamMeshes=coloured,SwitchedMaterials=toggled,DrawablePairs=pairs.ToArray(),DrawnPartsChecked=drawn.Count,VertexColouredDrawn=drawn.Count(p=>p.VertexColor),
    Probe=new{RasterOnGreen=rOnGreen,RasterOnOrange=rOnOrange,RasterSwitchesOffGreen=rOffGreen,RasterSwitchesOffOrange=rOffOrange,TracedOnGreen=tOnGreen,TracedOnOrange=tOnOrange,TracedSwitchesOffGreen=tOffGreen,TracedSwitchesOffOrange=tOffOrange}};
   Require(rOnGreen>=2000&&rOnOrange<=rOnGreen/10&&rOffOrange>=2000&&rOffGreen<=rOffOrange/10,"Raster: a vertex-coloured unlit part takes its vertex colour, and vertex alpha 0 hides it; with the switches off it keeps its own colour and opacity");
   Require(tOnGreen>=2000&&tOnOrange<=tOnGreen/10&&tOffOrange>=2000&&tOffGreen<=tOffOrange/10,"Traced: the same vertex colour and vertex alpha reach the path tracer");
   // (f) the recon bolt's own blend: the instance overrides (bOverride_BlendMode with the default value omitted) make core and shell Opaque
   var coreSurface=vfx.SurfaceFor(core);var shellSurface=vfx.SurfaceFor(shell);
   Require(coreSurface is {Opaque:true,Unlit:true}&&coreSurface.Blend.EndsWith("BLEND_Opaque",StringComparison.Ordinal)&&shellSurface is {Unlit:false}&&shellSurface.Blend.EndsWith("BLEND_Opaque",StringComparison.Ordinal),
    "The recon bolt's core (Hunter_Q_Emissive_MI, unlit) and shell (Hunter_Q_Arrow_MI, lit) use their instance blend override Opaque, not the parent's translucent blend");
   Require(flight.WhiteHot>=20,"The opaque unlit core renders white-hot in raster (HDR emission (10,500,10000) x its texture saturates the filmic tonemap)");
   Require(flight.TracedBlue>0,"The traced close-up adds blue-dominant pixels around the bolt (native trail/glow and HDR bloom)");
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
   if(mode is "all" or "sova" or "vertex-colour")await VertexColourAsync();
   if(mode is "all" or "smokes")await SmokesAsync(w,root,stats,Require,Settle,spp);
   if(mode is "all" or "smoke-modes")await SmokeModesAsync(w,root,stats,Require,Settle,spp);
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   NativeVfxScene.CheckParts=null;Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);Environment.SetEnvironmentVariable("MVM_AGENT_STATES_OFF",null);
   File.WriteAllText(Path.Combine(root,"native-vfx-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Complete=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(NativeVfxVerification).Assembly.Location),Checks=checks,Stats=stats,Evidence=NativeVfx.Evidence},new JsonSerializerOptions{WriteIndented=true}));
   w.StopPlayback();w.AbortOpen();
  }
 }
}
