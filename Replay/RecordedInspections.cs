using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// These are recorded FXC intervals, not inferred button presses. A single inspection
// can start a generic state, a skin animation and a music effect at the same time.
public sealed class RecordedInspections
{
 public const string DataSha256="b52f931b47ab5208b154279a2fe2d8fd5c5d9ad5319a41fdd54ff9b4739aaa29";
 public const string FileName="weapon-inspections.json";
 public sealed record Inspection(long EffectId,int Player,int CharacterGuid,int WeaponActor,string WeaponClass,
  long StartMs,long EndMsExclusive,string EffectClass,string Package,double? StartMovementTime,double? StopMovementTime,
  int NativeGroupActor,int NativeGroupObject,string SourceId,int StartPacket,int StopPacket,int PlayEventLine,int StopEventLine);
 readonly Inspection[] all;readonly Dictionary<int,Inspection[]> byWeapon;readonly long durationMs;
 public IReadOnlyList<Inspection> All=>all;public int DistinctStartGroups{get;}public int NativeClassCount{get;}
 public static string DataDirectory=>RecordedWeaponState.DataDirectory;
 public static bool Available=>ReplayPacks.Active.Inspections is { } layer&&File.Exists(layer.Path);
 static readonly ReplayCache<RecordedInspections> bundled=new();
 public static RecordedInspections LoadBundled()=>bundled.Get(p=>p.BuiltIn?Load(DataDirectory):Load(p.Inspections??throw new InvalidDataException("This replay has no recorded inspections: "+p.AbsentReason("inspections")),p));
 RecordedInspections(Inspection[] events,int groups,int classes,long duration)
 {durationMs=duration;all=events;DistinctStartGroups=groups;NativeClassCount=classes;byWeapon=events.GroupBy(e=>e.WeaponActor).ToDictionary(g=>g.Key,g=>g.OrderBy(e=>e.StartMs).ThenBy(e=>e.EffectId).ToArray());}
 public static RecordedInspections Load(string directory)=>Load(new PackLayer(Path.Combine(directory,FileName),DataSha256,default),ReplayPacks.Pearl);
 internal static RecordedInspections Load(PackLayer layer,ReplayPack pack)
 {
  var bytes=File.ReadAllBytes(layer.Path);Need(bytes.Length>2&&bytes.Length<(16<<20)&&Convert.ToHexString(SHA256.HashData(bytes)).Equals(layer.Sha256,StringComparison.OrdinalIgnoreCase),"hash");
  using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;var builtIn=pack.BuiltIn;var duration=builtIn?1016006:pack.DurationMs;
  Need(root.GetProperty("schema").GetString()=="mvm-recorded-inspection-1"&&root.GetProperty("source_replay_sha256").GetString()==(builtIn?CosmeticData.ReplaySha256:pack.ReplaySha256)&&root.GetProperty("duration_ms").GetInt64()==duration,"source identity");
  double? Number(JsonElement e,string name)=>e.GetProperty(name).ValueKind==JsonValueKind.Number?e.GetProperty(name).GetDouble():null;
  var events=root.GetProperty("effects").EnumerateArray().Select(e=>new Inspection(e.GetProperty("effectId").GetInt64(),e.GetProperty("player").GetInt32(),e.GetProperty("characterGuid").GetInt32(),e.GetProperty("weaponActor").GetInt32(),e.GetProperty("weaponClass").GetString()!,
   e.GetProperty("startReplayMs").GetInt64(),e.GetProperty("stopReplayMs").GetInt64(),e.GetProperty("classPath").GetString()!,e.GetProperty("package").GetString()!,Number(e,"startMovementTime"),Number(e,"stopMovementTime"),
   e.GetProperty("nativeGroupActor").GetInt32(),e.GetProperty("nativeGroupObject").GetInt32(),e.GetProperty("sourceId").GetString()!,e.GetProperty("startPacket").GetInt32(),e.GetProperty("stopPacket").GetInt32(),e.GetProperty("playEventLine").GetInt32(),e.GetProperty("stopEventLine").GetInt32())).OrderBy(e=>e.StartMs).ThenBy(e=>e.Player).ThenBy(e=>e.EffectId).ToArray();
  var groups=events.Select(e=>(e.Player,e.WeaponActor,e.StartMs)).Distinct().Count();var classes=events.Select(e=>e.Package).Distinct(StringComparer.Ordinal).Count();
  Need((builtIn?events.Length==398&&groups==300&&classes==25:events.Length==layer.Count("effects")&&groups==layer.Count("start_groups")&&classes==layer.Count("classes"))&&root.GetProperty("effect_count").GetInt32()==events.Length&&root.GetProperty("distinct_start_group_count").GetInt32()==groups&&root.GetProperty("native_class_count").GetInt32()==classes,"counts");
  Need(events.All(e=>e.Player>=0&&e.Player<(builtIn?10:pack.Counts.Players)&&e.CharacterGuid>0&&e.WeaponActor>0&&e.StartMs>=0&&e.EndMsExclusive>e.StartMs&&e.EndMsExclusive<=duration&&e.Package.StartsWith("/Game/",StringComparison.Ordinal)&&e.PlayEventLine>0&&e.StopEventLine>e.PlayEventLine),"intervals and provenance");
  Need(events.Select(e=>(e.EffectId,e.NativeGroupActor,e.NativeGroupObject,e.SourceId,e.StartMs)).Distinct().Count()==events.Length,"unique native effects");
  return new(events,groups,classes,duration);
 }
 public IReadOnlyList<Inspection> ActiveForWeapon(int actor,long timeMs)
 {
  if(timeMs<0||timeMs>durationMs||!byWeapon.TryGetValue(actor,out var events))return [];
  return events.Where(e=>e.StartMs<=timeMs&&timeMs<e.EndMsExclusive).ToArray();
 }
 public IReadOnlyList<Inspection> RecentForWeapon(int actor,long timeMs,long afterStopMs)
 {
  if(timeMs<0||timeMs>durationMs||afterStopMs<0||!byWeapon.TryGetValue(actor,out var events))return [];
  return events.Where(e=>e.StartMs<=timeMs&&timeMs-e.EndMsExclusive<afterStopMs).ToArray();
 }
 static void Need(bool value,string reason){if(!value)throw new InvalidDataException("Recorded inspections are inconsistent: "+reason);}
}
