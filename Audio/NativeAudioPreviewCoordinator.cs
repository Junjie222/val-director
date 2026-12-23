using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
namespace ValorantMvm;

// The dispatcher owns transport state. Exactly one worker writes bounded chunks; two transports can pre-open current/next WAVs.
sealed class NativeAudioPreviewCoordinator:IDisposable
{
 const int ChunkSeconds=10,OutputRate=48_000,MaxChunks=3,PrefetchMilliseconds=3000;
 readonly Dispatcher dispatcher;
 readonly Dictionary<long,Chunk> chunks=[];
 readonly HashSet<string> ownedFiles=new(StringComparer.OrdinalIgnoreCase);
 readonly List<(long Time,NativeAudioListenerFrame? Frame)> listenerHistory=[];bool historyTruncated;long listenerEpoch;
 NativeReplayAudioSession? session;NativeAudioListenerContext? listener;Chunk? active,standby;Pending? pending;long generation,useClock,lastListenerChange;long? desired;
 bool transportPlaying,folderMade;long replayTimeMs;double playbackRate=1;int disposed;string? problem;string identity="",sessionIdentity="";
 internal event Action? Changed;
 internal string CacheDirectory {get;}
 internal string? Problem=>problem??active?.Transport?.Problem;
 internal bool IsPlaying=>active?.Transport?.IsPlaying??false;
 internal bool Preparing=>pending is not null;
 internal int CachedChunkCount=>chunks.Count;
 internal int OwnedChunkFileCount=>ownedFiles.Count;
 internal long ChunksPrepared {get;private set;}
 internal NativeReplayAudioSession? Session=>session;
 internal NativeAudioWaveRenderResult? CurrentRender=>active?.Result;
 internal IReadOnlyList<NativeAudioDiagnostic> Diagnostics=>session?.Diagnostics??Array.Empty<NativeAudioDiagnostic>();
 // The folder for prepared sound: in the workspace, or in the user's own folder when there is none. It is made when the first sound is prepared.
 internal static string CacheRoot(string appRoot)=>Path.Combine(PreparationStorage.AvailableRoot(appRoot)??Path.Combine(LinkPaths.Local,"VALORANT Movie Maker"),"native-audio-preview-cache");

 sealed class Chunk(NativeAudioWaveRenderResult result,long start,long end)
 {
  internal readonly NativeAudioWaveRenderResult Result=result;
  internal readonly long Start=start,End=end;
  internal ReplayAudioPreview? Transport;
  internal long Used;
 }
 sealed class Pending
 {
  internal AudioMix Mix {get;init;}=AudioMix.Default;
  readonly object gate=new();readonly CancellationTokenSource stop=new();bool finished;
  internal readonly long Generation,Start,End;
  internal readonly NativeReplayAudioSession Session;
  internal readonly NativeAudioListenerContext? Listener;
  internal readonly string Path;
  internal readonly CancellationToken Token;
  internal Task Work=Task.CompletedTask;
  internal Pending(long generation,NativeReplayAudioSession session,long start,long end,string path,NativeAudioListenerContext? listener){Generation=generation;Session=session;Start=start;End=end;Path=path;Listener=listener;Token=stop.Token;}
  internal void Cancel(){lock(gate){if(finished)return;try{stop.Cancel();}catch(ObjectDisposedException){finished=true;}}}
  internal void Finish(){lock(gate){if(finished)return;finished=true;stop.Dispose();}}
 }

 internal NativeAudioPreviewCoordinator(Dispatcher dispatcher,string cacheRoot)
 {
  ArgumentNullException.ThrowIfNull(dispatcher);dispatcher.VerifyAccess();this.dispatcher=dispatcher;
  if(!Path.IsPathFullyQualified(cacheRoot))throw new ArgumentException("Use a full native audio cache path.",nameof(cacheRoot));
  CacheDirectory=Path.Combine(Path.GetFullPath(cacheRoot),"native-preview-"+Guid.NewGuid().ToString("N"));
 }
 AudioMix mix=AudioMix.Default;
 // New levels make every prepared window stale; they are prepared again at the playhead.
 internal AudioMix Mix=>mix;
 internal void SetMix(AudioMix value){Verify();if(value==mix)return;mix=value;generation++;pending?.Cancel();desired=null;ClearChunks();Changed?.Invoke();}
 internal void SetSession(NativeReplayAudioSession? value)
 {
  Verify();if(ReferenceEquals(session,value))return;generation++;pending?.Cancel();desired=null;ClearChunks();session=value;transportPlaying=false;problem=null;replayTimeMs=0;playbackRate=1;
  listener=null;listenerHistory.Clear();historyTruncated=false;listenerEpoch++;sessionIdentity=value is null?"":Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|",value.ReplaySha256,value.ReplayBuild,value.ManifestSha256,value.BankSha256,value.CapturedEventsSha256,value.WeaponBankSha256,value.GunfireSha256,value.ResolutionPolicyId,value.ListenerPolicyId,value.TimelineSampleRate,OutputRate)))).ToLowerInvariant();identity=sessionIdentity;Changed?.Invoke();
 }
 internal void Update(bool playing,long timeMs,double rate,bool forceSeek=false)=>UpdateListenerAware(playing,timeMs,rate,forceSeek,null);
 internal void UpdateListenerAware(bool playing,long timeMs,double rate,bool forceSeek,NativeAudioListenerContext? listenerContext,bool resetListenerEpoch=true)
 {
  // Media transport resync on resume/rate changes must preserve the native line's start gate.
  Verify();UpdateListener(listenerContext,timeMs,forceSeek&&resetListenerEpoch);transportPlaying=playing;replayTimeMs=timeMs;playbackRate=rate;
  if(session is null||timeMs<0||!double.IsFinite(rate)||rate is <.1 or >4){PauseCore();desired=null;pending?.Cancel();return;}
  var time=checked((long)decimal.Floor(timeMs*(decimal)session.TimelineSampleRate/1000));
  if(time>=session.DurationFrames){PauseCore();desired=null;pending?.Cancel();return;}
  if(!playing&&listener?.DynamicPreview==true){PauseCore();desired=null;pending?.Cancel();return;}
  CleanRetired();var bucket=Bucket(time,session.TimelineSampleRate,WindowSeconds);
  if(active is null||active.Start!=bucket)
  {
   if(chunks.TryGetValue(bucket,out var cached))Activate(cached);
   else
   {
    PauseCore();desired=bucket;if(pending is not null&&pending.Start!=bucket)pending.Cancel();StartDesired();return;
   }
  }
  active!.Used=++useClock;active.Transport!.Update(playing,timeMs,rate,forceSeek);
  var leftMs=(active.End-time)*1000L/session.TimelineSampleRate;
  if(playing&&leftMs<=(listener?.DynamicPreview==true?300:PrefetchMilliseconds)&&active.End<session.DurationFrames)
  {
   desired=active.End;if(chunks.TryGetValue(active.End,out var next))Preopen(next);else{if(pending is not null&&pending.Start!=active.End)pending.Cancel();StartDesired();}
  }
  else if(pending is not null&&pending.Start!=active.Start){desired=null;pending.Cancel();}
 }
 int WindowSeconds=>listener?.DynamicPreview==true?1:ChunkSeconds;
 void UpdateListener(NativeAudioListenerContext? value,long timeMs,bool forceSeek)
 {
  if(value is not null&&(string.IsNullOrWhiteSpace(value.Identity)||value.Identity.Length>1024||value.Identity.Any(char.IsControl)))throw new ArgumentException("Native audio listener identity is invalid.");
  var dynamic=value?.DynamicPreview==true;
  var restart=dynamic&&(forceSeek||timeMs<replayTimeMs||Math.Abs(timeMs-replayTimeMs)>2000||listener?.DynamicPreview!=true);
  NativeAudioListenerFrame? observation=null;
  if(dynamic)
  {
   if(restart){listenerHistory.Clear();historyTruncated=false;listenerEpoch++;}
   observation=value!.ListenerAtMs(timeMs);
   // Preserve observed listener history: a range gate evaluated at a line's start must not
   // be rewritten by a later camera move. Replay seeks begin a fresh audition epoch.
   if(listenerHistory.Count==0||timeMs-listenerHistory[^1].Time>=25)listenerHistory.Add((timeMs,observation));
   if(listenerHistory.Count>8192){listenerHistory.RemoveRange(0,listenerHistory.Count-8192);historyTruncated=true;}
  }
  else if(listener?.DynamicPreview==true){listenerHistory.Clear();historyTruncated=false;}
  if(value?.Identity==listener?.Identity&&!restart)return;
  var now=Environment.TickCount64;
  // Freecam motion never synchronously mixes audio or creates an unbounded stream of workers.
  // At most one short replacement is requested per150ms; obsolete generations are cancelled.
  if(dynamic&&listener?.DynamicPreview==true&&!restart&&now-lastListenerChange<150)return;
  generation++;pending?.Cancel();desired=null;ClearChunks();listener=value;lastListenerChange=now;
  if(dynamic)
  {
   var samples=listenerHistory.ToList();if(samples[^1].Time!=timeMs)samples.Add((timeMs,observation));
   var frozen=samples.ToArray();var beforeHistoryUnknown=historyTruncated;var future=value!.ListenerAtMs;
   listener=value with{ListenerAtMs=milliseconds=>ListenerAt(milliseconds,frozen,beforeHistoryUnknown,future)};
  }
  identity=value is null?sessionIdentity:Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sessionIdentity+"|"+NativeAudioAudibility.PolicyId+"|"+value.Identity+"|"+listenerEpoch))).ToLowerInvariant();
 }
 static NativeAudioListenerFrame? ListenerAt(double time,(long Time,NativeAudioListenerFrame? Frame)[] samples,bool truncated,Func<double,NativeAudioListenerFrame?> future)
 {
  if(time<=samples[0].Time)return truncated&&time<samples[0].Time&&samples[0].Frame is {} first?first with{X=double.NaN,Y=double.NaN,Z=double.NaN}:samples[0].Frame;
  if(time==samples[^1].Time)return samples[^1].Frame;
  if(time>samples[^1].Time)return future(time);
  var low=0;var high=samples.Length-1;while(high-low>1){var mid=(low+high)/2;if(samples[mid].Time<=time)low=mid;else high=mid;}
  if(samples[low].Frame is not {} a||samples[high].Frame is not {} b||a.CharacterGuid!=b.CharacterGuid||a.Team!=b.Team)return null;
  var weight=(time-samples[low].Time)/(samples[high].Time-samples[low].Time);
  return a with{X=a.X+(b.X-a.X)*weight,Y=a.Y+(b.Y-a.Y)*weight,Z=a.Z+(b.Z-a.Z)*weight,YawDeg=a.YawDeg+Math.IEEERemainder(b.YawDeg-a.YawDeg,360)*weight};
 }
 internal void Pause(){Verify();transportPlaying=false;PauseCore();if(listener?.DynamicPreview==true){desired=null;pending?.Cancel();}}
 internal Task CancelAndWaitAsync()
 {
  Verify();transportPlaying=false;PauseCore();desired=null;pending?.Cancel();return pending?.Work??Task.CompletedTask;
 }
 void PauseCore(){active?.Transport?.Pause();standby?.Transport?.Pause();}
 void Activate(Chunk chunk)
 {
  if(!ReferenceEquals(active,chunk))
  {
   active?.Transport?.Pause();if(active is not null){active.Transport?.Dispose();active.Transport=null;}
   active=chunk;if(ReferenceEquals(standby,chunk))standby=null;
   EnsureTransport(chunk);chunk.Used=++useClock;Changed?.Invoke();
  }
 }
 void Preopen(Chunk chunk)
 {
  if(ReferenceEquals(active,chunk)||ReferenceEquals(standby,chunk))return;
  if(standby is not null){standby.Transport?.Dispose();standby.Transport=null;}
  standby=chunk;EnsureTransport(chunk);chunk.Transport!.Update(false,chunk.Start*1000L/session!.TimelineSampleRate,playbackRate,forceSeek:true);chunk.Used=++useClock;
 }
 static long Bucket(long sourceFrame,int rate,int seconds)=>sourceFrame/(rate*(long)seconds)*(rate*(long)seconds);
 void EnsureTransport(Chunk chunk)
 {
  if(chunk.Transport is not null)return;
  chunk.Transport=new ReplayAudioPreview();chunk.Transport.SetTrack(new(){FilePath=chunk.Result.WavePath,ReplayStartMs=chunk.Start*1000L/session!.TimelineSampleRate,Sha256=chunk.Result.WaveSha256});
 }
 void StartDesired()
 {
  if(Volatile.Read(ref disposed)!=0||pending is not null||session is null||desired is not { } start||chunks.ContainsKey(start))return;
  if(!MakeFolder()||!ReserveFile())return;
  var end=Math.Min(session.DurationFrames,checked(start+session.TimelineSampleRate*(long)WindowSeconds));var name=identity+"-"+mix.Key+"-"+start+".wav";var file=Path.Combine(CacheDirectory,name);
  if(ownedFiles.Contains(file)||File.Exists(file)){problem="A native audio cache file could not be released.";Changed?.Invoke();return;}
  ownedFiles.Add(file);var request=new Pending(generation,session,start,end,file,listener){Mix=mix};pending=request;request.Work=PrepareAndPostAsync(request);Changed?.Invoke();
 }
 bool MakeFolder()
 {
  if(folderMade)return true;
  try{RefuseLinks(CacheDirectory);Directory.CreateDirectory(CacheDirectory);folderMade=true;return true;}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or NotSupportedException){var text="The folder for prepared sound could not be made: "+error.Message;if(problem!=text){problem=text;Changed?.Invoke();}return false;}
 }
 async Task PrepareAndPostAsync(Pending request)
 {
  NativeAudioWaveRenderResult? result=null;Exception? error=null;
  try
  {
   var frames=checked((long)decimal.Round((request.End-request.Start)*(decimal)OutputRate/request.Session.TimelineSampleRate,0,MidpointRounding.AwayFromZero));
   result=await NativeAudioWaveRenderer.RenderAsync(request.Session,new(request.Start,request.End,OutputRate,frames){Listener=request.Listener,Mix=request.Mix},request.Path,request.Token).ConfigureAwait(false);
  }
  catch(Exception failure)when(failure is not (OutOfMemoryException or StackOverflowException)){error=failure;}
  if(Volatile.Read(ref disposed)!=0)
  {
   request.Finish();DeletePhysicalOwned(request.Path);TryRemoveDirectory();return;
  }
  try{_ = dispatcher.BeginInvoke((Action)(()=>Complete(request,result,error)));}
  catch(InvalidOperationException){request.Finish();DeletePhysicalOwned(request.Path);TryRemoveDirectory();}
 }
 void Complete(Pending request,NativeAudioWaveRenderResult? result,Exception? error)
 {
  dispatcher.VerifyAccess();if(!ReferenceEquals(pending,request)){request.Finish();DeletePhysicalOwned(request.Path);if(Volatile.Read(ref disposed)!=0)TryRemoveDirectory();return;}
  pending=null;var stale=Volatile.Read(ref disposed)!=0||request.Generation!=generation||!ReferenceEquals(request.Session,session)||request.Token.IsCancellationRequested;
  request.Finish();
  if(stale||error is not null||result is null)
  {
   DeleteOwned(request.Path);if(!stale&&error is not OperationCanceledException){problem="Native audio could not be prepared: "+(error?.Message??"No completed chunk.");desired=null;}
  }
  else
  {
   var chunk=new Chunk(result,request.Start,request.End){Used=++useClock};chunks.Add(request.Start,chunk);ChunksPrepared++;problem=null;
   var time=checked((long)decimal.Floor(replayTimeMs*(decimal)session!.TimelineSampleRate/1000));
   if(time>=chunk.Start&&time<chunk.End){Activate(chunk);chunk.Transport!.Update(transportPlaying,replayTimeMs,playbackRate,forceSeek:true);desired=null;}
   else if(active is not null&&chunk.Start==active.End)Preopen(chunk);
  }
  if(Volatile.Read(ref disposed)!=0){ClearChunks();TryRemoveDirectory();return;}
  Changed?.Invoke();StartDesired();
 }
 bool ReserveFile()
 {
  CleanRetired();
  while(ownedFiles.Count>=MaxChunks)
  {
   var victim=chunks.Values.Where(c=>!ReferenceEquals(c,active)&&!ReferenceEquals(c,standby)).MinBy(c=>c.Used);
   if(victim is null){problem="Native audio cache is waiting for an existing chunk.";return false;}
   chunks.Remove(victim.Start);victim.Transport?.Dispose();victim.Transport=null;DeleteOwned(victim.Result.WavePath);
   if(ownedFiles.Count>=MaxChunks&&!chunks.Values.Any(c=>!ReferenceEquals(c,active)&&!ReferenceEquals(c,standby))){problem="A native audio cache file could not be released.";return false;}
  }
  return true;
 }
 void ClearChunks()
 {
  foreach(var chunk in chunks.Values){chunk.Transport?.Dispose();chunk.Transport=null;DeleteOwned(chunk.Result.WavePath);}chunks.Clear();active=null;standby=null;CleanRetired();
 }
 void CleanRetired()
 {
  foreach(var file in ownedFiles.ToArray())if(pending?.Path!=file&&!chunks.Values.Any(c=>c.Result.WavePath==file))DeleteOwned(file);
 }
 void DeleteOwned(string file){if(ownedFiles.Contains(file)&&DeletePhysicalOwned(file))ownedFiles.Remove(file);}
 bool DeletePhysicalOwned(string file)
 {
  // Every caller supplies an explicit path allocated by this instance; never enumerate/delete arbitrary cache contents.
  var prefix=CacheDirectory.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;var full=Path.GetFullPath(file);
  if(!full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||Path.GetDirectoryName(full)!=CacheDirectory)return false;
  try{RefuseLinks(full);File.Delete(full);return true;}catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
 }
 static void RefuseLinks(string path)
 {
  for(var current=Path.GetFullPath(path);!string.IsNullOrEmpty(current);current=Path.GetDirectoryName(current)!)if(LinkPaths.IsLink(current))throw new IOException("Native audio cache paths may not follow links.");
 }
 void TryRemoveDirectory(){if(!folderMade)return;try{RefuseLinks(CacheDirectory);Directory.Delete(CacheDirectory,false);}catch(IOException){}catch(UnauthorizedAccessException){}}
 void Verify(){dispatcher.VerifyAccess();ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed)!=0,this);}
 public void Dispose()
 {
  dispatcher.VerifyAccess();if(Interlocked.Exchange(ref disposed,1)!=0)return;generation++;transportPlaying=false;desired=null;var previous=pending;previous?.Cancel();pending=null;if(previous is not null)DeleteOwned(previous.Path);ClearChunks();session=null;TryRemoveDirectory();
 }
}
