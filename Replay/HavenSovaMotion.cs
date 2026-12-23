using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Exact per-replay root observations of ability actors: Sova's drone (with the view pitch its camera needs) and, where the match import wrote
// them, every other moving actor as rows [time_ms,x,y,z,yaw,pitch] in cm and degrees (yaw and pitch may be null: the heading then follows the
// movement). View pitch remains evidence only: the native metadata does not establish that a pawn's body tilts with it.
// Position/yaw interpolate only across gaps <=250 ms; larger gaps cut at the
// next observation. No velocity extrapolation or synthetic samples are stored.
internal static class HavenSovaMotion
{
 internal const string DroneClass="/Game/Characters/Hunter/S0/Ability_E/Drone/Pawn_Hunter_E_Drone";
 internal const long MaximumInterpolationGapMs=250;
 internal const string PovCameraBasis="Recorded possessed-drone root, yaw and view pitch; zero eye-offset reconstruction (native camera-manager offset is not exported); hidden native PawnMesh1P, no held weapon";
 internal const string PovCameraRule="possessed_drone_camera_reconstructed";
 internal sealed record Sample(long TimeMs,Point3D Position,double YawDeg,double? ViewPitchDeg){internal double PitchDeg{get;init;}}
 // Flights = the actors placed by the game's replicated movement (thrown and flying things), whose pitch is their own; the others are creatures.
 internal sealed record Data(IReadOnlyDictionary<int,Sample[]> Tracks){internal IReadOnlyDictionary<int,string> Classes{get;init;}=new Dictionary<int,string>();internal IReadOnlySet<int> Flights{get;init;}=new HashSet<int>();}
 internal const string CompactSchema="mvm-ability-motion-2";
 static readonly ReplayCache<Data> bundled=new();static readonly Data empty=new(new Dictionary<int,Sample[]>());
 internal static string? LoadFailure {get;private set;}
 static Data Load()=>bundled.Get(pack=>
 {
  LoadFailure=null;if(pack.AbilityMotion is not { } layer)return empty;
  try{Need(new FileInfo(layer.Path).Length is >0 and <(64<<20),"file bounds");return Read(File.ReadAllBytes(layer.Path),layer.Sha256,pack.ReplaySha256,pack.DurationMs,layer.Count("tracks"),layer.Count("samples"));}
  catch(Exception error)when(error is IOException or InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException){LoadFailure=error.Message;return empty;}
 });
 static void Need(bool condition,string reason){if(!condition)throw new InvalidDataException("Recorded ability movement is inconsistent: "+reason);}
 internal static Data Read(byte[] bytes,string hash,string replay,long duration,int tracks,int samples)
 {
  Need(bytes.Length is >0 and <(64<<20)&&Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()==hash,"file hash or bounds");
  using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;
  var compact=root.GetProperty("schema").GetString()==CompactSchema;Need((compact||root.GetProperty("schema").GetString()=="mvm-ability-motion-1")&&root.GetProperty("source_replay_sha256").GetString()==replay&&root.GetProperty("duration_ms").GetInt64()==duration,"source replay identity");
  Need(tracks is >0 and <=8192&&samples is >0 and <=2000000,"manifest counts");
  var result=new Dictionary<int,Sample[]>();var classes=new Dictionary<int,string>();var flights=new HashSet<int>();var observed=0;
  foreach(var item in root.GetProperty("tracks").EnumerateArray())
  {
   var guid=item.GetProperty("actor_guid").GetInt32();var kind=item.GetProperty("class_path").GetString()??"";Need(guid>0&&kind.StartsWith("/Game/",StringComparison.Ordinal),"actor identity");var source=NativeVfx.Text(item,"source");Need(!compact||source is "movement" or "replicated_movement","actor source");if(source=="replicated_movement")flights.Add(guid);
   var rows=item.TryGetProperty("samples",out var listed)?listed:item.GetProperty("rows");Need(rows.GetArrayLength() is >0 and <=100000,"track bounds");var values=new List<Sample>();long previous=-1;
   if(rows[0].ValueKind==JsonValueKind.Array)
   {
    var read=rows.EnumerateArray().Select(row=>Row(row,compact)).ToArray();observed+=read.Length;Need(read.All(r=>r.Time<=duration)&&read.Zip(read.Skip(1)).All(x=>x.First.Time<x.Second.Time)&&observed<=2000000&&result.TryAdd(guid,Faced(read)),"sample clock, duplicate actor or sample limit");classes[guid]=kind;continue;
   }
   foreach(var row in rows.EnumerateArray())
   {
    var t=row.GetProperty("time_ms").GetInt64();var location=row.GetProperty("location_source_cm");Need(location.GetArrayLength()==3,"position dimensions");
    var p=new Point3D(location[0].GetDouble(),location[1].GetDouble(),location[2].GetDouble());var yaw=row.GetProperty("rotation_source_deg").GetProperty("yaw").GetDouble();
    double? pitch=row.TryGetProperty("recorded_view_pitch_deg",out var viewPitch)&&viewPitch.ValueKind==JsonValueKind.Number?viewPitch.GetDouble():null;
    Need(t>previous&&t<=duration&&double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z)&&Math.Max(Math.Abs(p.X),Math.Max(Math.Abs(p.Y),Math.Abs(p.Z)))<1e7&&double.IsFinite(yaw)&&(pitch is null||double.IsFinite(pitch.Value)),"sample clock or finite source transform");
    previous=t;values.Add(new(t,p,yaw,pitch));
   }
   observed+=values.Count;Need(observed<=2000000&&result.TryAdd(guid,values.ToArray()),"duplicate actor or sample limit");classes[guid]=kind;
  }
  Need(result.Count==tracks&&observed==samples,"rederived manifest counts");return new(result){Classes=classes,Flights=flights};
 }
 // [time_ms,x,y,z,yaw,pitch]; a missing or null angle is not recorded.
 static (long Time,Point3D At,double? Yaw,double? Pitch) Row(JsonElement row,bool whole)
 {
  var n=row.ValueKind==JsonValueKind.Array?row.GetArrayLength():0;Need(whole?n==6:n is >=4 and <=8,"row layout");double? Angle(int i)=>i<n&&row[i].ValueKind==JsonValueKind.Number?row[i].GetDouble():null;
  var value=(Time:(long)Math.Round(row[0].GetDouble()),At:new Point3D(row[1].GetDouble(),row[2].GetDouble(),row[3].GetDouble()),Yaw:Angle(4),Pitch:Angle(5));
  Need(value.Time>=0&&double.IsFinite(value.At.X)&&double.IsFinite(value.At.Y)&&double.IsFinite(value.At.Z)&&Math.Max(Math.Abs(value.At.X),Math.Max(Math.Abs(value.At.Y),Math.Abs(value.At.Z)))<1e7&&double.IsFinite(value.Yaw??0)&&double.IsFinite(value.Pitch??0),"finite source transform");return value;
 }
 // Where no angle is recorded the actor looks where it goes, keeping its last heading while it stands.
 static Sample[] Faced((long Time,Point3D At,double? Yaw,double? Pitch)[] rows)
 {
  var result=new Sample[rows.Length];double yaw=0,pitch=0;for(var i=0;i<rows.Length;i++)if(rows[i].Yaw is { } first){yaw=first;break;}else if(i>0&&Heading(rows[0].At,rows[i].At) is { } way){(yaw,pitch)=way;break;}
  for(var i=0;i<rows.Length;i++)
  {
   var r=rows[i];if((r.Yaw is null||r.Pitch is null)&&i+1<rows.Length&&Heading(r.At,rows[i+1].At) is { } way){yaw=way.Yaw;pitch=way.Pitch;}yaw=r.Yaw??yaw;var tilt=r.Pitch is { } p?(p%360+540)%360-180:r.Yaw is null?pitch:0;
   result[i]=new(r.Time,r.At,yaw,r.Pitch){PitchDeg=tilt};
  }
  return result;
 }
 static (double Yaw,double Pitch)? Heading(Point3D a,Point3D b){var d=b-a;return d.Length<1?null:(Math.Atan2(d.Y,d.X)*180/Math.PI,Math.Atan2(d.Z,Math.Sqrt(d.X*d.X+d.Y*d.Y))*180/Math.PI);}
 internal static Sample At(Sample[] track,double timeMs)
 {
  if(track.Length==0||!double.IsFinite(timeMs))throw new ArgumentOutOfRangeException(nameof(timeMs));
  if(timeMs<=track[0].TimeMs)return track[0];if(timeMs>=track[^1].TimeMs)return track[^1];
  var low=0;var high=track.Length-1;while(low+1<high){var mid=(low+high)/2;if(track[mid].TimeMs<=timeMs)low=mid;else high=mid;}
  var a=track[low];var b=track[high];if(timeMs==a.TimeMs||b.TimeMs-a.TimeMs>MaximumInterpolationGapMs)return a;
  var weight=Math.Clamp((timeMs-a.TimeMs)/(b.TimeMs-a.TimeMs),0,1);
  static double Angle(double from,double to,double w)=>from+(((to-from)%360+540)%360-180)*w;
  return new((long)Math.Round(timeMs),a.Position+(b.Position-a.Position)*weight,Angle(a.YawDeg,b.YawDeg,weight),a.ViewPitchDeg is { } ap&&b.ViewPitchDeg is { } bp?Angle(ap,bp,weight):a.ViewPitchDeg){PitchDeg=Angle(a.PitchDeg,b.PitchDeg,weight)};
 }
 // Yaw and pitch, as a flying actor points; a pawn (Transform) only turns.
 internal static Matrix3D Aimed(Sample sample)
 {
  var a=sample.YawDeg*Math.PI/180;var b=sample.PitchDeg*Math.PI/180;double c=Math.Cos(a),s=Math.Sin(a),cp=Math.Cos(b),sp=Math.Sin(b);var p=sample.Position;
  return new(cp*c,cp*s,sp,0,-s,c,0,0,-sp*c,-sp*s,cp,0,p.X,p.Y,p.Z,1);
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
  if(ReplayPacks.Active.BuiltIn||Load() is var motion&&motion.Classes.GetValueOrDefault(pawnGuid)!=DroneClass||!motion.Tracks.TryGetValue(pawnGuid,out var track)||timeMs<track[0].TimeMs-250||timeMs>track[^1].TimeMs+250)return null;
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
 internal static Func<double,Matrix3D>? Path(AbilityData.Object actor)=>ReplayPacks.Active.BuiltIn?null:PathIn(Load(),actor);
 // The recorded path of a creature.
 internal static Func<double,Matrix3D>? Path(AbilityData.Object actor,Data data)=>data.Flights.Contains(actor.ActorGuid)?null:PathIn(data,actor);
 static bool Within(AbilityData.Object actor,Sample[] track)=>track[0].TimeMs>=actor.StartMs-250&&track[^1].TimeMs<=actor.EndMsExclusive+250;
 // The recorded positions of something thrown, its spawn in front; null when the replay has none.
 internal static IReadOnlyList<Sample>? Flight(AbilityData.Object actor)=>ReplayPacks.Active.BuiltIn?null:Flight(actor,Load());
 internal static IReadOnlyList<Sample>? Flight(AbilityData.Object actor,Data data)
  =>data.Flights.Contains(actor.ActorGuid)&&data.Classes.GetValueOrDefault(actor.ActorGuid)==actor.ClassPath&&data.Tracks.TryGetValue(actor.ActorGuid,out var track)&&Within(actor,track)?FromSpawn(actor,track):null;
 static Sample[] FromSpawn(AbilityData.Object actor,Sample[] track)=>track[0].TimeMs<=actor.StartMs?track:[new(actor.StartMs,new(actor.LocationCm.X,-actor.LocationCm.Y,actor.LocationCm.Z),actor.YawDeg,actor.PitchDeg){PitchDeg=actor.PitchDeg},..track];
 internal static int RecordedTracks=>ReplayPacks.Active.BuiltIn?0:Load().Tracks.Count;
 // A track moves only the actor it names, of the class it names.
 internal static Func<double,Matrix3D>? PathIn(Data motion,AbilityData.Object actor)
 {
  if(!motion.Tracks.TryGetValue(actor.ActorGuid,out var track)||motion.Classes.GetValueOrDefault(actor.ActorGuid)!=actor.ClassPath)return null;
  // One observation of a flying or placed actor is its spawn, which the ability data already has.
  var pawn=actor.Kind=="ability_pawn";if(!pawn&&track.Length<2)return null;
  if(!Within(actor,track))return null;if(!pawn)track=FromSpawn(actor,track);
  return pawn?seconds=>Transform(At(track,actor.StartMs+seconds*1000)):seconds=>Aimed(At(track,actor.StartMs+seconds*1000));
 }
}
