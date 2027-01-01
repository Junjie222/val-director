using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace ValorantMvm;

// Where a session starts: the player's feet in scene centimetres and the view in degrees (0 looks along +X, 90 along +Y).
sealed record PlayStart(double X,double Y,double Z,double Yaw,double Pitch)
{
 // The editor's camera yaw turns the other way and starts at +Y; its position is the eye, so the feet are below it.
 internal static PlayStart FromCamera(CameraPose p)=>new(p.X,p.Y,p.Z-SourceTakeFile.StandingEye*100,CameraMath.Wrap(90-p.Yaw),Math.Clamp(p.Pitch,-87,87));
}
sealed record TakeInfo(string Path,string Name,string MapId,double Seconds,DateTime ModifiedUtc)
{internal string MapName=>MapId.Length>6?SourceTakeSession.MapLabel(MapId):"Unknown map";}

// "Play yourself": val-sim runs as its own program. Director writes a request, reads a small status file and picks up the
// takes left in the takes folder. Neither program reads the other's settings.
static class PlayYourself
{
 internal const string RequestSchema="director-play-request-1",StatusSchema="director-play-status-1",InstallSchema="director-install-1",PlayerExe="val-sim.exe",OldPlayerExe="Strafe Studio.exe";
 // val-sim is announced until it is out; a copy that is already on the PC runs all the same.
 internal static readonly bool Released=false;
 static string Local=>LinkPaths.Local;
 internal static string TakesFolder {get;set;}=Path.Combine(LinkPaths.Documents,"VALORANT Movie Maker","Takes");
 internal static string DataFolder {get;set;}=Path.Combine(Local,"Valorant Director");
 internal static string PlayerRegistration {get;set;}=Path.Combine(Local,"val-sim","install.json");
 // The program had another name before; a copy from then still works.
 internal static string OldPlayerRegistration {get;set;}=Path.Combine(Local,"Strafe Studio","install.json");
 static string SettingsFile=>Path.Combine(DataFolder,"play.json");

 // ---------- finding the player ----------
 // The copy shipped with this app, then the one the user picked, then the one val-sim registered itself.
 internal static string? FindPlayer(string? appRoot=null)
 {
  foreach(var name in new[]{PlayerExe,OldPlayerExe}){var bundled=Path.Combine(appRoot??AppContext.BaseDirectory,"play",name);if(File.Exists(bundled))return bundled;}
  if(Setting("player") is { } picked&&Usable(picked))return picked;
  return Registered(PlayerRegistration)??Registered(OldPlayerRegistration);
 }
 static string? Registered(string file)
 {
  try
  {
   if(ReadSmall(file) is not { } row||(string?)row["schema"]!=InstallSchema||(string?)row["exe"] is not { } exe||!Usable(exe))return null;
   return row["protocols"] is JsonArray known&&known.Any(p=>p is JsonValue v&&v.TryGetValue<string>(out var s)&&s==RequestSchema)?exe:null;
  }
  catch(Exception e)when(e is InvalidOperationException or FormatException){return null;}
 }
 static bool Usable(string exe)=>Path.IsPathFullyQualified(exe)&&exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(exe);
 internal static void ChoosePlayer(string exe){if(!Usable(exe))throw new InvalidDataException("Choose val-sim.exe.");Save("player",exe);}
 internal static string? Setting(string key){try{return ReadSmall(SettingsFile)?[key]?.GetValue<string>();}catch(Exception e)when(e is InvalidOperationException or FormatException){return null;}}
 internal static void Save(string key,string? value)
 {
  JsonObject row;try{row=ReadSmall(SettingsFile)??new();}catch(InvalidOperationException){row=new();}
  row[key]=value;WriteAtomic(SettingsFile,row);
 }
 // Lets val-sim's "Open in Director" find this copy. A failed write only costs that shortcut.
 internal static void RegisterThisApp(string? exe=null)
 {
  try{WriteAtomic(Path.Combine(DataFolder,"install.json"),new JsonObject{["schema"]=InstallSchema,["app"]="Valorant Director",["exe"]=exe??Environment.ProcessPath,["version"]=AppVersion.Text,["flavour"]="valorant",["protocols"]=new JsonArray("valorant-source-replay-1")});}
  catch(Exception e)when(e is IOException or UnauthorizedAccessException or NotSupportedException){}
 }
 static JsonObject? ReadSmall(string file)
 {
  try{var info=new FileInfo(file);return info.Exists&&info.Length is >0 and <=65536?JsonNode.Parse(File.ReadAllText(file)) as JsonObject:null;}
  catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException){return null;}
 }
 static void WriteAtomic(string file,JsonNode node)
 {
  Directory.CreateDirectory(Path.GetDirectoryName(file)!);var pending=file+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{File.WriteAllText(pending,node.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));File.Move(pending,file,true);}finally{if(File.Exists(pending))File.Delete(pending);}
 }

 // ---------- maps ----------
 // One entry per map: this app's packs first, then the map library both programs share. That library can hold other games' maps;
 // VALORANT codenames start with a capital.
 internal static IReadOnlyList<MapPack> PlayableMaps()
 {
  IEnumerable<MapPack> Shared()
  {
   if(!Directory.Exists(SourceTakeSession.SharedMapFolder))yield break;
   foreach(var folder in Directory.EnumerateDirectories(SourceTakeSession.SharedMapFolder).Where(f=>!Path.GetFileName(f).StartsWith('.')))
    if(SourceTakeSession.ReadPack(Path.Combine(folder,"map-manifest.json")) is { } map)yield return map;
  }
  return [..ReplayPacks.Maps.Concat(Shared()).Where(m=>!m.Placeholder&&char.IsAsciiLetterUpper(m.Codename[0])&&m.ManifestPath is not null&&m.ManifestSha256 is not null&&File.Exists(m.ScenePath)).DistinctBy(m=>m.Codename).OrderBy(m=>m.Name,StringComparer.CurrentCultureIgnoreCase)];
 }

 // ---------- a session ----------
 internal static JsonObject Request(string id,MapPack map,PlayStart? start,string? agent,string? weapon,string statusPath,string? appRoot=null)=>new()
 {
  ["schema"]=RequestSchema,["id"]=id,["created_utc"]=DateTime.UtcNow.ToString("O",System.Globalization.CultureInfo.InvariantCulture),
  ["map"]=new JsonObject{["codename"]=map.Codename,["name"]=map.Name,["manifest_path"]=Path.GetFullPath(map.ManifestPath!),["manifest_sha256"]=map.ManifestSha256},
  ["start"]=start is null?null:new JsonObject{["position_cm"]=new JsonArray(start.X,start.Y,start.Z),["yaw"]=start.Yaw,["pitch"]=start.Pitch},["agent"]=agent,["weapon"]=weapon,
  ["app_root"]=Path.TrimEndingDirectorySeparator(Path.GetFullPath(appRoot??AppContext.BaseDirectory)),["asset_roots"]=new JsonArray([..ReplayPacks.AssetRoots(appRoot??AppContext.BaseDirectory).Take(32).Select(r=>(JsonNode)r)]),
  ["takes_folder"]=Path.GetFullPath(TakesFolder),["status_path"]=statusPath,["return_to_director"]=true
 };
 internal static PlaySession Start(string player,MapPack map,PlayStart? start,string? agent,string? weapon=null)
 {
  var id=Guid.NewGuid().ToString("N");var folder=Path.Combine(DataFolder,"play");Directory.CreateDirectory(folder);Directory.CreateDirectory(TakesFolder);
  foreach(var old in Directory.EnumerateFiles(folder,"*.json").Where(f=>File.GetLastWriteTimeUtc(f)<DateTime.UtcNow.AddDays(-2)))try{File.Delete(old);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
  var status=Path.Combine(folder,id+"-status.json");var request=Path.Combine(folder,id+"-request.json");WriteAtomic(request,Request(id,map,start,agent,weapon,status));
  var info=new ProcessStartInfo(player){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(player)!};info.ArgumentList.Add("--director-play="+request);
  foreach(var key in info.Environment.Keys.Where(k=>k.StartsWith("MVM_",StringComparison.OrdinalIgnoreCase)||k.StartsWith("ELECTRON_",StringComparison.OrdinalIgnoreCase)).ToArray())info.Environment.Remove(key);
  var process=Process.Start(info)??throw new IOException("val-sim did not start.");return new(id,map,status,process);
 }

 // ---------- takes ----------
 static readonly Dictionary<string,(long Bytes,DateTime Modified,TakeInfo? Info)> glances=new(StringComparer.OrdinalIgnoreCase);
 // The newest takes in the folder (and, when using the default folder, val-sim's save/recent folders too). Unreadable files are left out; unchanged files are read once.
 internal static IReadOnlyList<TakeInfo> Takes(int limit=24)
 {
  var defaultFolder=Path.Combine(LinkPaths.Documents,"VALORANT Movie Maker","Takes");
  var isDefault=string.Equals(Path.TrimEndingDirectorySeparator(TakesFolder),Path.TrimEndingDirectorySeparator(defaultFolder),StringComparison.OrdinalIgnoreCase);
  var roaming=isDefault?Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData):"";
  IEnumerable<string> rawFolders=isDefault
   ?[TakesFolder,Path.Combine(LinkPaths.Documents,"VALORANT Movie Maker","Projects"),Path.Combine(LinkPaths.Documents,"cs-sim","Takes"),
     string.IsNullOrEmpty(roaming)?"":Path.Combine(roaming,"valorant-source","Recent takes"),
     string.IsNullOrEmpty(roaming)?"":Path.Combine(roaming,"cs-sim","Recent takes")]
   :[TakesFolder];
  var folders=rawFolders.Where(d=>!string.IsNullOrEmpty(d)&&Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase);
  var files=folders.SelectMany(d=>{try{return new DirectoryInfo(d).EnumerateFiles("*"+SourceTakeFile.Extension);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){return [];}})
   .DistinctBy(f=>f.FullName,StringComparer.OrdinalIgnoreCase)
   .OrderByDescending(f=>f.LastWriteTimeUtc);
  var found=new List<TakeInfo>();
  foreach(var file in files)
  {
   if(found.Count==limit)break;
   (long Bytes,DateTime Modified,TakeInfo? Info) seen;lock(glances)glances.TryGetValue(file.FullName,out seen);
   if(seen.Bytes!=file.Length||seen.Modified!=file.LastWriteTimeUtc)
   {
    TakeInfo? info=null;
    try{var (map,seconds)=SourceTakeFile.Glance(file.FullName);info=new(file.FullName,file.Name[..^SourceTakeFile.Extension.Length],map,seconds,file.LastWriteTimeUtc);}
    catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){}
    seen=(file.Length,file.LastWriteTimeUtc,info);lock(glances)glances[file.FullName]=seen;
   }
   if(seen.Info is { } take)found.Add(take);
  }
  return found;
 }
}

enum PlayState{Starting,Playing,Closed,Failed}
// Follows one val-sim run through its status file and its process. Changed is raised on a thread-pool thread.
sealed class PlaySession:IDisposable
{
 readonly Process process;readonly string statusPath,id;readonly CancellationTokenSource stop=new();readonly DateTime started=DateTime.UtcNow;
 internal MapPack Map {get;}internal PlayState State {get;private set;}internal string Message {get;private set;}="";internal IReadOnlyList<string> NewTakes {get;private set;}=[];
 internal event Action<PlaySession>? Changed;internal Task Finished {get;}
 internal PlaySession(string id,MapPack map,string statusPath,Process process){this.id=id;Map=map;this.statusPath=statusPath;this.process=process;Finished=Task.Run(FollowAsync);}
 async Task FollowAsync()
 {
  try
  {
   while(true)
   {
    var exited=process.HasExited;var old=(State,Message,NewTakes.Count);Read();
    if(exited)
    {
     if(State is not (PlayState.Closed or PlayState.Failed))
     {
      var cleanExit=State==PlayState.Playing||NewTakes.Count>0||(Running.TotalSeconds>=2&&process.ExitCode==0);
      State=cleanExit?PlayState.Closed:PlayState.Failed;
      Message=State==PlayState.Failed?"val-sim closed before the map was ready.":"";
     }
     Changed?.Invoke(this);return;
    }
    if(old!=(State,Message,NewTakes.Count))Changed?.Invoke(this);
    await Task.Delay(400,stop.Token).ConfigureAwait(false);
   }
  }
  catch(OperationCanceledException){}
 }
 void Read()
 {
  try
  {
   var info=new FileInfo(statusPath);if(!info.Exists||info.Length is 0 or >1<<20)return;
   using var stream=new FileStream(statusPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);using var json=JsonDocument.Parse(stream);var row=json.RootElement;
   if(row.GetProperty("schema").GetString()!=PlayYourself.StatusSchema||!string.Equals(row.GetProperty("id").GetString(),id,StringComparison.OrdinalIgnoreCase))return;
   State=row.GetProperty("state").GetString() switch{"playing"=>PlayState.Playing,"closed"=>PlayState.Closed,"failed"=>PlayState.Failed,_=>PlayState.Starting};
   var text=row.TryGetProperty("message",out var m)&&m.ValueKind==JsonValueKind.String?m.GetString()!:"";Message=text.Length>200?text[..200]:text;
   // Only files that are really in the takes folder count; the list just says which of them are new.
   if(row.TryGetProperty("takes",out var takes)&&takes.ValueKind==JsonValueKind.Array)
    NewTakes=[..takes.EnumerateArray().Select(t=>t.TryGetProperty("path",out var p)?p.GetString():null).Where(p=>p is not null&&Path.IsPathFullyQualified(p)&&SourceTakeFile.IsTake(p)&&
     string.Equals(Path.GetDirectoryName(Path.GetFullPath(p)),Path.TrimEndingDirectorySeparator(Path.GetFullPath(PlayYourself.TakesFolder)),StringComparison.OrdinalIgnoreCase)&&File.Exists(p)).Select(p=>Path.GetFullPath(p!)).Distinct(StringComparer.OrdinalIgnoreCase)];
  }
  catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException){}
 }
 internal TimeSpan Running=>DateTime.UtcNow-started;
 // Leaves val-sim running: closing Director must never close a game session with an unsaved take.
 public void Dispose(){stop.Cancel();Finished.ContinueWith(_=>{process.Dispose();stop.Dispose();},TaskScheduler.Default);}
}
