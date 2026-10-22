using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// Per-agent native look audit (Gekko, Sage, Miks, Clove's decay, Sova's shock dart, Jett's smoke projectile).
// --audit-native-vfx <new.json> (CPU): every recorded ability class of the audited agents with its status - native (every native visual
// element the class carries is drawn, as a parameter translation), partial (some drawn, the rest listed with the reason) or not drawn (why)
// - the per-instance owner with its basis, and the inferred pieces of its presentation.
// --verify-native-audit <new-dir> (GPU, off-screen): owner inference against the recorded equipment, material isolation (every material
// outside the audit set translates exactly as with MVM_AUDIT_OFF=1), the audit material rules, team variants by viewer, the smoke-ball
// effect container on Jett's projectile flight, determinism, and one same-camera native on/off frame (raster; traced for some) per drawn
// class. Writes native-audit.json plus the frames.
static class NativeVfxAudit
{
 internal sealed record ClassStatus(string ClassPath,string Agent,string Kind,int Instances,string Status,string[] Drawn,string[] NotDrawn,string[] Inferred,object[] Owners);
 static readonly string[] OtherVisuals=["GroundVolumeAreaVisualizationComponent","AresTrailComponent","GrenadeExplodeIndicator_C","DecalComponent"];
 // Emitters of a system: drawn ones and the reason for each that is not.
 static (int Drawn,List<string> Missing) Emitters(NativeVfx vfx,NativeVfx.ParticleSystemData system)
 {
  var drawn=0;var missing=new List<string>();var name=system.Path.Split('/')[^1];
  if(system.Disabled>0)missing.Add($"{name}: {system.Disabled} emitter(s) disabled in the asset (not a gap)");
  foreach(var e in system.Emitters)
  {
   if(e.Kind=="unsupported"){var td=NativeVfx.Text(e.TypeData,"type")??"";missing.Add($"{name}/{e.Name}: {(td=="ParticleModuleTypeDataMesh"?$"mesh {e.Mesh??NativeVfx.Package(NativeVfx.Text(NativeVfx.Field(NativeVfx.Field(e.TypeData,"properties"),"Mesh"),"ObjectPath"))?.Split('/')[^1]} not bundled{((e.Mesh??NativeVfx.Text(NativeVfx.Field(NativeVfx.Field(e.TypeData,"properties"),"Mesh"),"ObjectPath")??"").Contains("ParticleCube",StringComparison.Ordinal)?" (engine ParticleCube: a projected decal volume)":" (export missing)")}":td.Replace("ParticleModuleTypeData","")+" emitter (not drawn by the evaluator)")}");continue;}
   if(e.Material is { } m&&vfx.MaterialData(m) is { } md&&NativeVfx.AuditSuppressed(md) is { } why){missing.Add($"{name}/{e.Name}: {why}{(why.StartsWith("occluder",StringComparison.Ordinal)?" (not a gap)":"")}");continue;}
   if(e.Kind!="mesh"&&vfx.SurfaceFor(e.Material) is null){missing.Add($"{name}/{e.Name}: material {e.Material?.Split('/')[^1]??"(none)"} not bundled");continue;}
   if(e.Kind!="mesh"&&vfx.SpriteSurfaceFor(e.Material) is {FlipColumns:0} sf&&sf.TextureParameter.Contains("Flipbook",StringComparison.OrdinalIgnoreCase)&&NativeVfx.Num(e.Required,"SubImages_Horizontal",1)*NativeVfx.Num(e.Required,"SubImages_Vertical",1)<=1){missing.Add($"{name}/{e.Name}: material-side flipbook whose layout is in the unexported graph");continue;}
   drawn++;
  }
  return(drawn,missing);
 }
 internal static List<ClassStatus> Classify(NativeVfx vfx,AbilityData data)
 {
  var match=MatchData.LoadBundled();var list=new List<ClassStatus>();
  using var context=NativeVfx.EnterAudit(true);
  foreach(var g in data.WorldObjects.Where(o=>o.Kind is "world_object" or "projectile" or "ability_pawn"&&NativeVfxScene.InAuditScope(o.ClassPath)).GroupBy(o=>o.ClassPath).OrderBy(g=>g.Key,StringComparer.Ordinal))
  {
   var drawn=new List<string>();var missing=new List<string>();var inferred=new List<string>();var first=g.First();var agent=first.ClassPath.Split("/Characters/")[1].Split('/')[0];
   var owners=g.OrderBy(o=>o.StartMs).Select(o=>{var (owner,basis)=NativeVfxScene.AuditOwner(data,o);return (object)new{o.ActorGuid,o.StartMs,Owner=owner,Team=owner>=0?match.Players[owner].Team.ToString():null,Basis=basis};}).ToArray();
   if(vfx.ActorFor(first.ClassPath) is not { } actor){list.Add(new(first.ClassPath,agent,first.Kind,g.Count(),"not drawn",[],["class not in the bundle"],[],owners));continue;}
   if(first.Kind=="projectile")
   {
    var placed=g.Count(o=>NativeVfxScene.ImpactFor(data,o) is not null);
    if(placed==0){list.Add(new(first.ClassPath,agent,first.Kind,g.Count(),"not drawn",[],["no recorded impact actor for any instance: the flight between launch and impact cannot be placed (the replay records only the launch)"],[],owners));continue;}
    inferred.Add($"flight between the recorded launch and the assigned recorded impact (ballistic arc or straight segment); {placed} of {g.Count()} instance(s) have an impact");
   }
   if(first.Kind=="ability_pawn")inferred.Add(vfx.PawnTrack(first.ActorGuid) is not null?"root follows the recorded pawn movement samples (linear, shortest-arc yaw); skeletal mesh in bind pose (no animation)":"no recorded pawn track: drawn at the recorded spawn");
   foreach(var c in actor.Components)
   {
    if(c.Particle is null&&c.Mesh is null)continue;
    if(!c.Visible){missing.Add($"{c.Name}: hidden in the class defaults (not a gap)");continue;}
    if(NativeVfxScene.FirstPersonOnly(actor,c)){missing.Add($"{c.Name}: owner-only first-person mesh (not a gap)");continue;}
    if(c.Mesh?.StartsWith("/Game/TEMPASSETS/",StringComparison.Ordinal)==true)continue;
    if(c.Type=="ParticleSystemComponent")
    {
     if(vfx.System(c.Particle) is not { } s){missing.Add($"{c.Name}: system {c.Particle?.Split('/')[^1]} not bundled");continue;}
     var (n,m)=Emitters(vfx,s);missing.AddRange(m);if(n>0)drawn.Add($"{c.Name}: {s.Path.Split('/')[^1]} ({n} emitter(s))");
     if(vfx.FoeVariant(actor.Path,c.Name) is { } foe)inferred.Add($"{c.Name}: enemy viewers see {foe.Split('/')[^1]} (pairing by name)");
     if(actor.Templates.Keys.Any(k=>k.StartsWith("Ally ",StringComparison.Ordinal)))inferred.Add($"{c.Name}: allied viewers see the class default's 'Ally' template (property name)");
     continue;
    }
    if(vfx.Mesh(c.Mesh) is not { } mesh){missing.Add($"{c.Name}: mesh {c.Mesh?.Split('/')[^1]} not bundled");continue;}
    var surfaces=mesh.Sections.Select(sec=>sec.Slot<c.Materials.Length&&c.Materials[sec.Slot] is { } over?over:sec.Slot<mesh.Slots.Length?mesh.Slots[sec.Slot]:null).Select(vfx.SurfaceFor).ToArray();
    if(surfaces.Any(s=>s is not null))drawn.Add($"{c.Name}: mesh {c.Mesh!.Split('/')[^1]}{(c.Type=="SkeletalMeshComponent"?" (bind pose)":"")}");else missing.Add($"{c.Name}: no bundled material for mesh {c.Mesh!.Split('/')[^1]}");
   }
   foreach(var (key,path) in actor.Templates)
   {
    if(key=="Projectile Emitter"&&vfx.System(path) is { } s){var (n,m)=Emitters(vfx,s);missing.AddRange(m);if(n>0)drawn.Add($"class default '{key}': {path.Split('/')[^1]} attached for the flight ({n} emitter(s))");}
    else if(key.Contains("PatchEffectTemplate",StringComparison.Ordinal)||key.Contains("DecalEffectTemplate",StringComparison.Ordinal))missing.Add($"class default '{key}' ({path.Split('/')[^1]}): per-cell patch effect; the patch cells are computed at runtime and not recorded");
   }
   foreach(var (property,fxcPath) in vfx.ActorFxc(actor.Path))
   {
    var when=NativeVfxScene.When(property);var fx=vfx.Fxc(fxcPath);var name=fxcPath.Split('/')[^1];var particles=fx?.Spawners.Where(s=>s.Ally is not null||s.Enemy is not null).ToArray()??[];
    if(particles.Length==0){missing.Add($"'{property}' {name}: no particle spawner (audio, HUD, tracking{(fx?.Spawners.Any(s=>s.Mesh is not null)==true?" or a script-animated mesh":"")} only; not a gap)");continue;}
    if(when==NativeVfxScene.FxcWhen.None){missing.Add($"'{property}' {name}: plays on a hit, ricochet, melee impact, charge-up or indicator the replay does not record (conditional)");continue;}
    var n=0;foreach(var sp in particles)foreach(var t in new[]{sp.Ally,sp.Enemy}.Distinct())if(vfx.System(t) is { } s){var (k,m)=Emitters(vfx,s);n+=k;missing.AddRange(m);}else missing.Add($"'{property}' {name}: system {t?.Split('/')[^1]} not bundled");
    if(n>0){drawn.Add($"'{property}' {name} ({when})");inferred.Add($"'{property}' {name}: when it plays ({when}) is inferred from the property name{(particles.Any(p=>p.Ally!=p.Enemy)?"; ally/enemy template by viewer relation":"")}");}
   }
   if(first.ClassPath.Split('/')[^1].StartsWith("Patch_",StringComparison.Ordinal)&&!missing.Any(m=>m.Contains("per-cell patch effect",StringComparison.Ordinal)))missing.Add("ground patch: its cells spread over the floor at runtime (not recorded) and their visuals come from the patch system, not from a drawable component");
   foreach(var o in actor.Other.Where(o=>OtherVisuals.Contains(o.Type)))missing.Add($"{o.Name} ({o.Type}{(o.Assets.Length>0?": "+string.Join(", ",o.Assets):"")}): {(o.Type is "AresTrailComponent" or "GrenadeExplodeIndicator_C"?"through-wall indicator shown only while the projectile is occluded (conditional, not reproduced)":"runtime component not reproduced")}");
   // gaps: native world-space visuals that should show for an unobstructed viewer and are not drawn; conditional effects and non-visual
   // components are listed but do not make a class partial
   var gaps=missing.Count(m=>!m.EndsWith("not a gap)",StringComparison.Ordinal)&&!m.Contains("(conditional",StringComparison.Ordinal));
   var status=drawn.Count==0?"not drawn":gaps==0?"native":"partial";
   list.Add(new(first.ClassPath,agent,first.Kind,g.Count(),status,[..drawn.Distinct()],[..missing.Distinct()],[..inferred.Distinct()],owners));
  }
  return list;
 }
 static readonly string[] Rules=[
  "Owner of an actor whose agent two players play: the actor it follows from (assigned impact, channel hand-over within 60 ms, an earlier live actor within 150 cm), else the recorded equipment interval of the same ability slot active at the launch (or ended <= 1.5 s before).",
  "ParticleModuleTeamColor on audited materials with a TeamColor parameter: the module's BaseColor (owner's team) or DefaultEnemyColor by viewer relation.",
  "Audited materials only: VAT/position textures are never a colour; decal, FOE, damaged, specular, backface and dissolve vectors are not the tint; a material whose only colour source is a gradient LUT maps its grey mask through it; Opacity Rim parameters give a per-vertex rim opacity; scene-depth outline, reverse depth-fade and occluder materials are not drawn; matcaps and Black_* inputs are never the colour, a greyscale silhouette takes its matcap's view-facing colour; parent defaults are not ranked on 'Tex' in their texture names; 'WPO Shrink when near' fades the particle near the camera; a sprite on a material-side flipbook without a layout is not drawn.",
  "Effect containers named by class defaults or blueprint components play at moments inferred from their property names; spawn/lifetime containers follow the actor, destruction ones stay where it ended."];
 internal static void Write(string file)
 {
  if(File.Exists(file))throw new IOException("Audit output must be new.");var vfx=NativeVfx.LoadBundled();var data=AbilityData.LoadBundled();var classes=Classify(vfx,data);
  File.WriteAllText(file,JsonSerializer.Serialize(new{Bundle=Path.GetFileName(File.ReadAllText(Path.Combine(NativeVfx.DataDirectory,"BUNDLE-SOURCE.txt")).Trim()),AuditMaterials=vfx.AuditMaterials.Count,Counts=classes.GroupBy(c=>c.Status).ToDictionary(x=>x.Key,x=>x.Count()),Classes=classes,Rules,Evidence=NativeVfx.Evidence},new JsonSerializerOptions{WriteIndented=true}));
 }
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>6)n++;return n;}
 static string Signature(IReadOnlyList<NativeVfxScene.Part> parts)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(parts.SelectMany(p=>p.Vertices.SelectMany(BitConverter.GetBytes).Concat(new[]{p.Emission.X,p.Emission.Y,p.Emission.Z,p.Alpha}.SelectMany(BitConverter.GetBytes))).ToArray()));
 public static async Task VerifyAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Native audit verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var passed=false;string? failure=null;
  try
  {
   Require(NativeVfx.Available&&NativeVfxScene.Enabled&&!NativeVfx.AuditOff,"The native VFX bundle is present and the audit presentation is on");
   var vfx=NativeVfx.LoadBundled();var data=AbilityData.LoadBundled();var match=MatchData.LoadBundled();var spp=int.TryParse(Environment.GetEnvironmentVariable("MVM_CAPTURE_SPP"),out var n)?n:48;
   // (1) per-class status
   var classes=Classify(vfx,data);stats["Classes"]=classes;
   Require(classes.Count>=25&&classes.All(c=>c.Status is "native" or "partial" or "not drawn"),"Every recorded audited ability class has a status");
   Require(classes.Where(c=>c.Status=="not drawn").All(c=>c.NotDrawn.Length>0),"Every class that draws nothing says why");
   // (2) owners: two Gekkos; recorded equipment and actor chains
   var gekko=data.WorldObjects.Where(o=>o.ClassPath.Contains("/Characters/AggroBot/",StringComparison.Ordinal)&&o.Kind is "world_object" or "projectile" or "ability_pawn").ToList();
   var unresolved=gekko.Where(o=>NativeVfxScene.AuditOwner(data,o).Owner<0).Select(o=>o.ActorGuid).ToArray();stats["GekkoUnresolved"]=unresolved;
   Require(unresolved.Length==0,"Every recorded Gekko ability actor resolves to one of the two Gekko players");
   int Owner(int guid)=>NativeVfxScene.AuditOwner(data,data.WorldObjects.First(o=>o.ActorGuid==guid)).Owner;
   Require(Owner(6128)==1&&Owner(6152)==1&&Owner(6166)==1,"Mosh 225323: recorded C equip of player 1; its patch and reclaim orb follow it");
   Require(Owner(6224)==8&&Owner(6346)==8&&Owner(6364)==8&&Owner(6262)==8,"Dizzy 235134: recorded E equip of player 8; orb spawner, reclaim orb and plasma shots follow");
   Require(Owner(8352)==1&&Owner(8482)==1&&Owner(8882)==8&&Owner(9010)==8,"Thrash (player 1) and Wingman (player 8) own their reclaim orbs");
   Require(Owner(10830)==8,"An effect context naming another agent (the target) is not taken as the owner");
   // (3) isolation: outside the audit context every material translates exactly as with MVM_AUDIT_OFF=1, and every non-audited actor's
   // world parts are byte-identical with the audit on and off
   var off=Environment.GetEnvironmentVariable("MVM_AUDIT_OFF");NativeVfx before;
   Environment.SetEnvironmentVariable("MVM_AUDIT_OFF","1");try{before=new NativeVfx(NativeVfx.DataDirectory);foreach(var m in vfx.MaterialPaths)before.SurfaceFor(m);}finally{Environment.SetEnvironmentVariable("MVM_AUDIT_OFF",off);}
   static bool Same(NativeVfx.Surface? a,NativeVfx.Surface? b)=>a is null&&b is null||a is not null&&b is not null&&a.Key==b.Key&&a.Bgra.AsSpan().SequenceEqual(b.Bgra)&&a.Tint==b.Tint&&a.Emissive==b.Emissive&&a.Opacity==b.Opacity&&a.Blend==b.Blend&&a.RimMultiply==b.RimMultiply;
   var outside=vfx.MaterialPaths.Count(m=>Same(vfx.SurfaceFor(m),before.SurfaceFor(m)));var old=vfx.MaterialPaths.ToDictionary(m=>m,m=>before.SurfaceFor(m),StringComparer.Ordinal);List<string> inContext;using(NativeVfx.EnterAudit(true))inContext=vfx.MaterialPaths.Where(m=>!Same(vfx.SurfaceFor(m),old[m])).Select(m=>m.Split('/')[^1]).ToList();
   Require(outside==vfx.MaterialPaths.Count,"Outside the audit context every material translates byte-identically to MVM_AUDIT_OFF=1");
   var sampleTimes=new long[]{50818,235600,370617,512500,709757,912500};var otherParts=0;
   foreach(var t in sampleTimes)
   {
    var frame=new ReplayFrame(t,new CameraPose(5000,0,800,0,-10,0,80),0,0,false,false,"audit");static bool Other(NativeVfxScene.Part p)=>!NativeVfxScene.InAuditScope(p.Source.Split(' ')[0]);
    var on=NativeVfxScene.World(frame).Where(Other).ToList();IReadOnlyList<NativeVfxScene.Part> offParts;Environment.SetEnvironmentVariable("MVM_AUDIT_OFF","1");try{offParts=NativeVfxScene.World(frame);}finally{Environment.SetEnvironmentVariable("MVM_AUDIT_OFF",off);}
    otherParts+=on.Count;Require(Signature(on)==Signature(offParts.Where(Other).ToList()),$"{t} ms: every non-audited actor's native parts are byte-identical with the audit off ({on.Count} parts)");
   }
   stats["Isolation"]=new{Materials=vfx.MaterialPaths.Count,AuditSetOnly=vfx.AuditMaterials.Count,ChangedInAuditContext=inContext,SampleTimes=sampleTimes,NonAuditParts=otherParts};
   // (4) the audit material rules on their named cases (audit context)
   const string butterfly="/Game/Characters/Smonk/S0/VFX/_Shared/Materials/SMO_Butterfly-VAT_Continuous_V2_MI";var butterflyBefore=before.SurfaceFor(butterfly)?.TextureParameter;
   using(NativeVfx.EnterAudit(true))
   {
    Require(vfx.SurfaceFor(butterfly) is { } bf&&!bf.TextureParameter.Contains("VAT",StringComparison.Ordinal)&&butterflyBefore?.Contains("VAT",StringComparison.Ordinal)==true,"Clove's butterflies take their colour texture, not the VAT position data");
    Require(vfx.SurfaceFor("/Game/Characters/AggroBot/S0/VFX/_Materials/MI_C/Aggrobot_Perimeter_ring_inst") is null&&vfx.SurfaceFor("/Game/VFX/Materials/2_UD_AllyShadow_MI") is null,"The scene-depth perimeter outline and the reverse depth-fade shadow card are not drawn as solid shapes");
    Require(vfx.SurfaceFor("/Game/Characters/Smonk/S0/VFX/Q/Materials/SMO_Q_Projectile_Trail_MAT")?.Key.Contains("audit-lut",StringComparison.Ordinal)==true,"Clove's decay trail maps its mask through its gradient LUT");
    Require(vfx.SurfaceFor("/Game/Characters/AggroBot/S0/VFX/_Materials/BlobSphereWPO_MI") is {RimMultiply:>0}&&vfx.SurfaceFor("/Game/Characters/Smonk/S0/VFX/Q/Materials/SMO_Q_Bubble_MI") is {RimMultiply:>0},"Bubble shells take the rim opacity of their Opacity Rim parameters");
    Require(vfx.SurfaceFor("/Game/Characters/Thorne/S0/VFX/Materials/Occluder") is null,"Sage's wall occluder card (depth-only material) is not drawn");
    Require(vfx.SurfaceFor("/Game/Characters/Smonk/S0/VFX/Q/Materials/SMO_CircleParticle_Light_DistanceCheck_MI") is {NearFade:>0},"Clove's camera-offset bloom card fades within its shrink-when-near distance");
    Require(vfx.SurfaceFor("/Game/Characters/Iris/S0/VFX/C/Materials/IRIS_C_BasicExplosionLarge_MI")?.TextureParameter.Contains("Glowball",StringComparison.Ordinal)==true,"Miks' windup glow takes its glow-ball texture, not the quads sheet");
    Require(vfx.SurfaceFor("/Game/Characters/AggroBot/S0/VFX/_Materials/AggroBot_FB_Grayscale_MAT") is { } fb&&!fb.TextureParameter.Contains("matcap",StringComparison.OrdinalIgnoreCase),"A matcap is never taken as the colour texture (Gekko's goo flipbook)");
   }
   Require(vfx.SurfaceFor("/Game/VFX/Materials/2_UD_AllyShadow_MI") is not null,"A shared material keeps its previous translation outside the audit context (2_UD_AllyShadow_MI)");
   // (5) team variants by viewer: the owner's team sees the ally templates and team colour, the other team the FOE ones
   var dizzy=data.WorldObjects.First(o=>o.ActorGuid==6224);var tDeploy=dizzy.StartMs+300;
   ReplayFrame Frame(long t,int povGuid)=>new(t,new CameraPose(dizzy.LocationCm.X+300,dizzy.LocationCm.Y,dizzy.LocationCm.Z+200,180,-20,0,80),0,0,false,false,"audit"){Pov=PovKind.CameraAndWeapon,PovCharacterGuid=povGuid};
   var allyView=NativeVfxScene.World(Frame(tDeploy,match.Players[8].CharacterGuid));var enemyView=NativeVfxScene.World(Frame(tDeploy,match.Players[0].CharacterGuid));
   Require(allyView.Any(p=>p.Source.Contains("/Aggrobot_E_bubbleForm / ",StringComparison.Ordinal))&&!allyView.Any(p=>p.Source.Contains("bubbleForm_FOE",StringComparison.Ordinal)),"Dizzy's deploy bubble: the owner's team sees the ally template");
   Require(enemyView.Any(p=>p.Source.Contains("bubbleForm_FOE",StringComparison.Ordinal)),"Dizzy's deploy bubble: the other team sees the FOE template");
   var orb=data.WorldObjects.First(o=>o.ActorGuid==6364);var tOrb=orb.StartMs+3000;
   System.Numerics.Vector3 Light(IReadOnlyList<NativeVfxScene.Part> parts)=>parts.Where(p=>p.Source.Contains("GameObject_Aggrobot_Reclaim_Orb_Turret",StringComparison.Ordinal)&&p.Surface.Material.EndsWith("/BlobSphereWPO_MI",StringComparison.Ordinal)).Select(p=>p.Emission).Aggregate(System.Numerics.Vector3.Zero,(a,b)=>a+b);
   var allyLight=Light(NativeVfxScene.World(Frame(tOrb,match.Players[8].CharacterGuid)));var enemyLight=Light(NativeVfxScene.World(Frame(tOrb,match.Players[0].CharacterGuid)));stats["OrbTeamLight"]=new{Ally=new[]{allyLight.X,allyLight.Y,allyLight.Z},Enemy=new[]{enemyLight.X,enemyLight.Y,enemyLight.Z}};
   NativeVfx.TeamColors? Module(string system)=>vfx.System(system)?.Emitters.Where(e=>e.Material?.EndsWith("/BlobSphereWPO_MI",StringComparison.Ordinal)==true).Select(NativeVfx.TeamColorOf).FirstOrDefault(c=>c is not null);
   var allyModule=Module("/Game/Characters/AggroBot/S0/VFX/PS_E/AggroBot_E_BlobDeath_Replication");var enemyModule=Module("/Game/Characters/AggroBot/S0/VFX/PS_E/AggroBot_E_BlobDeath_VFX");
   static double Cos(System.Numerics.Vector3 a,Vector3D b){var d=a.X*b.X+a.Y*b.Y+a.Z*b.Z;var n=Math.Sqrt(a.X*a.X+a.Y*a.Y+a.Z*a.Z)*b.Length;return n<=0?0:d/n;}
   stats["OrbTeamModule"]=new{Ally=allyModule?.Ally,Enemy=enemyModule?.Enemy,AllyCos=allyModule is null?0:Cos(allyLight,allyModule.Ally),EnemyCos=enemyModule is null?0:Cos(enemyLight,enemyModule.Enemy)};
   // the owner's team sees the 'Ally Orb VFX' system (its shell emitter carries no TeamColor module: neutral), the other team the class default
   // system, whose TeamColor module paints the shell red
   Require(Cos(allyLight,allyModule?.Ally??new Vector3D(1,1,1))>.995&&enemyModule is not null&&Cos(enemyLight,enemyModule.Enemy)>.995&&enemyLight.X>enemyLight.Z*4,"Reclaim-orb bubble shell: the owner's team sees the ally system's colour, the other team the TeamColor module's enemy red");
   // (6) Jett's smoke ball: the projectile's play-until-trigger effect container follows the inferred flight
   var smoke=data.WorldObjects.Where(o=>o.ClassPath.EndsWith("/Projectile_Wushu_4_Smoke",StringComparison.Ordinal)&&NativeVfxScene.ImpactFor(data,o) is not null).OrderBy(o=>o.StartMs).First();var impact=NativeVfxScene.ImpactFor(data,smoke)!;
   var tMid=smoke.StartMs+(impact.StartMs-smoke.StartMs)/2;var ball=NativeVfxScene.World(Frame(tMid,-1)).Where(p=>p.Source.Contains("Wushu_4_SmokeBall_Proj",StringComparison.Ordinal)).ToList();
   var flight=NativeVfxScene.Flight(smoke,impact,(tMid-smoke.StartMs)/1000d).Position;var head=new Point3D(flight.X,-flight.Y,flight.Z);
   var nearest=ball.SelectMany(p=>Enumerable.Range(0,p.Vertices.Length/12).Select(i=>new Point3D(p.Vertices[i*12],p.Vertices[i*12+1],p.Vertices[i*12+2]))).Select(q=>(q-head).Length).DefaultIfEmpty(double.MaxValue).Min();
   stats["JettSmokeBall"]=new{smoke.ActorGuid,tMid,Parts=ball.Count,NearestVertexCm=nearest};
   Require(ball.Count>0&&nearest<150,"Jett's smoke ball (FXC_Wushu_4_SmokeProjectile) is drawn on the inferred projectile flight");
   // (7) determinism
   foreach(var t in new long[]{tDeploy,tOrb,tMid,370617,709757})Require(Signature(NativeVfxScene.World(Frame(t,-1)))==Signature(NativeVfxScene.World(Frame(t,-1))),$"Re-seeking {t} ms gives byte-identical parts");
   // (8) GPU frames per drawn class
   var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
   var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Native audit check",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
   w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
   async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
   try
   {
    for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SetViewportMode(ViewportDisplayMode.Lit);w.SelectTab(0);var frames=new List<object>();var index=0;
    foreach(var c in classes.Where(c=>c.Status!="not drawn"))
    {
     var o=data.WorldObjects.Where(x=>x.ClassPath==c.ClassPath&&(x.Kind!="projectile"||NativeVfxScene.ImpactFor(data,x) is not null)).OrderByDescending(x=>x.EndMsExclusive-x.StartMs).FirstOrDefault();if(o is null)continue;
     // the moment of the instance's life (250 ms steps, first 6 s; a projectile's flight) where the class draws the most native parts
     var last=o.Kind=="projectile"?NativeVfxScene.ImpactFor(data,o)!.StartMs-1:Math.Min(o.EndMsExclusive-1,o.StartMs+6000);var classPath=c.ClassPath;
     int Count(long at)=>NativeVfxScene.World(new ReplayFrame(at,new CameraPose(o.LocationCm.X+300,o.LocationCm.Y,o.LocationCm.Z+200,180,-20,0,80),0,0,false,false,"audit")).Count(p=>p.Source.StartsWith(classPath+" ",StringComparison.Ordinal));
     var t=Enumerable.Range(0,(int)((last-o.StartMs)/250)+1).Select(k=>o.StartMs+k*250L).Select(x=>(T:x,N:Count(x))).OrderByDescending(x=>x.N).ThenBy(x=>x.T).First().T;
     var at=NativeVfxShots.ActorAt(data,vfx,o,t);var target=new Point3D(at.X,at.Y,at.Z+(o.Kind=="world_object"?40:0));var dist=o.Kind=="projectile"?260:c.ClassPath.Contains("Patch_",StringComparison.Ordinal)||c.ClassPath.Contains("Wall",StringComparison.Ordinal)||c.ClassPath.Contains("Explosion",StringComparison.Ordinal)?700:350;
     var best=(Eye:new Point3D(),Changed:-1,On:Array.Empty<byte>(),Off:Array.Empty<byte>(),W:0,H:0,Parts:0,Sources:Array.Empty<string>());
     foreach(var (az,el) in from e in new[]{25.0,55.0} from a in Enumerable.Range(0,3) select(a*120.0+30,e))
     {
      var eye=target+new Vector3D(Math.Cos(az*Math.PI/180)*Math.Cos(el*Math.PI/180)*dist,Math.Sin(az*Math.PI/180)*Math.Cos(el*Math.PI/180)*dist,Math.Sin(el*Math.PI/180)*dist);
      w.SetFreePoseForChecks(ReynaKitVerification.LookAt(eye,target,70));Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);w.SeekTo(t);await Settle();var on=await w.Gpu.CaptureGpuPixelsAsync();var parts=w.Gpu.LastNativeVfxParts;var sources=w.Gpu.LastNativeVfxSources.Where(s=>s.StartsWith(c.ClassPath+" ",StringComparison.Ordinal)).ToArray();
      Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF","1");w.SeekTo(t+1);await Settle();var none=await w.Gpu.CaptureGpuPixelsAsync();Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);
      var d=Changed(on.Pixels,none.Pixels);if(d>best.Changed)best=(eye,d,on.Pixels,none.Pixels,on.Width,on.Height,parts,sources);
     }
     var name=$"{++index:00}-{c.ClassPath.Split('/')[^1]}";Save(best.On,best.W,best.H,Path.Combine(root,name+".png"));Save(best.Off,best.W,best.H,Path.Combine(root,name+"-off.png"));
     var traced=index%4==1;if(traced){w.SetFreePoseForChecks(ReynaKitVerification.LookAt(best.Eye,target,70));w.SeekTo(t);await Settle();var tr=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);Save(tr,960,540,Path.Combine(root,name+"-traced.png"));}
     frames.Add(new{File=name,c.ClassPath,c.Status,o.ActorGuid,TimeMs=t,Eye=new[]{best.Eye.X,best.Eye.Y,best.Eye.Z},Target=new[]{target.X,target.Y,target.Z},Changed=best.Changed,best.Parts,ClassSources=best.Sources,Traced=traced});
     Require(best.Changed>=150&&best.Sources.Length>0,$"{c.ClassPath.Split('/')[^1]} ({c.Status}): its native parts draw on screen");
    }
    stats["Frames"]=frames;
   }
   finally{w.StopPlayback();w.AbortOpen();}
   passed=true;
  }
  catch(Exception error){failure=error.Message;throw;}
  finally
  {
   File.WriteAllText(Path.Combine(root,"native-audit.json"),JsonSerializer.Serialize(new{Passed=passed,Complete=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(NativeVfxAudit).Assembly.Location),Checks=checks,Stats=stats,Rules,Evidence=NativeVfx.Evidence},new JsonSerializerOptions{WriteIndented=true,NumberHandling=System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals}));
  }
 }
}
