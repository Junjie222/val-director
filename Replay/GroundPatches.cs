using System.IO;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The ground an ability covers (layer "ground_patches", mvm-ground-patches-1): the tiles the game worked out on the floor for a fire, a slow, a
// net or a wire, as recorded. Places are the game's own (centimetres, z up). How a tile looks is not part of it.
sealed record GroundTile(Point3D Middle,double SlopeX,double SlopeY,long TimeMs,double Steps,bool Whole)
{internal double HeightAt(double x,double y)=>Middle.Z+(x-Middle.X)*SlopeX+(y-Middle.Y)*SlopeY;}
// TileCm: how wide a tile is. Cells: the ground was recorded as cells of a grid around the middle (Sage's slow), not as tiles with corners.
sealed record GroundPatch(int ActorGuid,string ClassPath,int Player,Point3D Middle,long StartMs,long EndMs,long? FadeMs,GroundTile[] Tiles){internal double TileCm {get;init;}=GroundPatches.TileCm;internal bool Cells {get;init;}}
sealed class GroundPatches
{
 internal const string Schema="mvm-ground-patches-1";internal const double TileCm=160,CellCm=200;const int MaxRows=20000,MaxTiles=400;
 static readonly GroundPatches None=new([],0,null);
 readonly ILookup<int,GroundPatch> byActor;
 internal IReadOnlyList<GroundPatch> Rows {get;}internal int Skipped {get;}internal string? Problem {get;}
 GroundPatches(GroundPatch[] rows,int skipped,string? problem){Rows=rows;Skipped=skipped;Problem=problem;byActor=rows.ToLookup(r=>r.ActorGuid);}
 static readonly ReplayCache<GroundPatches> cache=new();
 // Verification only: made-up patches in place of the replay's.
 internal static GroundPatches? CheckRows;
 internal static GroundPatches LoadBundled()=>CheckRows??cache.Get(LoadFor);
 internal static GroundPatches LoadFor(ReplayPack pack)
 {
  if(pack.GroundPatches is not { } layer)return None;
  try{return Read(LayerRows.File(layer.Path,layer.Sha256),pack.ReplaySha256,pack.DurationMs);}catch(Exception e)when(LayerRows.Unreadable(e)){return new([],0,e.Message);}
 }
 // An actor number is used again later in a match, so the start has to fit too.
 internal GroundPatch? For(AbilityData.Object o){foreach(var p in byActor[o.ActorGuid])if(Math.Abs(p.StartMs-o.StartMs)<=1000&&NativeVfx.Package(p.ClassPath)==NativeVfx.Package(o.ClassPath))return p;return null;}
 internal static GroundPatches Read(byte[] json,string replaySha256,long durationMs)
 {
  using var doc=JsonDocument.Parse(json);var list=LayerRows.Root(doc,Schema,replaySha256).GetProperty("patches");if(list.GetArrayLength()>MaxRows)throw new InvalidDataException("too many ground patches");
  var rows=new List<GroundPatch>();var skipped=0;
  foreach(var e in list.EnumerateArray())
  {
   if(e.ValueKind!=JsonValueKind.Object||LayerRows.Text(e,"class_path") is not { } path||LayerRows.Ms(e,"actor_guid") is not { } guid||guid is <0 or >int.MaxValue||LayerRows.Number(e,"x") is not { } x||LayerRows.Number(e,"y") is not { } y||LayerRows.Number(e,"z") is not { } z
    ||LayerRows.Ms(e,"start_ms") is not { } start||LayerRows.Ms(e,"end_ms") is not { } end||start<0||end<=start||start>=durationMs){skipped++;continue;}
   var middle=new Point3D(x,y,z);var tiles=new List<GroundTile>();
   if(e.TryGetProperty("tiles",out var all)&&all.ValueKind==JsonValueKind.Array)foreach(var t in all.EnumerateArray()){if(tiles.Count<MaxTiles&&t.ValueKind==JsonValueKind.Object&&Tile(t,middle,start) is { } tile)tiles.Add(tile);else skipped++;}
   var cells=tiles.Count==0;if(cells&&e.TryGetProperty("cells",out all)&&all.ValueKind==JsonValueKind.Array)foreach(var c in all.EnumerateArray()){if(tiles.Count<MaxTiles&&Cell(c,middle,start,out var inside)){if(inside is not null)tiles.Add(inside);}else skipped++;}
   if(tiles.Count==0)continue;rows.Add(new((int)guid,path,(int)Math.Clamp(LayerRows.Ms(e,"player")??-1,-1,MatchTeams.MaxPlayers),middle,start,Math.Min(end,durationMs),LayerRows.Ms(e,"fade_ms"),[..tiles]){Cells=cells,TileCm=cells?CellCm:TileCm});
  }
  return new([..rows.OrderBy(r=>r.StartMs)],skipped,null);
 }
 // A tile is a square of the floor on the world's own axes, counted from the middle of the patch; its recorded corners give its height and slope.
 static GroundTile? Tile(JsonElement t,Point3D middle,long start)
 {
  if(LayerRows.Ms(t,"x") is not { } i||LayerRows.Ms(t,"y") is not { } j||Math.Abs(i)>100||Math.Abs(j)>100||LayerRows.Ms(t,"time_ms") is not { } time||!t.TryGetProperty("corners",out var list)||list.ValueKind!=JsonValueKind.Array)return null;
  double cx=middle.X+(i+.5)*TileCm,cy=middle.Y+(j+.5)*TileCm;var corners=new List<Point3D>();
  foreach(var c in list.EnumerateArray())if(c.ValueKind==JsonValueKind.Array&&c.GetArrayLength()>=3&&LayerRows.Number(c[0]) is { } x&&LayerRows.Number(c[1]) is { } y&&LayerRows.Number(c[2]) is { } z)corners.Add(new(x-cx,y-cy,z));
  if(corners.Count<3)return null;var (height,sx,sy)=Plane(corners);return new(new(cx,cy,height),sx,sy,Math.Max(time,start),LayerRows.Number(t,"distance")??0,LayerRows.Ms(t,"state")==0);
 }
 // One step of the grid: column, row, floor, ceiling, steps from the middle, state (3 = covered, 2 = reached but cut off, so not covered) and the
 // floor's normal. The first cell lies around the middle itself.
 static bool Cell(JsonElement c,Point3D middle,long start,out GroundTile? inside)
 {
  inside=null;if(c.ValueKind!=JsonValueKind.Array||c.GetArrayLength()<9)return false;var v=new double[9];for(var k=0;k<9;k++){if(LayerRows.Number(c[k]) is not { } n)return false;v[k]=n;}
  if(Math.Abs(v[0])>100||Math.Abs(v[1])>100||v[4]<0)return false;if(v[5]!=3)return true;var level=v[8]<.35;
  inside=new(new(middle.X+v[0]*CellCm,middle.Y+v[1]*CellCm,v[2]),level?0:-v[6]/v[8],level?0:-v[7]/v[8],start,v[4]+1,true);return true;
 }
 // The plane through the corners, x and y counted from the tile's middle; level where they do not say a slope.
 internal static (double Height,double X,double Y) Plane(IReadOnlyList<Point3D> corners)
 {
  double n=corners.Count,mx=corners.Sum(c=>c.X)/n,my=corners.Sum(c=>c.Y)/n,mz=corners.Sum(c=>c.Z)/n,xx=0,yy=0,xy=0,xz=0,yz=0;
  foreach(var c in corners){double x=c.X-mx,y=c.Y-my,z=c.Z-mz;xx+=x*x;yy+=y*y;xy+=x*y;xz+=x*z;yz+=y*z;}
  var d=xx*yy-xy*xy;if(d<1e-3*xx*yy||d<=1e-6)return(mz,0,0);double sx=(xz*yy-yz*xy)/d,sy=(yz*xx-xz*xy)/d;return Math.Abs(sx)>2||Math.Abs(sy)>2?(mz,0,0):(mz-mx*sx-my*sy,sx,sy);
 }
}
