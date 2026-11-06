using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Immutable, replay-pinned pickup observations. Delivery time is authoritative; no physics or future relation is inferred.
sealed class DroppedWeaponData
{
 internal const string BuiltInDataSha256="a8b4c7f5fe1ed630d600ca974a51a7afe7f86e73705e5a539b1ca459c881ebea";
 internal readonly record struct Rotator(double Pitch,double Yaw,double Roll);
 internal sealed record Observation(long TimeMs,int PacketId,long SourceIndex,double? TimeSeconds);
 internal sealed record Relation(Observation Observation,int Guid);
 // Construct only from the caller's recorded inventory sample at fatalTime-1; this is a sampled clock, not an invented wire timestamp.
 internal readonly record struct HeldInventoryProof(int EquippableGuid,int OwnerGuid,long SampleTimeMs);
 internal sealed record PoseSample(Observation Observation,string Kind,Point3D? UeLocation,Rotator? Rotation,Vector3D? Velocity,Vector3D? AngularVelocity,Vector3D? Scale);
 internal sealed record Appearance(string Status,string? Key,long SampleTimeMs,int SamplePacketId,long? ObservedTimeMs,int? ObservedPacketId);
 internal sealed record Actor(string Id,int ActorGuid,string Kind,int? Channel,PoseSample? Spawn,Observation? Close,long CoverageEndMs,bool LifecycleComplete,bool CoverageCensored,string? WeaponClassPath,Appearance Appearance,IReadOnlyList<PoseSample> Samples,IReadOnlyList<Relation> EquippableUpdates,IReadOnlyList<Relation> OwnerUpdates,bool PoseFieldsComplete)
 {
  internal long SpawnMs=>Spawn?.Observation.TimeMs??long.MaxValue;
  internal bool AliveAt(long time)=>Spawn is not null&&time>=SpawnMs&&time<=CoverageEndMs&&(Close is null||time<Close.TimeMs);
  internal int? EquippableAt(long time)=>RelationAt(EquippableUpdates,time);
  internal int? OwnerAt(long time)=>RelationAt(OwnerUpdates,time);
 }
 internal sealed record Link(Actor Projectile,Actor Ground,int EquippableGuid,int? LastOwnerGuid,long TransitionMs);
 readonly Link[] links;
 internal IReadOnlyList<Actor> All {get;}
 internal long DurationMs {get;}
 internal long CoverageEndMs {get;}
 internal string ReplaySha256 {get;}
 internal string MatchSha256 {get;}
 internal int OrphanCount {get;}
 internal int UnresolvedMetadataCount {get;}
 static readonly ReplayCache<DroppedWeaponData> bundled=new();
 internal static bool Available=>ReplayPacks.Active.DroppedWeapons is not null;
 internal static DroppedWeaponData LoadBundled()=>bundled.Get(Load);
 DroppedWeaponData(Actor[] actors,Link[] chain,long duration,long coverage,string replay,string match,int orphans,int unresolved)
 {All=Array.AsReadOnly(actors);links=chain;DurationMs=duration;CoverageEndMs=coverage;ReplaySha256=replay;MatchSha256=match;OrphanCount=orphans;UnresolvedMetadataCount=unresolved;}
 internal static DroppedWeaponData Load(ReplayPack pack)
 {
  ArgumentNullException.ThrowIfNull(pack);
  return pack.DroppedWeapons is { } layer?LoadPinned(layer,pack.ReplaySha256,pack.MatchDataSha256,pack.DurationMs,pack.BuiltIn):new([],[],pack.DurationMs,0,pack.ReplaySha256,pack.MatchDataSha256,0,0);
 }
 static void Need(bool condition,string reason){if(!condition)throw new InvalidDataException("Recorded dropped weapons are inconsistent: "+reason);}
 static int GuidValue(JsonElement value){var guid=value.GetInt32();Need(guid>=0,"nonnegative supported GUID");return guid;}
 static int? NullableGuid(JsonElement value)=>value.ValueKind==JsonValueKind.Null?null:GuidValue(value);
 static double Finite(JsonElement value){var n=value.GetDouble();Need(double.IsFinite(n),"finite pose field");return n;}
 static Point3D? Point(JsonElement value)=>value.ValueKind==JsonValueKind.Null?null:new(Finite(value.GetProperty("x")),Finite(value.GetProperty("y")),Finite(value.GetProperty("z")));
 static Vector3D? Vector(JsonElement value)=>Point(value) is {} p?new(p.X,p.Y,p.Z):null;
 static Rotator? Rotation(JsonElement value)=>value.ValueKind==JsonValueKind.Null?null:new(Finite(value.GetProperty("pitch")),Finite(value.GetProperty("yaw")),Finite(value.GetProperty("roll")));
 static string? Text(JsonElement row,string key)=>row.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
 static Observation Observe(JsonElement row,long duration)
 {
  var time=row.GetProperty("time_ms").GetInt64();var packet=row.GetProperty("packet_id").GetInt32();var index=row.GetProperty("source_index").GetInt64();
  Need(time>=0&&time<=duration&&packet>=0&&index>=0,"source observation clock/packet/order");
  double? seconds=row.TryGetProperty("time_seconds",out var value)&&value.ValueKind==JsonValueKind.Number?Finite(value):null;
  Need(seconds is null||seconds>=0&&Math.Abs(seconds.Value*1000-time)<=.501,"delivery float and millisecond clock agree");return new(time,packet,index,seconds);
 }
 static int? RelationAt(IReadOnlyList<Relation> values,long time)
 {var lo=0;var hi=values.Count;while(lo<hi){var mid=(lo+hi)>>1;if(values[mid].Observation.TimeMs<=time)lo=mid+1;else hi=mid;}return lo>0&&values[lo-1].Guid!=0?values[lo-1].Guid:null;}
 // Player visibility: the recorded former owner of a pickup at time: its own owner relation, else its linked ground actor's owner or the
 // link's last owner; null when none is recorded.
 internal int? DroppedByAt(Actor actor,long time)=>actor.OwnerAt(time)??links.Where(l=>l.Projectile.Id==actor.Id).Select(l=>l.Ground.OwnerAt(time)??l.LastOwnerGuid).FirstOrDefault(g=>g is >0);
 // Owner evidence is not read from a later ground frame. Native hide notifies cover the initial flight; this keeps the gun hidden afterwards.
 internal bool HasObservedDrop(int equippableGuid,int formerOwnerGuid,long deathTimeMs,long timeMs)
 {
  if(equippableGuid<=0||formerOwnerGuid<=0||timeMs<deathTimeMs||timeMs>CoverageEndMs)return false;
  return links.Any(l=>l.EquippableGuid==equippableGuid&&l.Projectile.SpawnMs==deathTimeMs&&l.Projectile.EquippableAt(timeMs)==equippableGuid&&l.Ground.OwnerAt(timeMs)==formerOwnerGuid);
 }
 // A pre-fatal native held-inventory sample independently establishes owner/weapon identity, including drops picked up before landing.
 internal bool HasObservedDropFromHeldInventory(int equippableGuid,int formerOwnerGuid,long deathTimeMs,long timeMs,HeldInventoryProof proof)
 {
  if(equippableGuid<=0||formerOwnerGuid<=0||deathTimeMs<=0||timeMs<deathTimeMs||timeMs>CoverageEndMs||proof.EquippableGuid!=equippableGuid||proof.OwnerGuid!=formerOwnerGuid||proof.SampleTimeMs!=deathTimeMs-1)return false;
  foreach(var actor in All)
  {
   if(actor.Kind!="projectile"||actor.Spawn is not {} spawn||spawn.Observation.TimeMs!=deathTimeMs)continue;
   var identities=actor.EquippableUpdates.Where(r=>r.Guid>0&&r.Observation.TimeMs<=timeMs&&r.Observation.TimeMs>=spawn.Observation.TimeMs&&r.Observation.PacketId>=spawn.Observation.PacketId&&r.Observation.SourceIndex>=spawn.Observation.SourceIndex).Select(r=>r.Guid).Distinct().ToArray();
   if(identities.Length!=1||identities[0]!=equippableGuid)continue;
   var knownOwners=links.Where(l=>l.Projectile.Id==actor.Id).SelectMany(l=>l.Ground.OwnerUpdates).Where(r=>r.Guid>0&&r.Observation.TimeMs<=timeMs).Select(r=>r.Guid).Distinct().ToArray();
   if(knownOwners.Any(owner=>owner!=formerOwnerGuid))continue;
   return true;
  }
  return false;
 }
 internal static DroppedWeaponData LoadPinned(PackLayer layer,string replaySha,string matchSha,long duration,bool builtIn=false)
 {
  Need(layer.Sha256.Length==64&&layer.Sha256.All(Uri.IsHexDigit),"SHA-256 syntax");
  Need(!builtIn||layer.Sha256.Equals(BuiltInDataSha256,StringComparison.OrdinalIgnoreCase),"built-in compiled pin");
  Need(File.Exists(layer.Path),"pinned file exists");var info=new FileInfo(layer.Path);Need(info.Length is >2 and <=(16<<20),"bounded file size");var bytes=File.ReadAllBytes(layer.Path);
  Need(Convert.ToHexString(SHA256.HashData(bytes)).Equals(layer.Sha256,StringComparison.OrdinalIgnoreCase),"SHA-256 pin");
  try
  {
   using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;
   Need(root.GetProperty("schema").GetString()=="mvm-dropped-weapons-1"&&root.GetProperty("source_replay_sha256").GetString()==replaySha&&root.GetProperty("source_match_sha256").GetString()==matchSha,"schema/replay/match identity");
   Need(duration>0&&root.GetProperty("duration_ms").GetInt64()==duration,"duration");var extraction=root.GetProperty("extraction");var coverage=extraction.GetProperty("coverage_end_ms").GetInt64();
   Need(coverage>=0&&coverage<=duration&&extraction.GetProperty("complete").GetBoolean()&&coverage==duration&&extraction.GetProperty("outcome").GetString()=="traversal_completed","complete source coverage");
   var coordinates=root.GetProperty("coordinates");Need(coordinates.GetProperty("spawn_location_scale_to_cm").GetDouble()==1&&coordinates.GetProperty("replicated_movement_location_scale_to_cm").GetDouble()==100&&coordinates.GetProperty("linear_velocity_scale_to_cm_s").GetDouble()==1&&coordinates.GetProperty("movement_location_scale_validated").GetBoolean(),"evidenced source units");
   var rows=root.GetProperty("actors").EnumerateArray().ToArray();Need(rows.Length<=10000&&rows.Length==root.GetProperty("counts").GetProperty("actors").GetInt32()&&rows.Length==layer.Count("actors",rows.Length),"actor count");
   var actors=new List<Actor>(rows.Length);var ids=new HashSet<string>(StringComparer.Ordinal);var totalSamples=0;
   foreach(var row in rows)
   {
    var id=row.GetProperty("id").GetString()!;Need(id.Length is >0 and <256&&ids.Add(id),"unique actor instance identity");var actorGuid=GuidValue(row.GetProperty("actor_guid"));Need(actorGuid>0,"pickup GUID");var kind=row.GetProperty("kind").GetString()!;Need(kind is "ground" or "projectile","pickup kind");
    var actorCoverage=row.GetProperty("coverage_end_ms").GetInt64();Need(actorCoverage==coverage,"actor coverage boundary");
    PoseSample ReadSample(JsonElement sample)
    {
     var observation=Observe(sample,duration);var sourceKind=sample.GetProperty("kind").GetString()!;Need(sourceKind is "spawn" or "replicated_movement","sample kind");
     var scale=sample.GetProperty("location_scale_to_cm").GetDouble();Need(scale==(sourceKind=="spawn"?1:100),"sample unit scale");var raw=Point(sample.GetProperty("location_raw"));var point=Point(sample.GetProperty("location_cm"));
     Need((raw is null)==(point is null),"raw/normalized location availability");if(raw is {} r&&point is {} p)Need(Math.Abs(r.X*scale-p.X)<1e-5&&Math.Abs(r.Y*scale-p.Y)<1e-5&&Math.Abs(r.Z*scale-p.Z)<1e-5,"normalization applied exactly once");
     return new(observation,sourceKind,point,Rotation(sample.GetProperty("rotation_deg")),Vector(sample.GetProperty("linear_velocity_cm_s")),sample.TryGetProperty("angular_velocity",out var av)?Vector(av):null,sample.TryGetProperty("scale",out var sv)?Vector(sv):null);
    }
    var samples=row.GetProperty("samples").EnumerateArray().Select(ReadSample).ToArray();totalSamples+=samples.Length;Need(totalSamples<=1000000&&samples.Zip(samples.Skip(1)).All(p=>p.First.Observation.TimeMs<=p.Second.Observation.TimeMs&&p.First.Observation.SourceIndex<p.Second.Observation.SourceIndex),"bounded ordered source samples");
    PoseSample? spawn=null;var sr=row.GetProperty("spawn");if(sr.ValueKind!=JsonValueKind.Null)
    {
     var observation=Observe(sr,duration);spawn=samples.FirstOrDefault(s=>s.Kind=="spawn"&&s.Observation==observation);Need(spawn is not null&&spawn.UeLocation==Point(sr.GetProperty("location_cm"))&&spawn.Rotation==Rotation(sr.GetProperty("rotation_deg")),"spawn observation and sample agree");
    }
    var cr=row.GetProperty("close");var close=cr.ValueKind==JsonValueKind.Null?null:Observe(cr,duration);Need(close is null||spawn is not null&&close.TimeMs>=spawn.Observation.TimeMs,"recorded close boundary");
    var complete=row.GetProperty("lifecycle_complete").GetBoolean();var censored=row.GetProperty("coverage_censored").GetBoolean();Need(complete==(spawn is not null&&close is not null)&&censored==(close is null),"explicit complete/censored lifecycle");
    Relation[] Relations(string name)
    {
     var values=row.GetProperty(name).EnumerateArray().Select(r=>new Relation(Observe(r,duration),GuidValue(r.GetProperty("guid")))).ToArray();Need(values.Length<=10000&&values.Zip(values.Skip(1)).All(p=>p.First.Observation.TimeMs<=p.Second.Observation.TimeMs&&p.First.Observation.SourceIndex<p.Second.Observation.SourceIndex),"ordered relation observations");return values;
    }
    var appearance=row.GetProperty("appearance");var status=appearance.GetProperty("status").GetString()!;Need(status is "recorded_native_cosmetic_tuple" or "default_class_mesh_exact_cosmetic_unavailable" or "default_class_mesh_recorded_cosmetic_unresolved","cosmetic status");
    var sampleTime=appearance.GetProperty("sample_time_ms").GetInt64();var samplePacket=appearance.GetProperty("sample_packet_id").GetInt32();Need(sampleTime==(spawn?.Observation.TimeMs??row.GetProperty("first_observation").GetProperty("time_ms").GetInt64())&&appearance.GetProperty("sampling_basis").GetString()=="actor_spawn_clock","appearance clock");
    var tuple=appearance.GetProperty("asset_tuple");var key=tuple.ValueKind==JsonValueKind.Null?null:tuple.GetProperty("key").GetString();Need((key is not null)==(status=="recorded_native_cosmetic_tuple"),"explicit tuple availability");
    if(key is not null){Need(key.Length is >0 and <8192,"cosmetic tuple key");foreach(var field in new[]{"skin","level","chroma"})Need(tuple.GetProperty(field).GetString() is {Length:>0 and <2048} path&&path.StartsWith("/Game/",StringComparison.Ordinal),"native cosmetic path");}
    long? observedTime=null;int? observedPacket=null;var ao=appearance.GetProperty("appearance_observation");if(ao.ValueKind!=JsonValueKind.Null){observedTime=ao.GetProperty("time_ms").GetInt64();observedPacket=ao.GetProperty("packet").GetInt32();Need(observedTime<sampleTime||observedTime==sampleTime&&observedPacket<=samplePacket,"no future cosmetic observation");}
    var weapon=Text(row,"weapon_class_path");Need(weapon is null||weapon.Length<2048&&weapon.StartsWith("/Game/",StringComparison.Ordinal),"weapon class path");var poseComplete=row.GetProperty("render_pose_evidence_complete").GetBoolean();
    Need(!poseComplete||spawn?.UeLocation is not null&&spawn.Rotation is not null&&samples.All(s=>s.UeLocation is not null&&s.Rotation is not null)&&(kind=="ground"||samples.Any(s=>s.Kind=="replicated_movement")),"render pose field claim");
    actors.Add(new(id,actorGuid,kind,row.GetProperty("channel").ValueKind==JsonValueKind.Null?null:row.GetProperty("channel").GetInt32(),spawn,close,coverage,complete,censored,weapon,new(status,key,sampleTime,samplePacket,observedTime,observedPacket),Array.AsReadOnly(samples),Array.AsReadOnly(Relations("equippable_updates")),Array.AsReadOnly(Relations("last_owner_updates")),poseComplete));
   }
   var all=actors.ToDictionary(a=>a.Id,StringComparer.Ordinal);var chains=new List<Link>();
   foreach(var c in root.GetProperty("chains").EnumerateArray())
   {
    Need(all.TryGetValue(c.GetProperty("projectile_actor_id").GetString()!,out var projectile)&&all.TryGetValue(c.GetProperty("ground_actor_id").GetString()!,out _),"chain actor identities");var ground=all[c.GetProperty("ground_actor_id").GetString()!];var transition=c.GetProperty("transition_time_ms").GetInt64();var eq=GuidValue(c.GetProperty("equippable_guid"));
    Need(projectile!.Kind=="projectile"&&ground.Kind=="ground"&&projectile.Close?.TimeMs==transition&&ground.SpawnMs==transition&&projectile.EquippableUpdates.Any(r=>r.Guid==eq)&&ground.EquippableUpdates.Any(r=>r.Guid==eq),"exact source chain identity/clock");chains.Add(new(projectile,ground,eq,NullableGuid(c.GetProperty("last_owner_guid")),transition));
   }
   Need(chains.Count==root.GetProperty("counts").GetProperty("chains").GetInt32()&&actors.Sum(a=>a.Samples.Count(s=>s.Kind=="replicated_movement"))==root.GetProperty("counts").GetProperty("movement_samples").GetInt32(),"chain/sample counts");
   return new(actors.ToArray(),chains.ToArray(),duration,coverage,replaySha,matchSha,root.GetProperty("orphans").GetArrayLength(),actors.Sum(a=>rows[actors.IndexOf(a)].GetProperty("unresolved_observations").GetArrayLength()));
  }
  catch(Exception error)when(error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException){throw new InvalidDataException("Recorded dropped weapons are malformed.",error);}
 }
}
