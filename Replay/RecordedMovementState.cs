using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// Raw recorded ReplicatedMovementMode observations, independent of vertical root motion.
// Epic defines base EMovementMode 1=walking and 3=falling, but this field is network packed.
// The VALORANT packing implementation has not been independently established here. Do not
// mask unknown bits, claim jump intent, or promote the candidate interpretation to exact phase.
public sealed class RecordedMovementState
{
 public const string DataSha256="9d213565b9a46f113013a394c89fd600b9f5603865eb9a96478eb01f122b5db6";
 public const bool PackingValidated=false;
 public sealed record Observation(int CharacterGuid,long StartMs,long EndMsExclusive,int RawMode,int Packet,int SourceLine,string BaseModeCandidate)
 {
  public bool IsStandardFallingCandidate=>RawMode==3;
  public bool IsStandardWalkingCandidate=>RawMode==1;
  public bool NativePackingValidated=>PackingValidated;
 }
 static readonly int[] pearlChars=[658,1068,1204,1306,1412,760,866,968,1510,1646];
 readonly Dictionary<int,Observation[]> tracks;readonly int[] chars;readonly long durationMs;
 public static string DataDirectory=>Path.Combine(AppContext.BaseDirectory,"source-movement-state");
 // Per replay (ReplayPack.MovementState); absent = no recorded movement modes for that replay (body air states use root motion only).
 public static bool Available=>ReplayPacks.Active.MovementState is { } layer&&File.Exists(layer.Path);
 static readonly ReplayCache<RecordedMovementState> bundled=new();
 public static RecordedMovementState LoadBundled()=>bundled.Get(p=>p.BuiltIn?Load(DataDirectory):Load(p.MovementState??throw new InvalidDataException("This replay has no recorded movement modes: "+p.AbsentReason("movement_state")),p,MatchData.LoadBundled().Players.Select(x=>x.CharacterGuid).ToArray()));
 RecordedMovementState(Dictionary<int,Observation[]> values,int[] roster,long duration){tracks=values;chars=roster;durationMs=duration;}
 public static RecordedMovementState Load(string directory)=>Load(new PackLayer(Path.Combine(directory,"movement-state-data.json"),DataSha256,default),ReplayPacks.Pearl,pearlChars);
 internal static RecordedMovementState Load(PackLayer layer,ReplayPack pack,int[] roster)
 {
  var bytes=File.ReadAllBytes(layer.Path);var builtIn=pack.BuiltIn;var duration=builtIn?1016006:pack.DurationMs;
  if(bytes.Length<2||bytes.Length>2<<20||Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()!=layer.Sha256)throw new InvalidDataException("Recorded movement-state source changed.");
  using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;
  if(root.GetProperty("schema").GetString()!="mvm-recorded-movement-modes-1"||root.GetProperty("source_replay_sha256").GetString()!=(builtIn?CosmeticData.ReplaySha256:pack.ReplaySha256)||root.GetProperty("mode_packing_validated").GetBoolean())throw new InvalidDataException("Recorded movement-state identity changed.");
  var rows=root.GetProperty("raw_fields").EnumerateArray().Select(x=>new{Guid=x.GetProperty("actor").GetInt32(),Time=x.GetProperty("time_ms").GetInt64(),Mode=x.GetProperty("mode_raw").GetInt32(),Packet=x.GetProperty("packet").GetInt32(),Line=x.GetProperty("line").GetInt32()}).ToArray();
  if((builtIn?rows.Length!=582:rows.Length!=layer.Count("rows"))||rows.Any(r=>r.Mode is not(1 or 3))||rows.Select(r=>r.Guid).Distinct().Count()!=10)throw new InvalidDataException("Recorded movement-state coverage changed.");
  var result=new Dictionary<int,Observation[]>();
  foreach(var group in rows.GroupBy(r=>r.Guid))
  {
   var sorted=group.OrderBy(r=>r.Time).ThenBy(r=>r.Packet).ToArray();var selected=new List<int>();
   for(var i=0;i<sorted.Length;i++)if(selected.Count==0||sorted[selected[^1]].Mode!=sorted[i].Mode)selected.Add(i);
   var a=selected.Select(i=>sorted[i]).ToArray();var merged=new List<Observation>();
   for(var i=0;i<a.Length;i++)
   {
    var r=a[i];var end=i+1<a.Length?a[i+1].Time:duration+1;
    if(end<=r.Time)continue;
    merged.Add(new(r.Guid,r.Time,end,r.Mode,r.Packet,r.Line,r.Mode==1?"UE base walking candidate":"UE base falling candidate"));
   }
   result.Add(group.Key,merged.ToArray());
  }
  return new(result,roster,duration);
 }
 public Observation? At(int player,long timeMs)=>player<0||player>=chars.Length?throw new ArgumentOutOfRangeException(nameof(player)):AtCharacter(chars[player],timeMs);
 public Observation? AtCharacter(int characterGuid,long timeMs)
 {
  if(timeMs<0||timeMs>durationMs||!tracks.TryGetValue(characterGuid,out var a))return null;
  var lo=0;var hi=a.Length;while(lo<hi){var m=(lo+hi)>>1;if(a[m].StartMs<=timeMs)lo=m+1;else hi=m;}
  return lo>0&&timeMs<a[lo-1].EndMsExclusive?a[lo-1]:null;
 }
}
