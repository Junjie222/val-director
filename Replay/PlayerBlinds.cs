using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
namespace ValorantMvm;

// Shared by the small optional layers of a match: a pinned file, its identity, and values that may be absent or odd in one row.
static class LayerRows
{
 internal const int MaxBytes=32<<20;
 internal static byte[] File(string path,string sha256)
 {
  using var stream=System.IO.File.OpenRead(path);if(stream.Length is <=0 or >MaxBytes)throw new InvalidDataException("the file is empty or too large");
  var bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);if(Convert.ToHexStringLower(SHA256.HashData(bytes))!=sha256)throw new InvalidDataException("the file changed after it was made");return bytes;
 }
 internal static JsonElement Root(JsonDocument doc,string schema,string replaySha256)
 {
  var root=doc.RootElement;if(root.GetProperty("schema").GetString()!=schema)throw new InvalidDataException("unknown layer version");
  if(!string.Equals(root.GetProperty("source_replay_sha256").GetString(),replaySha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("the layer belongs to another replay");return root;
 }
 internal static bool Unreadable(Exception e)=>e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException;
 internal static string? Text(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
 internal static double? Number(JsonElement v)=>v.ValueKind==JsonValueKind.Number&&v.TryGetDouble(out var d)&&double.IsFinite(d)&&Math.Abs(d)<1e12?d:null;
 internal static double? Number(JsonElement e,string name)=>e.TryGetProperty(name,out var v)?Number(v):null;
 internal static long? Ms(JsonElement e,string name)=>Number(e,name) is { } d?(long)Math.Round(d):null;
}
// Flash and nearsight on a player's screen, from the replay's recorded blind intervals (layer "blinds", mvm-blinds-1: player, start, end,
// kind, causing actor class). The intervals are recorded; how the picture looks inside them comes from BlindLook. Only a player's own
// first-person picture shows them: a free, follow or wide camera has no eyes to blind.
enum BlindKind{Flash,Nearsight}
sealed record PlayerBlind(int Player,long StartMs,long EndMs,BlindKind Kind,string Cause);
sealed class PlayerBlinds
{
 internal const string Schema="mvm-blinds-1";const int MaxRows=20000;
 static readonly PlayerBlinds None=new([],0,null);
 readonly PlayerBlind[][] byPlayer;
 internal IReadOnlyList<PlayerBlind> Rows {get;}
 // Rows this build could not use (outside the match, unknown player or kind) and why the layer as a whole is off (null = usable).
 internal int Skipped {get;}internal string? Problem {get;}
 PlayerBlinds(PlayerBlind[] rows,int skipped,string? problem)
 {
  Rows=rows;Skipped=skipped;Problem=problem;byPlayer=new PlayerBlind[MatchTeams.MaxPlayers][];
  for(var p=0;p<byPlayer.Length;p++)byPlayer[p]=[..rows.Where(r=>r.Player==p).OrderBy(r=>r.StartMs)];
 }
 static readonly ReplayCache<PlayerBlinds> cache=new();
 internal static bool Available=>ReplayPacks.Active.Blinds is not null;
 // A missing or damaged layer switches the effect off with a reason; it never stops the replay.
 internal static PlayerBlinds LoadBundled()=>cache.Get(LoadFor);
 internal static PlayerBlinds LoadFor(ReplayPack pack)
 {
  if(pack.Blinds is not { } layer)return None;
  try
  {
   return Read(LayerRows.File(layer.Path,layer.Sha256),pack.ReplaySha256,pack.DurationMs,pack.Counts.Players);
  }
  catch(Exception e)when(LayerRows.Unreadable(e))
  {return new([],0,e.Message);}
 }
 internal static PlayerBlinds Read(byte[] json,string replaySha256,long durationMs,int players)
 {
  using var doc=JsonDocument.Parse(json);var root=LayerRows.Root(doc,Schema,replaySha256);
  var list=root.GetProperty("blinds");if(list.GetArrayLength()>MaxRows)throw new InvalidDataException("too many blind rows");
  var rows=new List<PlayerBlind>();var skipped=0;
  foreach(var e in list.EnumerateArray())
  {
   BlindKind? kind=e.ValueKind!=JsonValueKind.Object?null:LayerRows.Text(e,"kind") switch{"flash"=>BlindKind.Flash,"nearsight"=>BlindKind.Nearsight,_=>null};
   if(kind is not { } k||LayerRows.Ms(e,"player") is not { } player||player<0||player>=Math.Min(players,MatchTeams.MaxPlayers)||LayerRows.Ms(e,"start_ms") is not { } start||LayerRows.Ms(e,"end_ms") is not { } end||start<0||end<=start||start>=durationMs){skipped++;continue;}
   rows.Add(new((int)player,start,Math.Min(end,durationMs),k,LayerRows.Text(e,"actor_class")??""));
  }
  return new([..rows.OrderBy(b=>b.StartMs)],skipped,null);
 }
 // Also a blind that has just ended, while its picture still clears.
 internal IEnumerable<PlayerBlind> At(int player,double timeMs)
 {
  if(player<0||player>=byPlayer.Length)yield break;
  foreach(var b in byPlayer[player]){if(b.StartMs>timeMs)yield break;if(timeMs<b.EndMs+BlindLook.TailMs(b))yield return b;}
 }
 // Whether this frame is a player's own first-person picture.
 internal static bool Applies(ReplayFrame frame)=>frame.Pov!=PovKind.None&&frame.ActorView is null&&(frame.PovCharacterGuid>0||frame.Player>=0);
 // Verification only (--verify-render-passes): made-up blinds in place of the replay's.
 internal static PlayerBlinds? CheckRows;
 internal static BlindView View(ReplayFrame frame)
 {
  if(CheckRows is null&&!Available||!EffectSwitches.BlindsOn||!Applies(frame))return default;var player=PresentationBindings.Player(frame);if(player<0)return default;
  return BlindLook.View((CheckRows??LoadBundled()).At(player,frame.SampleTimeMs),frame.SampleTimeMs,EffectSwitches.Drawn.Blinds.Strength);
 }
}
