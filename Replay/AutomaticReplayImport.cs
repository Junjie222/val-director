using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace ValorantMvm;

// Owns preparation for the application lifetime, rather than the lifetime of the Home window.
// Publishing only refreshes discovery. The open project's active pack and renderer stay untouched.
static class AutomaticReplayImport
{
 static volatile ReplayPreparationService? service;
 internal const string MissingToolsReason="This copy of Valorant Director has no replay tools, so it cannot read demos yet. A plain source build does not include them: make a full build with tools/Build-Release.ps1, or use a release zip. Open Setup or the building guide for the steps.";
 internal static bool MissingTools=>!File.Exists(Path.Combine(AppContext.BaseDirectory,"replay-tools","preparation-tools.json"));
 internal static string? UnavailableReason=>service is null?(unavailable??(MissingTools?MissingToolsReason:null)):null;
 static long revision;
 static int rendering, pauses, userPaused;
 static string? unavailable;
 static CancellationTokenSource? recoveryStop;
 static Task cacheRecovery=Task.CompletedTask;
 static readonly System.Collections.Concurrent.ConcurrentDictionary<string,ReplayPreparationRecovery.CachedSource> cachedSources=new(StringComparer.OrdinalIgnoreCase);
 static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> accepted=new(StringComparer.OrdinalIgnoreCase);
 internal static long Revision=>Interlocked.Read(ref revision);
 internal static long PollInstalledPacks(Func<bool>? canRefresh)
 {
  if(ReplayPacks.RefreshInstalledPacks(canRefresh))return Interlocked.Increment(ref revision);
  return Revision;
 }
 internal static string CacheRoot=>PreparationStorage.CacheRoot(AppContext.BaseDirectory);
 internal static void Start(Application application,string? sourceFolder=null)
 {
  if(service is not null)return;
  var bundle=Path.Combine(AppContext.BaseDirectory,"replay-tools","preparation-tools.json");
  if(!File.Exists(bundle)){unavailable=MissingToolsReason;return;}
  try
  {
   var worker=new ReplayPreparationService(new ReplayPreparationOptions
   {
    AppRoot=AppContext.BaseDirectory,WorkspaceRoot=PreparationStorage.ResolveRoot(AppContext.BaseDirectory),SourceFolder=sourceFolder??DemoDiscovery.DefaultFolder,CacheRoot=CacheRoot,BundleManifestPath=bundle,
    AutoQueueNewFiles=false,
    InventoryProvider=()=>AutomaticReplayInventory.Create(AppContext.BaseDirectory),
    ValidatePublishedPackAsync=ValidatePackBytesAsync,
    IsInstalledReplaySha=sha=>ReplayPacks.ForSha(sha) is { } pack&&(pack.BuiltIn||pack.Root is { } root&&!IsCached(root)&&!PreparedByThisVersion(sha)),
    ResourceGate=Resources,RunningGate=RunningResources(()=>HostMemory.Read()?.Available,()=>DateTime.UtcNow)
   });
   worker.Changed+=_=>
   {
    if(!ReferenceEquals(service,worker))return;
    var removed=false;
    foreach(var publication in accepted)
     if(!worker.IsCurrentPublication(publication.Key,publication.Value))removed|=accepted.TryRemove(publication);
    if(removed)ReplayPacks.RediscoverInventory();Interlocked.Increment(ref revision);
   };
   worker.InventoryChanged+=()=>
   {
    if(!ReferenceEquals(service,worker))return;
    ReplayPacks.RediscoverInventory();Interlocked.Increment(ref revision);
   };
   worker.Published+=(manifest,pin)=>
   {
    if(!ReferenceEquals(service,worker)||!worker.IsCurrentPublication(manifest,pin))return;
    manifest=Path.GetFullPath(manifest);accepted[manifest]=pin;
    if(!ReferenceEquals(service,worker)||!worker.IsCurrentPublication(manifest,pin))
    {accepted.TryRemove(new KeyValuePair<string,string>(manifest,pin));return;}
    ReplayPacks.RediscoverInventory();Interlocked.Increment(ref revision);
   };
   service=worker;if(UserPaused)worker.SetUserPaused(true);recoveryStop=new();application.Exit+=(_,_)=>Stop();worker.Start();
   cacheRecovery=RecoverPublishedSourcesAsync(worker,recoveryStop.Token);
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or InvalidOperationException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
  {unavailable="Automatic preparation could not start: "+error.Message;}
 }
 internal static bool IsCached(string path)=>PreparationStorage.RecoveryRoots(AppContext.BaseDirectory).Any(root=>PreparationStorage.Contains(root,path));
 internal static bool IsCurrentRunAcceptedSha(string sha)=>PreparationStorage.AvailableRoot(AppContext.BaseDirectory) is { } workspace&&TryGetAcceptedPin(Path.Combine(workspace,"prepared-replays","packs",sha,"replay-manifest.json"),out _);
 internal static bool IsCurrentRunAcceptedSha(string sha,string manifestPin)=>
  PreparationStorage.AvailableRoot(AppContext.BaseDirectory) is { } workspace&&TryGetAcceptedPin(Path.Combine(workspace,"prepared-replays","packs",sha,"replay-manifest.json"),out var current)&&string.Equals(current,manifestPin,StringComparison.OrdinalIgnoreCase);
 static bool TryGetAcceptedPin(string manifest,out string pin)
 {
  if(accepted.TryGetValue(manifest,out var current)&&(service?.IsCurrentPublication(manifest,current)??true))
  {pin=current;return true;}
  pin="";return false;
 }
 internal static void Stop(){recoveryStop?.Cancel();recoveryStop=null;service?.Dispose();accepted.Clear();service=null;cachedSources.Clear();ReplayPacks.Rediscover();}
 internal static void Restart(Application? application){Stop();if(application is not null)Start(application);}
 static async Task RecoverPublishedSourcesAsync(ReplayPreparationService worker,CancellationToken cancellationToken)
 {
  try
  {
   foreach(var cache in PreparationStorage.RecoveryRoots(AppContext.BaseDirectory))
   {
   var recovery=await ReplayPreparationRecovery.FindCachedSourcesAsync(cache,cache,cancellationToken).ConfigureAwait(false);
   if(cancellationToken.IsCancellationRequested||!ReferenceEquals(service,worker))return;
   foreach(var source in recovery.Sources)if(cachedSources.TryAdd(source.Sha256,source)&&!IsCurrentRunAcceptedSha(source.Sha256))worker.Enqueue(source.SourcePath);
   }
   Interlocked.Increment(ref revision);
  }
  catch(OperationCanceledException)when(cancellationToken.IsCancellationRequested){}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
  {unavailable="Cached replay copies could not be checked: "+error.Message;Interlocked.Increment(ref revision);}
 }
 // Cached input candidates are shown as queued/checking. Only Published after the actual CPU
 // loaders can make their pack discoverable; recovery never activates a replay or changes a project.
 internal static IEnumerable<DemoInfo> RecoveringCards()
 {
  foreach(var source in cachedSources.Values.OrderBy(x=>x.Sha256,StringComparer.OrdinalIgnoreCase))
  {
   if(IsCurrentRunAcceptedSha(source.Sha256))continue;
   var item=Find(source.SourcePath);
   yield return CheckingCard(source.SourcePath,source.Sha256,item);
  }
 }
 // The saved copy inside a prepared match is called replay.vrf; the list shows the name the file had.
 static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> originalNames=new(StringComparer.OrdinalIgnoreCase);
 internal static string FileName(string path)=>!string.Equals(Path.GetFileName(path),"replay.vrf",StringComparison.OrdinalIgnoreCase)?Path.GetFileName(path):originalNames.GetOrAdd(path,_=>
 {
  try
  {
   using var manifest=ReplayPreparationPaths.ReadJson(Path.Combine(Path.GetDirectoryName(path)!,"replay-manifest.json"),4*1024*1024);
   return manifest.RootElement.GetProperty("replay").TryGetProperty("source",out var source)&&source.ValueKind==JsonValueKind.String&&Path.GetFileName(source.GetString()) is {Length:>0} name?name:Path.GetFileName(path);
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException){return Path.GetFileName(path);}
 });
 // What the prepared match says about itself, for the list only; it opens once the check has accepted it.
 static readonly System.Collections.Concurrent.ConcurrentDictionary<string,(string Title,string Subtitle,string? Map,(string Label,string Value)[] Facts)> described=new(StringComparer.OrdinalIgnoreCase);
 internal static DemoInfo CheckingCard(string source,string sha,ReplayPreparationItem? item)
 {
  var (title,subtitle,map,facts)=described.GetOrAdd(source,_=>
  {
   try
   {
    var pack=ReplayPacks.ReadReplay(Path.Combine(Path.GetDirectoryName(source)!,"replay-manifest.json"));var card=StudioLauncher.Card(pack,source);return (pack.MapName,card.Subtitle,pack.MapName,card.Facts.ToArray());
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
   {return ("Saved replay copy","Checking the prepared match",null,[("SHA-256",sha[..12]+"…")]);}
  });
  var message=item is { } known&&(known.State is ReplayPreparationState.Preparing or ReplayPreparationState.WaitingForResources or
   ReplayPreparationState.Failed or ReplayPreparationState.Cancelled or ReplayPreparationState.UnsupportedVersion or
   ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets)&&!string.IsNullOrWhiteSpace(known.Message)
   ?known.Message:"This match was read before. Director checks it again and keeps the old match ready until then.";
  return new(source,title,subtitle,facts,false,message)
   {Sha256=sha,Map=map,Rechecked=true,PreparationState=item?.State??ReplayPreparationState.Queued};
 }
 internal static Task<string?> ResolveSavedReplayAsync(string sha,string? pathHint,Action<ReplayPreparationItem?>? progress,CancellationToken cancellationToken)=>
  Task.Run(()=>ResolveSavedReplayCoreAsync(sha,pathHint,progress,cancellationToken),cancellationToken);
 static async Task<string?> ResolveSavedReplayCoreAsync(string sha,string? pathHint,Action<ReplayPreparationItem?>? progress,CancellationToken cancellationToken)
 {
  if(!ReplayPreparationPaths.IsSha(sha))throw new InvalidDataException("The saved project's replay identity is malformed.");
  var existing=await Task.Run(()=>ReplayPacks.ForSha(sha),cancellationToken).ConfigureAwait(false);
  if(existing is not null)return await ResolveAcceptedSourceAsync(existing,pathHint,cancellationToken).ConfigureAwait(false);
  var worker=service;if(worker is null)return null;
  await cacheRecovery.WaitAsync(cancellationToken).ConfigureAwait(false);
  cancellationToken.ThrowIfCancellationRequested();
  existing=await Task.Run(()=>ReplayPacks.ForSha(sha),cancellationToken).ConfigureAwait(false);
  if(existing is not null)return await ResolveAcceptedSourceAsync(existing,pathHint,cancellationToken).ConfigureAwait(false);
  ReplayPreparationRecovery.CachedSource? source=null;
  Exception? cacheFailure=null;
  // A worker can be replacing its own cache directory. Its accepted publication will be
  // rehashed by WaitForShaAsync. Otherwise inspect the current disk, including in-session repairs.
  var joinPreparation=cachedSources.TryGetValue(sha,out var cached)&&worker.Snapshot.Items.Any(item=>
   item.State==ReplayPreparationState.Preparing&&string.Equals(item.Sha256,sha,StringComparison.OrdinalIgnoreCase)&&
   string.Equals(item.SourcePath,cached.SourcePath,StringComparison.OrdinalIgnoreCase));
  if(joinPreparation)source=cached;
  else
  {
   foreach(var cache in PreparationStorage.RecoveryRoots(AppContext.BaseDirectory))
   {
    try{source=await ReplayPreparationRecovery.FindCachedSourceAsync(cache,cache,sha,cancellationToken).ConfigureAwait(false);if(source is not null)break;}
    catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException){cacheFailure=error;}
   }
  }
  string? input=source?.SourcePath;
  if(input is null&&!string.IsNullOrWhiteSpace(pathHint)&&string.Equals(Path.GetExtension(pathHint),".vrf",StringComparison.OrdinalIgnoreCase)&&File.Exists(pathHint))
  {var pin=await ReplayPreparationPaths.HashAsync(pathHint,cancellationToken).ConfigureAwait(false);if(string.Equals(pin,sha,StringComparison.OrdinalIgnoreCase))input=pathHint;}
  if(input is null)
  {
   if(cacheFailure is not null)throw new InvalidDataException("The saved replay copy is blocked: "+cacheFailure.Message,cacheFailure);
   return null;
  }
  if(source is not null)cachedSources[sha]=source;
  progress?.Invoke(new(input,sha,ReplayPreparationState.Queued,"queued","Validating the saved project's replay before opening it."));
  cancellationToken.ThrowIfCancellationRequested();
  if(joinPreparation)worker.Enqueue(input);else worker.EnqueueSavedReplay(input,sha);
  Interlocked.Increment(ref revision);
  return await ReplayPreparationRecovery.WaitForShaAsync(sha,()=>ReplayPacks.ForSha(sha)?.ReplayPath,()=>worker.Snapshot,progress,cancellationToken).ConfigureAwait(false);
 }
 static async Task<string> ResolveAcceptedSourceAsync(ReplayPack pack,string? pathHint,CancellationToken cancellationToken)
 {
  if(pack.Root is not { } root||!IsCached(root))return pack.ReplayPath;
  async Task<bool> MatchesAsync(string path)
  {
   try
   {
    return new FileInfo(path).Length==pack.ReplayBytes&&
     string.Equals(await ReplayPreparationPaths.HashAsync(path,cancellationToken).ConfigureAwait(false),pack.ReplaySha256,StringComparison.OrdinalIgnoreCase);
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException){return false;}
  }
  if(await MatchesAsync(pack.ReplayPath).ConfigureAwait(false))return pack.ReplayPath;
  // Studio resolves the verified original's SHA to the same accepted match pack.
  if(!string.IsNullOrWhiteSpace(pathHint)&&!string.Equals(pathHint,pack.ReplayPath,StringComparison.OrdinalIgnoreCase)&&
     await MatchesAsync(pathHint).ConfigureAwait(false))return pathHint;
  cancellationToken.ThrowIfCancellationRequested();
  throw new InvalidDataException("The prepared replay copy is missing or changed. Locate the exact original replay to reopen this project.");
 }
 internal static Task<object> ValidatePackAsync(string manifest)=>ValidatePackBytesAsync(manifest,null);
 static Task<object> ValidatePackBytesAsync(string manifest,byte[]? bytes)=>Task.Run<object>(()=>
 {
  var pack=bytes is null?ReplayPacks.ReadReplay(manifest):ReplayPacks.ReadReplayBytes(manifest,bytes);
  var match=MatchData.Load(pack.MatchDirectory,pack);var shots=ShotEvents.Load(pack.MatchDirectory,pack);
  pack.AgentSelection?.ValidateRoster(match.Players);
  var effects=pack.RecordedEffects is { } layer?RecordedAbilityEffects.LoadWithMatch(layer,pack,match):null;
  if(effects is not null&&effects.Effects.Any(effect=>match.IndexOfGuid(effect.CharacterGuid)!=effect.Player))
   throw new InvalidDataException("Recorded ability effect owners differ from the prepared match roster.");
  return new{Schema="mvm-prepared-replay-desktop-check-1",Status="passed",pack.ReplaySha256,pack.MapCodename,match.DurationMs,
   Players=match.Players.Count,Rounds=match.Rounds.Count,Kills=match.Kills.Count,match.TrackSamples,Shots=shots.All.Count,shots.ImpactCount,
   RecordedEffectEvents=effects?.Effects.Count,RecordedEffectResourceSamples=effects?.Resources.Count,
   Basis="Actual desktop CPU loaders; no pack activation, window, map upload or GPU rendering"};
 });
 internal static ReplayPreparationItem? Find(string path,string? sha=null)
 {
  if(service is null)return null;
  var items=service.Snapshot.Items;
  var full=Path.GetFullPath(path);
  return items.FirstOrDefault(x=>string.Equals(x.SourcePath,full,StringComparison.OrdinalIgnoreCase))??
   (sha is {Length:>0}?items.FirstOrDefault(x=>string.Equals(x.Sha256,sha,StringComparison.OrdinalIgnoreCase)):null);
 }
 internal static Func<string,(double Done,string Step)?>? ProgressForChecks {get;set;}
 internal static ReplayPreparationEstimate? Estimate(string path)
 {
  if(ProgressForChecks is { } fixture)return fixture(path) is { } now?new(true,now.Done,now.Step,TimeSpan.Zero,TimeSpan.Zero,0,0,TimeSpan.Zero):null;
  return service?.Estimate(Path.GetFullPath(path));
 }
 internal static ReplayPreparationEstimate? QueueSummary()=>service?.Summary();
 internal static (double Done,string Step)? Progress(string path)=>Estimate(path) is {Active:true} now?(now.Done,now.Step):null;
 internal static DemoInfo Update(DemoInfo demo)
 {
  var item=Find(demo.Path,demo.Sha256);if(item is null)return demo;
  if(item.Sha256 is { } sha&&ReplayPacks.ForSha(sha) is { } pack)return StudioLauncher.Card(pack,demo.Path);
  return demo with{Supported=false,NeedsRead=false,UnsupportedReason=item.Message,PreparationState=item.State,InspectionPending=false,Sha256=item.Sha256??demo.Sha256};
 }
 internal static byte[]? ReadAcceptedPublication(string manifest)
 {
  try
  {
   manifest=Path.GetFullPath(manifest);
   if(!TryGetAcceptedPin(manifest,out var pin))return null;
   var directory=Path.GetDirectoryName(manifest)!;var sha=Path.GetFileName(directory);
   if(!ReplayPreparationPaths.IsSha(sha)||!string.Equals(directory,Path.Combine(CacheRoot,"packs",sha),StringComparison.OrdinalIgnoreCase))return null;
   using var bundle=ReplayPreparationPaths.ReadJson(Path.Combine(AppContext.BaseDirectory,"replay-tools","preparation-tools.json"),256*1024);
   var version=bundle.RootElement.GetProperty("version").GetString();
   if(!ReplayPreparationProcess.IsValidToken(version))return null;
   var formatVersion=ReplayPreparationProcess.FormatVersion(bundle.RootElement);
   var bytes=ReplayPreparationPaths.ReadBytes(manifest,4*1024*1024);
   if(!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)),pin,StringComparison.OrdinalIgnoreCase))return null;
   string packVersion;
   using(var packDoc=JsonDocument.Parse(bytes,new(){MaxDepth=48}))
   {
    var packRoot=packDoc.RootElement;
    if(!ReplayPreparationService.IsCompatiblePackFormat(packRoot,formatVersion))return null;
    if(!packRoot.TryGetProperty("source_sha256",out var srcSha)||srcSha.ValueKind!=JsonValueKind.String||!string.Equals(srcSha.GetString(),sha,StringComparison.OrdinalIgnoreCase)||
     !packRoot.TryGetProperty("replay_sha256",out var repSha)||repSha.ValueKind!=JsonValueKind.String||!string.Equals(repSha.GetString(),sha,StringComparison.OrdinalIgnoreCase)||
     !packRoot.TryGetProperty("parser_completed",out var parsed)||parsed.ValueKind!=JsonValueKind.True||
     !packRoot.TryGetProperty("parser_diagnostics",out var diag)||diag.ValueKind!=JsonValueKind.Number||diag.GetInt32()!=0||
     !packRoot.TryGetProperty("tool_version",out var toolElement)||toolElement.ValueKind!=JsonValueKind.String||!ReplayPreparationProcess.IsValidToken(toolElement.GetString()))return null;
    packVersion=toolElement.GetString()!;
   }
   var records=Path.Combine(CacheRoot,"records");
   var receiptVersion=string.Equals(packVersion,version,StringComparison.Ordinal)?version!:packVersion;
   var receipt=ReplayPreparationPaths.Inside(records,sha+"-"+receiptVersion+".json");
   using var document=ReplayPreparationPaths.ReadJson(receipt,128*1024);
   var result=document.RootElement.Deserialize<ReplayPreparationWorkerResult>(ReplayPreparationJson.Options);
   if(result is not {Status:"ready",ParserCompleted:true,ParserDiagnostics:0}||result.ToolVersion!=receiptVersion||result.SourceSha256!=sha||
    !string.Equals(Path.GetFullPath(result.PublishedManifestPath??""),manifest,StringComparison.OrdinalIgnoreCase)||
    !string.Equals(result.PublishedManifestSha256,pin,StringComparison.OrdinalIgnoreCase))return null;
   return TryGetAcceptedPin(manifest,out var current)&&string.Equals(current,pin,StringComparison.OrdinalIgnoreCase)?bytes:null;
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException){return null;}
 }
 internal static DemoInfo Pending(string path,string sha,bool enqueue=false)
 {
  if(enqueue)service?.RequestRead(path,prioritize:true);
  var item=Find(path,sha);var missing=service is null&&MissingTools;
  var facts=UnreadFacts(path,sha,out var subtitle);
  if(item is not null)
   return new(path,Path.GetFileName(path),subtitle,facts,false,item.Message){Sha256=sha,PreparationState=item.State};
  if(cachedSources.TryGetValue(sha,out var cached))
   return CheckingCard(cached.SourcePath,sha,null) with{Path=path};
  if(missing)
   return new(path,Path.GetFileName(path),"Replay tools are missing",facts,false,UnavailableReason??MissingToolsReason){Sha256=sha,NeedsTools=true};
  if(service is not null)
   return new(path,Path.GetFileName(path),subtitle,facts,false,"Not read yet. Choose Read replay to extract rounds, movement and abilities."){Sha256=sha,NeedsRead=true};
  return new(path,Path.GetFileName(path),subtitle,facts,false,UnavailableReason??"Replay preparation is not running."){Sha256=sha};
 }
 static IReadOnlyList<(string Label,string Value)> UnreadFacts(string path,string sha,out string subtitle)
 {
  var facts=new List<(string,string)>();subtitle="VALORANT replay";
  try
  {
   var info=new FileInfo(path);
   if(info.Exists)
   {
    var saved=info.LastWriteTime.ToString(info.LastWriteTime.Year==DateTime.Now.Year?"d MMM, HH:mm":"d MMM yyyy, HH:mm",System.Globalization.CultureInfo.InvariantCulture);
    subtitle=$"VALORANT replay · {saved}";
    facts.Add(("Saved",saved));
    facts.Add(("File",$"{info.Length/1048576d:0.0} MB"));
   }
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException){}
  facts.Add(("SHA-256",sha[..12]+"…"));
  return facts;
 }
 internal static void Read(string path)
 {
  if(UserPaused)SetUserPaused(false);
  service?.RequestRead(path,prioritize:true);
  Interlocked.Increment(ref revision);
 }
 internal static void ReadBatch(IEnumerable<string> paths)
 {
  if(UserPaused)SetUserPaused(false);
  foreach(var path in paths)service?.RequestRead(path,prioritize:false);
  Interlocked.Increment(ref revision);
 }
 internal static bool Running=>service is not null;
 internal static string Badge(ReplayPreparationState state)=>state switch
 {
  ReplayPreparationState.WaitingForFile=>"Waiting for file",ReplayPreparationState.Queued=>"Queued",
  ReplayPreparationState.Preparing=>"Preparing",ReplayPreparationState.WaitingForResources=>"Waiting for resources",
  ReplayPreparationState.NeedsMapAssets=>"Map assets needed",ReplayPreparationState.NeedsAgentAssets=>"Agent assets needed",
  ReplayPreparationState.UnsupportedVersion=>"Unsupported replay",ReplayPreparationState.Failed=>"Preparation failed",
  ReplayPreparationState.Cancelled=>"Cancelled",_=>"Ready"
 };
 internal static void Prioritize(string path){if(UserPaused)SetUserPaused(false);service?.Prioritize(path);Interlocked.Increment(ref revision);}
 internal static void Retry(string path){if(UserPaused)SetUserPaused(false);service?.Retry(path);Interlocked.Increment(ref revision);}
 // A replay prepared again keeps its receipt, so the next start goes back to it instead of the older installed pack.
 static bool PreparedByThisVersion(string sha)=>service is { } worker&&ReplayPreparationPaths.IsSha(sha)&&File.Exists(Path.Combine(CacheRoot,"records",sha+"-"+worker.ToolVersion+".json"));
 // Replays in the preparation cache are prepared again by themselves after an update; an installed pack is only offered it.
 internal static (string? Note,bool CanPrepare) Older(ReplayPack pack)
 {
  if(service is not { } worker||pack.BuiltIn||pack.Root is not { } root||IsCached(root)||pack.ToolVersion==worker.ToolVersion)return(null,false);
  var item=worker.Snapshot.Items.FirstOrDefault(x=>string.Equals(x.Sha256,pack.ReplaySha256,StringComparison.OrdinalIgnoreCase)&&x.Stage!="installed");
  return OlderNote(item?.State,item?.Message);
 }
 internal static (string? Note,bool CanPrepare) OlderNote(ReplayPreparationState? state,string? message)=>state switch
 {
  null or ReplayPreparationState.WaitingForFile or ReplayPreparationState.Cancelled=>("Prepared by an older Valorant Director. Prepare it again to add what is new.",true),
  ReplayPreparationState.Queued or ReplayPreparationState.Preparing or ReplayPreparationState.WaitingForResources=>("Being prepared again. You can keep using it meanwhile.",false),
  ReplayPreparationState.Ready=>(null,false),
  _=>("It could not be prepared again, so the older data stays in use. "+message,true)
 };
 // A read match whose map is not here: what its card says, and whether it can be set up now.
 internal static (string Text,bool CanPrepare) SetUp(ReplayPack pack)
 {
  if(service is not { } worker||pack.BuiltIn)return("",false);
  var item=worker.Snapshot.Items.FirstOrDefault(x=>string.Equals(x.Sha256,pack.ReplaySha256,StringComparison.OrdinalIgnoreCase)&&x.Stage!="installed");return SetUpNote(item?.State,item?.Message);
 }
 internal static (string Text,bool CanPrepare) SetUpNote(ReplayPreparationState? state,string? message)=>state switch
 {
  null or ReplayPreparationState.WaitingForFile or ReplayPreparationState.Cancelled or ReplayPreparationState.Ready=>(" Set up reads the match again and makes it ready to open.",true),
  ReplayPreparationState.Queued or ReplayPreparationState.Preparing or ReplayPreparationState.WaitingForResources=>(" Setting up now. "+message,false),
  _=>(" Setup did not finish. "+message,true)
 };
 internal static void PrepareAgain(string path,string sha){service?.PrepareAgain(path,sha);Interlocked.Increment(ref revision);}
 internal static void Cancel(string path){service?.Cancel(path);Interlocked.Increment(ref revision);}
 internal static long CacheSizeBytes(string? sha)
 {
  if(sha is not {Length:>0}||!ReplayPreparationPaths.IsSha(sha))return 0;
  if(PreparationStorage.AvailableRoot(AppContext.BaseDirectory) is not { } workspace)return 0;
  var cache=Path.Combine(workspace,"prepared-replays");
  long total=0;
  void AddDir(string dir)
  {
   if(!Directory.Exists(dir))return;
   try{foreach(var f in Directory.EnumerateFiles(dir,"*",SearchOption.AllDirectories))try{total+=new FileInfo(f).Length;}catch{}}
   catch{}
  }
  void AddMatching(string folder,string pattern,bool isDirectory)
  {
   if(!Directory.Exists(folder))return;
   try
   {
    var entries=isDirectory?Directory.EnumerateDirectories(folder,pattern,SearchOption.TopDirectoryOnly):Directory.EnumerateFiles(folder,pattern,SearchOption.TopDirectoryOnly);
    foreach(var e in entries.Take(128))if(isDirectory)AddDir(e);else try{total+=new FileInfo(e).Length;}catch{}
   }
   catch{}
  }
  AddDir(Path.Combine(cache,"packs",sha));
  AddDir(Path.Combine(cache,"prepared-matches",sha));
  AddMatching(Path.Combine(cache,"records"),sha+"-*",isDirectory:false);
  AddMatching(Path.Combine(cache,"history"),sha+"-*",isDirectory:true);
  AddMatching(Path.Combine(cache,"attempts"),sha[..12]+"-*",isDirectory:true);
  return total;
 }
 internal static void DeleteReplay(string path,string? sha,bool deleteCache,bool recycleSourceFile)
 {
  var full=Path.GetFullPath(path);
  if(deleteCache)
  {
   service?.Forget(full,sha);
   if(sha is {Length:>0}&&ReplayPreparationPaths.IsSha(sha))
   {
    cachedSources.TryRemove(sha,out _);
    foreach(var publication in accepted)
     if(string.Equals(Path.GetFileName(Path.GetDirectoryName(publication.Key)),sha,StringComparison.OrdinalIgnoreCase))
      accepted.TryRemove(publication);
    if(PreparationStorage.AvailableRoot(AppContext.BaseDirectory) is { } workspace)
    {
     var cache=Path.Combine(workspace,"prepared-replays");
     TryDeleteDir(workspace,Path.Combine(cache,"packs",sha));
     TryDeleteDir(workspace,Path.Combine(cache,"prepared-matches",sha));
     TryDeleteMatching(workspace,Path.Combine(cache,"records"),sha+"-*",isDirectory:false);
     TryDeleteMatching(workspace,Path.Combine(cache,"history"),sha+"-*",isDirectory:true);
     TryDeleteMatching(workspace,Path.Combine(cache,"attempts"),sha[..12]+"-*",isDirectory:true);
    }
   }
  }
  if(recycleSourceFile&&File.Exists(full))RecycleFile(full);
  if(deleteCache||recycleSourceFile)
  {
   ReplayPacks.Rediscover();
   Interlocked.Increment(ref revision);
  }
 }
 static void TryDeleteDir(string workspace,string path)
 {
  if(!Directory.Exists(path))return;
  var safe=PreparationStorage.Output(workspace,path);
  for(var i=0;i<6;i++)
  {
   try{if(Directory.Exists(safe))Directory.Delete(safe,recursive:true);return;}
   catch(Exception error)when(error is IOException or UnauthorizedAccessException){if(i==5)return;Thread.Sleep(50*(i+1));}
  }
 }
 static void TryDeleteMatching(string workspace,string folder,string pattern,bool isDirectory)
 {
  if(!Directory.Exists(folder))return;
  try
  {
   var entries=isDirectory?Directory.EnumerateDirectories(folder,pattern,SearchOption.TopDirectoryOnly):Directory.EnumerateFiles(folder,pattern,SearchOption.TopDirectoryOnly);
   foreach(var entry in entries.Take(128))
   {
    try
    {
     var safe=PreparationStorage.Output(workspace,entry);
     if(isDirectory)TryDeleteDir(workspace,safe);else File.Delete(safe);
    }
    catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException){}
   }
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
 }
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
 struct ShFileOpStruct
 {
  public nint hwnd;public uint wFunc;public string pFrom;public string? pTo;public ushort fFlags;public int fAnyOperationsAborted;public nint hNameMappings;public string? lpszProgressTitle;
 }
 [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
 static extern int SHFileOperation(ref ShFileOpStruct fileOp);
 static void RecycleFile(string path)
 {
  var op=new ShFileOpStruct{wFunc=0x0003,pFrom=path+"\0\0",fFlags=0x0040|0x0010|0x0004|0x0400};
  var code=SHFileOperation(ref op);
  if(code!=0&&File.Exists(path))throw new IOException($"Could not move \"{Path.GetFileName(path)}\" to the Recycle Bin (error {code}).");
 }
 internal static string Details(string path)
 {
  var item=Find(path);if(item is null)return unavailable??"This replay has no preparation attempt yet.";
  var lines=new List<string>{Path.GetFileName(path),Badge(item.State),item.Stage,item.Message};
  if(item.Sha256 is { } sha)lines.Add("Replay SHA-256: "+sha);
  if(item.MatchPrepared)lines.Add("Match data is prepared. Assets are checked separately.");
  if(item.ErrorDetail is { } detail)lines.Add("Technical detail: "+detail);
  if(item.DetailsDirectory is { } directory)lines.Add("Preparation folder: "+directory);
  if(item.LogPaths is { } logs)lines.AddRange(logs.Select(log=>"Log: "+log));
  if(item.UnavailableLayers is { } layers)lines.AddRange(layers.Select(layer=>"Unavailable: "+layer));
  return string.Join(Environment.NewLine,lines);
 }
 internal static bool UserPaused=>Volatile.Read(ref userPaused)!=0;
 internal static void SetUserPaused(bool paused)
 {
  var next=paused?1:0;
  var changed=Interlocked.Exchange(ref userPaused,next)!=next;
  service?.SetUserPaused(paused);
  if(changed)Interlocked.Increment(ref revision);
  if(!paused)service?.Refresh();
 }
 internal static bool Rendering=>Volatile.Read(ref rendering)!=0||Volatile.Read(ref pauses)>0;
 internal static void SetRendering(bool value)=>Interlocked.Exchange(ref rendering,value?1:0);
 internal static IDisposable PauseForRender(){Interlocked.Increment(ref pauses);service?.Refresh();return new Pause();}
 internal static Task WaitForRenderPreparationIdleAsync(CancellationToken cancellation)=>service?.WaitForIdleAsync(TimeSpan.FromSeconds(30),cancellation)??Task.CompletedTask;
 sealed class Pause:IDisposable{bool disposed;public void Dispose(){if(disposed)return;disposed=true;Interlocked.Decrement(ref pauses);service?.Refresh();}}
 // A match that is being read goes on until the PC stays nearly full; free memory dips while reading, and stopping would start the match over.
 internal static Func<ReplayPreparationResources> RunningResources(Func<ulong?> available,Func<DateTime> now)
 {
  DateTime? low=null;
  return ()=>
  {
   if(Rendering)return new(false,"Paused while rendering. Preparation resumes automatically.");
   if(available() is not { } free||free>=256UL*1024*1024){low=null;return new(true);}
   low??=now();if(now()-low<TimeSpan.FromSeconds(30))return new(true);
   low=null;return new(false,"Waiting for more free memory. Preparation resumes automatically.");
  };
 }
 internal static ReplayPreparationResources Resources()
 {
  if(Rendering)return new(false,"Paused while rendering. Preparation resumes automatically.");
  try
  {
   var workspace=PreparationStorage.ResolveRoot(AppContext.BaseDirectory);
   if(HostMemory.Read() is not { } memory)return new(false,"Waiting for an available-memory reading.");
   if(memory.Available<800UL*1024*1024)return new(false,"Waiting for more free memory. Preparation resumes automatically.");
   var disk=new DriveInfo(Path.GetPathRoot(workspace)!);
   if(disk.AvailableFreeSpace<3L*1024*1024*1024)return new(false,"Preparation needs at least 3 GB of free disk space.");
   return new(true);
  }
  catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return new(false,"Preparation workspace is unavailable: "+error.Message);}
 }
}
