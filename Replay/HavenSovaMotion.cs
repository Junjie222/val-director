using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Exact per-replay drone root observations. View pitch remains evidence only:
// the native metadata does not establish that the drone body tilts with it.
// Position/yaw interpolate only across gaps <=250 ms; larger gaps cut at the
// next observation. No velocity extrapolation or synthetic samples are stored.
internal static class HavenSovaMotion
{
 internal const string DroneClass="/Game/Characters/Hunter/S0/Ability_E/Drone/Pawn_Hunter_E_Drone";
 internal const long MaximumInterpolationGapMs=250;
 internal const string PovCameraBasis="Recorded possessed-drone root, yaw and view pitch; zero eye-offset reconstruction (native camera-manager offset is not exported); hidden native PawnMesh1P, no held weapon";
 internal const string PovCameraRule="possessed_drone_camera_reconstructed";
 internal sealed record Sample(long TimeMs,Point3D Position,double YawDeg,double? ViewPitchDeg);
 // Flights holds the actors placed by ReplicatedMovement (projectiles), whose pitch is the body's own; every other track is a creature.
 internal sealed record Data(IReadOnlyDictionary<int,Sample[]> Tracks,IReadOnlyDictionary<int,string> Classes,IReadOnlySet<int> Flights);
 internal const string CompactSchema="mvm-ability-motion-2";
 const int MaximumBytes=32<<20,MaximumTracks=4096,MaximumSamples=1_000_000;
 static readonly ReplayCache<Data> bundled=new();static readonly Data empty=new(new Dictionary<int,Sample[]>(),new Dictionary<int,string>(),new HashSet<int>());
 internal static string? LoadFailure {get;private set;}
 static Data Load()=>bundled.Get(pack=>
 {
  LoadFailure=null;if(pack.AbilityMotion is not { } layer)return empty;
  try{Need(new FileInfo(layer.Path).Length is >0 and <MaximumBytes,"file bounds");return Read(File.ReadAllBytes(layer.Path),layer.Sha256,pack.ReplaySha256,pack.DurationMs,layer.Count("tracks"),layer.Count("samples"));}
  catch(Exception error)when(error is IOException or InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException){LoadFailure=error.Message;return empty;}
 });
 static void Need(bool condition,string reason){if(!condition)throw new InvalidDataException("Recorded drone motion is inconsistent: "+reason);}
 internal static Data Read(byte[] bytes,string hash,string replay,long duration,int tracks,int samples)
 {
  Need(bytes.Length is >0 and <MaximumBytes&&Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()==hash,"file hash or bounds");
  using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;
  var compact=root.GetProperty("schema").GetString()==CompactSchema;Need((compact||root.GetProperty("schema").GetString()=="mvm-ability-motion-1")&&root.GetProperty("source_replay_sha256").GetString()==replay&&root.GetProperty("duration_ms").GetInt64()==duration,"source replay identity");
  if(compact)return ReadCompact(root,duration,tracks,samples);
  Need(bytes.Length<(8<<20)&&tracks is >0 and <=64&&samples is >0 and <=200000,"manifest counts");
  var result=new Dictionary<int,Sample[]>();var observed=0;
  foreach(var item in root.GetProperty("tracks").EnumerateArray())
  {
   var guid=item.GetProperty("actor_guid").GetInt32();Need(guid>0&&item.GetProperty("class_path").GetString()==DroneClass,"actor identity");
   var rows=item.GetProperty("samples");Need(rows.GetArrayLength() is >0 and <=10000,"track bounds");var values=new List<Sample>();long previous=-1;
   foreach(var row in rows.EnumerateArray())
   {
    var t=row.GetProperty("time_ms").GetInt64();var location=row.GetProperty("location_source_cm");Need(location.GetArrayLength()==3,"position dimensions");
    var p=new Point3D(location[0].GetDouble(),location[1].GetDouble(),location[2].GetDouble());var yaw=row.GetProperty("rotation_source_deg").GetProperty("yaw").GetDouble();
    double? pitch=row.TryGetProperty("recorded_view_pitch_deg",out var viewPitch)&&viewPitch.ValueKind==JsonValueKind.Number?viewPitch.GetDouble():null;
    Need(t>previous&&t<=duration&&double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z)&&Math.Max(Math.Abs(p.X),Math.Max(Math.Abs(p.Y),Math.Abs(p.Z)))<1e7&&double.IsFinite(yaw)&&(pitch is null||double.IsFinite(pitch.Value)),"sample clock or finite source transform");
    previous=t;values.Add(new(t,p,yaw,pitch));
   }
   observed+=values.Count;Need(observed<=200000&&result.TryAdd(guid,values.ToArray()),"duplicate actor or sample limit");
  }
  Need(result.Count==tracks&&observed==samples,"rederived manifest counts");return new(result,result.Keys.ToDictionary(x=>x,_=>DroneClass),new HashSet<int>());
 }
 // Every recorded creature and projectile of a replay: rows are [time_ms, x, y, z, yaw, pitch] in centimetres and degrees. A resting actor
 // keeps only the first and last row of its rest, so a gap over 250 ms holds the earlier row, as At does.
 static Data ReadCompact(JsonElement root,long duration,int tracks,int samples)
 {
  Need(tracks is >0 and <=MaximumTracks&&samples is >0 and <=MaximumSamples,"manifest counts");
  var result=new Dictionary<int,Sample[]>();var classes=new Dictionary<int,string>();var flights=new HashSet<int>();var observed=0;
  foreach(var item in root.GetProperty("tracks").EnumerateArray())
  {
   var guid=item.GetProperty("actor_guid").GetInt32();var path=item.GetProperty("class_path").GetString();var source=item.GetProperty("source").GetString();
   Need(guid>0&&path is {Length:>6 and <2048}&&path.StartsWith("/Game/",StringComparison.Ordinal)&&source is "movement" or "replicated_movement","actor identity");
   var rows=item.GetProperty("rows");Need(rows.GetArrayLength() is >0 and <=MaximumSamples,"track bounds");var values=new Sample[rows.GetArrayLength()];long previous=-1;var i=0;
   foreach(var row in rows.EnumerateArray())
   {
    Need(row.GetArrayLength()==6,"row dimensions");var t=row[0].GetInt64();var p=new Point3D(row[1].GetDouble(),row[2].GetDouble(),row[3].GetDouble());var yaw=row[4].GetDouble();var pitch=row[5].GetDouble();
    Need(t>previous&&t<=duration&&Math.Max(Math.Abs(p.X),Math.Max(Math.Abs(p.Y),Math.Abs(p.Z)))<1e7&&double.IsFinite(yaw)&&double.IsFinite(pitch),"sample clock or finite source transform");
    previous=t;values[i++]=new(t,p,yaw,pitch);
   }
   observed+=values.Length;Need(observed<=MaximumSamples&&result.TryAdd(guid,values),"duplicate actor or sample limit");classes[guid]=path!;if(source=="replicated_movement")flights.Add(guid);
  }
  Need(result.Count==tracks&&observed==samples,"rederived manifest counts");return new(result,classes,flights);
 }
 internal static Sample At(Sample[] track,double timeMs)
 {
  if(track.Length==0||!double.IsFinite(timeMs))throw new ArgumentOutOfRangeException(nameof(timeMs));
  if(timeMs<=track[0].TimeMs)return track[0];if(timeMs>=track[^1].TimeMs)return track[^1];
  var low=0;var high=track.Length-1;while(low+1<high){var mid=(low+high)/2;if(track[mid].TimeMs<=timeMs)low=mid;else high=mid;}
  var a=track[low];var b=track[high];if(timeMs==a.TimeMs||b.TimeMs-a.TimeMs>MaximumInterpolationGapMs)return a;
  var weight=Math.Clamp((timeMs-a.TimeMs)/(b.TimeMs-a.TimeMs),0,1);
  static double Angle(double from,double to,double w)=>from+(((to-from)%360+540)%360-180)*w;
  return new((long)Math.Round(timeMs),a.Position+(b.Position-a.Position)*weight,Angle(a.YawDeg,b.YawDeg,weight),a.ViewPitchDeg is { } ap&&b.ViewPitchDeg is { } bp?Angle(ap,bp,weight):a.ViewPitchDeg);
 }
 internal static Matrix3D Transform(Sample sample)
 {
  var angle=sample.YawDeg*Math.PI/180;var c=Math.Cos(angle);var s=Math.Sin(angle);var p=sample.Position;
  return new(c,s,0,0,-s,c,0,0,0,0,1,0,p.X,p.Y,p.Z,1);
 }
 internal static CameraPose Camera(Sample sample,double fov)
 {
  if(!double.IsFinite(fov)||fov<=0||fov>=180||sample.ViewPitchDeg is not { } pitch)throw new ArgumentOutOfRangeException(nameof(fov));
  static double Wrap(double degrees)=>((degrees+180)%360+360)%360-180;
  return new(sample.Position.X,-sample.Position.Y,sample.Position.Z,Wrap(90+sample.YawDeg),Wrap(pitch),0,fov);
 }
 internal static CameraPose? CameraAt(int pawnGuid,long timeMs,double fov)
 {
  // Only the drone's own camera rule is known; another possessed creature keeps the player's view.
  if(ReplayPacks.Active.BuiltIn||Load() is var data&&data.Classes.GetValueOrDefault(pawnGuid)!=DroneClass||!data.Tracks.TryGetValue(pawnGuid,out var track)||timeMs<track[0].TimeMs-250||timeMs>track[^1].TimeMs+250)return null;
  var sample=At(track,timeMs);return sample.ViewPitchDeg is null?null:Camera(sample,fov);
 }
 // Called only for the selected Player view after the caller resolves the exact
 // current match.PossessedPawnAt. The source player/character and inventory are
 // retained; the renderer gets a distinct presentation rule and no viewmodel.
 internal static ReplayFrame Present(ReplayFrame frame,int? possessedPawnGuid,double? fov=null)
 {
  if(frame.Pov==PovKind.None||possessedPawnGuid is not { } pawn)return frame;
  return WithPovCamera(frame,pawn,CameraAt(pawn,frame.TimeMs,fov??frame.Camera.Fov));
 }
 // Pure adapter for source-only regression fixtures. Production calls this only
 // with a camera returned by the replay-scoped, class-qualified CameraAt above.
 internal static ReplayFrame WithPovCamera(ReplayFrame frame,int? possessedPawnGuid,CameraPose? camera)
 {
  if(frame.Pov==PovKind.None||possessedPawnGuid is not >0||camera is not { } view)return frame;
  var shown=frame with{Camera=view,RecordedPovCamera=view,AimCamera=view,FirstPersonWeapon=false,Pov=PovKind.CameraOnly,
   Reconstructed=true,AnimationRule=PovCameraRule,AnimationConfidence="recorded_drone_motion_reconstructed_eye",MotionEvidence=PovCameraBasis};
  return shown==frame?frame:shown;
 }
 internal static bool IsDronePov(ReplayFrame frame)=>frame.Pov!=PovKind.None&&frame.AnimationRule==PovCameraRule&&!frame.FirstPersonWeapon;
 // The caller supplies current recorded possession, not a cached visual guess.
 // This omits only the viewed drone's world shell/particles; all body/free-camera
 // views and all other drones retain their existing world presentation.
 internal static bool HideOwnDrone(ReplayFrame frame,AbilityData.Object actor,int? currentPossessedPawnGuid)
  =>IsDronePov(frame)&&actor.ActorGuid>0&&currentPossessedPawnGuid==actor.ActorGuid&&actor.Kind=="ability_pawn"&&actor.ClassPath==DroneClass;
 // A creature's recorded path (seconds from its spawn). Its view pitch is not a tilt of the body, so only the yaw turns it.
 internal static Func<double,Matrix3D>? Path(AbilityData.Object actor)=>ReplayPacks.Active.BuiltIn||actor.Kind!="ability_pawn"?null:Path(actor,Load());
 internal static Func<double,Matrix3D>? Path(AbilityData.Object actor,Data data)
 {
  if(data.Flights.Contains(actor.ActorGuid)||data.Classes.GetValueOrDefault(actor.ActorGuid)!=actor.ClassPath||!data.Tracks.TryGetValue(actor.ActorGuid,out var track)||!Within(actor,track))return null;
  return seconds=>Transform(At(track,actor.StartMs+seconds*1000));
 }
 static bool Within(AbilityData.Object actor,Sample[] track)=>track[0].TimeMs>=actor.StartMs-250&&track[^1].TimeMs<=actor.EndMsExclusive+250;
 // A projectile's (or thrown object's) recorded positions after its spawn, with the spawn itself in front; null when the replay has none.
 // Rows come when the game sent them: over a gap of more than 250 ms the caller may bend its own arc through these points.
 internal static IReadOnlyList<Sample>? Flight(AbilityData.Object actor)=>ReplayPacks.Active.BuiltIn?null:Flight(actor,Load());
 internal static IReadOnlyList<Sample>? Flight(AbilityData.Object actor,Data data)
 {
  if(!data.Flights.Contains(actor.ActorGuid)||data.Classes.GetValueOrDefault(actor.ActorGuid)!=actor.ClassPath||!data.Tracks.TryGetValue(actor.ActorGuid,out var track)||!Within(actor,track))return null;
  return track[0].TimeMs<=actor.StartMs?track:[new(actor.StartMs,new(actor.LocationCm.X,-actor.LocationCm.Y,actor.LocationCm.Z),actor.YawDeg,actor.PitchDeg),..track];
 }
}
