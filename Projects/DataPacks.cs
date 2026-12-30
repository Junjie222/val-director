using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;
// Per-replay, per-map and agent data packs. The first replay (Pearl / Pitt) is BUILT IN: its pins, counts and
// folders are exactly the constants the loaders always used, so a Pearl session reads the same files and runs the same checks. Every
// other replay, map or agent set is a folder with a manifest written by the preparation tools (replays, agents,
// placeholder maps and maps; not published yet), found under <app>/packs or under a root listed in MVM_DATA_ROOTS (';'-separated):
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
sealed record PreparedMapPin(string NativePackage,string ManifestSha256,string? ManifestPath=null);
sealed class ReplayPack
{
 internal MapPack? SourceMap {get;init;}
 internal MatchData? SourceMatch {get;set;}
 internal RecordedMapProps? MapProps {get;set;}internal string? MapPropsNote {get;set;}
 internal required string Id {get;init;}internal required string Title {get;init;}internal required string ReplaySha256 {get;init;}internal required long ReplayBytes {get;init;}
 internal required string Build {get;init;}internal required long DurationMs {get;init;}internal required string MapCodename {get;init;}internal required string MapName {get;init;}
 internal PreparedMapPin? MapPin {get;init;}
 internal ReplayStandIns? StandIns {get;init;}internal bool VersionTested {get;init;}=true;
 internal PreparedAgentSelection? AgentSelection {get;init;}
 internal string? CachedManifestSha256 {get;init;}
 internal string? ToolVersion {get;init;}
 internal required string ReplayPath {get;init;}internal required bool BuiltIn {get;init;}internal string? Root {get;init;}
 internal int? RecordingGuid {get;init;}internal string RecordingBasis {get;init;}="";internal double? EyeOffsetCm {get;init;}internal double? PovFov {get;init;}internal string ConventionBasis {get;init;}="";
 internal required string MatchDirectory {get;init;}internal required string MatchDataSha256 {get;init;}internal required string TracksSha256 {get;init;}internal required string GunfireSha256 {get;init;}internal required string ManifestSha256 {get;init;}
 internal required ReplayCounts Counts {get;init;}
 internal PackLayer? Abilities {get;init;}internal PackLayer? Cosmetics {get;init;}internal PackLayer? WeaponState {get;init;}internal PackLayer? Inspections {get;init;}internal PackLayer? MovementState {get;init;}internal PackLayer? MovementSounds {get;init;}internal PackLayer? Muzzle {get;init;}internal PackLayer? Deaths {get;init;}internal PackLayer? DroppedWeapons {get;init;}internal PackLayer? NativeAudio {get;init;}
 internal PackLayer? RecordedEffects {get;init;}internal PackLayer? AbilityPresentation {get;init;}internal PackLayer? AbilityMotion {get;init;}
 internal PackLayer? Spike {get;init;}internal PackLayer? Blinds {get;init;}internal PackLayer? WorldEffects {get;init;}internal PackLayer? MapObjects {get;init;}internal PackLayer? VoiceLines {get;init;}
 internal IReadOnlyDictionary<string,string> Absent {get;init;}=new Dictionary<string,string>();
 // Only the built-in replay has the owned first-person clip (16 validated weapon windows, POV viewmodel layers).
 internal bool HasFirstPersonClip=>BuiltIn;
 // Game versions whose real replays went through the whole preparation (the list in tools/replaykit/prepare_match.py). Asked when a pack is read, so a
 // match prepared before its version was tested is not called untested for ever.
 static readonly string[] TestedVersions=["12.08","12.10","12.11","13.00","13.01","13.08","13.09","13.11"];
 internal static bool IsTested(string build)=>TestedVersions.Any(v=>build=="++Ares-Core+release-"+v);
 internal string AbsentReason(string layer)=>Absent.TryGetValue(layer,out var r)?r:"not staged for this replay";
 public override string ToString()=>$"{MapName} · {Id}";
}
// What the preparation could not find on this PC: the match's own flat map, and agents without assets for its game version.
sealed record ReplayStandIns(MapPack? FlatMap,IReadOnlyList<string> Agents);
sealed class MapPack
{
 internal required string Codename {get;init;}internal required string Name {get;init;}internal required bool BuiltIn {get;init;}internal required bool Placeholder {get;init;}
 internal required string ScenePath {get;init;}internal required string SceneSha256 {get;init;}internal int? Leaves {get;init;}internal string? Root {get;init;}internal string Note {get;init;}="";
 internal string? ManifestSha256 {get;init;}internal string? ManifestPath {get;init;}internal JsonElement NativeCompatibility {get;init;}
 // Native-cm box (min x,y,z, max x,y,z) outside which a recorded position has no map around it (e.g. an ultimate arena). Pitt: the measured box;
 // a pack: "play_area" {min_cm, max_cm} (make_map_pack.py derives it from the scene bounds plus 10 m); none (placeholder) = no off-map claim.
 internal double[]? PlayArea {get;init;}
 // Importer triangle cap for this scene (GltfScene.DefaultTriangleCap unless the manifest's scene.triangle_cap raises it, at most 8 M).
 internal int TriangleCap {get;init;}=GltfScene.DefaultTriangleCap;
 internal IReadOnlyList<MapFarVista> FarVistas {get;init;}=[];
 // Map layers (mvm-map-pack-1 "layers"): each is {file, sha256, ...spec} with the file inside the pack, in the same format as the built-in
 // Pitt file of that layer; "sun" holds two parts, {sun:{file,sha256,outer}, sky:{file,sha256}}. Layers: sun, fog (outer), ibl (face),
 // lightmaps, volume, mra (count), normals (count), alpha (count), textures (count), colour (count), alpha_textures (count), lamps,
 // emissive, sky_dome (two parts {mesh, texture} plus emissive_linear; see SourceSkyDome). A map without a layer renders without it (no sun = flat base colour, no lamps/emissive in the tracer); the built-in Pitt
 // table below names exactly the app folders and pins its loaders always used.
 internal JsonElement Layers {get;init;}
 internal sealed record LayerFile(string Path,string Sha256,JsonElement Spec)
 {internal int Count(int fallback)=>Int("count",fallback);internal int Int(string key,int fallback)=>Spec.TryGetProperty(key,out var c)&&c.ValueKind==JsonValueKind.Number?c.GetInt32():fallback;internal string? Text(string key)=>Spec.TryGetProperty(key,out var t)&&t.ValueKind==JsonValueKind.String?t.GetString():null;internal string Folder=>System.IO.Path.GetDirectoryName(Path)!;}
 internal LayerFile? Layer(string name,string? part=null)
 {
  if(Layers.ValueKind!=JsonValueKind.Object||!Layers.TryGetProperty(name,out var l)||l.ValueKind!=JsonValueKind.Object)return null;
  if(part is not null&&(!l.TryGetProperty(part,out l)||l.ValueKind!=JsonValueKind.Object))return null;
  if(!l.TryGetProperty("file",out var f)||f.GetString() is not { Length: >0 } file||!l.TryGetProperty("sha256",out var s)||s.GetString() is not { Length: 64 } sha)return null;
  return new(ReplayPacks.Inside(Root??AppContext.BaseDirectory,file),sha.ToLowerInvariant(),l);
 }
 readonly Dictionary<string,bool> present=new(StringComparer.Ordinal);
 internal bool Has(string name)
 {
  lock(present)if(present.TryGetValue(name,out var known))return known;
  var has=name=="sun"?Layer("sun","sun") is not null&&Layer("sun","sky") is not null:name=="sky_dome"?Layer(name,"mesh") is not null&&Layer(name,"texture") is not null:Layer(name) is not null;lock(present)present[name]=has;return has;
 }
 internal bool HasSourceLighting=>Has("sun");
 internal static JsonElement PittLayers()=>JsonSerializer.SerializeToElement(new Dictionary<string,object>
 {
  ["sun"]=new{sun=new{file="source-lighting/Pitt_Lighting-Sun-LightComponent0.json",sha256=SourceLighting.SunSha256,outer="DirectionalLight'Pitt_Lighting:PersistentLevel.Sun'"},sky=new{file="source-lighting/Pitt_Lighting-SkyLightComponent0.json",sha256=SourceLighting.SkySha256}},
  ["fog"]=new{file="source-fog/Pitt_Lighting-HeightFogComponent0.json",sha256=SourceFog.FogSha256,outer="ExponentialHeightFog'Pitt_Lighting:PersistentLevel.ExponentialHeightFog4'"},
  ["ibl"]=new{file="source-ibl/PittHDR_new-PittHDR_new-mip0.bin",sha256=SourceIbl.CubemapSha256,face=SourceIbl.Face},
  ["lightmaps"]=new{file="source-lightmaps/lightmap-bindings.json",sha256=SourceLightmaps.BindingsSha256},
  ["volume"]=new{file="source-volume/volume-samples.bin",sha256=GpuWorldRenderer.VolumeSha256},
  ["mra"]=new{file="source-mra/source-mra-bindings.json",sha256=SourceMraBindings.ManifestSha256,count=353},
  ["normals"]=new{file="source-normals/source-normal-bindings.json",sha256=SourceNormalBindings.ManifestSha256,count=7},
  ["alpha"]=new{file="source-alpha/source-alpha-bindings.json",sha256=SourceAlphaBindings.ManifestSha256,count=82,additional=new{file="source-alpha/source-alpha-additional-bindings.json",sha256=SourceAlphaBindings.AdditionalManifestSha256,count=4}},
  ["textures"]=new{file="source-textures/source-texture-bindings.json",sha256=SourceTextureBindings.ManifestSha256,count=284},
  ["colour"]=new{file="source-colour/source-colour-bindings.json",sha256=SourceTextureBindings.ColourManifestSha256,count=455},
  ["alpha_textures"]=new{file="source-alpha-textures/source-alpha-texture-bindings.json",sha256=SourceTextureBindings.AlphaTextureManifestSha256,count=88},
  ["lamps"]=new{file="source-lights/pitt-lights.bin",sha256=GpuWorldRenderer.LampsSha256},
  ["emissive"]=new{file="source-emissive/emissive.json",sha256=GpuWorldRenderer.EmissiveSha256}
 });
 // A flat map made from the match's own player paths. It can be opened; other placeholders cannot.
 internal bool Flat {get;init;}
 internal string Describe=>Flat?Name+" · flat map":Placeholder?$"{Name} · placeholder footprint, map not built yet":Name;
}
sealed record AgentPack(string Root,IReadOnlyList<JsonElement> Players,IReadOnlyList<JsonElement> Pov,string[]? ReplayBuilds=null)
{internal IEnumerable<string> PlayerCodes=>Players.Select(p=>p.GetProperty("code").GetString()!);internal IEnumerable<string> PovCodes=>Pov.Select(p=>p.GetProperty("code").GetString()!);}
// Replay-scoped cache: a value loaded for one replay is never served while another replay is active.
sealed class ReplayCache<T> where T:class
{
 readonly object gate=new();ReplayPack? pack;T? value;
 internal T Get(Func<ReplayPack,T> load)
 {
  while(true)
  {
   lock(gate)
   {
    var (selected,version)=ReplayPacks.ActiveSelection;
    if(value is { } cached&&ReferenceEquals(pack,selected))return cached;
    var loaded=load(selected);
    // Nested loaders may have read the active replay again during the load.
    if(ReplayPacks.ActiveSelection.Version!=version)continue;
    value=loaded;pack=selected;return loaded;
   }
  }
 }
 internal T GetFor(ReplayPack p,Func<ReplayPack,T> load){lock(gate)return GetLocked(p,load);}
 T GetLocked(ReplayPack p,Func<ReplayPack,T> load)
 {if(value is null||!ReferenceEquals(pack,p)){var v=load(p);value=v;pack=p;}return value;}
}
static class ReplayPacks
{
 static readonly object gate=new();static ReplayPack? active;static long activationVersion;static List<ReplayPack>? discovered;static List<MapPack>? maps;static List<AgentPack>? agents;static readonly List<string> errors=[];
 static readonly object installedGate=new();
 readonly record struct InstalledStamp(string Path,long Length,long Modified,long Created);
 sealed record InstalledSnapshot(string AppRoot,InstalledStamp[] Manifests,InstalledStamp[] Inputs,bool Retry);
 static InstalledSnapshot? installedSnapshot;
 static readonly Dictionary<string,string?> pittReceiptPins=new(StringComparer.OrdinalIgnoreCase);
 // The first owned replay with its existing app folders and pins.
 internal static ReplayPack Pearl {get;}=new()
 {
  Id="a7d26c1e",Title="Owned replay · build 13.08",ReplaySha256=ReplayClip.ExpectedReplaySha256,ReplayBytes=31084418,Build="++Ares-Core+release-13.08",DurationMs=MatchData.ExpectedDurationMs,
  MapCodename="Pitt",MapName="Pearl",ReplayPath=Path.Combine(ReplayClip.DataDirectory,"owned.vrf"),BuiltIn=true,RecordingGuid=MatchData.RecordingCharacterGuid,RecordingBasis="owned first-person clip actor",
  MatchDirectory=Path.Combine(AppContext.BaseDirectory,"source-match"),MatchDataSha256=MatchData.MatchDataSha256,TracksSha256=MatchData.TracksSha256,GunfireSha256=MatchData.GunfireSha256,ManifestSha256=MatchData.ManifestSha256,
  Deaths=new(Path.Combine(AppContext.BaseDirectory,"source-deaths","death-data.json"),NativeDeathData.BuiltInDataSha256,default),
  DroppedWeapons=new(Path.Combine(AppContext.BaseDirectory,"source-dropped-weapons","dropped-weapons.json"),DroppedWeaponData.BuiltInDataSha256,default),
  NativeAudio=File.Exists(Path.Combine(AppContext.BaseDirectory,"source-native-audio","pearl","session.json"))?new(Path.Combine(AppContext.BaseDirectory,"source-native-audio","pearl","session.json"),"274a11bb64a804eebf668d290a555c8da55cfbac1f22cb91c1c3a1f3ec5b9b50",JsonSerializer.SerializeToElement(new{captured=701,playable=700,unresolved=1})):null,
  Counts=new(10,9,70,0,MatchData.ExpectedTrackSamples,16,ShotEvents.ExpectedShots,ShotEvents.ExpectedImpacts,new Dictionary<string,int>{["Kill"]=70,["Death"]=70,["RoundStart"]=9}),
  Abilities=new(Path.Combine(AppContext.BaseDirectory,"source-abilities","ability-data.json"),AbilityData.DataSha256,default),
  Cosmetics=new(Path.Combine(AppContext.BaseDirectory,"source-cosmetics","cosmetic-data.json"),CosmeticData.DataSha256,default),
  WeaponState=new(Path.Combine(AppContext.BaseDirectory,"source-weapon-state","weapon-state-data.json"),RecordedWeaponState.DataSha256,default),
  Inspections=new(Path.Combine(AppContext.BaseDirectory,"source-weapon-state",RecordedInspections.FileName),RecordedInspections.DataSha256,default),
  MovementState=new(Path.Combine(AppContext.BaseDirectory,"source-movement-state","movement-state-data.json"),RecordedMovementState.DataSha256,default),
  Muzzle=new(Path.Combine(AppContext.BaseDirectory,"source-effects","native-muzzle-profiles.json"),NativeMuzzleProfiles.DataSha256,default)
 };
 internal static MapPack Pitt {get;}=new(){Codename="Pitt",Name="Pearl",BuiltIn=true,Placeholder=false,PlayArea=[-10000,-16000,-9000,21000,16000,11000],ScenePath=Path.Combine(ReplayClip.DataDirectory,"B Site Replay Slice.glb"),SceneSha256=ReplayClip.ExpectedSceneSha256,Leaves=9271,Root=AppContext.BaseDirectory,Layers=MapPack.PittLayers()};
 // The replay every replay-scoped loader reads. Pearl unless a session opened another replay.
 internal static ReplayPack Active{get{lock(gate)return active??Pearl;}}
 internal static (ReplayPack Pack,long Version) ActiveSelection{get{lock(gate)return (active??Pearl,activationVersion);}}
 // Selecting another replay rebinds the presentation selectors. Reopening also retries unavailable recorded effects.
 internal static void Activate(ReplayPack pack)
 {
  bool changed;lock(gate){changed=!ReferenceEquals(active??Pearl,pack);active=pack;if(changed)activationVersion++;}
  NativeVfxScene.RediscoverRecordedWorld(retryOnly:!changed);
  if(changed)PresentationBindings.Reset();PresentationBindings.Configure();
 }
 internal static IReadOnlyList<string> DiscoveryErrors{get{lock(gate){Discover();return errors.ToArray();}}}
 internal static IReadOnlyList<ReplayPack> All{get{lock(gate){Discover();return [Pearl,..discovered!.Where(p=>p.CachedManifestSha256 is not { } pin||AutomaticReplayImport.IsCurrentRunAcceptedSha(p.ReplaySha256,pin))];}}}
 static IReadOnlyList<MapPack> MapLocations{get{lock(gate){Discover();return [Pitt,..maps!];}}}
 internal static IReadOnlyList<MapPack> Maps=>MapLocations.DistinctBy(m=>m.ManifestSha256).ToArray();
 internal static IReadOnlyList<AgentPack> Agents{get{lock(gate){Discover();return agents!.ToArray();}}}
 internal static IEnumerable<AgentPack> AgentsForBuild(string build)=>
  (Active.MapPin is null?Agents:PreparedAgents()).Where(pack=>pack.ReplayBuilds is null||pack.ReplayBuilds.Contains(build,StringComparer.Ordinal))
   .OrderBy(pack=>pack.ReplayBuilds is null);
 static IReadOnlyList<AgentPack> PreparedAgents()
 {
  var packs=new List<AgentPack>();
  foreach(var file in AutomaticReplayInventory.AgentManifests(AppContext.BaseDirectory))
  {
   try
   {
    var (document,_)=AutomaticReplayInventory.ReadAgentManifest(file);
    using(document)packs.Add(ReadAgents(document.RootElement,Path.GetDirectoryName(file)!));
   }
   catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
   {/* Use the same valid manifest set as automatic preparation. */}
  }
  return packs;
 }
 // A copy without the built-in match prepares that replay like any other.
 internal static ReplayPack? ForSha(string sha256)=>All.FirstOrDefault(p=>string.Equals(p.ReplaySha256,sha256,StringComparison.OrdinalIgnoreCase)&&(!p.BuiltIn||File.Exists(p.ReplayPath)));
 // A real map pack wins over a placeholder of the same codename; among equals the built-in map, then the first found (path order).
 internal static MapPack? MapFor(string codename)=>Maps.Where(m=>string.Equals(m.Codename,codename,StringComparison.OrdinalIgnoreCase)).OrderBy(m=>m.Placeholder).FirstOrDefault();
 // Standalone scene loads retain layers for a unique scene, or for a single matching pack path.
 // Identical geometry in different packs cannot identify which layers a copied scene should use.
 internal static MapPack? MapForScene(string sceneSha256,string? scenePath=null)
 {
  var matches=MapLocations.Where(m=>m.SceneSha256==sceneSha256).ToArray();
  if(matches.Length==1)return matches[0];
  if(matches.Length==0)return null;
  if(scenePath is not null)
  {
   var path=Path.GetFullPath(scenePath);
   var atPath=matches.Where(m=>string.Equals(m.ScenePath,path,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
   if(atPath.Length==1)return atPath[0];
  }
  return matches.All(m=>m.ManifestSha256==matches[0].ManifestSha256)?matches[0]:null;
 }
 internal static MapPack? MapFor(ReplayPack pack)
 {
  if(pack.SourceMap is not null)return pack.SourceMap;
  if(pack.BuiltIn)return Pitt;
  // Without a map prepared for its version, a match uses the same map from another version, then its own flat map.
  if(pack.StandIns?.FlatMap is { } flat)
   return Maps.Where(m=>!m.Placeholder&&string.Equals(m.Codename,pack.MapCodename,StringComparison.OrdinalIgnoreCase)&&File.Exists(m.ScenePath))
    .OrderByDescending(m=>MapSupports(m,pack.Build)).ThenBy(m=>m.BuiltIn).FirstOrDefault()??flat;
  if(pack.MapPin is not { } pin)
  {
   return Maps.Where(m=>string.Equals(m.Codename,pack.MapCodename,StringComparison.OrdinalIgnoreCase)&&
    (m.NativeCompatibility.ValueKind==JsonValueKind.Undefined||SupportsMap(m.NativeCompatibility,$"/Game/Maps/{m.Codename}/{m.Codename}",pack.Build)))
    .OrderBy(m=>m.Placeholder).ThenByDescending(m=>!m.Placeholder&&m.NativeCompatibility.ValueKind!=JsonValueKind.Undefined).FirstOrDefault();
  }
  // Identical manifests can sit beside different payloads. Relocation needs a new worker receipt.
  var location=pin.ManifestPath;
  var map=MapLocations.FirstOrDefault(m=>!m.Placeholder&&m.Codename==pack.MapCodename&&m.ManifestSha256==pin.ManifestSha256&&
   (location is null||string.Equals(m.ManifestPath,location,StringComparison.OrdinalIgnoreCase))&&
   (m.NativeCompatibility.ValueKind==JsonValueKind.Undefined||SupportsMap(m.NativeCompatibility,pin.NativePackage,pack.Build)));
  if(map is not null||pack.MapCodename!=Pitt.Codename||pack.Build!=Pearl.Build)return map;
  if(location is not null&&!PittReceiptPaths.Contains(location,StringComparer.OrdinalIgnoreCase))return null;
  return PittReceiptMatches(pin.ManifestSha256,location)?Pitt:null;
 }
 internal static bool MapSupports(MapPack map,string build)=>map.BuiltIn?build==Pearl.Build:SupportsMap(map.NativeCompatibility,$"/Game/Maps/{map.Codename}/{map.Codename}",build);
 // Agent packs made for other game versions: only a match with named stand-in agents may use them.
 internal static IEnumerable<AgentPack> AgentsForOtherBuilds(string build)=>Agents.Where(pack=>pack.ReplayBuilds is { } builds&&!builds.Contains(build,StringComparer.Ordinal));
 static IEnumerable<string> PittReceiptPaths=>PreparationStorage.PittReceiptPaths(AppContext.BaseDirectory);
 static bool PittReceiptMatches(string pin,string? location)
 {
  // Automatic inventory represents the built-in map with a generated receipt outside the discoverable packs tree.
  lock(gate)
  {
   foreach(var path in location is null?PittReceiptPaths:new[]{location})
   {
    if(!pittReceiptPins.TryGetValue(path,out var current))
    {
     try
     {
      ReplayPreparationPaths.NoReparse(path);var receipt=ReadMap(path);
      if(!receipt.Placeholder&&receipt.Codename==Pitt.Codename&&receipt.SceneSha256==Pitt.SceneSha256)current=receipt.ManifestSha256;
     }
     catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException){/* Each location is an independent read-only binding. */}
     pittReceiptPins[path]=current;
    }
    if(string.Equals(current,pin,StringComparison.OrdinalIgnoreCase))return true;
   }
   return false;
  }
 }
 internal static MapPack? ActiveMap=>MapFor(Active);
 internal static void Rediscover()=>RediscoverPacks(retryOnly:false);
 internal static void RediscoverInventory()=>RediscoverPacks(retryOnly:true);
 static void RediscoverPacks(bool retryOnly)
 {
  lock(gate){discovered=null;maps=null;agents=null;pittReceiptPins.Clear();errors.Clear();}PreparedCharacters.Rediscover();PreparedCosmetics.Rediscover();EffectSets.Rediscover();
  NativeVfxScene.RediscoverRecordedWorld(retryOnly);
 }
 internal static IEnumerable<string> AssetRoots(string appRoot)
 {
  var roots=new List<string>{Path.Combine(appRoot,"packs")};
  if(PreparationStorage.AvailableRoot(appRoot) is { } workspace)roots.Add(Path.Combine(workspace,"packs"));
  if(Environment.GetEnvironmentVariable("MVM_DATA_ROOTS") is { Length: >0 } extra)roots.AddRange(extra.Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries));
  return roots.Where(Directory.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase);
 }
 internal static IEnumerable<string> Roots()
 {
  return AssetRoots(AppContext.BaseDirectory).Concat(PreparationStorage.RecoveryRoots(AppContext.BaseDirectory).Select(root=>Path.Combine(root,"packs")).Where(Directory.Exists)).Distinct(StringComparer.OrdinalIgnoreCase);
 }
 // Home polls installed pack metadata independently of the replay preparation worker.
 internal static bool RefreshInstalledPacks(Func<bool>? canRefresh)
 {
  if(canRefresh?.Invoke()==false)return false;
  lock(installedGate)
  {
   var root=AppContext.BaseDirectory;var manifests=InstalledManifests(root);var previous=installedSnapshot;
   var changed=previous is null||previous.AppRoot!=root||!manifests.SequenceEqual(previous.Manifests);
   var retry=false;
   var paths=changed||previous!.Retry?InstalledInputs(manifests,out retry):previous.Inputs.Select(file=>file.Path);
   var inputs=paths.Select(StampInstalledFile).ToArray();
   changed|=previous is null||!inputs.SequenceEqual(previous.Inputs)||previous.Retry&&!retry;
   if(canRefresh?.Invoke()==false)return false;
   installedSnapshot=new(root,manifests,inputs,retry);
   if(changed)RediscoverInventory();
   return changed;
  }
 }
 static InstalledStamp[] InstalledManifests(string appRoot)
 {
  var options=new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=6,IgnoreInaccessible=true,
   AttributesToSkip=FileAttributes.System,MatchCasing=MatchCasing.CaseInsensitive};
  var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var stamps=new List<InstalledStamp>();
  foreach(var root in AssetRoots(appRoot))
  {
   foreach(var path in NativeVfxScene.RecordedWorldSelectionFiles(root))
    if(paths.Add(path))stamps.Add(StampInstalledFile(path));
   try
   {
    foreach(var path in Directory.EnumerateFiles(root,"*-manifest.json",options).Order(StringComparer.OrdinalIgnoreCase))
     if(Path.GetFileName(path).ToLowerInvariant() is "map-manifest.json" or "replay-manifest.json" or "agents-manifest.json" or PreparedCharacters.Manifest or EffectSets.Manifest &&!LinkPaths.HasLink(path,root)&&
        !AutomaticReplayImport.IsCached(path)&&paths.Add(path))stamps.Add(StampInstalledFile(path));
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException){/* A pack root may disappear between scans. */}
  }
  return stamps.ToArray();
 }
 static IEnumerable<string> InstalledInputs(IEnumerable<InstalledStamp> manifests,out bool retry)
 {
  retry=false;
  var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase){Pitt.ScenePath,Pearl.ReplayPath};
  foreach(var manifest in manifests)
  {
   try
   {
    switch(Path.GetFileName(manifest.Path).ToLowerInvariant())
    {
     case "map-manifest.json":paths.Add(ReadMap(manifest.Path).ScenePath);break;
     case "replay-manifest.json":paths.Add(ReadReplay(manifest.Path).ReplayPath);break;
    }
   }
   catch(Exception error)when(PackReadFailure(error)){retry|=error is IOException or UnauthorizedAccessException;}
  }
  return paths.Order(StringComparer.OrdinalIgnoreCase);
 }
 static InstalledStamp StampInstalledFile(string path)
 {
  try{var file=new FileInfo(path);if(file.Exists)return new(path,file.Length,file.LastWriteTimeUtc.Ticks,file.CreationTimeUtc.Ticks);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){ }
  return new(path,-1,0,0);
 }
 static void Discover()
 {
  lock(gate)
  {
   if(discovered is not null)return;var replays=new List<ReplayPack>();var again=new List<ReplayPack>();var mapList=new List<MapPack>();var agentList=new List<AgentPack>();
   var options=new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=6,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.System};
   foreach(var root in Roots())
   {
    foreach(var file in Directory.EnumerateFiles(root,"replay-manifest.json",options).Order(StringComparer.OrdinalIgnoreCase))
    {
     var cached=AutomaticReplayImport.IsCached(file);
     var bytes=cached?AutomaticReplayImport.ReadAcceptedPublication(file):null;
     if(cached&&bytes is null)continue;
    try{var p=bytes is null?ReadReplay(file):ReadReplayBytes(file,bytes);var same=replays.FindIndex(x=>x.ReplaySha256==p.ReplaySha256);if(same>=0&&cached&&!AutomaticReplayImport.IsCached(replays[same].Root!)&&replays[same].ToolVersion!=p.ToolVersion){replays[same]=p;continue;}/* prepared again by this version */if(same>=0&&cached&&!AutomaticReplayImport.IsCached(replays[same].Root!))again.Add(p);if(p.ReplaySha256==Pearl.ReplaySha256||same>=0){if(cached)continue;throw new InvalidDataException("duplicate replay pack");}replays.Add(p);}catch(Exception e)when(PackReadFailure(e)){errors.Add(file+": "+e.Message);}
    }
    foreach(var file in Directory.EnumerateFiles(root,"map-manifest.json",options).Order(StringComparer.OrdinalIgnoreCase))
    {try{var m=ReadMap(file);if(!mapList.Any(x=>string.Equals(x.ManifestPath,m.ManifestPath,StringComparison.OrdinalIgnoreCase)))mapList.Add(m);}catch(Exception e)when(PackReadFailure(e)){errors.Add(file+": "+e.Message);}}
    foreach(var file in Directory.EnumerateFiles(root,"agents-manifest.json",options).Order(StringComparer.OrdinalIgnoreCase))
    {try{agentList.Add(ReadAgents(file));}catch(Exception e)when(PackReadFailure(e)){errors.Add(file+": "+e.Message);}}
   }
   // An installed match may name a map that is gone. The one read again on this PC takes its place.
   foreach(var p in again)if(replays.FindIndex(x=>x.ReplaySha256==p.ReplaySha256) is >=0 and var at&&replays[at] is{MapPin:{ } pin}&&replays[at].MapCodename!=Pitt.Codename&&!mapList.Any(m=>!m.Placeholder&&m.ManifestSha256==pin.ManifestSha256&&(pin.ManifestPath is null||string.Equals(m.ManifestPath,pin.ManifestPath,StringComparison.OrdinalIgnoreCase))))replays[at]=p;
   discovered=replays;maps=mapList;agents=agentList;
  }
 }
 static bool PackReadFailure(Exception error)=>error is InvalidDataException or JsonException or IOException or UnauthorizedAccessException or
  KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException;
 // A pack-relative file: no rooted path, no escape from the pack folder.
 internal static string Inside(string root,string relative)
 {
  if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative))throw new InvalidDataException("Pack file path refused: "+relative);
  var full=Path.GetFullPath(Path.Combine(root,relative));if(!full.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Pack file escapes its folder: "+relative);
  return full;
 }
 static string Hex(JsonElement e){var s=e.GetString()??"";if(s.Length!=64||!s.All(Uri.IsHexDigit))throw new InvalidDataException("Pack SHA-256 is malformed.");return s.ToLowerInvariant();}
 static byte[] ReadManifestBytes(string file)
 {
  using var input=File.OpenRead(file);
  if(input.Length>4<<20)throw new InvalidDataException("Pack manifest is too large.");
  var bytes=new byte[(int)input.Length];input.ReadExactly(bytes);return bytes;
 }
 static JsonElement Parse(string file)=>Parse(ReadManifestBytes(file));
 static JsonElement Parse(byte[] bytes){if(bytes.Length>4<<20)throw new InvalidDataException("Pack manifest is too large.");using var doc=JsonDocument.Parse(bytes);return doc.RootElement.Clone();}
 static bool SupportsMap(JsonElement identity,string package,string build,bool legacyScalarBuild=false)
 {
  if(identity.ValueKind!=JsonValueKind.Object||!identity.TryGetProperty("native_package",out var native)||native.ValueKind!=JsonValueKind.String||native.GetString()!=package)return false;
  if(identity.TryGetProperty("replay_builds",out var builds))
   return builds.ValueKind==JsonValueKind.Array&&builds.EnumerateArray().Any(b=>b.ValueKind==JsonValueKind.String&&b.GetString()==build);
  return legacyScalarBuild&&identity.TryGetProperty("build",out var old)&&old.ValueKind==JsonValueKind.String&&old.GetString()==build;
 }
 internal static PreparedMapPin? ReadMapPin(JsonElement replay,JsonElement map,string build)
 {
  if(!replay.TryGetProperty("preparation",out var receipt))return null;
  if(receipt.GetProperty("schema").GetString()!="mvm-replay-preparation-receipt-1")throw new InvalidDataException("Unknown prepared replay receipt.");
  var code=map.GetProperty("codename").GetString();var package=map.GetProperty("package").GetString();var pin=receipt.GetProperty("map_inventory");
  if(pin.ValueKind==JsonValueKind.Null&&receipt.TryGetProperty("stand_ins",out var standIns)&&standIns.GetProperty("map").ValueKind==JsonValueKind.Object)return null;
  if(string.IsNullOrEmpty(code)||code.Length>64||!code.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_')||package!=$"/Game/Maps/{code}/{code}"||
   string.IsNullOrEmpty(build)||pin.GetProperty("codename").GetString()!=code||(pin.TryGetProperty("placeholder",out var placeholder)&&placeholder.GetBoolean())||
   !SupportsMap(pin,package,build,legacyScalarBuild:true))throw new InvalidDataException("Prepared replay map receipt differs from the replay's native map and build.");
  string? location=null;
  if(pin.TryGetProperty("manifest_path",out var path)&&path.ValueKind!=JsonValueKind.Null)
  {
   if(path.ValueKind!=JsonValueKind.String||path.GetString() is not {Length:>0 and <=32768} candidate||!Path.IsPathFullyQualified(candidate))
    throw new InvalidDataException("Prepared replay map location is malformed.");
   try{location=Path.GetFullPath(candidate);}
   catch(ArgumentException error){throw new InvalidDataException("Prepared replay map location is malformed.",error);}
  }
  return new(package,Hex(pin.GetProperty("manifest_sha256")),location);
 }
 internal static ReplayStandIns? ReadStandIns(string root,JsonElement replay,string code)
 {
  if(!replay.TryGetProperty("preparation",out var receipt)||!receipt.TryGetProperty("stand_ins",out var value))return null;
  var agents=value.GetProperty("agents").EnumerateArray().Select(a=>a.GetString()??"").ToArray();var flat=value.GetProperty("map");
  if(agents.Length>MatchTeams.MaxPlayers||agents.Distinct(StringComparer.Ordinal).Count()!=agents.Length||agents.Any(a=>a.Length is 0 or >64||!a.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_'))||
   (flat.ValueKind==JsonValueKind.Null)!=(receipt.GetProperty("map_inventory").ValueKind!=JsonValueKind.Null)||flat.ValueKind==JsonValueKind.Null&&agents.Length==0)throw new InvalidDataException("Prepared replay stand-ins are malformed.");
  if(flat.ValueKind==JsonValueKind.Null)return new(null,agents);
  if(flat.GetProperty("file").GetString()!=FlatMapFile)throw new InvalidDataException("Prepared replay flat map path changed.");
  var map=ReadMapFile(Inside(root,FlatMapFile),true);
  if(map.ManifestSha256!=Hex(flat.GetProperty("sha256"))||!map.Placeholder||map.Codename!=code||map.Has("sun"))throw new InvalidDataException("Prepared replay flat map differs from its receipt.");
  return new(map,agents);
 }
 internal const string FlatMapFile="flat-map/flat-map.json";
 // Older or automatic packs may only know the map's codename.
 static string PublicMapName(string code,string name)=>name!=code?name:MapPreparationPlan.Maps.FirstOrDefault(m=>m.Package==$"/Game/Maps/{code}/{code}").Name??name;
 internal static ReplayPack ReadReplay(string file)=>ReadReplayBytes(file,ReadManifestBytes(file));
 internal static ReplayPack ReadReplayBytes(string file,byte[] bytes)
 {
  var root=Path.GetDirectoryName(Path.GetFullPath(file))!;var m=Parse(bytes);if(m.GetProperty("schema").GetString()!="mvm-replay-pack-1")throw new InvalidDataException("unsupported replay pack schema");
  var layers=m.GetProperty("layers");var match=layers.GetProperty("match");
  string Pin(string name,out string sha){var f=match.GetProperty(name);sha=Hex(f.GetProperty("sha256"));var path=Inside(root,f.GetProperty("file").GetString()!);if(Path.GetFileName(path)!=name)throw new InvalidDataException("match layer file name changed");return path;}
  var data=Pin("match-data.json",out var dataSha);Pin("player-tracks.bin",out var tracksSha);Pin("gunfire.json",out var gunSha);Pin("manifest.json",out var manSha);
  PackLayer? Layer(string name)=>layers.TryGetProperty(name,out var l)&&l.ValueKind==JsonValueKind.Object?new(Inside(root,l.GetProperty("file").GetString()!),Hex(l.GetProperty("sha256")),l.TryGetProperty("counts",out var c)?c.Clone():default):null;
  var c=m.GetProperty("counts");var ev=c.GetProperty("events").EnumerateObject().ToDictionary(e=>e.Name,e=>e.Value.GetInt32(),StringComparer.Ordinal);
  var rec=m.GetProperty("recording_player");var conv=m.TryGetProperty("conventions",out var cv)&&cv.ValueKind==JsonValueKind.Object?cv:default;
  var replay=m.GetProperty("replay");var map=m.GetProperty("map");var build=m.GetProperty("build").GetString()??"";
  var absent=m.TryGetProperty("absent_layers",out var a)&&a.ValueKind==JsonValueKind.Object?a.EnumerateObject().ToDictionary(x=>x.Name,x=>x.Value.GetString()??"",StringComparer.Ordinal):new Dictionary<string,string>();
  var sha=Hex(m.GetProperty("replay_sha256"));if(Hex(replay.GetProperty("sha256"))!=sha)throw new InvalidDataException("replay copy pin differs from the replay identity");
  var duration=m.GetProperty("duration_ms").GetInt64();if(duration is <1000 or >24L*3600*1000)throw new InvalidDataException("replay duration out of range");
  return new()
  {
   Id=m.GetProperty("id").GetString()!,Title=m.TryGetProperty("title",out var t)&&t.GetString() is { Length: >0 } title?title:"Owned replay",ReplaySha256=sha,ReplayBytes=m.GetProperty("replay_bytes").GetInt64(),Build=build,
   DurationMs=duration,MapCodename=map.GetProperty("codename").GetString()!,MapName=PublicMapName(map.GetProperty("codename").GetString()!,map.GetProperty("name").GetString()!),MapPin=ReadMapPin(m,map,build),
   StandIns=ReadStandIns(root,m,map.GetProperty("codename").GetString()!),VersionTested=ReplayPack.IsTested(build)||!(m.TryGetProperty("preparation",out var prepared)&&prepared.TryGetProperty("version_tested",out var tested)&&tested.ValueKind==JsonValueKind.False),
   AgentSelection=PreparedAgentSelection.Read(m),ReplayPath=Inside(root,replay.GetProperty("file").GetString()!),BuiltIn=false,Root=root,
   ToolVersion=m.TryGetProperty("tool_version",out var tool)&&tool.ValueKind==JsonValueKind.String?tool.GetString():null,
   CachedManifestSha256=AutomaticReplayImport.IsCached(file)?Convert.ToHexStringLower(SHA256.HashData(bytes)):null,
   RecordingGuid=rec.GetProperty("character_guid").ValueKind==JsonValueKind.Number?rec.GetProperty("character_guid").GetInt32():null,RecordingBasis=rec.TryGetProperty("basis",out var b)?b.GetString()??"":"",
   EyeOffsetCm=conv.ValueKind==JsonValueKind.Object&&conv.GetProperty("eye_offset_cm").ValueKind==JsonValueKind.Number?conv.GetProperty("eye_offset_cm").GetDouble():null,
   PovFov=conv.ValueKind==JsonValueKind.Object&&conv.GetProperty("pov_horizontal_fov").ValueKind==JsonValueKind.Number?conv.GetProperty("pov_horizontal_fov").GetDouble():null,
   ConventionBasis=conv.ValueKind==JsonValueKind.Object&&conv.TryGetProperty("basis",out var cb)?cb.GetString()??"":"",
   MatchDirectory=Path.GetDirectoryName(data)!,MatchDataSha256=dataSha,TracksSha256=tracksSha,GunfireSha256=gunSha,ManifestSha256=manSha,
   Counts=new(c.GetProperty("players").GetInt32(),c.GetProperty("rounds").GetInt32(),c.GetProperty("kills").GetInt32(),c.GetProperty("self_kills").GetInt32(),c.GetProperty("track_samples").GetInt32(),c.GetProperty("weapon_windows").GetInt32(),c.GetProperty("shots").GetInt32(),c.GetProperty("impacts").GetInt32(),ev),
   Abilities=Layer("abilities"),Cosmetics=Layer("cosmetics"),WeaponState=Layer("weapon_state"),Inspections=Layer("inspections"),MovementState=Layer("movement_state"),MovementSounds=Layer("movement_sounds"),Muzzle=Layer("muzzle"),Deaths=Layer("deaths"),DroppedWeapons=Layer("dropped_weapons"),NativeAudio=Layer("native_audio"),RecordedEffects=Layer("recorded_effects"),AbilityPresentation=Layer("ability_presentation"),AbilityMotion=Layer("ability_motion"),
   Spike=Layer("spike"),Blinds=Layer("blinds"),WorldEffects=Layer("world_effects"),MapObjects=Layer("map_objects"),VoiceLines=Layer("voice_lines"),Absent=absent
  };
 }
 internal static MapPack ReadMap(string file)=>ReadMapFile(file,false);
 static MapPack ReadMapFile(string file,bool flat)
 {
  var root=Path.GetDirectoryName(Path.GetFullPath(file))!;var bytes=ReadManifestBytes(file);var m=Parse(bytes);if(m.GetProperty("schema").GetString()!="mvm-map-pack-1")throw new InvalidDataException("unsupported map pack schema");
  var scene=m.GetProperty("scene");
  var placeholder=m.TryGetProperty("placeholder",out var p)&&p.GetBoolean();var farVistas=MapFarVista.Read(scene);
  if(placeholder&&farVistas.Count!=0)throw new InvalidDataException("Placeholder maps cannot declare far vistas.");
  return new(){Codename=m.GetProperty("codename").GetString()!,Name=flat?PublicMapName(m.GetProperty("codename").GetString()!,m.GetProperty("name").GetString()!):m.GetProperty("name").GetString()!,Flat=flat,BuiltIn=false,Placeholder=placeholder,FarVistas=farVistas,
   ScenePath=Inside(root,scene.GetProperty("file").GetString()!),SceneSha256=Hex(scene.GetProperty("sha256")),Leaves=scene.TryGetProperty("leaves",out var l)&&l.ValueKind==JsonValueKind.Number?l.GetInt32():null,Root=root,
   ManifestSha256=Convert.ToHexStringLower(SHA256.HashData(bytes)),ManifestPath=Path.GetFullPath(file),NativeCompatibility=m.TryGetProperty("native_compatibility",out var native)?native:default,
   Note=m.TryGetProperty("note",out var n)?n.GetString()??"":"",Layers=m.TryGetProperty("layers",out var y)?y.Clone():default,PlayArea=m.TryGetProperty("play_area",out var a)&&a.ValueKind==JsonValueKind.Object?Box(a):null,
   TriangleCap=scene.TryGetProperty("triangle_cap",out var tc)&&tc.ValueKind==JsonValueKind.Number?(tc.GetInt32() is var cap and >=1 and <=8_000_000?cap:throw new InvalidDataException("map triangle_cap must be 1..8,000,000")):GltfScene.DefaultTriangleCap};
 }
 static double[] Box(JsonElement a)
 {
  var v=a.GetProperty("min_cm").EnumerateArray().Concat(a.GetProperty("max_cm").EnumerateArray()).Select(x=>x.GetDouble()).ToArray();
  if(v.Length!=6||!v.All(double.IsFinite)||v[0]>=v[3]||v[1]>=v[4]||v[2]>=v[5])throw new InvalidDataException("map play_area is malformed");return v;
 }
 static AgentPack ReadAgents(string file)=>ReadAgents(Parse(file),Path.GetDirectoryName(Path.GetFullPath(file))!);
 static AgentPack ReadAgents(JsonElement m,string root)
 {
  if(m.GetProperty("schema").GetString()!="mvm-agent-pack-1")throw new InvalidDataException("unsupported agent pack schema");
  ValidateAgentEntries(m,root);
  var players=m.GetProperty("players").EnumerateArray().Select(x=>x.Clone()).ToArray();var pov=m.GetProperty("pov").EnumerateArray().Select(x=>x.Clone()).ToArray();
  return new(root,players,pov,AutomaticReplayInventory.AgentReplayBuilds(m));
 }
 internal static void ValidateAgentEntries(JsonElement manifest,string root)
 {
  foreach(var e in manifest.GetProperty("players").EnumerateArray())
  {
   if(e.GetProperty("code").GetString() is null)throw new InvalidDataException("Agent body code is missing.");
   foreach(var k in new[]{"rig","appearance","skeleton"}){Inside(root,e.GetProperty(k).GetProperty("file").GetString()!);Hex(e.GetProperty(k).GetProperty("sha256"));}
  }
  foreach(var e in manifest.GetProperty("pov").EnumerateArray())
  {
   if(e.GetProperty("code").GetString() is null)throw new InvalidDataException("Agent POV code is missing.");
   Inside(root,e.GetProperty("rig").GetProperty("file").GetString()!);
   foreach(var mat in e.GetProperty("materials").EnumerateArray())Inside(root,mat.GetProperty("base_color").GetProperty("file").GetString()!);
  }
 }
}
