using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Spray paint (SprayPaint.cs), CPU/WPF only: saving (projects without paint keep their bytes, the user's projects re-save byte for byte,
// paint round-trips), refusals, the brush path, projection over corners and edges but never through a wall, soft edge and overspray,
// the eraser, group opacity and hiding, draw on, the spatial hash the shaders use, White world keep/bleach, image sprays (copy, hash,
// decode, orientation, wrap) and the Paint tool keybind. --verify-spray-paint <new-dir>
static partial class SprayPaintVerification
{
 static readonly List<string> checks=[];static readonly JsonObject stats=[];
 static void Check(bool ok,string name){if(!ok)throw new InvalidDataException("Spray paint failed: "+name);checks.Add(name);}
 static void Refuses(Action a,string name){try{a();}catch(InvalidDataException){checks.Add(name);return;}throw new InvalidDataException("Spray paint failed (accepted): "+name);}
 internal static int Run(string output)
 {
  output=Path.GetFullPath(output);if(Directory.Exists(output)||File.Exists(output))throw new IOException("Use a new spray paint output directory.");Directory.CreateDirectory(output);
  var savedFolder=ScreenMedia.ProjectFolder;var savedRays=WorldRays.Current;var passed=false;
  try{PersistenceChecks(output);BrushChecks();ProjectionChecks();CompositingChecks();GridChecks();ImageChecks(output);KeybindChecks();passed=true;return 0;}
  finally
  {
   ScreenMedia.ProjectFolder=savedFolder;WorldRays.BindForChecks(savedRays);Environment.SetEnvironmentVariable("MVM_SPRAY_PAINT_OFF",null);
   File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{Passed=passed,Count=checks.Count,Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));
  }
 }
 static readonly string[] HeadObjectFields=["Id","Name","Kind","Hidden","X","Y","Z","Yaw","Pitch","Roll","ScaleX","ScaleY","ScaleZ","Attachment","Player","Red","Green","Blue","Temperature","Intensity","RangeCm","RadiusCm","WidthCm","HeightCm","InnerCone","OuterCone","Shadows"];
 internal static PaintStroke Line(Point3D a,Point3D b,Vector3D n,int points,double size=15,double soft=.3,double r=1,double g=0,double bl=0,bool erase=false,bool keep=true)
 {
  var p=new List<double>();n.Normalize();for(var i=0;i<points;i++){var t=points==1?0:i/(double)(points-1);var q=a+(b-a)*t;p.AddRange([Math.Round(q.X,1),Math.Round(q.Y,1),Math.Round(q.Z,1),Math.Round(n.X,3),Math.Round(n.Y,3),Math.Round(n.Z,3)]);}
  return new PaintStroke{Red=r,Green=g,Blue=bl,Size=size,Softness=soft,Points=[..p],Erase=erase,WhiteWorld=keep};
 }
 internal static SceneObject Group(string name,params PaintStroke[] strokes)=>new(){Kind="paint",Name=name,Shadows=false,Paint=new PaintSettings{Strokes=strokes}};
 static SprayPaint.Frame FrameOf(params SceneObject[] objects)=>SprayPaint.Build(new CompositionSettings{Objects=objects},0);
 static float A(SprayPaint.Frame f,Point3D p,Vector3D n,float fp=4)=>SprayPaint.Cover(f,p,n,fp).A;

 // ---- saving
 static void PersistenceChecks(string output)
 {
  var light=JsonNode.Parse(JsonSerializer.Serialize(new SceneObject{Name="Rim"}))!.AsObject();Check(light.Select(p=>p.Key).SequenceEqual(HeadObjectFields),"Lights and props save exactly the fields they saved before (no Paint)");
  var look=JsonSerializer.Serialize(new CompositionSettings());Check(!look.Contains("PaintBleached",StringComparison.Ordinal)&&!JsonSerializer.Serialize(CompositionState.Merge(null,new CompositionSettings())).Contains("Paint",StringComparison.Ordinal),"Look settings and presets without the paint switch write no new field");
  var bleached=new CompositionSettings{PaintBleached=true};Check(CompositionState.Read(CompositionState.Merge(null,bleached))!.PaintBleached,"Look > World style 'Paint keeps its colours' off round-trips through a project");
  var p=CineProject.CreateNew("Spray test",new string('a',64),"",new DateTimeOffset(2026,11,7,0,0,0,TimeSpan.Zero));var empty=CineProjectStore.Serialize(p);
  p.SceneObjects=[new SceneObject{Name="Rim",X=5}];var withLight=CineProjectStore.Serialize(p);
  var resaved=CineProjectStore.Serialize(CineProjectStore.Parse(withLight));if(!resaved.SequenceEqual(withLight)){File.WriteAllBytes(Path.Combine(output,"light-project.json"),withLight);File.WriteAllBytes(Path.Combine(output,"light-project-resaved.json"),resaved);}
  Check(!Encoding.UTF8.GetString(withLight).Contains("\"Paint\":",StringComparison.Ordinal),"A project with a light writes no paint field");Check(resaved.SequenceEqual(withLight),"A project with a light and no paint round-trips byte for byte");
  p.SceneObjects=null;Check(CineProjectStore.Serialize(p).SequenceEqual(empty),"Removing every object restores the empty project's bytes");
  // The user's own projects: copies only, never the originals.
  var mine=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"VALORANT Movie Maker","Projects");var copies=Path.Combine(output,"user-project-copies");Directory.CreateDirectory(copies);int same=0,total=0;
  if(Directory.Exists(mine))foreach(var file in Directory.GetFiles(mine,"*.mvmcine"))
  {
   var copy=Path.Combine(copies,Path.GetFileName(file));File.Copy(file,copy);var bytes=File.ReadAllBytes(copy);CineProject parsed;try{parsed=CineProjectStore.Parse(bytes);}catch(InvalidDataException){continue;}total++;
   var again=CineProjectStore.Serialize(parsed);if(again.SequenceEqual(bytes))same++;Check(!Encoding.UTF8.GetString(again).Contains("\"Paint",StringComparison.Ordinal),$"{Path.GetFileName(file)}: no paint field appears");
  }
  stats["UserProjectCopies"]=total;stats["UserProjectsByteIdentical"]=same;Check(total==0||same==total,$"The user's {total} projects (copies) re-save byte for byte");
  // Paint round-trips; strokes keep their rounding; only what is set is written.
  var wall=Line(new(10,20,30),new(10,80,30),new(1,0,0),7);var erase=Line(new(10,50,30),new(10,50,30),new(1,0,0),1,erase:true);
  var spray=Group("Spray 1",wall,erase) with{Paint=new PaintSettings{Strokes=[wall,erase],DrawOn=true,DrawStartMs=1234,DrawSeconds=1.5,Reveal=.75,Opacity=.8}};
  var decal=SprayPaint.DecalAt(new(100,0,50),new(0,-1,0),new(0,0,1),"paint-images/"+new string('b',64)+".png",new string('b',64),"tag.png",2,120,"Tag");
  p.SceneObjects=[spray,decal];var bytes2=CineProjectStore.Serialize(p);var back=CineProjectStore.Parse(bytes2);
  Check(back.SceneObjects![0].Paint!.Strokes!.Length==2&&back.SceneObjects[0].Paint!.Strokes![0].Points.SequenceEqual(wall.Points)&&back.SceneObjects[0].Paint! with{Strokes=null}==spray.Paint! with{Strokes=null}&&back.SceneObjects[1].Paint==decal.Paint,"A spray group (strokes, eraser, draw on) and an image spray survive save and reopen");
  Check(CineProjectStore.Serialize(back).SequenceEqual(bytes2),"A project with paint re-saves byte for byte");
  var node=JsonNode.Parse(bytes2)!["SceneObjects"]!;Check(!node[0]!["Paint"]!.AsObject().ContainsKey("Image")&&!node[1]!["Paint"]!.AsObject().ContainsKey("Strokes")&&!node[0]!["Paint"]!["Strokes"]![0]!.AsObject().ContainsKey("Erase")&&node[0]!["Paint"]!["Strokes"]![1]!["Erase"]!.GetValue<bool>(),"A spray group saves no image fields, an image spray no strokes, and only eraser strokes write Erase");
  // Refusals.
  void Bad(SceneObject o,string name)=>Refuses(()=>SceneObjects.Validate([o]),name);
  Bad(spray with{X=5},"A spray group with a transform is refused (its strokes are in map space)");
  Bad(spray with{Attachment="head",Player=0},"Paint attached to a player is refused");
  Bad(spray with{Paint=null},"A spray group without paint settings is refused");Bad(new SceneObject{Name="Light",Paint=spray.Paint},"A light carrying paint is refused");
  Bad(Group("x",wall with{Points=[1,2,3,0,0,2]}),"A stroke normal that is not a unit vector is refused");Bad(Group("x",wall with{Points=[1,2,3,0,0]}),"A stroke point with five numbers is refused");
  Bad(Group("x",wall with{Points=[double.NaN,2,3,0,0,1]}),"A non-finite stroke point is refused");Bad(Group("x",wall with{Size=0}),"A brush size below 0.5 cm is refused");Bad(Group("x",wall with{Softness=1.5}),"Softness above 1 is refused");
  Bad(Group("x",[..Enumerable.Repeat(Line(new(0,0,0),new(0,0,0),new(0,0,1),1),SprayPaint.MaxStrokes+1)]),$"More than {SprayPaint.MaxStrokes} strokes in a group is refused");
  Bad(Group("x",[..Enumerable.Range(0,11).Select(i=>Line(new(i,0,0),new(i,4000,0),new(0,0,1),4000))]),$"More than {SprayPaint.MaxGroupPoints} points in a group is refused");
  Bad(decal with{Paint=decal.Paint! with{Image="../escape.png"}},"An image path outside paint-images is refused");Bad(decal with{Paint=decal.Paint! with{Image="paint-images/"+new string('b',64)+".jpg"}},"An image spray that is not a PNG is refused");
  Bad(decal with{Paint=decal.Paint! with{Strokes=[wall]}},"An image spray carrying strokes is refused");Bad(decal with{Paint=decal.Paint! with{Reveal=2}},"Reveal above 1 is refused");Bad(decal with{Paint=decal.Paint! with{ImageName=null}},"An image spray without its file name is refused");
  // Keys: reveal and opacity are scene-object key fields.
  var reveal=ObjectKeyCatalog.Find(ObjectKeyCatalog.Id(spray.Id,"paint-reveal"))!;var keyed=reveal.Write(new CompositionSettings{Objects=[spray]},[.25]);
  Check(keyed.Objects![0].Paint!.Reveal==.25&&reveal.Read(keyed)[0]==.25&&ObjectKeyCatalog.Find(ObjectKeyCatalog.Id(decal.Id,"paint-opacity")) is not null,"Reveal and paint opacity are keyable on spray groups and image sprays");
 }

 // ---- the brush path
 static void BrushChecks()
 {
  var b=new SprayPaint.StrokeBuilder(new PaintStroke{Size=12});
  Check(b.Add(new(0,0,0),new(0,0,2))&&!b.Add(new(1,0,0),new(0,0,1))&&b.Add(new(4.1,0,0),new(0,0,1)),"The brush adds a point every third of its radius (4 cm at 12 cm) and normalises normals");
  Check(b.Strokes.Count==1&&b.Strokes[0].Count==2&&b.Strokes[0].N(0).Z==1,"Points join one stroke while the brush moves over a surface");
  b.Add(new(400,0,0),new(0,0,1));Check(b.Strokes.Count==2,"A jump to a far surface (more than 4 radii + 60 cm) starts a new stroke instead of bridging the gap");
  b.Add(new(405,0,0),new(0,0,-1));Check(b.Strokes.Count==3,"A surface facing the other way starts a new stroke");
  var r=new SprayPaint.StrokeBuilder(new PaintStroke());r.Add(new(1.234567,2.345678,3.456789),new(.3,.4,.5));var s=r.Strokes[0];
  Check(s.Points[0]==1.2&&s.Points[1]==2.3&&s.Points[2]==3.5&&Math.Abs(s.N(0).Length-1)<.002,"Points save at 0.1 cm and unit normals at 0.001");
  Check(SprayPaint.NextName([Group("Spray 1"),Group("Spray 3")],"Spray")=="Spray 2","New groups take the first free name");
 }

 // ---- projection: a room corner (floor z=0, wall x=0 facing +x, 10 cm thick), a box edge, painted through camera rays like the tool
 static WorldRays Room()
 {
  MeshGeometry3D Quad(Point3D a,Point3D b,Point3D c,Point3D d){var m=new MeshGeometry3D();foreach(var p in new[]{a,b,c,d})m.Positions.Add(p);foreach(var i in new[]{0,1,2,0,2,3})m.TriangleIndices.Add(i);return m;}
  return new WorldRays("room",[Quad(new(0,-200,0),new(400,-200,0),new(400,200,0),new(0,200,0)),Quad(new(0,-200,0),new(0,200,0),new(0,200,300),new(0,-200,300)),Quad(new(-10,-200,0),new(-10,200,0),new(-10,200,300),new(-10,-200,300)),
   // a 60 cm box standing on the floor at x 200..260, its front face toward +x
   Quad(new(200,-30,60),new(260,-30,60),new(260,30,60),new(200,30,60)),Quad(new(260,-30,0),new(260,30,0),new(260,30,60),new(260,-30,60))]);
 }
 internal static PaintStroke[] Paint(WorldRays rays,Point3D eye,IEnumerable<Point3D> aims,PaintStroke brush)
 {
  var b=new SprayPaint.StrokeBuilder(brush);foreach(var aim in aims){var d=aim-eye;d.Normalize();if(rays.Hit(eye,d,10000) is { } h)b.Add(eye+d*h.Distance,h.Normal,-d);}return [..b.Strokes];
 }
 static void ProjectionChecks()
 {
  var rays=Room();WorldRays.BindForChecks(rays);var brush=new PaintStroke{Red=1,Green=0,Blue=0,Size=15,Softness=.3};
  // Along the corner where the wall meets the floor: aim at the floor 4 cm out from the wall.
  var corner=Paint(rays,new(250,0,150),Enumerable.Range(0,41).Select(i=>new Point3D(4,-100+i*5,0)),brush);var f=FrameOf(Group("Corner",corner));
  Check(corner.Length==1&&corner[0].Count>=20&&corner[0].Points.Where((v,i)=>i%6==2).All(z=>z==0)&&corner[0].Points.Where((v,i)=>i%6==3).All(x=>x>.5),"Painting along a room corner through camera rays lands on the floor, each point saving the direction back to the brush");
  var floorA=A(f,new(8,0,0),new(0,0,1));var wallA=A(f,new(0,0,8),new(1,0,0));var wallHigh=A(f,new(0,0,30),new(1,0,0));stats["CornerFloor"]=floorA;stats["CornerWall"]=wallA;
  Check(floorA>.95&&wallA>.95,"Paint on the floor wraps up the wall in the corner (both faces fully painted near the corner line)");
  Check(wallHigh==0,"Beyond the brush reach (30 cm up the wall at a 15 cm brush) the wall stays clean");
  Check(A(f,new(-10,0,8),new(-1,0,0))==0&&A(f,new(-1,0,4),new(-1,0,0))==0,"Paint never shows through the wall on its far side");
  // Over a convex edge: along the top front edge of the box (aim just on top of it).
  var edge=Paint(rays,new(400,0,200),Enumerable.Range(0,13).Select(i=>new Point3D(258,-30+i*5,60)),brush with{Size=10});var e=FrameOf(Group("Edge",edge));
  Check(A(e,new(255,0,60),new(0,0,1))>.9&&A(e,new(260,0,55),new(1,0,0))>.9,"Over a convex edge paint covers the top and wraps down the face the spray can see");
  Check(A(e,new(260,0,40),new(1,0,0))==0&&A(e,new(200,0,55),new(-1,0,0))==0,"…and stops within the brush reach, never reaching the far side of the box");
  // Coverage across the brush: soft edge and overspray.
  var dot=FrameOf(Group("Dot",Line(new(100,0,0),new(100,0,0),new(0,0,1),1,size:20,soft:.5)));var hard=FrameOf(Group("Hard",Line(new(100,0,0),new(100,0,0),new(0,0,1),1,size:20,soft:0)));
  float At(SprayPaint.Frame fr,double r)=>A(fr,new(100+r,0,0),new(0,0,1),.05f);
  Check(At(dot,0)==1&&At(dot,9)==1&&At(dot,15)<1&&At(dot,15)>0&&At(dot,30.1)==0,"A soft brush is solid in its core, softens toward its radius and stops at 1.5 radii");
  var outside=Enumerable.Range(0,400).Average(i=>A(hard,new(100+Math.Cos(i*2.4)*20.5,Math.Sin(i*2.4)*20.5,0),new(0,0,1),.05f));stats["HardEdgeOutside"]=Math.Round(outside,4);
  Check(At(hard,19)>.99&&outside<.1,"Softness 0 gives a hard edge (only scattered droplets just outside it)");
  int drops=0,ring=0;for(var i=0;i<4000;i++){var a=i*2.399963;var r=21+(i%97)/97.0*8;var p=new Point3D(100+Math.Cos(a)*r,Math.Sin(a)*r,0);ring++;if(A(dot,p,new(0,0,1),.05f)>0)drops++;}
  stats["OversprayFraction"]=Math.Round(drops/(double)ring,4);Check(drops>ring*.01&&drops<ring*.3,"Slight overspray: a few droplets land just outside a soft brush's radius");
  var far=0d;for(var i=0;i<400;i++){var a=i*2.399963;far+=A(dot,new(100+Math.Cos(a)*24,Math.Sin(a)*24,0),new(0,0,1),20);}
  Check(Math.Abs(far/400-drops/(double)ring)<.12,"Seen from far away (a pixel spans many droplets) the overspray averages to the same density instead of sparkling");
  var tilted=A(dot,new(100,0,0),Vector3D.Divide(new Vector3D(1,0,-.3),Math.Sqrt(1.09)));var back=A(dot,new(100,0,0),new(0,0,-1));Check(tilted>0&&tilted<1&&back==0,"A surface turned away from the brush fades out and its back gets none");
 }

 // ---- several strokes and groups
 static void CompositingChecks()
 {
  Vector3D up=new(0,0,1);PaintStroke Dot(double x,double r,double g,double b,double size=15,bool erase=false,bool keep=true)=>Line(new(x,0,0),new(x,0,0),up,1,size,.2,r,g,b,erase,keep);
  var red=Group("Red",Dot(0,1,0,0));var blue=Group("Blue",Dot(5,0,0,1));var both=FrameOf(red,blue);var c=SprayPaint.Cover(both,new(3,0,0),up,4);
  Check(c.A>.99&&c.B>.99&&c.R<.01,"A later group paints over an earlier one");
  var c2=SprayPaint.Cover(FrameOf(Group("Mix",Dot(0,1,0,0),Line(new(0,0,0),new(0,0,0),up,1,15,.2,0,0,1) with{Opacity=.5})),new(0,0,0),up,4);Check(Math.Abs(c2.R-.5)<.01&&Math.Abs(c2.B-.5)<.01&&c2.A>.99,"A half-opacity stroke blends over the stroke under it");
  var erased=red with{Paint=red.Paint! with{Strokes=[..red.Paint!.Strokes!,Dot(0,0,0,0,size:15,erase:true)]}};
  Check(A(FrameOf(erased),new(0,0,0),up)<.01,"An eraser stroke removes its group's paint under it");
  Check(SprayPaint.Cover(FrameOf(blue,erased),new(3,0,0),up,4) is var e&&e.B>.99&&e.R<.01,"An eraser removes only its own group's paint: the group under it shows again");
  Check(SprayPaint.Cover(FrameOf(erased,blue),new(5,0,0),up,4).B>.99,"An eraser leaves other groups' paint alone");
  Check(Math.Abs(A(FrameOf(red with{Paint=red.Paint! with{Opacity=.4}}),new(0,0,0),up)-.4)<.01,"Group opacity scales its paint");
  Check(!FrameOf(red with{Hidden=true}).Any&&FrameOf(red with{Hidden=true},blue).Geometry!.Count==1,"A hidden group is not drawn");
  Environment.SetEnvironmentVariable("MVM_SPRAY_PAINT_OFF","1");Check(!FrameOf(red).Any,"MVM_SPRAY_PAINT_OFF=1 hides all paint");Environment.SetEnvironmentVariable("MVM_SPRAY_PAINT_OFF",null);
  Check(ReferenceEquals(SprayPaint.Build(new CompositionSettings(),0),SprayPaint.Empty)&&ReferenceEquals(SprayPaint.Build(new CompositionSettings{Objects=[new SceneObject{Name="L"}]},0),SprayPaint.Empty),"Without paint the frame is empty (the shaders skip paint entirely)");
  // White world: per stroke and the Look switch.
  var keep=FrameOf(Group("K",Dot(0,1,0,0)));var bleach=FrameOf(Group("B",Dot(0,1,0,0,keep:false)));
  Check(SprayPaint.Cover(keep,new(0,0,0),up,4).Keep==1&&SprayPaint.Cover(bleach,new(0,0,0),up,4).Keep==0,"'Show in white world' is per stroke: on keeps the colour, off bleaches it");
  Check(SprayPaint.Cover(SprayPaint.Build(new CompositionSettings{Objects=[Group("K",Dot(0,1,0,0))],PaintBleached=true},0),new(0,0,0),up,4).Keep==0,"Look > World style bleaches all paint when 'Paint keeps its colours' is off");
  // Draw on: strokes appear in paint order over the duration.
  var one=Line(new(0,0,0),new(100,0,0),up,26,10);var two=Line(new(0,50,0),new(100,50,0),up,26,10);
  var drawn=Group("Draw",one,two) with{Paint=new PaintSettings{Strokes=[one,two],DrawOn=true,DrawStartMs=1000,DrawSeconds=2}};
  float At(long t,Point3D p)=>A(SprayPaint.Build(new CompositionSettings{Objects=[drawn]},t),p,up);
  Check(At(999,new(5,0,0))==0&&At(1000,new(5,0,0))==0,"Draw on: nothing shows before or at its start");
  Check(At(1500,new(20,0,0))>.9&&At(1500,new(80,0,0))==0&&At(1500,new(20,50,0))==0,"A quarter through, the first stroke is drawn to about its first half and the second not at all");
  Check(At(2500,new(95,0,0))>.9&&At(2500,new(20,50,0))>.9&&At(2500,new(90,50,0))==0,"Three quarters through, the first stroke is complete and the second half drawn");
  Check(At(3000,new(95,50,0))>.9&&At(10000,new(95,50,0))>.9,"At the end everything shows and stays");
  Check(SprayPaint.Reveal(drawn.Paint! with{DrawOn=false},0)==1&&SprayPaint.Reveal(drawn.Paint! with{Reveal=.5},5000)==.5&&SprayPaint.Reveal(drawn.Paint! with{DrawSeconds=0},1000)==1&&SprayPaint.Reveal(drawn.Paint! with{DrawSeconds=0},999)==0,"Draw on is off by default; keyed Reveal scales it; duration 0 appears at its start");
  var erasing=drawn with{Paint=drawn.Paint! with{Strokes=[one,two,Dot(20,0,0,0,erase:true)]}};Check(A(SprayPaint.Build(new CompositionSettings{Objects=[erasing]},3000),new(20,0,0),up)<.01&&A(SprayPaint.Build(new CompositionSettings{Objects=[erasing]},3000),new(60,0,0),up)>.9,"Eraser strokes apply at once during draw on");
 }

 // ---- the spatial hash the shaders walk returns every segment that touches a point, in paint order
 static void GridChecks()
 {
  var rnd=new Random(7);var strokes=Enumerable.Range(0,30).Select(i=>Line(new(rnd.Next(-500,500),rnd.Next(-500,500),rnd.Next(0,50)),new(rnd.Next(-500,500),rnd.Next(-500,500),rnd.Next(0,50)),new(0,0,1),12,5+rnd.Next(40),rnd.NextDouble(),rnd.NextDouble(),rnd.NextDouble(),rnd.NextDouble(),i%7==6)).ToArray();
  var f=FrameOf(Group("A",strokes[..15]),Group("B",strokes[15..]));var g=f.Geometry!;int tested=0,touched=0,mismatch=0;
  for(var i=0;i<20000;i++)
  {
   var s=g.List[rnd.Next(g.Count)];var p=s.A+(s.B-s.A)*rnd.NextDouble()+new Vector3D(rnd.NextDouble()-.5,rnd.NextDouble()-.5,rnd.NextDouble()-.5)*s.R*3.2;var n=new Vector3D(0,0,1);tested++;
   int x=(int)Math.Floor((float)p.X/g.Cell),y=(int)Math.Floor((float)p.Y/g.Cell),z=(int)Math.Floor((float)p.Z/g.Cell);var b=SprayPaint.Bucket(x,y,z);var start=g.Index[b*2];var count=g.Index[b*2+1];
   var list=g.Index.Skip(SprayPaint.Buckets*2+start).Take(count).ToArray();var all=Enumerable.Range(0,g.Count).Where(k=>SprayPaint.SegmentCover(g.List[k],p,n,4,g.List[k].Erase?2:1)>0).ToArray();
   if(all.Length>0)touched++;if(all.Except(list).Any()||!list.SequenceEqual(list.Order()))mismatch++;
  }
  stats["GridCell"]=g.Cell;stats["GridSegments"]=g.Count;stats["GridPointsTested"]=tested;stats["GridPointsTouched"]=touched;stats["GridIndexInts"]=g.Index.Length;
  Check(touched>5000&&mismatch==0,$"The spatial hash lists every segment touching {tested} sample points, in paint order");
  var key=new CompositionSettings{Objects=[Group("A",strokes[..15])]};var packs=SprayPaint.Packs;SprayPaint.Build(key,0);SprayPaint.Build(key with{Objects=[key.Objects![0] with{Paint=key.Objects[0].Paint! with{Reveal=.3}}]},0);
  Check(SprayPaint.Packs==packs+1,"Keys and draw on change uniforms only: the strokes are packed once");
 }

 // ---- image sprays
 internal static byte[] TestImage(int w,int h)
 {
  // Left half red, right half blue, a green band along the top, transparent bottom-right corner.
  var px=new byte[w*h*4];for(var y=0;y<h;y++)for(var x=0;x<w;x++){var i=(y*w+x)*4;var top=y<h/5;px[i]=(byte)(top?0:x<w/2?0:255);px[i+1]=(byte)(top?255:0);px[i+2]=(byte)(top?0:x<w/2?255:0);px[i+3]=(byte)(x>w*4/5&&y>h*4/5?0:255);}return px;
 }
 static void ImageChecks(string output)
 {
  var src=Path.Combine(output,"image-source");Directory.CreateDirectory(src);var png=Path.Combine(src,"tag.png");ScreenPropsVerification.WritePng(png,TestImage(400,200),400,200);var folder=Path.Combine(output,"project");Directory.CreateDirectory(folder);ScreenMedia.ProjectFolder=folder;
  var (rel,sha)=SprayPaint.ImportImage(png,folder);var copy=Path.Combine(folder,rel.Replace('/',Path.DirectorySeparatorChar));
  Check(rel=="paint-images/"+sha+".png"&&File.Exists(copy)&&ProjectSession.Hash(copy)==sha&&File.ReadAllBytes(png).SequenceEqual(File.ReadAllBytes(copy)),"Choose image… copies the PNG next to the project under its hash, leaving the original untouched");
  Check(SprayPaint.ImportImage(png,folder)==(rel,sha)&&Directory.GetFiles(Path.Combine(folder,PaintSettings.Folder)).Length==1,"Adding the same image again reuses the copy");
  var jpg=Path.Combine(src,"photo.jpg");File.Copy(png,jpg);Refuses(()=>SprayPaint.ImportImage(jpg,folder),"A non-PNG image is refused");
  var junk=Path.Combine(src,"junk.png");File.WriteAllBytes(junk,[1,2,3,4]);try{SprayPaint.ImportImage(junk,folder);Check(false,"A file that is not a PNG is refused");}catch(Exception e)when(e is NotSupportedException or FileFormatException or InvalidDataException or ArgumentException){Check(!Directory.GetFiles(Path.Combine(folder,PaintSettings.Folder)).Any(f=>f.Contains("junk")),"A file that is not a PNG is refused and nothing is copied");}
  var layer=SprayPaint.Image(rel,sha,folder);int Px(int x,int y,int c)=>layer.Pbgra[(y*SprayPaint.ImageSide+x)*4+c];
  Check(!layer.Missing&&layer.Pbgra.Length==SprayPaint.ImageSide*SprayPaint.ImageSide*4&&Math.Abs(layer.Aspect-2)<1e-9,"The image decodes to a 512×512 layer and keeps its 2:1 aspect");
  Check(Px(100,300,2)>250&&Px(400,300,0)>250&&Px(256,20,1)>250&&Px(500,500,3)==0&&Px(500,500,0)==0,"The layer reads left to right, top to bottom, premultiplied (red left, blue right, green top, clear corner)");
  var other=Path.Combine(output,"project-saved-as");Directory.CreateDirectory(other);var d=SprayPaint.DecalAt(new(0,0,100),new(1,0,0),new(0,0,1),rel,sha,"tag.png",layer.Aspect,100,"Tag");
  Check(SprayPaint.CarryTo([d],folder,other)==1&&ScreenMedia.Resolve(rel,sha,other) is not null&&SprayPaint.CarryTo([d],folder,other)==0,"Save project as… carries the image to the new folder once");
  File.AppendAllText(Path.Combine(other,rel.Replace('/',Path.DirectorySeparatorChar)),"x");Check(SprayPaint.Image(rel,sha,other).Missing,"A changed image fails its hash and shows the grey 'missing' checker");
  // Orientation: on a wall facing +x, X is the normal, Z world up, Y the image's right; on the floor up follows the camera.
  var (centre,nx,ux,vx)=SprayPaint.DecalBasis(d);Check((centre-new Point3D(0,0,100)).Length<1e-9&&(nx-new Vector3D(1,0,0)).Length<1e-6&&(vx-new Vector3D(0,0,1)).Length<1e-6&&Math.Abs(Vector3D.DotProduct(ux,Vector3D.CrossProduct(vx,nx))-1)<1e-6,"An image spray on a wall stands upright facing out of it");
  Check(d.WidthCm==100&&d.HeightCm==50&&d.Attachment=="world"&&d.Kind=="decal","It is 100 cm wide with the image's aspect");
  var fl=SprayPaint.DecalAt(new(0,0,0),new(0,0,1),new(0,1,0),rel,sha,"tag.png",2,100,"Floor");var fb=SprayPaint.DecalBasis(fl);Check((fb.X-new Vector3D(0,0,1)).Length<1e-6&&(fb.Z-new Vector3D(0,1,0)).Length<1e-6,"On the floor its top points along the camera's up");
  for(var i=0;i<200;i++){var rnd=new Random(i);var n=new Vector3D(rnd.NextDouble()-.5,rnd.NextDouble()-.5,rnd.NextDouble()-.5);var u=new Vector3D(rnd.NextDouble()-.5,rnd.NextDouble()-.5,rnd.NextDouble()-.5);if(n.Length<.1||Vector3D.CrossProduct(n,u).Length<.05)continue;n.Normalize();
   var (yaw,pitch,roll)=SprayPaint.Orient(n,u);var b=SprayPaint.DecalBasis(new SceneObject{Yaw=yaw,Pitch=pitch,Roll=roll});var z=u-n*Vector3D.DotProduct(u,n);z.Normalize();if((b.X-n).Length>1e-6||(b.Z-z).Length>1e-6)Check(false,"Orient gives the asked normal and up for any direction");}
  checks.Add("Orient gives the asked normal and up for 200 random directions");
  // Coverage through the CPU mirror, sampling the decoded layer.
  (float,float,float,float) Sample(int l,float u,float v){var x=Math.Clamp((int)(u*512),0,511);var y=Math.Clamp((int)(v*512),0,511);var o=(y*512+x)*4;return(layer.Pbgra[o]/255f,layer.Pbgra[o+1]/255f,layer.Pbgra[o+2]/255f,layer.Pbgra[o+3]/255f);}
  var f=FrameOf(d);(float R,float G,float B,float A,float K) At(Point3D p,Vector3D n)=>SprayPaint.Cover(f,p,n,.5f,Sample);
  var left=At(centre-ux*30,nx);var right=At(centre+ux*30,nx);var top=At(centre+vx*22,nx);
  Check(f.DecalCount==1&&left.R>.95&&left.B<.05&&right.B>.95&&right.R<.05&&top.G>.95,"Seen from the front the image reads left to right (red, blue) with its top band up");
  Check(At(centre+ux*45-vx*22,nx).A<.01&&At(centre+ux*60,nx).A==0,"Transparent pixels and the area outside the image leave the surface clean");
  Check(At(centre-ux*30-nx*14,nx).A>0&&At(centre-ux*30-nx*16,nx).A==0,"The image reaches its depth (15 cm) behind its plane and no further");
  Check(At(new Point3D(5,-30,100),new(0,-1,0)).A>.9,"It wraps onto a perpendicular surface within its depth (a corner)");
  Check(At(new Point3D(-5,-30,100),new(-1,0,0)).A==0,"It never shows on a surface facing away (behind the wall)");
  var wipe=FrameOf(d with{Paint=d.Paint! with{DrawOn=true,DrawStartMs=0,DrawSeconds=2,Reveal=1}});Check(SprayPaint.Cover(SprayPaint.Build(new CompositionSettings{Objects=[wipe.DecalCount>0?d with{Paint=d.Paint! with{DrawOn=true,DrawSeconds=2}}:d]},1000),centre-ux*30,nx,.5f,Sample).A>.9&&SprayPaint.Cover(SprayPaint.Build(new CompositionSettings{Objects=[d with{Paint=d.Paint! with{DrawOn=true,DrawSeconds=2}}]},1000),centre+ux*30,nx,.5f,Sample).A==0,"Draw on wipes an image in left to right");
  Check(At(centre,nx).K==1&&SprayPaint.Cover(FrameOf(d with{Paint=d.Paint! with{WhiteWorld=false}}),centre-ux*30,nx,.5f,Sample).Keep==0,"An image spray's 'Show in white world' keeps or bleaches its colours");
  Check(Enumerable.Range(0,20).Select(i=>d with{Id=Guid.NewGuid().ToString("D")}).ToArray() is var many&&FrameOf(many).DecalCount==SprayPaint.MaxDecals&&FrameOf(many).Layers.Length==1,"Up to 16 image sprays draw at once; sprays of the same image share one layer");
 }

 // ---- the Paint tool key
 static void KeybindChecks()
 {
  var has=Enum.TryParse<KeyAction>("PaintTool",out var paint);Check(has,"The Paint tool has a rebindable action");
  Check(Keybinds.Defaults[paint].Count==1&&Keybinds.DescribeBinding(Keybinds.Defaults[paint][0])=="P"&&Keybinds.Validate(Keybinds.Defaults) is null,"Its default is P and no default binding collides");
  Check(Keybinds.Groups.Count(g=>g.Actions.Contains(paint))==1&&Keybinds.Label(paint)=="Paint tool on / off","It is listed once, labelled 'Paint tool on / off'");
 }
}
