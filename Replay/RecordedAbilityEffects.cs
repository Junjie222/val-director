using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Owner EffectManager RPCs and resource observations from this replay's GUID-cache
// probe. Asset clips are shared; their recorded trigger clocks never are.
internal static class RecordedAbilityEffects
{
 internal sealed record Effect(long TimeMs,int CharacterGuid,int Player,string Kind,int? EffectId,string Path,string Basis,long? StopMs,double? TimedStateDuration,double? BuffDuration,int? Context,double[]? FinalLocationUe);
 internal sealed record Resource(long TimeMs,int ActorGuid,int? Ammo,int? MaxAmmo);
 internal sealed record Data(IReadOnlyList<Effect> Effects,IReadOnlyList<Resource> Resources)
 {
  readonly Dictionary<Type,object> projections=new();
  internal T Project<T>(Func<Data,T> project)where T:class{lock(projections){if(!projections.TryGetValue(typeof(T),out var value)){value=project(this);projections.Add(typeof(T),value);}return (T)value;}}
 }
 static readonly Data Empty=new([],[]);static readonly ReplayCache<Data> cache=new();
 internal static bool Available=>ReplayPacks.Active.RecordedEffects is { } layer&&File.Exists(layer.Path);
 internal static Data LoadBundled()=>cache.Get(pack=>pack.RecordedEffects is { } layer?Load(layer,pack):Empty);
 internal static IReadOnlyList<NativeVfx.RecordedEffect> ForPresentation()=>LoadBundled().Project(data=>data.Effects.Select(effect=>
 {
  // The recorded endpoint belongs to the effect. Its owner's facing only orients the presentation.
  Point3D? location=effect.FinalLocationUe is {Length:3} p&&p.All(double.IsFinite)?new(p[0],p[1],p[2]):null;
  var yaw=location is not null&&MatchData.LoadBundled().Sample(effect.Player,effect.TimeMs) is { } owner&&double.IsFinite(owner.ViewYawDeg)?owner.ViewYawDeg:0;
  return new NativeVfx.RecordedEffect(effect.TimeMs,effect.CharacterGuid,effect.Player,effect.Kind,effect.EffectId,effect.Path,effect.Basis,effect.StopMs,effect.TimedStateDuration,effect.BuffDuration,effect.Context,location,yaw);
 }).ToArray());
 internal static Data Load(PackLayer layer,ReplayPack pack)
 {
  using var stream=File.OpenRead(layer.Path);
  Need(stream.Length is >0 and <(16<<20),"byte limit");
  var bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);
  Need(Convert.ToHexStringLower(SHA256.HashData(bytes))==layer.Sha256,"hash");
  using var document=JsonDocument.Parse(bytes);var root=document.RootElement;
  Need(root.GetProperty("schema").GetString()=="mvm-recorded-ability-effects-1"&&root.GetProperty("source_replay_sha256").GetString()==pack.ReplaySha256&&root.GetProperty("duration_ms").GetInt64()==pack.DurationMs,"source replay identity");
  var participants=root.GetProperty("participants").EnumerateArray().ToDictionary(p=>p.GetProperty("character_guid").GetInt32(),p=>p.GetProperty("player").GetInt32());
  Need(participants.Count==10&&participants.Values.Order().SequenceEqual(Enumerable.Range(0,10)),"participant identities");
  static int? I(JsonElement e,string name)=>e.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.Number?value.GetInt32():null;
  static double? D(JsonElement e,string name)=>e.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.Number?value.GetDouble():null;
  var effects=root.GetProperty("effects").EnumerateArray().Select(e=>new Effect(e.GetProperty("time_ms").GetInt64(),e.GetProperty("character_guid").GetInt32(),e.GetProperty("player").GetInt32(),e.GetProperty("kind").GetString()!,I(e,"effect_id"),e.GetProperty("path").GetString()!,e.GetProperty("path_basis").GetString()!,e.GetProperty("stop_ms").ValueKind==JsonValueKind.Number?e.GetProperty("stop_ms").GetInt64():null,D(e,"timed_state_duration"),D(e,"buff_duration"),I(e,"context_guid"),e.TryGetProperty("final_location_ue",out var location)&&location.ValueKind==JsonValueKind.Array?location.EnumerateArray().Select(x=>x.GetDouble()).ToArray():null)).ToArray();
  var resources=root.GetProperty("resources").EnumerateArray().Select(e=>new Resource(e.GetProperty("time_ms").GetInt64(),e.GetProperty("actor_guid").GetInt32(),I(e,"ammo"),I(e,"max_ammo"))).ToArray();
  Need(effects.Length==layer.Count("effects")&&resources.Length==layer.Count("resources"),"layer counts");
  Need(effects.All(e=>e.TimeMs>=0&&e.TimeMs<=pack.DurationMs&&participants.GetValueOrDefault(e.CharacterGuid,-1)==e.Player&&e.Kind is "play" or "oneshot"&&e.Basis=="recorded"&&e.Path.StartsWith("/Game/",StringComparison.Ordinal)&&(e.StopMs is null||e.StopMs>=e.TimeMs&&e.StopMs<=pack.DurationMs)&&(e.FinalLocationUe is null||e.FinalLocationUe.Length==3&&e.FinalLocationUe.All(double.IsFinite))),"effect identity and bounds");
  Need(effects.Zip(effects.Skip(1)).All(p=>p.First.TimeMs<=p.Second.TimeMs),"effect ordering");
  Need(resources.All(r=>r.TimeMs>=0&&r.TimeMs<=pack.DurationMs&&r.ActorGuid>0&&(r.Ammo is null||r.Ammo>=0)&&(r.MaxAmmo is null||r.MaxAmmo>=0))&&resources.Zip(resources.Skip(1)).All(p=>p.First.TimeMs<=p.Second.TimeMs),"resource bounds and ordering");
  return new(effects,resources);
 }
 internal static int? AmmoAt(IEnumerable<Resource> resources,int actorGuid,long timeMs)=>resources.LastOrDefault(r=>r.ActorGuid==actorGuid&&r.TimeMs<=timeMs&&r.Ammo is not null)?.Ammo;
 static void Need(bool value,string why){if(!value)throw new InvalidDataException("Recorded ability effects are inconsistent: "+why);}
}
