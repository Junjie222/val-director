using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// The replay's spike: who carries it, where it flies and lies, every plant and defuse and the explosions, in match-data.json's coordinates
// (UE cm). Recorded: carrier, flight, dropped and planted place with its heading, plant, half and full defuse times, planter and defuser.
// Rows without a usable place or time are left out and counted.
// Reconstructed here: how long a planted spike stays in the world (to its explosion or the end of its round).
sealed class SpikeData
{
 internal const string Schema="mvm-spike-1";
 // The game's own fuse: TimedBomb starts at 45 s when the plant completes; a full defuse takes 7 s and its checkpoint is at half.
 internal const long FuseMs=45000,PlantMs=4000,DefuseMs=7000;
 internal readonly record struct Place(double X,double Y,double Z);
 // CreatureGuid: the player's creature has it, not the player.
 internal sealed record Carry(int Player,long StartMs,long EndMs,int? CreatureGuid=null);
 internal readonly record struct Flying(long TimeMs,Place At,double Yaw,double Pitch);
 // Flight: the recorded way of a thrown spike until it lies still; empty for one that was only put down.
 internal sealed record Drop(long StartMs,long EndMs,Place At,double Yaw,IReadOnlyList<Flying> Flight)
 {
  internal bool Flies(long timeMs)=>Flight.Count>0&&timeMs<Flight[^1].TimeMs;
  internal Flying PoseAt(long timeMs)
  {
   if(!Flies(timeMs))return new(timeMs,At,Yaw,0);if(timeMs<=Flight[0].TimeMs)return Flight[0];
   var next=1;while(Flight[next].TimeMs<=timeMs)next++;var (a,b)=(Flight[next-1],Flight[next]);var u=(timeMs-a.TimeMs)/(double)(b.TimeMs-a.TimeMs);
   double Mix(double x,double y)=>x+(y-x)*u;double Turn(double x,double y)=>x+Math.IEEERemainder(y-x,360)*u;
   return new(timeMs,new(Mix(a.At.X,b.At.X),Mix(a.At.Y,b.At.Y),Mix(a.At.Z,b.At.Z)),Turn(a.Yaw,b.Yaw),Turn(a.Pitch,b.Pitch));
  }
 }
 internal sealed record Plant(int Player,int? CreatureGuid,long StartMs,long EndMs,bool Completed,Place? At,double Yaw,string? Site);
 // HalfMs: when the first half was done; the next try starts from there.
 internal sealed record Defuse(int Player,int? CreatureGuid,long StartMs,long EndMs,bool Completed,long? HalfMs=null);
 internal sealed record Explosion(long TimeMs,Place At);
 // One planted spike in the world: from the end of its plant until it explodes or its round ends.
 internal sealed record Planted(Plant Plant,Place At,long StartMs,long EndMsExclusive,long? HalfMs,long? DefusedMs,Explosion? Explosion)
 {
  internal bool Stands(long timeMs)=>timeMs>=StartMs&&timeMs<EndMsExclusive;
 }
 internal IReadOnlyList<Carry> Carried {get;}
 internal IReadOnlyList<Drop> Dropped {get;}
 internal IReadOnlyList<Plant> Plants {get;}
 internal IReadOnlyList<Defuse> Defuses {get;}
 internal IReadOnlyList<Explosion> Exploded {get;}
 internal IReadOnlyList<Planted> World {get;}
 internal int LeftOut {get;}
 internal bool Any=>Carried.Count+Dropped.Count+Plants.Count+Defuses.Count+Exploded.Count>0;
 static readonly ReplayCache<SpikeData> bundled=new();
 internal static SpikeData Empty {get;}=new([],[],[],[],[],[],long.MaxValue,0);
 internal static bool Available=>ReplayPacks.Active.Spike is not null;
 // A damaged layer must not stop the match: it reads as no spike, and Problem says so.
 internal static string? Problem {get;private set;}
 internal static SpikeData LoadBundled()=>bundled.Get(pack=>
 {
  Problem=null;if(pack.Spike is not { } layer)return Empty;
  try{var match=MatchData.LoadBundled();return Load(layer,pack.ReplaySha256,pack.MatchDataSha256,pack.DurationMs,match.Players.Count,match.Rounds.Select(r=>r.StartMs).ToArray());}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException){Problem="The spike's record of this match cannot be read.";return Empty;}
 });
 SpikeData(Carry[] carried,Drop[] dropped,Plant[] plants,Defuse[] defuses,Explosion[] exploded,long[] roundStarts,long duration,int leftOut)
 {
  // A creature that plants had the spike from when it took it, although the record names its player.
  Carried=carried=carried.Select(c=>c.CreatureGuid is null&&plants.FirstOrDefault(p=>p.CreatureGuid is not null&&p.Player==c.Player&&p.StartMs>=c.StartMs&&p.StartMs<c.EndMs) is { } own?c with{CreatureGuid=own.CreatureGuid}:c).ToArray();
  Dropped=dropped;Plants=plants;Defuses=defuses;Exploded=exploded;LeftOut=leftOut;
  World=plants.Where(p=>p is {Completed:true,At:not null}).Select(p=>
  {
   var next=roundStarts.Where(s=>s>p.EndMs).DefaultIfEmpty(duration==long.MaxValue?duration:duration+1).Min();
   // The next spike of the match shows up at the start of its round; the planted one is gone by then even where a round start is late.
   next=Math.Min(next,carried.Select(c=>c.StartMs).Concat(dropped.Select(d=>d.StartMs)).Concat(plants.Select(o=>o.StartMs)).Where(s=>s>p.EndMs).DefaultIfEmpty(long.MaxValue).Min());
   var blast=exploded.FirstOrDefault(e=>e.TimeMs>p.EndMs&&e.TimeMs<next);var end=blast?.TimeMs??next;var defused=defuses.FirstOrDefault(d=>d.Completed&&d.EndMs>=p.EndMs&&d.EndMs<end);
   return new Planted(p,p.At!.Value,p.EndMs,end,defuses.FirstOrDefault(d=>d.HalfMs>=p.EndMs&&d.HalfMs<end)?.HalfMs,defused?.EndMs,blast);
  }).ToArray();
 }
 internal Carry? CarrierAt(long timeMs)=>Carried.FirstOrDefault(c=>timeMs>=c.StartMs&&timeMs<c.EndMs);
 internal bool Carries(int player,long timeMs)=>Carried.Any(c=>c.Player==player&&c.CreatureGuid is null&&timeMs>=c.StartMs&&timeMs<c.EndMs);
 internal bool CarriedBy(int creatureGuid,long timeMs)=>Carried.Any(c=>c.CreatureGuid==creatureGuid&&timeMs>=c.StartMs&&timeMs<c.EndMs);
 internal Drop? DroppedAt(long timeMs)=>Dropped.FirstOrDefault(d=>timeMs>=d.StartMs&&timeMs<d.EndMs);
 internal Plant? PlantingAt(long timeMs)=>Plants.FirstOrDefault(p=>timeMs>=p.StartMs&&timeMs<p.EndMs);
 internal Plant? PlantingBy(int player,long timeMs)=>Plants.FirstOrDefault(p=>p.Player==player&&p.CreatureGuid is null&&timeMs>=p.StartMs&&timeMs<p.EndMs);
 internal Defuse? DefusingAt(long timeMs)=>Defuses.FirstOrDefault(d=>timeMs>=d.StartMs&&timeMs<d.EndMs);
 internal Defuse? DefusingBy(int player,long timeMs)=>Defuses.FirstOrDefault(d=>d.Player==player&&d.CreatureGuid is null&&timeMs>=d.StartMs&&timeMs<d.EndMs);
 internal Planted? PlantedAt(long timeMs)=>World.FirstOrDefault(p=>p.Stands(timeMs));
 static void Need(bool condition,string reason){if(!condition)throw new InvalidDataException("The spike's record is inconsistent: "+reason);}
 internal static SpikeData Load(PackLayer layer,string replaySha,string matchSha,long duration,int players,long[] roundStarts)
 {
  Need(File.Exists(layer.Path),"file exists");Need(new FileInfo(layer.Path).Length is >2 and <=(4<<20),"bounded file size");var bytes=File.ReadAllBytes(layer.Path);
  Need(Convert.ToHexString(SHA256.HashData(bytes)).Equals(layer.Sha256,StringComparison.OrdinalIgnoreCase),"SHA-256 pin");return Read(bytes,replaySha,matchSha,duration,players,roundStarts);
 }
 internal static SpikeData Read(byte[] bytes,string? replaySha,string? matchSha,long duration,int players,long[] roundStarts)
 {
  try
  {
   using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;Need(root.GetProperty("schema").GetString()==Schema,"schema");
   bool Belongs(string key,string? expected)=>expected is null||!root.TryGetProperty(key,out var v)||v.ValueKind!=JsonValueKind.String||v.GetString()!.Equals(expected,StringComparison.OrdinalIgnoreCase);
   Need(Belongs("source_replay_sha256",replaySha)&&Belongs("source_match_sha256",matchSha),"replay/match identity");var leftOut=0;
   JsonElement[] Rows(string name){if(!root.TryGetProperty(name,out var v)||v.ValueKind!=JsonValueKind.Array)return [];var rows=v.EnumerateArray().ToArray();Need(rows.Length<=20000,"row count");return rows;}
   static double? Number(JsonElement row,string key)=>row.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Number&&v.TryGetDouble(out var n)&&double.IsFinite(n)?n:null;
   static long? Clock(JsonElement row,string key)=>Number(row,key) is { } n&&Math.Abs(n)<1e12?(long)Math.Round(n):null;
   static Place? At(JsonElement row)=>Number(row,"x") is { } x&&Number(row,"y") is { } y&&Number(row,"z") is { } z&&Math.Abs(x)<1e7&&Math.Abs(y)<1e7&&Math.Abs(z)<1e7?new(x,y,z):null;
   static bool Flag(JsonElement row,string key)=>row.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.True;
   (long Start,long End)? Span(JsonElement row)=>Clock(row,"start_ms") is { } a&&Clock(row,"end_ms") is { } b&&b>a&&b>0&&a<=duration?(Math.Max(0,a),b):null;
   int? Player(JsonElement row)=>Clock(row,"player") is { } p&&p>=0&&p<players?(int)p:null;
   int? Guid(JsonElement row)=>Clock(row,"creature_guid") is { } g&&g is >0 and <=int.MaxValue?(int)g:null;
   T[] Keep<T>(string name,Func<JsonElement,T?> read,Func<T,long> start)where T:class
   {var kept=new List<T>();foreach(var row in Rows(name))if(row.ValueKind==JsonValueKind.Object&&read(row) is { } value)kept.Add(value);else leftOut++;return kept.OrderBy(start).ToArray();}
   // [time, x, y, z, yaw, pitch] rows; a way with one odd row is not drawn at all.
   static Flying[] Way(JsonElement row)
   {
    if(!row.TryGetProperty("flight",out var v)||v.ValueKind!=JsonValueKind.Array||v.GetArrayLength() is 0 or >4000)return [];var way=new List<Flying>();
    foreach(var sample in v.EnumerateArray())
    {
     if(sample.ValueKind!=JsonValueKind.Array)return [];var n=sample.EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.Number&&x.TryGetDouble(out var d)&&Math.Abs(d)<1e12?d:double.NaN).ToArray();
     if(n.Length<4||n.Any(double.IsNaN)||n[1..4].Any(x=>Math.Abs(x)>=1e7)||way.Count>0&&n[0]<=way[^1].TimeMs)return [];way.Add(new((long)n[0],new(n[1],n[2],n[3]),n.Length>4?n[4]:0,n.Length>5?n[5]:0));
    }
    return way.ToArray();
   }
   // A thrown spike is there from its throw; one that was caught in the air never lay anywhere.
   Drop? Fallen(JsonElement r)
   {
    if(At(r) is not { } at||Clock(r,"end_ms") is not { } end)return null;var yaw=Number(r,"yaw")??0;var way=Way(r);
    if(way.Length>0&&way[0].TimeMs<end&&end>0&&way[0].TimeMs<=duration){var lands=Clock(r,"start_ms") is { } s&&s>way[^1].TimeMs&&s<=end?s:way[^1].TimeMs;return new(Math.Max(0,way[0].TimeMs),end,at,yaw,lands>way[^1].TimeMs?[..way,new(lands,at,yaw,0)]:way);}
    return Span(r) is { } span?new(span.Start,span.End,at,yaw,[]):null;
   }
   // A plant or defuse whose start is not in the record is a moment without a length; its end still counts.
   (long Start,long End)? Acted(JsonElement r)=>Span(r)??(Flag(r,"completed")&&Clock(r,"start_ms") is null&&Clock(r,"end_ms") is { } end&&end>0&&end<=duration?(end,end):null);
   var carried=Keep<Carry>("carried",r=>Span(r) is { } s&&Player(r) is { } p?new(p,s.Start,s.End,Guid(r)):null,c=>c.StartMs);
   var dropped=Keep<Drop>("dropped",Fallen,d=>d.StartMs);
   var plants=Keep<Plant>("plants",r=>Acted(r) is { } s&&Player(r) is { } p?new(p,Guid(r),s.Start,s.End,Flag(r,"completed"),At(r),Number(r,"yaw")??0,r.TryGetProperty("site",out var site)&&site.ValueKind==JsonValueKind.String?site.GetString():null):null,p=>p.StartMs);
   var defuses=Keep<Defuse>("defuses",r=>Acted(r) is { } s&&Player(r) is { } p?new(p,Guid(r),s.Start,s.End,Flag(r,"completed"),Clock(r,"half_ms")):null,d=>d.StartMs);
   var exploded=Keep<Explosion>("exploded",r=>Clock(r,"time_ms") is { } t&&t>=0&&t<=duration&&At(r) is { } at?new(t,at):null,e=>e.TimeMs);
   return new(carried,dropped,plants,defuses,exploded,roundStarts,duration,leftOut);
  }
  catch(Exception error)when(error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException){throw new InvalidDataException("The spike's record is malformed.",error);}
 }
}
