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
 readonly Inspection[] all;readonly Dictionary<int,Inspection[]> byWeapon;
 public IReadOnlyList<Inspection> All=>all;public int DistinctStartGroups{get;}public int NativeClassCount{get;}
 public static string DataDirectory=>RecordedWeaponState.DataDirectory;
 public static bool Available=>File.Exists(Path.Combine(DataDirectory,FileName));
 static readonly object gate=new();static RecordedInspections? bundled;
 public static RecordedInspections LoadBundled(){lock(gate)return bundled??=Load(DataDirectory);}
 RecordedInspections(Inspection[] events,int groups,int classes)
 {all=events;DistinctStartGroups=groups;NativeClassCount=classes;byWeapon=events.GroupBy(e=>e.WeaponActor).ToDictionary(g=>g.Key,g=>g.OrderBy(e=>e.StartMs).ThenBy(e=>e.EffectId).ToArray());}
 public static RecordedInspections Load(string directory)
 {
  var bytes=File.ReadAllBytes(Path.Combine(directory,FileName));Need(bytes.Length>2&&bytes.Length<(2<<20)&&Convert.ToHexString(SHA256.HashData(bytes)).Equals(DataSha256,StringComparison.OrdinalIgnoreCase),"hash");
  using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;
  Need(root.GetProperty("schema").GetString()=="mvm-recorded-inspection-1"&&root.GetProperty("source_replay_sha256").GetString()==CosmeticData.ReplaySha256&&root.GetProperty("duration_ms").GetInt64()==1016006,"source identity");
  double? Number(JsonElement e,string name)=>e.GetProperty(name).ValueKind==JsonValueKind.Number?e.GetProperty(name).GetDouble():null;
  var events=root.GetProperty("effects").EnumerateArray().Select(e=>new Inspection(e.GetProperty("effectId").GetInt64(),e.GetProperty("player").GetInt32(),e.GetProperty("characterGuid").GetInt32(),e.GetProperty("weaponActor").GetInt32(),e.GetProperty("weaponClass").GetString()!,
   e.GetProperty("startReplayMs").GetInt64(),e.GetProperty("stopReplayMs").GetInt64(),e.GetProperty("classPath").GetString()!,e.GetProperty("package").GetString()!,Number(e,"startMovementTime"),Number(e,"stopMovementTime"),
   e.GetProperty("nativeGroupActor").GetInt32(),e.GetProperty("nativeGroupObject").GetInt32(),e.GetProperty("sourceId").GetString()!,e.GetProperty("startPacket").GetInt32(),e.GetProperty("stopPacket").GetInt32(),e.GetProperty("playEventLine").GetInt32(),e.GetProperty("stopEventLine").GetInt32())).OrderBy(e=>e.StartMs).ThenBy(e=>e.Player).ThenBy(e=>e.EffectId).ToArray();
  var groups=events.Select(e=>(e.Player,e.WeaponActor,e.StartMs)).Distinct().Count();var classes=events.Select(e=>e.Package).Distinct(StringComparer.Ordinal).Count();
  Need(events.Length==398&&groups==300&&classes==25&&root.GetProperty("effect_count").GetInt32()==events.Length&&root.GetProperty("distinct_start_group_count").GetInt32()==groups&&root.GetProperty("native_class_count").GetInt32()==classes,"counts");
  Need(events.All(e=>e.Player is >=0 and <10&&e.CharacterGuid>0&&e.WeaponActor>0&&e.StartMs>=0&&e.EndMsExclusive>e.StartMs&&e.EndMsExclusive<=1016006&&e.Package.StartsWith("/Game/",StringComparison.Ordinal)&&e.PlayEventLine>0&&e.StopEventLine>e.PlayEventLine),"intervals and provenance");
  Need(events.Select(e=>(e.EffectId,e.NativeGroupActor,e.NativeGroupObject,e.SourceId,e.StartMs)).Distinct().Count()==events.Length,"unique native effects");
  return new(events,groups,classes);
 }
 public IReadOnlyList<Inspection> ActiveForWeapon(int actor,long timeMs)
 {
  if(timeMs<0||timeMs>1016006||!byWeapon.TryGetValue(actor,out var events))return [];
  return events.Where(e=>e.StartMs<=timeMs&&timeMs<e.EndMsExclusive).ToArray();
 }
 public IReadOnlyList<Inspection> RecentForWeapon(int actor,long timeMs,long afterStopMs)
 {
  if(timeMs<0||timeMs>1016006||afterStopMs<0||!byWeapon.TryGetValue(actor,out var events))return [];
  return events.Where(e=>e.StartMs<=timeMs&&timeMs-e.EndMsExclusive<afterStopMs).ToArray();
 }
 static void Need(bool value,string reason){if(!value)throw new InvalidDataException("Recorded inspections are inconsistent: "+reason);}
}
