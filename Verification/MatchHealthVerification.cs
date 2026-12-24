using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// --verify-match-health <new.json> (CPU only): every rule of the whole-match health check on made-up samples, a made-up floor, made-up
// pictures and a made-up match in a temporary folder. No replay, game data or window is used.
static class MatchHealthVerification
{
 internal static void Write(string file)
 {
  if(File.Exists(file))throw new IOException("Result file must be new.");var checks=Run();
  File.WriteAllText(file,JsonSerializer.Serialize(new{Passed=true,CheckCount=checks.Count,Checks=checks,Scope="Made-up data only; proves the rules, not a real match."},new JsonSerializerOptions{WriteIndented=true}));
 }
 // A square of floor with the given height, and an optional square hole.
 static MeshGeometry3D Plane(double half,double z,(double X,double Y,double Half)? hole=null,double grid=100)
 {
  var mesh=new MeshGeometry3D();
  for(var x=-half;x<half;x+=grid)for(var y=-half;y<half;y+=grid)
  {
   if(hole is { } h&&Math.Abs(x+grid/2-h.X)<h.Half&&Math.Abs(y+grid/2-h.Y)<h.Half)continue;
   var i=mesh.Positions.Count;foreach(var p in new[]{(x,y),(x+grid,y),(x+grid,y+grid),(x,y+grid)})mesh.Positions.Add(new(p.Item1,p.Item2,z));foreach(var k in new[]{0,1,2,0,2,3})mesh.TriangleIndices.Add(i+k);
  }
  return mesh;
 }
 static HealthFault[] Of(HealthLog log,string rule)=>[..log.Rows().Where(r=>r.Rule==rule)];
 static string Status(HealthLog log,string rule)=>log.Results().Single(r=>r.Name==rule).Status;
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidOperationException(name);checks.Add(name);}
  Lists(Check);Floors(Check);Hits(Check);Poses(Check);Events(Check);Sights(Check);Pictures(Check);Walks(Check);Sweeps(Check);Parity(Check);Prepared(Check);return checks;
 }
 static void Prepared(Action<bool,string> check)
 {
  var folder=Directory.CreateTempSubdirectory("mvm-health-made-up-");var sha=new string('b',64);string[] roots=[Path.Combine(folder.FullName,"missing"),folder.FullName];
  try
  {
   var before=MatchHealthAudit.PreparedByApp(sha,roots);var pack=Directory.CreateDirectory(Path.Combine(folder.FullName,"packs",sha));var empty=MatchHealthAudit.PreparedByApp(sha,roots);File.WriteAllText(Path.Combine(pack.FullName,"replay-manifest.json"),"{}");
   check(!before&&!empty&&MatchHealthAudit.PreparedByApp(sha,roots)&&!MatchHealthAudit.PreparedByApp(new('c',64),roots),"A match the app prepared itself is found by its own copy; without one nothing is prepared");
  }
  finally{folder.Delete(true);}
 }
 static HealthFault Fault(string rule,long time,double value=50,double limit=45,int player=0,string subject="a",string severity="wrong")=>new(rule,severity,"exact",time,time,player,"Agent",subject,value,limit,1,time,"made up");
 static void Lists(Action<bool,string> check)
 {
  var log=new HealthLog();log.Add(Fault("hit-bone",1000));log.Add(Fault("hit-bone",2000,90));log.Add(Fault("hit-bone",4000,60));log.Add(Fault("hit-bone",2100,55,player:1));
  var rows=Of(log,"hit-bone");check(rows.Length==3&&rows[0] is{StartMs:1000,EndMs:2000,Value:90,WorstMs:2000,Samples:2},"One problem seen again within 1.5 s is one row that keeps its worst moment");
  check(Status(log,"bind-pose")=="not checked"&&log.Results().Single(r=>r.Name=="bind-pose").SkippedWhy.Count>0,"A rule that looked at nothing says not checked and why");
  log.Checked("bind-pose",4);check(Status(log,"bind-pose")=="no fault found"&&Status(log,"hit-bone")=="faults","A rule that looked and found nothing says so");
  for(var i=0;i<500;i++)log.Add(Fault("muzzle",i*5000,200+i,150));check(Of(log,"muzzle").Length==200&&log.Count("muzzle")==500&&Of(log,"muzzle")[0].Value==699,"A long list is cut to 200 rows, worst first, and keeps its real count");
  log.Once(Fault("gun-asset",9000,severity:"fallback"));log.Once(Fault("gun-asset",3000,severity:"fallback"));check(Of(log,"gun-asset") is [{Samples:2,StartMs:3000,EndMs:9000}],"A missing model is one row for the match with its number of uses");
  var order=log.Rows();check(order.Select(r=>HealthLog.Rank(r.Severity)).SequenceEqual(order.Select(r=>HealthLog.Rank(r.Severity)).Order()),"The report starts with what is wrong and ends with what needs a look");
  var refused=false;try{log.Checked("no-such-rule");}catch(ArgumentException){refused=true;}check(refused,"A rule without a plain title is refused");
  check(HealthLimits.All.Count>30&&HealthLimits.All.All(l=>l.Why.Length>0&&double.IsFinite(l.Value))&&HealthLimits.All.Select(l=>l.Name).Distinct().Count()==HealthLimits.All.Count,"Every limit has a name, a unit and a reason");
  check(HealthRules.Clock(61234)=="1:01.234"&&HealthRules.Median([3,1,2])==2&&HealthRules.Percentile([1,2,3,4],.99)==4&&HealthWalk.Plain(@"C:\Some One\a folder\file.json of 0123456789abcdef0123")=="file.json of #","Times read as minutes and seconds; folders and ids stay out of messages");
 }
 static void Floors(Action<bool,string> check)
 {
  var floor=new FloorMap([Plane(1000,0,(600,600,100))]);
  check(floor.Gap(new(0,0,0)) is { } flat&&Math.Abs(flat)<1e-6&&floor.Gap(new(37,12,20)) is >19.9 and <20.1&&floor.Gap(new(37,12,-20)) is >-20.1 and <-19.9,"Feet on, above and below a floor are measured");
  check(floor.Gap(new(-300,250,-120)) is >-120.1 and <-119.9,"A body deep in the ground is under the floor, not above nothing");
  check(floor.Gap(new(600,600,0))is null&&floor.Gap(new(480,600,0)) is { } edge&&Math.Abs(edge)<1e-6,"Nothing under the body is no floor; the edge of a hole still carries it");
  check(new FloorMap([Plane(1000,0),Plane(200,100,grid:50)]).Gap(new(215,0,100)) is { } crate&&Math.Abs(crate)<1e-6,"A body half over the edge of a crate stands on the crate");
  var ledge=new FloorMap([Plane(1000,0),Plane(200,100,grid:50)]);check(ledge.Gap(new(240,0,100)) is { } rim&&Math.Abs(rim)<1e-6&&ledge.Gap(new(250,0,100)) is >99.9,"Somebody who only touches a ledge with the rim of the body stands on it; further out nothing carries him");
  HealthLog Walk(FloorMap map,Action<Action<long,int,long,Point3D,bool>> feed,bool flatMap=false,Action<FloorWatch>? doing=null){var log=new HealthLog();var watch=new FloorWatch(log);feed((t,p,life,feet,standing)=>watch.Add(new(t,p,"Agent",life,feet,standing,map.Gap(feet))));doing?.Invoke(watch);watch.Finish(flatMap);return log;}
  void Fill(Action<long,int,long,Point3D,bool> add){for(var i=0;i<120;i++)add(100000+i*500,9,0,new(-800+i*10,-500,0),true);}
  var up=Walk(floor,add=>{Fill(add);for(var i=0;i<3;i++)add(i*500,0,0,new(100,100,20),true);});check(Of(up,"floating") is [{Player:0,StartMs:0,EndMs:1000,Samples:3}]&&Of(up,"underground").Length==0&&Status(up,"map-fit")=="no fault found","20 cm above the floor for three samples is one floating body");
  var one=Walk(floor,add=>{Fill(add);add(0,0,0,new(100,100,20),true);add(500,0,0,new(100,100,0),true);add(1000,0,0,new(100,100,20),true);add(1500,0,0,new(100,100,20),false);add(2000,0,0,new(100,100,20),true);});check(Of(one,"floating").Length==0,"A single sample, a jump or a fall is not a floating body");
  var down=Walk(floor,add=>{Fill(add);for(var i=0;i<4;i++)add(i*500,3,0,new(100,-100,-20),true);});check(Of(down,"underground") is [{Player:3,Value:<-19 and >-21}],"20 cm in the ground is a body in the ground");
  var plant=Walk(floor,add=>{Fill(add);},doing:watch=>{for(var p=0;p<3;p++)for(var i=0;i<4;i++)watch.Add(new(200000+p*50000+i*500,p,"Agent",p,new(100,-100,-20),true,-20,"planting the spike"));});check(plant.Rows() is [{Rule:"underground",Subject:"feet below the floor while planting the spike",Samples:12}],"Three players 20 cm in the ground while planting are one fault of the body, not of the map");
  var hole=Walk(floor,add=>{Fill(add);for(var i=0;i<3;i++){add(i*500,1,0,new(600,600,0),true);add(50000+i*500,2,40000,new(610,590,0),true);}});
  check(Of(hole,"map-floor") is [{Samples:6}]&&Of(hole,"no-floor").Length==0,"Two lives over the same hole are one map fault, not two body faults");
  var moved=Walk(new([Plane(1000,-30)]),add=>{for(var i=0;i<120;i++)add(i*500,i%3,0,new(-800+i*10,i%7*90,0),true);});check(Of(moved,"map-fit") is [{Value:>29.9 and <30.1}]&&Of(moved,"map-floor").All(r=>r.Certainty=="follows from map-fit"),"A map 30 cm too low is one map fault that explains the rest");
  var plain=Walk(new([Plane(1000,-30)]),add=>{for(var i=0;i<60;i++)add(i*500,1,0,new(-800+i*10,0,0),true);},true);check(plain.Rows().Length==0&&new[]{"map-fit","map-floor","floating","underground","no-floor"}.All(r=>Status(plain,r)=="not checked"),"On the flat stand-in map the floor proves nothing");
 }
 static void Hits(Action<bool,string> check)
 {
  static HitWatch.Hit At(long t,double cm,Vector3D side,string agent="Agent")=>new(t,1,agent,"standing","Head",cm,side);
  var log=new HealthLog();var w=new HitWatch(log);w.Add(At(0,20,new(0,20,0)));w.Add(At(9000,60,new(0,0,60)));w.Finish();check(Of(log,"hit-bone") is [{StartMs:9000,Value:60}]&&Status(log,"hit-offset")=="not checked","A hit 20 cm from its bone is right, 60 cm is wrong, two hits prove no direction");
  log=new();w=new(log);for(var i=0;i<10;i++)w.Add(At(i*5000,35,new(0,35,0)));w.Finish();check(Of(log,"hit-bone").Length==0&&Of(log,"hit-offset") is [{Samples:10} row]&&row.Evidence.Contains("35 cm left",StringComparison.Ordinal),"Ten hits 35 cm to the same side are one row with the direction");
  log=new();w=new(log);for(var i=0;i<10;i++)w.Add(At(i*5000,18,new(i%2==0?18:-18,0,0)));w.Finish();check(Status(log,"hit-offset")=="no fault found","Hits scattered around the bones are no fault");
 }
 static void Poses(Action<bool,string> check)
 {
  static PoseWatch.Sample S(long t,double turn,double[] limbs,double speed=0,double least=1,double most=1)=>new(t,2,"Agent",turn,limbs,speed,false,least,most,"Idle");
  var log=new HealthLog();var w=new PoseWatch(log);w.Add(S(0,1,[1,1]));w.Add(S(500,60,[60,20]));w.Add(S(1000,1,[1,1]));check(Of(log,"bind-pose").Length==0,"One sample near the built-in pose is no fault");
  w.Add(S(1500,1,[1,1]));w.Add(S(2000,1,[1,1]));check(Of(log,"bind-pose") is [{Player:2,StartMs:1500,EndMs:2000}],"Staying in the built-in pose is one fault with its time");
  log=new();w=new(log);for(var i=0;i<3;i++){var at=i*1000;w.Stride(S(at,40,[40,30],300),S(at+140,40,[40,30],300),()=>S(at+280,40,[40,30],300));}check(Of(log,"frozen") is [{Samples:3}],"Running with still legs is a fault");
  log=new();w=new(log);w.Stride(S(0,40,[40,30],300),S(140,40,[40,30],300),()=>S(280,48,[48,30],300));w.Stride(S(9000,40,[40,30],300),S(9140,40,[40,30],300),()=>null);check(Status(log,"frozen")=="no fault found","A movement that holds its last frame for a moment is no fault");
  log=new();w=new(log);for(var i=0;i<4;i++)w.Stride(S(i*500,40,[40,30],300),S(i*500+140,46,[46,24],300),()=>null);w.Stride(S(9000,40,[40,30]),S(9140,40,[40,30]),()=>null);check(Status(log,"frozen")=="no fault found","Moving legs, and standing still, are no fault");
  w.Add(S(12000,40,[40,30],0,.2));check(Of(log,"joint-scale") is [{Value:.2}],"A joint shrunk to a fifth is a torn body");
  log=new();w=new(log);w.Add(S(0,2,[2]),"arms-bind");w.Add(S(200,2,[2]),"arms-bind");check(Of(log,"arms-bind").Length==1&&Status(log,"bind-pose")=="not checked","First-person arms have their own rule");
 }
 static void Events(Action<bool,string> check)
 {
  var (along,beside)=HealthRules.FromLine(new(160,30,40),new(0,0,0),new(2,0,0));check(Math.Abs(along-160)<1e-9&&Math.Abs(beside-50)<1e-9&&HealthRules.FromLine(new(-20,0,0),new(0,0,0),new(1,0,0)).Along==-20,"A muzzle is measured along and beside the line of fire, so a long gun is no fault");
  check(HealthRules.WhyNot("not_bundled")=="not in the installed ability effects"&&HealthRules.WhyNot("a_new_reason")=="a new reason"&&!HealthRules.WhyNot("recorded continuous stop absent; duration not invented").Contains(';'),"Reasons of the effect code are said in plain words, new ones as they are");
  double? Wall(double x,Point3D from,Vector3D d,double range)=>d.X>1e-9&&(x-from.X)/d.X is >=0 and { } hit&&hit<=range?hit:null;double? Through(double wall)=>HealthRules.FlightThroughWall(s=>new(1000*s,0,0),(p,d,r)=>Wall(wall,p,d,r))?.Left;
  check(Through(600) is >399.9 and <400.1&&Through(995) is >4.9 and <5.1&&Through(1500) is null&&Through(40) is null&&HealthRules.FlightThroughWall(_=>new(5,5,5),(_,_,_)=>0) is null,"A flight through a wall gives the distance left; the first metre, the landing and a throw that stays put do not count");
  check(HealthRules.FlightThroughWall(s=>new(1000*s,0,0),(p,d,r)=>Wall(600,p,d,r))?.Share is >.599 and <.601&&HealthRules.PassesWalls("Projectile_NearsightAoE")&&HealthRules.PassesWalls("/Game/A/Projectile_A_ThroughWall")&&!HealthRules.PassesWalls("Projectile_Smoke"),"The moment of the crossing is known; things that pass walls in the game are not judged");
  check(HealthRules.Names("class /Game/A/Wall_Smoke.Wall_Smoke_C mesh","Wall")==false&&HealthRules.Names("/Game/A/Wall_Smoke.Wall_Smoke_C","Wall_Smoke")&&!HealthRules.Names("/Game/A/Wall_Smoke_Big","Wall_Smoke"),"A part belongs to the class whose whole name it carries");
  check(HealthRules.FromMiddle(new(20,-5,-40,60,80,30)) is <12&&HealthRules.FromMiddle(new(5,60,0,10,5,5)) is >70&&HealthRules.FromMiddle(new(-50,0,0,20,5,5))==180,"A gun counts as on screen when any part of it is in view");
  check(HealthRules.Hanging([0,2,1,90]) is [3]&&HealthRules.Hanging([0,1,null]) is [2]&&HealthRules.Hanging([200,210,190,0]).Length==0&&HealthRules.Hanging([0,90]).Length==0,"One object in the air among many on the floor is marked; a kind that always hangs is not");
  double? Above(Point3D p)=>p.X<500?p.Z:null;double? Side(Point3D from,Vector3D d,double range)=>Wall(300,from,d,range);Point3D[] body=[new(100,0,15),new(140,0,12),new(180,0,10),new(60,0,10)];
  check(HealthRules.Lying(body,Above,Side) is{Hips:15,Closest:10,Hidden:0}&&HealthRules.Lying([..body.Select(p=>p+new Vector3D(150,0,60))],Above,Side) is{Hips:75,Closest:70,Hidden:1}&&HealthRules.Lying([..body.Select(p=>p+new Vector3D(900,0,0))],Above,Side) is{Hips:null,Closest:null}&&HealthRules.Lying([],Above,Side).Closest is null,"A dead body is measured at its hips and at its closest part, and parts behind a wall are counted");
  check(HealthRules.Jumped(new(1200,0,0),new(0,0,0))&&!HealthRules.Jumped(new(110,0,0),new(0,0,0)),"A teleport is no run");
  var log=new HealthLog();for(var i=0;i<3;i++)EventRules.Fire(log,new(i*4000,0,"Agent","Vandal",i==1?0:2,true));EventRules.Fire(log,new(90000,0,"Agent","Vandal",0,false));
  EventRules.Kill(log,5000,1,"Agent",true,"Death_Front",true,true);EventRules.Kill(log,15000,2,"Agent",false,"",true,true);EventRules.Reload(log,1000,3000,0,"Agent","Vandal",false);EventRules.Equip(log,700,0,"Agent","Vandal","AK","AK",true);
  check(log.Rows().Length==3&&Of(log,"shot") is [{StartMs:4000}]&&Of(log,"kill") is [{Player:2}]&&Of(log,"reload").Length==1,"Three shots, two kills and a reload with one miss each give exactly three faults");
  check(log.Results().Single(r=>r.Name=="shot") is{Checked:3,Skipped:1},"A shot by a hidden body is left out and counted as left out");
  log=new();EventRules.Kill(log,5000,1,"Agent",true,"",true,false);EventRules.Kill(log,9000,1,"Agent",true,"Death",false,false);check(Of(log,"kill") is [{Severity:"missing"}]&&Of(log,"corpse-gone") is [{StartMs:5000}],"A body that vanishes in the same round is a fault, at the end of a round it is not");
  log=new();EventRules.Equip(log,100,0,"Agent","Vandal","AK","",true);EventRules.Equip(log,9000,0,"Agent","Ability_X",null,"",true);EventRules.Equip(log,20000,0,"Agent","Ghost","Luger","Luger",false);check(Of(log,"equip").Length==2&&log.Results().Single(r=>r.Name=="equip") is{Checked:2,Skipped:1},"A change to a gun that never appears is a fault; an ability is not a gun");
  log=new();EventRules.KillGun(log,100,0,"Agent","AK","AK");EventRules.KillGun(log,9000,0,"Agent",null,"AK");EventRules.KillGun(log,20000,0,"Agent","AK",null);check(Of(log,"kill-gun") is [{StartMs:9000}],"A kill with another gun than the one shown is a fault");
 }
 static void Sights(Action<bool,string> check)
 {
  HealthLog Aim(int ms,int parts,bool expected,bool inspecting=false){var log=new HealthLog();var w=new SightWatch(log);for(var t=0;t<=ms;t+=50)w.Add(t,0,"Agent","Operator",1,parts,inspecting,expected);w.Add(ms+50,0,"Agent","Operator",0,0,false,expected);return log;}
  check(Of(Aim(250,0,true),"sight") is [{Severity:"missing"}]&&Of(Aim(100,0,true),"sight").Length==0,"Aiming 250 ms without a scope is a fault, 100 ms is not");
  check(Of(Aim(800,1,true),"sight").Length==0&&Of(Aim(800,0,true,true),"sight").Length==0&&Of(Aim(800,0,false),"sight") is [{Severity:"needs eyes"}],"A drawn scope is right; a gun with only iron sights is marked for a look");
 }
 static HealthPicture Picture(Func<int,int,(byte Shade,float Depth,byte Group,float Nz)> pixel)
 {
  const int w=480,h=270;var bgra=new byte[w*h*4];var depth=new float[w*h];var normals=new float[w*h*3];var group=new byte[w*h];
  for(var y=0;y<h;y++)for(var x=0;x<w;x++){var i=y*w+x;var p=pixel(x,y);bgra[i*4]=bgra[i*4+1]=bgra[i*4+2]=p.Shade;bgra[i*4+3]=255;depth[i]=p.Depth;group[i]=p.Group;normals[i*3+2]=p.Nz;}
  return new(w,h,60,0,bgra,depth,normals,group);
 }
 static void Pictures(Action<bool,string> check)
 {
  static bool In(int x,int y,int cx,int cy,int half)=>Math.Abs(x-cx)<half&&Math.Abs(y-cy)<half;
  HealthLog Look(HealthPicture p,bool body=false,bool hands=false,bool flat=false,bool ground=true){var log=new HealthLog();PictureRules.Check(log,p,new("spot 1",1000,0,"Agent",body,hands,(_,_)=>ground,flat,"a.png"));return log;}
  var room=Picture((x,y)=>(90,500,(byte)(In(x,y,240,150,20)?2:In(x,y,360,230,30)?3:1),1));
  check(Look(room,true,true).Rows().Length==0&&Status(Look(room,true,true),"picture-hole")=="no fault found","A complete picture with a player and a gun has no fault");
  var hole=Picture((x,y)=>In(x,y,240,220,20)?((byte)30,0f,(byte)0,0f):((byte)90,500f,(byte)1,1f));check(Of(Look(hole),"picture-hole") is [{Picture:"a.png",Value:>.01 and <.02}]&&Of(Look(hole,ground:false),"picture-hole").Length==0,"A hole in the floor is found inside the played area only");
  var area=new PlayedArea(new HashSet<(int,int)>{(0,0),(10,0),(40,0)});check(area.Has(50,50)&&area.Has(550,50)&&!area.Has(1550,50)&&!area.Has(550,350)&&!area.Has(-150,50),"The space between two walked places belongs to the played area, the space beside them does not");
  var straight=MatchHealthSweep.Ground(new(0,0,200,0,-20,0,90),0,(x,_)=>x>0);check(straight(480,270)&&!straight(480,0),"A pixel is judged where its line of sight meets the ground; above the horizon it is not");
  var sky=Picture((x,y)=>y<120?((byte)200,0f,(byte)0,0f):((byte)90,500f,(byte)1,1f));check(Look(sky).Rows().Length==0,"Open sky above the horizon is no hole");
  var black=Picture((x,y)=>((byte)(In(x,y,120,150,45)?2:90),500,1,1));check(Of(Look(black),"picture-black") is [{Severity:"needs eyes"}]&&Of(Look(black,flat:true),"picture-black").Length==1&&Status(Look(black,flat:true),"picture-hole")=="not checked","A large black surface is marked for a look; holes are not looked for on the flat map");
  HealthPicture Squares(int count)=>Picture((x,y)=>((byte)(Enumerable.Range(0,count).Any(k=>In(x,y,60+k*60,150,6))?(x+y)%5*9:90),500,1,1));check(Of(Look(Squares(4)),"picture-black") is [{Value:4}]&&Of(Look(Squares(2)),"picture-black").Length==0&&Of(Look(Picture((x,y)=>((byte)((x+y)%60<4?0:90),500,1,1))),"picture-black").Length==0,"A row of dark squares is marked for a look; two dark spots or dark lines are not");
  var specks=Picture((x,y)=>((byte)(x%4==0&&y%4==0?0:90),500,1,1));check(Of(Look(specks),"picture-black").Length==0,"Scattered dark pixels are no black patch");
  var broken=Picture((x,y)=>(90,500,1,In(x,y,100,100,40)?float.NaN:1));check(Of(Look(broken),"picture-normals").Length==1,"Surfaces without a direction are found");
  check(Of(Look(Picture((_,_)=>(90,500,1,1)),true,true),"picture-body").Length==1&&Of(Look(Picture((_,_)=>(90,500,1,1)),true,true),"picture-hands").Length==1,"A missing player and missing hands are found");
  check(Of(Look(Picture((x,_)=>(90,20,(byte)(x<340?3:1),1)),false,true),"picture-lens").Length==1,"A gun that fills the view is found");
 }
 static void Walks(Action<bool,string> check)
 {
  var log=new HealthLog();var cut=new List<string>();var clock=0d;var seen=new List<long>();var quick=HealthWalk.Run("walk",0,100000,500,1000,60,()=>clock,t=>{seen.Add(t);clock+=.01;},log,cut);
  check(quick is{Moments:201,StepMs:500}&&cut.Count==0&&seen[^1]==100000,"A quick walk looks at every half second to the end");
  clock=0;seen.Clear();var slow=HealthWalk.Run("walk",0,100000,500,1000,60,()=>clock,t=>{seen.Add(t);clock+=.5;},log,cut);check(slow.StepMs==1000&&cut.Count==1&&seen[^1]==100000&&seen.Count<140&&seen.Skip(70).All(t=>t%1000==0),"A slow walk doubles its step once, says so, stays on whole seconds and still reaches the end");
  clock=0;seen.Clear();cut.Clear();var warm=HealthWalk.Run("walk",0,100000,500,1000,60,()=>clock,t=>{seen.Add(t);clock+=seen.Count<=20?1:seen.Count is >60 and <=80?.4:.01;},log,cut);check(warm is{Moments:201,StepMs:500}&&cut.Count==0,"A slow start and one slow stretch do not make the walk coarser");
  log=new();var done=0;HealthWalk.Run("walk",0,5000,500,1000,60,()=>0,t=>{if(t==2000)throw new InvalidDataException(@"bad file D:\someone\x.json");done++;},log,cut);
  check(done==10&&Of(log,"error") is [{StartMs:2000} fault]&&!fault.Evidence.Contains("someone",StringComparison.Ordinal),"One moment that fails is one fault without folder names, and the walk goes on");
 }
 static void Sweeps(Action<bool,string> check)
 {
  var moments=new List<SweepPlan.Moment>();for(var i=0;i<400;i++)moments.Add(new(i*1000,i%10,[$"agent:{i%10}",$"gun:{i%17}",$"ability:{i%31}"],i%5==0,i%3==0,i%23==0));
  var plan=SweepPlan.Choose(moments,40);var again=SweepPlan.Choose(moments,40);var all=moments.SelectMany(m=>m.Targets).ToHashSet();
  check(plan.Moments.Select(m=>(m.TimeMs,m.Player)).SequenceEqual(again.Moments.Select(m=>(m.TimeMs,m.Player)))&&plan.Moments.Length<=40,"The same match gives the same pictures");
  check(plan.Covered.Count==all.Count&&plan.Missing.Count==0,"Every agent, gun and ability is in a picture");
  var few=SweepPlan.Choose(moments,5);check(few.Moments.Length==5&&few.Missing.Count>0&&few.Missing.Count+few.Covered.Count==all.Count,"What does not fit is listed as not pictured");
  check(!plan.Moments.Any(m=>m.Blocked),"A blocked view is not chosen while a free one shows the same");
  var spots=SweepPlan.Spots([new(0,0,0),new(500,0,0),new(5000,0,0),new(5200,0,0),new(0,9000,0),new(9000,9000,0)],3,2000);check(spots.Length==3&&spots.Distinct().Count()==3&&spots.SelectMany((a,i)=>spots.Skip(i+1).Select(b=>(a-b).Length)).All(d=>d>=2000),"Map spots lie apart from each other");
  var rows=Enumerable.Range(0,5).Select(i=>Fault("muzzle",i*9000)).Append(Fault("skin",0)).Append(Fault("map-floor",0,player:-1)).Append(Fault("map-floor",0,player:-1) with{Place=new(1,2,3)}).Append(Fault("corpse",0,severity:"needs eyes")).ToArray();var shown=SweepPlan.Faults(rows);
  check(shown.Length==4&&shown.Count(f=>f.Rule=="muzzle")==3&&shown[^1].Place is not null,"The worst three of a rule get a picture; a missing skin and a fault without a place do not");
  check(ContactSheets.Pages(25)==2&&ContactSheets.Pages(24)==1&&ContactSheets.Pages(0)==0&&ContactSheets.Place(24)==(1,0,0)&&ContactSheets.Place(6)==(0,2,1),"25 pictures make two sheets");
 }
 static void Parity(Action<bool,string> check)
 {
  using var sample=new Sample();var pack=sample.Read();var match=MatchData.Load(pack.MatchDirectory,pack);var shots=ShotEvents.Load(pack.MatchDirectory,pack);
  HealthParity Row(HealthParity[] rows,string what)=>rows.Single(r=>r.What.StartsWith(what,StringComparison.Ordinal));
  var stored=MatchHealthParity.Stored(pack,match,null,shots);
  check(Row(stored,"Player positions") is{Checked:>0,LargestDifference:<.01} place&&place.Equal==place.Checked&&Row(stored,"View direction") is{Checked:>0} aim&&aim.Equal==aim.Checked,"Shown places and view directions equal the prepared file");
  check(Row(stored,"Kills") is{Checked:2,Equal:2}&&Row(stored,"Held item") is{Checked:>0} held&&held.Checked==held.Equal&&Row(stored,"Round starts") is{Checked:1,Equal:1},"Kills, held guns and round starts equal the prepared file");
  check(Row(stored,"Rounds with a known winner") is{Equal:0} score&&score.Note.Contains("no round winner",StringComparison.Ordinal)&&Row(stored,"Deaths") is{Checked:0},"A missing score and missing bodies are said, not passed");
  var folder=sample.Decode();var raw=MatchHealthParity.Raw(folder,pack,match,null,null,shots);
  check(Row(raw,"Player positions") is{Checked:>0} rawPlace&&rawPlace.Equal==rawPlace.Checked&&Row(raw,"Kills") is{Checked:2,Equal:2}&&Row(raw,"Round starts") is{Checked:1,Equal:1},"A match that shows what the replay holds has no difference");
  folder=sample.Decode(shift:30,kill:7);raw=MatchHealthParity.Raw(folder,pack,match,null,null,shots);
  check(Row(raw,"Player positions") is{LargestDifference:>29.9 and <30.1,Equal:0}&&Row(raw,"Kills") is{Checked:2,Equal:0},"A place 30 cm off and a kill at another time are found");
  check(Row(raw,"Round winners") is{Checked:0,Note.Length:>0}&&Row(MatchHealthParity.Raw(sample.Decode(won:"Red"),pack,match,null,null,shots),"Round winners") is{Checked:1,Equal:0},"A recorded round winner the app does not know is a difference; a decode without results says so");
  using(var known=new Sample()){var other=known.Read("A");var rows=MatchHealthParity.Raw(known.Decode(won:"Red"),other,MatchData.Load(other.MatchDirectory,other),null,null,shots);check(Row(rows,"Round winners") is{Checked:1,Equal:1}&&Row(rows,"Final score") is{Checked:1,Equal:1},"The round winner and the final score equal the replay when one colour is one side");}
  var refused=false;try{MatchHealthParity.Raw(sample.Decode(sha:new string('b',64)),pack,match,null,null,shots);}catch(InvalidDataException){refused=true;}check(refused,"The decode of another replay is refused");
 }
 // A made-up match of two players: ten samples, two kills, one round.
 sealed class Sample:IDisposable
 {
  const long Duration=20000;const int Samples=10;static readonly string ReplaySha=new('a',64);readonly string root=Path.Combine(Path.GetTempPath(),"mvm-health-"+Guid.NewGuid().ToString("N"));int decodes;
  static string Sha(byte[] bytes)=>Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
  static int T(int i)=>i*2000;static (int X,int Y,int Z) At(int p,int i)=>(p*100000+i*500,i*300,20000);static ushort Yaw(int i)=>(ushort)(i*1000);
  static readonly (long Time,int Killer,int Victim)[] kills=[(5000,0,1),(9000,1,0)];
  internal ReplayPack Read(string? winner=null)
  {
   var folder=Path.Combine(root,"source-match");Directory.CreateDirectory(folder);using var bin=new MemoryStream();using(var w=new BinaryWriter(bin,Encoding.UTF8,true))
   {
    w.Write("MVMTRK1\0"u8);w.Write(1u);w.Write(2u);var block=25*Samples+(8-25*Samples%8)%8;for(var p=0;p<2;p++){w.Write(100+p);w.Write(Samples);w.Write((long)(16+32+p*block));}
    for(var p=0;p<2;p++)
    {
     for(var i=0;i<Samples;i++)w.Write(T(i));for(var i=0;i<Samples;i++)w.Write((uint)(i+1));for(var i=0;i<Samples;i++)w.Write(At(p,i).X);for(var i=0;i<Samples;i++)w.Write(At(p,i).Y);for(var i=0;i<Samples;i++)w.Write(At(p,i).Z);
     for(var i=0;i<Samples;i++)w.Write(Yaw(i));for(var i=0;i<Samples;i++)w.Write((ushort)0);for(var i=0;i<Samples;i++)w.Write((byte)(i==0?3:1));w.Write(new byte[block-25*Samples]);
    }
   }
   var players=new JsonArray();for(var p=0;p<2;p++)players.Add(new JsonObject{["index"]=p,["character_guid"]=100+p,["player_state_guid"]=200+p,["agent_codename"]=p==0?"Hunter":"Wushu",["agent_name"]="x",["agent_name_inferred"]=false,["team"]=p==0?"A":"B",["team_inferred"]=false,["is_recording_player"]=false,["color_argb"]=4293368917,["label"]="Player #"+p,
    ["track_samples"]=Samples,["track_first_ms"]=0,["track_last_ms"]=T(Samples-1),["alive"]=new JsonArray(new JsonArray(0,p==1?4999:8999)),["pov_bands"]=new JsonArray(new JsonArray(0,p==1?4999:8999,1),new JsonArray(p==1?5000:9000,Duration,0)),["crouch_held_toggles"]=new JsonArray(),
    ["equipment"]=new JsonArray(new JsonArray(0,300+p,"Vandal","/Game/Equippables/Guns/Rifles/AK/AssaultRifle_AK","recorded class short name","NewCurrentEquippable")),["shot_times_ms"]=new JsonArray(),["possessing_other_pawn"]=new JsonArray()});
   var events=new JsonArray(new JsonObject{["time_ms"]=0,["kind"]="RoundStart",["player"]=-1,["other_player"]=-1,["label"]="RoundStart"});
   foreach(var k in kills){events.Add(new JsonObject{["time_ms"]=k.Time,["kind"]="Kill",["player"]=k.Killer,["other_player"]=k.Victim,["label"]="Kill"});events.Add(new JsonObject{["time_ms"]=k.Time,["kind"]="Death",["player"]=k.Victim,["other_player"]=k.Killer,["label"]="Death"});}
   var data=new JsonObject{["schema"]="mvm-match-data-1",["source_replay_sha256"]=ReplaySha,["duration_ms"]=Duration,["recording_player_guid"]=null,["eye_offset_cm"]=null,["pov_horizontal_fov"]=null,["supported_segments"]=new JsonArray(),["players"]=players,
    ["rounds"]=new JsonArray(new JsonObject{["number"]=1,["start_ms"]=0,["end_ms"]=Duration,["winner_inferred"]=winner}),["events"]=events,["counts"]=new JsonObject{["track_samples"]=2*Samples},
    ["kills"]=new JsonArray([..kills.Select(k=>(JsonNode)new JsonObject{["time_ms"]=k.Time,["killer"]=k.Killer,["victim"]=k.Victim,["weapon"]="Vandal",["headshot"]=false})])};
   JsonObject File_(string name,byte[] bytes){File.WriteAllBytes(Path.Combine(folder,name),bytes);return new(){["file"]="source-match/"+name,["sha256"]=Sha(bytes)};}
   var layer=new JsonObject{["match-data.json"]=File_("match-data.json",JsonSerializer.SerializeToUtf8Bytes(data)),["player-tracks.bin"]=File_("player-tracks.bin",bin.ToArray()),["gunfire.json"]=File_("gunfire.json",JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-gunfire-1",source_replay_sha256=ReplaySha,count=0,events=Array.Empty<int>()}))};
   layer["manifest.json"]=File_("manifest.json",JsonSerializer.SerializeToUtf8Bytes(new{outputs=new[]{"match-data.json","player-tracks.bin","gunfire.json"}.ToDictionary(n=>n,n=>new{sha256=(string)layer[n]!["sha256"]!})}));
   var manifest=new JsonObject{["schema"]="mvm-replay-pack-1",["id"]="synthetic",["build"]="++Ares-Core+release-99.01",["replay_sha256"]=ReplaySha,["replay_bytes"]=1,["duration_ms"]=Duration,["map"]=new JsonObject{["codename"]="Jam",["name"]="Jam",["package"]="/Game/Maps/Jam/Jam"},
    ["replay"]=new JsonObject{["file"]="replay.vrf",["sha256"]=ReplaySha},["layers"]=new JsonObject{["match"]=layer},["recording_player"]=new JsonObject{["character_guid"]=null},["conventions"]=new JsonObject{["eye_offset_cm"]=64,["pov_horizontal_fov"]=103},
    ["counts"]=new JsonObject{["players"]=2,["rounds"]=1,["kills"]=2,["self_kills"]=0,["track_samples"]=2*Samples,["weapon_windows"]=0,["shots"]=0,["impacts"]=0,["events"]=new JsonObject{["Kill"]=2,["Death"]=2,["RoundStart"]=1}}};
   return ReplayPacks.ReadReplayBytes(Path.Combine(root,"replay-manifest.json"),JsonSerializer.SerializeToUtf8Bytes(manifest));
  }
  // The same match as a decode of the replay would hold it, with an optional shift of every place and of every kill time.
  internal string Decode(double shift=0,int kill=0,string? sha=null,string? won=null)
  {
   var folder=Path.Combine(root,"decode"+decodes++);Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,"manifest.json"),JsonSerializer.Serialize(new{source_sha256=sha??ReplaySha}));
   void Lines(string name,IEnumerable<string> lines){using var zip=new GZipStream(File.Create(Path.Combine(folder,name+".gz")),CompressionLevel.Fastest);using var w=new StreamWriter(zip);foreach(var l in lines)w.WriteLine(l);}
   Lines("movement.ndjson",Enumerable.Range(0,Samples).SelectMany(i=>Enumerable.Range(0,2).Select(p=>JsonSerializer.Serialize(new{type="remote_character_movement",time_ms=T(i),shooter_character_net_guid=100+p,position=new{x=At(p,i).X/100d+shift,y=At(p,i).Y/100d,z=At(p,i).Z/100d},yaw=Yaw(i)*360d/65536,pitch=0d}))));
   Lines("events.ndjson",kills.Select(k=>JsonSerializer.Serialize(new{type="rpc_received",time_ms=k.Time+kill,actor_net_guid=100+k.Killer,function_name="MulticastNotifyKilledEnemy",payload=new{KillerCharacter=new{net_guid=100+k.Killer},KilledCharacter=new{net_guid=100+k.Victim}}}))
    .Append(JsonSerializer.Serialize(new{type="rpc_received",time_ms=0,actor_net_guid=900,function_name="ClientGamePhaseBegin",payload=new{NewPhase=3}}))
    .Concat(won is null?[]:[JsonSerializer.Serialize(new{type="export_group_received",time_ms=9500,actor_net_guid=901,object_net_guid=901,export_group_path="/Game/GameState",payload=new{RoundResults=new{Updates=new object?[]{new{RoundNumber=0,WinningTeam=won}}}}}),JsonSerializer.Serialize(new{type="export_group_received",time_ms=9600,actor_net_guid=902,object_net_guid=902,export_group_path="/Script/ShooterGame.BaseTeamState",payload=new{Wins=1}})]));
   return folder;
  }
  public void Dispose(){try{Directory.Delete(root,true);}catch(IOException){}}
 }
}
