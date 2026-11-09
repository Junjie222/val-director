namespace ValorantMvm;

// Read-only polling is deliberate: metadata catches moves/deletes and recovery after an inaccessible folder without
// FileSystemWatcher overflow/re-registration races. Only a stable new/changed file is hashed, on a worker thread.
sealed class DemoDiscovery(string folder,Func<string,DemoInfo> inspect,TimeSpan interval,Func<long>? revision=null,
 Func<string,string,DemoInfo>? inspectKnownSha=null) : IDisposable
{
 internal static string DefaultFolder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VALORANT","Saved","Demos");
 internal sealed record Snapshot(IReadOnlyList<DemoInfo> Demos,string Status);
 readonly record struct Stamp(long Length,long Modified,long Created);
 sealed record Entry(Stamp Stamp,DemoInfo Info,DateTime RetryAfter);
 readonly Dictionary<string,Entry> cache=new(StringComparer.OrdinalIgnoreCase);
 readonly SemaphoreSlim gate=new(1,1);
 readonly CancellationTokenSource stop=new();
 Snapshot last=new([],"Checking VALORANT's Demos folder…");
 Task? loop;
 long seenRevision=-1;
 long announcedRevision=-1;
 internal event Action<Snapshot>? Changed;
 internal void Start()=>loop??=Task.Run(async()=>
 {
  try{while(!stop.IsCancellationRequested){await ScanOnceAsync().ConfigureAwait(false);await Task.Delay(interval,stop.Token).ConfigureAwait(false);}}
  catch(OperationCanceledException)when(stop.IsCancellationRequested){}
 });
 internal async Task<Snapshot> ScanOnceAsync()
 {
  try{await gate.WaitAsync(stop.Token).ConfigureAwait(false);}catch(OperationCanceledException){return last;}
  try
  {
   if(stop.IsCancellationRequested)return last;
   var next=await Task.Run(Scan).ConfigureAwait(false);
   if(!stop.IsCancellationRequested&&(seenRevision!=announcedRevision||next.Status!=last.Status||!next.Demos.SequenceEqual(last.Demos))){announcedRevision=seenRevision;last=next;Changed?.Invoke(next);}
   return last;
  }
  finally{gate.Release();}
 }
 Snapshot Scan()
 {
  var currentRevision=revision?.Invoke()??0;
  if(currentRevision!=seenRevision)
  {
   foreach(var key in cache.Keys.ToArray()){var entry=cache[key];cache[key]=entry with{Info=entry.Info with{InspectionPending=true},RetryAfter=DateTime.MinValue};}
   seenRevision=currentRevision;
  }
  string[] paths;
  try{paths=Directory.GetFiles(folder).Where(p=>string.Equals(Path.GetExtension(p),".vrf",StringComparison.OrdinalIgnoreCase)).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();}
  catch(DirectoryNotFoundException){cache.Clear();return new([],"VALORANT's Demos folder was not found. Browse demo still works; checking automatically.");}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException){return new(last.Demos,"VALORANT's Demos folder is temporarily unavailable. Retrying automatically.");}
  var present=paths.ToHashSet(StringComparer.OrdinalIgnoreCase);foreach(var removed in cache.Keys.Where(p=>!present.Contains(p)).ToArray())cache.Remove(removed);
  var result=new List<DemoInfo>();
  foreach(var path in paths)
  {
   if(stop.IsCancellationRequested)return last;
   try
   {
    var stamp=ReadStamp(path);
    if(!cache.TryGetValue(path,out var entry)||entry.Stamp!=stamp)
    {
     entry=new(stamp,Pending(path,"Waiting for the file to finish writing; checking automatically."),DateTime.MinValue);cache[path]=entry;
    }
    else if(entry.Info.InspectionPending&&DateTime.UtcNow>=entry.RetryAfter)
    {
     DemoInfo info;
     try{info=inspectKnownSha is not null&&entry.Info.Sha256 is {Length:>0} sha?inspectKnownSha(path,sha):inspect(path);}
     catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException){info=Pending(path,"This file is busy or unavailable; retrying automatically.");}
     if(ReadStamp(path)!=stamp)info=Pending(path,"The replay changed while being read; checking again when it settles.");
     entry=new(stamp,info,DateTime.UtcNow+interval+interval);cache[path]=entry;
    }
    result.Add(entry.Info);
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
   {cache.Remove(path);result.Add(Pending(path,"This file is busy or unavailable; retrying automatically."));}
  }
  return new(result,"Watching VALORANT's Demos folder · new replays appear automatically");
 }
 static Stamp ReadStamp(string path){var file=new FileInfo(path);return new(file.Length,file.LastWriteTimeUtc.Ticks,file.CreationTimeUtc.Ticks);}
 static DemoInfo Pending(string path,string reason)=>new(path,Path.GetFileName(path),"Checking local replay",[],false,reason){InspectionPending=true};
 // Unaccepted cached copies still need their checking/error row. A previously Ready cached
 // card is hidden immediately if acceptance was revoked, before the async registry refresh.
 internal static IEnumerable<DemoInfo> CurrentRegistryCards(IEnumerable<DemoInfo> cards,Func<string,bool> isCached,Func<string,bool> isAccepted)=>
  cards.Where(d=>!isCached(d.Path)||!d.Supported||d.Sha256 is {Length:>0} sha&&isAccepted(sha));
 internal static List<DemoInfo> Merge(IEnumerable<DemoInfo> actual,IEnumerable<DemoInfo> manual,IEnumerable<DemoInfo> bundled)
 {
  var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var hashes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var result=new List<DemoInfo>();
  foreach(var demo in actual.Concat(manual).Concat(bundled))
  {if(!paths.Add(Path.GetFullPath(demo.Path)))continue;if(demo.Sha256 is {Length:>0} sha&&!hashes.Add(sha))continue;result.Add(demo);}
  return result;
 }
 internal static DemoInfo? Select(IReadOnlyList<DemoInfo> demos,DemoInfo? selected)=>
  demos.FirstOrDefault(d=>d.Supported&&selected is not null&&string.Equals(d.Path,selected.Path,StringComparison.OrdinalIgnoreCase))??
  demos.FirstOrDefault(d=>d.Supported&&selected?.Sha256 is {Length:>0} sha&&string.Equals(d.Sha256,sha,StringComparison.OrdinalIgnoreCase))??demos.FirstOrDefault(d=>d.Supported);
 public void Dispose()=>stop.Cancel();
}
