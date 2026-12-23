using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// Recorded native state edges. AuthStartWorldTime is deliberately retained in its own clock;
// it is not silently treated as a replay timestamp or a montage playhead.
public sealed class RecordedWeaponState
{
 public const string DataSha256="a985434554d027b05b8235d12eeed4e6bc081a4f7bb6f42b7be9f0f35561fac8";
 public sealed record State(string? Name,int StateGuid,int ComponentGuid,long StartMs,long EndMsExclusive,double? AuthStartWorldTime,int Packet);
 public sealed record Zoom(double? SourceFov,double? TargetFov,double? SourceFov1P,double? TargetFov1P,int? SourceZoomLevel,int? TargetZoomLevel,
  double? DurationSeconds,int? TransitionStateRaw,long ObservedMs,long TransitionStartMs,double? WorldFov,double? FirstPersonFov,string Evidence);
 public sealed record Reload(long StartMs,long EndMsExclusive,string? EffectClass,string? EffectPackage,long? EffectId,double? StartMovementTime,double? StopMovementTime,string Source);
 public sealed record EquipmentInterval(int WeaponGuid,string? ClassPath,long StartMs,long EndMsExclusive);
 public sealed record Sample(int WeaponGuid,State? MainState,State? ZoomState,Zoom? Projection,Reload? Reload,int? Magazine,int? Reserve)
 {public IReadOnlyList<RecordedInspections.Inspection> Inspections{get;init;}=[];
  // Actor identity and the exact owning inventory interval. Gun abilities (e.g. Chamber Q/X) are guns,
  // so they are intentionally absent from AbilityData.EquipmentIntervals. Preserve their source class
  // rather than guessing it from an ammo count, shot, or actor spawn. AtWeapon has no inventory owner.
  public string? ClassPath{get;init;}public long? EquipmentStartMs{get;init;}public long? EquipmentEndMsExclusive{get;init;}}
 sealed record Equip(long Start,long End,int Actor);
 sealed record Ammo(long Time,string Role,int Value);
 sealed record Weapon(long SpawnMs,long CloseMs,State[] Main,State[] ZoomStates,Zoom[] Projection,Reload[] Reloads,Ammo[] Ammo,string? ClassPath);
 readonly Equip[][] equipment;readonly Dictionary<int,Weapon> weapons;readonly RecordedInspections? inspections;readonly long durationMs;
 // Whether this replay's data holds the native zoom lens. Without it the zoom state edges say when a player aims (RecordedAim).
 public bool HasProjection{get;}
 public static string DataDirectory=>Path.Combine(AppContext.BaseDirectory,"source-weapon-state");
 // Per replay (ReplayPack.WeaponState); a replay without the layer has no recorded weapon state (fail-soft).
 public static bool Available=>ReplayPacks.Active.WeaponState is { } layer&&File.Exists(layer.Path);
 static readonly ReplayCache<RecordedWeaponState> bundled=new();
 public static RecordedWeaponState LoadBundled()=>bundled.Get(p=>p.BuiltIn?Load(DataDirectory):Load(p.WeaponState??throw new InvalidDataException("This replay has no recorded weapon state: "+p.AbsentReason("weapon_state")),p));
 RecordedWeaponState(Equip[][] e,Dictionary<int,Weapon> w,RecordedInspections? i,long duration){equipment=e;weapons=w;inspections=i;durationMs=duration;HasProjection=w.Values.Any(x=>x.Projection.Length>0);}
 static void Need(bool v,string m){if(!v)throw new InvalidDataException("Recorded weapon state is inconsistent: "+m);}
 static double? Number(JsonElement e,string n)=>e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.Number?p.GetDouble():null;
 static int? Integer(JsonElement e,string n)=>e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.Number?p.GetInt32():null;
 static string? Text(JsonElement e,string n)=>e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString():null;
 public static RecordedWeaponState Load(string directory)=>Load(new PackLayer(Path.Combine(directory,"weapon-state-data.json"),DataSha256,default),ReplayPacks.Pearl,directory);
 // Pearl: 257 weapons / 91 reloads and its inspection file beside the data. Another replay: counts from its pack, inspections only when
 // the pack holds that layer.
 internal static RecordedWeaponState Load(PackLayer layer,ReplayPack pack,string? pearlDirectory=null)
 {
  var bytes=File.ReadAllBytes(layer.Path);Need(bytes.Length>2&&bytes.Length<(128<<20)&&Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()==layer.Sha256,"hash");
  using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;var builtIn=pack.BuiltIn;var duration=builtIn?1016006:pack.DurationMs;
  Need(root.GetProperty("schema").GetString()=="mvm-recorded-weapon-state-1"&&root.GetProperty("source_replay_sha256").GetString()==(builtIn?CosmeticData.ReplaySha256:pack.ReplaySha256)&&root.GetProperty("duration_ms").GetInt64()==duration,"source identity");
  var ps=root.GetProperty("players").EnumerateArray().ToArray();var count=builtIn?10:pack.Counts.Players;Need(MatchTeams.CountValid(count)&&ps.Length==count,"players");var eq=new Equip[count][];
  for(var i=0;i<count;i++)
  {
   Need(ps[i].GetProperty("index").GetInt32()==i,"player index");eq[i]=ps[i].GetProperty("equipment_intervals").EnumerateArray().Select(e=>new Equip(e.GetProperty("start_ms").GetInt64(),e.GetProperty("end_ms").GetInt64(),e.GetProperty("actor_guid").GetInt32())).ToArray();
   Need(eq[i].All(e=>e.Start<=e.End)&&eq[i].Zip(eq[i].Skip(1)).All(p=>p.First.End<p.Second.Start),"equipment order");
  }
  State[] States(JsonElement w,string name)=>w.GetProperty(name).EnumerateArray().Select(s=>new State(Text(s,"name"),Integer(s,"state_guid")??0,s.GetProperty("component_guid").GetInt32(),s.GetProperty("start_ms").GetInt64(),s.GetProperty("end_ms_exclusive").GetInt64(),Number(s,"auth_start_world_time"),s.GetProperty("packet").GetInt32())).ToArray();
  var weapons=new Dictionary<int,Weapon>();
  foreach(var w in root.GetProperty("weapons").EnumerateArray())
  {
   var main=States(w,"main_states");var zoomStates=States(w,"zoom_states");var zooms=w.GetProperty("zoom_updates").EnumerateArray().Select(z=>
   {
    var f=z.GetProperty("fields");var sf=Number(f,"SourceFov");var tf=Number(f,"TargetFov");var sfp=Number(f,"SourceFov1P");var tfp=Number(f,"TargetFov1P");var raw=Integer(f,"TransitionState");
    // Native transition state 1 is reported after the recorded transition duration, state 2 after cooldown.
    // This endpoint interpretation is source-correlated; the unrecorded interpolation curve remains unknown.
    double? Endpoint(double? a,double? b)=>a.HasValue&&b.HasValue&&(a==b||raw is 1 or 2)?b:null;
    return new Zoom(sf,tf,sfp,tfp,Integer(f,"SourceZoomLevel"),Integer(f,"TargetZoomLevel"),Number(f,"TotalTransitionTimeDuration"),raw,z.GetProperty("time_ms").GetInt64(),z.GetProperty("transition_start_ms").GetInt64(),Endpoint(sf,tf),Endpoint(sfp,tfp),"Recorded source/target FOV and transition duration/state; endpoint hold, no invented transition curve");
   }).ToArray();
   var reloads=w.GetProperty("reloads").EnumerateArray().Select(r=>
   {
    var fx=r.GetProperty("fxc");return new Reload(r.GetProperty("start_ms").GetInt64(),r.GetProperty("end_ms_exclusive").GetInt64(),fx.ValueKind==JsonValueKind.Null?null:Text(fx,"effect_class"),fx.ValueKind==JsonValueKind.Null?null:Text(fx,"effect_package"),fx.ValueKind==JsonValueKind.Null?null:fx.GetProperty("effect_id").GetInt64(),fx.ValueKind==JsonValueKind.Null?null:Number(fx,"start_movement_time"),fx.ValueKind==JsonValueKind.Null?null:Number(fx,"stop_movement_time"),r.GetProperty("source").GetString()!);
   }).ToArray();
   var ammo=w.GetProperty("ammo_updates").EnumerateArray().Select(a=>new Ammo(a.GetProperty("time_ms").GetInt64(),a.GetProperty("role").GetString()!,a.GetProperty("value").GetInt32())).ToArray();
   Need(main.All(s=>s.StartMs<s.EndMsExclusive)&&main.Zip(main.Skip(1)).All(p=>p.First.EndMsExclusive==p.Second.StartMs),"main state order");
   Need(reloads.All(r=>r.StartMs<r.EndMsExclusive)&&reloads.Zip(reloads.Skip(1)).All(p=>p.First.EndMsExclusive<=p.Second.StartMs),"reload order");
   var spawn=w.GetProperty("spawn_ms").GetInt64();var close=w.GetProperty("close_ms").GetInt64();Need(spawn<close,"weapon lifetime");
   weapons.Add(w.GetProperty("actor_guid").GetInt32(),new(spawn,close,main,zoomStates,zooms,reloads,ammo,Text(w,"class_path")));
  }
  Need(builtIn?weapons.Count==257&&weapons.Values.Sum(w=>w.Reloads.Length)==91:weapons.Count==layer.Count("weapons")&&weapons.Values.Sum(w=>w.Reloads.Length)==layer.Count("reloads"),"weapon and reload counts");
  RecordedInspections? inspections=pearlDirectory is not null?File.Exists(Path.Combine(pearlDirectory,RecordedInspections.FileName))?RecordedInspections.Load(pearlDirectory):null:pack.Inspections is { } inspectionLayer&&File.Exists(inspectionLayer.Path)?RecordedInspections.Load(inspectionLayer,pack):null;
  return new(eq,weapons,inspections,duration);
 }
 static int Last<T>(T[] a,long t,Func<T,long> get){var lo=0;var hi=a.Length;while(lo<hi){var m=(lo+hi)>>1;if(get(a[m])<=t)lo=m+1;else hi=m;}return lo-1;}
 public Sample? At(int player,long timeMs)
 {
  if(player<0||player>=equipment.Length)throw new ArgumentOutOfRangeException(nameof(player));if(timeMs<0||timeMs>durationMs)return null;
  var es=equipment[player];var ei=Last(es,timeMs,e=>e.Start);if(ei<0||timeMs>es[ei].End||es[ei].Actor==0)return null;var actor=es[ei].Actor;
  var sampled=AtWeapon(actor,timeMs);if(sampled is null)return null;
  return sampled with{EquipmentStartMs=es[ei].Start,EquipmentEndMsExclusive=es[ei].End+1,Inspections=sampled.Inspections.Where(e=>e.Player==player).ToArray()};
 }
 public Sample? AtWeapon(int weaponGuid,long timeMs)
 {
  if(!weapons.TryGetValue(weaponGuid,out var w)||timeMs<0||timeMs>durationMs||timeMs<w.SpawnMs||timeMs>=w.CloseMs)return null;
  State? StateAt(State[] states){var i=Last(states,timeMs,s=>s.StartMs);return i>=0&&timeMs<states[i].EndMsExclusive?states[i]:null;}
  var zi=Last(w.Projection,timeMs,z=>z.ObservedMs);var ri=Last(w.Reloads,timeMs,r=>r.StartMs);var reload=ri>=0&&timeMs<w.Reloads[ri].EndMsExclusive?w.Reloads[ri]:null;
  int? AmmoAt(string role){for(var i=Last(w.Ammo,timeMs,a=>a.Time);i>=0;i--)if(w.Ammo[i].Role==role)return w.Ammo[i].Value;return null;}
  return new(weaponGuid,StateAt(w.Main),StateAt(w.ZoomStates),zi<0?null:w.Projection[zi],reload,AmmoAt("MagazineAmmo"),AmmoAt("ReserveAmmo"))
  {Inspections=inspections?.ActiveForWeapon(weaponGuid,timeMs)??[],ClassPath=w.ClassPath};
 }
 public Reload? ReloadAt(int player,long timeMs)=>At(player,timeMs)?.Reload;
 public IReadOnlyList<EquipmentInterval> EquippedIntervals(int player)
 {
  if(player<0||player>=equipment.Length)throw new ArgumentOutOfRangeException(nameof(player));
  return equipment[player].Where(e=>e.Actor!=0&&weapons.ContainsKey(e.Actor)).Select(e=>new EquipmentInterval(e.Actor,weapons[e.Actor].ClassPath,e.Start,e.End+1)).ToArray();
 }
 internal IReadOnlyList<State> ZoomStates(int weaponGuid)=>weapons.TryGetValue(weaponGuid,out var w)?w.ZoomStates:[];
 // Every reload of one weapon, whoever held it.
 internal IReadOnlyList<Reload> Reloads(int weaponGuid)=>weapons.TryGetValue(weaponGuid,out var w)?w.Reloads:[];
 public long? InspectionInterruptionAt(int player,long startMs,long timeMs)
 {
  var current=At(player,timeMs);if(current is null||!weapons.TryGetValue(current.WeaponGuid,out var weapon))return null;
  var states=weapon.Main.Where(s=>s.StartMs>startMs&&s.StartMs<=timeMs&&s.Name is{} name&&(name.StartsWith("AnimTriggeredState",StringComparison.Ordinal)||name.Contains("Firing",StringComparison.Ordinal)||name.Contains("Reload",StringComparison.Ordinal)||name is "ReadyingState" or "EquipState" or "InactiveState")).Select(s=>s.StartMs);
  var reloads=weapon.Reloads.Where(r=>r.StartMs>startMs&&r.StartMs<=timeMs).Select(r=>r.StartMs);var first=states.Concat(reloads).DefaultIfEmpty(long.MaxValue).Min();return first==long.MaxValue?null:first;
 }
 public IReadOnlyList<RecordedInspections.Inspection> RecentInspectionsAt(int player,long timeMs,long afterStopMs=500)
 {
  var current=At(player,timeMs);return current is null?[]:inspections?.RecentForWeapon(current.WeaponGuid,timeMs,afterStopMs).Where(e=>e.Player==player).ToArray()??[];
 }
}
