using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-native-vfx <new-dir> [all|sova|reyna]: the native ability VFX bundle on recorded actors, off-screen with the real GPU
// renderer. Checks the bundle identity and evaluator determinism, the inferred projectile flight meeting the recorded launch and
// impact, and that native parts draw (raster and traced) where the recorded actors are: Sova's recon bolt in flight, stuck and
// pinging; Reyna's Dismiss body (native material translation) and her first-person Dismiss screen particles; her remaining kit
// containers (Dismiss end, Empress cast/active, Devour in-use/consumed, orb time-out): bundle content, Beam2 geometry between the
// recorded soul orb and her, bone attachment of the Empress eye trails, determinism; mesh vertex colours
// (StaticMeshColor/Alpha_aToggle) and the recon bolt's native blend override. Saves same-camera on/off screenshots for review.
// Iso mode: the recorded Kill Contract effect timeline on native containers (equip hands 1P/3P, screens, suppression, arena particles, dome,
// markers, covers, teleport dissolve, the recorded loser-kill death override with its corpse dissolve, and the corpse's recorded return).
// Reyna's tar meshes (Vampire_C_Eye_TarGlide_Radial translation): CPU parameters and same-camera on/off at recorded soul orbs.
// Sova's shock dart (sova-dart): HDR coverage stays off his parts (scoped to Reyna's kit) and the full-resolution lightning mask.
// Modes: all, sova (includes sova-dart), sova-dart, reyna (includes reyna-tar), reyna-tar, vertex-colour, iso.
static partial class NativeVfxVerification
{
 static int Changed(byte[] a,byte[] b,int threshold=6){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>threshold)n++;return n;}
 // BGRA pixels of `a` that differ from `b` (by more than threshold) and pass test(r,g,b) on `a`.
 static int ChangedWhere(byte[] a,byte[] b,Func<int,int,int,bool> test,int threshold=6){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>threshold&&test(a[i+2],a[i+1],a[i]))n++;return n;}
 static int Count(byte[] a,Func<int,int,int,bool> test){var n=0;for(var i=0;i<a.Length;i+=4)if(test(a[i+2],a[i+1],a[i]))n++;return n;}
 static bool Blue(int r,int g,int b)=>b-r>=60&&b>=120;
 static bool WhiteHot(int r,int g,int b)=>Math.Min(r,Math.Min(g,b))>=235;
 // The Reyna stream's render switches (each restores the main branch's behaviour for its change; MVM_VFX_ALPHA_WRITE only touches alpha).
 internal static readonly (string Label,string Variable)[] StreamSwitches=[("HdrCoverage","MVM_VFX_HDR_COVERAGE_OFF"),("DrawOrder","MVM_VFX_DEPTH_SORT"),("FullResolutionMasks","MVM_VFX_FULL_MASK_OFF"),("LockedAxis","MVM_VFX_LOCKED_AXIS_OFF"),("ReynaTar","MVM_REYNA_TAR_OFF"),("ReynaKit","MVM_REYNA_KIT_VFX_OFF")];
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
  var legacyHud=new List<object>();
  foreach(var e in data.EquipmentIntervals.Where(e=>e.ClassName=="Ability_Vampire_E_Escape"&&timeMs>=e.StartMs&&timeMs<e.EndMsExclusive+3000))
  {
   if(vfx.ActorFor("/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_E_Escape_Active") is not { } fxc)continue;var age=(timeMs-e.StartMs)/1000d;var stop=(e.EndMsExclusive-e.StartMs)/1000d;
   foreach(var h in fxc.HudParticles)
   {
    var system=vfx.System(h.Particle);
    legacyHud.Add(new{e.Player,h.Component,h.Particle,h.Offset,h.Socket,h.Camera,Found=system is not null,Disabled=system?.Disabled,Emitters=system?.Emitters.Select(x=>{var live=vfx.Evaluate(new(system.Path,[x],0),age,7,stop);return new{x.Name,x.Kind,x.Duration,x.Delay,x.MaxLife,x.Material,Surface=vfx.SurfaceFor(x.Material)?.TextureParameter,x.Mesh,Live=live.Count,Alpha=live.Select(q=>q.A).DefaultIfEmpty().Max(),Size=live.Select(q=>q.Size.X).DefaultIfEmpty().Max()};}).ToArray()});
   }
  }
  // owner effect containers on recorded ability windows (Reyna's kit), with each template's live particles per emitter
  var match=MatchData.LoadBundled();var kit=AgentKitStates.All().Where(w=>timeMs>=w.StartMs-3000&&timeMs<w.EndMs+3000).Select(w=>new{w.Player,w.Kind,w.StartMs,w.EndMs,w.Recorded,w.Variant,w.Basis,Orb=w.Orb?.ActorGuid,OrbSpawnMs=w.Orb?.StartMs,OrbCloseMs=w.Orb?.EndMsExclusive,OrbCm=w.Orb?.LocationCm}).ToArray();
  var owner=NativeVfxScene.OwnerEffectsAt(vfx,timeMs).Select(x=>new{x.Effect.Player,x.Effect.Container,x.Effect.StartMs,x.Effect.StopMs,x.Effect.Anchor,Orb=x.Effect.Orb?.ActorGuid,x.Effect.Basis,x.Age,x.Stop,Tail=NativeVfxScene.TailOf(x.Actor),Templates=x.Actor.Templates,
   Hud=x.Actor.HudParticles.Select(h=>{var system=vfx.System(h.Particle);return new{h.Component,h.Key,h.Particle,h.Offset,h.Socket,h.AttachPoint,h.EmitterOffset,h.EmitterRotation,h.EmitterScale,h.Camera,h.StartActive,h.CosmeticMesh,Found=system is not null,EnabledEmitters=system?.Emitters.Length,Disabled=system?.Disabled,
    Emitters=system?.Emitters.Select(e=>{var live=vfx.Evaluate(new(system.Path,[e],0),x.Age,7,x.Stop);return new{e.Name,e.Kind,e.Duration,e.Delay,e.MaxLife,e.Material,Surface=vfx.SurfaceFor(e.Material)?.TextureParameter,e.Mesh,Live=live.Count,Alpha=live.Select(q=>q.A).DefaultIfEmpty().Max(),Size=live.Select(q=>q.Size.X).DefaultIfEmpty().Max()};}).ToArray()};}).ToArray()}).ToArray();
  var bones=match.Players.Where(p=>p.AgentCodename==AgentKitStates.Reyna).Select(p=>new{p.Index,p.CharacterGuid,p.Team,RootUe=match.Sample(p.Index,timeMs) is {Alive:true} x?Native(x.NativeRootCm):(Point3D?)null,
   HeadUe=NativeVfxScene.BoneUe(p.Index,timeMs,"Head"),Spine4Ue=NativeVfxScene.BoneUe(p.Index,timeMs,"Spine4"),RootBoneUe=NativeVfxScene.BoneUe(p.Index,timeMs,"root"),Body=AgentKitStates.BodyEffect(p.Index,timeMs)}).ToArray();
  var frame=new ReplayFrame(timeMs,new CameraPose(0,0,0,0,0,0,90),0,0,false,false,"dump");var notes=new List<string>();var parts=NativeVfxScene.World(frame,notes);
  var pov=match.Players.Where(p=>p.AgentCodename==AgentKitStates.Reyna).Select(p=>{var own=frame with{PovCharacterGuid=p.CharacterGuid,Pov=PovKind.CameraOnly,Player=p.Index,Equipment=match.EquipmentAt(p.Index,timeMs)??""};var povNotes=new List<string>();var hud=NativeVfxScene.Pov(own,povNotes);var worldNotes=new List<string>();var world=NativeVfxScene.World(own,worldNotes);
   return new{p.Index,HudParts=hud.Count,HudSources=hud.GroupBy(x=>x.Source).Select(g=>new{Source=g.Key,Count=g.Count()}).ToArray(),HudNotes=povNotes,WorldParts=world.Count,WorldOwnerSources=world.Where(x=>x.Source.Contains("/FXC_",StringComparison.Ordinal)).GroupBy(x=>x.Source).Select(g=>new{Source=g.Key,Count=g.Count()}).ToArray(),WorldNotes=worldNotes.Where(n=>n.Contains("/FXC_",StringComparison.Ordinal)).ToArray()};}).ToArray();
  // Iso ultimate: world parts for a camera inside the recorded arena, and each participant's first-person parts
  object? iso=null;
  if(NativeVfxScene.IsoUlt(vfx,data,match) is { } ult&&data.WorldObjects.FirstOrDefault(o=>o.ActorGuid==ult.ArenaGuid) is { } arena)
  {
   var arenaFrame=frame with{Camera=new CameraPose(arena.LocationCm.X+600,arena.LocationCm.Y+600,arena.LocationCm.Z+400,225,-15,0,90)};var arenaNotes=new List<string>();var arenaParts=NativeVfxScene.World(arenaFrame,arenaNotes);
   object Pov(int player){var guid=match.Players[player].CharacterGuid;var f=frame with{PovCharacterGuid=guid,Pov=PovKind.CameraAndWeapon};var p=NativeVfxScene.Pov(f);return new{Player=player,Parts=p.Count,Sources=p.GroupBy(x=>x.Source).Select(g=>new{Source=g.Key,Count=g.Count(),MaxAlpha=g.Max(x=>x.Alpha),Emission=g.Max(x=>Math.Max(x.Emission.X,Math.Max(x.Emission.Y,x.Emission.Z))),
    Min=new[]{0,1,2}.Select(a=>g.SelectMany(x=>Enumerable.Range(0,x.Vertices.Length/12).Select(i=>x.Vertices[i*12+a])).Min()).ToArray(),Max=new[]{0,1,2}.Select(a=>g.SelectMany(x=>Enumerable.Range(0,x.Vertices.Length/12).Select(i=>x.Vertices[i*12+a])).Max()).ToArray(),g.First().Surface.TextureParameter,g.First().Surface.Blend}).ToArray()};}
   iso=new{Ult=ult,RecordedEffects=vfx.RecordedEffects.Count,vfx.RecordedEffectsSha256,ArenaCameraParts=arenaParts.Count,ArenaSignature=Signature(arenaParts),ArenaSources=arenaParts.GroupBy(p=>p.Source).Select(g=>new{Source=g.Key,Count=g.Count(),MaxAlpha=g.Max(x=>x.Alpha),Emission=g.Max(x=>Math.Max(x.Emission.X,Math.Max(x.Emission.Y,x.Emission.Z))),Min=new[]{0,1,2}.Select(a=>g.SelectMany(x=>Enumerable.Range(0,x.Vertices.Length/12).Select(i=>x.Vertices[i*12+a])).Min()).ToArray(),Max=new[]{0,1,2}.Select(a=>g.SelectMany(x=>Enumerable.Range(0,x.Vertices.Length/12).Select(i=>x.Vertices[i*12+a])).Max()).ToArray(),g.First().Surface.TextureParameter}).ToArray(),ArenaNotes=arenaNotes,Pov=new[]{Pov(ult.Caster),Pov(ult.Victim)}};
  }
  // native-space bounds per source, and the Iso participants' recorded roots (native, capsule centre) for placement review
  object Bounds(IEnumerable<NativeVfxScene.Part> g){var v=g.SelectMany(x=>Enumerable.Range(0,x.Vertices.Length/12).Select(i=>(X:x.Vertices[i*12],Y:x.Vertices[i*12+1],Z:x.Vertices[i*12+2]))).ToArray();return v.Length==0?new{Min=Array.Empty<double>(),Max=Array.Empty<double>()}:new{Min=new double[]{v.Min(q=>q.X),v.Min(q=>q.Y),v.Min(q=>q.Z)},Max=new double[]{v.Max(q=>q.X),v.Max(q=>q.Y),v.Max(q=>q.Z)}};}
  var roots=NativeVfxScene.IsoUlt(vfx,data,match) is { } u2?new[]{u2.Caster,u2.Victim}.Select(pl=>new{Player=pl,Sample=match.Sample(pl,timeMs)}).ToArray():null;
  File.WriteAllText(file,JsonSerializer.Serialize(new{TimeMs=timeMs,Parts=parts.Count,Sources=parts.GroupBy(p=>p.Source).Select(g=>new{Source=g.Key,Count=g.Count(),Kinds=g.Select(x=>x.Kind).Distinct().ToArray(),First=g.SelectMany(x=>x.Vertices.Take(3)).ToArray(),Bounds=Bounds(g),MaxEmission=g.Max(x=>Math.Max(x.Emission.X,Math.Max(x.Emission.Y,x.Emission.Z))),Emission=g.Select(x=>new[]{x.Emission.X,x.Emission.Y,x.Emission.Z}).First(),MaxAlpha=g.Max(x=>x.Alpha),Blend=g.First().Surface.Blend,g.First().Surface.TextureParameter,FirstVertices=g.First().Vertices}).ToArray(),Notes=notes,Hud=legacyHud,Kit=kit,OwnerEffects=owner,Reynas=bones,Pov=pov,Iso=iso,IsoRoots=roots,Smokes=NativeVfxScene.SmokeReport(timeMs),Actors=actors},new JsonSerializerOptions{WriteIndented=true,NumberHandling=System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals}));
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
  // MVM_GALLERY_ONLY=<class path fragment>[,...] captures only matching entries (numbering stays that of the full gallery)
  var only=Environment.GetEnvironmentVariable("MVM_GALLERY_ONLY")?.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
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
    if(only is {Length:>0}&&!only.Any(x=>group.Key.Contains(x,StringComparison.Ordinal))){++index;continue;}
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
    // Product-wide before/after at the same time and camera: each render switch of the Reyna stream on its own (changed RGB pixels; the
    // alpha switch changes only the frame's alpha), all of them together (-stream-off.png: the main branch's draw path for every agent
    // but Reyna, whose unswitched translations stay), and HDR coverage applied to every agent (-hdr-all.png, the earlier unscoped
    // behaviour, saved where it changes the frame). The parts that use HDR coverage, with their native emission and opacity.
    var sources=w.Gpu.LastNativeVfxSources.ToArray();var parts=w.Gpu.LastNativeVfxParts;
    async Task<byte[]> With(params string[] names){foreach(var x in names)Environment.SetEnvironmentVariable(x,"1");try{await Settle();return (await w.Gpu.CaptureGpuPixelsAsync()).Pixels;}finally{foreach(var x in names)Environment.SetEnvironmentVariable(x,null);}}
    var still=await With();var perSwitch=new Dictionary<string,int>();foreach(var (label,variable) in StreamSwitches)perSwitch[label]=Changed(raster.Pixels,await With(variable));
    var streamOff=await With(StreamSwitches.Select(x=>x.Variable).Append("MVM_VFX_ALPHA_WRITE").ToArray());Save(streamOff,raster.Width,raster.Height,Path.Combine(root,name+"-stream-off.png"));
    var alphaOld=await With("MVM_VFX_ALPHA_WRITE");var alphaDiffers=0;for(var q=3;q<raster.Pixels.Length;q+=4)if(raster.Pixels[q]!=alphaOld[q])alphaDiffers++;
    var hdrAll=await With("MVM_VFX_HDR_COVERAGE_ALL");var hdrAllChanged=Changed(raster.Pixels,hdrAll);if(hdrAllChanged>0)Save(hdrAll,raster.Width,raster.Height,Path.Combine(root,name+"-hdr-all.png"));
    object Hdr(bool all){Environment.SetEnvironmentVariable("MVM_VFX_HDR_COVERAGE_ALL",all?"1":null);try{return NativeVfxScene.World(w.Current!).Where(GpuWorldRenderer.UsesHdrCoverage).GroupBy(p=>string.Join(" / ",p.Source.Split(" / ")[^2..])).Select(g=>new{Source=g.Key,Count=g.Count(),PeakEmission=g.Max(x=>Math.Max(x.Emission.X,Math.Max(x.Emission.Y,x.Emission.Z))),MaxAlpha=g.Max(x=>x.Alpha),g.First().Additive,g.First().Surface.Blend}).ToArray();}finally{Environment.SetEnvironmentVariable("MVM_VFX_HDR_COVERAGE_ALL",null);}}
    entries.Add(new{File=name,b.O.ClassPath,b.O.Kind,b.O.ActorGuid,TimeMs=b.T,Camera=b.Pose,Parts=parts,VisiblePixels=b.Changed,SameTimeJitter=Changed(raster.Pixels,still),StreamChanged=Changed(raster.Pixels,streamOff),PerSwitchChanged=perSwitch,AlphaWriteAlphaPixels=alphaDiffers,
     HdrCoverageParts=Hdr(false),HdrCoverageAllChanged=hdrAllChanged,HdrCoverageAllParts=Hdr(true),NearWhite=new{Now=Count(raster.Pixels,WhiteHot),StreamOff=Count(streamOff,WhiteHot),HdrAll=Count(hdrAll,WhiteHot)},Sources=sources});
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
  // Cascade evaluator coverage (CPU only): module semantics on synthetic and recorded emitters, plus the coverage survey
  if(mode is "all" or "coverage")
  {
   try{NativeVfxCoverageVerification.Run(vfx,data,Require,stats);}
   catch(Exception error){File.WriteAllText(Path.Combine(root,"native-vfx-verification.json"),JsonSerializer.Serialize(new{Passed=false,Complete=false,Failure=error.ToString(),Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));throw;}
   if(mode=="coverage"){File.WriteAllText(Path.Combine(root,"native-vfx-verification.json"),JsonSerializer.Serialize(new{Passed=true,Complete=true,Failure=(string?)null,BuildSha256=ProjectSession.Hash(typeof(NativeVfxVerification).Assembly.Location),Checks=checks,Stats=stats,Evidence=NativeVfx.Evidence},new JsonSerializerOptions{WriteIndented=true}));return;}
  }
  var proj=data.WorldObjects.Where(o=>o.ClassPath.EndsWith("Projectile_Hunter_Q_RevealBolt",StringComparison.Ordinal)).OrderBy(o=>o.StartMs).First(o=>NativeVfxScene.ImpactFor(data,o) is not null);var impact=NativeVfxScene.ImpactFor(data,proj)!;var T=(impact.StartMs-proj.StartMs)/1000d;
  var launch=NativeVfxScene.Flight(proj,impact,0);var land=NativeVfxScene.Flight(proj,impact,T);
  Require((Native(launch.Position)-proj.LocationCm).Length<1&&(Native(land.Position)-impact.LocationCm).Length<1,"The inferred recon-bolt flight starts at the recorded launch and ends at the recorded impact actor at its recorded time");
  Require(Math.Abs(((launch.Rotation.Y-proj.YawDeg)%360+540)%360-180)<4,"The flight leaves along the recorded launch yaw");
  stats["SovaFlight"]=new{proj.ActorGuid,LaunchMs=proj.StartMs,ImpactMs=impact.StartMs,impact.ClassPath,launch.Basis};
  var mid=proj.StartMs+(long)((impact.StartMs-proj.StartMs)*.55);var frameA=new ReplayFrame(mid,new CameraPose(proj.LocationCm.X,proj.LocationCm.Y,proj.LocationCm.Z,0,0,0,90),0,0,false,false,"vfx-check");
  var first=NativeVfxScene.World(frameA);NativeVfxScene.World(frameA with{TimeMs=impact.StartMs+800});NativeVfxScene.World(frameA with{TimeMs=10});
  Require(first.Count>0&&Signature(first)==Signature(NativeVfxScene.World(frameA)),"Native parts exist mid-flight and re-seeking returns byte-identical geometry");
  // Opacity masks finer than their colour texture are composed at the mask's resolution (NativeVfx.SurfaceFor); MVM_VFX_FULL_MASK_OFF=1
  // composes them at the colour's size as before.
  var fullMasks=vfx.MaterialPaths.Select(p=>(Path:p,Surface:vfx.SurfaceFor(p))).Where(x=>x.Surface?.Key.EndsWith("+full",StringComparison.Ordinal)==true).OrderBy(x=>x.Path,StringComparer.Ordinal).ToList();
  const string electric="/Game/VFX/Materials/ElectricTrail_MIC";Environment.SetEnvironmentVariable("MVM_VFX_FULL_MASK_OFF","1");NativeVfx.Surface? electricOld;try{electricOld=vfx.SurfaceFor(electric);}finally{Environment.SetEnvironmentVariable("MVM_VFX_FULL_MASK_OFF",null);}
  var electricNow=vfx.SurfaceFor(electric);
  stats["FullResolutionMasks"]=new{Count=fullMasks.Count,Materials=fullMasks.Select(x=>new{Material=x.Path.Split('/')[^1],x.Surface!.Width,x.Surface.Height,x.Surface.TextureParameter}).ToArray(),ElectricTrail=new{Now=new[]{electricNow?.Width,electricNow?.Height},Before=new[]{electricOld?.Width,electricOld?.Height}}};
  Require(electricNow is {Width:512,Height:128}&&electricOld is {Width:8,Height:8}&&fullMasks.Any(x=>x.Path==electric),"Sova's ElectricTrail lightning mask (512x128 Alpha_Base under the 8x8 white Emissive_Base) is composed at its own resolution; before, 64 point samples of it");
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Native VFX check",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();var passed=false;string? failure=null;
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  var lastHandParts=0;
  async Task<(byte[] On,byte[] Off,int W,int H,int Parts,int PovParts,string[] Sources)> Toggle(string variable)
  {
   // `variable` may name several switches (comma-separated); all are set for the "off" frame.
   var names=variable.Split(',');void Set(string? v){foreach(var n in names)Environment.SetEnvironmentVariable(n,v);}
   var t0=w.TimeMs;Set(null);w.SeekTo(t0);await Settle();var on=await w.Gpu.CaptureGpuPixelsAsync();var parts=w.Gpu.LastNativeVfxParts;var pov=w.Gpu.LastPovNativeVfxParts;lastHandParts=w.Gpu.LastPovHandVfxParts;var sources=w.Gpu.LastNativeVfxSources.ToArray();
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
  // HDR coverage (GpuNativeVfx.HdrCoverage, FX mode 5) with synthetic unlit translucent quads 30 cm in front of a sky-facing camera (no
  // assets; Reyna's owner layer off, so no other HDR part is in view). The probes are sourced inside Reyna's scope
  // (/Game/Characters/Vampire/Verification/...) unless named otherwise: an LDR emission (0.8, 0.3, 0.1) at 0.5 opacity draws
  // byte-identically with MVM_VFX_HDR_COVERAGE_OFF=1; an HDR one (Reyna's eye-trail colorB (40, 9, 80)) at 0.2 opacity covers its quad
  // near white, where the old per-fragment blend added at most a fifth of white; the same HDR quad sourced outside Reyna's kit draws
  // exactly as the old blend (scope), and with MVM_VFX_HDR_COVERAGE_ALL=1 as hers.
  async Task HdrCoverageAsync(CameraPose pose)
  {
   w.SetFreePoseForChecks(pose);var basis=NativeStage.CameraBasis(pose);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var eyeN=new Point3D(pose.X,pose.Y,pose.Z);
   static Point3D Ue(Point3D p)=>new(p.X,-p.Y,p.Z);
   NativeVfxScene.Part Quad(double offset,double r,double g,double b,double a,double forward=30,double h=4,string source="/Game/Characters/Vampire/Verification/HdrCoverageProbe")
   {
    var c=eyeN+basis.Forward*forward+right*offset;var nf=-basis.Forward;var nu=new Vector3D(nf.X,-nf.Y,nf.Z);var list=new List<NativeVfxScene.Part>();
    NativeVfxScene.AddMesh(list,new([Ue(c-right*h-basis.Up*h),Ue(c+right*h-basis.Up*h),Ue(c+right*h+basis.Up*h),Ue(c-right*h+basis.Up*h)],[nu,nu,nu,nu],[new(0,1),new(1,1),new(1,0),new(0,0)],[0,1,2,0,2,3],0),Matrix3D.Identity,Probe(false,false),r,g,b,a,source,new(0,0,0),false,"check");
    return list[0];
   }
   async Task<(byte[] Px,int W,int H)> Capture(Func<ReplayFrame,IEnumerable<NativeVfxScene.Part>>? extra,bool coverage,bool all=false)
   {
    NativeVfxScene.CheckParts=extra;Environment.SetEnvironmentVariable("MVM_VFX_HDR_COVERAGE_OFF",coverage?null:"1");Environment.SetEnvironmentVariable("MVM_VFX_HDR_COVERAGE_ALL",all?"1":null);Environment.SetEnvironmentVariable("MVM_REYNA_KIT_VFX_OFF","1");
    try{await Settle();var c=await w.Gpu.CaptureGpuPixelsAsync();return(c.Pixels,c.Width,c.Height);}finally{NativeVfxScene.CheckParts=null;Environment.SetEnvironmentVariable("MVM_VFX_HDR_COVERAGE_OFF",null);Environment.SetEnvironmentVariable("MVM_VFX_HDR_COVERAGE_ALL",null);Environment.SetEnvironmentVariable("MVM_REYNA_KIT_VFX_OFF",null);}
   }
   async Task<float[]> Linear(NativeVfxScene.Part[] parts)
   {
    NativeVfxScene.CheckParts=_=>parts;Environment.SetEnvironmentVariable("MVM_REYNA_KIT_VFX_OFF","1");
    try{return (await w.Gpu.CaptureDeepFrameAsync(w.Current!,640,360,FrameDepth.SceneLinear,CancellationToken.None,false)).Linear!;}
    finally{NativeVfxScene.CheckParts=null;Environment.SetEnvironmentVariable("MVM_REYNA_KIT_VFX_OFF",null);}
   }
   var backPart=Quad(0,4,4,4,1,32,6);var frontPart=Quad(0,40,9,80,1,30,6);
   var backLinear=await Linear([backPart]);var sourceLinear=await Linear([frontPart]);
   foreach(var additive in new[]{false,true})
   {
    var actual=await Linear([backPart,frontPart with{Alpha=.2f,Additive=additive}]);double error=0,maxRelative=0;var n=0;
    // Scene-linear raster output uses RGBA16f. Bound each channel by one half-float relative ULP rather than a fixed absolute
    // tolerance that rejects valid rounding above white (the unfixed blend loses 3.2 radiance, far outside this bound).
    for(var y=170;y<190;y++)for(var x=310;x<330;x++)for(var c=0;c<3;c++){var i=(y*640+x)*4+c;var expected=sourceLinear[i]*.2f+backLinear[i]*(additive?1:.8f);var delta=Math.Abs(actual[i]-expected);error+=delta;maxRelative=Math.Max(maxRelative,delta/Math.Max(1,Math.Abs(expected)));n++;}
    error/=n;stats["HdrCoverageLinear-"+additive]=new{MeanAbsoluteError=error,MaximumRelativeError=maxRelative,RelativeHalfUlp=1d/1024,Channels=n,CenterChannels=Enumerable.Range(0,3).Select(c=>{var i=(180*640+320)*4+c;var expected=sourceLinear[i]*.2f+backLinear[i]*(additive?1:.8f);return new{Actual=actual[i],Expected=expected,AbsoluteBound=Math.Max(1,Math.Abs(expected))/1024};}).ToArray()};
    Require(maxRelative<=1d/1024,"Scene-linear "+(additive?"additive":"translucent")+" HDR particles preserve radiance and native opacity over a backdrop above display white");
   }
   static int Brighter(byte[] a,byte[] b){var n=0;for(var i=0;i<a.Length;i+=4)if(a[i]+a[i+1]+a[i+2]-b[i]-b[i+1]-b[i+2]>=60)n++;return n;}
   var none=await Capture(null,true);var none2=await Capture(null,true);var ldrOn=await Capture(_=>[Quad(-7,.8,.3,.1,.5)],true);var ldrOff=await Capture(_=>[Quad(-7,.8,.3,.1,.5)],false);
   // the eye-trail quad over a dark backing card (an emission at or below white, so it draws with the old blend either way)
   NativeVfxScene.Part[] Eye(ReplayFrame _)=>[Quad(7,.02,.02,.02,1,32,6),Quad(7,40,9,80,.2)];
   var backing=await Capture(_=>[Quad(7,.02,.02,.02,1,32,6)],true);var hdrOn=await Capture(Eye,true);var hdrOff=await Capture(Eye,false);
   // the same quads sourced outside Reyna's kit: the old blend by default, hers with MVM_VFX_HDR_COVERAGE_ALL=1
   const string other="/Game/Characters/Hunter/Verification/HdrCoverageProbe";NativeVfxScene.Part[] EyeOther(ReplayFrame _)=>[Quad(7,.02,.02,.02,1,32,6,other),Quad(7,40,9,80,.2,source:other)];
   var otherOn=await Capture(EyeOther,true);var otherAll=await Capture(EyeOther,true,true);
   // a saturated blue HDR quad (E (0.05, 0.5, 10), opacity 0.3: cover tonemap(E x 0.3) = (130, 175, 248)) over a bright grey card
   // (emission 1, display 221): covering the card x (1 - coverage) keeps every channel between the card and the cover (red never rises
   // above the card's; a cover added over the card x (1 - opacity) would sum past white)
   NativeVfxScene.Part[] Blue(ReplayFrame _)=>[Quad(-7,1,1,1,1,32,6),Quad(-7,.05,.5,10,.3)];
   var card=await Capture(_=>[Quad(-7,1,1,1,1,32,6)],true);var clipNow=await Capture(Blue,true);
   Save(clipNow.Px,clipNow.W,clipNow.H,Path.Combine(root,"hdr-coverage-bright-probe.png"));
   static int RedRaised(byte[] a,byte[] scene){var n=0;for(var i=0;i<a.Length;i+=4)if(a[i+2]>scene[i+2]+3)n++;return n;}
   int clipDrawn=Changed(clipNow.Px,card.Px),clipRaisedNow=RedRaised(clipNow.Px,card.Px);
   Save(hdrOn.Px,hdrOn.W,hdrOn.H,Path.Combine(root,"hdr-coverage-probe-on.png"));Save(hdrOff.Px,hdrOff.W,hdrOff.H,Path.Combine(root,"hdr-coverage-probe-off.png"));Save(otherOn.Px,otherOn.W,otherOn.H,Path.Combine(root,"hdr-coverage-probe-other-agent.png"));
   int[] Where(byte[] a,byte[] b){var at=new List<int>();for(var i=0;i<a.Length&&at.Count<16;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])at.Add(i/4);return at.ToArray();}
   // on/off differences are counted where the LDR quad draws (scene edge pixels flicker by one level between captures elsewhere)
   static int DiffWhereDrawn(byte[] on,byte[] off,byte[] scene){var n=0;for(var i=0;i<on.Length;i+=4)if(Math.Abs(on[i]-scene[i])+Math.Abs(on[i+1]-scene[i+1])+Math.Abs(on[i+2]-scene[i+2])>6&&(on[i]!=off[i]||on[i+1]!=off[i+1]||on[i+2]!=off[i+2]))n++;return n;}
   int ldrDrawn=Changed(ldrOn.Px,none.Px),ldrDiff=DiffWhereDrawn(ldrOn.Px,ldrOff.Px,none.Px),noise=Changed(none.Px,none2.Px,0),hdrBrighter=Brighter(hdrOn.Px,hdrOff.Px),hdrDrawn=Changed(hdrOn.Px,backing.Px),hdrOffDrawn=Changed(hdrOff.Px,backing.Px);
   stats["HdrCoverage"]=new{LdrDrawn=ldrDrawn,LdrDifferingPixels=ldrDiff,LdrDifferingAt=Where(ldrOn.Px,ldrOff.Px).Select(i=>new[]{i%ldrOn.W,i/ldrOn.W}).ToArray(),RepeatNoisePixels=noise,NoiseAt=Where(none.Px,none2.Px).Select(i=>new[]{i%none.W,i/none.W}).ToArray(),HdrDrawn=hdrDrawn,HdrOffDrawn=hdrOffDrawn,HdrBrighterThanOldBlend=hdrBrighter,OtherAgentDiffersFromOldBlend=DiffWhereDrawn(otherOn.Px,hdrOff.Px,backing.Px),OtherAgentWithAllDiffersFromReyna=DiffWhereDrawn(otherAll.Px,hdrOn.Px,backing.Px),BrightProbeDrawn=clipDrawn,BrightProbeRedRaised=clipRaisedNow};
   Save(ldrOn.Px,ldrOn.W,ldrOn.H,Path.Combine(root,"hdr-coverage-ldr-on.png"));Save(ldrOff.Px,ldrOff.W,ldrOff.H,Path.Combine(root,"hdr-coverage-ldr-off.png"));
   Require(ldrDrawn>=2000&&ldrDiff<=noise,"HDR coverage leaves parts at or below display white unchanged: where the LDR quad draws, on and MVM_VFX_HDR_COVERAGE_OFF=1 differ no more than two identical captures do");
   Require(hdrDrawn>=2000&&hdrBrighter>=hdrDrawn*3/4,"An emission far above white (Reyna's eye-trail colorB (40, 9, 80)) at 0.2 opacity draws much brighter over a dark card with HDR coverage than the old blend, which added at most a fifth of white");
   Require(clipDrawn>=2000&&clipRaisedNow<=clipDrawn/50,"A saturated blue HDR part over a bright card stays between the card and its own colour (it never sums past white)");
   Require(DiffWhereDrawn(otherOn.Px,hdrOff.Px,backing.Px)<=noise&&DiffWhereDrawn(otherAll.Px,hdrOn.Px,backing.Px)<=noise,"HDR coverage is scoped to Reyna's kit: where the HDR quad draws, the same quad sourced under another agent matches the old blend, and with MVM_VFX_HDR_COVERAGE_ALL=1 matches hers, no more than two identical captures differ");
  }
  // Reyna's remaining kit (CPU): every container, template, mesh and Beam2 emitter it needs is bundled; the Devour beam runs from the
  // recorded soul orb to her recorded capsule centre; the Empress eye trails sit at her head bone; re-seeking is byte-identical.
  void ReynaKit()
  {
   string[] containers=[NativeVfxScene.VampireE+"FXC_Vampire_E_Escape_Active_InvulnOnly",NativeVfxScene.VampireE+"FXC_Vampire_X_Escape_Deactivate",NativeVfxScene.VampireE+"FXC_Vampire_X_Escape_DeactivateUlt",NativeVfxScene.VampireE+"FXC_Vampire_E_Escaped_PoolConsume",NativeVfxScene.VampireX+"FXC_Vampire_X_Frenzy_Cast",NativeVfxScene.VampireX+"FXC_Vampire_X_Frenzy_WorldPostProcess",NativeVfxScene.VampireQ+"FXC_Vampire_Q_BloodPoolInUse",NativeVfxScene.VampireQ+"FXC_Vampire_Heal_OrbConsumed",NativeVfxScene.VampireQ+"FXC_Vampire_HealPoolTimeExpire"];
   var missing=containers.Where(c=>vfx.ActorFor(c) is not {HudParticles.Length:>0}).ToArray();var templates=containers.Select(c=>vfx.ActorFor(c)).Where(a=>a is not null).SelectMany(a=>a!.HudParticles.Select(h=>h.Particle).Concat(a.Templates.Values)).Where(x=>!x.EndsWith("/NewParticleSystem",StringComparison.Ordinal)).Distinct().ToArray();
   var unresolved=templates.Where(x=>vfx.System(x) is null).ToArray();var meshEmitters=templates.Select(vfx.System).Where(x=>x is not null).SelectMany(x=>x!.Emitters).Where(e=>e.Mesh is not null).ToArray();
   string[] meshes=["Vampire_X_eyeTrail","vampire_X_screen","Vampire_Q_Chest","Vampire_CorseOrb_GooStreaks_D","Vampire_CorseOrb_GooStreaks_E","Vampire_CorseOrb_GooStreaks_E_Flip"];
   var beams=templates.Select(vfx.System).Where(x=>x is not null&&x.Path.Contains("/Vampire_Q_Beam",StringComparison.Ordinal)).SelectMany(x=>x!.Emitters).ToArray();
   stats["ReynaKitBundle"]=new{Containers=containers.Length,Missing=missing,Templates=templates.Length,Unresolved=unresolved,MeshEmitters=meshEmitters.Length,UnsupportedMeshEmitters=templates.Select(vfx.System).Where(x=>x is not null).SelectMany(x=>x!.Emitters).Count(e=>e.Kind=="unsupported"),Beams=beams.Select(e=>new{e.Name,e.Kind,e.Material}).ToArray(),
    ZeroEmitterSystems=templates.Where(x=>vfx.System(x) is {Emitters.Length:0}).Select(x=>x.Split('/')[^1]).ToArray()};
   Require(missing.Length==0&&unresolved.Length==0&&meshes.All(m=>vfx.Mesh("/Game/Characters/Vampire/S0/VFX/Mesh/"+m) is not null)&&meshEmitters.All(e=>e.Kind=="mesh"&&vfx.Mesh(e.Mesh) is not null),"Reyna's remaining kit containers, their templates and every enabled mesh emitter's mesh are bundled");
   Require(beams.Length==3&&beams.All(e=>e.Kind=="beam"),"The Devour beam systems' one enabled Beam2 emitter each (noise disabled) evaluates as a straight beam");
   // Team variants: every third-person template of a container with an alliance/perspective setup function, and its bundled _FOE sibling
   var foe=containers.Select(c=>vfx.ActorFor(c)).Where(a=>a is {Alliance.Length:>0}).SelectMany(a=>a!.HudParticles.Where(h=>h.Key=="EmitterTemplate3P"||h.Component.StartsWith("OnVampire",StringComparison.Ordinal)).Select(h=>(Container:a.Path.Split('/')[^1],Template:h.Particle,Foe:vfx.System(h.Particle+"_FOE")?.Path))).Distinct().ToArray();
   stats["ReynaTeamVariants"]=foe.Select(x=>new{x.Container,Template=x.Template.Split('/')[^1],Foe=x.Foe?.Split('/')[^1]}).ToArray();
   string[] siblings=["Vampire_E_3p_Intro_FOE","Vampire_E_3P_Outro_FOE","Vampire_X_Intro_FOE","Vampire_X_Intro_B_FOE","Vampire_Q_Buff_onCharacter_FOE"];
   Require(siblings.All(x=>foe.Any(f=>f.Foe?.EndsWith("/"+x,StringComparison.Ordinal)==true)),"The _FOE siblings of the alliance containers' 3P templates are bundled (E intro, E outro, X intro, X intro B, Q buff on character)");
   // The Devour/orb HUD tar sprite (Vampire_Q_Hud_TarGlide parent) evaluates through the screen-buff translation: TextureA power 6 x 1.5,
   // TextureB (T_Mask_Ramp_TopDown_Clamped) as the alpha ramp, no flow map (roles inferred); before, the generic sprite path drew a flat card.
   var tar=vfx.ScreenBuff("/Game/Characters/Vampire/S0/VFX/Materials/Vampire_Q_Hud_TarGlide_Inst");
   stats["ReynaHudTarGlide"]=tar is null?"missing":new{tar.APower,tar.AMultiply,tar.ATile,tar.AScroll,Flow=tar.Flow is not null,AlphaRamp=tar.AlphaGradient is null?null:Path.GetFileName(tar.AlphaGradient),tar.Color,tar.ColorB};
   Require(tar is {Flow:null,APower:6,AMultiply:1.5,AlphaGradient:not null}&&File.Exists(tar.AlphaGradient),"Vampire_Q_Hud_TarGlide_Inst evaluates through the screen-buff translation (TextureA^6 x 1.5 over the TextureB ramp, no flow)");
   // Stamp-scroll meshes: the Dismiss HUD trails scroll their TextureC stamp along V by the particle's native AlphaScrollV curve
   // (-0.7 at birth, 1.0 at 1.1 x life), the intro swirls along U by AlphaScrollU (-1 to 1); the per-vertex scroll reaches the GPU part.
   const string VampireMaterials="/Game/Characters/Vampire/S0/VFX/Materials/";
   var trail=vfx.Trail(VampireMaterials+"Vampire_E_Trail_Inst");var trailB=vfx.Trail(VampireMaterials+"Vampire_E_Trail_B_Inst");var swirl=vfx.Trail(VampireMaterials+"Vampire_X_Swirl_Inst_B");var swirlFoe=vfx.Trail(VampireMaterials+"Vampire_X_Swirl_Inst_B_FOE");
   var hud=vfx.System("/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_Hud")!;var trailEmitter=hud.Emitters.First(e=>e.Material?.EndsWith("/Vampire_E_Trail_Inst",StringComparison.Ordinal)==true);
   double[] Scroll(NativeVfx.Emitter e,double age)=>vfx.Evaluate(new(hud.Path,[e],0),age,7,10).Select(q=>q.NamedDynamic is {Length:>0} d?d[0].Value:double.NaN).ToArray();
   var early=Scroll(trailEmitter,trailEmitter.Delay+.01);var late=Scroll(trailEmitter,trailEmitter.Delay+.99);
   var dismissStart=AgentKitStates.All().First(x=>x.Kind=="dismiss"&&x.Variant=="invuln"&&x.EndMs-x.StartMs>=2083);var guidD=match.Players[dismissStart.Player].CharacterGuid;var trailAt=dismissStart.StartMs+(long)Math.Round((trailEmitter.Delay+.5)*1000);
   var trailParts=NativeVfxScene.Pov(new ReplayFrame(trailAt,new CameraPose(0,0,0,0,0,0,90),0,0,false,false,"vfx-check",Pov:PovKind.CameraOnly,Player:dismissStart.Player,PovCharacterGuid:guidD)).Where(x=>vfx.Trail(x.Surface.Material) is not null).ToList();
   var smoke=vfx.SpriteSurfaceFor(VampireMaterials+"Vampire_Wisp_Smoke_X_Inst");
   stats["ReynaStampScroll"]=new{Trail=trail is null?null:new{trail.CAlphaFromRed,trail.ScrollU,trail.CTex},TrailB=trailB is null?null:new{trailB.CAlphaFromRed,trailB.ScrollU},Swirl=swirl?.ScrollU,EmitterDelay=trailEmitter.Delay,BirthScroll=early,DeathScroll=late,
    TrailParts=trailParts.Count,TrailVertexScroll=trailParts.Select(x=>x.Vertices[10]).Distinct().ToArray(),SmokeKey=smoke?.Key,SmokeCornerAlpha=smoke is null?-1:smoke.Bgra[3],SmokeCentreAlpha=smoke is null?-1:smoke.Bgra[(smoke.Height/2*smoke.Width+smoke.Width/2)*4+3]};
   Require(trail is {ScrollU:false,CAlphaFromRed:false}&&trailB is {ScrollU:false,CAlphaFromRed:true}&&swirl is {ScrollU:true}&&swirlFoe is {ScrollU:true}&&early.Length==1&&early[0]<-.6&&late.Length==1&&late[0]>.7&&late[0]<=1
    &&trailParts.Count>0&&trailParts.All(x=>x.Vertices[10]>-.7f&&x.Vertices[10]<1f),"Reyna's stamp-scroll meshes: trails scroll V by the native AlphaScrollV table (about -0.7 at birth, past 0.7 by death), swirls scroll U; the scroll reaches each drawn part");
   Require(smoke is {Width:>1}&&smoke.Key.Contains("+sphere:0.5",StringComparison.Ordinal)&&smoke.Bgra[3]==0,"The Empress wisp smoke (Vampire_Wisp_Smoke_B parent) is shaped by its native 0.5 sphere-mask radius (no square card edges)");
   // Devour: one 3P beam from the orb to her capsule centre
   var heal=AgentKitStates.All().First(x=>x.Kind=="devour"&&x.Orb is not null&&x.EndMs-x.StartMs>=2900&&match.Sample(x.Player,x.StartMs+2000) is {Alive:true});var bt=heal.StartMs+2000;
   var frame=new ReplayFrame(bt,new CameraPose(heal.Orb!.LocationCm.X+300,heal.Orb.LocationCm.Y,heal.Orb.LocationCm.Z+150,0,0,0,90),0,0,false,false,"vfx-check",Pov:PovKind.None);
   var world=NativeVfxScene.World(frame);var beam=world.Where(x=>x.Kind=="beam").ToList();var centre=match.Sample(heal.Player,bt)!.Value.NativeRootCm;
   Point3D Mid(NativeVfxScene.Part x,int a,int b)=>new((x.Vertices[a*12]+x.Vertices[b*12])/2,(x.Vertices[a*12+1]+x.Vertices[b*12+1])/2,(x.Vertices[a*12+2]+x.Vertices[b*12+2])/2);
   var start=beam.Select(x=>Mid(x,0,1)).OrderBy(x=>(x-heal.Orb.LocationCm).Length).FirstOrDefault();var end=beam.Select(x=>Mid(x,2,3)).OrderBy(x=>(x-centre).Length).FirstOrDefault();
   stats["ReynaDevourBeam"]=new{heal.Player,TimeMs=bt,Orb=heal.Orb.ActorGuid,Segments=beam.Count,StartErrorCm=(start-heal.Orb.LocationCm).Length,EndErrorCm=(end-centre).Length,Sources=beam.Select(x=>x.Source).Distinct().ToArray()};
   Require(beam.Count==20&&(start-heal.Orb.LocationCm).Length<5&&(end-centre).Length<5&&Signature(beam)==Signature(NativeVfxScene.World(frame).Where(x=>x.Kind=="beam").ToList()),"The Devour 3P beam is 20 segments from the recorded soul orb to her recorded capsule centre (endpoint inferred), byte-identical on re-seek");
   // Empress: the eye trail meshes sit at her head bone
   var empress=AgentKitStates.All().First(x=>x.Kind=="empress"&&match.Sample(x.Player,x.StartMs+4000) is {Alive:true});var et=empress.StartMs+4000;var head=NativeVfxScene.BoneUe(empress.Player,et,"Head")!.Value;var headN=Native(head);
   var eyes=NativeVfxScene.World(frame with{TimeMs=et}).Where(x=>x.Source.Contains("/Vampire_X_EyeTrail / ",StringComparison.Ordinal)).ToList();
   Point3D Centre(NativeVfxScene.Part x){var c=new Vector3D();var k=x.Vertices.Length/12;for(var i=0;i<k;i++)c+=new Vector3D(x.Vertices[i*12],x.Vertices[i*12+1],x.Vertices[i*12+2]);return(Point3D)(c/Math.Max(1,k));}
   var distances=eyes.Select(x=>(Centre(x)-headN).Length).ToArray();stats["ReynaEyeTrail"]=new{empress.Player,TimeMs=et,Parts=eyes.Count,HeadUe=head,DistancesCm=distances,Spacing=eyes.Count==2?(Centre(eyes[0])-Centre(eyes[1])).Length:-1};
   Require(eyes.Count==2&&distances.All(d=>d<25),"Empress: the two native eye-trail meshes sit within 25 cm of her head bone");
   // The equipment stream now stages Dismiss arms. Keep the socket check and explicitly disable that stream to test the old no-arms boundary.
   var dis=AgentKitStates.All().First(x=>x.Kind=="dismiss"&&x.Variant=="invuln"&&x.EndMs-x.StartMs>=2083&&match.Sample(x.Player,x.StartMs+300) is {Alive:true});var ft=dis.StartMs+300;var guid=match.Players[dis.Player].CharacterGuid;
   var recorded=new ReplayFrame(ft,new CameraPose(0,0,0,0,0,0,90),0,0,false,false,"vfx-check",Equipment:match.EquipmentAt(dis.Player,ft)??"",Pov:PovKind.CameraAndWeapon,Player:dis.Player,PovCharacterGuid:guid);var recordedNotes=new List<string>();
   var recordedOrb=NativeVfxScene.Pov(recorded,recordedNotes).Count(x=>x.Source.Contains("/Vampire_E_Corpse_Orb",StringComparison.Ordinal));
   var recordedArms=GeneralPovWeapon.Sample(recorded);var nativePad=recordedArms is null?null:PovRigAnimation.LoadBundled().ArmBoneUe(recordedArms,"R_Callus_Pad2");
   var disabledNotes=new List<string>();var disabledOrb=0;Environment.SetEnvironmentVariable("MVM_ABILITY_POV_OFF","1");
   try{disabledOrb=NativeVfxScene.Pov(recorded,disabledNotes).Count(x=>x.Source.Contains("/Vampire_E_Corpse_Orb",StringComparison.Ordinal));}finally{Environment.SetEnvironmentVariable("MVM_ABILITY_POV_OFF",null);}
   var gun=recorded with{Equipment="Vandal"};Model3DGroup? arms;List<NativeVfxScene.Part> orbParts;Environment.SetEnvironmentVariable("MVM_ABILITY_POV_OFF","1");
   try{arms=GeneralPovWeapon.Sample(gun);orbParts=NativeVfxScene.Pov(gun).Where(x=>x.Source.Contains("/Vampire_E_Corpse_Orb",StringComparison.Ordinal)).ToList();}finally{Environment.SetEnvironmentVariable("MVM_ABILITY_POV_OFF",null);}
   Point3D? ArmBone(string bone)=>arms is not null&&PovRigAnimation.LoadBundled().ArmBoneUe(arms,bone) is { } b?new Point3D(b.OffsetX,-b.OffsetY,b.OffsetZ):null;var pad=ArmBone("R_Callus_Pad2");var hand=ArmBone("R_Hand");
   var orbError=pad is null||orbParts.Count==0?double.NaN:orbParts.Max(x=>(Centre(x)-pad.Value).Length);
   stats["ReynaArmSocket"]=new{dis.Player,TimeMs=ft,RecordedEquipment=recorded.Equipment,RecordedOrbParts=recordedOrb,AbilityArms=recordedArms is not null,DisabledOrbParts=disabledOrb,RecordedNote=recordedNotes.FirstOrDefault(x=>x.Contains("R_Callus_Pad2",StringComparison.Ordinal)),GunArms=arms is not null,Pad=pad,Hand=hand,OrbParts=orbParts.Count,OrbMaxErrorCm=orbError};
   Require(recordedOrb>0&&nativePad is not null&&disabledOrb==0&&disabledNotes.Any(x=>x.Contains("R_Callus_Pad2 unavailable",StringComparison.Ordinal))&&pad is not null&&hand is not null&&(pad.Value-hand!.Value).Length<15&&orbParts.Count>0&&orbError<15,
    "Vampire_E_Corpse_Orb resolves on staged Dismiss arms and the R_Callus_Pad2 socket, and is omitted when ability POV arms are explicitly disabled");
  }
  // The Reyna stream's render switches on another agent's frame (Iso's ult uses locked-axis meshes and full-resolution masks): same
  // time and camera, raster, each switch alone and all together (-stream-off.png: the main branch's draw path); changed pixels are kept
  // for review (evidence; the lock-axis default is inferred).
  async Task StreamEvidence(string name)
  {
   async Task<byte[]> With(params string[] names){foreach(var x in names)Environment.SetEnvironmentVariable(x,"1");try{await Settle();return (await w.Gpu.CaptureGpuPixelsAsync()).Pixels;}finally{foreach(var x in names)Environment.SetEnvironmentVariable(x,null);}}
   var now=await With();var perSwitch=new Dictionary<string,int>();foreach(var (label,variable) in StreamSwitches)perSwitch[label]=Changed(now,await With(variable));
   var off=await With(StreamSwitches.Select(x=>x.Variable).ToArray());var c=await w.Gpu.CaptureGpuPixelsAsync();Save(off,c.Width,c.Height,Path.Combine(root,name+"-stream-off.png"));
   stats[name+"-stream-switches"]=new{w.TimeMs,StreamChanged=Changed(now,off),PerSwitchChanged=perSwitch};
  }
  // Same camera, raster and traced, with `toggle` (comma-separated switches) unset (on) and set (off). Returns changed pixel counts.
  async Task<(int Raster,int Traced,int Parts,int PovParts,string[] Sources)> Pair(string name,string toggle)
  {
   var r=await Toggle(toggle);Save(r.On,r.W,r.H,Path.Combine(root,name+"-on.png"));Save(r.Off,r.W,r.H,Path.Combine(root,name+"-off.png"));
   // the traced "off" frame re-seeks (+1 ms) like the raster one, so cached per-time samples (player body effects) are rebuilt
   var names=toggle.Split(',');var t0=w.TimeMs;var tracedOn=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);byte[] tracedOff;
   foreach(var x in names)Environment.SetEnvironmentVariable(x,"1");try{w.SeekTo(t0+1);await Settle();tracedOff=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);}finally{foreach(var x in names)Environment.SetEnvironmentVariable(x,null);w.SeekTo(t0);await Settle();}
   Save(tracedOn,960,540,Path.Combine(root,name+"-traced.png"));Save(tracedOff,960,540,Path.Combine(root,name+"-traced-off.png"));
   var result=(Changed(r.On,r.Off),Changed(tracedOn,tracedOff),r.Parts,r.PovParts,r.Sources);stats[name]=new{w.TimeMs,Toggle=toggle,Changed=result.Item1,TracedChanged=result.Item2,r.Parts,r.PovParts,Sources=r.Sources.Where(s=>s.Contains("Sequoia",StringComparison.Ordinal)||s.Contains("Grenadier",StringComparison.Ordinal)).ToArray()};return result;
  }
  // Reyna's tar meshes (parent Vampire_C_Eye_TarGlide_Radial, NativeVfx.Trail with Tar): CPU, every bundled instance reads its native
  // stamp scroll and MVM_REYNA_TAR_OFF=1 restores the generic surface; the soul orb's tar parts draw on the radial disc mesh (U = angle,
  // V = radius). GPU, same camera with MVM_REYNA_TAR_OFF unset/set at a recorded soul orb and at the activated Devour orb: the generic
  // surface drew an opaque near-black disc (white TextureA); the translation leaves a soft-edged, streaked purple tar over the scene.
  async Task TarAsync()
  {
   bool TarParent(string m)=>vfx.MaterialData(m) is { } d&&NativeVfx.Field(d,"chain") is {ValueKind:JsonValueKind.Array} c&&c.EnumerateArray().Any(x=>NativeVfx.Text(x,"path")?.EndsWith("/Vampire_C_Eye_TarGlide_Radial",StringComparison.Ordinal)==true);
   var instances=vfx.MaterialPaths.Where(TarParent).OrderBy(m=>m,StringComparer.Ordinal).ToArray();var tars=instances.Select(m=>(Path:m,P:vfx.Trail(m))).ToArray();
   Environment.SetEnvironmentVariable("MVM_REYNA_TAR_OFF","1");bool offGeneric;try{offGeneric=instances.All(m=>vfx.Trail(m) is null);}finally{Environment.SetEnvironmentVariable("MVM_REYNA_TAR_OFF",null);}
   var orbTar=vfx.Trail("/Game/Characters/Vampire/S0/VFX/Materials/Vampire_CorpseOrb_TarGlide_Radial_Inst_B");var disc=vfx.Mesh("/Game/Characters/Vampire/S0/VFX/Mesh/Vampire_EyeTopCylinder");
   // the disc mesh's UVs: V grows with the distance from its centre (radial), U runs around it
   var radial=disc is null?double.NaN:disc.Sections.SelectMany(x=>x.Positions.Zip(x.Uvs)).Select(q=>(R:((Vector3D)q.First).Length,V:q.Second.Y)).ToArray() is var pts&&pts.Length>2?Correlation(pts.Select(q=>q.R).ToArray(),pts.Select(q=>q.V).ToArray()):double.NaN;
   stats["ReynaTar"]=new{Instances=tars.Select(x=>new{Material=x.Path.Split('/')[^1],x.P?.Tar,x.P?.CScroll,Stamp=x.P is null?null:Path.GetFileName(x.P.C),x.P?.CAlphaFromRed,StampPowerMultiply=x.P is null?null:x.P.CTex[6..8]}).ToArray(),OffGeneric=offGeneric,DiscRadiusToV=radial};
   Require(instances.Length>=6&&tars.All(x=>x.P is {Tar:true,CScroll.Length:2})&&offGeneric&&orbTar is {CScroll:[var su,var sv]}&&Math.Abs(su-.1)<1e-9&&Math.Abs(sv+1.5)<1e-9&&orbTar.CTex[7]==1200&&radial>.95,
    "Reyna's tar materials (Vampire_C_Eye_TarGlide_Radial instances) translate their native TextureA/B/C masks, C time scroll (soul orb: 0.1, -1.5) and multiply (1200) on the radial disc mesh (V = radius); MVM_REYNA_TAR_OFF=1 restores the generic surface");
   static bool NearBlack(int r,int g,int b)=>Math.Max(r,Math.Max(g,b))<24;
   async Task<(int Changed,int BlackOn,int BlackOff,string[] Sources)> TarPair(string name)
   {
    var r=await Toggle("MVM_REYNA_TAR_OFF");Save(r.On,r.W,r.H,Path.Combine(root,name+"-on.png"));Save(r.Off,r.W,r.H,Path.Combine(root,name+"-off.png"));
    var result=(Changed(r.On,r.Off),Count(r.On,NearBlack),Count(r.Off,NearBlack),r.Sources.Where(x=>x.Contains("TarGlide",StringComparison.Ordinal)||x.Contains("/Vampire_Corpse_Orb",StringComparison.Ordinal)||x.Contains("OrbActivate",StringComparison.Ordinal)).ToArray());
    stats[name]=new{w.TimeMs,Changed=result.Item1,NearBlackOn=result.Item2,NearBlackOff=result.Item3,Sources=result.Item4};return result;
   }
   var orb=data.WorldObjects.Where(o=>AgentKitStates.IsSoulOrb(o)&&o.EndMsExclusive-o.StartMs>1500).OrderBy(o=>o.StartMs).First();var c=orb.LocationCm;
   w.SelectTab(0);w.SeekTo(orb.StartMs+700);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(c.X+200,c.Y-150,c.Z+80),c,60));var idle=await TarPair("reyna-tar-orb");
   Require(idle.Changed>=2000&&idle.BlackOff-idle.BlackOn>=2000&&idle.BlackOn<idle.BlackOff/2,"A recorded soul orb's tar draws as a translucent, soft-edged tar instead of the opaque near-black disc of the generic surface");
   w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(c.X+80,c.Y-60,c.Z+30),c,60));var close=await TarPair("reyna-tar-orb-close");
   Require(close.Changed>=8000,"Close to the soul orb the tar's stamp and ramp structure replaces the flat disc");
   var heal=AgentKitStates.All().First(x=>x.Kind=="devour"&&x.Orb is not null&&x.EndMs-x.StartMs>=2000);var ho=heal.Orb!.LocationCm;
   w.SeekTo(heal.StartMs+1500);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(ho.X-150,ho.Y+190,ho.Z+70),ho,60));var activated=await TarPair("reyna-tar-devour-orb");
   Require(activated.Changed>=2000&&activated.BlackOn<activated.BlackOff&&activated.Sources.Any(x=>x.Contains("OrbActivate",StringComparison.Ordinal)),"The activated Devour orb's tar layers draw through the tar translation");
  }
  static double Correlation(double[] x,double[] y){var mx=x.Average();var my=y.Average();double sxy=0,sxx=0,syy=0;for(var i=0;i<x.Length;i++){sxy+=(x[i]-mx)*(y[i]-my);sxx+=(x[i]-mx)*(x[i]-mx);syy+=(y[i]-my)*(y[i]-my);}return sxx<=0||syy<=0?0:sxy/Math.Sqrt(sxx*syy);}
  // Iso's ultimate (Kill Contract): the recorded effect timeline drives the native containers. CPU: the bundled recorded effects and the
  // ult window they give, deterministic re-seek, the dome's Cascade death events, the suppression HUD ending at the recorded stop. GPU,
  // same camera on/off (MVM_ISO_ULT_NATIVE_OFF) raster and traced: both participants' screen transitions and suppression, the arena's
  // native particles and dome, a return marker, the cover layers and the dome outro; plus the static-only fallback (MVM_NATIVE_VFX_OFF).
  async Task IsoUltAsync()
  {
   const string IsoOff="MVM_ISO_ULT_NATIVE_OFF";var ult=NativeVfxScene.IsoUlt(vfx,data,match);
   Require(vfx.RecordedEffects.Count>0&&vfx.RecordedEffectsSha256 is not null&&ult is not null,"The recorded Iso ult effect timeline is bundled, hash-pinned and resolves caster, victim, arena and window");
   var u=ult!;stats["IsoUlt"]=new{u.Caster,u.Victim,u.ArenaGuid,u.ArrivalMs,u.DepartureMs,u.ArrivalBasis,u.DepartureBasis,vfx.RecordedEffectsSha256,Recorded=vfx.RecordedEffects.Count(r=>r.Basis=="recorded"),Inferred=vfx.RecordedEffects.Where(r=>r.Basis!="recorded").Select(r=>new{r.TimeMs,r.Player,r.Path,r.Basis}).ToArray()};
   Require(vfx.RecordedEffects.Where(r=>r.Path?.Contains("/Sequoia/",StringComparison.Ordinal)==true&&r.Kind!="at_location").All(r=>r.Basis=="recorded")&&vfx.RecordedEffects.Any(r=>r.Path==NativeVfxScene.IsoSuppressed&&r.Player==u.Victim&&r.StopMs is not null),
    "Every Iso container play on the participants carries a recorded container path; the victim's suppression has a recorded stop");
   // arena camera: inside the 14.5 m dome, looking across the floor and up into the dome where the threads and motifs are
   var arena=data.WorldObjects.First(o=>o.ActorGuid==u.ArenaGuid);var centre=new Point3D(arena.LocationCm.X,arena.LocationCm.Y,arena.LocationCm.Z+450);
   var arenaPose=ReynaKitVerification.LookAt(new Point3D(arena.LocationCm.X+900,arena.LocationCm.Y+700,arena.LocationCm.Z+180),centre,90);
   ReplayFrame ArenaFrame(long t)=>new(t,arenaPose,0,0,false,false,"iso-check");
   bool Has(IReadOnlyList<NativeVfxScene.Part> parts,string emitter)=>parts.Any(p=>p.Source.EndsWith("SEQ_X_Map_Intro_PS / "+emitter,StringComparison.Ordinal));
   var early=NativeVfxScene.World(ArenaFrame(u.ArrivalMs+1071));var later=NativeVfxScene.World(ArenaFrame(u.ArrivalMs+1571));
   Require(!Has(early,"Energy shield")&&Has(early,"Energy shield Birth")&&Has(later,"Energy shield")&&Has(NativeVfxScene.World(ArenaFrame(u.ArrivalMs+2571)),"Motifs"),
    "Dome intro Cascade death events: the 500 s shield spawns when its 1.5 s birth particle dies, the motifs after 1.7 s");
   var a1=NativeVfxScene.World(ArenaFrame(524500));NativeVfxScene.World(ArenaFrame(528500));NativeVfxScene.World(ArenaFrame(100));
   Require(a1.Count>0&&Signature(a1)==Signature(NativeVfxScene.World(ArenaFrame(524500))),"Iso arena parts re-seek byte-identically (event receivers included)");
   ReplayFrame PovFrame(int player,long t)=>new(t,arenaPose,0,0,false,false,"iso-check"){PovCharacterGuid=match.Players[player].CharacterGuid,Pov=PovKind.CameraAndWeapon};
   bool Suppress(IReadOnlyList<NativeVfxScene.Part> parts)=>parts.Any(p=>p.Source.Contains(NativeVfxScene.IsoSuppressed,StringComparison.Ordinal));
   var victimStop=vfx.RecordedEffects.First(r=>r.Path==NativeVfxScene.IsoSuppressed&&r.Player==u.Victim).StopMs!.Value;
   Require(Suppress(NativeVfxScene.Pov(PovFrame(u.Victim,victimStop-200)))&&!Suppress(NativeVfxScene.Pov(PovFrame(u.Victim,victimStop+1))),"The victim's suppression HUD ends at its recorded stop (HUD destroyed on FXC stop, native class default)");
   var outroParts=NativeVfxScene.World(ArenaFrame(u.DepartureMs+838));
   Require(outroParts.Any(p=>p.Source.Contains("SEQ_X_Map_Outro_PS",StringComparison.Ordinal))&&!outroParts.Any(p=>p.Source.Contains("SEQ_X_Map_Intro_PS",StringComparison.Ordinal)),"After the recorded departure windup the dome outro replaces the intro");
   // GPU: participants' first-person screens
   w.SelectPlayer(u.Caster);w.SelectTab(1);w.SeekTo(521700);var toArena=await Pair("iso-p2-pov-to-arena",IsoOff);
   Require(toArena.Raster>=2000&&toArena.PovParts>0&&toArena.Traced>=1000,"Iso's POV shows the native teleport-to-arena screen (raster and traced)");
   w.SelectPlayer(u.Victim);w.SelectTab(1);w.SeekTo(523000);var suppressed=await Pair("iso-p9-pov-suppressed",IsoOff);
   Require(suppressed.Raster>=2000&&suppressed.PovParts>0&&suppressed.Traced>=1000,"The captured player's POV shows the native suppression HUD (raster and traced)");
   w.SelectPlayer(u.Caster);w.SelectTab(1);w.SeekTo(527900);var fromArena=await Pair("iso-p2-pov-from-arena",IsoOff);
   Require(fromArena.Raster>=2000&&fromArena.PovParts>0&&fromArena.Traced>=1000,"Iso's POV shows the native teleport-from-arena screen at her recorded windup (raster and traced)");
   w.SelectPlayer(u.Caster);w.SelectTab(1);w.SeekTo(524500);var isoInside=await Pair("iso-p2-pov-arena",IsoOff);
   Require(isoInside.Raster>=1500,"Iso's POV inside the arena shows the native arena particles and dome over the static realm");await StreamEvidence("iso-p2-pov-arena");
   // GPU: world cameras
   w.SelectTab(0);w.SeekTo(524500);w.SetFreePoseForChecks(arenaPose);var arenaShot=await Pair("iso-arena-wide",IsoOff);
   Require(arenaShot.Raster>=1500&&arenaShot.Traced>=1000,"Inside the arena the native waves, threads and dome draw over the static realm (raster and traced)");await StreamEvidence("iso-arena-wide");
   var staticOnly=await Toggle("MVM_NATIVE_VFX_OFF");Save(staticOnly.Off,staticOnly.W,staticOnly.H,Path.Combine(root,"iso-arena-wide-static-only.png"));
   Require(w.Gpu.LastAbilityRealmDrawn,"MVM_NATIVE_VFX_OFF keeps the static native realm subset (fallback)");
   var marker=vfx.RecordedEffects.First(r=>r.Kind=="at_location"&&r.Player==u.Caster&&r.LocationUe is not null).LocationUe!.Value;var markerN=new Point3D(marker.X,-marker.Y,marker.Z);
   w.SeekTo(524000);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(markerN.X+180,markerN.Y-150,markerN.Z+110),new Point3D(markerN.X,markerN.Y,markerN.Z+60),80));var markerShot=await Pair("iso-marker",IsoOff);
   Require(markerShot.Raster>=400&&markerShot.Traced>=200,"Iso's return marker draws at its recorded location (raster and traced)");await StreamEvidence("iso-marker");
   var cover=data.WorldObjects.Where(o=>o.Kind=="iso_cover").OrderBy(o=>Math.Pow(o.LocationCm.X-arena.LocationCm.X,2)+Math.Pow(o.LocationCm.Y-arena.LocationCm.Y,2)).First();
   w.SeekTo(523500);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(cover.LocationCm.X+330,cover.LocationCm.Y+260,cover.LocationCm.Z+220),new Point3D(cover.LocationCm.X,cover.LocationCm.Y,cover.LocationCm.Z+120),80));var coverShot=await Pair("iso-cover",IsoOff);
   Require(w.Gpu.LastAbilityCoversDrawn==3&&coverShot.Raster>=300,"The native cover layers draw with the three static covers still drawn");
   w.SeekTo(u.DepartureMs+838);w.SetFreePoseForChecks(arenaPose);var outroShot=await Pair("iso-arena-outro",IsoOff);
   Require(outroShot.Raster>=1500&&outroShot.Traced>=1000,"The native dome outro draws after the recorded departure windup (raster and traced)");
   // teleport dissolve: the recorded TeleportToArena one-shot drives the SEQ_X_TP_MI translation on both bodies (out on the map, in at the arena)
   var toArenaShot=vfx.RecordedEffects.First(r=>r.Path==NativeVfxScene.IsoToArena&&r.Player==u.Caster&&r.Kind=="oneshot").TimeMs;var players=RecordedPlayers.LoadBundled();
   string? Effect(int player,long t)=>players.Sample(t).FirstOrDefault(p=>p.Player==player)?.Effect;
   Require(Effect(u.Caster,toArenaShot+300)?.StartsWith("iso_teleport_dissolve@",StringComparison.Ordinal)==true&&Effect(u.Victim,toArenaShot+300)?.StartsWith("iso_teleport_dissolve@",StringComparison.Ordinal)==true&&Effect(u.Caster,toArenaShot-200) is null&&Effect(u.Caster,toArenaShot+1300) is null,
    "Both participants carry the native teleport dissolve only inside the recorded TeleportToArena timeline");
   var dissolveT=toArenaShot+300;var body=match.Sample(u.Caster,dissolveT)!.Value.NativeRootCm;w.SeekTo(dissolveT);
   w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(body.X+230,body.Y+180,body.Z+60),new Point3D(body.X,body.Y,body.Z+10),60));var dissolveShot=await Pair("iso-dissolve-out",IsoOff);
   Require(dissolveShot.Raster>=300&&dissolveShot.Traced>=150,"Iso's body dissolves with the native hex wipe before the recorded teleport (raster and traced)");
   var arriveT=toArenaShot+1064;var inArena=match.Sample(u.Victim,arriveT);if(inArena is {Alive:true} va){var vb=va.NativeRootCm;w.SeekTo(arriveT);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(vb.X+230,vb.Y+180,vb.Z+60),new Point3D(vb.X,vb.Y,vb.Z+10),60));var arriveShot=await Pair("iso-dissolve-in",IsoOff);
    Require(arriveShot.Raster>=300,"The captured player rematerialises with the native hex wipe in the arena");}
   // Every recorded ult container on both participants is accounted for: drawn natively (particle/HUD templates, a body/corpse dissolve
   // timeline, the corpse relocation) or bundled with only montage/audio/visibility components (bundle g6 lists them) or no component.
   string[] drivers=[NativeVfxScene.IsoToArena,NativeVfxScene.IsoFromArena,NativeVfxScene.IsoLoserKill,NativeVfxScene.IsoForceCorpse];
   static bool Quiet(NativeVfx.OtherComponent o)=>o.Type.Contains("Audio",StringComparison.Ordinal)||o.Type.Contains("PlayAnimation",StringComparison.Ordinal)||o.Type.Contains("PlayspaceVisibility",StringComparison.Ordinal);
   string Coverage(string path)=>vfx.ActorFor(path) is not { } a?"not bundled":a.HudParticles.Length>0||a.Components.Any(c=>c.Type=="ParticleSystemComponent"&&c.Visible)?"drawn: native particle templates":drivers.Contains(path)?"drawn: body/corpse dissolve or corpse relocation":
    a.Other.All(Quiet)?(a.Other.Length==0?"no component (state/script only)":"montage/audio only: "+string.Join(", ",a.Other.SelectMany(o=>o.Assets).Distinct().Order(StringComparer.Ordinal))):"unclassified: "+string.Join(", ",a.Other.Where(o=>!Quiet(o)).Select(o=>o.Type));
   var coverage=vfx.RecordedEffects.Where(r=>(r.Player==u.Caster||r.Player==u.Victim)&&r.Path?.Contains("/Sequoia/S0/Ability_X/",StringComparison.Ordinal)==true).Select(r=>r.Path!).Distinct().Order(StringComparer.Ordinal).ToDictionary(p=>p[(p.LastIndexOf('/')+1)..],Coverage);
   stats["IsoRecordedContainers"]=coverage;
   Require(coverage.Count>=17&&coverage.Values.All(v=>v.StartsWith("drawn",StringComparison.Ordinal)||v.StartsWith("montage/audio only",StringComparison.Ordinal)||v.StartsWith("no component",StringComparison.Ordinal))&&coverage["FXC_Sequoia_X_Cast"].StartsWith("montage",StringComparison.Ordinal)&&coverage["FXC_Sequoia_X_SequoiaWinnerCelebration"].StartsWith("montage",StringComparison.Ordinal)&&coverage["FXC_Sequoia_X_WhileInArena"].StartsWith("montage",StringComparison.Ordinal),
    "Every recorded Kill Contract container on both participants is drawn natively or carries only montage/audio/visibility components (cast, winner celebration, arena ambience)");
   // Native texture roles listed as inferred: the loser-kill burst shows its own SEQ_X_FlatLayers_TFX; the marker's light pillar fades by its mesh's vertex alpha.
   Require(vfx.SurfaceFor("/Game/Characters/Sequoia/S0/VFX/X/Textures/SEQ_X_FlatLayers_MI")?.TextureParameter.EndsWith("SEQ_X_FlatLayers_TFX",StringComparison.Ordinal)==true&&vfx.SurfaceFor("/Game/Characters/Sequoia/S0/VFX/X/Materials/SEQ_X_LightPillar_MAT") is {VertexAlpha:true,VertexColor:false}
    &&vfx.Mesh("/Game/Characters/Sequoia/S0/VFX/X/Meshes/SEQ_X_MarkerLightPillar_SM")?.Sections.All(s=>s.Colors is { } c&&c.Min(x=>x.W)==0&&c.Max(x=>x.W)==1)==true,
    "Inferred roles: the Killshot burst samples SEQ_X_FlatLayers_TFX; the marker light pillar fades by its mesh's authored vertex alpha (1 at the base, 0 at the top)");
   // Return dissolve: the recorded from-arena windup one-shot; the caster rebuilds at her return marker from the recorded realm end (inferred start).
   var windup=vfx.RecordedEffects.First(r=>r.Path==NativeVfxScene.IsoFromArena&&r.Player==u.Caster&&r.Kind=="oneshot");var back=NativeVfxScene.IsoReturnMs(windup)!.Value;var backLength=NativeVfxScene.ReturnDissolveMs(vfx);
   Require(backLength==200&&Effect(u.Caster,back+100)?.StartsWith("iso_return_dissolve@",StringComparison.Ordinal)==true&&Effect(u.Caster,back-60) is null&&Effect(u.Caster,back+backLength+20) is null&&back-windup.TimeMs==500&&NativeVfxScene.IsoDissolve(NativeVfxScene.IsoFromArena) is {HexaFade.Length:>0} rd&&NativeVfx.EvalCurve(rd.HexaFade,0,1)==0,
    "Iso rebuilds at her return marker on FXC_Sequoia_X_TeleportFromArena's own DissolveTimeline (HexaFade from 0) until its RemoveDissolveMaterials key (0.2 s) after the recorded realm end");
   stats["IsoReturnDissolve"]=new{Windup=windup.TimeMs,RealmEnd=back,LengthMs=backLength};
   var home=match.Sample(u.Caster,back+120);if(home is {Alive:true} hs){var hb=hs.NativeRootCm;var hy=hs.ViewYawDeg*Math.PI/180;var hf=new Vector3D(Math.Cos(hy),-Math.Sin(hy),0);w.SelectTab(0);w.SeekTo(back+120);
    w.SetFreePoseForChecks(ReynaKitVerification.LookAt(hb+hf*230+new Vector3D(0,0,40),hb+new Vector3D(0,0,10),60));var returnBody=await Pair("iso-return-dissolve",IsoOff);
    Require(returnBody.Raster>=300,"Iso's body rebuilds with the native hex wipe at her return marker (outside the arena)");}
   // Loser kill: recorded as the kill RPC's death-montage effect override (parser-r2 probe), on the captured player, killed by Iso.
   var loser=vfx.RecordedEffects.FirstOrDefault(r=>r.Kind=="death_override"&&r.Path==NativeVfxScene.IsoLoserKill);
   Require(loser is not null&&loser.Basis=="recorded"&&loser.Player==u.Victim&&match.Kills.Any(k=>k.Victim==u.Victim&&k.Killer==u.Caster&&Math.Abs(k.TimeMs-loser.TimeMs)<=100),
    "The captured player's recorded kill names FXC_Sequoia_X_LoserKillEffect as its death-montage effect override (recorded, parser-r2 probe)");
   var kill=loser!.TimeMs;var dying=players.Sample(kill+400).FirstOrDefault(p=>p.Player==u.Victim);var gone=players.Sample(kill+2500).FirstOrDefault(p=>p.Player==u.Victim);
   Require(dying is {IsDead:true}&&dying.Effect?.StartsWith("iso_loser_dissolve@",StringComparison.Ordinal)==true&&gone?.Effect?.StartsWith("iso_loser_dissolve@",StringComparison.Ordinal)==true&&NativeVfxScene.IsoDissolve(NativeVfxScene.IsoLoserKill) is {HexaFade.Length:>0} ld&&NativeVfx.EvalCurve(ld.HexaFade,2.5,1)<=0,
    "The corpse dissolves on the loser-kill container's own native DissolveTimeline (HexaFade reaches 0 by 2.2 s)");
   // Corpse return: the recorded ForceCorpseAnim puts the corpse at its recorded return marker in TP_Core_Death_BigN's final pose.
   var force=vfx.RecordedEffects.First(r=>r.Path==NativeVfxScene.IsoForceCorpse&&r.Player==u.Victim);var vm=vfx.RecordedEffects.Last(r=>r.Kind=="at_location"&&r.Player==u.Victim&&r.LocationUe is not null).LocationUe!.Value;
   var returned=players.Sample(force.TimeMs+1300).FirstOrDefault(p=>p.Player==u.Victim);var before=players.Sample(force.TimeMs-100).FirstOrDefault(p=>p.Player==u.Victim);
   Require(returned is {IsDead:true,Effect:null}&&Math.Abs(returned.Root.X-vm.X)<5&&Math.Abs(returned.Root.Y+vm.Y)<5&&returned.Pose.StartsWith("TP_Core_Death_BigN",StringComparison.Ordinal)&&before is {IsDead:true}&&Math.Abs(before.Root.X-vm.X)>1000,
    "After the recorded ForceCorpseAnim the loser's corpse lies at its recorded return marker in TP_Core_Death_BigN's final pose (before it, in the arena)");
   stats["IsoLoserKill"]=new{kill,loser.Basis,ForceCorpseMs=force.TimeMs,Marker=new[]{vm.X,vm.Y,vm.Z},Returned=returned?.Root,returned?.Pose};
   // 3P hands: the recorded equip play/stop bound the native templates at the drawn hand bones
   var equip=vfx.RecordedEffects.First(r=>r.Path==NativeVfxScene.IsoEquippedIdle&&r.Player==u.Caster&&r.Kind=="play");var handT=equip.TimeMs+3000;
   ReplayFrame Free(long t)=>new(t,new CameraPose(0,0,0,0,0,0,90),0,0,false,false,"iso-check");bool Hands(IReadOnlyList<NativeVfxScene.Part> parts)=>parts.Any(p=>p.Source.Contains(NativeVfxScene.IsoEquippedIdle,StringComparison.Ordinal));
   var handParts=NativeVfxScene.World(Free(handT)).Where(p=>p.Source.Contains(NativeVfxScene.IsoEquippedIdle,StringComparison.Ordinal)).ToArray();var rh=players.BoneFrameAt(u.Caster,handT,"R_Hand");
   var centroid=handParts.Length==0?new Point3D():new Point3D(handParts.Average(p=>p.Vertices[0]),handParts.Average(p=>p.Vertices[1]),handParts.Average(p=>p.Vertices[2]));
   Require(!Hands(NativeVfxScene.World(Free(equip.TimeMs-1)))&&handParts.Length>0&&!Hands(NativeVfxScene.World(Free(equip.StopMs!.Value+2100)))&&rh is { } rhf&&(centroid-rhf.Origin).Length<60,
    "Iso's 3P ult hand templates run from the recorded equip play to its recorded stop (plus live particles), at her drawn hand bones");
   w.SelectPlayer(u.Caster);w.SelectTab(1);w.SeekTo(handT);var handsPov=await Pair("iso-p2-pov-hands",IsoOff);var povHandParts=lastHandParts;stats["iso-p2-pov-hands-parts"]=povHandParts;
   Require(povHandParts>0&&handsPov.Raster>=1500&&handsPov.Traced>=300,"Iso's POV shows the native 1P ult hand templates on her drawn arms during the recorded equip (raster and traced)");
   w.SelectTab(0);var cs=match.Sample(u.Caster,handT)!.Value;var cr=cs.NativeRootCm;var yaw=cs.ViewYawDeg*Math.PI/180;var fwd=new Vector3D(Math.Cos(yaw),-Math.Sin(yaw),0);
   w.SeekTo(handT);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(cr+fwd*170+new Vector3D(0,0,35),cr+new Vector3D(0,0,15),60));var hands3p=await Pair("iso-hands-3p",IsoOff);
   Require(hands3p.Raster>=300,"Iso's ult hands show the native 3P templates to other viewers");await StreamEvidence("iso-hands-3p");
   // GPU: the loser kill (Killshot burst over the corpse, then its hex dissolve) and the returned corpse at the marker
   var corpseRoot=dying!.Root;w.SeekTo(kill+400);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(corpseRoot.X+420,corpseRoot.Y+300,corpseRoot.Z+160),new Point3D(corpseRoot.X,corpseRoot.Y,corpseRoot.Z+90),75));var killShot=await Pair("iso-loser-kill",IsoOff);
   Require(killShot.Raster>=1500&&killShot.Traced>=500,"The native Killshot burst plays over the captured player's corpse at the recorded kill (raster and traced)");
   w.SeekTo(kill+1600);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(corpseRoot.X+260,corpseRoot.Y+190,corpseRoot.Z+90),new Point3D(corpseRoot.X,corpseRoot.Y,corpseRoot.Z+20),60));var corpseShot=await Pair("iso-loser-dissolve",IsoOff);
   Require(corpseShot.Raster>=300,"The corpse wipes out with the native hex dissolve");
   // camera on the line from the captured player's marker toward Iso's (the ult's line of sight at capture, so unobstructed)
   var vn=new Point3D(vm.X,-vm.Y,vm.Z);var im=vfx.RecordedEffects.First(r=>r.Kind=="at_location"&&r.Player==u.Caster&&r.LocationUe is not null).LocationUe!.Value;var toward=new Vector3D(im.X-vm.X,-(im.Y-vm.Y),0);toward.Normalize();
   w.SeekTo(force.TimeMs+1300);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(vn+toward*320+new Vector3D(0,0,170),new Point3D(vn.X,vn.Y,vn.Z+10),65));var returnShot=await Pair("iso-corpse-return",IsoOff);
   Require(returnShot.Raster>=300,"The returned corpse draws at the captured player's recorded return marker");
  }
  // Sova's shock dart from the gallery's chase camera (Projectile_Hunter_4_ExplosiveBolt, its longest flight, halfway to the recorded
  // impact). Its ElectricTrail ribbon carries native particle colour up to (9.5, 452, 18057). Same time and camera, nothing re-sampled:
  // effects off; main (every switch of this stream set); HDR coverage applied to every agent (MVM_VFX_HDR_COVERAGE_ALL=1: the unscoped
  // blend, which saturated every faint texel of the lightning mask into a flat white streak); the full-resolution mask alone; now
  // (HDR coverage scoped to Reyna, so the dart draws with the old blend over its full-resolution mask); and traced. White-hot pixels
  // (every channel >= 235) the effect adds over the effects-off frame are counted per variant.
  async Task DartAsync()
  {
   var priorViewer=NativeVfxScene.ViewerAllyOverride;try
   {
   // The original counterfactual measures the blue native template. Audited actors now select its red FOE sibling for enemies;
   // control the relation explicitly, retain the original white-streak bounds, and verify the FOE lineage independently below.
   NativeVfxScene.ViewerAllyOverride=true;
   var dart=data.WorldObjects.Where(o=>o.ClassPath.EndsWith("/Projectile_Hunter_4_ExplosiveBolt",StringComparison.Ordinal)).OrderByDescending(o=>o.EndMsExclusive-o.StartMs).First();var hit=NativeVfxScene.ImpactFor(data,dart)!;
   var dt=dart.StartMs+(long)((hit.StartMs-dart.StartMs)*.5);var fl=NativeVfxScene.Flight(dart,hit,(dt-dart.StartMs)/1000d);var target=Native(fl.Position);var dir=Native((Point3D)NativeVfx.RotateUe(new(1,0,0),fl.Rotation))-new Point3D();dir.Normalize();
   var side=Vector3D.CrossProduct(dir,new(0,0,1));if(side.LengthSquared<1e-6)side=new(0,1,0);side.Normalize();w.SelectTab(0);w.SeekTo(dt);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(target-dir*110+side*55+new Vector3D(0,0,22),target,70));
   int fw=0,fh=0;async Task<byte[]> With(params string[] names){foreach(var x in names)Environment.SetEnvironmentVariable(x,"1");try{await Settle();var c=await w.Gpu.CaptureGpuPixelsAsync();fw=c.Width;fh=c.Height;return c.Pixels;}finally{foreach(var x in names)Environment.SetEnvironmentVariable(x,null);}}
   async Task<int> TrailPixels(string family,string label)
   {
    var priorFilter=NativeVfxScene.SourceFilter;NativeVfxScene.SourceFilter=source=>source.Contains(family,StringComparison.Ordinal);
    try{var trailOff=await With("MVM_NATIVE_VFX_OFF");var trailOn=await With();Save(trailOff,fw,fh,Path.Combine(root,"sova-dart-"+label+"-trail-off.png"));Save(trailOn,fw,fh,Path.Combine(root,"sova-dart-"+label+"-trail-on.png"));return Changed(trailOn,trailOff);}
    finally{NativeVfxScene.SourceFilter=priorFilter;}
   }
   var off=await With("MVM_NATIVE_VFX_OFF");var main=await With(StreamSwitches.Select(x=>x.Variable).ToArray());var all=await With("MVM_VFX_HDR_COVERAGE_ALL");var hdrOff=await With("MVM_VFX_HDR_COVERAGE_OFF");var maskOld=await With("MVM_VFX_FULL_MASK_OFF");var now=await With();var still=await With();
   foreach(var (n,px) in new[]{("off",off),("main",main),("hdr-all",all),("mask-at-colour-size",maskOld),("now",now)})Save(px,fw,fh,Path.Combine(root,"sova-dart-"+n+".png"));
   var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);Save(traced,960,540,Path.Combine(root,"sova-dart-traced.png"));
   bool White(byte[] px,int i)=>WhiteHot(px[i+2],px[i+1],px[i]);
   int NewWhite(byte[] px){var k=0;for(var i=0;i<px.Length;i+=4)if(White(px,i)&&!White(off,i))k++;return k;}
   var dartParts=NativeVfxScene.World(w.Current!).Where(p=>p.Source.Contains("Hunter_4_TeslaTrail_VFX",StringComparison.Ordinal)).ToList();
   var allyTrailPixels=await TrailPixels("Hunter_4_TeslaTrail_VFX","ally");
   var sources=dartParts.GroupBy(p=>p.Source.Split(" / ")[^1]).Select(g=>new{Emitter=g.Key,Count=g.Count(),PeakEmission=g.Max(x=>Math.Max(x.Emission.X,Math.Max(x.Emission.Y,x.Emission.Z))),MaxAlpha=g.Max(x=>x.Alpha),g.First().Surface.Blend,g.First().Surface.Width,g.First().Surface.Height}).ToArray();
   var r=new{TimeMs=dt,dart.ActorGuid,Jitter=Changed(now,still),Changed=Changed(now,off),NowVsHdrOff=Changed(now,hdrOff),NowVsHdrOffAnyLevel=Changed(now,hdrOff,0),NowVsMain=Changed(now,main),MaskChange=Changed(now,maskOld),WhiteMain=NewWhite(main),WhiteHdrAll=NewWhite(all),WhiteNow=NewWhite(now),
    Viewer="ally",IsolatedTrailPixels=allyTrailPixels,NativeSources=dartParts.Select(p=>p.Source).Distinct().ToArray(),HdrCoverageParts=dartParts.Count(GpuWorldRenderer.UsesHdrCoverage),Sources=sources};stats["sova-dart"]=r;
   Require(dartParts.Count>0&&allyTrailPixels>=200&&r.Jitter==0&&r.Changed>=200&&r.HdrCoverageParts==0&&r.NowVsHdrOff==0,"Sova's shock dart draws with the old per-fragment blend (nonempty visible native ally trail, no part uses HDR coverage; no pixel differs by more than 6 levels from the MVM_VFX_HDR_COVERAGE_OFF=1 frame; captures flicker by a level here and there), same time and camera");
   Require(r.WhiteHdrAll>=4000&&r.WhiteNow<=r.WhiteHdrAll/8,"Applied to every agent, HDR coverage turned the dart's trail into a flat white streak (the reason it is scoped to Reyna's kit); scoped, the trail adds at most an eighth of those white pixels");
   NativeVfxScene.ViewerAllyOverride=false;
   var foeOff=await With("MVM_NATIVE_VFX_OFF");var foeHdrOff=await With("MVM_VFX_HDR_COVERAGE_OFF");var foeNow=await With();var foeStill=await With();
   foreach(var (name,px) in new[]{("off",foeOff),("hdr-off",foeHdrOff),("now",foeNow)})Save(px,fw,fh,Path.Combine(root,"sova-dart-foe-"+name+".png"));
   var foeParts=NativeVfxScene.World(w.Current!).Where(p=>p.Source.Contains("Hunter_4_TeslaTrail_FOE_VFX",StringComparison.Ordinal)).ToArray();
   var foeTrailPixels=await TrailPixels("Hunter_4_TeslaTrail_FOE_VFX","foe");
   var foe=new{TimeMs=dt,dart.ActorGuid,Viewer="enemy",IsolatedTrailPixels=foeTrailPixels,Jitter=Changed(foeNow,foeStill),Changed=Changed(foeNow,foeOff),NowVsHdrOff=Changed(foeNow,foeHdrOff),NowVsHdrOffAnyLevel=Changed(foeNow,foeHdrOff,0),HdrCoverageParts=foeParts.Count(GpuWorldRenderer.UsesHdrCoverage),Sources=foeParts.GroupBy(p=>p.Source).Select(g=>new{Source=g.Key,Count=g.Count(),PeakEmission=g.Max(p=>Math.Max(p.Emission.X,Math.Max(p.Emission.Y,p.Emission.Z)))}).ToArray()};stats["sova-dart-foe"]=foe;
   Require(foeParts.Length>0&&foeTrailPixels>=200&&foe.Jitter==0&&foe.Changed>=200&&foe.NowVsHdrOff==0&&foe.HdrCoverageParts==0,"Sova's enemy shock dart retains its nonempty visible native FOE trail and tolerance-bounded HDR-off parity at the same time and camera");
   }
   finally{NativeVfxScene.ViewerAllyOverride=priorViewer;}
  }
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SetViewportMode(ViewportDisplayMode.Lit);
   if(mode is "all" or "sova" or "sova-dart")await DartAsync();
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
    ReynaKit();var hdrFrom=new Point3D(root3.X+230,root3.Y+200,root3.Z+110);var hdrPose=ReynaKitVerification.LookAt(hdrFrom,hdrFrom+new Vector3D(300,0,600),70);
    await Shot("reyna-dismiss-3p","MVM_AGENT_STATES_OFF",300,"Reyna's Dismiss body draws with the native material translation inside the recorded window");
    w.SelectPlayer(dismiss.Player);w.SelectTab(1);w.SeekTo(dismiss.StartMs+200);
    await Shot("reyna-dismiss-pov-start","MVM_NATIVE_VFX_OFF,MVM_AGENT_STATES_OFF",2000,"Her POV shows the native Dismiss screen particles as it starts");
    w.SeekTo(dismiss.StartMs+900);await Shot("reyna-dismiss-pov","MVM_NATIVE_VFX_OFF,MVM_AGENT_STATES_OFF",2000,"Her POV keeps the native Dismiss screen effect through the window");
    w.SelectTab(0);w.SeekTo(t);await HdrCoverageAsync(hdrPose);
   }
   if(mode is "all" or "reyna" or "reyna-tar")await TarAsync();
   if(mode is "all" or "sova" or "vertex-colour")await VertexColourAsync();
   if(mode is "all" or "iso")await IsoUltAsync();
   if(mode is "all" or "smokes")await SmokesAsync(w,root,stats,Require,Settle,spp);
   if(mode is "all" or "smoke-modes")await SmokeModesAsync(w,root,stats,Require,Settle,spp);
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   NativeVfxScene.CheckParts=null;Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);Environment.SetEnvironmentVariable("MVM_REYNA_TAR_OFF",null);Environment.SetEnvironmentVariable("MVM_AGENT_STATES_OFF",null);Environment.SetEnvironmentVariable("MVM_ISO_ULT_NATIVE_OFF",null);
   File.WriteAllText(Path.Combine(root,"native-vfx-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Complete=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(NativeVfxVerification).Assembly.Location),Checks=checks,Stats=stats,Evidence=NativeVfx.Evidence},new JsonSerializerOptions{WriteIndented=true}));
   w.StopPlayback();w.AbortOpen();
  }
 }
}
