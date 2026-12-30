using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

[assembly: InternalsVisibleTo("ReleaseReadiness")]
namespace ValorantMvm;

enum ReadinessState { Ready, Missing, Unsupported, Error }
enum ReadinessAction { Recheck, ChooseBlender, Instructions, PrepareMap, ChooseFfmpeg }
sealed record ReadinessItem(string Feature,ReadinessState State,string Explanation,ReadinessAction NextAction,string Diagnostics="")
{ internal bool TimedOut=>State==ReadinessState.Error&&Diagnostics.StartsWith(ReleaseReadiness.Exceeded,StringComparison.Ordinal); }
sealed record ReadinessSnapshot(IReadOnlyList<ReadinessItem> Items,bool NativeStillsAvailable);
sealed record BlenderFinding(string Version,int Bits,string Backend,IReadOnlyList<string> Devices,bool HardwareAccelerated,string? Error=null);
sealed record PhotographicPreflight(ReadinessItem Status,string? Blender=null,BlenderFinding? Finding=null)
{ internal bool Ready=>Status.State==ReadinessState.Ready; }
sealed class ReadinessOptions
{
 internal string AppRoot {get;init;}=AppContext.BaseDirectory;
 internal Func<string,string?> Environment {get;init;}=System.Environment.GetEnvironmentVariable;
 internal string? LocalApplicationData {get;init;}
 internal string? ProgramsRoot {get;init;}
 internal PhotographicSettings Settings {get;init;}=new();
 internal Func<string,string?> FolderProblem {get;init;}=StartupChecks.FolderProblem;
 internal Func<Task<IReadOnlyList<StartupIssue>>> StartupIssues {get;init;}=()=>StartupChecks.Issues;
 internal TimeSpan Timeout {get;init;}=TimeSpan.FromSeconds(30);
 internal Func<string,string,string,CancellationToken,Task<BlenderFinding>> ProbeBlender {get;init;}=BlenderDependencyProbe.RunAsync;
 internal MapPreparationSelection? MapSelection {get;init;}
 internal Func<GameInstall?> FindGame {get;init;}=()=>GameInstallFinder.Find();
}

// No game, OpenGL context, render, extraction or download is started here. Runtime probes are injectable.
sealed class ReleaseReadiness(ReadinessOptions options)
{
 internal static ReleaseReadiness Default()=>new(new());
 internal const string Exceeded="Probe exceeded ";
 string? MemoryFile=>options.LocalApplicationData is null&&NativePlacement.Offscreen?null:Path.Combine(options.LocalApplicationData??LinkPaths.Local,"VALORANT Movie Maker","setup-checks.json");
 // fresh = look at everything again; seen gets each finding as soon as it is known, the slow ones last.
 internal Task<ReadinessSnapshot> SnapshotAsync(CancellationToken cancellation=default,bool fresh=false,Action<ReadinessItem>? seen=null)=>Task.Run(()=>SnapshotCoreAsync(cancellation,fresh,seen),cancellation);
 sealed class Found(Action<ReadinessItem>? seen) : List<ReadinessItem>
 { internal new void Add(ReadinessItem item){base.Add(item);seen?.Invoke(item);} internal void Put(int at,ReadinessItem item){Insert(at,item);seen?.Invoke(item);} }
 async Task<ReadinessSnapshot> SnapshotCoreAsync(CancellationToken cancellation,bool fresh,Action<ReadinessItem>? seen)
 {
  var items=new Found(seen);var memory=new SetupMemory(MemoryFile);
  var issues=await options.StartupIssues().WaitAsync(options.Timeout,cancellation);
  var blocked=issues.FirstOrDefault(i=>i.Blocking);
  items.Add(new("Native stills",blocked is null?ReadinessState.Ready:ReadinessState.Unsupported,blocked is null?"Open existing prepared projects and use native stills. Studio graphics checks still apply.":blocked.Text,ReadinessAction.Instructions));
  foreach(var issue in issues.Where(i=>!i.Blocking))items.Add(new(issue.Title,ReadinessState.Missing,issue.Text,ReadinessAction.Instructions));
  items.Add(CheckFolder("Preparation workspace",()=>PreparationStorage.ResolveRoot(options.AppRoot,options.Environment("MVM_WORKSPACE_ROOT")??"",options.LocalApplicationData)));
  var replays=items.Count;
  var maps=Path.Combine(options.AppRoot,"map-tools","preparation-tools.json");
  if(!File.Exists(maps))items.Add(new("Map preparation",ReadinessState.Missing,"This copy of Director has no map tools. Maps, agents and guns you already have keep working.",ReadinessAction.Instructions,maps));
  else if(options.MapSelection is null)items.Add(await CheckAsync("Map preparation",async token=>
  {
   using var tools=await MapPreparationBundle.OpenToolsAsync(options.AppRoot,token,contents:false);
   return options.FindGame() is { } game?new("Map preparation",ReadinessState.Ready,"Map tools are available and VALORANT was found. Each map, and the agents and guns, are checked while they are built.",ReadinessAction.PrepareMap,tools.Version+"\n"+game.Folder+" ("+game.FoundBy+")")
    :new("Map preparation",ReadinessState.Missing,"VALORANT was not found on this PC. Choose its folder in Prepare map.",ReadinessAction.PrepareMap,tools.Version);
  },cancellation));
  else items.Add(await CheckAsync("Map preparation",async token=>{using var bundle=await MapPreparationBundle.OpenAsync(options.AppRoot,options.MapSelection,token);return new("Map preparation",ReadinessState.Ready,"The map tools can read the selected installation. "+bundle.Support,ReadinessAction.PrepareMap,bundle.Version);},cancellation));
  var ffmpeg=VideoExport.TryFindEncoder(options.AppRoot,options.Environment("PATH"),options.Settings.LoadFfmpeg());
  items.Add(new("H.265 and ProRes movies",ffmpeg is null?ReadinessState.Missing:ReadinessState.Ready,ffmpeg is null?"MP4 (H.264) works without it. H.265, ProRes and videos on in-world screens need ffmpeg.":"ffmpeg is available.",ReadinessAction.ChooseFfmpeg,ffmpeg??"ffmpeg was not found."));
  // Reads a hundred megabytes, or starts Blender, the first time: after everything that answers at once.
  items.Put(replays,await CheckAsync("Replay preparation",async token=>
  {
   var tools=Path.Combine(options.AppRoot,"replay-tools");var manifest=Path.Combine(tools,"preparation-tools.json");
   using var json=ReplayPreparationPaths.ReadJson(manifest,256*1024);
   var version=json.RootElement.GetProperty("version").GetString()??"";
   var config=new ReplayPreparationOptions{AppRoot=options.AppRoot,SourceFolder=options.AppRoot,CacheRoot="prepared-replays",BundleManifestPath=manifest};
   var item=new ReadinessItem("Replay preparation",ReadinessState.Ready,"Pinned replay preparation tools are available. Each replay still needs matching prepared assets.",ReadinessAction.Recheck);
   var stamp=SetupMemory.Stamp(tools);if(!fresh&&memory.For(item.Feature,stamp) is not null)return item;
   await new ReplayPreparationProcess(config).VerifyToolsAsync(version,token);memory.Keep(item.Feature,stamp,item);return item;
  },cancellation,3));
  var blenderStamp=BlenderStamp();ReadinessItem pictures;
  if(!fresh&&memory.For("Photographic GPU stills",blenderStamp) is { } before)pictures=new("Photographic GPU stills",ReadinessState.Ready,before.Explanation,ReadinessAction.Recheck,before.Diagnostics);
  else{pictures=(await PhotographicAsync(cancellation)).Status;if(pictures.State==ReadinessState.Ready)memory.Keep(pictures.Feature,blenderStamp,pictures);}
  items.Add(pictures);
  return new(items,blocked is null);
 }
 ReadinessItem CheckFolder(string feature,Func<string> root)
 {
  try{var path=root();var problem=options.FolderProblem(path);return new(feature,problem is null?ReadinessState.Ready:ReadinessState.Error,problem is null?"Working storage is writable.":"Working storage is unavailable. Choose a writable local work location using the documented override.",ReadinessAction.Instructions,path+(problem is null?"":"\n"+problem));}
  catch(Exception error)when(Expected(error)){return Failure(feature,error);}
 }
 string? Blender(out string? configured)
 {
  configured=options.Environment("MVM_BLENDER_EXE");if(string.IsNullOrWhiteSpace(configured))configured=options.Settings.LoadBlender();
  return string.IsNullOrWhiteSpace(configured)?PhotographicRender.DiscoverBlender(options.ProgramsRoot):Path.IsPathFullyQualified(configured)&&File.Exists(configured)?Path.GetFullPath(configured):null;
 }
 // Blender itself, the driver it renders with, the materials and the script. The folder it works in must still be writable.
 string? BlenderStamp()
 {
  try
  {
   if(Blender(out _) is not { } blender||options.FolderProblem(PhotographicStorage.ResolveRoot(options.Environment,options.LocalApplicationData)) is not null)return null;
   var driver=Path.Combine(System.Environment.SystemDirectory,"nvcuda.dll");string[] files=[blender,Path.Combine(options.AppRoot,"tools","photographic","render_scene.py"),Path.Combine(options.AppRoot,"assets","photographic-materials")];
   return SetupMemory.Stamp(File.Exists(driver)?[..files,driver]:files);
  }
  catch(Exception error)when(Expected(error)){return null;}
 }
 internal async Task<PhotographicPreflight> PhotographicAsync(CancellationToken cancellation=default)
 {
  string? blender=null;BlenderFinding? finding=null;
  var status=await CheckAsync("Photographic GPU stills",async token=>
  {
   // First, so nobody installs Blender for a pack this copy does not have.
   var materials=Path.Combine(options.AppRoot,"assets","photographic-materials");
   if(!File.Exists(Path.Combine(materials,"manifest.json")))return new("Photographic GPU stills",ReadinessState.Missing,"Needs a separate material pack that is not in this copy. All other stills and movies work without it.",ReadinessAction.Instructions,"Not found: "+Path.Combine(materials,"manifest.json"));
   blender=Blender(out var configured);
   if(blender is null)return new("Photographic GPU stills",ReadinessState.Missing,"Locate Blender with Cycles, then recheck. Native stills remain available.",ReadinessAction.ChooseBlender,configured??"Blender was not found.");
   var script=Path.Combine(options.AppRoot,"tools","photographic","render_scene.py");
   if(!File.Exists(script))throw new FileNotFoundException("The photographic renderer is missing from this application. Restore the application files.",script);
   await ValidateMaterialsAsync(materials,token);
   var root=PhotographicStorage.ResolveRoot(options.Environment,options.LocalApplicationData);
   if(options.FolderProblem(root) is { } problem)throw new IOException("Photographic working storage cannot be written: "+problem);
   finding=await options.ProbeBlender(blender,script,root,token);
   var details=$"Blender: {blender}\nVersion: {finding.Version}; {finding.Bits}-bit\nCycles: {finding.Backend}; devices: {string.Join(", ",finding.Devices)}\n{finding.Error}";
   if(finding.Bits!=64||finding.Error is not null||!finding.HardwareAccelerated||finding.Backend is not ("OPTIX" or "CUDA")||finding.Devices.Count==0)
    return new("Photographic GPU stills",ReadinessState.Unsupported,"Blender did not report a supported Cycles GPU device. Check Blender's Cycles device settings and graphics driver, then recheck. Native stills remain available.",ReadinessAction.Instructions,details);
   return new("Photographic GPU stills",ReadinessState.Ready,$"Blender {finding.Version}: Cycles {finding.Backend} on {string.Join(", ",finding.Devices)}. This feature check does not render a scene.",ReadinessAction.Recheck,details);
  },cancellation);
  return new(status,blender,finding);
 }
 async Task<ReadinessItem> CheckAsync(string feature,Func<CancellationToken,Task<ReadinessItem>> check,CancellationToken cancellation,int patience=1)
 {
  if(options.Timeout<=TimeSpan.Zero||options.Timeout>TimeSpan.FromMinutes(2))throw new ArgumentOutOfRangeException(nameof(options.Timeout));
  using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);var limit=options.Timeout*patience;deadline.CancelAfter(limit);
  var running=Task.Run(()=>check(deadline.Token),deadline.Token);
  async Task RetireAsync(){deadline.Cancel();try{await running.WaitAsync(TimeSpan.FromSeconds(8));}catch(Exception error)when(error is OperationCanceledException or TimeoutException||Expected(error)){} }
  try{return await running.WaitAsync(limit,cancellation);}
  catch(OperationCanceledException)when(cancellation.IsCancellationRequested){await RetireAsync();throw;}
  catch(OperationCanceledException)when(!cancellation.IsCancellationRequested){return new(feature,ReadinessState.Error,"The dependency check timed out. Recheck or inspect the diagnostic details.",ReadinessAction.Recheck,Exceeded+limit);}
  catch(TimeoutException){await RetireAsync();return new(feature,ReadinessState.Error,"The dependency check timed out. Recheck or inspect the diagnostic details.",ReadinessAction.Recheck,Exceeded+limit);}
  catch(Exception error)when(Expected(error)){return Failure(feature,error);}
 }
 static bool Expected(Exception error)=>error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or FormatException or JsonException or KeyNotFoundException or InvalidOperationException or System.Security.SecurityException or System.ComponentModel.Win32Exception;
 static ReadinessItem Failure(string feature,Exception error)=>new(feature,error is FileNotFoundException or DirectoryNotFoundException?ReadinessState.Missing:ReadinessState.Error,"This feature is unavailable. Restore matching application files or correct its configured location, then recheck. Existing prepared projects and native stills remain available.",ReadinessAction.Instructions,error.Message);
 internal static async Task ValidateMaterialsAsync(string root,CancellationToken token)
 {
  using var json=ReplayPreparationPaths.ReadJson(Path.Combine(root,"manifest.json"),4*1024*1024);var data=json.RootElement;
  if(data.GetProperty("schema").GetString()!="mvm-photographic-materials-1")throw new InvalidDataException("Unsupported photographic material schema.");
  var materials=data.GetProperty("materials");if(materials.ValueKind!=JsonValueKind.Object||!materials.EnumerateObject().Any())throw new InvalidDataException("Photographic materials are empty.");
  var count=0;
  foreach(var family in materials.EnumerateObject())
  {
   token.ThrowIfCancellationRequested();if(++count>1024)throw new InvalidDataException("Photographic material count exceeds its limit.");
   var entry=family.Value;
   if(entry.TryGetProperty("tileMeters",out var tile)&&(!tile.TryGetDouble(out var value)||!double.IsFinite(value)||value<=0))throw new InvalidDataException("Material tile size must be positive metres.");
   foreach(var key in new[]{"diffuse","normal_gl","roughness","height"})if(entry.TryGetProperty(key,out var file))
   {
    var relative=file.GetString();if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative))throw new InvalidDataException("Photographic material paths must be relative.");
    var path=ReplayPreparationPaths.Inside(root,relative);var pin=entry.GetProperty("sha256").GetProperty(relative).GetString();
    if(!ReplayPreparationPaths.IsSha(pin)||!string.Equals(await ReplayPreparationPaths.HashAsync(path,token),pin,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Photographic material pin failed: "+relative);
   }
  }
 }
}

// One owned, bounded background process. Only feature APIs are called; there is no render or scene export.
static class BlenderDependencyProbe
{
 internal static ProcessStartInfo StartInfo(string blender,string script,string directory)
 {
  var expression="import bpy,json,runpy,struct; m=runpy.run_path("+JsonSerializer.Serialize(script)+"); d=m['configure_device'](bpy.context.scene,'auto'); assert hasattr(bpy.ops.import_scene,'gltf'), 'glTF importer is unavailable'; print('MVM_BLENDER_PROBE '+json.dumps(dict(version=bpy.app.version_string,bits=struct.calcsize('P')*8,**d)))";
  var start=new ProcessStartInfo(blender){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=directory};
  foreach(var arg in new[]{"--background","--factory-startup","--disable-autoexec","--python-exit-code","1","--python-expr",expression})start.ArgumentList.Add(arg);
  foreach(var key in new[]{"TEMP","TMP","BLENDER_USER_CONFIG","CUDA_CACHE_PATH","OPTIX_CACHE_PATH","PYTHONPYCACHEPREFIX"})start.Environment[key]=directory;
  return start;
 }
 internal static async Task<BlenderFinding> RunAsync(string blender,string script,string root,CancellationToken token)
 {
  using var storage=new PhotographicStorage(root);using var work=storage.CreateJob();
  using var process=new Process{StartInfo=StartInfo(blender,script,work.Directory)};
  token.ThrowIfCancellationRequested();if(!process.Start())throw new IOException("Blender's dependency check could not start.");
  using var kill=token.Register(()=>{try{if(!process.HasExited)process.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}});
  var stdout=DrainAsync(process.StandardOutput);var stderr=DrainAsync(process.StandardError);
  try
  {
   await process.WaitForExitAsync(token);var output=await stdout;var errors=await stderr;token.ThrowIfCancellationRequested();
   await File.WriteAllTextAsync(Path.Combine(work.Directory,"probe.stdout.log"),output,token);await File.WriteAllTextAsync(Path.Combine(work.Directory,"probe.stderr.log"),errors,token);
   if(process.ExitCode!=0)throw new InvalidOperationException("Blender/Cycles feature check failed (exit "+process.ExitCode+"). "+errors+"\n"+output);
   var line=output.Split('\n').LastOrDefault(s=>s.StartsWith("MVM_BLENDER_PROBE ",StringComparison.Ordinal))??throw new InvalidDataException("Blender returned no feature result.");
   using var json=JsonDocument.Parse(line[18..]);var r=json.RootElement;
   return new(r.GetProperty("version").GetString()??"unknown",r.GetProperty("bits").GetInt32(),r.GetProperty("backend").GetString()??"unknown",r.GetProperty("devices").EnumerateArray().Select(d=>d.GetString()??"unknown").ToArray(),r.GetProperty("hardwareAccelerated").GetBoolean());
  }
  finally
  {
   try{if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));}finally{work.Cancel();}
   await Task.WhenAll(stdout,stderr).WaitAsync(TimeSpan.FromSeconds(2));
  }
 }
 static async Task<string> DrainAsync(StreamReader reader)
 {
  var text=new StringBuilder();var buffer=new char[2048];int read;while((read=await reader.ReadAsync(buffer))>0){text.Append(buffer,0,read);if(text.Length>32*1024)text.Remove(0,text.Length-32*1024);}
  return text.ToString();
 }
}

// Rechecks retire earlier work before starting the next probe and cannot publish a stale result.
sealed class ReadinessSession(Func<CancellationToken,Task<ReadinessSnapshot>> snapshot) : IAsyncDisposable
{
 readonly SemaphoreSlim serial=new(1);readonly object sync=new();readonly List<Task> pending=[];CancellationTokenSource? current;long generation;bool closed;
 internal Task RecheckAsync(Action<ReadinessSnapshot> publish)
 {
  lock(sync){if(closed)return Task.CompletedTask;current?.Cancel();var stop=new CancellationTokenSource();current=stop;var id=++generation;var task=RunAsync(id,stop,publish);pending.Add(task);return task;}
 }
 async Task RunAsync(long id,CancellationTokenSource stop,Action<ReadinessSnapshot> publish)
 {
  try{await serial.WaitAsync(stop.Token);try{var result=await snapshot(stop.Token);lock(sync)if(!closed&&generation==id&&!stop.IsCancellationRequested)publish(result);}finally{serial.Release();}}
  catch(OperationCanceledException)when(stop.IsCancellationRequested){}
  finally{lock(sync){if(ReferenceEquals(current,stop))current=null;stop.Dispose();}}
 }
 public async ValueTask DisposeAsync()
 {
  Task[] tasks;lock(sync){closed=true;++generation;current?.Cancel();tasks=pending.ToArray();}
  try{await Task.WhenAll(tasks);}finally{lock(sync){current?.Dispose();current=null;}}
 }
}
