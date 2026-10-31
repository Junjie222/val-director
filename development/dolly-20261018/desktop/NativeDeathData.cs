using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// Fatal RPC identity is replay scoped. Delivery time is the playback clock; NetTimestamp is retained as evidence because it resets.
sealed class NativeDeathData
{
 internal const string BuiltInDataSha256="19324c07a23a5162a725ab16d5019f55b53f99c2cba71deaed065c8eecb600ed";
 internal sealed record Death(long TimeMs,int Victim,int Killer,int VictimGuid,int KillerGuid,long FatalRpcTimeMs,int PacketId,int MontageGuid,string? MontageObjectPath,string? Regional,string? Bone,double? NetTimestamp,bool NativeAssetMatch,JsonElement Raw);
 readonly Dictionary<(int Victim,long Time),Death> deaths;
 internal IReadOnlyList<Death> All {get;}
 NativeDeathData(Death[] records){All=Array.AsReadOnly(records);deaths=records.ToDictionary(r=>(r.Victim,r.TimeMs));}
 static readonly ReplayCache<NativeDeathData> bundled=new();
 internal static bool Available=>ReplayPacks.Active.Deaths is not null;
 internal static NativeDeathData LoadBundled()=>bundled.Get(pack=>Load(pack,MatchData.LoadBundled()));
 internal Death? AtDeath(int victim,long killTimeMs)=>deaths.GetValueOrDefault((victim,killTimeMs));
 static void Require(bool condition,string reason){if(!condition)throw new InvalidDataException("Recorded native death data is inconsistent: "+reason);}
 internal static NativeDeathData Load(ReplayPack pack,MatchData match)
 {
  ArgumentNullException.ThrowIfNull(pack);ArgumentNullException.ThrowIfNull(match);
  if(pack.Deaths is not { } layer)return new([]);
  if(!File.Exists(layer.Path))throw new InvalidDataException("Pinned native death data is missing: "+layer.Path);
  var info=new FileInfo(layer.Path);Require(info.Length is >2 and <=(16<<20),"bounded file size");var bytes=File.ReadAllBytes(layer.Path);
  Require(Convert.ToHexString(SHA256.HashData(bytes)).Equals(layer.Sha256,StringComparison.OrdinalIgnoreCase),"SHA-256 pin");
  try
  {
   using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;
   Require(root.GetProperty("schema").GetString()=="mvm-death-data-1"&&root.GetProperty("source_replay_sha256").GetString()==pack.ReplaySha256&&root.GetProperty("match_data_sha256").GetString()==pack.MatchDataSha256,"schema/replay/match identity");
   var rows=root.GetProperty("records").EnumerateArray().ToArray();Require(rows.Length==root.GetProperty("count").GetInt32()&&rows.Length<=match.Kills.Count&&rows.Length==layer.Count("recorded",rows.Length),"record count");
   var result=new List<Death>(rows.Length);var identities=new HashSet<(int,long)>();
   foreach(var row in rows)
   {
    var index=row.GetProperty("kill_index").GetInt32();Require(index>=0&&index<match.Kills.Count,"canonical kill index");var kill=match.Kills[index];var time=row.GetProperty("time_ms").GetInt64();var victim=row.GetProperty("victim_player").GetInt32();var killer=row.GetProperty("killer_player").GetInt32();
    Require(time==kill.TimeMs&&victim==kill.Victim&&killer==kill.Killer&&victim>=0&&victim<match.Players.Count&&killer>=0&&killer<match.Players.Count,"canonical kill association");
    var victimGuid=row.GetProperty("victim_guid").GetInt32();var killerGuid=row.GetProperty("killer_guid").GetInt32();Require(victimGuid==match.Players[victim].CharacterGuid&&killerGuid==match.Players[killer].CharacterGuid&&identities.Add((victim,time)),"unique player/GUID identity");
    var rpcTime=row.GetProperty("fatal_rpc_time_ms").GetInt64();var packet=row.GetProperty("packet_id").GetInt32();var guid=row.GetProperty("montage_guid").GetInt32();Require(rpcTime>=0&&rpcTime<=pack.DurationMs&&Math.Abs(rpcTime-time)<=100&&packet>=0&&guid>=0,"fatal RPC identity/time");
    var provenance=row.GetProperty("provenance");Require(provenance.GetProperty("status").GetString()=="recorded"&&provenance.GetProperty("candidate_count").GetInt32()==1,"unambiguous recorded provenance");
    string? Text(string key)=>row.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
    var path=Text("montage_object_path");Require(path is null||path.Length is >0 and <2048&&path.StartsWith("/Game/",StringComparison.Ordinal),"native montage object path");
    foreach(var key in new[]{"damage_direction_ue","damage_impact_cm_ue","damage_impact_normal_ue"})if(row.TryGetProperty(key,out var vector)&&vector.ValueKind!=JsonValueKind.Null)Require(vector.ValueKind==JsonValueKind.Array&&vector.GetArrayLength()==3&&vector.EnumerateArray().All(x=>x.ValueKind==JsonValueKind.Number&&double.IsFinite(x.GetDouble())),"finite UE vector "+key);
    double? timestamp=row.TryGetProperty("native_net_timestamp",out var stamp)&&stamp.ValueKind==JsonValueKind.Number?stamp.GetDouble():null;Require(timestamp is null||double.IsFinite(timestamp.Value),"native timestamp");
    var nativeMatch=row.TryGetProperty("exact_native_asset_match",out var exact)&&exact.ValueKind==JsonValueKind.True;Require(!nativeMatch||guid>0&&path is not null,"resolved native identity");
    result.Add(new(time,victim,killer,victimGuid,killerGuid,rpcTime,packet,guid,path,Text("regional"),Text("bone"),timestamp,nativeMatch,row.Clone()));
   }
   return new(result.ToArray());
  }
  catch(Exception error) when(error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException){throw new InvalidDataException("Recorded native death data is malformed.",error);}
 }
}

// Authored source montage timing. Native self-loop sections are retained as metadata; without native corpse physics, the tail is held.
sealed class NativeDeathMontage
{
 internal sealed record Segment(string Sequence,int ClipIndex,double Start,double From,double To,double Rate,int Loops,bool RootMotion)
 {internal double Duration=>(To-From)/Rate*Loops;}
 internal sealed record Notify(string Name,double Start,double Duration);
 internal sealed record Phase(string Sequence,double SequenceSeconds,double SequenceStartSeconds,double ElapsedSeconds,double BlendWeight,double? BlendOutSeconds,string BlendEvidence,bool SegmentStarted,bool ApplyRootMotion,bool HideEquippable,bool SettledMarkerReached,bool Interruptible,bool HasNativeLoop,string TailPolicy);
 internal required string Name {get;init;}internal required string ObjectPath {get;init;}internal required double Length {get;init;}internal required double Rate {get;init;}
 internal required Segment[] Segments {get;init;}internal required Notify[] Notifies {get;init;}internal required JsonElement Sections {get;init;}internal required bool HasNativeLoop {get;init;}
 internal double? BlendInSeconds {get;init;}internal double? BlendOutSeconds {get;init;}internal string? BlendOption {get;init;}internal bool HasCustomBlendCurve {get;init;}internal JsonElement NativeProperties {get;init;}
 bool NativeLinear=>!HasCustomBlendCurve&&(BlendOption is "Linear" or "EAlphaBlendOption::Linear");
 internal string BlendEvidence=>BlendInSeconds is 0?"native zero-duration blend":BlendInSeconds is { } seconds?"native duration "+seconds.ToString("0.######",System.Globalization.CultureInfo.InvariantCulture)+" s / "+(NativeLinear?"serialized native Linear curve":"inferred smooth curve; native option absent/unsupported"):"inferred 110 ms smooth blend; native duration unavailable";
 internal static string AssetObjectPath(string source)
 {const string prefix="ShooterGame/Content/";if(!source.StartsWith(prefix,StringComparison.Ordinal)||!source.EndsWith(".uasset",StringComparison.Ordinal))throw new InvalidDataException("Native death asset path is unsupported.");var package="/Game/"+source[prefix.Length..^7];return package+"."+package[(package.LastIndexOf('/')+1)..];}
 static double Number(JsonElement value,string key){var number=value.GetProperty(key).GetDouble();if(!double.IsFinite(number))throw new InvalidDataException("Native montage has a nonfinite "+key+".");return number;}
 internal static Dictionary<string,NativeDeathMontage> ReadLibrary(JsonElement library)
 {
  var sequences=library.GetProperty("clips").EnumerateArray().ToArray();var result=new Dictionary<string,NativeDeathMontage>(StringComparer.Ordinal);
  foreach(var item in library.GetProperty("montages").EnumerateArray())if(item.GetProperty("slots").EnumerateArray().Any(slot=>slot.GetProperty("slot").GetString()=="Death")){var montage=Parse(item,sequences);if(!result.TryAdd(montage.ObjectPath,montage))throw new InvalidDataException("Native death montage identity is duplicated.");}
  return result;
 }
 internal static NativeDeathMontage Parse(JsonElement item,JsonElement[] sequences)
 {
  var slots=item.GetProperty("slots").EnumerateArray().Where(slot=>slot.GetProperty("slot").GetString()=="Death").ToArray();if(slots.Length!=1)throw new InvalidDataException("Native death montage must have one unambiguous Death slot.");
  var segments=new List<Segment>();foreach(var segment in slots[0].GetProperty("segments").EnumerateArray())
  {
   var index=segment.GetProperty("clipIndex").GetInt32();if(index<0||index>=sequences.Length)throw new InvalidDataException("Native death montage references an absent sequence.");var sequence=sequences[index];if(AssetObjectPath(sequence.GetProperty("sourcePath").GetString()!)!=segment.GetProperty("animation").GetString())throw new InvalidDataException("Native death montage segment identity changed.");
   var start=Number(segment,"startPos");var from=Number(segment,"animStartTime");var to=Number(segment,"animEndTime");var rate=Number(segment,"playRate");var loops=segment.GetProperty("loopingCount").GetInt32();if(start<0||from<0||to<=from||to>Number(sequence,"sequenceLengthSeconds")+1e-5||rate<=0||loops is <1 or >100)throw new InvalidDataException("Native death montage segment timing is unsupported.");segments.Add(new(sequence.GetProperty("name").GetString()!,index,start,from,to,rate,loops,sequence.GetProperty("enableRootMotion").GetBoolean()));
  }
  if(segments.Count!=1)throw new InvalidDataException("Native death montage has an unsupported multi-segment Death timeline.");
  var length=Number(item,"lengthSeconds");var scale=Number(item,"rateScale");if(length<=0||scale<=0)throw new InvalidDataException("Native death montage duration/rate is invalid.");
  // Native BodyN_Small authors a hide state 137.447 ms before montage zero. Retain pre-roll rather than rejecting/clamping it.
  var notifies=item.GetProperty("notifies").EnumerateArray().Select(n=>new Notify(n.GetProperty("name").GetString()!,Number(n,"timeSeconds"),Number(n,"durationSeconds"))).ToArray();if(notifies.Any(n=>n.Duration<0))throw new InvalidDataException("Native death montage notify duration is invalid.");
  var properties=item.TryGetProperty("nativeMontageProperties",out var nativeProperties)&&nativeProperties.ValueKind==JsonValueKind.Object?nativeProperties:default;if(properties.ValueKind==JsonValueKind.Object&&properties.TryGetProperty("Properties",out var wrapped)&&wrapped.ValueKind==JsonValueKind.Object)properties=wrapped;
  (double? Seconds,string? Option,bool Custom) Blend(string normalized,string source)
  {
   JsonElement value;string durationKey,optionKey,curveKey;if(item.TryGetProperty(normalized,out value)&&value.ValueKind==JsonValueKind.Object){durationKey="durationSeconds";optionKey="option";curveKey="customCurveObjectPath";}else if(properties.ValueKind==JsonValueKind.Object&&properties.TryGetProperty(source,out value)&&value.ValueKind==JsonValueKind.Object){durationKey="BlendTime";optionKey="BlendOption";curveKey="CustomCurve";}else return(null,null,false);
   double? seconds=value.TryGetProperty(durationKey,out var duration)?duration.GetDouble():null;if(seconds is { } s&&(!double.IsFinite(s)||s<0||s>60))throw new InvalidDataException("Native montage blend duration is invalid.");var option=value.TryGetProperty(optionKey,out var mode)&&mode.ValueKind==JsonValueKind.String?mode.GetString():null;var custom=value.TryGetProperty(curveKey,out var curve)&&curve.ValueKind is not(JsonValueKind.Null or JsonValueKind.Undefined);return(seconds,option,custom);
  }
  var blendIn=Blend("nativeBlendIn","BlendIn");var blendOut=Blend("nativeBlendOut","BlendOut");var sections=item.GetProperty("sections").Clone();var loop=sections.EnumerateArray().Any(s=>s.GetProperty("name").GetString()==s.GetProperty("next").GetString());return new(){Name=item.GetProperty("name").GetString()!,ObjectPath=AssetObjectPath(item.GetProperty("sourcePath").GetString()!),Length=length,Rate=scale,Segments=segments.ToArray(),Notifies=notifies,Sections=sections,HasNativeLoop=loop,BlendInSeconds=blendIn.Seconds,BlendOutSeconds=blendOut.Seconds,BlendOption=blendIn.Option,HasCustomBlendCurve=blendIn.Custom,NativeProperties=properties.ValueKind==JsonValueKind.Object?properties.Clone():default};
 }
 internal Phase At(double elapsedSeconds)
 {
  if(!double.IsFinite(elapsedSeconds))throw new ArgumentOutOfRangeException(nameof(elapsedSeconds));var time=Math.Max(0,elapsedSeconds)*Rate;var poseTime=Math.Min(time,Length);var segment=Segments.LastOrDefault(s=>s.Start<=poseTime)??Segments[0];var age=Math.Max(0,poseTime-segment.Start);var range=segment.To-segment.From;
  var seconds=age>=segment.Duration-1e-8?segment.To:segment.From+age*segment.Rate%range;
  bool Active(string name)=>elapsedSeconds>=0&&Notifies.Any(n=>n.Name==name&&time>=n.Start&&time<n.Start+n.Duration);
  var started=elapsedSeconds>=0&&time>=segment.Start;var blendTime=BlendInSeconds??.11;var alpha=!started?0:blendTime==0?1:Math.Clamp(elapsedSeconds/blendTime,0,1);var blend=blendTime==0||NativeLinear?alpha:alpha*alpha*(3-2*alpha);
  return new(segment.Sequence,seconds,segment.From,elapsedSeconds,blend,BlendOutSeconds,BlendEvidence,started,segment.RootMotion,Active("NotifyState_HideEquippable_C")||Active("NotifyState_HideEquippable"),elapsedSeconds>=0&&Notifies.Any(n=>n.Name=="OnDeadAndSettled_C"&&time>=n.Start),Active("CanInterruptDeathReaction"),HasNativeLoop,"held sequence tail; native corpse physics/section transitions unavailable");
 }
}
