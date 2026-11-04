using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
public sealed record ActorFixtureEntry(string Name,string File,string Sha256,string SourceSha256,string Build,long DurationMs,string ParseStatus,IReadOnlyList<string> UnsupportedFields,int TrackCount,int CharacterTrackCount,int SampleCount,string SourceUrl)
{
 public string Label=>Name+" | "+Build.Replace("++Ares-Core+release-","")+(UnsupportedFields.Count>0?" | movement only / RoundResults warning":" | clean export");
 public override string ToString()=>Label;
}
public static class ActorFixtureCatalog
{
 public const string ParserCommit="68a248da82c5e33f887149f4684bfc1368c5af3c";
 public const string NormalizerSha256="4f7dd37d2d353cb7cf7ec681be2fe646ee50cfc6fa6bef6695125478602ee1a9";
 public const string ExpectedCatalogSha256="0395d7ddacfe41795edfd204f78731087692e0e0145d0363587c44615d14fba4";
 public static string DirectoryPath=>Path.Combine(AppContext.BaseDirectory,"diagnostic-fixtures");
 internal static byte[] ReadVerified(string path,string hash,long maximumBytes)
 {
  using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);if(input.Length<2||input.Length>maximumBytes)throw new InvalidDataException("Diagnostic fixture size is outside supported bounds.");var bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
  if(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()!=hash)throw new InvalidDataException("Diagnostic data changed; it no longer matches the inspected public fixture.");return bytes;
 }
 public static IReadOnlyList<ActorFixtureEntry> Load(string? directory=null)
 {
  directory??=DirectoryPath;using var json=JsonDocument.Parse(ReadVerified(Path.Combine(directory,"catalog.json"),ExpectedCatalogSha256,65536));var root=json.RootElement;
  if(root.GetProperty("schema_version").GetInt32()!=1||root.GetProperty("parser_commit").GetString()!=ParserCommit||root.GetProperty("normalizer_sha256").GetString()!=NormalizerSha256)throw new InvalidDataException("Diagnostic catalog provenance/version is unsupported.");
  var entries=new List<ActorFixtureEntry>();foreach(var value in root.GetProperty("entries").EnumerateArray())
  {
   var name=value.GetProperty("name").GetString()!;var file=value.GetProperty("file").GetString()!;if(file!=Path.GetFileName(file)||file!=name+".json")throw new InvalidDataException("Diagnostic path is not a local fixture filename.");
   entries.Add(new(name,file,value.GetProperty("sha256").GetString()!,value.GetProperty("source_sha256").GetString()!,value.GetProperty("replay_build").GetString()!,value.GetProperty("duration_ms").GetInt64(),value.GetProperty("parse_status").GetString()!,Array.AsReadOnly(value.GetProperty("unsupported_fields").EnumerateArray().Select(v=>v.GetString()!).ToArray()),value.GetProperty("tracks").GetInt32(),value.GetProperty("character_tracks").GetInt32(),value.GetProperty("samples").GetInt32(),value.GetProperty("source_url").GetString()!));
  }return entries.AsReadOnly();
 }
}
public sealed record ActorSample(long TimeMs,uint ServerTick,Point3D PositionCm,double ViewYawDeg,double ViewPitchDeg,int Segment,bool Active,string? ActorClassPath,string? BoundaryBefore);
public sealed record ActorTrack(uint Guid,IReadOnlyList<ActorSample> Samples,bool HasCharacterSamples);
public sealed record ActorPose(Point3D PositionCm,Point3D NativePosition,double ViewYawDeg,double ViewPitchDeg,string Evidence,string ActorClassPath);
public sealed record ActorSeekResult(uint Guid,ActorPose? Pose,string Status);
public sealed class ActorPlayback
{
 static readonly HashSet<string> characterClasses=new(new[]{"Gumshoe","Deadeye","Thorne","Mage","Wraith","Rift","Sequoia","Pandemic"}.Select(name=>"/Game/Characters/"+name+"/"+name+"_PC"),StringComparer.Ordinal);
 public ActorFixtureEntry Fixture {get;}
 public IReadOnlyDictionary<uint,ActorTrack> Tracks {get;}
 public Rect3D NativeBounds {get;}
 ActorPlayback(ActorFixtureEntry fixture,Dictionary<uint,ActorTrack> tracks,Rect3D bounds){Fixture=fixture;Tracks=new ReadOnlyDictionary<uint,ActorTrack>(tracks);NativeBounds=bounds;}
 public static bool IsCharacterClass(string? path)=>path is not null&&characterClasses.Contains(path);
 public static Point3D ToNative(Point3D ueCm)=>new(ueCm.Y,ueCm.X,ueCm.Z);
 public static ActorPlayback Load(string file)
 {
  var directory=Path.GetDirectoryName(Path.GetFullPath(file))!;var fixture=ActorFixtureCatalog.Load(directory).SingleOrDefault(entry=>entry.File==Path.GetFileName(file))??throw new InvalidDataException("This file is not an inspected decoded public fixture. Owned 13.08 playback is unavailable.");
  using var json=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(file,fixture.Sha256,64*1024*1024));var root=json.RootElement;
  if(root.GetProperty("schema_version").GetInt32()!=1||root.GetProperty("synthetic_motion").GetBoolean()||root.GetProperty("parser_commit").GetString()!=ActorFixtureCatalog.ParserCommit||root.GetProperty("normalizer_sha256").GetString()!=ActorFixtureCatalog.NormalizerSha256||root.GetProperty("source_sha256").GetString()!=fixture.SourceSha256||root.GetProperty("replay_build").GetString()!=fixture.Build||root.GetProperty("duration_ms").GetInt64()!=fixture.DurationMs||fixture.DurationMs<1||fixture.DurationMs>86_400_000||root.GetProperty("normalization_policy").GetProperty("max_gap_ms").GetInt32()!=250)throw new InvalidDataException("Diagnostic fixture identity or normalization policy is unsupported.");
  var tracks=new Dictionary<uint,ActorTrack>();var bounds=Rect3D.Empty;var total=0;
  foreach(var track in root.GetProperty("tracks").EnumerateArray())
  {
   var guid=track.GetProperty("guid").GetUInt32();if(guid==0||tracks.Count>=512||tracks.ContainsKey(guid))throw new InvalidDataException("Invalid diagnostic actor GUID.");var samples=new List<ActorSample>();long previous=-1;var previousSegment=-1;
   foreach(var value in track.GetProperty("samples").EnumerateArray())
   {
    if(++total>500000)throw new InvalidDataException("Diagnostic sample budget exceeded.");var time=value.GetProperty("time_ms").GetInt64();var segment=value.GetProperty("segment").GetInt32();var coordinates=value.GetProperty("position_cm").EnumerateArray().Select(v=>v.GetDouble()).ToArray();var yaw=value.GetProperty("view_yaw_deg").GetDouble();var pitch=value.GetProperty("view_pitch_deg").GetDouble();
    if(time<=previous||time>fixture.DurationMs||segment<previousSegment||segment<0||coordinates.Length!=3||coordinates.Any(c=>!double.IsFinite(c)||Math.Abs(c)>1_000_000)||!double.IsFinite(yaw)||!double.IsFinite(pitch))throw new InvalidDataException("Invalid chronological diagnostic sample.");
    var actorClass=value.GetProperty("actor_class_path").GetString();var boundary=value.GetProperty("boundary_before").GetString();var position=new Point3D(coordinates[0],coordinates[1],coordinates[2]);var sample=new ActorSample(time,value.GetProperty("server_tick").GetUInt32(),position,yaw,pitch,segment,value.GetProperty("active").GetBoolean(),actorClass,boundary);samples.Add(sample);previous=time;previousSegment=segment;if(IsCharacterClass(actorClass)&&sample.Active){var b=bounds;b.Union(ToNative(position));bounds=b;}
   }
   if(samples.Count==0)throw new InvalidDataException("Empty diagnostic track.");tracks.Add(guid,new(guid,samples.AsReadOnly(),samples.Any(s=>IsCharacterClass(s.ActorClassPath))));
  }
  if(total!=fixture.SampleCount||tracks.Count!=fixture.TrackCount||tracks.Values.Count(t=>t.HasCharacterSamples)!=fixture.CharacterTrackCount||bounds.IsEmpty)throw new InvalidDataException("Diagnostic sample/class coverage does not match the inspected fixture.");return new(fixture,tracks,bounds);
 }
 ActorPose Pose(ActorSample sample,string evidence)=>new(sample.PositionCm,ToNative(sample.PositionCm),sample.ViewYawDeg,sample.ViewPitchDeg,evidence,sample.ActorClassPath??"Unresolved");
 public ActorSeekResult Seek(uint guid,long time)
 {
  if(time<0||time>Fixture.DurationMs)throw new InvalidDataException("Diagnostic time must stay within the public capture duration.");if(!Tracks.TryGetValue(guid,out var track))return new(guid,null,"Unknown actor");var samples=track.Samples;var low=0;var high=samples.Count;
  while(low<high){var middle=low+(high-low)/2;if(samples[middle].TimeMs<time)low=middle+1;else high=middle;}
  if(low<samples.Count&&samples[low].TimeMs==time){var sample=samples[low];return sample.Active?new(guid,Pose(sample,"observed"),"Observed"):new(guid,null,"Inactive / destroyed");}
  if(low==0)return new(guid,null,"Before observed coverage");if(low==samples.Count)return new(guid,null,"After observed coverage");var a=samples[low-1];var b=samples[low];var gap=b.TimeMs-a.TimeMs;
  if(!a.Active||!b.Active)return new(guid,null,"Inactive / lifecycle boundary");if(a.Segment!=b.Segment||b.ServerTick<=a.ServerTick)return new(guid,null,"Cut / "+(b.BoundaryBefore??"lifecycle or round boundary"));if(gap>250)return new(guid,null,"Missing data interval");
  var weight=(double)(time-a.TimeMs)/gap;double Linear(double first,double second)=>first+(second-first)*weight;double Angle(double first,double second)=>((first+CameraMath.Wrap(second-first)*weight)%360+360)%360;
  var position=new Point3D(Linear(a.PositionCm.X,b.PositionCm.X),Linear(a.PositionCm.Y,b.PositionCm.Y),Linear(a.PositionCm.Z,b.PositionCm.Z));var pose=new ActorPose(position,ToNative(position),Angle(a.ViewYawDeg,b.ViewYawDeg),Angle(a.ViewPitchDeg,b.ViewPitchDeg),"interpolated",a.ActorClassPath??b.ActorClassPath??"Unresolved");return new(guid,pose,"Interpolated estimate");
 }
 public IReadOnlyList<ActorSeekResult> Sample(long time)=>Tracks.Keys.Order().Select(guid=>Seek(guid,time)).ToArray();
}


