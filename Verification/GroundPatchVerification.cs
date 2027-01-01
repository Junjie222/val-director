using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Ground an ability covers, with made-up tiles and numbers: the layer and its refusals, the slope of a tile, the material numbers that follow
// from the place, and the squares that are drawn. CPU only.
static class GroundPatchVerification
{
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Ground patches: "+name);passed.Add(name);}
  const string sha="aa";const string fire="/Game/Characters/Alpha/S0/Ability_Q/Patch_Alpha_Fire";
  object Tile(int x,int y,double low,double high,long time,double distance=1)=>new{x,y,time_ms=time,state=0,distance,corners=new[]{new[]{100+x*160d,200+y*160d,low,low+200,0},new[]{100+x*160d,360+y*160d,low,low+200,0},new[]{260+x*160d,360+y*160d,high,high+200,0},new[]{260+x*160d,200+y*160d,high,high+200,0}}};
  byte[] Layer(string schema,string replay,params object[] patches)=>Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{schema,source_replay_sha256=replay,patches}));
  object Patch(int guid,long start,long end,params object[] tiles)=>new{actor_guid=guid,class_path=fire+"."+"Patch_Alpha_Fire_C",player=2,x=100d,y=200d,z=5d,yaw=30d,start_ms=start,end_ms=end,fade_ms=(long?)null,tiles};
  var read=GroundPatches.Read(Layer(GroundPatches.Schema,sha,Patch(7,1000,9000,Tile(0,0,10,26,1016),Tile(-1,0,10,10,1031,3)),Patch(8,2000,1000,Tile(0,0,0,0,2000)),Patch(9,3000,4000),Patch(10,5000,99999,Tile(0,0,0,0,5000),new{x=0})),sha,60000);
  Check(read.Rows.Count==2&&read.Skipped==2&&read.Rows[1].EndMs==60000,"rows and tiles that make no sense are left out and counted, and an end after the match is cut");
  var patch=read.Rows[0];var slope=patch.Tiles[0];
  Check(slope.Middle.X==180&&slope.Middle.Y==280&&Math.Abs(slope.Middle.Z-18)<1e-9&&Math.Abs(slope.SlopeX-.1)<1e-9&&Math.Abs(slope.SlopeY)<1e-9&&Math.Abs(slope.HeightAt(260,280)-26)<1e-9,"a tile lies where its corners do, with their slope");
  Check(patch.Tiles[1] is{SlopeX:0,SlopeY:0,Middle:{X:20,Z:10}},"a level tile is level");
  Check(GroundPatches.Plane([new(0,0,1),new(1,0,2),new(2,0,3)]) is{Height:2,X:0,Y:0},"corners in one line say no slope");
  foreach(var (schema,replay,what) in new[]{("mvm-ground-patches-9",sha,"another version"),(GroundPatches.Schema,"bb","another replay")}){var refused=false;try{GroundPatches.Read(Layer(schema,replay),sha,1000);}catch(Exception e)when(LayerRows.Unreadable(e)){refused=true;}Check(refused,"a layer of "+what+" is refused");}
  EffectLooks.Follows Steps(string json)=>EffectLooks.Follows.Read(0,JsonDocument.Parse(json).RootElement);double[] inputs=[100,200,5,500,.5,2,3,4];
  Check(Steps("[\"c0\"]").Of(inputs)==100&&Steps("[\"p3\",\"rcp\",250,\"mul\"]").Of(inputs)==.5&&Steps("[1,\"d1\",\"sub\",\"saturate\"]").Of(inputs)==0&&Steps("[\"c1\",0,\"div\"]").Of(inputs)==0,"a number follows from the place by its steps, and an impossible one is 0");
  foreach(var bad in new[]{"[]","[\"add\"]","[1,2]","[\"c4\"]","[\"tan\"]","[\"number\"]","[\"4\"]"}){var refused=false;try{Steps(bad);}catch(Exception e)when(LayerRows.Unreadable(e)){refused=true;}Check(refused,"steps "+bad+" are refused");}
  var look=new EffectLooks.Look(fire,new EffectLooks.Program?[4],MapSurfaces.Blend.Translucent,false,true,[9,9,9,9],[]){Open=[new(1,Steps("[\"c2\"]").Steps),new(3,Steps("[\"d0\"]").Steps)]};
  Check(look.With([1,2,3,4],[.25]).SequenceEqual(new[]{9f,3,9,.25f})&&look.Values.SequenceEqual(new[]{9f,9,9,9}),"filling in a place leaves the material's own numbers alone");
  var (corners,triangles)=NativeVfxScene.PatchCorners(patch.Tiles,250);const int F=EffectLooks.CornerFloats;
  Check(corners.Length==2*4*F&&triangles.Length==12&&triangles.Max()==7&&corners[0]==55&&corners[1]==155&&Math.Abs(corners[2]-(18-12.5-0+3))<1e-4&&corners[10]==0&&corners[2*F]==305&&corners[2*F+10]==1&&corners[2*F+11]==1,"every tile gets one square on its slope with the picture once over it");
  for(var i=0;i<triangles.Length;i+=3){Vector3D P(int k)=>new(corners[triangles[i+k]*F],corners[triangles[i+k]*F+1],0);if(Vector3D.CrossProduct(P(1)-P(0),P(2)-P(0)).Z<=0)throw new InvalidOperationException("Ground patches: a square faces down");}passed.Add("all squares face up");
  var boxes=NativeVfxScene.PatchBox(patch.Tiles,40,250);var level=boxes[1];var over=boxes[0].Transform(new Point3D(-.5,0,0));var into=boxes[0].Transform(new Vector3D(1,0,0));
  Check(boxes.Length==2&&level.Transform(new Point3D(-.5,.5,.5)) is var top&&Math.Abs(top.X-145)<1e-9&&Math.Abs(top.Z-30)<1e-9&&level.Determinant>0&&Math.Abs(into.Length-40)<1e-9&&Math.Abs(Vector3D.DotProduct(into,new(1,0,.1)))<1e-9&&over.Z>18,"every tile gets one box around it, thrown down through its slope");
  var sides=NativeVfxScene.MarkBox;for(var i=0;i<sides.Indices.Length;i+=3){Point3D P(int k)=>sides.Positions[sides.Indices[i+k]];var middle=(Vector3D)P(0)+(Vector3D)P(1)+(Vector3D)P(2);if(Vector3D.DotProduct(Vector3D.CrossProduct(P(1)-P(0),P(2)-P(0)),middle)>=0)throw new InvalidOperationException("Ground patches: a side of the box is turned the wrong way");}passed.Add("all sides of the box are turned as the game's");
  NativeVfx.Actor Class(params (string,double)[] s)=>new(fire,[],s.ToDictionary(x=>x.Item1,x=>x.Item2),default,[],new Dictionary<string,string>());
  Check(Math.Abs(NativeVfxScene.PatchReaches(Class(("SpreadDelay",.2),("SpreadSpeed",320)),patch,patch.Tiles[1])-1.2)<1e-9&&Math.Abs(NativeVfxScene.PatchReaches(Class(),patch,patch.Tiles[0])-.016)<1e-9,"a far tile is reached later, and none before the replay has it");
  object Grid(params object[] cells)=>new{actor_guid=11,class_path=fire+".Patch_Alpha_Fire_C",x=100d,y=200d,z=5d,start_ms=1000,end_ms=8000,fade_ms=7000,tiles=Array.Empty<object>(),cells};
  var field=GroundPatches.Read(Layer(GroundPatches.Schema,sha,Grid(new double[]{0,0,4,64,0,3,0,0,1},new double[]{-1,2,10,70,2.414,3,-.6,0,.8},new double[]{3,0,4,64,3,2,0,0,1},new double[]{1,1}),Grid(new double[]{3,0,4,64,3,2,0,0,1})),sha,60000);
  var cells=field.Rows[0].Tiles;Check(field.Rows is [{Cells:true,TileCm:200}]&&cells.Length==2&&field.Skipped==1&&cells[0].Middle==new Point3D(100,200,4)&&cells[1].Middle==new Point3D(-100,600,10)&&Math.Abs(cells[1].SlopeX-.75)<1e-9,"a recorded grid gives one tile for every covered cell, the first around the middle itself; a cell that is cut off is not covered");
  Check(Math.Abs(NativeVfxScene.PatchReaches(Class(("SpreadDelay",.5),("SpreadSpeed",800)),field.Rows[0],cells[0])-.5)<1e-9&&Math.Abs(NativeVfxScene.PatchReaches(Class(("SpreadDelay",.5),("SpreadSpeed",800)),field.Rows[0],cells[1])-1.1035)<1e-9,"the effect of a cell starts when the field gets there");
  var lean=NativeVfxScene.CellPlace(cells[1]);Check(Math.Abs(lean.Determinant-1)<1e-9&&Math.Abs(lean.Transform(new Vector3D(100,0,0)).Z-60)<1e-9&&NativeVfxScene.CellPlace(cells[0])==new Matrix3D(1,0,0,0,0,1,0,0,0,0,1,0,100,200,4,1),"the effect of a cell leans with its floor");
  var wide=NativeVfxScene.MarkWorld(new Matrix3D(30,0,0,0,0,170,0,0,0,0,170,0,5,6,7,1));Check(wide.Transform(new Point3D(.5,.5,-.5))==new Point3D(35,176,-163),"the size of a mark goes from its middle to its side");
  return passed;
 }
}
