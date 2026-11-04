using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// Native source profiles, not an Unreal particle interpreter. Shot identity comes from
// the recorded weapon actor; cosmetic FXC inheritance is preserved as source evidence.
internal sealed class NativeMuzzleProfiles
{
 internal const string DataSha256="c1fc51e77ad8c0605f527e6a9cf7e77f83e0342d0947f812671175073b154b32";
 internal const string Evidence="Recorded shot/weapon-actor appearance; native state FXC and per-perspective particle bindings; authored Cascade modules. Native accuracy input, random simulation and material execution are not reconstructed as recorded state.";
 internal enum Perspective{FirstPerson,FirstPersonZoomed,ThirdPerson}
 internal enum Gate{Include,Exclude,Unknown}
 internal sealed record Range(double Min,double Max,string Basis);
 internal sealed record VectorRange(double[] Min,double[] Max,string Basis);
 internal sealed record Emitter(string Name,bool? Enabled,string EnabledBasis,string? MaterialPath,Range? LifetimeSeconds,VectorRange? StartSizeCm,JsonElement Native);
 internal sealed record Particle(string Path,IReadOnlyList<Emitter> Emitters,JsonElement Native)
 {internal double? MaximumAuthoredLifetimeSeconds=>Emitters.Where(e=>e.Enabled!=false&&e.LifetimeSeconds is not null).Select(e=>(double?)e.LifetimeSeconds!.Max).DefaultIfEmpty(null).Max();}
 internal sealed record Effect(string ParticlePath,string AttachPoint,string ErrorType,double? Lower,double? Upper,bool LowerInclusive,bool UpperInclusive,bool AttachToVfxCamera,JsonElement Native,Particle? Particle)
 {
  // The native component chooses ErrorType before testing its range. Passing a ray's
  // random deviation here would invent that input. Missing source error stays unknown.
  internal Gate EvaluateStability(double? nativeError)
  {
   if(nativeError is null)return Gate.Unknown;
   if(!double.IsFinite(nativeError.Value))throw new ArgumentOutOfRangeException(nameof(nativeError));
   var below=Lower is { } a&&(nativeError<a||nativeError==a&&!LowerInclusive);var above=Upper is { } b&&(nativeError>b||nativeError==b&&!UpperInclusive);return below||above?Gate.Exclude:Gate.Include;
  }
 }
 internal sealed record Profile(string WeaponCode,string? CosmeticKey,string StateName,string FireFxc,string BaseFireFxc,bool CosmeticOverride,bool SourceForcedSilencer,bool HasDecodedFxc,IReadOnlyList<Effect> Effects,string Fidelity);
 sealed record State(string Name,string Fire,string Base,bool Override);
 sealed record Variant(string Key,string Code,State[] States,bool Silencer);
 sealed record Shot(int Effect,long Time,int Weapon,string Key,string Mode,string StateName,int StateGuid,int StateOuter);
 readonly Dictionary<string,Variant> variants;
 readonly Dictionary<int,Shot> shots;
 readonly Dictionary<string,JsonElement> components;
 readonly Dictionary<string,Particle> particles;
 static readonly ReplayCache<NativeMuzzleProfiles> bundled=new();
 internal static string DataDirectory=>Path.Combine(AppContext.BaseDirectory,"source-effects");
 // Content (materials-manifest, textures) stays in source-effects; the recorded per-shot profile file is per replay (ReplayPack.Muzzle).
 internal static bool Available=>ReplayPacks.Active.Muzzle is { } layer&&File.Exists(layer.Path);
 internal int RecordedShotCount=>shots.Count;
 internal int ParticleCount=>particles.Count;
 internal int CosmeticTupleCount=>variants.Count;
 internal IReadOnlyCollection<Particle> Particles=>particles.Values;
 NativeMuzzleProfiles(Dictionary<string,Variant> v,Dictionary<int,Shot> s,Dictionary<string,JsonElement> c,Dictionary<string,Particle> p){variants=v;shots=s;components=c;particles=p;}
 internal static NativeMuzzleProfiles LoadBundled()=>bundled.Get(p=>p.BuiltIn?Load(DataDirectory):Load(p.Muzzle??throw new InvalidDataException("This replay has no native muzzle profiles: "+p.AbsentReason("muzzle")),p));
 static void Need(bool ok,string message){if(!ok)throw new InvalidDataException("Native muzzle source is inconsistent: "+message);}
 static string? Text(JsonElement e,string name)=>e.TryGetProperty(name,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString():null;
 static double? Number(JsonElement e,string name)=>e.TryGetProperty(name,out var p)&&p.ValueKind==JsonValueKind.Number?p.GetDouble():null;
 static Range? ReadRange(JsonElement e,string name)
 {if(!e.TryGetProperty(name,out var p)||p.ValueKind!=JsonValueKind.Object)return null;var a=Number(p,"min");var b=Number(p,"max");return a is { } min&&b is { } max?new(min,max,Text(p,"basis")??"explicit_native_range"):null;}
 static VectorRange? ReadVectorRange(JsonElement e,string name)
 {if(!e.TryGetProperty(name,out var p)||p.ValueKind!=JsonValueKind.Object||!p.TryGetProperty("min",out var a)||!p.TryGetProperty("max",out var b)||a.ValueKind!=JsonValueKind.Array||b.ValueKind!=JsonValueKind.Array)return null;return new(a.EnumerateArray().Select(x=>x.GetDouble()).ToArray(),b.EnumerateArray().Select(x=>x.GetDouble()).ToArray(),Text(p,"basis")??"explicit_native_range");}
 internal static NativeMuzzleProfiles Load(string directory)=>Load(new PackLayer(Path.Combine(directory,"native-muzzle-profiles.json"),DataSha256,default),ReplayPacks.Pearl);
 internal static NativeMuzzleProfiles Load(PackLayer layer,ReplayPack pack)
 {
  var bytes=File.ReadAllBytes(layer.Path);Need(bytes.Length is >2 and <(32<<20)&&Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()==layer.Sha256,"hash");var builtIn=pack.BuiltIn;
  using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;Need(Text(root,"schema")=="mvm-native-muzzle-profiles-1"&&Text(root,"source_replay_sha256")==pack.ReplaySha256,"replay identity");
  var variants=new Dictionary<string,Variant>(StringComparer.Ordinal);
  foreach(var v in root.GetProperty("variants").EnumerateArray())
  {
   var key=v.GetProperty("asset_tuple_key").GetString()!;var code=v.GetProperty("weapon_code").GetString()!;
   var states=v.GetProperty("states").EnumerateArray().Select(s=>new State(s.GetProperty("state").GetString()!,s.GetProperty("fire_fxc").GetString()!,s.GetProperty("base_fire_fxc").GetString()!,s.GetProperty("cosmetic_override").GetBoolean())).ToArray();
   variants.Add(key,new(key,code,states,v.GetProperty("source_forced_silencer").GetBoolean()));
  }
  var shots=root.GetProperty("shots").EnumerateArray().Select(s=>new Shot(s.GetProperty("effect_id").GetInt32(),s.GetProperty("time_ms").GetInt64(),s.GetProperty("weapon_guid").GetInt32(),s.GetProperty("asset_tuple_key").GetString()!,s.GetProperty("fire_mode").GetString()!,s.GetProperty("state_template_name").GetString()!,s.GetProperty("firing_state_guid").GetInt32(),s.GetProperty("firing_state_outer_guid").GetInt32())).ToDictionary(s=>s.Effect);
  Need((builtIn?shots.Count==1265:shots.Count==layer.Count("shots"))&&shots.Values.All(s=>s.Time>=0&&s.Weapon>0&&s.StateGuid>0&&s.StateOuter==s.Weapon&&variants.ContainsKey(s.Key)&&variants[s.Key].States.Any(x=>x.Name==s.StateName))&&shots.Values.Select(s=>variants[s.Key].Code).Distinct().Count()==(builtIn?13:shots.Values.Select(s=>variants[s.Key].Code).Distinct().Count()),"recorded shot/native state/owning-weapon identity and thirteen firing classes");
  var components=root.GetProperty("components").EnumerateArray().ToDictionary(c=>c.GetProperty("fxc").GetString()!,c=>c.Clone(),StringComparer.Ordinal);
  var particles=new Dictionary<string,Particle>(StringComparer.Ordinal);
  foreach(var p in root.GetProperty("particles").EnumerateArray())
  {
   var path=p.GetProperty("path").GetString()!;var emitters=p.GetProperty("emitters").EnumerateArray().Select(e=>
   {
    bool? enabled=e.TryGetProperty("enabled",out var en)&&en.ValueKind is JsonValueKind.True or JsonValueKind.False?en.GetBoolean():null;
    var required=e.GetProperty("required");if(required.TryGetProperty("properties",out var rp))required=rp;string? material=null;if(required.TryGetProperty("Material",out var m)&&m.ValueKind==JsonValueKind.Object&&Text(m,"ObjectPath") is { } mp)material=mp.Contains('.')?mp[..mp.LastIndexOf('.')]:mp;
    var enabledBasis=e.TryGetProperty("enabled_basis",out var eb)?eb.GetRawText():"source";
    return new Emitter(e.GetProperty("name").GetString()!,enabled,enabledBasis,material,ReadRange(e,"lifetime_seconds"),ReadVectorRange(e,"start_size_cm"),e.Clone());
   }).ToArray();
   Need(emitters.All(e=>e.LifetimeSeconds is null||e.LifetimeSeconds.Min>=0&&e.LifetimeSeconds.Max>=e.LifetimeSeconds.Min),"particle lifetime bounds");particles.Add(path,new(path,emitters,p.Clone()));
  }
  Need(particles.Count>=54&&components.Count>=19,"native source coverage");return new(variants,shots,components,particles);
 }
 State? Select(Variant variant,string mode,bool zoomed)
 {
  var desired=mode=="alternate"?"SecondaryModeFiringState_GEN_VARIABLE":zoomed?"ZoomedFiringState_GEN_VARIABLE":"FiringState_GEN_VARIABLE";
  var state=variant.States.FirstOrDefault(x=>x.Name==desired);
  if(state is null&&mode=="alternate")state=variant.States.FirstOrDefault(x=>x.Name=="FiringStateBurst_GEN_VARIABLE")??variant.States.FirstOrDefault(x=>x.Name=="ZoomedFiringState_GEN_VARIABLE");
  if(state is null&&mode=="alternate")return null;
  return state??variant.States.FirstOrDefault(x=>x.Name=="FiringState_GEN_VARIABLE");
 }
 Profile Make(Variant variant,State state,Perspective perspective,bool baseFallback)
 {
  var fxc=baseFallback?state.Base:state.Fire;var effects=new List<Effect>();var decoded=components.TryGetValue(fxc,out var component);
  var desired=perspective switch{Perspective.FirstPerson=>"FXs1P",Perspective.FirstPersonZoomed=>"FXs1PZoomed",_=>"FXs3P"};
  if(decoded)foreach(var b in component.GetProperty("bindings").EnumerateArray().Where(b=>Text(b,"perspective")==desired))
  {
   var path=b.GetProperty("particle").GetString()!;var stability=b.GetProperty("stability");double? lower=null,upper=null;var li=true;var ui=false;
   if(stability.ValueKind==JsonValueKind.Object){if(stability.TryGetProperty("LowerBound",out var lo)){lower=Number(lo,"Value");li=Text(lo,"Type")=="ERangeBoundTypes::Inclusive";}if(stability.TryGetProperty("UpperBound",out var hi)){upper=Number(hi,"Value");ui=Text(hi,"Type")=="ERangeBoundTypes::Inclusive";}}
   effects.Add(new(path,Text(b,"attach_point")??"",Text(b,"error_type")??"",lower,upper,li,ui,b.TryGetProperty("attach_vfx_camera",out var attach)&&attach.ValueKind==JsonValueKind.True,b.Clone(),particles.GetValueOrDefault(path)));
  }
  var fidelity=baseFallback?"Explicit base-class fallback; does not reproduce an unresolved cosmetic Fire FXC.":decoded?"Native source FXC/PS bindings; no claim of engine graph simulation or recorded accuracy input.":"Exact source cosmetic Fire FXC candidate is preserved but its native component is not decoded; no base flash silently substituted.";
  return new(variant.Code,baseFallback?null:variant.Key,state.Name,fxc,state.Base,!baseFallback&&state.Override,variant.Silencer,decoded,effects,fidelity);
 }
 internal Profile? ForShot(int effectId,int weaponGuid,long shotTimeMs,Perspective perspective)
 {
  if(!shots.TryGetValue(effectId,out var shot))return null;Need(shot.Weapon==weaponGuid&&shot.Time==shotTimeMs,"effect/weapon/time mismatch");var variant=variants[shot.Key];var state=variant.States.Single(x=>x.Name==shot.StateName);return Make(variant,state,perspective,false);
 }
 internal Profile? BaseForShot(int effectId,int weaponGuid,long shotTimeMs,Perspective perspective)
 {
  if(!shots.TryGetValue(effectId,out var shot))return null;Need(shot.Weapon==weaponGuid&&shot.Time==shotTimeMs,"effect/weapon/time mismatch");var variant=variants[shot.Key];return Make(variant,variant.States.Single(x=>x.Name==shot.StateName),perspective,true);
 }
 internal Profile? BaseClassFallback(string code,string fireMode,Perspective perspective,bool nativeZoomed=false)
 {var variant=variants.Values.FirstOrDefault(v=>v.Code==code);if(variant is null)return null;var state=Select(variant,fireMode,nativeZoomed);return state is null?null:Make(variant,state,perspective,true);}
}
