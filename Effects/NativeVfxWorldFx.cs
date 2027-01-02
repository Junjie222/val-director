using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Per-agent native look audit (Gekko, Sage, Miks' thumper, Clove's decay, Sova's shock dart, Jett's smoke projectile). Bundle data from
// build_native_vfx.py: fxc_spawns (the spawners each effect container declares, Super chain merged), actors[].fxc (class-default
// properties and blueprint components naming effect-container classes) and recorded_pawn_tracks (movement samples of recorded ability
// pawns, corrected export). Every rule here applies only while an audited actor is placed (the audit context: impacts, owners, team
// variants, effect containers, pawn tracks and the audit material rules, which then translate every material that actor draws, through
// a separate surface cache). Other actors never enter the context. IsAuditMaterial/AuditMaterials only report which materials the
// audit context draws that no other actor can reach.
internal sealed partial class NativeVfx
{
 // MVM_AUDIT_OFF=1 restores the presentation before this audit (impact choice, 1P meshes, team swaps, pawn tracks, owners, world effect
 // containers, team colours and the audit material rules); with the g6 bundle it reproduces the previous build (with a later bundle,
 // newly bundled systems, materials and skeletal-mesh slots of the audited agents still show). World()/Pov() read the variable once
 // per call (CacheAuditOff); elsewhere it is read on use.
 [ThreadStatic] static int auditOffCached;
 internal static bool AuditOff=>auditOffCached==0?Environment.GetEnvironmentVariable("MVM_AUDIT_OFF")=="1":auditOffCached==1;
 internal static AuditOffScope CacheAuditOff(){var scope=new AuditOffScope(auditOffCached);auditOffCached=Environment.GetEnvironmentVariable("MVM_AUDIT_OFF")=="1"?1:2;return scope;}
 internal readonly struct AuditOffScope(int previous):IDisposable{public void Dispose()=>auditOffCached=previous;}
 internal sealed record FxcSpawner(string Component,string Type,string? Ally,string? Enemy,string? Mesh,Vector3D Location,Vector3D RotationDeg,Vector3D Scale);
 internal sealed record FxcData(string Path,FxcSpawner[] Spawners,IReadOnlyDictionary<string,double> Scalars);
 internal sealed record PawnSample(long TimeMs,Point3D PositionUe,double YawDeg);
 readonly object worldFxGate=new();Dictionary<string,(double Speed,double Gravity)>? movement;Dictionary<string,FxcData>? fxcData;Dictionary<string,(string Property,string Fxc)[]>? actorFxc;Dictionary<string,Dictionary<string,string>>? actorFoe;Dictionary<int,PawnSample[]>? pawnTracks;
 void LoadWorldFx()
 {
  lock(worldFxGate)
  {
   if(fxcData is not null)return;var fx=new Dictionary<string,FxcData>(StringComparer.Ordinal);var af=new Dictionary<string,(string,string)[]>(StringComparer.Ordinal);var foe=new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal);var pt=new Dictionary<int,PawnSample[]>();var mv=new Dictionary<string,(double,double)>(StringComparer.Ordinal);var seen=new HashSet<string>(StringComparer.Ordinal);var named=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
   foreach(var root in documents.Select(d=>d.RootElement))
   {
   if(Field(root,"fxc_spawns").ValueKind==JsonValueKind.Object)foreach(var f in root.GetProperty("fxc_spawns").EnumerateObject())
   {
    if(fx.ContainsKey(f.Name))continue;var spawners=Field(f.Value,"spawners").ValueKind==JsonValueKind.Array?f.Value.GetProperty("spawners").EnumerateArray().Select(s=>new FxcSpawner(Text(s,"component")??"",Text(s,"type")??"",Text(s,"ally"),Text(s,"enemy"),Text(s,"mesh"),Vec(Field(s,"location")),Rot(Field(s,"rotation")),Grown(Vec(Field(s,"scale"),1,1,1)))).ToArray():[];
    var scalars=new Dictionary<string,double>(StringComparer.Ordinal);if(Field(f.Value,"scalars").ValueKind==JsonValueKind.Object)foreach(var s in f.Value.GetProperty("scalars").EnumerateObject())if(s.Value.ValueKind==JsonValueKind.Number)scalars[s.Name]=s.Value.GetDouble();
    fx[f.Name]=new(f.Name,spawners,scalars);
   }
   foreach(var a in root.GetProperty("actors").EnumerateObject())
   {
    if(!seen.Add(a.Name))continue;if(LastName(a.Name).StartsWith("FXC_",StringComparison.Ordinal))named[a.Name]=a.Value;if(Field(a.Value,"fxc").ValueKind==JsonValueKind.Object)af[a.Name]=a.Value.GetProperty("fxc").EnumerateObject().Where(x=>x.Value.ValueKind==JsonValueKind.String).Select(x=>(x.Name,x.Value.GetString()!)).ToArray();
    if(Field(a.Value,"other_components").ValueKind==JsonValueKind.Array)foreach(var o in a.Value.GetProperty("other_components").EnumerateArray())if(Field(o,"movement") is {ValueKind:JsonValueKind.Object} m&&Num(m,"ProjectileSpeed",0)>0)mv[a.Name]=(Num(m,"ProjectileSpeed"),Num(m,"ProjectileGravityScale",double.NaN));
    if(Field(a.Value,"foe_variants").ValueKind==JsonValueKind.Object)foe[a.Name]=a.Value.GetProperty("foe_variants").EnumerateObject().Where(x=>x.Value.ValueKind==JsonValueKind.String).ToDictionary(x=>x.Name,x=>x.Value.GetString()!,StringComparer.Ordinal);
   }
   var tracks=Field(Field(root,"recorded_pawn_tracks"),"tracks");
   if(tracks.ValueKind==JsonValueKind.Object)foreach(var t in tracks.EnumerateObject())if(int.TryParse(t.Name,out var guid))pt[guid]=t.Value.EnumerateArray().Select(s=>new PawnSample((long)s[0].GetDouble(),new(s[1].GetDouble(),s[2].GetDouble(),s[3].GetDouble()),s[4].GetDouble())).OrderBy(s=>s.TimeMs).ToArray();
   }
   foreach(var (path,a) in named)
   {
    // An effect class that is in the set as a thing of its own keeps its systems there.
    if((!fx.TryGetValue(path,out var said)||!Shows(said))&&Field(a,"spawners").ValueKind==JsonValueKind.Array&&OwnSpawners(a) is { } own&&Shows(own)){fx[path]=own with{Path=path};continue;}
    if(said is not null&&Shows(said)||Field(a,"components").ValueKind==JsonValueKind.Array&&a.GetProperty("components").EnumerateArray().Any(c=>Text(c,"particle") is not null))continue;
    var slots=Field(a,"templates").ValueKind==JsonValueKind.Object?a.GetProperty("templates").EnumerateObject().Where(x=>x.Value.ValueKind==JsonValueKind.String&&systems.ContainsKey(x.Value.GetString()!)).Select(x=>(x.Name,x.Value.GetString()!)):[];
    var script=Field(Field(a,"script"),"particles");var starts=NamedStarts(path,slots,script.ValueKind==JsonValueKind.Array?script.EnumerateArray().Select(x=>x.GetString()??"").Where(systems.ContainsKey).Distinct(StringComparer.Ordinal):[]);
    if(starts.Length>0)fx[path]=new(path,[..said?.Spawners??[],..starts],said?.Scalars??new Dictionary<string,double>(StringComparer.Ordinal));
   }
   pawnTracks=pt;movement=mv;actorFxc=af;actorFoe=foe;fxcData=fx;
  }
  static bool Shows(FxcData f)=>f.Spawners.Any(s=>s.Ally is not null||s.Enemy is not null);
  static FxcData OwnSpawners(JsonElement a)
  {
   var scalars=new Dictionary<string,double>(StringComparer.Ordinal);if(Field(a,"scalars").ValueKind==JsonValueKind.Object)foreach(var s in a.GetProperty("scalars").EnumerateObject())if(s.Value.ValueKind==JsonValueKind.Number)scalars[s.Name]=s.Value.GetDouble();
   return new("",[..a.GetProperty("spawners").EnumerateArray().Select(s=>new FxcSpawner(Text(s,"component")??"",Text(s,"type")??"",Text(s,"ally"),Text(s,"enemy"),null,Vec(Field(s,"offset")),Rot(Field(s,"rotation")),Grown(Vec(Field(s,"scale"),1,1,1))))],scalars);
  }
 }
 // A size of zero is where the effect's own script starts to grow it from (Waylay's return point): the grown size is 1.
 static Vector3D Grown(Vector3D scale)=>scale==default?new(1,1,1):scale;
 internal FxcData? Fxc(string? path){LoadWorldFx();return path is not null&&fxcData!.TryGetValue(path,out var f)?f:null;}
 internal IReadOnlyList<(string Property,string Fxc)> ActorFxc(string actorPath){LoadWorldFx();return actorFxc!.TryGetValue(actorPath,out var a)?a:[];}
 // Enemy-coloured sibling of a component's template (bundle foe_variants; pairing inferred from the names).
 internal string? FoeVariant(string actorPath,string component){LoadWorldFx();return actorFoe!.TryGetValue(actorPath,out var m)&&m.TryGetValue(component,out var f)?f:null;}
 internal PawnSample[]? PawnTrack(int guid){LoadWorldFx();return pawnTracks!.TryGetValue(guid,out var t)?t:null;}
 // The class's own projectile movement (bundle other_components[].movement: FiniteSpeedMovement ProjectileSpeed cm/s, ProjectileGravityScale).
 internal (double Speed,double Gravity)? ProjectileMovement(string actorPath){LoadWorldFx();return movement!.TryGetValue(actorPath,out var m)?m:null;}

 // ---- audit context: set while an audited actor is placed (NativeVfxScene.World). SurfaceFor applies the audit translation rules only
 // there, with its own cache, so a material shared with another agent keeps its previous translation on that agent.
 [ThreadStatic] static bool auditContext;readonly ConcurrentDictionary<string,Surface?> auditSurfaces=new(StringComparer.Ordinal);
 // audit materials whose only colour candidate is a graph-only alpha gradient (SurfaceFor, audit context), with the reason
 readonly ConcurrentDictionary<string,string> auditGradient=new(StringComparer.Ordinal);
 internal string? AuditGradientOnly(string? material){if(material is null)return null;using(EnterAudit(true))SurfaceFor(material);return auditGradient.TryGetValue(material,out var why)?why:null;}
 // the same masks' luminance profile across V (mean of the first and last texel rows and of the brightest row, 0..255): a ribbon's V runs
 // from one side of the trail to the other, so only a mask that falls off to both V edges is a cross-section (AuditCrossSection)
 internal sealed record RibbonMask(string Mask,double First,double Last,double Peak){internal bool CrossSection=>Peak>0&&First<=.25*Peak&&Last<=.25*Peak;}
 readonly ConcurrentDictionary<string,RibbonMask> auditRibbonMasks=new(StringComparer.Ordinal);
 internal RibbonMask? AuditRibbonMask(string? material){if(material is null)return null;using(EnterAudit(true))SurfaceFor(material);return auditRibbonMasks.TryGetValue(material,out var r)?r:null;}
 // Not drawn on a ribbon (audit context): a graph-only alpha-gradient mask that stays bright across V gives the trail no cross-section
 // (Clove's decay trail: Wraith_hand_energy_mask varies only along U; drawn, the ribbon was a flat opaque band through its LUT).
 internal string? AuditRibbonGradient(string? material)=>AuditRibbonMask(material) is {CrossSection:false} r?$"graph-only alpha-gradient mask ({r.Mask}) stays bright across the ribbon (its first and last texel rows average {r.First/Math.Max(1e-9,r.Peak):0.00} and {r.Last/Math.Max(1e-9,r.Peak):0.00} of its brightest row) and varies only along the trail: no cross-section; the trail's side falloff, waves and noise are in the unexported graph (drawn, a flat opaque band), not drawn":null;
 internal static RibbonMask RibbonProfile(string mask,int w,int h,byte[] px)
 {
  double Row(int y){double s=0;for(var x=0;x<w;x++){var i=(y*w+x)*4;s+=Math.Max(px[i],Math.Max(px[i+1],px[i+2]));}return s/Math.Max(1,w);}
  var peak=0.0;for(var y=0;y<h;y++)peak=Math.Max(peak,Row(y));return new(mask,Row(0),Row(Math.Max(0,h-1)),peak);
 }
 internal static bool InAuditContext=>auditContext&&!AuditOff;
 internal static AuditScope EnterAudit(bool on){var scope=new AuditScope(auditContext);auditContext=on;return scope;}
 internal readonly struct AuditScope(bool previous):IDisposable{public void Dispose()=>auditContext=previous;}
 // ---- material reach (reporting and isolation evidence; independent of MVM_AUDIT_OFF). Audit: what the audit context draws for an audited
 // actor - its visible non-1P components' templates with their ally/FOE siblings, mesh slots and overrides (with their _Ally_ variants),
 // the attached class-default templates and the spawners of the effect containers it plays - and no other actor can reach (Iso's and
 // Reyna's excluded). Other: everything any non-audited actor can reach (every component, template, HUD particle and effect container).
 readonly object auditGate=new();(HashSet<string> Audit,HashSet<string> Other)? reach;
 internal (IReadOnlySet<string> Audit,IReadOnlySet<string> Other) MaterialReach()
 {
  lock(auditGate)
  {
   if(reach is null)
   {
    var mine=new HashSet<string>(StringComparer.Ordinal);var others=new HashSet<string>(StringComparer.Ordinal);
    void Mat(string? m,HashSet<string> into){if(m is null)return;into.Add(m);if(m.Contains("_Enemy_NoHit_",StringComparison.Ordinal))into.Add(m.Replace("_Enemy_NoHit_","_Ally_",StringComparison.Ordinal));}
    void Mesh(string? mesh,HashSet<string> into){if(mesh is not null&&meshFiles.TryGetValue(mesh,out var mf))foreach(var slot in mf.Slots)Mat(slot,into);}
    void Sys(string? path,HashSet<string> into){if(path is null||!systems.TryGetValue(path,out var s))return;foreach(var e in s.Emitters){Mat(e.Material,into);foreach(var n in e.NamedMaterials??[])Mat(n,into);Mesh(e.Mesh,into);}}
    foreach(var (path,actor) in actors)
    {
     if(NativeVfxScene.AuditClass(path))
     {
      foreach(var c in actor.Components.Where(c=>c.Visible&&!c.Name.EndsWith("1P",StringComparison.Ordinal))){Sys(c.Particle,mine);Sys(FoeVariant(path,c.Name),mine);Mesh(c.Mesh,mine);foreach(var m in c.Materials)Mat(m,mine);}
      foreach(var (key,t) in actor.Templates)if(key.StartsWith("Ally ",StringComparison.Ordinal)||NativeVfxScene.AttachedTemplate(key))Sys(t,mine);
      foreach(var (property,f) in ActorFxc(path))if(NativeVfxScene.When(property)!=NativeVfxScene.FxcWhen.None&&Fxc(f) is { } fx)foreach(var sp in fx.Spawners){Sys(sp.Ally,mine);Sys(sp.Enemy,mine);}
      continue;
     }
     foreach(var c in actor.Components){Sys(c.Particle,others);Mesh(c.Mesh,others);foreach(var m in c.Materials)Mat(m,others);Sys(FoeVariant(path,c.Name),others);}
     foreach(var t in actor.Templates.Values)Sys(t,others);foreach(var h in actor.HudParticles)Sys(h.Particle,others);
     foreach(var (_,f) in ActorFxc(path))if(Fxc(f) is { } fx)foreach(var sp in fx.Spawners){Sys(sp.Ally,others);Sys(sp.Enemy,others);Mesh(sp.Mesh,others);}
    }
    mine.ExceptWith(others);mine.RemoveWhere(m=>m.Contains("/Characters/Sequoia/",StringComparison.Ordinal)||m.Contains("/Characters/Vampire/",StringComparison.Ordinal));
    others.IntersectWith(materials.Keys);mine.IntersectWith(materials.Keys);reach=(mine,others);
   }
   return reach.Value;
  }
 }
 internal IReadOnlyCollection<string> AuditMaterials=>AuditOff?[]:MaterialReach().Audit;
 internal bool IsAuditMaterial(string material)=>!AuditOff&&MaterialReach().Audit.Contains(material);
 // Audit materials not drawn, with the reason: graphs whose look is a scene-depth effect the renderer cannot evaluate per particle.
 //  Deadeye_SlowZone_Perimiter_Mat (Mosh pit perimeter): a depth-fade outline where the 600 cm cylinder meets the ground; drawn as a
 //   mesh it was a solid cyan shell.
 //  Alpha_DepthFade_Reverse (Thrash's UD_FakeShadow card 96 cm above its root): opacity rises with distance behind scene geometry, so the
 //   card shows only where it is occluded; drawn as a sprite it was a black disc floating above the pawn.
 internal static string? AuditSuppressed(JsonElement m)
 {
  if(Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(c=>Text(c,"path")?.EndsWith("/Deadeye_SlowZone_Perimiter_Mat",StringComparison.Ordinal)==true))return "scene-depth intersection outline (Deadeye_SlowZone_Perimiter_Mat)";
  var sw=Field(m,"switches");if(sw.ValueKind==JsonValueKind.Object&&sw.TryGetProperty("Alpha_DepthFade_Reverse_aToggle",out var r)&&r.ValueKind==JsonValueKind.True)return "reverse depth-fade opacity (Alpha_DepthFade_Reverse_aToggle)";
  // Sage wall's Wall_Extras card: material "Occluder" (Opaque, Unlit, no inputs) writes depth for the wall's effects; drawn it was a
  // screen-filling white card (inferred from the name and the empty graph inputs).
  if(Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(c=>Text(c,"path")?.EndsWith("/Occluder",StringComparison.Ordinal)==true))return "occluder material (depth only)";
  return null;
 }
 // Vectors that are not a particle's tint: decal-only inputs, the enemy (FOE) colour, damaged-state, specular and backface colours.
 internal static bool AuditTintSkip(string name)=>new[]{"Decal","FOE","Foe","Enemy","Damaged","Specular","Backface","Albedo Low","Dissolve"}.Any(x=>name.Contains(x,StringComparison.Ordinal));
 // A texture whose colour channels agree everywhere (a greyscale mask).
 internal static bool AuditGrey(byte[] px){var off=0;for(var i=0;i<px.Length;i+=4)if(Math.Abs(px[i]-px[i+1])>8||Math.Abs(px[i+1]-px[i+2])>8)off++;return off<=px.Length/4/100;}
 // A texture whose border is black (>= 90% of its border texels) while its alpha over that black border averages > 0.15: the alpha channel
 // is packed data, not the colour's coverage (SurfaceFor, audit context).
 internal static bool AuditPackedAlpha(int w,int h,byte[] px)
 {
  if(w<4||h<4)return false;var border=0;var black=0;double alpha=0;
  void At(int x,int y){var i=(y*w+x)*4;border++;if(Math.Max(px[i],Math.Max(px[i+1],px[i+2]))>=16)return;black++;alpha+=px[i+3]/255.0;}
  for(var x=0;x<w;x++){At(x,0);At(x,h-1);}for(var y=1;y<h-1;y++){At(0,y);At(w-1,y);}
  return black>=.9*border&&alpha/Math.Max(1,black)>.15;
 }
 // An emitter whose particle colour modules (StartColor, ColorOverLife, ColorScaleOverLife tables) carry no hue: every RGB entry neutral.
 static readonly ConditionalWeakTable<Emitter,StrongBox<bool>> neutralColour=new();
 internal static bool NeutralColour(Emitter e)=>neutralColour.GetValue(e,x=>new(Neutral(x))).Value;
 static bool Neutral(Emitter x)
 {
  foreach(var m in x.Modules)
  {
   if(ModuleKind(m)?.StartsWith("ParticleModuleColor",StringComparison.Ordinal)!=true)continue;var p=Props(m);
   foreach(var name in new[]{"StartColor","ColorOverLife","ColorScaleOverLife"})
   {
    var d=Field(p,name);if(d.ValueKind!=JsonValueKind.Object)continue;var t=Field(d,"Table");var v=Field(t,"Values");if(v.ValueKind!=JsonValueKind.Array||Num(t,"EntryStride",0)!=3)return false;
    var values=v.EnumerateArray().Select(n=>n.GetDouble()).ToArray();
    for(var i=0;i+2<values.Length;i+=3){var hi=Math.Max(values[i],Math.Max(values[i+1],values[i+2]));var lo=Math.Min(values[i],Math.Min(values[i+1],values[i+2]));if(hi-lo>.02*Math.Max(1e-6,Math.Abs(hi)))return false;}
   }
  }
  return true;
 }
 // A greyscale goo silhouette shaded by a matcap (the audit matcap rule) on a graph with a "ColorSwitch" dynamic parameter, whose emitter
 // feeds no hue (Thrash's and Wingman's VanishGoo splats Aggrobot_X_32/33/35_goo_MI and Aggrobot_Q_Trail_VanishGoo_02_Inst: particle colour
 // white or 0.9125 grey, ColorSwitch 0 -> 1 -> 0 over life): the goo's hue is chosen inside the unexported graph, so the translation is a
 // grey silhouette (drawn, metre-sized dark grey shapes trailed Thrash). Not drawn. An emitter that feeds a hue keeps drawing (Wingman's
 // yellow bubble trail on Aggrobot_simple_bubbles, ColorSwitch 1).
 internal bool GraphColour(Emitter e)=>InAuditContext&&graphColour.GetValue(e,x=>new(GraphColourOf(x))).Value;
 readonly ConditionalWeakTable<Emitter,StrongBox<bool>> graphColour=new();
 bool GraphColourOf(Emitter e)=>SurfaceFor(e.Material) is { } s&&s.Key.Contains("+audit-matcap:",StringComparison.Ordinal)&&Math.Abs(s.Tint.X-s.Tint.Y)<1e-6&&Math.Abs(s.Tint.Y-s.Tint.Z)<1e-6&&DynamicNames(e.Material)?.Contains("ColorSwitch",StringComparer.Ordinal)==true&&NeutralColour(e);
 // The packed goo mask's burst colour (its first ColorOverLife entry) is a flash that fades to black within a quarter of the life while the
 // goo itself stays opaque: the goo keeps a third of that colour under the flash. The share is inferred; the graph is not exported.
 internal Vector3D GooColour(Emitter e)=>gooColour.GetValue(e,x=>new(GooColourOf(x))).Value;
 readonly ConditionalWeakTable<Emitter,StrongBox<Vector3D>> gooColour=new();
 Vector3D GooColourOf(Emitter e)
 {
  if(SurfaceFor(e.Material) is not { } s||!s.Key.Contains("+goo-mask:",StringComparison.Ordinal))return default;
  foreach(var m in e.Modules)if(ModuleKind(m)=="ParticleModuleColorOverLife"&&Field(Field(Field(Props(m),"ColorOverLife"),"Table"),"Values") is {ValueKind:JsonValueKind.Array} v&&v.GetArrayLength()>=6)return new Vector3D(v[0].GetDouble(),v[1].GetDouble(),v[2].GetDouble())/3;
  return default;
 }
 // ParticleModuleTeamColor (Riot): the TeamColor material parameter it writes per particle, BaseColor for the owner's team and
 // DefaultEnemyColor for the other team (colour-blind variants are not applied).
 internal sealed record TeamColors(Vector3D Ally,Vector3D Enemy);
 static readonly ConditionalWeakTable<Emitter,TeamColors> teamColors=new();static readonly TeamColors NoTeam=new(new(1,1,1),new(1,1,1));
 internal static TeamColors? TeamColorOf(Emitter e)
 {
  var t=teamColors.GetValue(e,x=>{foreach(var m in x.Modules)if(ModuleKind(m)=="ParticleModuleTeamColor"){var p=Props(m);Vector3D C(string n){var c=Field(p,n);return new(Num(c,"R",1),Num(c,"G",1),Num(c,"B",1));}return new(C("BaseColor"),C("DefaultEnemyColor"));}return NoTeam;});
  return ReferenceEquals(t,NoTeam)?null:t;
 }
 // ParticleModuleRequired.bKillOnDeactivate: the emitter's particles die when its system deactivates (read for audited projectiles only).
 internal static bool KillOnDeactivate(Emitter e)=>Bool(e.Required,"bKillOnDeactivate");
 internal bool HasTeamColor(string material)=>materials.TryGetValue(material,out var m)&&Field(Field(m,"vectors"),"TeamColor").ValueKind==JsonValueKind.Object;
 // The material graph's dynamic parameter names in slot order (bundle dynamic_names from CachedExpressionData; null when not bundled).
 internal string[]? DynamicNames(string? material)=>material is not null&&materials.TryGetValue(material,out var m)&&Field(m,"dynamic_names") is {ValueKind:JsonValueKind.Array} a?a.EnumerateArray().Select(x=>x.GetString()??"").ToArray():null;
 // The dynamic parameter names an emitter feeds: its ParameterDynamic modules' ParamNames, a None slot taking the material graph's name.
 readonly ConditionalWeakTable<Emitter,string[]> emitterDynamicNames=new();
 internal string[] EmitterDynamicNames(Emitter e)=>emitterDynamicNames.GetValue(e,x=>
 {
  var names=new List<string>();var slots=DynamicNames(x.Material);
  foreach(var m in x.Modules)if(ModuleKind(m)=="ParticleModuleParameterDynamic"&&Field(Props(m),"DynamicParams") is {ValueKind:JsonValueKind.Array} a){var i=0;foreach(var d in a.EnumerateArray()){var n=Text(d,"ParamName")??"None";names.Add(n=="None"&&slots is {Length:4}&&i<4?slots[i]:n);i++;}}
  return [..names];
 });
 // A material-side flipbook whose layout lives in the unexported graph: the particle feeds a "Flipbook" phase (dynamic parameter) but the
 // material names no Rows/Columns and the emitter no sub-images (Clove's decay burst SMO_Q_Impact_TFX, a 3 x 2 sheet, and its smoke shell).
 // Drawn, the whole sheet showed on one plane; it is not drawn. The same for a sheet on a mesh (the smoke cones of Gekko's Mosh Pit), and for a
 // sheet that holds a different picture in each colour channel, the particle picking the channel ("RandomChannel": the energy flares of
 // Deadlock's devices, which came out as rows of red and green flares).
 internal bool GraphFlipbook(Emitter e,Surface? s)
 {
  if(s is null||Num(e.Required,"SubImages_Horizontal",1)*Num(e.Required,"SubImages_Vertical",1)>1)return false;var names=EmitterDynamicNames(e);
  return names.Contains("RandomChannel",StringComparer.Ordinal)||s.FlipColumns==0&&(names.Any(n=>n.Equals("Flipbook",StringComparison.OrdinalIgnoreCase))||e.Kind=="mesh"&&names.Any(IsPhase)&&s.TextureParameter.Contains("Flipbook",StringComparison.OrdinalIgnoreCase));
 }
 // The grid the emitters of a material cut its picture into; null when none of them does.
 (int Columns,int Rows)? SheetCut(string material)=>(sheetCuts??=systems.Values.SelectMany(s=>s.Emitters).Where(e=>e.Kind=="sprite"&&e.Material is not null).Select(e=>(e.Material,Cut:((int)Num(e.Required,"SubImages_Horizontal",1),(int)Num(e.Required,"SubImages_Vertical",1)))).Where(e=>e.Cut.Item1*e.Cut.Item2>1).GroupBy(e=>e.Material!,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.First().Cut,StringComparer.Ordinal)).TryGetValue(material,out var cut)?cut:null;
 Dictionary<string,(int Columns,int Rows)>? sheetCuts;
 // A picture that is cut into a grid is the sheet of that grid (SmokePoof_4x4), not the even noise or soft square the graph lays over it: with
 // that one, Brimstone's smoke opened in overlapping squares. Null keeps the picked picture; an opacity sheet already does its work.
 internal static string? SheetPicture(string picked,IEnumerable<(string Name,string Picture)> pictures,int columns,int rows)
 {
  bool Sheet(string picture)=>global::System.Text.RegularExpressions.Regex.IsMatch(picture,$"_{columns}x{rows}([^0-9]|$)")||picture.EndsWith("FB",StringComparison.Ordinal);var all=pictures.ToArray();var now=all.FirstOrDefault(p=>p.Name==picked).Picture??"";
  if(global::System.Text.RegularExpressions.Regex.IsMatch(now,"[0-9]x[0-9]|FB|[Ss]heet|[Ff]lipbook")||all.Any(p=>(p.Name.Contains("Alpha",StringComparison.OrdinalIgnoreCase)||p.Name.Contains("Opacity",StringComparison.OrdinalIgnoreCase))&&Sheet(p.Picture)))return null;
  return all.Where(p=>Sheet(p.Picture)).Select(p=>p.Name).FirstOrDefault();
 }
 // A card whose picture has no shape (a cloud or noise tile, bright up to all four edges) gets its shape from the graph, which is not exported.
 // Drawn as it is, it is a hard square in the air; it fades out towards the inscribed circle instead (a guess, like the glow of a material
 // without a picture). Not for screen effects, cut-out materials and picture sheets.
 readonly Dictionary<string,Surface> softCards=new(StringComparer.Ordinal);
 internal Surface SoftCard(Surface s)
 {
  if(s.Opaque||s.Blend.EndsWith("BLEND_Masked",StringComparison.Ordinal)||s.FlipColumns>1||s.Flipbook is not null)return s;var key=s.Material+"|"+s.Key;lock(softCards)if(softCards.TryGetValue(key,out var cached))return cached;
  var card=Shapeless(s)?Rounded(s):s;lock(softCards)softCards[key]=card;return card;
 }
 internal static bool Shapeless(Surface s)
 {
  if(s.Width<8||s.Height<8)return s.Key!="white"&&Enumerable.Range(0,s.Width*s.Height).All(i=>Seen(s,i%s.Width,i/s.Width)>.2);int w=s.Width,h=s.Height;double whole=0;var count=0;
  for(var y=0;y<h;y+=Math.Max(1,h/64))for(var x=0;x<w;x+=Math.Max(1,w/64)){whole+=Seen(s,x,y);count++;}whole/=count;
  double Side(Func<int,(int X,int Y)> at,int n){double sum=0;for(var i=0;i<n;i++){var (x,y)=at(i);sum+=Seen(s,x,y);}return sum/n;}
  var side=new[]{Side(i=>(i,0),w),Side(i=>(i,h-1),w),Side(i=>(0,i),h),Side(i=>(w-1,i),h)}.Min();return side>.2&&side>.6*whole;
 }
 // How much of a texel shows: its coverage, on an additive material times its light.
 static double Seen(Surface s,int x,int y){var i=(y*s.Width+x)*4;var a=s.Bgra[i+3]/255d;return s.Additive?a*Math.Max(s.Bgra[i],Math.Max(s.Bgra[i+1],s.Bgra[i+2]))/255d:a;}
 static Surface Rounded(Surface s)
 {
  int w=Math.Clamp(s.Width,64,256),h=Math.Clamp(s.Height,64,256);var px=new byte[w*h*4];
  for(var y=0;y<h;y++)for(var x=0;x<w;x++)
  {
   var from=(y*s.Height/h*s.Width+x*s.Width/w)*4;var i=(y*w+x)*4;var dx=(x+.5)/w-.5;var dy=(y+.5)/h-.5;var f=Math.Clamp((.5-Math.Sqrt(dx*dx+dy*dy))/.3,0,1);f=f*f*(3-2*f);
   for(var c=0;c<3;c++)px[i+c]=s.Additive?(byte)Math.Round(s.Bgra[from+c]*f):s.Bgra[from+c];px[i+3]=(byte)Math.Round(s.Bgra[from+3]*f);
  }
  return s with{Key=s.Key+"+soft",Width=w,Height=h,Bgra=px};
 }
 // The names the game's materials use for how far a picture sheet has played (0 to 1).
 internal static readonly string[] PhaseNames=["AnimPhase","Anim Phase","AnimationPhase","Animation Phase","FlipBook Phase"];
 internal static bool IsPhase(string? name)=>PhaseNames.Contains(name,StringComparer.OrdinalIgnoreCase);
}

internal static partial class NativeVfxScene
{
 // The ability actors presented from their class data: class-default effect containers, CDO particle templates, native flight values and the
 // viewer's team templates. Every agent is, also one nobody has looked at yet, except the classes below, which keep the presentation that was
 // made and reviewed for them (Reyna's kit, Iso's arena and duel, Sova's recon bolt and Fury, Clove's and Jett's own pieces, Miks's and Omen's
 // smokes and dash). A class of those agents that has no presentation of its own is named in OwnPresentationExcept.
 // MVM_AUDIT_SCOPE_EXTRA=<path part>,<path part>: further exceptions, for trying a class of those agents this way.
 static readonly string[] OwnPresentation=["/Characters/Vampire/","/Characters/Sequoia/","/Characters/Hunter/S0/Ability_Q/","/Characters/Hunter/S0/Ability_X/","/Characters/Smonk/","/Characters/Wushu/","/Characters/Iris/S0/Ability_E/","/Characters/Iris/S0/Ability_Q/","/Characters/Wraith/S0/Ability_4/","/Characters/Wraith/S0/Ability_E/","/Characters/Wraith/S0/Ability_X/","/Characters/_Core/","/Characters/Global/"];
 static readonly string[] OwnPresentationExcept=["/Characters/Smonk/S0/Ability_Q/","/Characters/Wushu/S0/Ability_4/Projectile_","/Characters/Wraith/S0/Ability_4/Projectile_","/Characters/Sequoia/S0/Ability_4/GameObject_Sequoia_4_MovingCover",
  ..Environment.GetEnvironmentVariable("MVM_AUDIT_SCOPE_EXTRA")?.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)??[]];
 internal static bool InAuditScope(string classPath)=>!NativeVfx.AuditOff&&AuditClass(classPath);
 // A class of the audit scope whether or not the audit is on (reporting and isolation evidence).
 internal static bool AuditClass(string classPath)
 {
  if(!classPath.Contains("/Characters/",StringComparison.Ordinal))return false;foreach(var a in OwnPresentation)if(classPath.Contains(a,StringComparison.Ordinal)){foreach(var b in OwnPresentationExcept)if(classPath.Contains(b,StringComparison.Ordinal))return true;return false;}
  return true;
 }
 // Components named *1P (PawnMesh1P, CosmeticCharacterMesh1P, WeaponMesh1P) are the owning player's first-person meshes (bOnlyOwnerSee is
 // set by the native constructors, not serialized): never drawn on a world actor. Inferred from the ShooterGame 1P/3P naming.
 internal static bool FirstPersonOnly(NativeVfx.Actor actor,NativeVfx.Component c)=>InAuditScope(actor.Path)&&c.Name.EndsWith("1P",StringComparison.Ordinal);
 // A particle component that does not auto-activate is otherwise taken to start at the actor's spawn (AddActor). One named as a range,
 // placement, targeting or preview indicator is the owner's aid while placing or using the ability (Chamber's teleport anchor carries
 // AnchorRangePlacement, a disc scaled to the whole teleport range, and AnchorRangeActivation): the game starts it for the owner only
 // and the replay does not record that, so it is not drawn. Inferred from the component names; no bundled class before this rule
 // carried such a component.
 internal static bool OwnerIndicator(NativeVfx.Component c)=>!c.AutoActivate&&c.Type=="ParticleSystemComponent"&&
  (c.Name.Contains("Range",StringComparison.Ordinal)||c.Name.Contains("Placement",StringComparison.Ordinal)||c.Name.Contains("Targeting",StringComparison.Ordinal)||c.Name.Contains("Preview",StringComparison.Ordinal)||c.Name.Contains("Indicator",StringComparison.Ordinal))
  // Mesh aids of the same kind: the guide meshes of a redirected throw (Hush's BlockedIntersectionPointGuideMesh and guiding arrows)
  // and the hologram allies see of a cloaked device (Killjoy's InvisMesh). Shown to the owner or the owner's team only; not drawn.
  ||c.Type is "StaticMeshComponent" or "SkeletalMeshComponent"&&(c.Name.Contains("GuideMesh",StringComparison.Ordinal)||c.Name.Contains("GuidingArrow",StringComparison.Ordinal)||c.Name.StartsWith("InvisMesh",StringComparison.Ordinal));
 // A component's override material named as an overlay (Killjoy's nanoswarm: mi_killjoyGrenade_overlay_01 over the grenade's own
 // AB_Killjoy_S0_4_SwarmGrenade_MI) is a glow layer the blueprint adds, not the surface: where the mesh has its own slot material that
 // one is drawn. Inferred from the material names; drawn as the surface, the overlay's HDR colour made the grenade solid magenta.
 internal static bool OverlayOverride(string material)=>material.Split('/')[^1].Contains("overlay",StringComparison.OrdinalIgnoreCase);
 // Verification only (--capture-native-shots "only"/"explode"): keep only the world parts whose source passes.
 internal static Func<string,bool>? SourceFilter;
 // Viewer relation of the audited actor being placed (null outside the audit scope or when unknown); read by TeamFactor.
 [ThreadStatic] static bool? relation;
 // Set while an audited projectile is placed: when its recorded flight ends (impact or channel close) its systems deactivate and the
 // particles of emitters flagged bKillOnDeactivate end with them (the engine kills them; without this Dizzy's 200 s GlowDark and 10 s
 // light cards of each plasma shot lingered as a full-screen haze for the 3 s tail). Destruction containers are their own systems.
 [ThreadStatic] static bool killOnDeactivate;
 // ParticleModuleTeamColor on an audited material with a TeamColor parameter: the module's ally or enemy colour by viewer relation
 // replaces the material's TeamColor default when that vector was the tint, else multiplies the emission (inferred wiring). Unknown
 // relation: unchanged.
 static Vector3D TeamFactor(NativeVfx.Emitter e,NativeVfx.Surface s)
 {
  if(relation is not { } ally||NativeVfx.TeamColorOf(e) is not { } team||!(activeBundle??NativeVfx.LoadBundled()).HasTeamColor(s.Material))return new(1,1,1);
  var c=ally?team.Ally:team.Enemy;return s.TintVector=="TeamColor"?new(c.X/Math.Max(1e-6,s.Tint.X),c.Y/Math.Max(1e-6,s.Tint.Y),c.Z/Math.Max(1e-6,s.Tint.Z)):c;
 }

 // Surface.NearOffset/NearFade (audit "WPO Shrink when near"): opacity over the distance from the camera after the particle's camera offset.
 static double NearFactor(NativeVfx.Surface s,Point3D center,Point3D eye,double cameraOffset)=>Math.Clamp(((center-eye).Length-cameraOffset-s.NearOffset)/Math.Max(1,s.NearFade),0,1);
 // A sprite whose colour is a flipbook sheet the material lays out itself (texture named *Flipbook*, no Rows/Columns parameters and no
 // Cascade sub-images): the layout is in the unexported graph, so drawing it would show the whole sheet (Gekko's reclaim-orb goo splash).
 // A sheet can also carry its layout in its name (Smoke_4x4): it is one when the particle feeds a phase.
 internal static bool UnlaidFlipbook(NativeVfx.Particle p)=>p.Columns*p.Rows==1&&p.Surface is {FlipColumns:0} s&&(s.TextureParameter.Contains("Flipbook",StringComparison.OrdinalIgnoreCase)||p.NamedDynamic?.Any(d=>NativeVfx.IsPhase(d.Name))==true&&System.Text.RegularExpressions.Regex.IsMatch(s.TextureParameter,"_[2-9]x[2-9](_|$)"));
 // A particle's dynamic parameter by name: the module's ParamName, else the material graph's name for the same slot (a module whose four
 // ParamNames are None feeds the material's DynamicParameter slots by index, as the engine does; Sova's AOE_Sphere: Fresnel, FadeDist).
 internal static double? AuditDynamic(NativeVfx vfx,NativeVfx.Particle p,params string[] names)
 {
  if(p.NamedDynamic is not { } d)return null;foreach(var n in names)if(p.Param(n) is { } v)return v;
  if(d.Length!=4||vfx.DynamicNames(p.Surface?.Material) is not {Length:4} slots)return null;
  for(var i=0;i<4;i++)if(d[i].Name=="None"&&names.Contains(slots[i],StringComparer.Ordinal))return d[i].Value;
  return null;
 }
 // A sprite on a material-side flipbook (Rows and Columns/Column material scalars, no Cascade sub-images) whose particle carries an
 // "Animation Phase" dynamic parameter (Miks' glyph sheet IRIS_Energy-05_FB on IRIS_MeshFlipbook_MAT, 4 x 4): the frame is phase x frames,
 // row-major, as the AnimPhase rule of the evaluator. Without it the whole 16-glyph sheet was drawn on one quad. Inferred from the names.
 internal static NativeVfx.Particle AuditFlipbook(NativeVfx vfx,NativeVfx.Particle p)
 {
  if(p.Emitter.Kind=="mesh"||p.Columns*p.Rows!=1||p.Surface is not {FlipColumns:>1,FlipRows:>0} s||AuditDynamic(vfx,p,NativeVfx.PhaseNames) is not { } phase)return p;
  var frames=s.FlipColumns*s.FlipRows;var fi=Math.Clamp((int)Math.Floor(Math.Clamp(phase,0,.9999)*frames),0,frames-1);return p with{Columns=s.FlipColumns,Rows=s.FlipRows,Frame=fi,Next=fi,FrameBlend=0};
 }
 // A textureless translucent material on a flat mesh particle (Clove's SMO_CircleParticle_* circle cards on Simple_Plane, whose only
 // parameter is "falloff") takes the procedural radial falloff a sprite of that material gets ("falloff" as its exponent, audit context);
 // drawn as a mesh it was a uniform square under the decay explosion. Inferred from the material name and parameters.
 static NativeVfx.Surface AuditPlane(NativeVfx vfx,NativeVfx.Surface s,NativeVfx.MeshData mesh)
 {
  var b=mesh.Bounds;var flat=Math.Min(b.SizeX,Math.Min(b.SizeY,b.SizeZ))<=.01*Math.Max(b.SizeX,Math.Max(b.SizeY,b.SizeZ));
  return s.Key=="white"&&!s.Opaque&&flat?vfx.SpriteSurfaceFor(s.Material)??s:s;
 }
 // A translucent mesh-particle material whose graph names a dynamic parameter "Fresnel" (Sova's shock-dart AOE_Sphere: Fresnel 2 -> 10 over
 // the particle's life, no other inputs) takes it as the exponent of a rim opacity (1 - |N.V|)^Fresnel. Drawn uniformly the 4 m sphere was
 // a solid white shell. The wiring is inferred from the name; the names and values are native.
 static NativeVfx.Surface AuditFresnel(NativeVfx vfx,NativeVfx.Surface s,NativeVfx.Particle p)
 {
  if(s.Opaque||s.RimMultiply>0||s.Material!=p.Surface?.Material||AuditDynamic(vfx,p,"Fresnel") is not { } f||f<=0)return s;
  return s with{RimPower=f,RimMultiply=1};
 }

 // ---- recorded impacts. Each projectile's impact, one-to-one in launch order. Candidates (same agent, compatible effect context) are the
 // world objects created during the flight (up to 500 ms after the projectile's end) and a projectile that takes over exactly when this one
 // ends (a chained projectile: Dizzy's flight hands over to her orb-spawner fall). Preference: on the launch heading (within 15°), then
 // created when the projectile's channel closed (within 60 ms), then the earliest; never one an earlier projectile already claimed. The
 // earlier rule (first object of the agent) gave two Jett smokes thrown 1.1 s apart the same smoke, and a re-thrown thumper the previous
 // thumper's pulse.
 static readonly object impactGate=new();static AbilityData? impactData;static Dictionary<int,AbilityData.Object>? impacts;
 // The answer for a projectile stays the same for a loaded match, and the view asks for it in every frame.
 sealed class KnownImpacts{internal string Replay="";internal readonly Dictionary<AbilityData.Object,AbilityData.Object?> On=new(ReferenceEqualityComparer.Instance),Off=new(ReferenceEqualityComparer.Instance);}
 static readonly ConditionalWeakTable<AbilityData,KnownImpacts> knownImpacts=new();
 static AbilityData.Object? AssignedImpact(AbilityData data,AbilityData.Object projectile)
 {
  var known=knownImpacts.GetValue(data,static _=>new());var off=NativeVfx.AuditOff;var replay=ReplayPacks.Active.ReplaySha256;
  lock(known)
  {
   if(known.Replay!=replay){known.On.Clear();known.Off.Clear();known.Replay=replay;}
   var answers=off?known.Off:known.On;if(answers.TryGetValue(projectile,out var answer))return answer;
   if(answers.Count>=20000)answers.Clear();return answers[projectile]=FindImpact(data,projectile);
  }
 }
 static AbilityData.Object? FindImpact(AbilityData data,AbilityData.Object projectile)
 {
  var recordedOwner=data.PresentationWorldObjects.Where(o=>o.Kind=="world_object"&&o.OwnerActorGuid==projectile.ActorGuid&&Follows(projectile,o)).Take(2).ToArray();
  if(recordedOwner.Length==1)return recordedOwner[0];
  if(HavenSovaMotion.Path(projectile) is { } flown)return data.PresentationWorldObjects.Where(o=>o.Kind=="world_object"&&Agent(o.ClassPath)==Agent(projectile.ClassPath)&&EndsAt(flown,projectile,o)).OrderBy(o=>o.StartMs).FirstOrDefault();
  if(!NativeVfx.AuditOff&&HavenSovaImpactBindings.Supports(projectile))return HavenSovaImpactBindings.ImpactFor(data.PresentationWorldObjects,projectile);
  if(!InAuditScope(projectile.ClassPath))return data.PresentationWorldObjects.Where(o=>o.Kind=="world_object"&&Agent(o.ClassPath)==Agent(projectile.ClassPath)&&Follows(projectile,o)&&(projectile.ContextCharacterGuid==0||o.ContextCharacterGuid==0||o.ContextCharacterGuid==projectile.ContextCharacterGuid)).OrderBy(o=>o.StartMs).FirstOrDefault();
  lock(impactGate){if(!ReferenceEquals(impactData,data)||impacts is null){impacts=AssignImpacts(data);impactData=data;}return impacts.TryGetValue(projectile.ActorGuid,out var o)?o:null;}
 }
 // What a projectile turned into appears after it. An object of the same moment is its companion (the warning line of Omen's and Iso's
 // missiles, the manager of Phoenix's wall): taken for the landing, it ended the missile where it was launched.
 internal static bool Follows(AbilityData.Object projectile,AbilityData.Object placed)=>placed.StartMs>projectile.StartMs&&placed.StartMs<=projectile.EndMsExclusive+500;
 // With a recorded path nothing has to be guessed: the object that appears where the projectile is at that moment.
 internal static bool EndsAt(Func<double,Matrix3D> path,AbilityData.Object projectile,AbilityData.Object placed)
 {
  if(placed.ActorGuid==projectile.ActorGuid||placed.StartMs<=projectile.StartMs||placed.StartMs>projectile.EndMsExclusive+500)return false;
  var m=path((placed.StartMs-projectile.StartMs)/1000d);
  var tailGapMs=HavenSovaMotion.Flight(projectile) is {Count:>0} fl&&placed.StartMs>fl[^1].TimeMs?placed.StartMs-fl[^1].TimeMs:0;
  var maxDist=300+Math.Min(1200,tailGapMs*4.5);
  return (Ue(placed.LocationCm)-new Point3D(m.OffsetX,m.OffsetY,m.OffsetZ)).Length<=maxDist;
 }
 static Dictionary<int,AbilityData.Object> AssignImpacts(AbilityData data)
 {
  var result=new Dictionary<int,AbilityData.Object>();var claimed=new HashSet<int>();
  foreach(var p in data.PresentationWorldObjects.Where(o=>o.Kind=="projectile"&&InAuditScope(o.ClassPath)).OrderBy(o=>o.StartMs).ThenBy(o=>o.ActorGuid))
  {
   var agent=Agent(p.ClassPath);
   var candidates=data.PresentationWorldObjects.Where(o=>o.ActorGuid!=p.ActorGuid&&!claimed.Contains(o.ActorGuid)&&Agent(o.ClassPath)==agent&&(p.ContextCharacterGuid==0||o.ContextCharacterGuid==0||o.ContextCharacterGuid==p.ContextCharacterGuid)
    &&(o.Kind=="world_object"&&Follows(p,o)||o.Kind=="projectile"&&o.StartMs>p.StartMs&&Math.Abs(o.StartMs-p.EndMsExclusive)<=20)).ToList();
   if(candidates.Count==0)continue;var a=Ue(p.LocationCm);
   double Heading(AbilityData.Object o){var d=Ue(o.LocationCm)-a;if(d.X*d.X+d.Y*d.Y<50*50)return 0;return Math.Abs(((Math.Atan2(d.Y,d.X)*180/Math.PI-p.YawDeg)%360+540)%360-180);}
   bool AtEnd(AbilityData.Object o)=>Math.Abs(o.StartMs-p.EndMsExclusive)<=60;
   var pick=candidates.Where(o=>Heading(o)<=15).OrderBy(o=>AtEnd(o)?0:1).ThenBy(o=>o.StartMs).FirstOrDefault()??candidates.Where(AtEnd).OrderBy(o=>o.StartMs).FirstOrDefault()??candidates.OrderBy(o=>o.StartMs).First();
   result[p.ActorGuid]=pick;claimed.Add(pick.ActorGuid);
  }
  return result;
 }

 // ---- owner of a recorded ability actor when two players play its agent (two Gekkos here) and the replay's effect context does not name
 // a player of that agent (context 0, or the target). Recorded linkage, in order: the actor it follows from (the projectile whose assigned
 // impact it is; a projectile or pawn of the agent whose channel closed within 60 ms of its creation: Dizzy's flight -> orb spawner ->
 // reclaim orb, Wingman/Thrash -> reclaim orb; an earlier live actor of the agent within 150 cm: Mosh pit -> its reclaim orb), then for a
 // projectile or pawn the player whose recorded equipment interval of the same ability slot (S0/Ability_4|E|Q|X) was active at the launch
 // or ended at most 1.5 s before it (the latest). The linkage rules are inferred; the intervals and channels are recorded.
 static readonly object auditOwnerGate=new();static AbilityData? ownerData;static Dictionary<int,(int Owner,string Basis)>? owners;
 internal static (int Owner,string Basis) AuditOwner(AbilityData data,AbilityData.Object o)
 {
  lock(auditOwnerGate)
  {
   if(!ReferenceEquals(ownerData,data)||owners is null){owners=[];ownerData=data;}
   if(owners.TryGetValue(o.ActorGuid,out var known))return known;var r=ResolveOwner(data,o,0);owners[o.ActorGuid]=r;return r;
  }
 }
 static string Slot(string classPath){var parts=classPath.Split('/');var i=Array.IndexOf(parts,"S0");return i>=0&&i+1<parts.Length?parts[i+1]:"";}
 static (int,string) ResolveOwner(AbilityData data,AbilityData.Object o,int depth)
 {
  var match=MatchData.LoadBundled();var agent=Agent(o.ClassPath);var players=match.Players.Where(p=>p.AgentCodename==agent).ToArray();
  if(o.ContextCharacterGuid>0&&match.IndexOfGuid(o.ContextCharacterGuid) is var c and >=0&&match.Players[c].AgentCodename==agent)return(c,"recorded effect context");
  if(players.Length==1)return(players[0].Index,"only player of the agent");if(players.Length==0)return(-1,"no player of the agent");
  if(depth<6&&Predecessor(data,o) is { } p){var (owner,basis)=ResolveOwner(data,p,depth+1);if(owner>=0)return(owner,$"follows #{p.ActorGuid} ({basis})");}
  if(o.Kind is "projectile" or "ability_pawn")
  {
   var slot=Slot(o.ClassPath);var t=o.StartMs;var classes=data.PresentationWorldObjects.Where(x=>x.Kind=="equipment"&&Agent(x.ClassPath)==agent&&Slot(x.ClassPath)==slot).Select(x=>x.ClassPath.Split('/')[^1]).ToHashSet(StringComparer.Ordinal);
   var e=data.EquipmentIntervals.Where(x=>classes.Contains(x.ClassName)&&x.StartMs<=t+100&&x.EndMsExclusive>=t-1500&&x.Player>=0&&x.Player<match.Players.Count&&match.Players[x.Player].AgentCodename==agent).OrderByDescending(x=>x.StartMs<=t&&t<x.EndMsExclusive).ThenByDescending(x=>x.EndMsExclusive).FirstOrDefault();
   if(e is not null)return(e.Player,$"recorded {e.ClassName} equip {e.StartMs}-{e.EndMsExclusive} ms");
  }
  return(-1,"unresolved (two players of the agent)");
 }
 static AbilityData.Object? Predecessor(AbilityData data,AbilityData.Object o)
 {
  var agent=Agent(o.ClassPath);
  var impactOf=data.PresentationWorldObjects.FirstOrDefault(p=>p.Kind=="projectile"&&p.ActorGuid!=o.ActorGuid&&Agent(p.ClassPath)==agent&&ReferenceEquals(AssignedImpact(data,p),o));if(impactOf is not null)return impactOf;
  var chained=data.PresentationWorldObjects.Where(p=>p.Kind is "projectile" or "ability_pawn"&&p.ActorGuid!=o.ActorGuid&&Agent(p.ClassPath)==agent&&p.StartMs<o.StartMs&&Math.Abs(p.EndMsExclusive-o.StartMs)<=60).OrderBy(p=>Math.Abs(p.EndMsExclusive-o.StartMs)).FirstOrDefault();if(chained is not null)return chained;
  if(o.Kind!="world_object")return null;
  return data.PresentationWorldObjects.Where(p=>p.Kind=="world_object"&&p.ActorGuid!=o.ActorGuid&&Agent(p.ClassPath)==agent&&p.StartMs<o.StartMs&&p.EndMsExclusive>=o.StartMs-100&&Math.Sqrt(Math.Pow(p.LocationCm.X-o.LocationCm.X,2)+Math.Pow(p.LocationCm.Y-o.LocationCm.Y,2))<=150).OrderByDescending(p=>p.StartMs).FirstOrDefault();
 }

 // ---- a projectile with no recorded impact actor whose class flies straight (FiniteSpeedMovement with ProjectileGravityScale 0: Dizzy's
 // plasma shots, 10000 cm/s): the recorded launch point along the recorded launch pitch/yaw at the native speed, for the recorded life
 // (the channel close is taken as the hit; inferred - no hit point is recorded), then held there for the destruction effects.
 internal static Func<double,Matrix3D>? StraightFlight(NativeVfx vfx,AbilityData.Object o)
 {
  if(NativeVfx.AuditOff||o.Kind!="projectile"||vfx.ActorFor(o.ClassPath) is not { } actor||vfx.ProjectileMovement(actor.Path) is not var (speed,gravity)||speed<=0||!FliesStraight(o.ClassPath,gravity))return null;return LaunchLine(o,speed,PassesWalls(o.ClassPath)?null:WallAhead);
 }
 // The two line missiles, Harbor's wall and every class that says so in its name go through walls in the game; anything else that flies
 // straight ends at the first solid wall of the map.
 static bool LineMissile(string classPath)=>classPath.EndsWith("/Projectile_Wraith_Q_NearsightMissile",StringComparison.Ordinal)||classPath.EndsWith("/Projectile_Sequoia_Q_FragileMissile",StringComparison.Ordinal);
 internal static bool PassesWalls(string classPath)=>LineMissile(classPath)||classPath.EndsWith("/Projectile_Mage_Q_Wall",StringComparison.Ordinal)||classPath[(classPath.LastIndexOf('/')+1)..].Contains("ThroughWall",StringComparison.Ordinal);
 // How far that wall is from the recorded launch, by the loaded map; asked once for each flight. Infinite without a wall in range or without a map.
 static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Map,Point3D From,Vector3D Way,double Range),double> wallsAhead=new();
 // The first metre leaves the hand: a launch recorded against or just inside a wall does not end there.
 const double LeavesHandCm=100;
 // Only the real map of the open match counts, as for bullets (WallImpacts.Map).
 internal static double WallAhead(Point3D fromUe,Vector3D way,double range)=>WallAhead(WallImpacts.Map,fromUe,way,range);
 internal static double WallAhead(WorldRays? map,Point3D fromUe,Vector3D way,double range)
 {
  if(map is not { } rays||range<=LeavesHandCm)return double.PositiveInfinity;if(wallsAhead.Count>4096)wallsAhead.Clear();
  return wallsAhead.GetOrAdd((rays.Identity,fromUe,way,range),k=>rays.Wall(new Point3D(k.From.X,-k.From.Y,k.From.Z)+new Vector3D(k.Way.X,-k.Way.Y,k.Way.Z)*LeavesHandCm,new(k.Way.X,-k.Way.Y,k.Way.Z),k.Range-LeavesHandCm) is { } wall?wall.Distance+LeavesHandCm:double.PositiveInfinity);
 }
 // A gravity of 0 in the class, or one of the two line missiles whose class leaves the gravity out: 13 recorded flights of them (13.11) keep
 // to the launch line (nine within 2 cm, four within 63 cm) at the class's own speed (2000 and 2250 cm/s).
 internal static bool FliesStraight(string classPath,double gravity)=>gravity==0||double.IsNaN(gravity)&&LineMissile(classPath);
 internal static Func<double,Matrix3D> LaunchLine(AbilityData.Object o,double speed,Func<Point3D,Vector3D,double,double>? wall=null)
 {
  var start=(Vector3D)Ue(o.LocationCm);var rotation=new Vector3D(o.PitchDeg,o.YawDeg,o.RollDeg);var p=o.PitchDeg*Math.PI/180;var y=o.YawDeg*Math.PI/180;var dir=new Vector3D(Math.Cos(p)*Math.Cos(y),Math.Cos(p)*Math.Sin(y),Math.Sin(p));var life=Math.Max(0,(o.EndMsExclusive-o.StartMs)/1000d);
  return s=>Trs(start+dir*Math.Min(speed*Math.Clamp(s,0,life),wall?.Invoke((Point3D)start,dir,speed*life)??double.PositiveInfinity),rotation,new(1,1,1));
 }
 // ---- recorded pawn root. An ability pawn (Gekko's Wingman, Thrash) follows its recorded movement samples (corrected parser export,
 // remote_character_movement: capsule centre and yaw), linearly interpolated, yaw by the shortest arc; null without a track.
 // The replay's own motion layer comes first (any class); the bundle's tracks belong to the match the bundle was made with.
 internal static Func<double,Matrix3D>? RecordedPath(NativeVfx vfx,AbilityData.Object o)
 {
  if(HavenSovaMotion.Path(o) is { } recorded)return recorded;
  if(!ReplayPacks.Active.BuiltIn||!InAuditScope(o.ClassPath)||o.Kind!="ability_pawn"||vfx.PawnTrack(o.ActorGuid) is not {Length:>0} track)return null;var times=track.Select(x=>(double)x.TimeMs).ToArray();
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
 internal static string? TeamTemplate(NativeVfx vfx,NativeVfx.Actor actor,NativeVfx.Component c,bool? ally)=>!InAuditScope(actor.Path)?null:ally==false?vfx.FoeVariant(actor.Path,c.Name):AllyTemplate(actor,c,ally);
 internal static string? AllyTemplate(NativeVfx.Actor actor,NativeVfx.Component c,bool? ally)
 {
  if(ally!=true||!InAuditScope(actor.Path))return null;var key=Norm(c.Name);foreach(var (k,v) in actor.Templates)if(k.StartsWith("Ally ",StringComparison.Ordinal)&&Norm(k[5..])==key)return v;return null;
  static string Norm(string s)=>s.Replace("_GEN_VARIABLE","",StringComparison.Ordinal).Replace("_","",StringComparison.Ordinal).Replace(" ","",StringComparison.Ordinal).ToLowerInvariant();
 }

 // ---- class-default effect containers played on a world actor. When each plays is inferred from the property name (the blueprint graph
 // that calls them is not exported): Landing/Deploy/Spawn/Explosion ("Exposion FXC") from the recorded spawn; *Loop/Active/Timer and a
 // component's play-until-trigger effect (Comp_Projectile_CosmeticPlayEffectUntilTrigger: Jett's smoke ball) for the recorded lifetime;
 // Destroyed/Timed Out at the recorded destruction (only when the replay closed the channel; one of them); WindUp before each thump of a
 // thumper (slams at WindupDuration + k*ThumpDuration from the class defaults, which the recorded concuss pulse spawns at +1.0/+3.0/+5.0 s
 // match). Spawn and lifetime containers follow the actor (an effect container attaches to its owner); the destruction one stays where the
 // actor ended. Hit/Ricochet/Travel/StickIndicator/ChargeUp and HUD-only containers have no recorded moment here and are not played. Each
 // container's spawners: the ally or enemy template by viewer relation (enemy when unknown) at the spawner's Offset/Rotation/Scale; with a
 // ParticleSystemBaseRadius class default and an actor Radius the system scales by Radius/BaseRadius (inferred: Clove's decay explosion
 // 400/600). Mesh spawners (Sage's slow-orb mesh in its patch-spawn container) are animated by the container's script and are not drawn.
 internal enum FxcWhen{None,Spawn,Lifetime,End,Windup,Explode}
 internal static FxcWhen When(string property)
 {
  var p=property.Replace(" ","",StringComparison.Ordinal).Replace("_","",StringComparison.Ordinal).ToLowerInvariant();
  // <component>.<property>: of the containers blueprint components name, only the projectile's play-until-trigger effect plays on the
  // actor itself (target handlers apply theirs to other players; footstep, melee-impact and use effects have no recorded moment)
  // and a GrenadePlayEffectContainer's effect type (the projectile's detonation burst) plays where the projectile's recorded life ended
  if(p.Contains('.',StringComparison.Ordinal))return p.Contains("untiltrigger",StringComparison.Ordinal)||p.Contains("redirectcosmetictrail.",StringComparison.Ordinal)?FxcWhen.Lifetime:p.StartsWith("grenadeplayeffectcontainer.",StringComparison.Ordinal)?FxcWhen.End:FxcWhen.None;
  if(p.Contains("windup",StringComparison.Ordinal))return p.Contains("projectile",StringComparison.Ordinal)?FxcWhen.None:FxcWhen.Windup;
  if(p.StartsWith("explode",StringComparison.Ordinal))return FxcWhen.Explode;// at the class's own ExplodeTimer (Hush's pull: 0.8 s, then 0.5 s of pull)
  if(p.Contains("destroyed",StringComparison.Ordinal)||p.Contains("timedout",StringComparison.Ordinal))return FxcWhen.End;
  if(p.EndsWith("zone",StringComparison.Ordinal)||p.Contains("loop",StringComparison.Ordinal)||p.Contains("active",StringComparison.Ordinal)||p.Contains("timer",StringComparison.Ordinal)||p.Contains("untiltrigger",StringComparison.Ordinal))return FxcWhen.Lifetime;
  if(p.Contains("landing",StringComparison.Ordinal)||p.Contains("deploy",StringComparison.Ordinal)||p.Contains("spawn",StringComparison.Ordinal)||p.Contains("exposion",StringComparison.Ordinal)||p.Contains("explosion",StringComparison.Ordinal))return FxcWhen.Spawn;
  return FxcWhen.None;
 }
 // Class-default particle templates the blueprint spawns attached to the actor for its whole life (Clove's decay nade "Projectile Emitter").
 static readonly string[] AttachedTemplates=["Projectile Emitter"];
 internal static bool AttachedTemplate(string key)=>AttachedTemplates.Contains(key,StringComparer.Ordinal);
 // An audited actor with no drawable component of its own is still placed when its class plays effect containers (Sage's slow field).
 internal static bool HasWorldFx(NativeVfx vfx,AbilityData.Object o,NativeVfx.Actor actor)=>IsSmokeZone(actor)||InAuditScope(o.ClassPath)&&(vfx.ActorFxc(actor.Path).Count>0||ScriptStates(actor,1).Any()||actor.ScriptEffects.Length>0||ThingEffects.LoadBundled().For(o).Any());
 internal static void AddWorldFx(List<Part> parts,NativeVfx vfx,NativeVfx.Actor actor,AbilityData.Object o,Func<double,Matrix3D> at,double age,double stop,bool? ally,Point3D eye,ICollection<string>? notes)
 {
  var tail=TailMs/1000d;
  foreach(var key in AttachedTemplates)
  {
   if(!actor.Templates.TryGetValue(key,out var path)||vfx.System(path) is not { } system||age>stop+tail)continue;
   AddSystem(parts,vfx,system,new(at,age,stop,o.ActorGuid*7919+key.Length,o.ClassPath+" / "+key+" / "+path),eye,false);notes?.Add($"{o.ClassPath} #{o.ActorGuid}: class default '{key}' attached for the recorded flight");
  }
  foreach(var (path,from,to) in ScriptStates(actor,stop))
  {
   if(age<from||age>to+tail||vfx.System(path) is not { } system)continue;
   AddSystem(parts,vfx,system,new(Placed(Matrix3D.Identity,from,false),age-from,to-from,o.ActorGuid*7919+(int)(from*1000),o.ClassPath+" / "+path,fixedTransform:false),eye,false);notes?.Add($"{o.ClassPath} #{o.ActorGuid}: {LastPart(path)} ({from:0.###}-{to:0.###} s, from the times of its class)");
  }
  // What the match says it played, when it says so. An effect the match records anywhere is never started from its property's name.
  var things=ThingEffects.LoadBundled();var endPlayed=false;var n=0;double? redirectAt=null;
  // What rides a thrown thing is drawn by AddProjectileEffects. Two properties that name the same effect at the same moment play it once.
  var riding=new HashSet<string>(StringComparer.Ordinal);var played=new HashSet<(string,double)>();
  if(NativeVfx.SmokesOn&&o.Kind=="projectile"&&actor.Fxc is not null)foreach(var (key,path) in actor.Fxc)if(key.StartsWith("EffectClass:",StringComparison.Ordinal)&&vfx.ActorFor(path) is { } rides)foreach(var c in rides.Components)if(c.Visible&&c.Particle is { } p)riding.Add(p);
  foreach(var e in things.For(o))
  {
   n++;var begin=Math.Max(0,(e.StartMs-o.StartMs)/1000d);
   if(e.Path.Contains("RedirectActivated",StringComparison.OrdinalIgnoreCase))redirectAt??=begin;
   var fxc=vfx.Fxc(e.Path);var life=fxc is not null&&fxc.Scalars.TryGetValue("InitialLifeSpan",out var own)&&own>0?own:1d;
   var length=e.EndMs is { } end?Math.Max(0,(end-e.StartMs)/1000d):life;var last=begin>=stop-.05;endPlayed|=last&&e.EndMs is null;
   PlayWhole(e.Path,"recorded effect",begin,length,last,n,e.EndMs is not null);
   notes?.Add($"{o.ClassPath} #{o.ActorGuid}: {LastPart(e.Path)} (recorded, {begin:0.###}+{length:0.###} s)");
  }
  // The effect's own systems and the parts that belong to it.
  void PlayWhole(string effect,string label,double begin,double length,bool last,int n,bool lasting)
  {
   var used=PlayFxc(vfx.Fxc(effect),label,begin,length,last,n,lasting);
   if(vfx.ActorFor(effect) is { } parts0)
   {
    var a=age-begin;var all=parts0.Components.ToDictionary(c=>c.Name,StringComparer.Ordinal);
    if(a>=0&&a<=length+tail)foreach(var c in parts0.Components.Where(c=>KitComponent(c)&&c.Socket is not {Length:>0}&&!NativeVfx.OtherSide(parts0.Components,c,ally)&&!riding.Contains(c.Particle!)))
    {
     var particle=ally==false?vfx.FoeVariant(parts0.Path,c.Name)??c.Particle!:c.Particle!;if(!used.Add(particle)||KitSystem(vfx,particle) is not { } system)continue;
     AddSystem(parts,vfx,system,new(Placed(KitComponentLocal(c,all),begin,last),a,length,o.ActorGuid*131+n*17+c.Name.Length,o.ClassPath+" / "+LastPart(effect)+" / "+particle,fixedTransform:last),eye,false);
    }
   }
  }
  static string LastPart(string path)=>path[(path.LastIndexOf('/')+1)..];
  Func<double,Matrix3D> Placed(Matrix3D local,double begin,bool fixedPlace)
  {
   if(!fixedPlace)return s=>{var m=local;m.Append(at(Math.Min(begin+s,stop)));return m;};
   var still=local;still.Append(at(Math.Min(begin,Math.Max(0,stop))));return _=>still;
  }
  // lasting: an effect with a recorded end, after which its closing systems play.
  HashSet<string> PlayFxc(NativeVfx.FxcData? fxc,string label,double begin,double length,bool fixedPlace,int k,bool lasting)
  {
   var used=new HashSet<string>(StringComparer.Ordinal);if(fxc is null)return used;
   var scale=fxc.Scalars.TryGetValue("ParticleSystemBaseRadius",out var baseRadius)&&baseRadius>0&&actor.Scalars.TryGetValue("Radius",out var radius)&&radius>0?radius/baseRadius:1;
   foreach(var sp in fxc.Spawners)
   {
    var start=begin;var span=length;if(sp.Type==NativeVfx.NamedOutro){if(!lasting)continue;start=begin+length;span=1;}
    var template=NativeVfx.Side(sp,ally);if(template is null||riding.Contains(template)||played.Contains((template,Math.Round(start,3)))||vfx.System(template) is not { } system)continue;used.Add(template);
    var a=age-start;if(a<0||a>span+tail)continue;
    AddSystem(parts,vfx,system,new(Placed(Trs(sp.Location*scale,sp.RotationDeg,sp.Scale*scale),start,fixedPlace),a,span,o.ActorGuid*131+k*17+sp.Component.Length,o.ClassPath+" / "+label+" / "+template,fixedTransform:fixedPlace),eye,false);
   }
   return used;
  }
  foreach(var (property,fxcPath) in vfx.ActorFxc(actor.Path).OrderBy(x=>x.Property.Contains("Destroyed",StringComparison.OrdinalIgnoreCase)?0:1).ThenBy(x=>x.Property,StringComparer.Ordinal))
  {
   var when=When(property);if(when==FxcWhen.None||vfx.Fxc(fxcPath) is not { } fxc||!fxc.Spawners.Any(s=>s.Ally is not null||s.Enemy is not null)||things.Knows(fxcPath))continue;
   if(when==FxcWhen.End){if(!o.EndRecorded||endPlayed)continue;endPlayed=true;}
   var life=fxc.Scalars.TryGetValue("InitialLifeSpan",out var l)&&l>0?l:0;
   var isPreRedirect=property.Contains("PreRedirectCosmeticTrail",StringComparison.OrdinalIgnoreCase);
   var isPostRedirect=property.Contains("PostRedirectCosmeticTrail",StringComparison.OrdinalIgnoreCase);
   var isUnderhand=o.ClassPath.Contains("Underhand",StringComparison.OrdinalIgnoreCase);
   List<(double Start,double Length)> windows;
   if(isPreRedirect)windows=isUnderhand?[]:[(0d,Math.Max(0,Math.Min(stop,redirectAt??stop)))];
   else if(isPostRedirect)windows=redirectAt is { } r?[(r,Math.Max(0,stop-r))]:isUnderhand?[(0d,stop)]:[];
   else windows=when switch{FxcWhen.Spawn=>[(0d,life>0?life:stop)],FxcWhen.Lifetime=>[(0d,stop)],FxcWhen.End=>[(stop,life>0?life:1d)],FxcWhen.Windup=>WindupWindows(actor,stop),FxcWhen.Explode=>ExplodeAt(actor,stop) is { } fuse?[(fuse,life>0?life:1d)]:[],_=>new List<(double,double)>()};
   var scale=fxc.Scalars.TryGetValue("ParticleSystemBaseRadius",out var baseRadius)&&baseRadius>0&&actor.Scalars.TryGetValue("Radius",out var radius)&&radius>0?radius/baseRadius:1;var k=0;
   foreach(var (start,length) in windows)
   {
    k++;var a=age-start;if(a<0||a>length+tail)continue;
    foreach(var template in PlayFxc(fxc,property,start,length,when==FxcWhen.End,k,when==FxcWhen.Lifetime))played.Add((template,Math.Round(start,3)));
    notes?.Add($"{o.ClassPath} #{o.ActorGuid}: '{property}' {fxcPath.Split('/')[^1]} ({when}, window {start:0.###}+{length:0.###} s, inferred from the property name{(scale!=1?$", scale {scale:0.###}":"")})");
   }
  }
  foreach(var (effect,atEnd) in actor.ScriptEffects)
  {
   n++;if(things.Knows(effect)||atEnd&&(!o.EndRecorded||endPlayed))continue;endPlayed|=atEnd;
   var life=vfx.Fxc(effect) is { } fxc&&fxc.Scalars.TryGetValue("InitialLifeSpan",out var own)&&own>0?own:1d;PlayWhole(effect,"script effect",atEnd?stop:0,atEnd?life:stop,atEnd,n,!atEnd);
   notes?.Add($"{o.ClassPath} #{o.ActorGuid}: {LastPart(effect)} ({(atEnd?"at its end":"all along")}, from its name)");
  }
 }
 // Things that change their look by script, at times the class names: a stun that builds up and goes off, a star that wakes and then stands
 // ready. Which look belongs to which time comes from the names (best guess).
 internal static IEnumerable<(string System,double From,double To)> ScriptStates(NativeVfx.Actor actor,double stop)
 {
  string? Named(string part)=>actor.ScriptParticles.FirstOrDefault(p=>p[(p.LastIndexOf('/')+1)..] is var n&&n.Contains(part,StringComparison.Ordinal)&&!n.Contains("_RW",StringComparison.Ordinal));
  if(actor.Scalars.TryGetValue("ConcussDelay",out var delay)&&delay>0&&actor.Templates.TryGetValue("ConcussHitEmitterTemplate",out var hit))
  {if(Named("Windup") is { } windup)yield return(windup,0,Math.Min(delay,stop));if(delay<=stop+1)yield return(hit,delay,delay+1);}
  if(actor.Scalars.TryGetValue("RiftActivateTime",out var wakes)&&wakes>0&&Named("Tear_Active_") is { } ready)
  {if(Named("Tear_InactiveToActive") is { } waking)yield return(waking,0,Math.Min(wakes,stop));if(wakes<stop)yield return(ready,wakes,stop);}
 }
 static double? ExplodeAt(NativeVfx.Actor actor,double stop)=>actor.Scalars.TryGetValue("ExplodeTimer",out var fuse)&&fuse>0&&fuse<=stop+1e-6?fuse:null;
 static List<(double Start,double Length)> WindupWindows(NativeVfx.Actor actor,double stop)
 {
  var list=new List<(double,double)>();if(!actor.Scalars.ContainsKey("WindupDuration")&&ExplodeAt(actor,stop) is { } fuse){list.Add((0,fuse));return list;}
  if(actor.Path.Contains("Paprika_Q_RedirectFlash",StringComparison.OrdinalIgnoreCase)&&stop>0){var d0=Math.Min(stop,.6);list.Add((Math.Max(0,stop-d0),d0));return list;}
  if(!actor.Scalars.TryGetValue("WindupDuration",out var w)||!actor.Scalars.TryGetValue("ThumpDuration",out var d)||w<=0||d<=0)return list;
  for(var slam=w;slam<=stop+1e-6&&list.Count<64;slam+=d)list.Add((slam-w,w));return list;
 }
}
