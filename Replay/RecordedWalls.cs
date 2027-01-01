using System.IO;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The long walls of abilities (layer "walls", mvm-walls-1): the line each one stands on and when it is up, as recorded. Places are the game's own
// (centimetres, z up). OnFloor: the replay names the points on the floor; else the line is the flight of what laid the wall, above the floor.
sealed record RecordedWall(int ActorGuid,string ClassPath,int Player,long StartMs,long EndMs,bool OnFloor,(long TimeMs,Point3D At)[] Points,(long TimeMs,bool Up)[] Switches);
sealed class RecordedWalls
{
 internal const string Schema="mvm-walls-1";const int MaxRows=5000,MaxPoints=2000,MaxSwitches=2000;
 static readonly RecordedWalls None=new([],0,null);
 readonly ILookup<int,RecordedWall> byActor;
 internal IReadOnlyList<RecordedWall> Rows {get;}internal int Skipped {get;}internal string? Problem {get;}
 RecordedWalls(RecordedWall[] rows,int skipped,string? problem){Rows=rows;Skipped=skipped;Problem=problem;byActor=rows.ToLookup(r=>r.ActorGuid);}
 static readonly ReplayCache<RecordedWalls> cache=new();
 // Verification only: made-up walls in place of the replay's.
 internal static RecordedWalls? CheckRows;
 internal static RecordedWalls LoadBundled()=>CheckRows??cache.Get(LoadFor);
 internal static RecordedWalls LoadFor(ReplayPack pack)
 {
  if(pack.Walls is not { } layer)return None;
  try{return Read(LayerRows.File(layer.Path,layer.Sha256),pack.ReplaySha256,pack.DurationMs);}catch(Exception e)when(LayerRows.Unreadable(e)){return new([],0,e.Message);}
 }
 // One actor can lay several walls one after the other; its number is used again later in a match, so the time has to fit too.
 internal IEnumerable<RecordedWall> For(AbilityData.Object o)=>byActor[o.ActorGuid].Where(w=>w.StartMs>=o.StartMs-1000&&w.StartMs<o.EndMsExclusive+1000&&NativeVfx.Package(w.ClassPath)==NativeVfx.Package(o.ClassPath));
 internal static RecordedWalls Read(byte[] json,string replaySha256,long durationMs)
 {
  using var doc=JsonDocument.Parse(json);var list=LayerRows.Root(doc,Schema,replaySha256).GetProperty("walls");if(list.GetArrayLength()>MaxRows)throw new InvalidDataException("too many walls");
  var rows=new List<RecordedWall>();var skipped=0;
  foreach(var e in list.EnumerateArray())
  {
   if(e.ValueKind!=JsonValueKind.Object||LayerRows.Text(e,"class_path") is not { } path||LayerRows.Ms(e,"actor_guid") is not { } guid||guid is <0 or >int.MaxValue||LayerRows.Text(e,"source") is not("points" or "flight")
    ||LayerRows.Ms(e,"start_ms") is not { } start||LayerRows.Ms(e,"end_ms") is not { } end||start<0||end<=start||start>=durationMs||Line(e) is not { } line||Turns(e) is not { } turns){skipped++;continue;}
   rows.Add(new((int)guid,path,(int)Math.Clamp(LayerRows.Ms(e,"player")??-1,-1,MatchTeams.MaxPlayers),start,Math.Min(end,durationMs),LayerRows.Text(e,"source")=="points",line,turns));
  }
  return new([..rows.OrderBy(r=>r.StartMs)],skipped,null);
 }
 static (long,Point3D)[]? Line(JsonElement e)
 {
  if(!e.TryGetProperty("points",out var list)||list.ValueKind!=JsonValueKind.Array||list.GetArrayLength() is <2 or >MaxPoints)return null;var line=new List<(long,Point3D)>();
  foreach(var p in list.EnumerateArray())
  {if(p.ValueKind!=JsonValueKind.Array||p.GetArrayLength()!=4||LayerRows.Number(p[0]) is not { } t||LayerRows.Number(p[1]) is not { } x||LayerRows.Number(p[2]) is not { } y||LayerRows.Number(p[3]) is not { } z||Math.Abs(x)>1e6||Math.Abs(y)>1e6||Math.Abs(z)>1e6)return null;line.Add(((long)t,new(x,y,z)));}
  return [..line];
 }
 static (long,bool)[]? Turns(JsonElement e)
 {
  if(!e.TryGetProperty("up",out var list)||list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()>MaxSwitches)return null;var turns=new List<(long,bool)>();
  foreach(var p in list.EnumerateArray()){if(p.ValueKind!=JsonValueKind.Array||p.GetArrayLength()!=2||LayerRows.Number(p[0]) is not { } t||p[1].ValueKind is not(JsonValueKind.True or JsonValueKind.False))return null;turns.Add(((long)t,p[1].GetBoolean()));}
  return [..turns];
 }
}
