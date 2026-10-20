using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Per-agent native look audit (Gekko, Sage, Miks' thumper, Clove's decay, Sova's shock dart, Jett's smoke projectile). Bundle data from
// build_native_vfx.py: fxc_spawns (the spawners each effect container declares, Super chain merged), actors[].fxc (class-default
// properties naming effect-container classes) and recorded_pawn_tracks (movement samples of recorded ability pawns, corrected export).
internal sealed partial class NativeVfx
{
 // MVM_AUDIT_OFF=1 restores the presentation before this audit (impact choice, 1P meshes, team swaps, pawn tracks, world effect
 // containers, LUT/32-bit alpha/polar remap material translation); with the g1 bundle it reproduces the earlier build.
 internal static bool AuditOff=>Environment.GetEnvironmentVariable("MVM_AUDIT_OFF")=="1";
 internal sealed record FxcSpawner(string Component,string Type,string? Ally,string? Enemy,string? Mesh,Vector3D Location,Vector3D RotationDeg,Vector3D Scale);
 internal sealed record FxcData(string Path,FxcSpawner[] Spawners,IReadOnlyDictionary<string,double> Scalars);
 internal sealed record PawnSample(long TimeMs,Point3D PositionUe,double YawDeg);
 readonly object worldFxGate=new();Dictionary<string,FxcData>? fxcData;Dictionary<string,(string Property,string Fxc)[]>? actorFxc;Dictionary<string,Dictionary<string,string>>? actorFoe;Dictionary<int,PawnSample[]>? pawnTracks;
 void LoadWorldFx()
 {
  lock(worldFxGate)
  {
   if(fxcData is not null)return;var root=document.RootElement;var fx=new Dictionary<string,FxcData>(StringComparer.Ordinal);var af=new Dictionary<string,(string,string)[]>(StringComparer.Ordinal);var foe=new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal);var pt=new Dictionary<int,PawnSample[]>();
   if(Field(root,"fxc_spawns").ValueKind==JsonValueKind.Object)foreach(var f in root.GetProperty("fxc_spawns").EnumerateObject())
   {
    var spawners=Field(f.Value,"spawners").ValueKind==JsonValueKind.Array?f.Value.GetProperty("spawners").EnumerateArray().Select(s=>new FxcSpawner(Text(s,"component")??"",Text(s,"type")??"",Text(s,"ally"),Text(s,"enemy"),Text(s,"mesh"),Vec(Field(s,"location")),Rot(Field(s,"rotation")),Vec(Field(s,"scale"),1,1,1))).ToArray():[];
    var scalars=new Dictionary<string,double>(StringComparer.Ordinal);if(Field(f.Value,"scalars").ValueKind==JsonValueKind.Object)foreach(var s in f.Value.GetProperty("scalars").EnumerateObject())if(s.Value.ValueKind==JsonValueKind.Number)scalars[s.Name]=s.Value.GetDouble();
    fx[f.Name]=new(f.Name,spawners,scalars);
   }
   foreach(var a in root.GetProperty("actors").EnumerateObject())
   {
    if(Field(a.Value,"fxc").ValueKind==JsonValueKind.Object)af[a.Name]=a.Value.GetProperty("fxc").EnumerateObject().Where(x=>x.Value.ValueKind==JsonValueKind.String).Select(x=>(x.Name,x.Value.GetString()!)).ToArray();
    if(Field(a.Value,"foe_variants").ValueKind==JsonValueKind.Object)foe[a.Name]=a.Value.GetProperty("foe_variants").EnumerateObject().Where(x=>x.Value.ValueKind==JsonValueKind.String).ToDictionary(x=>x.Name,x=>x.Value.GetString()!,StringComparer.Ordinal);
   }
   var tracks=Field(Field(root,"recorded_pawn_tracks"),"tracks");
   if(tracks.ValueKind==JsonValueKind.Object)foreach(var t in tracks.EnumerateObject())if(int.TryParse(t.Name,out var guid))pt[guid]=t.Value.EnumerateArray().Select(s=>new PawnSample((long)s[0].GetDouble(),new(s[1].GetDouble(),s[2].GetDouble(),s[3].GetDouble()),s[4].GetDouble())).OrderBy(s=>s.TimeMs).ToArray();
   pawnTracks=pt;actorFxc=af;actorFoe=foe;fxcData=fx;
  }
 }
 internal FxcData? Fxc(string? path){LoadWorldFx();return path is not null&&fxcData!.TryGetValue(path,out var f)?f:null;}
 internal IReadOnlyList<(string Property,string Fxc)> ActorFxc(string actorPath){LoadWorldFx();return actorFxc!.TryGetValue(actorPath,out var a)?a:[];}
 // Enemy-coloured sibling of a component's template (bundle foe_variants; pairing inferred from the names).
 internal string? FoeVariant(string actorPath,string component){LoadWorldFx();return actorFoe!.TryGetValue(actorPath,out var m)&&m.TryGetValue(component,out var f)?f:null;}
 internal PawnSample[]? PawnTrack(int guid){LoadWorldFx();return pawnTracks!.TryGetValue(guid,out var t)?t:null;}
}

internal static partial class NativeVfxScene
{
 // The ability actors this audit presents with their class-default effect containers, CDO particle templates and recorded pawn tracks.
 // Smokes, Reyna and Iso keep their own streams' presentation.
 static readonly string[] AuditScope=["/Characters/AggroBot/","/Characters/Thorne/","/Characters/Iris/S0/Ability_4/","/Characters/Smonk/S0/Ability_Q/","/Characters/Hunter/S0/Ability_4/","/Characters/Wushu/S0/Ability_4/Projectile_"];
 internal static bool InAuditScope(string classPath)=>!NativeVfx.AuditOff&&AuditScope.Any(a=>classPath.Contains(a,StringComparison.Ordinal));
 // Components named *1P (PawnMesh1P, CosmeticCharacterMesh1P, WeaponMesh1P) are the owning player's first-person meshes (bOnlyOwnerSee is
 // set by the native constructors, not serialized): never drawn on a world actor. Inferred from the ShooterGame 1P/3P naming.
 internal static bool FirstPersonOnly(NativeVfx.Component c)=>!NativeVfx.AuditOff&&c.Name.EndsWith("1P",StringComparison.Ordinal);

 // ---- recorded impacts. Each projectile's impact, one-to-one in launch order. Candidates (same agent, compatible effect context) are the
 // world objects created during the flight (up to 500 ms after the projectile's end) and a projectile that takes over exactly when this one
 // ends (a chained projectile: Dizzy's flight hands over to her orb-spawner fall). Preference: on the launch heading (within 15°), then
 // created when the projectile's channel closed (within 60 ms), then the earliest; never one an earlier projectile already claimed. The
 // earlier rule (first object of the agent) gave two Jett smokes thrown 1.1 s apart the same smoke, and a re-thrown thumper the previous
 // thumper's pulse.
 static readonly object impactGate=new();static AbilityData? impactData;static Dictionary<int,AbilityData.Object>? impacts;
 static AbilityData.Object? AssignedImpact(AbilityData data,AbilityData.Object projectile)
 {
  if(NativeVfx.AuditOff)return data.WorldObjects.Where(o=>o.Kind=="world_object"&&Agent(o.ClassPath)==Agent(projectile.ClassPath)&&o.StartMs>=projectile.StartMs&&o.StartMs<=projectile.EndMsExclusive+500&&(projectile.ContextCharacterGuid==0||o.ContextCharacterGuid==0||o.ContextCharacterGuid==projectile.ContextCharacterGuid)).OrderBy(o=>o.StartMs).FirstOrDefault();
  lock(impactGate){if(!ReferenceEquals(impactData,data)||impacts is null){impacts=AssignImpacts(data);impactData=data;}return impacts.TryGetValue(projectile.ActorGuid,out var o)?o:null;}
 }
 static Dictionary<int,AbilityData.Object> AssignImpacts(AbilityData data)
 {
  var result=new Dictionary<int,AbilityData.Object>();var claimed=new HashSet<int>();
  foreach(var p in data.WorldObjects.Where(o=>o.Kind=="projectile").OrderBy(o=>o.StartMs).ThenBy(o=>o.ActorGuid))
  {
   var agent=Agent(p.ClassPath);
   var candidates=data.WorldObjects.Where(o=>o.ActorGuid!=p.ActorGuid&&!claimed.Contains(o.ActorGuid)&&Agent(o.ClassPath)==agent&&(p.ContextCharacterGuid==0||o.ContextCharacterGuid==0||o.ContextCharacterGuid==p.ContextCharacterGuid)
    &&(o.Kind=="world_object"&&o.StartMs>=p.StartMs&&o.StartMs<=p.EndMsExclusive+500||o.Kind=="projectile"&&o.StartMs>p.StartMs&&Math.Abs(o.StartMs-p.EndMsExclusive)<=20)).ToList();
   if(candidates.Count==0)continue;var a=Ue(p.LocationCm);
   double Heading(AbilityData.Object o){var d=Ue(o.LocationCm)-a;if(d.X*d.X+d.Y*d.Y<50*50)return 0;return Math.Abs(((Math.Atan2(d.Y,d.X)*180/Math.PI-p.YawDeg)%360+540)%360-180);}
   bool AtEnd(AbilityData.Object o)=>Math.Abs(o.StartMs-p.EndMsExclusive)<=60;
   var pick=candidates.Where(o=>Heading(o)<=15).OrderBy(o=>AtEnd(o)?0:1).ThenBy(o=>o.StartMs).FirstOrDefault()??candidates.Where(AtEnd).OrderBy(o=>o.StartMs).FirstOrDefault()??candidates.OrderBy(o=>o.StartMs).First();
   result[p.ActorGuid]=pick;claimed.Add(pick.ActorGuid);
  }
  return result;
 }

 // ---- recorded pawn root. An ability pawn (Gekko's Wingman, Thrash) follows its recorded movement samples (corrected parser export,
 // remote_character_movement: capsule centre and yaw), linearly interpolated, yaw by the shortest arc; null without a track.
 internal static Func<double,Matrix3D>? PawnPath(NativeVfx vfx,AbilityData.Object o)
 {
  if(NativeVfx.AuditOff||o.Kind!="ability_pawn"||vfx.PawnTrack(o.ActorGuid) is not {Length:>0} track)return null;var times=track.Select(x=>(double)x.TimeMs).ToArray();
  return s=>
  {
   var t=o.StartMs+s*1000;var i=Array.BinarySearch(times,t);if(i<0)i=~i-1;i=Math.Clamp(i,0,track.Length-1);var j=Math.Min(track.Length-1,i+1);var a=track[i];var b=track[j];
   var f=j==i||b.TimeMs==a.TimeMs?0:Math.Clamp((t-a.TimeMs)/(b.TimeMs-a.TimeMs),0,1);var dy=((b.YawDeg-a.YawDeg)%360+540)%360-180;
   return Trs((Vector3D)a.PositionUe+((Vector3D)b.PositionUe-(Vector3D)a.PositionUe)*f,new(0,a.YawDeg+dy*f,0),new(1,1,1));
  };
 }

 // ---- team variants a class default names "Ally <component>" (Gekko's reclaim orbs: "Ally Orb VFX" for the Orb_VFX component): the
 // blueprint swaps that component's template for viewers allied with the owner (inferred from the property name; the CDO component holds
 // the template everyone else sees).
 // Enemy viewers see the component's enemy-coloured sibling system when the bundle pairs one (Sova's shock trail/AOE *_FOE_VFX).
 internal static string? TeamTemplate(NativeVfx vfx,NativeVfx.Actor actor,NativeVfx.Component c,bool? ally)=>NativeVfx.AuditOff?null:ally==false?vfx.FoeVariant(actor.Path,c.Name):AllyTemplate(actor,c,ally);
 internal static string? AllyTemplate(NativeVfx.Actor actor,NativeVfx.Component c,bool? ally)
 {
  if(ally!=true||NativeVfx.AuditOff)return null;var key=Norm(c.Name);foreach(var (k,v) in actor.Templates)if(k.StartsWith("Ally ",StringComparison.Ordinal)&&Norm(k[5..])==key)return v;return null;
  static string Norm(string s)=>s.Replace("_GEN_VARIABLE","",StringComparison.Ordinal).Replace("_","",StringComparison.Ordinal).Replace(" ","",StringComparison.Ordinal).ToLowerInvariant();
 }

 // ---- class-default effect containers played on a world actor. When each plays is inferred from the property name (the blueprint graph
 // that calls them is not exported): Landing/Deploy/Spawn/Explosion ("Exposion FXC") at the recorded spawn; *Loop/Active/Timer for the
 // recorded lifetime (attached); Destroyed/Timed Out at the recorded destruction (only when the replay closed the channel; one of them);
 // WindUp before each thump of a thumper (slams at WindupDuration + k*ThumpDuration from the class defaults, which the recorded concuss
 // pulse spawns at +1.0/+3.0/+5.0 s match). Hit/Ricochet/Travel/StickIndicator/ChargeUp and HUD-only containers have no recorded moment
 // here and are not played. Each container's spawners: the ally or enemy template by viewer relation (enemy when unknown) at the spawner's
 // Offset/Rotation/Scale; with a ParticleSystemBaseRadius class default and an actor Radius the system scales by Radius/BaseRadius
 // (inferred: Clove's decay explosion 400/600). Mesh spawners (Sage's slow-orb mesh in its patch-spawn container) are animated by the
 // container's script and are not drawn.
 enum FxcWhen{None,Spawn,Lifetime,End,Windup}
 static FxcWhen When(string property)
 {
  var p=property.Replace(" ","",StringComparison.Ordinal).Replace("_","",StringComparison.Ordinal).ToLowerInvariant();
  if(p.Contains("windup",StringComparison.Ordinal))return p.Contains("projectile",StringComparison.Ordinal)?FxcWhen.None:FxcWhen.Windup;
  if(p.Contains("destroyed",StringComparison.Ordinal)||p.Contains("timedout",StringComparison.Ordinal))return FxcWhen.End;
  if(p.Contains("loop",StringComparison.Ordinal)||p.Contains("active",StringComparison.Ordinal)||p.Contains("timer",StringComparison.Ordinal))return FxcWhen.Lifetime;
  if(p.Contains("landing",StringComparison.Ordinal)||p.Contains("deploy",StringComparison.Ordinal)||p.Contains("spawn",StringComparison.Ordinal)||p.Contains("exposion",StringComparison.Ordinal)||p.Contains("explosion",StringComparison.Ordinal))return FxcWhen.Spawn;
  return FxcWhen.None;
 }
 // Class-default particle templates the blueprint spawns attached to the actor for its whole life (Clove's decay nade "Projectile Emitter").
 static readonly string[] AttachedTemplates=["Projectile Emitter"];
 static void AddWorldFx(List<Part> parts,NativeVfx vfx,NativeVfx.Actor actor,AbilityData.Object o,Func<double,Matrix3D> at,double age,double stop,bool? ally,Point3D eye,ICollection<string>? notes)
 {
  var tail=TailMs/1000d;
  foreach(var key in AttachedTemplates)
  {
   if(!actor.Templates.TryGetValue(key,out var path)||vfx.System(path) is not { } system||age>stop+tail)continue;
   AddSystem(parts,vfx,system,new(at,age,stop,o.ActorGuid*7919+key.Length,o.ClassPath+" / "+key+" / "+path),eye,false);notes?.Add($"{o.ClassPath} #{o.ActorGuid}: class default '{key}' attached for the recorded flight");
  }
  var endPlayed=false;
  foreach(var (property,fxcPath) in vfx.ActorFxc(actor.Path).OrderBy(x=>x.Property.Contains("Destroyed",StringComparison.OrdinalIgnoreCase)?0:1).ThenBy(x=>x.Property,StringComparer.Ordinal))
  {
   var when=When(property);if(when==FxcWhen.None||vfx.Fxc(fxcPath) is not { } fxc||!fxc.Spawners.Any(s=>s.Ally is not null||s.Enemy is not null))continue;
   if(when==FxcWhen.End){if(!o.EndRecorded||endPlayed)continue;endPlayed=true;}
   var life=fxc.Scalars.TryGetValue("InitialLifeSpan",out var l)&&l>0?l:0;
   List<(double Start,double Length)> windows=when switch{FxcWhen.Spawn=>[(0d,life>0?life:stop)],FxcWhen.Lifetime=>[(0d,stop)],FxcWhen.End=>[(stop,life>0?life:1d)],FxcWhen.Windup=>WindupWindows(actor,stop),_=>new List<(double,double)>()};
   var scale=fxc.Scalars.TryGetValue("ParticleSystemBaseRadius",out var baseRadius)&&baseRadius>0&&actor.Scalars.TryGetValue("Radius",out var radius)&&radius>0?radius/baseRadius:1;var k=0;
   foreach(var (start,length) in windows)
   {
    k++;var a=age-start;if(a<0||a>length+tail)continue;
    foreach(var sp in fxc.Spawners)
    {
     var template=ally==true?sp.Ally??sp.Enemy:sp.Enemy??sp.Ally;if(vfx.System(template) is not { } system)continue;var local=Trs(sp.Location*scale,sp.RotationDeg,sp.Scale*scale);
     Func<double,Matrix3D> place;if(when==FxcWhen.Lifetime)place=s=>{var m=local;m.Append(at(start+s));return m;};else{var fixedAt=local;fixedAt.Append(at(Math.Min(start,Math.Max(0,stop))));place=_=>fixedAt;}
     AddSystem(parts,vfx,system,new(place,a,length,o.ActorGuid*131+k*17+sp.Component.Length,o.ClassPath+" / "+property+" / "+template),eye,false);
    }
    notes?.Add($"{o.ClassPath} #{o.ActorGuid}: '{property}' {fxcPath.Split('/')[^1]} ({when}, window {start:0.###}+{length:0.###} s, inferred from the property name{(scale!=1?$", scale {scale:0.###}":"")})");
   }
  }
 }
 static List<(double Start,double Length)> WindupWindows(NativeVfx.Actor actor,double stop)
 {
  var list=new List<(double,double)>();if(!actor.Scalars.TryGetValue("WindupDuration",out var w)||!actor.Scalars.TryGetValue("ThumpDuration",out var d)||w<=0||d<=0)return list;
  for(var slam=w;slam<=stop+1e-6&&list.Count<64;slam+=d)list.Add((slam-w,w));return list;
 }
}
