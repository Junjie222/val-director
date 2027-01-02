using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// A resolved policy is separate from recorded selectors. Current supported playback is explicitly reconstructed.
sealed record NativeAudioDiagnostic(string EventId,string Code);
sealed record NativeAudioRenderPlan(long ReplayStartFrame,long ReplayEndFrame,int OutputSampleRate,long ExactOutputFrames,double PlaybackRate=1)
{internal NativeAudioListenerContext? Listener {get;init;}internal AudioMix? Mix {get;init;}}
sealed record NativeAudioEvaluation(double[] InterleavedStereo,IReadOnlyList<NativeAudioDiagnostic> Diagnostics,IReadOnlyList<string> ContributingEventIds,double PeakAmplitude);

internal readonly record struct NativeAudioListenerFrame(int? CharacterGuid,char Team,double X,double Y,double Z,double YawDeg=double.NaN);
internal readonly record struct NativeAudioEmitterFrame(int CharacterGuid,char Team,double X,double Y,double Z);
internal sealed record NativeAudioListenerContext(string Identity,Func<double,NativeAudioListenerFrame?> ListenerAtMs,Func<int,double,NativeAudioEmitterFrame?> EmitterAtMs,bool DynamicPreview=false);

// Applies observed audience selectors and the native start-range gate. It deliberately does not
// invent omitted native flags, a distance falloff curve, occlusion or a selected team for freecam.
static class NativeAudioAudibility
{
 internal const string PolicyId="recorded_audience_and_start_range_reconstructed_v1";
 internal sealed record Route(int SpeakerActorGuid,bool FirstPersonOnly,bool? Self,bool? Allies,bool? Enemies,double? MaxStartRangeCm,bool Invalid=false,bool UnsupportedSpecificAudience=false,bool ThirdPersonOnly=false)
 {
  // Where the sound is when it does not move with its player: a recorded place, in the app's coordinates.
  internal (double X,double Y,double Z)? At {get;init;}
  // A sound of the match itself, for one side of it: heard everywhere, by whoever watches that side.
  internal Audience? For {get;init;}
 }
 // Team '?' = the side is not known. Usual: the one that is heard when no player, or nobody of a known side, is watched.
 internal readonly record struct Audience(char Team,bool Usual);
 internal readonly record struct Decision(bool Audible,string? Diagnostic=null);
 internal static Route Read(JsonElement raw,bool firstPersonOnly)
 {
  var speaker=raw.TryGetProperty("speaker_source",out var source)&&source.ValueKind==JsonValueKind.Object&&source.TryGetProperty("actor_guid",out var id)&&id.ValueKind==JsonValueKind.Number&&id.TryGetInt32(out var actor)?actor:0;
  bool? self=null,allies=null,enemies=null;double? range=null;var invalid=false;var specific=false;
  if(raw.TryGetProperty("recorded_selectors",out var selectors)&&selectors.ValueKind==JsonValueKind.Array)
  foreach(var field in selectors.EnumerateArray())
  {
   if(field.TryGetProperty("name",out var specificName)&&specificName.ValueKind==JsonValueKind.String&&specificName.GetString() is "ToSpecificAllies" or "SpecificAllies")
   {
    var excluded=false;
    if(field.TryGetProperty("validation_status",out var validated)&&validated.GetString()=="validated_scalar"&&field.TryGetProperty("validated_scalar",out var payload)&&payload.ValueKind==JsonValueKind.Object)
    {
     if(specificName.GetString()=="ToSpecificAllies"&&payload.TryGetProperty("kind",out var type)&&type.GetString()=="bool"&&payload.TryGetProperty("value",out var enabled)&&enabled.ValueKind==JsonValueKind.False)excluded=true;
     else if(specificName.GetString()=="SpecificAllies"&&payload.TryGetProperty("declared_count",out var count)&&count.ValueKind==JsonValueKind.Number&&count.TryGetInt32(out var n)&&n==0)excluded=true;
    }
    if(!excluded)specific=true;continue;
   }
   if(!field.TryGetProperty("name",out var name)||name.ValueKind!=JsonValueKind.String||!field.TryGetProperty("validation_status",out var status)||status.GetString()!="validated_scalar"||!field.TryGetProperty("validated_scalar",out var scalar)||scalar.ValueKind!=JsonValueKind.Object||!scalar.TryGetProperty("kind",out var kind)||!scalar.TryGetProperty("value",out var value))continue;
   var key=name.GetString();
   if(key is "ToSelf" or "ToAllies" or "ToEnemies")
   {
    if(kind.GetString()!="bool"||value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)){invalid=true;continue;}
    var flag=value.GetBoolean();var previous=key=="ToSelf"?self:key=="ToAllies"?allies:enemies;
    if(previous is {} prior&&prior!=flag)invalid=true;
    if(key=="ToSelf")self=flag;else if(key=="ToAllies")allies=flag;else enemies=flag;
   }
   else if(key is "MustBeInRangeToStart" or "Must Be in Range to Start")
   {
    if(kind.GetString() is not ("float" or "double")||value.ValueKind!=JsonValueKind.Number||!value.TryGetDouble(out var cm)||!double.IsFinite(cm)||cm<=0||cm>1_000_000){invalid=true;continue;}
    if(range is {} previous&&previous!=cm)invalid=true;range=cm;
   }
  }
  return new(speaker,firstPersonOnly,self,allies,enemies,range,invalid,specific);
 }
 internal static Decision Decide(Route route,NativeAudioListenerContext context,double startMs)
 {
  if(route.Invalid)return new(false,"invalid_native_audience_or_range");
  if(route.UnsupportedSpecificAudience)return new(false,"specific_allies_audience_unavailable");
  var listener=context.ListenerAtMs(startMs);
  if(listener is not {} at)return new(false,"listener_identity_unavailable");
  if(route.For is { } side)return(at.CharacterGuid is not null&&Known(at.Team)&&Known(side.Team)?at.Team==side.Team:side.Usual)?new(true):new(false,"announcer_of_the_other_side");
  // A sound with a place of its own needs no player there; its owner only decides which of the two views is heard.
  if(route.At is not null)
  {
   var owns=route.SpeakerActorGuid>0&&at.CharacterGuid==route.SpeakerActorGuid;
   return route.FirstPersonOnly&&!owns?new(false,"first_person_source_listener_mismatch"):route.ThirdPersonOnly&&owns?new(false,"third_person_source_listener_is_owner"):new(true);
  }
  var emitter=route.SpeakerActorGuid>0?context.EmitterAtMs(route.SpeakerActorGuid,startMs):null;
  if(emitter is not {} from||from.CharacterGuid<=0)return new(false,"emitter_identity_unavailable");
  if(route.ThirdPersonOnly)return at.CharacterGuid==from.CharacterGuid?new(false,"third_person_source_listener_is_owner"):new(true);
  if(route.FirstPersonOnly)
   return at.CharacterGuid==from.CharacterGuid?new(true):new(false,"first_person_source_listener_mismatch");
  bool? permission;
  if(at.CharacterGuid is {} guid)
  {
   if(guid==from.CharacterGuid)permission=route.Self;
   else if(route.Allies==true&&route.Enemies==true)permission=true;
   else if(Known(at.Team)&&Known(from.Team))permission=at.Team==from.Team?route.Allies:route.Enemies;
   else return new(false,"listener_alliance_unavailable");
  }
  // An authored camera is not the speaking character. Both non-self audiences must
  // be explicitly permitted; it never borrows the selected player's alliance.
  else permission=route.Allies==true&&route.Enemies==true?true:null;
  if(permission!=true)return new(false,permission==false?"recorded_audience_excluded":"listener_audience_unobserved");
  if(route.MaxStartRangeCm is {} range)
  {
   if(!Finite(at.X,at.Y,at.Z)||!Finite(from.X,from.Y,from.Z))return new(false,"recorded_start_range_position_unavailable");
   var x=at.X-from.X;var y=at.Y-from.Y;var z=at.Z-from.Z;
   if(x*x+y*y+z*z>range*range)return new(false,"recorded_start_range_excluded");
  }
  return new(true);
 }
 static bool Known(char team)=>team is 'A' or 'B';
 static bool Finite(double x,double y,double z)=>double.IsFinite(x)&&double.IsFinite(y)&&double.IsFinite(z);
}

sealed partial class NativeReplayAudioSession
{
 internal const int MaxBlockFrames=65_536;const int MaxMixedFrames=4_194_304;
 const int MaxJsonBytes=16<<20,MaxClipBytes=32<<20,MaxSourceBankBytes=64<<20,MaxBankPcmBytes=128<<20;
 // Events keep the order of their names, so a mix never depends on how they were added. The index finds the ones that touch a block.
 AudioEvent[] events=[];int[] byStart=[];long[] starts=[];double[] reach=[];
 void SetEvents(IEnumerable<AudioEvent> value)
 {
  events=[..value.OrderBy(e=>e.Id,StringComparer.Ordinal)];byStart=[..Enumerable.Range(0,events.Length).OrderBy(i=>events[i].Start)];starts=[..byStart.Select(i=>events[i].Start)];
  reach=new double[byStart.Length];var latest=double.NegativeInfinity;for(var i=0;i<reach.Length;i++)reach[i]=latest=Math.Max(latest,End(events[byStart[i]]));
 }
 double End(AudioEvent e)=>Math.Min((double?)e.Stop??double.PositiveInfinity,e.Loop?double.PositiveInfinity:e.Start+(e.Clip.Frames-e.Offset)*(double)TimelineSampleRate/e.Clip.Rate/e.Pitch);
 List<int> Touching(double firstTime,double lastTime)
 {
  int low=0,high=starts.Length;while(low<high){var mid=(low+high)/2;if(starts[mid]<=lastTime)low=mid+1;else high=mid;}
  var found=new List<int>();for(var i=low-1;i>=0&&reach[i]>firstTime;i--)if(End(events[byStart[i]])>firstTime)found.Add(byStart[i]);found.Sort();return found;
 }
 readonly IReadOnlyList<NativeAudioDiagnostic> diagnostics;
 internal string ReplaySha256 {get;}
 internal string ReplayBuild {get;}
 internal string ManifestSha256 {get;}
 internal string BankSha256 {get;private set;}
 internal string CapturedEventsSha256 {get;private set;}
 internal int TimelineSampleRate {get;}
 internal long DurationFrames {get;}
 internal string ResolutionPolicyId {get;}
 internal string ListenerPolicyId {get;}
 internal bool CaptureComplete {get;}
 internal bool ReachedEof {get;}
 internal long? CaptureCutoffDeliveryMs {get;}
 internal int CapturedEventCount {get;}
 internal int PlayableEventCount=>events.Length;
 internal IReadOnlyList<NativeAudioDiagnostic> Diagnostics=>diagnostics;
 internal JsonElement CapturedSource {get;}

 sealed record Member(string NativePath,string Language,HashSet<uint> Media,HashSet<uint> Decoded,HashSet<uint> SoundBanks,HashSet<uint> RecordedGuids);
 sealed record AudioEvent(string Id,PcmClip Clip,long Start,long? Stop,long Offset,bool Loop,double Left,double Right,double Pitch,NativeAudioAudibility.Route Route,AudioFamily Family=AudioFamily.Agents,double FarCm=0);
 // Shared bounded LRU cache for lazily decoded PCM clips (VO + weapons + effects). Keeps startup audio RAM near zero
 // while keeping actively playing clips hot in memory under a strict 64 MiB budget.
 const long MaxCachedPcmBytes=64L<<20;
 sealed record PcmBuffer(float[]? Samples,short[]? Packed,double Step,long Bytes);
 static readonly object pcmCacheLock=new();
 static readonly LinkedList<PcmClip> pcmLru=new();
 static long pcmCachedBytes;
 [ThreadStatic] static (string Path,int Offset,int Count,int Rate,int Channels)? lastReadWav;
 static void CaptureWavMetadata(string path,byte[] bytes)
 {
  lastReadWav=null;
  if(bytes.Length<44||!bytes.AsSpan(0,4).SequenceEqual("RIFF"u8)||!bytes.AsSpan(8,4).SequenceEqual("WAVE"u8))return;
  int rate=0,channels=0,offset=-1,count=0;
  for(long at=12;at+8<=bytes.Length;)
  {
   var n=BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)at+4));var data=at+8;if(n>bytes.Length-data)return;var name=bytes.AsSpan((int)at,4);
   if(name.SequenceEqual("fmt "u8)){if(n<16||BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data))!=3||BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data+14))!=32)return;channels=BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data+2));rate=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan((int)data+4));}
   else if(name.SequenceEqual("data"u8)){offset=(int)data;count=checked((int)n);}
   at=data+n+(n&1);
  }
  if(offset>=0&&channels is >=1 and <=2&&rate is >=8000 and <=192000&&count>=channels*4&&count%(channels*4)==0)
   lastReadWav=(path,offset,count,rate,channels);
 }
 sealed class PcmClip
 {
  readonly PcmBuffer? pinned;
  readonly string? sourcePath;readonly int sourceOffset,sourceCount;readonly bool packedSource;
  PcmBuffer? cached;LinkedListNode<PcmClip>? lruNode;
  internal int Rate {get;}internal int Channels {get;}internal long Frames {get;}
  internal PcmClip(float[] samples,int rate,int channels)
  {
   Rate=rate;Channels=channels;Frames=samples.Length/channels;
   if(lastReadWav is { } wav&&wav.Rate==rate&&wav.Channels==channels&&wav.Count==samples.Length*4)
   {
    lastReadWav=null;sourcePath=wav.Path;sourceOffset=wav.Offset;sourceCount=wav.Count;packedSource=false;
   }
   else pinned=new(samples,null,0,(long)samples.Length*sizeof(float));
  }
  internal PcmClip(string path,int offset,int count,int rate,int channels,bool packed)
  {
   sourcePath=path;sourceOffset=offset;sourceCount=count;packedSource=packed;Rate=rate;Channels=channels;Frames=count/(channels*4);
  }
  // The same clip in half the memory, for the many sounds of effects and skins: 16 bits a sample below its own peak.
  PcmClip(short[] packed,double step,int rate,int channels)
  {
   pinned=new(null,packed,step,(long)packed.Length*sizeof(short));Rate=rate;Channels=channels;Frames=packed.Length/channels;
  }
  internal PcmClip Pack()
  {
   if(sourcePath is not null)return packedSource?this:new(sourcePath,sourceOffset,sourceCount,Rate,Channels,true);
   if(pinned?.Samples is not { } samples)return this;
   var (small,level)=PackSamples(samples);return new(small,level,Rate,Channels);
  }
  static (short[] Packed,double Step) PackSamples(float[] samples)
  {
   double peak=0;foreach(var v in samples)peak=Math.Max(peak,Math.Abs(v));var level=peak/short.MaxValue;
   var small=new short[samples.Length];if(level>0)for(var i=0;i<small.Length;i++)small[i]=(short)Math.Round(samples[i]/level);
   return(small,level);
  }
  PcmBuffer DecodeFromFile()
  {
   var rented=ArrayPool<byte>.Shared.Rent(sourceCount);
   try
   {
    using(var file=new FileStream(sourcePath!,FileMode.Open,FileAccess.Read,FileShare.Read))
    {
     file.Seek(sourceOffset,SeekOrigin.Begin);
     file.ReadExactly(rented.AsSpan(0,sourceCount));
    }
    var sampleCount=sourceCount/4;var samples=new float[sampleCount];
    for(var i=0;i<sampleCount;i++){var v=BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(rented.AsSpan(i*4)));samples[i]=float.IsFinite(v)?v:0;}
    if(!packedSource)return new(samples,null,0,(long)sampleCount*sizeof(float));
    var (small,level)=PackSamples(samples);return new(null,small,level,(long)small.Length*sizeof(short));
   }
   finally{ArrayPool<byte>.Shared.Return(rented);}
  }
  PcmBuffer EnsureLoaded(bool touch)
  {
   if(pinned is { } p)return p;
   if(Volatile.Read(ref cached) is { } hit)
   {
    if(touch)
    {
     lock(pcmCacheLock)
     {
      if(lruNode is { } node&&!ReferenceEquals(node,pcmLru.Last)){pcmLru.Remove(node);pcmLru.AddLast(node);}
     }
    }
    return hit;
   }
   var decoded=DecodeFromFile();
   lock(pcmCacheLock)
   {
    if(cached is { } existing)
    {
     if(lruNode is { } node&&!ReferenceEquals(node,pcmLru.Last)){pcmLru.Remove(node);pcmLru.AddLast(node);}
     return existing;
    }
    while(pcmLru.Count>0&&pcmCachedBytes+decoded.Bytes>MaxCachedPcmBytes)
    {
     var victim=pcmLru.First!.Value;pcmLru.RemoveFirst();victim.lruNode=null;
     if(victim.cached is { } evicted){pcmCachedBytes-=evicted.Bytes;Volatile.Write(ref victim.cached,null);}
    }
    Volatile.Write(ref cached,decoded);lruNode=pcmLru.AddLast(this);pcmCachedBytes+=decoded.Bytes;
    return decoded;
   }
  }
  internal PcmBuffer PinForBlock()=>EnsureLoaded(true);
  static double At(PcmBuffer buffer,int i)=>buffer.Samples is { } full?full[i]:buffer.Packed![i]*buffer.Step;
  internal (double Left,double Right) Sample(PcmBuffer buffer,double frame)
  {
   if(!double.IsFinite(frame)||frame<0||frame>=Frames)return(0,0);
   var a=(int)Math.Floor(frame);var b=(int)Math.Min(a+1,Frames-1);var f=frame-a;
   double l=At(buffer,a*Channels),r=Channels==1?l:At(buffer,a*Channels+1);
   if(f==0)return(l,r);double nl=At(buffer,b*Channels),nr=Channels==1?nl:At(buffer,b*Channels+1);
   return(l+(nl-l)*f,r+(nr-r)*f);
  }
  internal (double Left,double Right) Sample(double frame)=>Sample(EnsureLoaded(false),frame);
 }

 NativeReplayAudioSession(JsonElement manifest,string manifestHash,JsonElement captured,string capturedHash,string bankHash,AudioEvent[] events,List<NativeAudioDiagnostic> problems)
 {
  ReplaySha256=Text(manifest,"source_replay_sha256");ReplayBuild=Text(manifest,"source_replay_build");ManifestSha256=manifestHash;BankSha256=bankHash;CapturedEventsSha256=capturedHash;
  TimelineSampleRate=manifest.GetProperty("timeline_sample_rate").GetInt32();DurationFrames=manifest.GetProperty("duration_frames").GetInt64();ResolutionPolicyId=Text(manifest,"resolution_policy_id");ListenerPolicyId=Text(manifest,"listener_policy_id");
  CaptureComplete=captured.GetProperty("capture_complete").GetBoolean();ReachedEof=captured.GetProperty("reached_eof").GetBoolean();CapturedEventCount=captured.GetProperty("events").GetArrayLength();
  CaptureCutoffDeliveryMs=captured.TryGetProperty("capture",out var capture)&&capture.ValueKind==JsonValueKind.Object&&capture.TryGetProperty("cutoff_delivery_time_ms",out var cutoff)&&cutoff.ValueKind==JsonValueKind.Number?cutoff.GetInt64():null;
  CapturedSource=captured.Clone();SetEvents(events);diagnostics=Array.AsReadOnly(problems.Distinct().OrderBy(d=>d.EventId,StringComparer.Ordinal).ThenBy(d=>d.Code,StringComparer.Ordinal).ToArray());
 }

 internal static NativeReplayAudioSession Load(string resolvedManifestPath,string expectedReplaySha256,string expectedReplayBuild,CancellationToken cancellationToken=default)
 {
  try{return LoadCore(resolvedManifestPath,expectedReplaySha256,expectedReplayBuild,cancellationToken);}
  catch(Exception e)when(e is JsonException or KeyNotFoundException or FormatException or OverflowException or InvalidOperationException or ArgumentException){throw new InvalidDataException("The resolved native audio session is malformed.",e);}
 }
 static NativeReplayAudioSession LoadCore(string manifestPath,string expectedSha,string expectedBuild,CancellationToken token)
 {
  manifestPath=Path.GetFullPath(manifestPath);var root=Path.GetDirectoryName(manifestPath)!;var manifestBytes=ReadBytes(manifestPath,MaxJsonBytes,token);var manifest=Json(manifestBytes);
  if(Text(manifest,"schema")!="native-replay-audio-session/1"||Pin(Text(manifest,"source_replay_sha256"))!=Pin(expectedSha)||Text(manifest,"source_replay_build")!=expectedBuild)throw Bad("Native audio replay/build identity mismatch.");
  var captureRef=manifest.GetProperty("captured_events");var capturedBytes=ReadPinned(root,Text(captureRef,"file"),Text(captureRef,"sha256"),MaxJsonBytes,token);var captured=Json(capturedBytes);
  if(Text(captured,"schema")!="mvm-native-audio-events-1"||Pin(Text(captured,"source_replay_sha256"))!=Pin(expectedSha)||Text(captured,"source_replay_build")!=expectedBuild)throw Bad("Captured native audio replay/build identity mismatch.");
  var rate=manifest.GetProperty("timeline_sample_rate").GetInt32();var duration=manifest.GetProperty("duration_frames").GetInt64();var durationMs=captured.GetProperty("duration_ms").GetInt64();
  if(rate is <8000 or >192000||durationMs is <1 or >86_400_000||duration!=checked((long)decimal.Round(durationMs*(decimal)rate/1000,0,MidpointRounding.AwayFromZero)))throw Bad("Native audio timeline clock/duration is invalid.");
  Text(manifest,"resolution_policy_id");Text(manifest,"listener_policy_id");
  var bankRef=manifest.GetProperty("bank_catalog");var bankPath=Inside(root,Text(bankRef,"file"));var bankRoot=Path.GetDirectoryName(bankPath)!;var bankBytes=ReadPinned(root,Text(bankRef,"file"),Text(bankRef,"sha256"),MaxJsonBytes,token);var bank=Json(bankBytes);
  if(Text(bank,"schema")!="native-replay-audio-bank/1"||!bank.GetProperty("production_event_mapping_allowed").GetBoolean()||Pin(Text(bank,"source_replay_sha256"))!=Pin(expectedSha))throw Bad("This bank is not approved for the requested replay's event mapping.");
  var problems=new List<NativeAudioDiagnostic>();
  if(bank.TryGetProperty("source_replay_build",out var bankBuild)){if(bankBuild.GetString()!=expectedBuild)throw Bad("Native audio bank build mismatch.");}else problems.Add(new("","bank_build_unverified"));
  var clips=bank.GetProperty("clips").EnumerateArray().ToDictionary(c=>Text(c,"clip_id"),c=>c.Clone(),StringComparer.Ordinal);if(clips.Count>4096)throw Bad("Native audio bank has too many clips.");
  var members=new Dictionary<uint,Member>();
  foreach(var entry in bank.GetProperty("event_variant_memberships").EnumerateArray())
  {
   token.ThrowIfCancellationRequested();var id=entry.GetProperty("native_event_id").GetUInt32();var language=Text(entry,"language");var name=Text(entry,"native_event_name");
   var hasBankPath=entry.TryGetProperty("source_bank_path",out _);var hasBankPin=entry.TryGetProperty("source_bank_sha256",out _);if(hasBankPath!=hasBankPin)throw Bad("Native source bank path/pin is incomplete.");
   if(hasBankPath)ReadPinned(bankRoot,Text(entry,"source_bank_path"),Text(entry,"source_bank_sha256"),MaxSourceBankBytes,token);
   var source=Json(ReadPinned(bankRoot,Text(entry,"source_metadata_path"),Text(entry,"source_metadata_sha256"),MaxJsonBytes,token));
   if(Text(source,"Type")!="AkAudioEvent"||Text(source,"Name")!=name)throw Bad("Native audio event source metadata differs from the bank binding.");
   var nativePath=Text(source,"Package")+"."+name;
   var sourceLanguages=source.GetProperty("EventCookedData").GetProperty("EventLanguageMap").EnumerateArray().Where(v=>Text(v.GetProperty("Key"),"LanguageName")==language).ToArray();
   if(sourceLanguages.Length!=1||sourceLanguages[0].GetProperty("Value").GetProperty("EventId").GetUInt32()!=id)throw Bad("Native audio event ID/locale is absent or ambiguous in its source metadata.");
   var sourceValue=sourceLanguages[0].GetProperty("Value");var sourceMedia=SourceIds(sourceValue,"MediaId");var sourceBanks=SourceIds(sourceValue,"SoundBankId");var declaredMedia=UInts(entry,"native_variant_media_ids");var decoded=UInts(entry,"decoded_member_media_ids");
   if(declaredMedia.Count==0||!declaredMedia.IsSubsetOf(sourceMedia)||!decoded.IsSubsetOf(declaredMedia)||sourceBanks.Count==0)throw Bad("Native audio catalog media/bank membership is not proved by its original source event metadata.");
   var member=new Member(nativePath,language,declaredMedia,decoded,sourceBanks,UInts(entry,"recorded_event_guids"));
   if(member.RecordedGuids.Count==0||!members.TryAdd(id,member))throw Bad("Native audio event source membership is ambiguous.");
  }
  var recorded=captured.GetProperty("events").EnumerateArray().ToDictionary(e=>Text(e,"event_id"),e=>e.Clone(),StringComparer.Ordinal);if(recorded.Count>100_000)throw Bad("Native audio capture has too many events.");
  // Policy uncertainty accompanies playable as well as unresolved events; it never changes sample selection.
  if(manifest.TryGetProperty("diagnostics",out var declaredDiagnostics))
  {
   if(declaredDiagnostics.ValueKind!=JsonValueKind.Array||declaredDiagnostics.GetArrayLength()>100_000)throw Bad("Native audio policy diagnostics exceed their bounded count.");
   foreach(var diagnostic in declaredDiagnostics.EnumerateArray())
   {
    var eventId=diagnostic.GetProperty("event_id").GetString();var code=diagnostic.GetProperty("code").GetString();
    if(eventId is null||eventId.Length>4096||eventId.Any(char.IsControl)||eventId.Length>0&&!recorded.ContainsKey(eventId))throw Bad("Native audio policy diagnostic references an unknown captured event.");
    if(code is null||code.Length is <1 or >128||code.Any(c=>c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '.' or '-')))throw Bad("Native audio policy diagnostic code is invalid.");
    problems.Add(new(eventId,code));
   }
  }
  var composite=LoadCompositeSource(manifest,root,expectedSha,token);
  var resolved=manifest.GetProperty("events").EnumerateArray().ToArray();if(resolved.Length>100_000)throw Bad("Native audio session has too many events.");
  var duplicateIds=resolved.GroupBy(e=>Text(e,"event_id"),StringComparer.Ordinal).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(StringComparer.Ordinal);
  var mentioned=new HashSet<string>(StringComparer.Ordinal);var reportedDuplicates=new HashSet<string>(StringComparer.Ordinal);var loaded=new Dictionary<string,PcmClip>(StringComparer.Ordinal);var playable=new List<AudioEvent>();long pcmBytes=0;
  foreach(var entry in resolved)
  {
   token.ThrowIfCancellationRequested();var id=Text(entry,"event_id");mentioned.Add(id);
   void Skip(string code)=>problems.Add(new(id,code));
   if(duplicateIds.Contains(id)){if(reportedDuplicates.Add(id))Skip("duplicate_event_id");continue;}
   if(!recorded.TryGetValue(id,out var raw)){Skip("unknown_captured_event");continue;}
   var component=entry.TryGetProperty("binding_kind",out var kind)&&kind.GetString()=="SourceComponentReconstructed";
   if(Text(entry,"resolution_status")!="Reconstructed"){Skip(component?"unsupported_fidelity_status":entry.TryGetProperty("diagnostic",out var reason)&&reason.ValueKind==JsonValueKind.String?Text(entry,"diagnostic"):"unresolved_event");continue;}
   if(new[]{"timing_status","selection_status","mix_status","audience_status"}.Any(key=>!entry.TryGetProperty(key,out var status)||status.GetString()!="Reconstructed")){Skip("unsupported_fidelity_status");continue;}
   if(!entry.TryGetProperty("start_frame",out var startValue)||startValue.ValueKind!=JsonValueKind.Number){Skip("unresolved_timing");continue;}
   var clipId=Text(entry,"clip_id");JsonElement clipInfo;CompositeSelection? selected=null;var clipRoot=bankRoot;
   if(component)
   {
    if(composite is null){Skip("composite_source_unavailable");continue;}
    if(!composite.TrySelect(entry,raw,id,rate,problems,out selected,out var reject)){Skip(reject);continue;}
    clipInfo=selected!.Clip;clipRoot=composite.CatalogRoot;
   }
   else
   {
    if(!clips.TryGetValue(clipId,out clipInfo)){Skip("missing_clip");continue;}
    var nativeId=entry.GetProperty("native_event_id").GetUInt32();if(!members.TryGetValue(nativeId,out var member)){Skip("event_not_bank_member");continue;}
    var media=clipInfo.GetProperty("native_media_id").GetUInt32();if(!member.Media.Contains(media)||!member.Decoded.Contains(media)||!member.SoundBanks.Contains(clipInfo.GetProperty("native_soundbank_id").GetUInt32())||Text(clipInfo,"language")!=member.Language){Skip("clip_not_event_member");continue;}
    if(!raw.TryGetProperty("native_event_reference",out var nativeRef)||nativeRef.ValueKind!=JsonValueKind.Object||!nativeRef.TryGetProperty("kind",out var nativeKind)||nativeKind.GetString()!="validated_vo_event_object"||!nativeRef.TryGetProperty("guid",out var guid)||guid.ValueKind!=JsonValueKind.Number||!member.RecordedGuids.Contains(guid.GetUInt32())){Skip("native_event_guid_mismatch");continue;}
    if(!nativeRef.TryGetProperty("package_map_path",out var sourcePath)||sourcePath.GetString()!=member.NativePath){Skip("native_event_path_mismatch");continue;}
   }
   var start=startValue.GetInt64();var stop=entry.TryGetProperty("stop_frame",out var stopValue)&&stopValue.ValueKind==JsonValueKind.Number?stopValue.GetInt64():(long?)null;var offset=entry.GetProperty("clip_offset_frames").GetInt64();var loop=Text(entry,"loop_mode");
   var left=entry.GetProperty("gain_left").GetDouble();var right=entry.GetProperty("gain_right").GetDouble();var pitch=entry.GetProperty("pitch_ratio").GetDouble();
   if(start<0||start>duration||stop is { } end&&(end<=start||end>duration+86_400L*rate)||offset<0||loop is not ("one_shot" or "finite_loop")||loop=="finite_loop"&&stop is null||!double.IsFinite(left)||!double.IsFinite(right)||left is <0 or >1_000_000||right is <0 or >1_000_000||!double.IsFinite(pitch)||pitch is <.01 or >16){Skip("invalid_event_parameters");continue;}
   var loadKey=(component?"component:":"vo:")+clipId;
   if(!loaded.TryGetValue(loadKey,out var clip))
   {
    if(component)composite!.VerifySources(selected!);else ReadPinned(bankRoot,Text(clipInfo,"encoded_path"),Text(clipInfo,"encoded_sha256"),MaxClipBytes,token);
    var pcmRelative=Text(clipInfo,"pcm_path");var pcmFull=Inside(clipRoot,pcmRelative);
    var bytes=ReadPinned(clipRoot,pcmRelative,Text(clipInfo,"pcm_file_sha256"),MaxClipBytes,token);pcmBytes=checked(pcmBytes+bytes.Length);if(pcmBytes>MaxBankPcmBytes)throw Bad("Decoded native audio bank exceeds its memory bound.");
    clip=DecodeClip(bytes,clipInfo,pcmFull);loaded.Add(loadKey,clip);
   }
   if(offset>=clip.Frames){Skip("invalid_clip_offset");continue;}
   if(component){if(!composite!.Commit(selected!.Index)){Skip("duplicate_composite_observed_row");continue;}problems.Add(new(id,"source_component_binding_reconstructed"));problems.Add(new(id,"native_clock_mapping_unverified"));problems.Add(new(id,"native_variant_and_listener_selection_unverified"));}
   playable.Add(new(id,clip,start,stop,offset,loop=="finite_loop",left,right,pitch,NativeAudioAudibility.Read(raw,component&&selected!.Perspective==1204257842),AudioMix.Classify(raw.TryGetProperty("native_event_reference",out var familyRef)&&familyRef.ValueKind==JsonValueKind.Object&&familyRef.TryGetProperty("package_map_path",out var familyPath)?familyPath.GetString():null,component)));
  }
  foreach(var id in recorded.Keys.Where(id=>!mentioned.Contains(id)))problems.Add(new(id,"unresolved_captured_event"));
  return new(manifest,Hash(manifestBytes),captured,Hash(capturedBytes),Hash(bankBytes),playable.OrderBy(e=>e.Id,StringComparer.Ordinal).ToArray(),problems);
 }

 internal NativeAudioEvaluation EvaluateBlock(NativeAudioRenderPlan plan,long firstOutputFrame,int outputFrameCount)
 {
  if(plan.OutputSampleRate is <8000 or >192000||plan.ReplayStartFrame<0||plan.ReplayEndFrame<=plan.ReplayStartFrame||plan.ReplayEndFrame>DurationFrames||plan.ExactOutputFrames<=0||plan.ExactOutputFrames>14_400L*plan.OutputSampleRate||!double.IsFinite(plan.PlaybackRate)||plan.PlaybackRate is <.1 or >4||firstOutputFrame<0||outputFrameCount<0||outputFrameCount>MaxBlockFrames||firstOutputFrame>plan.ExactOutputFrames-outputFrameCount)throw new ArgumentOutOfRangeException(nameof(plan),"Native audio render block is invalid or too large.");
  var output=new double[outputFrameCount*2];var contributing=new List<string>();var resampling=new List<NativeAudioDiagnostic>();
  var firstTime=plan.ReplayStartFrame+firstOutputFrame*(double)TimelineSampleRate/plan.OutputSampleRate*plan.PlaybackRate;
  var lastTime=plan.ReplayStartFrame+(firstOutputFrame+Math.Max(0,outputFrameCount-1))*(double)TimelineSampleRate/plan.OutputSampleRate*plan.PlaybackRate;
  // Everything that is heard in this block, with its loudness on both sides. Silent sounds do not count against the mixing limit.
  var heard=new List<(AudioEvent Event,double Left,double Right)>();
  if(outputFrameCount>0&&firstTime<plan.ReplayEndFrame)foreach(var index in Touching(firstTime,lastTime))
  {
   var e=events[index];var startMs=e.Start*1000d/TimelineSampleRate;
   if(plan.Listener is {} listener)
   {
    var audibility=NativeAudioAudibility.Decide(e.Route,listener,startMs);
    if(!audibility.Audible){if(audibility.Diagnostic is {} reason)resampling.Add(new(e.Id,reason));continue;}
   }
   var mixGain=plan.Mix?.Gain(e.Family)??1;if(mixGain<=0)continue;
   var (left,right)=e.FarCm>0&&plan.Listener is {} hearing?WeaponPlacement(hearing,e,Follows(e)?Math.Max(startMs,firstTime*1000d/TimelineSampleRate):startMs):(1,1);
   left*=e.Left*mixGain;right*=e.Right*mixGain;if(left>0||right>0||Follows(e)&&plan.Listener is not null)heard.Add((e,left,right));
  }
  // More sounds at once than one block may mix: the loudest ones stay.
  var most=MaxMixedFrames/Math.Max(1,outputFrameCount);
  if(heard.Count>most)
  {
   var kept=heard.Select((h,i)=>(h,i)).OrderByDescending(x=>Math.Max(x.h.Left,x.h.Right)).ThenBy(x=>x.i).Take(most).Select(x=>x.i).ToHashSet();
   for(var i=0;i<heard.Count;i++)if(!kept.Contains(i))resampling.Add(new(heard[i].Event.Id,"quietest_sound_skipped_at_mix_limit"));heard=[..heard.Where((_,i)=>kept.Contains(i))];
  }
  foreach(var (e,left,right) in heard)
  {
   var pcm=e.Clip.PinForBlock();
   var active=false;var moving=Follows(e)?plan.Listener:null;var level=plan.Mix?.Gain(e.Family)??1;var cell=long.MinValue;(double Left,double Right) from=default,to=default;
   for(var i=0;i<outputFrameCount;i++)
   {
    var timeline=plan.ReplayStartFrame+(firstOutputFrame+i)*(double)TimelineSampleRate/plan.OutputSampleRate*plan.PlaybackRate;
    if(timeline>=plan.ReplayEndFrame||timeline<e.Start||e.Stop is { } stop&&timeline>=stop)continue;
    var frame=e.Offset+(timeline-e.Start)*e.Clip.Rate/TimelineSampleRate*e.Pitch;
    if(e.Loop)frame%=e.Clip.Frames;else if(frame>=e.Clip.Frames)continue;
    var (l,r)=(left,right);
    if(moving is not null)
    {
     var place=timeline*1000d/TimelineSampleRate/FollowStepMs;var now=(long)Math.Floor(place);
     if(now!=cell){from=now==cell+1?to:WeaponPlacement(moving,e,now*(double)FollowStepMs);to=WeaponPlacement(moving,e,(now+1)*(double)FollowStepMs);cell=now;}
     var fade=(e.Stop is { } last?Math.Min(1,(last-timeline)/(TimelineSampleRate*.05)):1)*level;var f=place-now;l=(from.Left+(to.Left-from.Left)*f)*e.Left*fade;r=(from.Right+(to.Right-from.Right)*f)*e.Right*fade;if(l<=0&&r<=0)continue;
    }
    var sample=e.Clip.Sample(pcm,frame);output[i*2]+=sample.Left*l;output[i*2+1]+=sample.Right*r;active=true;
   }
   if(active){contributing.Add(e.Id);if(e.Pitch!=1||plan.PlaybackRate!=1||e.Clip.Rate!=plan.OutputSampleRate)resampling.Add(new(e.Id,"linear_resampling_approximation"));}
  }
  var peak=output.Length==0?0:output.Max(Math.Abs);IReadOnlyList<NativeAudioDiagnostic> all=resampling.Count==0?diagnostics:Array.AsReadOnly(diagnostics.Concat(resampling).ToArray());
  return new(output,all,contributing.AsReadOnly(),peak);
 }

 static PcmClip DecodeClip(byte[] bytes,JsonElement info,string fullPath)
 {
  lastReadWav=null;
  if(Text(info,"sample_format")!="Float32"||info.GetProperty("wave_format_tag").GetInt32()!=3||info.GetProperty("bits_per_sample").GetInt32()!=32||bytes.Length<44||!bytes.AsSpan(0,4).SequenceEqual("RIFF"u8)||!bytes.AsSpan(8,4).SequenceEqual("WAVE"u8))throw Bad("Native clip is not a supported lossless Float32 WAV decode.");
  var end=BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4))+8L;if(end>bytes.Length)throw Bad("Native PCM WAV is truncated.");int rate=0,channels=0,offset=-1,count=0,chunks=0;
  for(long at=12;at+8<=end;)
  {
   if(++chunks>4096)throw Bad("Native PCM WAV has too many chunks.");var n=BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)at+4));var data=at+8;if(n>end-data)throw Bad("Native PCM WAV chunk is truncated.");
   var name=bytes.AsSpan((int)at,4);
   if(name.SequenceEqual("fmt "u8)){if(n<16||BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data))!=3||BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data+14))!=32)throw Bad("Native PCM WAV format differs from its decode catalog.");channels=BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data+2));rate=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan((int)data+4));if(channels is <1 or >2||BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data+12))!=channels*4)throw Bad("Native PCM channel alignment is invalid.");}
   else if(name.SequenceEqual("data"u8)){if(offset>=0)throw Bad("Native PCM has multiple data chunks.");offset=(int)data;count=checked((int)n);}
   at=data+n+(n&1);
  }
  if(offset<0||channels is <1 or >2||rate is <8000 or >192000||count==0||count%(channels*4)!=0||rate!=info.GetProperty("sample_rate").GetInt32()||channels!=info.GetProperty("channels").GetInt32()||count!=info.GetProperty("sample_data_bytes").GetInt32()||count/(channels*4)!=info.GetProperty("frame_count").GetInt64()||Hash(bytes.AsSpan(offset,count))!=Pin(Text(info,"pcm_data_sha256")))throw Bad("Native PCM data/format pin differs from its catalog.");
  var sampleCount=count/4;for(var i=0;i<sampleCount;i++){var value=BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset+i*4)));if(!float.IsFinite(value))throw Bad("Native PCM contains nonfinite samples.");}
  return new(fullPath,offset,count,rate,channels,false);
 }
 static HashSet<uint> UInts(JsonElement element,string key)=>element.GetProperty(key).EnumerateArray().Select(v=>v.GetUInt32()).ToHashSet();
 static HashSet<uint> SourceIds(JsonElement element,string name)
 {
  var result=new HashSet<uint>();void Visit(JsonElement item)
  {
   if(item.ValueKind==JsonValueKind.Object)foreach(var property in item.EnumerateObject()){if(property.Name==name&&property.Value.ValueKind==JsonValueKind.Number)result.Add(property.Value.GetUInt32());else Visit(property.Value);}
   else if(item.ValueKind==JsonValueKind.Array)foreach(var child in item.EnumerateArray())Visit(child);
  }
  Visit(element);return result;
 }
 static string Text(JsonElement element,string key){var value=element.GetProperty(key).GetString();return !string.IsNullOrWhiteSpace(value)&&value.Length<=4096&&!value.Any(char.IsControl)?value:throw Bad("Native audio text field is invalid: "+key);}
 static JsonElement Json(byte[] bytes){using var doc=JsonDocument.Parse(bytes);return doc.RootElement.Clone();}
 static string Pin(string text)=>text.Length==64&&text.All(Uri.IsHexDigit)?text.ToLowerInvariant():throw Bad("Native audio SHA-256 pin is invalid.");
 static string Hash(ReadOnlySpan<byte> bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
 static string Inside(string root,string relative)
 {
  if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative)||relative.Any(char.IsControl))throw Bad("Native audio path must be relative to its bank.");var full=Path.GetFullPath(Path.Combine(root,relative));var prefix=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
  if(!full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw Bad("Native audio path escapes its bank.");
  for(var at=full;at.Length>=prefix.Length;at=Path.GetDirectoryName(at)!){if(LinkPaths.IsLink(at))throw Bad("Native audio paths may not follow links outside the immutable bank.");}
  return full;
 }
 static byte[] ReadPinned(string root,string relative,string pin,int max,CancellationToken token){var bytes=ReadBytes(Inside(root,relative),max,token);if(Hash(bytes)!=Pin(pin))throw Bad("Native audio file pin changed: "+relative);return bytes;}
 static byte[] ReadBytes(string path,int max,CancellationToken token)
 {
  token.ThrowIfCancellationRequested();using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);if(file.Length<1||file.Length>max)throw Bad("Native audio file exceeds its bounded size.");var bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);token.ThrowIfCancellationRequested();CaptureWavMetadata(path,bytes);return bytes;
 }
 static InvalidDataException Bad(string message)=>new(message);
}
