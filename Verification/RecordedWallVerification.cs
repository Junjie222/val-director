using System.Text;
using System.Text.Json;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// The long walls of abilities, with made-up lines and numbers: the layer and its refusals, when a wall stands, the floor under a flight, and the
// squares that are drawn. CPU only.
static class RecordedWallVerification
{
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Recorded walls: "+name);passed.Add(name);}
  const string sha="aa",screen="/Game/Characters/Alpha/S0/Ability_E/GameObject_Alpha_E_WallManager";
  byte[] Layer(string schema,string replay,params object[] walls)=>Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{schema,source_replay_sha256=replay,walls}));
  object Wall(int guid,long start,long end,string source,object[] points,params object[] up)=>new{actor_guid=guid,class_path=screen+".GameObject_Alpha_E_WallManager_C",player=2,start_ms=start,end_ms=end,source,points,up};
  object[] P(params double[] row)=>[..row.Select(v=>(object)v)];object[] three=[P(1000,0,0,10),P(1040,250,0,10),P(1080,500,0,30)];object[] On(long t,bool up)=>[t,up];
  var read=RecordedWalls.Read(Layer(RecordedWalls.Schema,sha,Wall(7,1000,9000,"points",three,On(2000,true),On(5000,false),On(6000,true)),Wall(8,1000,99999,"flight",three),Wall(9,1000,9000,"guess",three),Wall(10,1000,9000,"points",[P(1,2,3,4)]),Wall(11,1000,9000,"points",[P(1,2,3),P(1,2,3)])),sha,60000);
  Check(read.Rows.Count==2&&read.Skipped==3&&read.Rows[1].EndMs==60000,"walls that make no sense are left out and counted, and an end after the match is cut");
  foreach(var (schema,replay,what) in new[]{("mvm-walls-9",sha,"another version"),(RecordedWalls.Schema,"bb","another replay")}){var refused=false;try{RecordedWalls.Read(Layer(schema,replay),sha,1000);}catch(Exception e)when(LayerRows.Unreadable(e)){refused=true;}Check(refused,what+" is refused");}
  NativeVfx.Actor Class(params (string,double)[] s)=>new(screen,[],s.ToDictionary(x=>x.Item1,x=>x.Item2),default,[],new Dictionary<string,string>());
  var switched=read.Rows[0];var thrown=read.Rows[1];
  Check(NativeVfxScene.WallStands(Class(("WallDelay",1),("WallDeactivationDelay",.5),("DissolveTime",1)),switched).SequenceEqual(new[]{(3000d,5500d,1000d),(7000d,9000d,1000d)}),"a switched wall stands from its delay after each switch until it is switched off or ends");
  Check(NativeVfxScene.WallStands(Class(("WallDuration",8),("DissolveTime",1)),thrown).SequenceEqual(new[]{(1080d,9080d,1000d)}),"a thrown wall stands from the end of the flight for the time of its class");
  Check(NativeVfxScene.WallSides(Class(),thrown) is [var alone]&&ReferenceEquals(alone,thrown)&&NativeVfxScene.WallSides(Class(("TunnelWidth",350)),thrown) is [var left,var right]&&left.Points.Zip(right.Points).All(p=>Math.Abs((p.First.At-p.Second.At).Length-350)<1e-6)&&left.Points.Zip(thrown.Points).All(p=>Math.Abs((p.First.At-p.Second.At).Length-175)<1e-6),"a tunnel has a wall on each side of its line, its own width apart");
  Check(!NativeVfxScene.WallStands(Class(),switched with{Switches=[]}).Any(),"a wall that was never switched on is not there");
  var flat=NativeVfxScene.WallLine(switched,_=>throw new InvalidOperationException());
  Check(flat.Length==7&&flat[3].At==new Point3D(250,0,10)&&Math.Abs(flat[3].Along-250)<1e-9&&Math.Abs(flat[^1].Along-500)<1e-9,"recorded points on the floor are kept, with steps of about a metre between them");
  var fallen=NativeVfxScene.WallLine(thrown,p=>p.X is >200 and <400?null:p.X<200?100:120);
  Check(fallen[0].At.Z==-90&&Math.Abs(fallen[3].At.Z+90)<1e-9&&Math.Abs(fallen[^1].At.Z+90)<1e-9,"a flight is put on the floor below it, and a gap takes the drop before it");
  Check(NativeVfxScene.WallLine(thrown,null)[0].At.Z==-140,"without a map a flight is put at arm's length above the ground");
  string[] named=["/A/X_E_Activate","/A/X_E_GasSource_NoLoop","/A/X_E_Loop_NEW","/A/X_E_Outro","/A/X_1P_GroundLoop"];string? Foot(NativeVfxScene.WallMoment m,bool foe=false)=>NativeVfxScene.WallFootOf(named,m,foe);
  Check(Foot(NativeVfxScene.WallMoment.Opens)=="/A/X_E_Activate"&&Foot(NativeVfxScene.WallMoment.Stands)=="/A/X_E_Loop_NEW"&&Foot(NativeVfxScene.WallMoment.Goes)=="/A/X_E_Outro"&&NativeVfxScene.WallFootOf(["/A/G_GroundLoop","/A/G_GroundLoop_Foe"],NativeVfxScene.WallMoment.Stands,true)=="/A/G_GroundLoop_Foe"&&NativeVfxScene.WallFootOf([],NativeVfxScene.WallMoment.Stands,false) is null,"the effects at the foot of a wall are told by their names");
  var own=NativeVfxScene.WallFeet(switched,flat,200);var spaced=NativeVfxScene.WallFeet(thrown,NativeVfxScene.WallLine(thrown,_=>100),100);
  Check(own.Length==3&&own[1].At==new Point3D(250,0,10)&&own[2].At==new Point3D(500,0,30)&&spaced.Length==5&&Math.Abs(spaced[0].Along-50)<1e-9&&Math.Abs(spaced[4].At.X-450)<1e-9&&spaced.All(f=>Math.Abs(f.Yaw)<1e-9),"they stand at the recorded points, or evenly along a line that was thrown");
  var shape=new NativeVfx.WallShape(600,90,300,null,null);const int F=EffectLooks.CornerFloats;
  var whole=NativeVfxScene.WallCorners(flat,0,flat.Length-1,shape,60,6000,1,new(0,0,0),false)!.Value;var edges=NativeVfxScene.WallCorners(flat,0,flat.Length-1,shape,60,6000,1,new(0,0,0),true)!.Value;
  Check(whole.Triangles.Length==2*6&&edges.Triangles.Length==10*6,"the middle keeps the class's distance from the top and both ends, and the edges fill the rest");
  double High(float[] c)=>Enumerable.Range(0,c.Length/F).Max(i=>c[i*F+2]);Check(Math.Abs(High(whole.Corners)-330)<30&&Math.Abs(High(edges.Corners)-630)<1e-3,"the wall is as high as its class says");
  for(var i=0;i<whole.Triangles.Length;i+=3){Point3D At(int k)=>new(whole.Corners[whole.Triangles[i+k]*F],whole.Corners[whole.Triangles[i+k]*F+1],whole.Corners[whole.Triangles[i+k]*F+2]);if(Vector3D.CrossProduct(At(1)-At(0),At(2)-At(0)).Y>=0)throw new InvalidOperationException("Recorded walls: the squares do not all face one way");}passed.Add("all squares face one way");
  var early=NativeVfxScene.WallCorners(flat,0,flat.Length-1,shape,.05,6000,1,new(0,0,0),true)!.Value;Check(early.Triangles.Length<edges.Triangles.Length&&High(early.Corners)<High(edges.Corners),"an opening wall reaches part of the way and is still low");
  for(var i=0;i<edges.Corners.Length/F;i++){var c=edges.Corners.AsSpan(i*F,F);if(Math.Abs(c[0]-c[12])>1e-3||Math.Abs(c[10]-c[12]/600)>1e-4||Math.Abs(c[11]-(1-c[13]/600))>1e-4||Math.Abs(c[18]-Math.Min(c[12],500-c[12]))>1e-3)throw new InvalidOperationException("Recorded walls: a corner does not say where on the wall it is");}passed.Add("each corner says how far along and how high it is, and how far the nearest end is");
  // A line that bends and climbs, in two pieces: whatever stands in one place is moved the same way by the shader.
  (Point3D At,double Along)[] bent=[(new(0,0,0),0),(new(100,0,0),100),(new(170,70,40),199),(new(170,170,40),299),(new(240,240,0),398)];
  var pieces=new[]{(0,2),(2,4)}.SelectMany(x=>new[]{false,true}.Select(edge=>NativeVfxScene.WallCorners(bent,x.Item1,x.Item2,shape with{MaskedSide=0},60,6000,1,new(0,0,0),edge)!.Value.Corners)).SelectMany(c=>c.Chunk(F)).GroupBy(c=>c[12]).ToArray();
  Check(pieces.Length==5&&pieces.All(g=>g.Count()>=4&&g.All(c=>c.AsSpan(3,6).SequenceEqual(g.First().AsSpan(3,6)))&&Math.Abs(Math.Sqrt(g.First()[6]*g.First()[6]+g.First()[7]*g.First()[7])-1)<1e-5),"the squares of a bent wall agree on the direction at every shared corner");
  Check(NativeVfxScene.WallCorners(flat,0,flat.Length-1,shape,0,6000,1,new(0,0,0),true) is null,"nothing stands at the first moment");
  Check(MatchGaps.ForWalls(null) is{Mark:GapMark.Missing}&&MatchGaps.ForWalls(read) is{Mark:GapMark.BestGuess},"the missing list says what is known of the walls");
  return passed;
 }
}
