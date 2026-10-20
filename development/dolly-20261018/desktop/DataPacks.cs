using System.Text.Json;
namespace ValorantMvm;
// Per-replay, per-map and agent data packs (multi-replay pass). The first owned replay (Pearl / Pitt) is BUILT IN: its pins, counts and
// folders are exactly the constants the loaders always used, so a Pearl session reads the same files and runs the same checks. Every
// other replay, map or agent set is a folder with a manifest written by development/dolly-20261018/tools/replaykit (replays, agents,
// placeholder maps) or tools/mapkit (maps), found under <app>/packs or under a root listed in MVM_DATA_ROOTS (';'-separated):
//   replay-manifest.json  mvm-replay-pack-1   identity, map codename, recording player, conventions, per-layer SHA-256 pins and counts
//   map-manifest.json     mvm-map-pack-1      scene GLB pin and leaf count, optional lighting/material layers (absent = flat shading)
//   agents-manifest.json  mvm-agent-pack-1    extra 3P bodies / 1P arms in the bundled manifest formats (never replaces a bundled agent)
// A pack's files must stay inside its folder and are hash-checked by the loader that reads them. Counts in a manifest are derived by the
// stager from the same files; loaders re-derive them and refuse on mismatch (a consistency check, not independent evidence). Optional
// layers a pack does not hold are switched off with the manifest's reason (fail-soft); the match layer is always required.
sealed record PackLayer(string Path,string Sha256,JsonElement Counts)
{internal int Count(string name,int fallback=-1)=>Counts.ValueKind==JsonValueKind.Object&&Counts.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Number?v.GetInt32():fallback;}
sealed record ReplayCounts(int Players,int Rounds,int Kills,int SelfKills,int TrackSamples,int WeaponWindows,int Shots,int Impacts,IReadOnlyDictionary<string,int> Events)
{internal int EventCount(string kind)=>Events.TryGetValue(kind,out var n)?n:0;}
sealed class ReplayPack
{
 internal required string Id {get;init;}internal required string Title {get;init;}internal required string ReplaySha256 {get;init;}internal required long ReplayBytes {get;init;}
 internal required string Build {get;init;}internal required long DurationMs {get;init;}internal required string MapCodename {get;init;}internal required string MapName {get;init;}
 internal required string ReplayPath {get;init;}internal required bool BuiltIn {get;init;}internal string? Root {get;init;}
 internal int? RecordingGuid {get;init;}internal string RecordingBasis {get;init;}="";internal double? EyeOffsetCm {get;init;}internal double? PovFov {get;init;}internal string ConventionBasis {get;init;}="";
 internal required string MatchDirectory {get;init;}internal required string MatchDataSha256 {get;init;}internal required string TracksSha256 {get;init;}internal required string GunfireSha256 {get;init;}internal required string ManifestSha256 {get;init;}
 internal required ReplayCounts Counts {get;init;}
 internal PackLayer? Abilities {get;init;}internal PackLayer? Cosmetics {get;init;}internal PackLayer? WeaponState {get;init;}internal PackLayer? Inspections {get;init;}internal PackLayer? MovementState {get;init;}internal PackLayer? Muzzle {get;init;}
 internal IReadOnlyDictionary<string,string> Absent {get;init;}=new Dictionary<string,string>();
 // Only the built-in replay has the owned first-person clip (16 validated weapon windows, POV viewmodel layers).
 internal bool HasFirstPersonClip=>BuiltIn;
 internal string AbsentReason(string layer)=>Absent.TryGetValue(layer,out var r)?r:"not staged for this replay";
 public override string ToString()=>$"{MapName} · {Id}";
}
sealed class MapPack
{
 internal required string Codename {get;init;}internal required string Name {get;init;}internal required bool BuiltIn {get;init;}internal required bool Placeholder {get;init;}
 internal required string ScenePath {get;init;}internal required string SceneSha256 {get;init;}internal int? Leaves {get;init;}internal string? Root {get;init;}internal string Note {get;init;}="";
 internal JsonElement Layers {get;init;}
 // Built-in Pitt: every recovered lighting/material layer (sun, shadows, MRA, normals, alpha, textures, fog, IBL, lightmaps, volume,
 // tracer lamps and emissive). Any other map: none yet (its loaders are routed off and the scene renders flat, base colour only).
 internal bool HasSourceLighting=>BuiltIn;
 internal string Describe=>Placeholder?$"{Name} ({Codename}) · placeholder footprint, map not built yet":BuiltIn?$"{Name} ({Codename}) · partial B Site":$"{Name} ({Codename})";
}
sealed record AgentPack(string Root,IReadOnlyList<JsonElement> Players,IReadOnlyList<JsonElement> Pov)
{internal IEnumerable<string> PlayerCodes=>Players.Select(p=>p.GetProperty("code").GetString()!);internal IEnumerable<string> PovCodes=>Pov.Select(p=>p.GetProperty("code").GetString()!);}
// Replay-scoped cache: a value loaded for one replay is never served while another replay is active.
sealed class ReplayCache<T> where T:class
{
 readonly object gate=new();ReplayPack? pack;T? value;
 internal T Get(Func<ReplayPack,T> load){lock(gate){var p=ReplayPacks.Active;if(value is null||!ReferenceEquals(pack,p)){var v=load(p);value=v;pack=p;}return value;}}
}
static class ReplayPacks
{
 static readonly object gate=new();static ReplayPack? active;static List<ReplayPack>? discovered;static List<MapPack>? maps;static List<AgentPack>? agents;static readonly List<string> errors=[];
 // The first owned replay with its existing app folders and pins.
 internal static ReplayPack Pearl {get;}=new()
 {
  Id="a7d26c1e",Title="Owned replay · build 13.08",ReplaySha256=ReplayClip.ExpectedReplaySha256,ReplayBytes=31084418,Build="++Ares-Core+release-13.08",DurationMs=MatchData.ExpectedDurationMs,
  MapCodename="Pitt",MapName="Pearl",ReplayPath=Path.Combine(ReplayClip.DataDirectory,"owned.vrf"),BuiltIn=true,RecordingGuid=MatchData.RecordingCharacterGuid,RecordingBasis="owned first-person clip actor",
  MatchDirectory=Path.Combine(AppContext.BaseDirectory,"source-match"),MatchDataSha256=MatchData.MatchDataSha256,TracksSha256=MatchData.TracksSha256,GunfireSha256=MatchData.GunfireSha256,ManifestSha256=MatchData.ManifestSha256,
  Counts=new(10,9,70,0,MatchData.ExpectedTrackSamples,16,ShotEvents.ExpectedShots,ShotEvents.ExpectedImpacts,new Dictionary<string,int>{["Kill"]=70,["Death"]=70,["RoundStart"]=9}),
  Abilities=new(Path.Combine(AppContext.BaseDirectory,"source-abilities","ability-data.json"),AbilityData.DataSha256,default),
  Cosmetics=new(Path.Combine(AppContext.BaseDirectory,"source-cosmetics","cosmetic-data.json"),CosmeticData.DataSha256,default),
  WeaponState=new(Path.Combine(AppContext.BaseDirectory,"source-weapon-state","weapon-state-data.json"),RecordedWeaponState.DataSha256,default),
  Inspections=new(Path.Combine(AppContext.BaseDirectory,"source-weapon-state",RecordedInspections.FileName),RecordedInspections.DataSha256,default),
  MovementState=new(Path.Combine(AppContext.BaseDirectory,"source-movement-state","movement-state-data.json"),RecordedMovementState.DataSha256,default),
  Muzzle=new(Path.Combine(AppContext.BaseDirectory,"source-effects","native-muzzle-profiles.json"),NativeMuzzleProfiles.DataSha256,default)
 };
 internal static MapPack Pitt {get;}=new(){Codename="Pitt",Name="Pearl",BuiltIn=true,Placeholder=false,ScenePath=Path.Combine(ReplayClip.DataDirectory,"B Site Replay Slice.glb"),SceneSha256=ReplayClip.ExpectedSceneSha256,Leaves=9271};
 // The replay every replay-scoped loader reads. Pearl unless a session opened another replay.
 internal static ReplayPack Active{get{lock(gate)return active??Pearl;}}
 // Selecting another replay rebinds the presentation selectors to its data; re-selecting the active replay changes nothing.
 internal static void Activate(ReplayPack pack)
 {
  lock(gate){if(ReferenceEquals(active??Pearl,pack))return;active=pack;}
  PresentationBindings.Reset();PresentationBindings.Configure();
 }
 internal static IReadOnlyList<string> DiscoveryErrors{get{Discover();lock(gate)return errors.ToArray();}}
 internal static IReadOnlyList<ReplayPack> All{get{Discover();lock(gate)return [Pearl,..discovered!];}}
 internal static IReadOnlyList<MapPack> Maps{get{Discover();lock(gate)return [Pitt,..maps!];}}
 internal static IReadOnlyList<AgentPack> Agents{get{Discover();lock(gate)return agents!.ToArray();}}
 internal static ReplayPack? ForSha(string sha256)=>All.FirstOrDefault(p=>string.Equals(p.ReplaySha256,sha256,StringComparison.OrdinalIgnoreCase));
 // A real map pack wins over a placeholder of the same codename; the newest manifest wins among equals.
 internal static MapPack? MapFor(string codename)=>Maps.Where(m=>string.Equals(m.Codename,codename,StringComparison.OrdinalIgnoreCase)).OrderBy(m=>m.Placeholder).FirstOrDefault();
 internal static MapPack? MapForScene(string sceneSha256)=>Maps.FirstOrDefault(m=>m.SceneSha256==sceneSha256);
 internal static MapPack? MapFor(ReplayPack pack)=>pack.BuiltIn?Pitt:MapFor(pack.MapCodename);
 internal static void Rediscover(){lock(gate){discovered=null;maps=null;agents=null;errors.Clear();}}
 internal static IEnumerable<string> Roots()
 {
  var roots=new List<string>{Path.Combine(AppContext.BaseDirectory,"packs")};
  if(Environment.GetEnvironmentVariable("MVM_DATA_ROOTS") is { Length: >0 } extra)roots.AddRange(extra.Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries));
  return roots.Where(Directory.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase);
 }
 static void Discover()
 {
  lock(gate)
  {
   if(discovered is not null)return;var replays=new List<ReplayPack>();var mapList=new List<MapPack>();var agentList=new List<AgentPack>();
   var options=new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=6,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.System};
   foreach(var root in Roots())
   {
    foreach(var file in Directory.EnumerateFiles(root,"replay-manifest.json",options).Order(StringComparer.OrdinalIgnoreCase))
    {try{var p=ReadReplay(file);if(p.ReplaySha256==Pearl.ReplaySha256||replays.Any(x=>x.ReplaySha256==p.ReplaySha256))throw new InvalidDataException("duplicate replay pack");replays.Add(p);}catch(Exception e)when(e is InvalidDataException or JsonException or IOException or KeyNotFoundException or InvalidOperationException or FormatException){errors.Add(file+": "+e.Message);}}
    foreach(var file in Directory.EnumerateFiles(root,"map-manifest.json",options).Order(StringComparer.OrdinalIgnoreCase))
    {try{var m=ReadMap(file);if(m.SceneSha256==Pitt.SceneSha256||mapList.Any(x=>x.SceneSha256==m.SceneSha256))throw new InvalidDataException("duplicate map scene");mapList.Add(m);}catch(Exception e)when(e is InvalidDataException or JsonException or IOException or KeyNotFoundException or InvalidOperationException or FormatException){errors.Add(file+": "+e.Message);}}
    foreach(var file in Directory.EnumerateFiles(root,"agents-manifest.json",options).Order(StringComparer.OrdinalIgnoreCase))
    {try{agentList.Add(ReadAgents(file));}catch(Exception e)when(e is InvalidDataException or JsonException or IOException or KeyNotFoundException or InvalidOperationException or FormatException){errors.Add(file+": "+e.Message);}}
   }
   discovered=replays;maps=mapList;agents=agentList;
  }
 }
 // A pack-relative file: no rooted path, no escape from the pack folder.
 internal static string Inside(string root,string relative)
 {
  if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative))throw new InvalidDataException("Pack file path refused: "+relative);
  var full=Path.GetFullPath(Path.Combine(root,relative));if(!full.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Pack file escapes its folder: "+relative);
  return full;
 }
 static string Hex(JsonElement e){var s=e.GetString()??"";if(s.Length!=64||!s.All(Uri.IsHexDigit))throw new InvalidDataException("Pack SHA-256 is malformed.");return s.ToLowerInvariant();}
 static JsonElement Parse(string file){var bytes=File.ReadAllBytes(file);if(bytes.Length>4<<20)throw new InvalidDataException("Pack manifest is too large.");using var doc=JsonDocument.Parse(bytes);return doc.RootElement.Clone();}
 static ReplayPack ReadReplay(string file)
 {
  var root=Path.GetDirectoryName(Path.GetFullPath(file))!;var m=Parse(file);if(m.GetProperty("schema").GetString()!="mvm-replay-pack-1")throw new InvalidDataException("unsupported replay pack schema");
  var layers=m.GetProperty("layers");var match=layers.GetProperty("match");
  string Pin(string name,out string sha){var f=match.GetProperty(name);sha=Hex(f.GetProperty("sha256"));var path=Inside(root,f.GetProperty("file").GetString()!);if(Path.GetFileName(path)!=name)throw new InvalidDataException("match layer file name changed");return path;}
  var data=Pin("match-data.json",out var dataSha);Pin("player-tracks.bin",out var tracksSha);Pin("gunfire.json",out var gunSha);Pin("manifest.json",out var manSha);
  PackLayer? Layer(string name)=>layers.TryGetProperty(name,out var l)&&l.ValueKind==JsonValueKind.Object?new(Inside(root,l.GetProperty("file").GetString()!),Hex(l.GetProperty("sha256")),l.TryGetProperty("counts",out var c)?c.Clone():default):null;
  var c=m.GetProperty("counts");var ev=c.GetProperty("events").EnumerateObject().ToDictionary(e=>e.Name,e=>e.Value.GetInt32(),StringComparer.Ordinal);
  var rec=m.GetProperty("recording_player");var conv=m.TryGetProperty("conventions",out var cv)&&cv.ValueKind==JsonValueKind.Object?cv:default;
  var replay=m.GetProperty("replay");var map=m.GetProperty("map");
  var absent=m.TryGetProperty("absent_layers",out var a)&&a.ValueKind==JsonValueKind.Object?a.EnumerateObject().ToDictionary(x=>x.Name,x=>x.Value.GetString()??"",StringComparer.Ordinal):new Dictionary<string,string>();
  var sha=Hex(m.GetProperty("replay_sha256"));if(Hex(replay.GetProperty("sha256"))!=sha)throw new InvalidDataException("replay copy pin differs from the replay identity");
  var duration=m.GetProperty("duration_ms").GetInt64();if(duration is <1000 or >24L*3600*1000)throw new InvalidDataException("replay duration out of range");
  return new()
  {
   Id=m.GetProperty("id").GetString()!,Title=m.TryGetProperty("title",out var t)&&t.GetString() is { Length: >0 } title?title:"Owned replay",ReplaySha256=sha,ReplayBytes=m.GetProperty("replay_bytes").GetInt64(),Build=m.GetProperty("build").GetString()??"",
   DurationMs=duration,MapCodename=map.GetProperty("codename").GetString()!,MapName=map.GetProperty("name").GetString()!,ReplayPath=Inside(root,replay.GetProperty("file").GetString()!),BuiltIn=false,Root=root,
   RecordingGuid=rec.GetProperty("character_guid").ValueKind==JsonValueKind.Number?rec.GetProperty("character_guid").GetInt32():null,RecordingBasis=rec.TryGetProperty("basis",out var b)?b.GetString()??"":"",
   EyeOffsetCm=conv.ValueKind==JsonValueKind.Object&&conv.GetProperty("eye_offset_cm").ValueKind==JsonValueKind.Number?conv.GetProperty("eye_offset_cm").GetDouble():null,
   PovFov=conv.ValueKind==JsonValueKind.Object&&conv.GetProperty("pov_horizontal_fov").ValueKind==JsonValueKind.Number?conv.GetProperty("pov_horizontal_fov").GetDouble():null,
   ConventionBasis=conv.ValueKind==JsonValueKind.Object&&conv.TryGetProperty("basis",out var cb)?cb.GetString()??"":"",
   MatchDirectory=Path.GetDirectoryName(data)!,MatchDataSha256=dataSha,TracksSha256=tracksSha,GunfireSha256=gunSha,ManifestSha256=manSha,
   Counts=new(c.GetProperty("players").GetInt32(),c.GetProperty("rounds").GetInt32(),c.GetProperty("kills").GetInt32(),c.GetProperty("self_kills").GetInt32(),c.GetProperty("track_samples").GetInt32(),c.GetProperty("weapon_windows").GetInt32(),c.GetProperty("shots").GetInt32(),c.GetProperty("impacts").GetInt32(),ev),
   Abilities=Layer("abilities"),Cosmetics=Layer("cosmetics"),WeaponState=Layer("weapon_state"),Inspections=Layer("inspections"),MovementState=Layer("movement_state"),Muzzle=Layer("muzzle"),Absent=absent
  };
 }
 static MapPack ReadMap(string file)
 {
  var root=Path.GetDirectoryName(Path.GetFullPath(file))!;var m=Parse(file);if(m.GetProperty("schema").GetString()!="mvm-map-pack-1")throw new InvalidDataException("unsupported map pack schema");
  var scene=m.GetProperty("scene");
  return new(){Codename=m.GetProperty("codename").GetString()!,Name=m.GetProperty("name").GetString()!,BuiltIn=false,Placeholder=m.TryGetProperty("placeholder",out var p)&&p.GetBoolean(),
   ScenePath=Inside(root,scene.GetProperty("file").GetString()!),SceneSha256=Hex(scene.GetProperty("sha256")),Leaves=scene.TryGetProperty("leaves",out var l)&&l.ValueKind==JsonValueKind.Number?l.GetInt32():null,Root=root,
   Note=m.TryGetProperty("note",out var n)?n.GetString()??"":"",Layers=m.TryGetProperty("layers",out var y)?y.Clone():default};
 }
 static AgentPack ReadAgents(string file)
 {
  var root=Path.GetDirectoryName(Path.GetFullPath(file))!;var m=Parse(file);if(m.GetProperty("schema").GetString()!="mvm-agent-pack-1")throw new InvalidDataException("unsupported agent pack schema");
  var players=m.GetProperty("players").EnumerateArray().Select(x=>x.Clone()).ToArray();var pov=m.GetProperty("pov").EnumerateArray().Select(x=>x.Clone()).ToArray();
  foreach(var e in players)foreach(var k in new[]{"rig","appearance","skeleton"}){Inside(root,e.GetProperty(k).GetProperty("file").GetString()!);Hex(e.GetProperty(k).GetProperty("sha256"));}
  foreach(var e in pov){Inside(root,e.GetProperty("rig").GetProperty("file").GetString()!);foreach(var mat in e.GetProperty("materials").EnumerateArray())Inside(root,mat.GetProperty("base_color").GetProperty("file").GetString()!);}
  return new(root,players,pov);
 }
}
