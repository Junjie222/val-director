using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Shot times, attack vectors and linked damage points are recorded. Muzzle placement,
// effect lifetimes and the length of a ray without a damage point are presentation estimates.
public sealed class ShotEvents
{
 public const int ExpectedShots=1265,ExpectedImpacts=262;
 public const long MuzzleDurationMs=55,TracerDurationMs=75,ImpactDurationMs=150,KillImpactDurationMs=260,RecoilDurationMs=180;
 // Player-hit presentation is deliberately shorter than the broad source query window.
 // The replay records damage points, not blood particle simulation or a larger kill burst.
 public const long BodyImpactDurationMs=90,BodyKillImpactDurationMs=130,ObjectImpactDurationMs=60;
 public const double InferredRangeCm=5000;
 public const string Evidence="Recorded shot times, firing origins, spread vectors and linked damage points; inferred muzzle, effects and miss-ray length";
 public sealed record Impact(Point3D PointCm,Vector3D Normal,int VictimGuid,int VictimPlayer,string Bone,string Regional,double Damage,bool Killed,bool WallPenetration,double AlongRayCm,double PerpendicularCm);
 public sealed record Shot(long TimeMs,int EffectId,int Shooter,int ShooterGuid,string Weapon,int WeaponGuid,string FireMode,int AmmoAfter,int? BurstIndex,int? TracerOption,
  Point3D OriginCm,double AimYawDeg,double AimPitchDeg,Vector3D Direction,IReadOnlyList<Vector3D> BulletDirections,IReadOnlyList<Impact> Impacts);
 public sealed record BulletPath(int Projectile,Point3D StartCm,Point3D EndCm,Vector3D Direction,bool RecordedEndpoint,IReadOnlyList<Impact> Impacts);
 readonly Shot[] shots;readonly Dictionary<int,Shot[]> players,guids;
 public IReadOnlyList<Shot> All {get;}
 public int ImpactCount {get;}
 static readonly ReplayCache<ShotEvents> bundled=new();
 ShotEvents(Shot[] source)
 {shots=source;All=Array.AsReadOnly(source);ImpactCount=source.Sum(s=>s.Impacts.Count);players=source.GroupBy(s=>s.Shooter).ToDictionary(g=>g.Key,g=>g.ToArray());guids=source.GroupBy(s=>s.ShooterGuid).ToDictionary(g=>g.Key,g=>g.ToArray());}
 public static ShotEvents LoadBundled()=>bundled.Get(p=>p.SourceMap is null?Load(p.MatchDirectory,p):new ShotEvents([]));
 // Player visibility: drops hidden shooters' shots (MatchPlayer indexes); order and every other field unchanged. Hits on hidden bodies stay
 // recorded (a visible shooter's tracer still ends at its recorded damage point); the body-hit renderers skip them (ReplayFrame.HidesPlayer).
 internal ShotEvents Without(IReadOnlySet<int> players)=>players.Count==0?this:new([..shots.Where(s=>!players.Contains(s.Shooter))]);
 public static bool Available=>File.Exists(Path.Combine(MatchData.DataDirectory,"gunfire.json"));
 static void Require(bool ok,string message){if(!ok)throw new InvalidDataException("Recorded gunfire is inconsistent: "+message);}
 public static ShotEvents Load(string directory)=>Load(directory,ReplayPacks.Pearl);
 // Pins and counts follow the replay pack (Pearl: 1265 shots / 262 impacts); shot times are bounded by that replay's duration.
 internal static ShotEvents Load(string directory,ReplayPack pack)
 {
  var expectedShots=pack.Counts.Shots;var expectedImpacts=pack.Counts.Impacts;
  var path=Path.Combine(directory,"gunfire.json");if(!File.Exists(path))throw new InvalidDataException("Recorded gunfire is missing. Restore this build's source-match folder.");
  var bytes=File.ReadAllBytes(path);Require(bytes.Length is >2 and <(16<<20)&&Convert.ToHexString(SHA256.HashData(bytes)).Equals(pack.GunfireSha256,StringComparison.OrdinalIgnoreCase),"pinned gunfire.json SHA-256");
  using var document=JsonDocument.Parse(bytes);var root=document.RootElement;
  Require(root.GetProperty("schema").GetString()=="mvm-gunfire-1"&&root.GetProperty("source_replay_sha256").GetString()==pack.ReplaySha256&&root.GetProperty("count").GetInt32()==expectedShots,"replay identity and count");
  static Point3D Point(JsonElement v)=>new(v[0].GetDouble(),-v[1].GetDouble(),v[2].GetDouble());
  static Vector3D Vector(JsonElement v)=>new(v[0].GetDouble(),-v[1].GetDouble(),v[2].GetDouble());
  static int? OptionalInt(JsonElement v,string name)=>v.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.Number?value.GetInt32():null;
  static bool Finite(Point3D p)=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z);
  static bool Unit(Vector3D v)=>double.IsFinite(v.LengthSquared)&&Math.Abs(v.LengthSquared-1)<.002;
  var result=new List<Shot>(expectedShots);
  foreach(var s in root.GetProperty("events").EnumerateArray())
  {
   var t=s.GetProperty("t_ms").GetInt64();var id=s.GetProperty("effect_id").GetInt32();var player=s.GetProperty("shooter").GetInt32();var guid=s.GetProperty("shooter_guid").GetInt32();var origin=Point(s.GetProperty("origin_cm"));var aim=s.GetProperty("aim_rot_deg");var yaw=aim.GetProperty("yaw").GetDouble();var pitch=aim.GetProperty("pitch").GetDouble();
   var dirs=s.GetProperty("bullet_dirs").EnumerateArray().Select(Vector).ToArray();
   var impacts=s.GetProperty("impacts").EnumerateArray().Select(i=>new Impact(Point(i.GetProperty("point_cm")),Vector(i.GetProperty("normal")),i.GetProperty("victim_guid").GetInt32(),i.GetProperty("victim_player").GetInt32(),i.GetProperty("bone").GetString()!,i.GetProperty("regional").GetString()!,i.GetProperty("damage").GetDouble(),i.GetProperty("killed").GetBoolean(),i.GetProperty("wall_penetration").GetBoolean(),i.GetProperty("along_ray_cm").GetDouble(),i.GetProperty("perp_to_ray_cm").GetDouble())).ToArray();
   Require(t>=0&&t<=pack.DurationMs&&id>0&&player>=0&&player<pack.Counts.Players&&guid>0&&Finite(origin)&&double.IsFinite(yaw)&&double.IsFinite(pitch),"shot identity and firing origin");
   Require(dirs.Length is >=1 and <=32&&dirs.All(Unit)&&dirs.Length==s.GetProperty("num_projectiles").GetInt32(),"recorded projectile vectors");
   Require(impacts.All(i=>Finite(i.PointCm)&&Unit(i.Normal)&&i.VictimPlayer>=-1&&i.VictimPlayer<pack.Counts.Players&&i.Damage>=0&&double.IsFinite(i.Damage)&&i.AlongRayCm>0&&i.PerpendicularCm>=0&&i.PerpendicularCm<=1.01),"linked damage points");
   var yr=yaw*Math.PI/180;var pr=pitch*Math.PI/180;var direction=new Vector3D(Math.Cos(pr)*Math.Cos(yr),-Math.Cos(pr)*Math.Sin(yr),Math.Sin(pr));
   result.Add(new(t,id,player,guid,s.GetProperty("weapon").GetString()!,s.GetProperty("weapon_guid").GetInt32(),s.GetProperty("fire_mode").GetString()!,OptionalInt(s,"ammo_after")??-1,OptionalInt(s,"burst_index"),OptionalInt(s,"tracer_option"),origin,yaw,pitch,direction,Array.AsReadOnly(dirs),Array.AsReadOnly(impacts)));
  }
  var all=result.OrderBy(s=>s.TimeMs).ThenBy(s=>s.EffectId).ToArray();Require(all.Length==expectedShots&&all.Select(s=>s.EffectId).Distinct().Count()==expectedShots&&all.Sum(s=>s.Impacts.Count)==expectedImpacts,$"{expectedShots} unique shots and {expectedImpacts} linked impacts");
  Require(all.GroupBy(s=>s.Shooter).All(g=>g.Select(s=>s.ShooterGuid).Distinct().Count()==1),"stable shooter identities");return new(all);
 }
 static int UpperBound(Shot[] source,long timeMs)
 {var lo=0;var hi=source.Length;while(lo<hi){var mid=lo+(hi-lo)/2;if(source[mid].TimeMs<=timeMs)lo=mid+1;else hi=mid;}return lo;}
 static Shot? Last(Shot[] source,long timeMs,long maximumAgeMs)
 {if(maximumAgeMs<=0)throw new ArgumentOutOfRangeException(nameof(maximumAgeMs));var i=UpperBound(source,timeMs)-1;return i>=0&&timeMs-source[i].TimeMs<maximumAgeMs?source[i]:null;}
 public Shot? LastForPlayer(int player,long timeMs,long maxAgeMs=RecoilDurationMs)=>players.TryGetValue(player,out var source)?Last(source,timeMs,maxAgeMs):null;
 public Shot? LastForGuid(int guid,long timeMs,long maxAgeMs=RecoilDurationMs)=>guids.TryGetValue(guid,out var source)?Last(source,timeMs,maxAgeMs):null;
 public IReadOnlyList<Shot> ForPlayer(int player)=>players.TryGetValue(player,out var source)?Array.AsReadOnly(source):Array.Empty<Shot>();
 public IReadOnlyList<Shot> ForGuid(int guid)=>guids.TryGetValue(guid,out var source)?Array.AsReadOnly(source):Array.Empty<Shot>();
 // The union window is short and has no playback state: seeking backwards, pausing or
 // crossing a sampling gap cannot replay an old shot or keep an effect alive.
 public IReadOnlyList<Shot> ActiveAt(long timeMs,int excludeShooterGuid=-1)
 {
  var end=UpperBound(shots,timeMs);var start=UpperBound(shots,timeMs-KillImpactDurationMs);var result=new List<Shot>(end-start);
  for(var i=start;i<end;i++){var s=shots[i];if(s.ShooterGuid==excludeShooterGuid)continue;var life=s.Impacts.Any(i=>i.Killed&&i.VictimPlayer>=0)?KillImpactDurationMs:s.Impacts.Count>0?ImpactDurationMs:TracerDurationMs;if(timeMs-s.TimeMs<life)result.Add(s);}return result;
 }
 // The server judges a hit where the shooter still saw the body. A body that has been moved away since then (a teleport) takes the splash with
 // it, to the same place on the body, as the game hangs it on the bone. The recorded point stays the end of the tracer.
 internal const double BodyReachCm=150,JumpCm=300;internal const long RewindMs=400;
 internal static Point3D OnBody(Impact impact,long timeMs,Func<int,long,Point3D?> rootAt)
 {
  if(impact.VictimPlayer<0||rootAt(impact.VictimPlayer,timeMs) is not { } now||(now-impact.PointCm).Length<=BodyReachCm)return impact.PointCm;
  for(var back=8L;back<=RewindMs;back+=8)if(rootAt(impact.VictimPlayer,timeMs-back) is { } before&&(before-impact.PointCm).Length<=BodyReachCm&&(now-before).Length>JumpCm)return impact.PointCm+(now-before);
  return impact.PointCm;
 }
 public static double Phase(Shot shot,long timeMs,long durationMs)
 {if(durationMs<=0)throw new ArgumentOutOfRangeException(nameof(durationMs));var age=timeMs-shot.TimeMs;return age>=0&&age<durationMs?(double)age/durationMs:-1;}
 // A bounded presentation recoil envelope; the original camera angles stay authoritative.
 public static double Recoil(Shot shot,long timeMs)
 {var p=Phase(shot,timeMs,RecoilDurationMs);if(p<0)return 0;var attack=Math.Min(1,(timeMs-shot.TimeMs+1)/18.0);return attack*Math.Pow(1-p,2);}
 public static IReadOnlyList<BulletPath> GetPaths(Shot shot,double inferredRangeCm=InferredRangeCm)
 {
  if(!double.IsFinite(inferredRangeCm)||inferredRangeCm<=0)throw new ArgumentOutOfRangeException(nameof(inferredRangeCm));var linked=new List<Impact>[shot.BulletDirections.Count];for(var n=0;n<linked.Length;n++)linked[n]=[];
  foreach(var impact in shot.Impacts)
  {
   var delta=impact.PointCm-shot.OriginCm;var best=-1;var error=double.PositiveInfinity;
   for(var n=0;n<linked.Length;n++){var d=shot.BulletDirections[n];var along=Vector3D.DotProduct(delta,d);if(along<=0)continue;var perp=(delta-d*along).LengthSquared;if(perp<error){best=n;error=perp;}}
   if(best>=0)linked[best].Add(impact);
  }
  return shot.BulletDirections.Select((direction,n)=>
  {
   var impacts=linked[n].OrderBy(i=>i.AlongRayCm).ToArray();var endpoint=impacts.Length>0?impacts[^1].PointCm:shot.OriginCm+direction*inferredRangeCm;
   return new BulletPath(n,shot.OriginCm,endpoint,direction,impacts.Length>0,Array.AsReadOnly(impacts));
  }).ToArray();
 }
}
