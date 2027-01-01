using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Parts of the map that change during a match, from the replay's layer "map_objects" (mvm-map-objects-1): ultimate orbs until they are
// taken, walls of the level that break and come back, doors that move. The times are recorded. Walls and doors come from the prepared map
// (layer "objects", mvm-map-object-assets-1), found by the name the replay gives, or for small breakable props by their place. An object
// without a prepared mesh is left out and counted, never replaced by something else.
enum MapObjectKind{Orb,Wall,Door}
readonly record struct MapObjectSpan(long StartMs,long EndMs,bool? Open=null);
sealed record MatchMapObject(MapObjectKind Kind,int Guid,string Name,string ClassPath,Point3D? Location,DroppedWeaponData.Rotator Rotation,Vector3D Scale,long StartMs,long EndMs,IReadOnlyList<MapObjectSpan> Gone,IReadOnlyList<MapObjectSpan> Moves)
{
 // A small breakable that never broke is right as the map has it, with or without its own mesh.
 internal bool OfTheMap=>Kind==MapObjectKind.Wall&&Location is not null&&Gone.Count==0;
 internal bool ShownAt(double time)=>time>=StartMs&&time<EndMs&&!Gone.Any(g=>time>=g.StartMs&&time<g.EndMs);
 // The recorded door change nearest before a move says whether it opens (true) or closes (false); with no recorded state the old direction is kept.
 internal (double Fraction,bool Closing,long Round) MoveAt(double time,IReadOnlyList<long> rounds)
 {
  var round=0L;foreach(var start in rounds)if(start<=time&&start>round)round=start;double fraction=0;var closing=false;
  foreach(var m in Moves)if(m.StartMs>=round&&m.StartMs<=time){fraction=m.EndMs<=m.StartMs?1:Math.Clamp((time-m.StartMs)/(m.EndMs-m.StartMs),0,1);closing=m.Open==false;}
  return(fraction,closing,round);
 }
 // 0 = as the round began, 1 = fully open/moved; closing moves run back from 1 to 0. A moved door goes back when the next round begins.
 internal double MovedAt(double time,IReadOnlyList<long> rounds)
 {
  var (fraction,closing,_)=MoveAt(time,rounds);return closing?1-fraction:fraction;
 }
}
sealed class MatchMapObjects
{
 internal const string Schema="mvm-map-objects-1",IdPrefix="match-object/";const int MaxRows=4000,MaxSpans=2000;
 internal IReadOnlyList<MatchMapObject> Rows {get;}
 internal int Skipped {get;}internal string? Problem {get;}
 internal IReadOnlyList<long> Rounds {get;}
 MatchMapObjects(MatchMapObject[] rows,long[] rounds,int skipped,string? problem){Rows=rows;Rounds=rounds;Skipped=skipped;Problem=problem;}
 static readonly MatchMapObjects None=new([],[],0,null);
 static readonly ReplayCache<MatchMapObjects> cache=new();
 internal static bool Available=>ReplayPacks.Active.MapObjects is not null;
 internal static MatchMapObjects LoadBundled()=>cache.Get(p=>LoadFor(p,p.MapObjects is null?[]:[..MatchData.LoadBundled().Rounds.Select(r=>r.StartMs)]));
 internal static MatchMapObjects LoadFor(ReplayPack pack,long[] rounds)
 {
  if(pack.MapObjects is not { } layer)return None;
  try{return Read(LayerRows.File(layer.Path,layer.Sha256),pack.ReplaySha256,pack.DurationMs,rounds);}
  catch(Exception e)when(LayerRows.Unreadable(e)){return new([],[],0,e.Message);}
 }
 internal static MatchMapObjects Read(byte[] json,string replaySha256,long durationMs,long[] rounds)
 {
  using var doc=JsonDocument.Parse(json);var root=LayerRows.Root(doc,Schema,replaySha256);
  if((LayerRows.Text(root,"coordinates")??"ue_source_cm")!="ue_source_cm")throw new InvalidDataException("unknown coordinates");
  var rows=new List<MatchMapObject>();var skipped=0;
  // [[start, end or null], ...]: a part without an end stays broken; a move without an end is taken as done at once.
  static List<MapObjectSpan>? Spans(JsonElement e,string name,long? last)
  {
   var spans=new List<MapObjectSpan>();if(!e.TryGetProperty(name,out var list)||list.ValueKind==JsonValueKind.Null)return spans;if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()>MaxSpans)return null;
   foreach(var s in list.EnumerateArray())
   {
    if(s.ValueKind!=JsonValueKind.Array||s.GetArrayLength()!=2||LayerRows.Number(s[0]) is not { } from)return null;
    var to=s[1].ValueKind==JsonValueKind.Null?last??from:LayerRows.Number(s[1]);if(to is not { } end||end<from)return null;spans.Add(new((long)Math.Round(from),(long)Math.Round(end)));
   }
   return spans;
  }
  static List<(long TimeMs,bool Open)>? DoorChanges(JsonElement e)
  {
   var list=new List<(long TimeMs,bool Open)>();if(!e.TryGetProperty("changes",out var row)||row.ValueKind==JsonValueKind.Null)return list;
   if(row.ValueKind!=JsonValueKind.Array||row.GetArrayLength()>MaxSpans)return null;
   foreach(var change in row.EnumerateArray())
   {
    if(change.ValueKind!=JsonValueKind.Object||LayerRows.Ms(change,"time_ms") is not { } time||!change.TryGetProperty("values",out var values)||values.ValueKind!=JsonValueKind.Object)continue;
    foreach(var value in values.EnumerateObject())
    {
     if(!value.Name.Equals("IsOpen",StringComparison.OrdinalIgnoreCase))continue;
     bool? open=value.Value.ValueKind switch{JsonValueKind.True=>true,JsonValueKind.False=>false,JsonValueKind.Number=>LayerRows.Number(value.Value) is { } n?n!=0:null,_=>null};
     if(open is { } state)list.Add((time,state));
    }
   }
   return [..list.OrderBy(c=>c.TimeMs)];
  }
  void Add(MapObjectKind kind,JsonElement e)
  {
   if(e.ValueKind!=JsonValueKind.Object||LayerRows.Ms(e,"start_ms") is not { } start||LayerRows.Ms(e,"end_ms") is not { } end||start<0||end<=start||start>=durationMs){skipped++;return;}
   var name=LayerRows.Text(e,"actor_name")??"";var path=LayerRows.Text(e,"class_path")??"";
   Point3D? at=LayerRows.Number(e,"x") is { } x&&LayerRows.Number(e,"y") is { } y&&LayerRows.Number(e,"z") is { } z?new Point3D(x,y,z):null;
   var scale=new Vector3D(1,1,1);if(e.TryGetProperty("scale",out var s)&&s.ValueKind==JsonValueKind.Array&&s.GetArrayLength()==3&&LayerRows.Number(s[0]) is { } sx&&LayerRows.Number(s[1]) is { } sy&&LayerRows.Number(s[2]) is { } sz)scale=new(sx,sy,sz);
   if(name.Length==0&&(path.Length==0||at is null)||Math.Min(Math.Abs(scale.X),Math.Min(Math.Abs(scale.Y),Math.Abs(scale.Z)))<1e-6){skipped++;return;}
   if(Spans(e,"breaks",long.MaxValue) is not { } gone||Spans(e,"moves",null) is not { } moves){skipped++;return;}
   if(DoorChanges(e) is not { } changes){skipped++;return;}
   if(changes.Count>0&&moves.Count>0)
   {
    bool? OpenAt(long at){bool? state=null;foreach(var change in changes)if(change.TimeMs<=at)state=change.Open;return state;}
    for(var i=0;i<moves.Count;i++)moves[i]=moves[i] with{Open=OpenAt(moves[i].StartMs)??moves[i].Open};
   }
   if((LayerRows.Ms(e,"picked_up_ms")??LayerRows.Ms(e,"broken_ms")) is { } taken&&taken>=start)gone.Add(new(taken,long.MaxValue));
   rows.Add(new(kind,(int)(LayerRows.Ms(e,"actor_guid")??0),name,path,at,new(LayerRows.Number(e,"pitch")??0,LayerRows.Number(e,"yaw")??0,LayerRows.Number(e,"roll")??0),scale,start,Math.Min(end,durationMs),gone,moves));
  }
  foreach(var (list,kind) in new[]{("orbs",MapObjectKind.Orb),("walls",MapObjectKind.Wall),("doors",MapObjectKind.Door)})
   if(root.TryGetProperty(list,out var values)&&values.ValueKind==JsonValueKind.Array){if(values.GetArrayLength()>MaxRows)throw new InvalidDataException("too many map objects");foreach(var e in values.EnumerateArray())Add(kind,e);}
  return new([..rows],rounds,skipped,null);
 }
 // The objects drawn at a time, with the prepared mesh and place of each.
 internal IEnumerable<(SceneObjectPose Pose,MapObjectAsset Asset)> At(double time,MapObjectAssets assets)
 {
  for(var i=0;i<Rows.Count;i++)
  {
   var o=Rows[i];if(!o.ShownAt(time)||assets.For(o) is not { } asset)continue;
   var world=RecordedDroppedWeapons.ActorTransform(asset.Location,asset.Rotation,asset.Scale);
   if(o.Moves.Count>0&&asset.Move is { } move)
   {
    var (fraction,closing,_)=o.MoveAt(time,Rounds);var way=asset.Way(fraction);var moved=closing?1-way:way;
    if(moved>0){var by=RecordedDroppedWeapons.Native(new Point3D(move.X*moved,move.Y*moved,move.Z*moved));world.Translate(new Vector3D(by.X,by.Y,by.Z));}
   }
   yield return new(Pose(i.ToString(System.Globalization.CultureInfo.InvariantCulture),asset,world),asset);
  }
  // Objects of the map that the replay never mentions stood as the level places them all match long.
  if(named is not { } used||used.Item1!=assets)named=used=new(assets,new HashSet<MapObjectAsset>(Rows.Select(assets.For).OfType<MapObjectAsset>(),ReferenceEqualityComparer.Instance));
  for(var i=0;i<assets.Placed.Count;i++)if(assets.Placed[i] is var asset&&!used.Item2.Contains(asset))yield return new(Pose("level/"+i.ToString(System.Globalization.CultureInfo.InvariantCulture),asset,RecordedDroppedWeapons.ActorTransform(asset.Location,asset.Rotation,asset.Scale)),asset);
 }
 Tuple<MapObjectAssets,HashSet<MapObjectAsset>>? named;
 // The first of these objects in the way of a line at a time, nearer than range, with its face turned to the line; null = none.
 internal (double Distance,Vector3D Normal)? InTheWay(double time,MapObjectAssets assets,Point3D from,Vector3D way,double range)
 {
  var best=range;Vector3D? face=null;
  foreach(var (pose,asset) in At(time,assets))
  {
   if(assets.Load(asset) is not { } parts)continue;var back=pose.Transform;if(!back.HasInverse)continue;back.Invert();var start=back.Transform(from);var along=back.Transform(way);
   foreach(var part in parts)
   {
    Point3D Corner(int i){var k=part.Indices[i]*12;return new(part.Vertices[k],part.Vertices[k+1],part.Vertices[k+2]);}
    for(var i=0;i+2<part.Indices.Length;i+=3)
    {
     Point3D a=Corner(i),b=Corner(i+1),c=Corner(i+2);if(!WorldRays.Triangle(start,along,a,b,c,best,out var t))continue;
     a=pose.Transform.Transform(a);var normal=Vector3D.CrossProduct(pose.Transform.Transform(b)-a,pose.Transform.Transform(c)-a);if(normal.LengthSquared<1e-12)continue;normal.Normalize();best=t;face=Vector3D.DotProduct(normal,way)>0?-normal:normal;
    }
   }
  }
  return face is { } turned?(best,turned):null;
 }
 static SceneObjectPose Pose(string id,MapObjectAsset asset,Matrix3D world)=>new(new SceneObject{Id=IdPrefix+id,Kind="prop",Name=asset.ActorName,Asset=asset.Sha256},world);
 // How many objects of each kind have no prepared mesh and no other way to be drawn (an orb is an effect).
 internal IReadOnlyDictionary<MapObjectKind,int> Unprepared(MapObjectAssets assets,Func<MatchMapObject,bool>? drawn=null)=>Rows.Where(o=>assets.For(o) is null&&!o.OfTheMap&&drawn?.Invoke(o)!=true).GroupBy(o=>o.Kind).ToDictionary(g=>g.Key,g=>g.Count());
}
// The prepared mesh of one object of the level, where the level puts it, and for a door how far it goes. Curve: share of the time, share
// of the way (the game's own door curve; without one it moves evenly).
sealed record MapObjectAsset(string File,string Sha256,string ActorName,Point3D Location,DroppedWeaponData.Rotator Rotation,Vector3D Scale,Vector3D? Move,IReadOnlyList<(double Time,double Way)> Curve)
{
 internal double Way(double time)
 {
  for(var i=1;i<Curve.Count;i++)if(time<=Curve[i].Time){var (a,b)=(Curve[i-1],Curve[i]);return a.Way+(b.Way-a.Way)*(time-a.Time)/(b.Time-a.Time);}
  return time;
 }
}
sealed class MapObjectAssets
{
 internal const string Schema="mvm-map-object-assets-1",LayerName="objects";const int MaxAssets=2000;
 const double SamePlaceCm=1;readonly List<MapObjectAsset> placed=[];readonly Dictionary<string,RecordedPlayers.Part[]?> parts=new(StringComparer.Ordinal);
 internal static MapObjectAssets None {get;}=new();
 internal int Count=>placed.Count;internal IReadOnlyList<MapObjectAsset> Placed=>placed;internal string? Problem {get;private init;}
 // Doors and shields of this map whose state a replay does not tell: named, never drawn.
 internal IReadOnlyList<string> NotRead {get;private set;}=[];
 // What else the map is built without, by kind: "water", "decals", "glows", "particles", "terrain", "unreadable".
 internal IReadOnlyDictionary<string,int> LeftOut {get;private set;}=new Dictionary<string,int>();
 // A map prepared before this layer existed has no "objects" layer: its walls and doors stay missing until it is prepared again.
 static readonly object gate=new();static (MapPack Map,MapObjectAssets Assets)? shared;
 // The same meshes for everyone who asks about the open map.
 internal static MapObjectAssets Shared(MapPack? map)
 {
  if(map is null)return None;
  lock(gate){if(shared is { } known&&ReferenceEquals(known.Map,map))return known.Assets;var made=LoadFor(map);shared=(map,made);return made;}
 }
 internal static MapObjectAssets LoadFor(MapPack? map)
 {
  if(map is null)return None;
  try{return map.Layer(LayerName) is { } layer?Read(LayerRows.File(layer.Path,layer.Sha256),layer.Folder,map.Codename):None;}
  catch(Exception e)when(LayerRows.Unreadable(e)){return new(){Problem=e.Message};}
 }
 internal static MapObjectAssets Read(byte[] json,string folder,string codename)
 {
  using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
  if(root.GetProperty("schema").GetString()!=Schema||!string.Equals(root.GetProperty("codename").GetString(),codename,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("the map objects belong to another map or version");
  var result=new MapObjectAssets();if(root.TryGetProperty("not_read",out var unread)&&unread.ValueKind==JsonValueKind.Array)result.NotRead=[..unread.EnumerateArray().Take(MaxAssets).Where(n=>n.ValueKind==JsonValueKind.String).Select(n=>n.GetString()!)];
  if(root.TryGetProperty("left_out",out var without)&&without.ValueKind==JsonValueKind.Object)result.LeftOut=without.EnumerateObject().Take(32).Where(p=>p.Value.ValueKind==JsonValueKind.Number&&p.Value.TryGetInt32(out var n)&&n>0).ToDictionary(p=>p.Name,p=>p.Value.GetInt32());
  var list=root.GetProperty("objects");if(list.GetArrayLength()>MaxAssets)throw new InvalidDataException("too many map objects");
  static double[]? Three(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Array&&v.GetArrayLength()==3&&v.EnumerateArray().Select(LayerRows.Number).ToArray() is var n&&n.All(q=>q is not null)?[..n.Select(q=>q!.Value)]:null;
  static (double,double)[] Curve(JsonElement e)
  {
   if(!e.TryGetProperty("move_curve",out var v)||v.ValueKind!=JsonValueKind.Array)return [];
   var points=v.EnumerateArray().Select(p=>p.ValueKind==JsonValueKind.Array&&p.GetArrayLength()==2&&LayerRows.Number(p[0]) is { } t&&LayerRows.Number(p[1]) is { } w?(t,w):throw new InvalidDataException("a door has a bad curve")).ToArray();
   return points.Length>1&&points[0]==(0d,0d)&&points[^1]==(1d,1d)&&points.Zip(points.Skip(1)).All(p=>p.First.t<p.Second.t)?points:throw new InvalidDataException("a door has a bad curve");
  }
  foreach(var e in list.EnumerateArray())
  {
   var sha=e.GetProperty("sha256").GetString()!;if(sha.Length!=64||!sha.All(char.IsAsciiHexDigitLower))throw new InvalidDataException("bad mesh identity");
   var at=Three(e,"location");var turn=Three(e,"rotation")??[0,0,0];var size=Three(e,"scale")??[1,1,1];var move=Three(e,"move");var name=LayerRows.Text(e,"actor_name")??"";
   if(name.Length==0||at is null)throw new InvalidDataException("a map object has no name or place");
   result.placed.Add(new(ReplayPacks.Inside(folder,e.GetProperty("file").GetString()!),sha,name,new(at[0],at[1],at[2]),new(turn[0],turn[1],turn[2]),new(size[0],size[1],size[2]),move is null?null:new(move[0],move[1],move[2]),Curve(e)));
  }
  return result;
 }
 internal MapObjectAsset? For(MatchMapObject o)=>o.Location is { } at?o.Kind==MapObjectKind.Orb?null:placed.Find(a=>(a.Location-at).Length<=SamePlaceCm):placed.Find(a=>a.ActorName==o.Name);
 // A mesh that is gone or changed on disk is left out like one that was never prepared.
 internal RecordedPlayers.Part[]? Load(MapObjectAsset asset)
 {
  lock(parts){if(!parts.TryGetValue(asset.Sha256,out var known))parts[asset.Sha256]=known=Read(asset);return known;}
 }
 static RecordedPlayers.Part[]? Read(MapObjectAsset asset)
 {
  try
  {
   if(new FileInfo(asset.File).Length>64<<20)throw new InvalidDataException("the mesh is too large");
   var glb=GltfScene.Load(asset.File,100,null,null,(asset.Sha256,"The map object mesh changed."));var models=glb.Model.Children.OfType<GeometryModel3D>().ToArray();
   return [..models.Select(m=>NativePropCatalog.Part((MeshGeometry3D)m.Geometry,m.Material,m.BackMaterial is not null,glb.GpuBlendMaterials.Contains(m.Material),glb.GpuOpaqueAlphaMaterials.Contains(m.Material)))];
  }
  catch(Exception e)when(LayerRows.Unreadable(e)){return null;}
 }
}
