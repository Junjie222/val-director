using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Recorded actor lifecycle and equipment only. Cooked visual resources are bound separately;
// a channel close never invents a damage cause, and a spawn never invents a projectile path.
internal sealed class AbilityData
{
 internal const string DataSha256="48c0f7790b2196bae26c82f12610e3e19fecc652e5c4504f56da37c0f6071dcb";
 internal sealed record Object(int ActorGuid,string ClassPath,string ArchetypePath,string Kind,long StartMs,long EndMsExclusive,bool EndRecorded,Point3D LocationCm,double YawDeg,int ContextCharacterGuid,double PitchDeg=0,double RollDeg=0)
 {internal bool Active(long timeMs)=>timeMs>=StartMs&&timeMs<EndMsExclusive;
  internal int InstigatorPawnGuid {get;init;}internal int OwnerActorGuid {get;init;}
  internal bool PresentationAnchorOnly {get;init;}
  internal string OrientationEvidence {get;init;}="recorded rotation";internal string OwnerEvidence {get;init;}="";
 }
 internal sealed record Equipment(int Player,int CharacterGuid,int ActorGuid,string ClassName,long StartMs,long EndMsExclusive)
 {internal bool Active(long timeMs)=>timeMs>=StartMs&&timeMs<EndMsExclusive;}
 internal sealed record Realm(int Player,int CharacterGuid,int ArenaGuid,long StartMs,long EndMsInclusive,int RecordedSamples)
 {internal bool Active(long timeMs)=>timeMs>=StartMs&&timeMs<=EndMsInclusive;}
 internal IReadOnlyList<Object> WorldObjects {get;}
 readonly ReplayPack? sourcePack;readonly object presentationGate=new();IReadOnlyList<Object>? presentationObjects;
 // Original decoded objects/counts remain authoritative. Optional, pinned presentation evidence restores only audited effect classes.
 internal IReadOnlyList<Object> PresentationWorldObjects {get{lock(presentationGate)return presentationObjects??=ReplayAbilityPresentation.Load(sourcePack,WorldObjects,DurationMs);}}
 internal IReadOnlyList<Equipment> EquipmentIntervals {get;}
 internal IReadOnlyList<Realm> RealmIntervals {get;}
 internal long DurationMs {get;}
 // Content folder (Iso arena/orb/shield/cover assets). The recorded ability file itself is per replay (ReplayPack.Abilities).
 internal static string DirectoryPath=>Path.Combine(AppContext.BaseDirectory,"source-abilities");
 // Fail-soft: a replay pack without an ability layer switches recorded abilities (and the Iso layers built on them) off.
 internal static bool Available=>Environment.GetEnvironmentVariable("MVM_ABILITIES_OFF")!="1"&&ReplayPacks.Active.Abilities is { } layer&&File.Exists(layer.Path);
 static readonly ReplayCache<AbilityData> bundled=new();
 internal static AbilityData LoadBundled()=>LoadForPack(ReplayPacks.Active);
 internal static AbilityData LoadForPack(ReplayPack pack)=>bundled.GetFor(pack,p=>p.BuiltIn?Load(DirectoryPath):Load(p.Abilities??throw new InvalidDataException("This replay has no recorded ability data: "+p.AbsentReason("abilities")),p));
 AbilityData(Object[] objects,Equipment[] equipment,Realm[] realms,long duration,ReplayPack? pack=null){WorldObjects=objects;EquipmentIntervals=equipment;RealmIntervals=realms;DurationMs=duration;sourcePack=pack;}
 static void Need(bool condition,string message){if(!condition)throw new InvalidDataException("Recorded abilities are inconsistent: "+message);}
 internal static AbilityData Load(string directory)=>Load(new PackLayer(Path.Combine(directory,"ability-data.json"),DataSha256,default),ReplayPacks.Pearl);
 // Pearl keeps its fixed counts (518 objects, Iso 5/8/2, 219 equipment intervals, 2 realms). Another replay's counts come from its
 // pack manifest and are re-derived here; Iso objects and realms are optional (a match without Iso has none).
 internal static AbilityData Load(PackLayer layer,ReplayPack pack)
 {
  var bytes=File.ReadAllBytes(layer.Path);
  Need(bytes.Length is >0 and <(8<<20)&&Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()==layer.Sha256,"data hash changed");
  using var doc=JsonDocument.Parse(bytes);var d=doc.RootElement;var duration=d.GetProperty("duration_ms").GetInt64();var builtIn=pack.BuiltIn;
  Need(d.GetProperty("schema").GetString()=="mvm-ability-data-1"&&d.GetProperty("source_replay_sha256").GetString()==pack.ReplaySha256&&duration==pack.DurationMs,"source identity");
  var objects=d.GetProperty("objects").EnumerateArray().Select(x=>
  {var p=x.GetProperty("location_source_cm");return new Object(x.GetProperty("actor_guid").GetInt32(),x.GetProperty("class_path").GetString()!,x.GetProperty("archetype_path").GetString()!,x.GetProperty("kind").GetString()!,x.GetProperty("start_ms").GetInt64(),x.GetProperty("end_ms_exclusive").GetInt64(),x.GetProperty("end_recorded").GetBoolean(),new(p[0].GetDouble(),-p[1].GetDouble(),p[2].GetDouble()),x.GetProperty("rotation_source_deg").GetProperty("yaw").GetDouble(),x.GetProperty("effect_context_character_guid").GetInt32(),x.GetProperty("rotation_source_deg").GetProperty("pitch").GetDouble(),x.GetProperty("rotation_source_deg").GetProperty("roll").GetDouble()){OrientationEvidence=x.TryGetProperty("rotation_basis",out var turned)&&turned.ValueKind==JsonValueKind.String&&turned.GetString()=="omitted_by_the_network_means_zero"?"rotation omitted: zero":"recorded rotation"};}).ToArray();
  var equipment=d.GetProperty("equipment").EnumerateArray().Select(x=>new Equipment(x.GetProperty("player_index").GetInt32(),x.GetProperty("character_guid").GetInt32(),x.GetProperty("actor_guid").GetInt32(),x.GetProperty("class_name").GetString()!,x.GetProperty("start_ms").GetInt64(),x.GetProperty("end_ms_exclusive").GetInt64())).ToArray();
  var realms=d.GetProperty("realm_intervals").EnumerateArray().Select(x=>new Realm(x.GetProperty("player_index").GetInt32(),x.GetProperty("character_guid").GetInt32(),x.GetProperty("arena_guid").GetInt32(),x.GetProperty("start_ms").GetInt64(),x.GetProperty("end_ms_inclusive").GetInt64(),x.GetProperty("sample_count").GetInt32())).ToArray();
  Need((builtIn?objects.Length==518:objects.Length==layer.Count("objects"))&&objects.Select(x=>x.ActorGuid).Distinct().Count()==objects.Length,"actor identities");
  Need(objects.All(x=>x.StartMs>=0&&x.StartMs<x.EndMsExclusive&&x.EndMsExclusive<=duration+1&&double.IsFinite(x.LocationCm.X)&&double.IsFinite(x.LocationCm.Y)&&double.IsFinite(x.LocationCm.Z)),"actor bounds");
  Need(builtIn?objects.Count(x=>x.Kind=="iso_orb")==5&&objects.Count(x=>x.Kind=="iso_shield")==8&&objects.Count(x=>x.Kind=="iso_arena")==2:objects.GroupBy(x=>x.Kind).All(g=>layer.Counts.TryGetProperty("kinds",out var k)&&k.TryGetProperty(g.Key,out var n)&&n.GetInt32()==g.Count()),"source object kind counts");
  Need((builtIn?equipment.Length==219:equipment.Length==layer.Count("equipment"))&&equipment.All(x=>x.Player>=0&&x.Player<(builtIn?10:pack.Counts.Players)&&x.StartMs>=0&&x.StartMs<x.EndMsExclusive&&x.EndMsExclusive<=duration+1),"equipment bounds");
  Need((builtIn?realms.Length==2:realms.Length==layer.Count("realms"))&&realms.All(x=>x.StartMs<=x.EndMsInclusive&&x.RecordedSamples>0&&objects.Any(o=>o.ActorGuid==x.ArenaGuid&&o.Kind=="iso_arena")),"realm identity");
  return new(objects,equipment,realms,duration,pack);
 }
 internal IReadOnlyList<Object> At(long timeMs)=>timeMs<0||timeMs>DurationMs?[]:WorldObjects.Where(x=>x.Active(timeMs)).ToArray();
 internal Equipment? EquippedAt(int player,long timeMs)=>EquipmentIntervals.LastOrDefault(x=>x.Player==player&&x.Active(timeMs));
 internal bool InRealm(int player,long timeMs)=>RealmIntervals.Any(x=>x.Player==player&&x.Active(timeMs));
 internal Realm? RealmAt(int player,long timeMs)=>RealmIntervals.FirstOrDefault(x=>x.Player==player&&x.Active(timeMs));
 // The arenas stand for the whole match and every ultimate uses one of them again: the latest use of this arena that has begun by this time.
 // Stays less than five seconds apart belong to one use.
 internal (long StartMs,long EndMsInclusive)? RealmUseAt(int arenaGuid,long timeMs)
 {
  (long StartMs,long EndMsInclusive)? use=null;
  foreach(var r in RealmIntervals.Where(x=>x.ArenaGuid==arenaGuid).OrderBy(x=>x.StartMs))
  {if(use is { } u&&r.StartMs<=u.EndMsInclusive+5000)use=(u.StartMs,Math.Max(u.EndMsInclusive,r.EndMsInclusive));else if(r.StartMs>timeMs)break;else use=(r.StartMs,r.EndMsInclusive);}
  return use;
 }
 internal Point3D? RealmAnchorAt(int player,long timeMs)=>RealmAt(player,timeMs) is { } r?WorldObjects.First(x=>x.ActorGuid==r.ArenaGuid).LocationCm:null;
 // The arena source sky hemisphere has 42 m radius (source mesh 150 cm * native CDO scale 28).
 // This detects a camera inside a recorded arena's own space, including authored shot cameras.
 internal bool CameraInRealm(CameraPose camera)=>WorldObjects.Where(x=>x.Kind=="iso_arena").Any(x=>
 {var dx=camera.X-x.LocationCm.X;var dy=camera.Y-x.LocationCm.Y;return dx*dx+dy*dy<=4200d*4200&&camera.Z>=x.LocationCm.Z-100&&camera.Z<=x.LocationCm.Z+4200;});
 internal bool CameraInRealm(CameraPose camera,long timeMs)=>ArenaForCamera(camera) is { } arena&&arena.Active(timeMs);
 internal Object? ArenaForCamera(CameraPose camera)=>WorldObjects.FirstOrDefault(x=>x.Kind=="iso_arena"&&Math.Pow(camera.X-x.LocationCm.X,2)+Math.Pow(camera.Y-x.LocationCm.Y,2)<=4200d*4200&&camera.Z>=x.LocationCm.Z-100&&camera.Z<=x.LocationCm.Z+4200);
}
