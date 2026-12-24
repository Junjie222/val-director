using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Owner EffectManager RPCs and resource observations from this replay's GUID-cache
// probe. Asset clips are shared; their recorded trigger clocks never are.
internal static class RecordedAbilityEffects
{
 internal sealed record Effect(long TimeMs,int CharacterGuid,int Player,string Kind,int? EffectId,string Path,string Basis,long? StopMs,double? TimedStateDuration,double? BuffDuration,int? Context,double[]? FinalLocationUe)
 {
  internal int SourceRowIndex{get;init;}=-1;
  internal RecordedPawnSpan? OwnerPawn{get;init;}
  internal bool OwnerActiveAt(long time)=>OwnerPawn?.Contains(time)??true;
  internal long LimitOwnerEnd(long endExclusive)=>OwnerPawn?.LimitEnd(endExclusive)??endExclusive;
 }
 internal sealed record Resource(long TimeMs,int ActorGuid,int? Ammo,int? MaxAmmo);
 internal sealed record Data(IReadOnlyList<Effect> Effects,IReadOnlyList<Resource> Resources)
 {
  readonly Dictionary<Type,object> projections=new();
  internal T Project<T>(Func<Data,T> project)where T:class{lock(projections){if(!projections.TryGetValue(typeof(T),out var value)){value=project(this);projections.Add(typeof(T),value);}return (T)value;}}
 }
 static readonly Data Empty=new([],[]);static readonly ReplayCache<Data> cache=new();
 internal static bool Available=>ReplayPacks.Active.RecordedEffects is { } layer&&File.Exists(layer.Path);
 internal static Data LoadBundled()=>LoadForPack(ReplayPacks.Active);
 internal static Data LoadForPack(ReplayPack pack)=>cache.GetFor(pack,p=>p.RecordedEffects is { } layer?Load(layer,p):Empty);
 internal static IReadOnlyList<NativeVfx.RecordedEffect> ForPresentation()=>ForPresentation(ReplayPacks.Active);
 internal static IReadOnlyList<NativeVfx.RecordedEffect> ForPresentation(ReplayPack pack)=>LoadForPack(pack).Project(data=>data.Effects.Select(effect=>
 {
  // The recorded endpoint belongs to the effect. Its owner's facing only orients the presentation.
  Point3D? location=effect.FinalLocationUe is {Length:3} p&&p.All(double.IsFinite)?new(p[0],p[1],p[2]):null;
  var yaw=location is not null&&MatchData.LoadForPack(pack).Sample(effect.Player,effect.TimeMs) is { } owner&&double.IsFinite(owner.ViewYawDeg)?owner.ViewYawDeg:0;
  return new NativeVfx.RecordedEffect(effect.TimeMs,effect.CharacterGuid,effect.Player,effect.Kind,effect.EffectId,effect.Path,effect.Basis,effect.StopMs,effect.TimedStateDuration,effect.BuffDuration,effect.Context,location,yaw){OwnerPawn=effect.OwnerPawn,SourceRowIndex=effect.SourceRowIndex};
 }).ToArray());
 internal static Data Load(PackLayer layer,ReplayPack pack)=>LoadCore(layer,pack,null);
 internal static Data LoadWithMatch(PackLayer layer,ReplayPack pack,MatchData match)=>LoadCore(layer,pack,match);
 static Data LoadCore(PackLayer layer,ReplayPack pack,MatchData? match)
 {
  using var stream=File.OpenRead(layer.Path);
  Need(stream.Length is >0 and <(16<<20),"byte limit");
  var bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);
  Need(Convert.ToHexStringLower(SHA256.HashData(bytes))==layer.Sha256,"hash");
  using var document=JsonDocument.Parse(bytes);var root=document.RootElement;
  var schema=root.GetProperty("schema").GetString();var v2=schema=="mvm-recorded-ability-effects-2";
  Need((schema=="mvm-recorded-ability-effects-1"||v2)&&root.GetProperty("source_replay_sha256").GetString()==pack.ReplaySha256&&root.GetProperty("duration_ms").GetInt64()==pack.DurationMs,"source replay identity");
  if(v2)
  {
   Need(root.TryGetProperty("source_match_sha256",out var pin)&&pin.ValueKind==JsonValueKind.String&&pin.GetString()==pack.MatchDataSha256,"source match identity");
   match??=MatchData.LoadForPack(pack);
   Need(match.SourceMatchSha256==pack.MatchDataSha256&&match.DurationMs==pack.DurationMs,"source match identity");
  }
  var participants=root.GetProperty("participants").EnumerateArray().ToDictionary(p=>p.GetProperty("character_guid").GetInt32(),p=>p.GetProperty("player").GetInt32());
  Need(MatchTeams.CountValid(participants.Count)&&participants.Count==(match?.Players.Count??(pack.BuiltIn?MatchTeams.MaxPlayers:pack.Counts.Players))&&participants.Values.Order().SequenceEqual(Enumerable.Range(0,participants.Count)),"participant identities");
  if(v2)Need(match!.Players.All(p=>participants.GetValueOrDefault(p.CharacterGuid,-1)==p.Index),"participant roster differs from source match");
  static int? I(JsonElement e,string name)=>e.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.Number?value.GetInt32():null;
  static double? D(JsonElement e,string name)=>e.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.Number?value.GetDouble():null;
  Effect ReadEffect(JsonElement e,int sourceRowIndex)
  {
   var effect=new Effect(e.GetProperty("time_ms").GetInt64(),e.GetProperty("character_guid").GetInt32(),e.GetProperty("player").GetInt32(),e.GetProperty("kind").GetString()!,I(e,"effect_id"),e.GetProperty("path").GetString()!,e.GetProperty("path_basis").GetString()!,e.GetProperty("stop_ms").ValueKind==JsonValueKind.Number?e.GetProperty("stop_ms").GetInt64():null,D(e,"timed_state_duration"),D(e,"buff_duration"),I(e,"context_guid"),e.TryGetProperty("final_location_ue",out var location)&&location.ValueKind==JsonValueKind.Array?location.EnumerateArray().Select(x=>x.GetDouble()).ToArray():null);
   if(!v2)return effect;
   Need(effect.Player>=0&&effect.Player<match!.Players.Count,"native owner player index");
   var pawn=match!.RecordedPawnAt(effect.Player,effect.TimeMs);
   Need(pawn is { } owner&&I(e,"native_character_guid")==owner.CharacterGuid&&
    (effect.StopMs is not { } stop||effect.Kind=="play"&&owner.Contains(stop)),"effect edges must stay within one recorded pawn generation");
   return effect with{OwnerPawn=pawn,SourceRowIndex=sourceRowIndex};
  }
  var effects=root.GetProperty("effects").EnumerateArray().Select(ReadEffect).ToArray();
  var resources=root.GetProperty("resources").EnumerateArray().Select(e=>new Resource(e.GetProperty("time_ms").GetInt64(),e.GetProperty("actor_guid").GetInt32(),I(e,"ammo"),I(e,"max_ammo"))).ToArray();
  Need(effects.Length==layer.Count("effects")&&resources.Length==layer.Count("resources"),"layer counts");
  Need(effects.All(e=>e.TimeMs>=0&&e.TimeMs<=pack.DurationMs&&e.Player>=0&&participants.GetValueOrDefault(e.CharacterGuid,-1)==e.Player&&e.Kind is "play" or "oneshot"&&e.Basis=="recorded"&&e.Path.StartsWith("/Game/",StringComparison.Ordinal)&&(e.StopMs is null||e.StopMs>=e.TimeMs&&e.StopMs<=pack.DurationMs)&&(e.FinalLocationUe is null||e.FinalLocationUe.Length==3&&e.FinalLocationUe.All(double.IsFinite))),"effect identity and bounds");
  Need(effects.Zip(effects.Skip(1)).All(p=>p.First.TimeMs<=p.Second.TimeMs),"effect ordering");
  Need(resources.All(r=>r.TimeMs>=0&&r.TimeMs<=pack.DurationMs&&r.ActorGuid>0&&(r.Ammo is null||r.Ammo>=0)&&(r.MaxAmmo is null||r.MaxAmmo>=0))&&resources.Zip(resources.Skip(1)).All(p=>p.First.TimeMs<=p.Second.TimeMs),"resource bounds and ordering");
  return new(effects,resources);
 }
 internal static int? AmmoAt(IEnumerable<Resource> resources,int actorGuid,long timeMs)=>resources.LastOrDefault(r=>r.ActorGuid==actorGuid&&r.TimeMs<=timeMs&&r.Ammo is not null)?.Ammo;
 static void Need(bool value,string why){if(!value)throw new InvalidDataException("Recorded ability effects are inconsistent: "+why);}
}
