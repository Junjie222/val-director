using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ValorantMvm;

// The project contains the editable actors. Its unedited .take.json supplies the camera
// used when the editor needs a world frame, independent of edits or deletions to actors.
sealed record SourceTakeBinding(string MapId,string MapCode,string SceneSha256,long StartMs,double InSeconds,double OutSeconds,string? ManifestHint=null)
{
 [JsonIgnore] internal long EndMs=>StartMs+(long)Math.Round((OutSeconds-InSeconds)*1000,MidpointRounding.AwayFromZero);
 [JsonIgnore] internal long DurationMs=>Math.Max(1000,EndMs);
 internal void Validate()
 {
  if(MapId is not {Length:>6 and <=70}||!MapId.StartsWith("local-",StringComparison.Ordinal)||!MapId.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-')
     ||MapCode is not {Length:>0 and <=64}||!MapCode.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_')
     ||SceneSha256 is not {Length:64}||!SceneSha256.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f')
     ||StartMs<0||StartMs>CineProjectStore.MaxTimeMs||!double.IsFinite(InSeconds)||!double.IsFinite(OutSeconds)
     ||InSeconds<0||OutSeconds>180||EndMs<=StartMs||EndMs>CineProjectStore.MaxTimeMs)
   throw new InvalidDataException("Invalid map or clip range in the Source recording reference.");
 }
}

static class SourceTakeSession
{
 const long MaxBytes=32L*1024*1024;
 // Older recordings stored only the public Source id. Preserve the legacy Summit id.
 static string? LegacyCode(string id)=>id switch{
  "local-haven"=>"Triad","local-bind"=>"Duality","local-corrode"=>"Rook","local-lotus"=>"Jam","local-abyss"=>"Plummet",
  "local-infinity"=>"Infinity","local-ascent"=>"Ascent","local-breeze"=>"Foxtrot","local-fracture"=>"Canyon","local-icebox"=>"Port",
  "local-pearl"=>"Pitt","local-split"=>"Bonsai","local-sunset"=>"Juliett","local-district"=>"HURM_Alley","local-kasbah"=>"HURM_Bowl",
  "local-drift"=>"HURM_Helix","local-glitch"=>"HURM_HighTide","local-piazza"=>"HURM_Yard","local-skirmish-a"=>"Skirmish_A",
  "local-skirmish-b"=>"Skirmish_B","local-skirmish-c"=>"Skirmish_C","local-skirmish-d"=>"Skirmish_D","local-skirmish-e"=>"Skirmish_E",
  "local-gauntlet"=>"AbilityDraft","local-basic-training"=>"NPEV2","local-range"=>"RangeV2","local-range-classic"=>"Range",_=>null};
 static IEnumerable<string> Candidates(CineProject project,string projectPath)
 {
  var adjacent=Path.ChangeExtension(Path.GetFullPath(projectPath),".take.json");
  yield return adjacent;
  var hint=project.Demo.PathHint;
  if(!hint.EndsWith(".take.json",StringComparison.OrdinalIgnoreCase))yield break;
  // A project edited from an earlier recording may also have a newer take beside it.
  // Keep the original recording resolvable when the whole project folder moves.
  var beside=Path.Combine(Path.GetDirectoryName(adjacent)!,Path.GetFileName(hint));
  if(!string.Equals(beside,adjacent,StringComparison.OrdinalIgnoreCase))yield return beside;
  if(Path.IsPathFullyQualified(hint)&&!hint.StartsWith(@"\\",StringComparison.Ordinal)&&
     !string.Equals(adjacent,hint,StringComparison.OrdinalIgnoreCase)&&!string.Equals(beside,hint,StringComparison.OrdinalIgnoreCase))yield return hint;
 }
 internal static string Locate(CineProject project,string path)
 {
  foreach(var file in Candidates(project,path))
   if(File.Exists(file)&&new FileInfo(file).Length is >0 and <=MaxBytes&&CineProjectStore.HashFile(file)==project.Demo.Sha256)return file;
  throw new InvalidDataException("The original .take.json is missing or changed. Keep the recorded take beside the Director project.");
 }

 static MapPack FindMap(SourceTakeBinding binding)
 {
  bool Matches(MapPack map)=>!map.Placeholder&&map.Codename==binding.MapCode&&map.SceneSha256==binding.SceneSha256&&File.Exists(map.ScenePath);
  MapPack? ReadCandidate(string manifest)
  {
   try{if(File.Exists(manifest)){var candidate=ReplayPacks.ReadMap(manifest);if(Matches(candidate))return candidate;}}
   catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or FormatException or InvalidOperationException){}
   return null;
  }
  // Check the installed Source library on ordinary Director launches as well as launches from Source.
  var documents=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
  var local=Path.Combine(documents,"Valorant-Source","maps",binding.MapCode,"map-manifest.json");
  if(ReadCandidate(local) is { } installed)return installed;
  // Source also reads Director packs from local checkouts in Documents. This hint allows a
  // direct launch after Source exits. The map loader still verifies the complete GLB hash.
  if(binding.ManifestHint is {Length:>0 and <=1024} hint&&Path.IsPathFullyQualified(hint)&&
    Path.GetFullPath(hint).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(documents))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&
    Path.GetFileName(hint).Equals("map-manifest.json",StringComparison.OrdinalIgnoreCase)&&ReadCandidate(hint) is { } hinted)return hinted;
  var archive=Path.Combine(documents,"Valorant-Source","maps",".previous");
  if(Directory.Exists(archive))
   foreach(var previous in new DirectoryInfo(archive).EnumerateDirectories(binding.MapCode+"-*"))
    if((previous.Attributes&FileAttributes.ReparsePoint)==0&&previous.Name[(binding.MapCode.Length+1)..].All(char.IsAsciiDigit)&&
       ReadCandidate(Path.Combine(previous.FullName,"map-manifest.json")) is { } older)return older;
  return ReplayPacks.Maps.FirstOrDefault(Matches)
    ??throw new InvalidDataException($"The recorded {binding.MapCode} scene ({binding.SceneSha256[..12]}) is missing. Restore its matching map pack.");
 }

 internal static ReplayPack Open(CineProject project,string projectPath)
 {
  var binding=project.Demo.SourceTake??throw new InvalidDataException("Missing Source recording reference.");
  binding.Validate();
  foreach(var file in Candidates(project,projectPath).Where(File.Exists))
  {
   using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
   if(stream.Length is <=0 or >MaxBytes||Convert.ToHexStringLower(SHA256.HashData(stream))!=project.Demo.Sha256)continue;
   stream.Position=0;
   using var document=JsonDocument.Parse(stream,new JsonDocumentOptions{MaxDepth=32});
   var take=document.RootElement;
   if(take.GetProperty("format").GetString()!="valorant-source-replay"||take.GetProperty("version").GetInt32()!=1
      ||take.GetProperty("mapId").GetString()!=binding.MapId
      ||(take.TryGetProperty("sceneSha256",out var pin)?pin.GetString()!=binding.SceneSha256:LegacyCode(binding.MapId)!=binding.MapCode))
    throw new InvalidDataException("The Source recording belongs to a different map or version.");
   var map=FindMap(binding);
   var pack=new ReplayPack{Id=project.Demo.Sha256,Title="Valorant-Source recording",ReplaySha256=project.Demo.Sha256,ReplayBytes=stream.Length,
    Build="Valorant-Source",DurationMs=binding.DurationMs,MapCodename=map.Codename,MapName=map.Name,ReplayPath=file,BuiltIn=false,SourceMap=map,
    MatchDirectory=Path.Combine(AppContext.BaseDirectory,"source-take",project.Demo.Sha256),MatchDataSha256="",GunfireSha256="",TracksSha256="",ManifestSha256="",
    Counts=new(1,1,0,0,0,0,0,0,new Dictionary<string,int>())};
   var runner=project.SceneObjects?.FirstOrDefault(o=>o.Kind=="actor"&&o.Actor is {IsBot:not true})?.Actor?.Agent;
   pack.SourceMatch=MatchData.FromSourceTake(pack,binding,take,runner);
   pack.MapProps=RecordedMapProps.Read(binding,take,map);
   return pack;
  }
  throw new InvalidDataException("The .take.json is missing or its contents no longer match this recording's SHA-256.");
 }
}

public sealed partial class MatchData
{
 // A single hidden camera source supplies the editor's world lookup. Bodies, equipment,
 // fire, deaths and POV action timing are drawn once, by the normal captured-actor system.
 internal static MatchData FromSourceTake(ReplayPack pack,SourceTakeBinding binding,JsonElement take,string? exportedAgent)
 {
  int rate=take.GetProperty("tickRate").GetInt32();
  var frames=take.GetProperty("frames");
  if(rate is <1 or >256||frames.ValueKind!=JsonValueKind.Array||frames.GetArrayLength() is <2 or >46081||
     binding.OutSeconds>(frames.GetArrayLength()-1d)/rate+1e-9)throw new InvalidDataException("The Source clip is outside its recording.");
  var first=Math.Max(0,(int)Math.Floor(binding.InSeconds*rate));
  var last=Math.Min(frames.GetArrayLength()-1,(int)Math.Ceiling(binding.OutSeconds*rate));
  var rows=new List<(int Time,CameraPose Camera,bool Crouched,bool Teleport)>(last-first+2);
  static double Value(JsonElement frame,string key)
  {
   var v=frame.GetProperty(key).GetDouble();
   if(!double.IsFinite(v)||Math.Abs(v)>10000)throw new InvalidDataException("Invalid camera coordinates in the Source take.");
   return v;
  }
  // Enumerate once. Indexing JsonElement arrays repeatedly is quadratic on long recordings.
  var relevant=frames.EnumerateArray().Skip(first).Take(last-first+1).Select(f=>
  {
   bool crouch=f.TryGetProperty("crouched",out var c)&&c.ValueKind==JsonValueKind.True;
   var y=Value(f,"y");
   var eye=f.TryGetProperty("eyeY",out _)?Value(f,"eyeY"):y+(crouch?1.02:1.62);
   return (Camera:new CameraPose(Value(f,"x")*100,-Value(f,"z")*100,eye*100,
    CameraMath.Wrap(-Value(f,"yaw")*180/Math.PI),Math.Clamp(Value(f,"pitch")*180/Math.PI,-89,89),0,103),Root:y*100,Crouched:crouch,
    Teleport:f.TryGetProperty("teleport",out var teleport)&&teleport.ValueKind==JsonValueKind.True);
  }).ToArray();
  var roots=new List<double>(relevant.Length+2);
  void Add(double tick,int time)
  {
   var offset=Math.Clamp(tick-first,0,relevant.Length-1d);
   var a=(int)Math.Floor(offset);var b=Math.Min(a+1,relevant.Length-1);var mix=offset-a;
   var atSourceTick=mix==0;
   if(relevant[b].Teleport)mix=0;
   double L(double x,double y)=>x+(y-x)*mix;
   var p=relevant[a].Camera;var q=relevant[b].Camera;
   var camera=new CameraPose(L(p.X,q.X),L(p.Y,q.Y),L(p.Z,q.Z),CameraMath.Wrap(p.Yaw+CameraMath.Wrap(q.Yaw-p.Yaw)*mix),L(p.Pitch,q.Pitch),0,103);
   if(rows.Count>0&&rows[^1].Time==time){rows.RemoveAt(rows.Count-1);roots.RemoveAt(roots.Count-1);}
   rows.Add((time,camera,relevant[a].Crouched,atSourceTick&&relevant[a].Teleport));roots.Add(L(relevant[a].Root,relevant[b].Root));
  }
  Add(binding.InSeconds*rate,(int)binding.StartMs);
  for(var tick=first+1;tick<last;tick++)
   Add(tick,(int)(binding.StartMs+Math.Round((tick/(double)rate-binding.InSeconds)*1000,MidpointRounding.AwayFromZero)));
  Add(binding.OutSeconds*rate,(int)binding.EndMs);
  static int Fixed(double cm)=>checked((int)Math.Round(cm*100));
  static ushort Angle(double degrees)=>unchecked((ushort)(int)Math.Round(CameraMath.Wrap(degrees)*65536/360));
  var times=rows.Select(r=>r.Time).ToArray();
  var track=new Track(times,new uint[times.Length],rows.Select(r=>Fixed(r.Camera.X)).ToArray(),rows.Select(r=>Fixed(-r.Camera.Y)).ToArray(),
   roots.Select(Fixed).ToArray(),rows.Select(r=>Angle(r.Camera.Yaw-90)).ToArray(),rows.Select(r=>Angle(r.Camera.Pitch)).ToArray(),rows.Select(r=>(byte)(r.Teleport?4:0)).ToArray());
  var flags=rows.Select((r,i)=>(r,i)).Where(x=>x.i==0||x.r.Crouched!=rows[x.i-1].Crouched).Select(x=>x.r).ToArray();
  var bands=new List<PovBand>();
  if(binding.StartMs>0)bands.Add(new(0,binding.StartMs-1,PovKind.None));
  bands.Add(new(binding.StartMs,binding.EndMs,PovKind.CameraOnly));
  if(binding.EndMs<pack.DurationMs)bands.Add(new(binding.EndMs+1,pack.DurationMs,PovKind.None));
  var data=new PlayerData{Track=track,Alive=[(binding.StartMs,binding.EndMs)],Bands=[..bands],CrouchT=flags.Select(r=>(long)r.Time).ToArray(),
   CrouchV=flags.Select(r=>r.Crouched).ToArray(),EquipT=[],EquipName=[],Shots=[],Possession=[],SourceEyeZ=rows.Select(r=>r.Camera.Z).ToArray()};
  var agent=take.TryGetProperty("agentCode",out var code)?code.GetString():exportedAgent;
  var cameraPlayer=new MatchPlayer(0,1,1,agent??"",agent??"",false,'?',false,true,0,"Source camera");
  return new MatchData(pack,[data],0,103,pack.DurationMs,[cameraPlayer],[new MatchRound(1,0,pack.DurationMs)],[],[],[],[]);
 }
}
