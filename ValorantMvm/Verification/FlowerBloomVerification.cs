using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// CPU fixtures for flower bloom: saved settings, resets, and placement and growth on synthetic render geometry (no map, GPU or replay).
internal static class FlowerBloomVerification
{
 static MeshGeometry3D Box(double x0,double y0,double z0,double x1,double y1,double z1)
 {
  var m=new MeshGeometry3D();foreach(var z in new[]{z0,z1})foreach(var y in new[]{y0,y1})foreach(var x in new[]{x0,x1})m.Positions.Add(new(x,y,z));
  foreach(var i in new[]{0,1,3,0,3,2,4,6,7,4,7,5,0,4,5,0,5,1,2,3,7,2,7,6,0,2,6,0,6,4,1,5,7,1,7,3})m.TriangleIndices.Add(i);m.Freeze();return m;
 }
 static double Segment(Point3D p,Point3D a,Point3D b){var ab=b-a;var t=Math.Clamp(Vector3D.DotProduct(p-a,ab)/ab.LengthSquared,0,1);return (p-(a+ab*t)).Length;}
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new List<string>();var stats=new Dictionary<string,object>();
  void Need(bool value,string why){if(!value)throw new InvalidDataException("Flower bloom failed: "+why);checks.Add(why);}
  // ---- saved settings
  var plain=new CompositionSettings();var merged=CompositionState.Merge(null,plain).GetRawText();
  Need(!merged.Contains("Flower",StringComparison.Ordinal),"an untouched project writes no flower fields");
  Need(FlowerBloom.From(plain) is null||Environment.GetEnvironmentVariable("MVM_FLOWER_BLOOM")=="1","flowers are off by default");
  var used=plain with{Flowers=true,FlowerSpecies=FlowerBloom.Buttercup,FlowerReachM=3.5,FlowerGrowSpeed=.8,FlowerDensity=.6,FlowerSize=1.4,FlowerHoldS=30,FlowerClimbWalls=false,FlowerSeed=42};
  var saved=CompositionState.Merge(null,used);Need(CompositionState.Read(saved)==used,"flower settings round-trip through the project");
  Need(CompositionState.Read(CompositionState.Merge(saved,plain))==plain&&!CompositionState.Merge(saved,plain).GetRawText().Contains("Flower",StringComparison.Ordinal),"turning everything back to default removes the flower fields again");
  foreach(var (bad,name) in new[]{(plain with{FlowerSpecies=5},"species"),(plain with{FlowerDensity=1.5},"density"),(plain with{FlowerReachM=0},"reach"),(plain with{FlowerSize=double.NaN},"size"),(plain with{FlowerHoldS=-1},"hold"),(plain with{FlowerSeed=-1},"seed")})
  {var refused=false;try{bad.Validate();}catch(InvalidDataException){refused=true;}Need(refused,"an invalid flower "+name+" is refused");}
  Need(SceneEnvironmentEdits.PreserveEnvironment(used,new CompositionSettings())==new CompositionSettings().WithAtmosphereOf(used)&&SceneEnvironmentEdits.PreserveEnvironment(used,new CompositionSettings()).FlowerSeed==42,"Reset look keeps flower bloom");
  Need(SceneEnvironmentEdits.ResetSun(used).FlowerSpecies==FlowerBloom.Buttercup&&SceneEnvironmentEdits.ResetFog(used).FlowerReachM==3.5,"Reset sun and Reset fog keep flower bloom");
  var reset=SceneEnvironmentPanel.ResetFlowers(used);Need(reset.Flowers&&reset.FlowerReachM==plain.FlowerReachM&&reset.FlowerSpecies==0&&reset.FlowerSeed==0,"Reset flowers keeps them on and restores every other default");
  Need(new[]{nameof(CompositionSettings.Flowers),nameof(CompositionSettings.FlowerSeed)}.All(LookPresets.SceneFields.Contains)&&!LookPresets.LookFields.Contains(nameof(CompositionSettings.Flowers)),"flower bloom belongs to Scene presets, not Look presets");
  // ---- placement in an L-shaped room: a floor and one wall 150 cm to the body's right
  var floor=Box(-2000,-2000,-20,2000,2000,0);var wall=Box(150,-400,0,190,400,400);var rays=new WorldRays("room",[floor,wall]);
  var body=new Dictionary<string,Point3D>{["Pelvis"]=new(0,0,12),["Spine2"]=new(0,30,14),["Neck"]=new(0,60,12),["Head"]=new(0,75,12),["L_Hip"]=new(-10,-5,12),["R_Hip"]=new(10,-5,12),["L_Knee"]=new(-12,-45,10),["R_Knee"]=new(12,-45,10),["L_Foot"]=new(-12,-90,8),["R_Foot"]=new(12,-90,8),["L_Shoulder"]=new(-18,55,14),["R_Shoulder"]=new(18,55,14)};
  Point3D? Bone(string n)=>body.TryGetValue(n,out var p)?p:null;
  var settings=new FlowerBloom.Settings{Enabled=true};
  var clock=System.Diagnostics.Stopwatch.StartNew();var bake=FlowerBloom.Bake(rays,Bone,1,10_000,settings);stats["BakeMs"]=clock.Elapsed.TotalMilliseconds;
  Need(bake is {Sites.Length:>200},"a body on an open floor grows a field of flowers");var sites=bake!.Sites;stats["Sites"]=sites.Length;stats["Rays"]=bake.Rays;
  var onFloor=sites.Count(s=>s.N.Z>.9&&Math.Abs(s.P.Z-.3)<1);var onWall=sites.Count(s=>s.N.X<-.9&&Math.Abs(s.P.X-(150-.3))<1);stats["Floor"]=onFloor;stats["Wall"]=onWall;
  Need(onWall>=10,"the crawl reaches the wall and climbs it");Need(onFloor+onWall==sites.Length,"every flower sits within 1 cm of a real surface");
  Need(sites.Where(s=>s.N.X<-.9).All(s=>s.P.Z<=90.5),"wall growth creeps no more than 90 cm up");
  Need(sites.Where(s=>s.N.Z>.9).Any(s=>s.P.X<-100)&&sites.Where(s=>s.N.Z>.9).Any(s=>s.P.X>100),"flowers spread from both sides of the body");
  string[][] segments=[["Pelvis","Spine2"],["Spine2","Neck"],["Neck","Head"],["L_Hip","L_Knee"],["L_Knee","L_Foot"],["R_Hip","R_Knee"],["R_Knee","R_Foot"]];
  Need(sites.All(s=>segments.All(g=>Segment(s.P,body[g[0]],body[g[1]])>=16.5)),"no flower grows inside the body: a body-shaped gap remains");
  Need(sites.Select(s=>s.Arrival).Zip(sites.Skip(1).Select(s=>s.Arrival)).All(p=>p.First<=p.Second),"flowers are ordered by when the front reaches them");
  Need(sites.Max(s=>s.Arrival)<=settings.ReachM*100+30,"reach bounds the spread");
  Need(FlowerBloom.Bake(rays,Bone,1,10_000,settings)!.Sites.SequenceEqual(sites),"two bakes are identical");
  Need(!FlowerBloom.Bake(rays,Bone,1,10_000,settings with{Seed=7})!.Sites.SequenceEqual(sites),"the seed changes the pattern");
  var noClimb=FlowerBloom.Bake(rays,Bone,1,10_000,settings with{ClimbWalls=false})!;Need(noClimb.Sites.All(s=>s.N.Z>.9),"Climb walls off keeps every flower on the floor");
  Need(FlowerBloom.Bake(new WorldRays("void",[wall]),Bone,1,10_000,settings) is null&&FlowerBloom.LastReason?.Contains("no floor",StringComparison.Ordinal)==true,"no floor under the body grows nothing and says why");
  Need(FlowerBloom.Bake(rays,_=>null,1,10_000,settings) is null,"a body without bones grows nothing");
  // ---- growth: a pure function of time
  int Tris(double s,FlowerBloom.Settings x,double keep=1)=>FlowerBloom.Build(bake,s,x,keep).Indices.Length/3;
  var a=FlowerBloom.Build(bake,3,settings,1);FlowerBloom.Build(bake,1,settings,1);var again=FlowerBloom.Build(bake,3,settings,1);
  Need(a.Vertices.AsSpan().SequenceEqual(again.Vertices)&&a.Indices.AsSpan().SequenceEqual(again.Indices),"scrubbing back and forth rebuilds identical geometry");
  Need(Tris(.5,settings)==0,"nothing grows before the body settles");Need(Tris(settings.LifeS+.01,settings)==0,"everything is gone after it withers");
  var t1=Tris(1.4,settings);var t2=Tris(2.2,settings);var t3=Tris(5,settings);stats["Triangles"]=new[]{t1,t2,t3};Need(t1>0&&t1<t2&&t2<=t3,"the field grows outward over time");
  double Top(double s){var v=FlowerBloom.Build(bake,s,settings,1).Vertices;var m=0d;for(var k=2;k<v.Length;k+=12)if(v[k-2]<140)m=Math.Max(m,v[k]);return m;}
  Need(Top(settings.LifeS-.4)<Top(6)*.6,"withering shrinks the flowers back down");
  Need(Tris(6,settings,.5)<Tris(6,settings)*.65,"density thins the field by stable rank");
  Need(Tris(6,settings with{Size=2})==Tris(6,settings),"size scales flowers without changing how many");
  File.WriteAllText(Path.Combine(output,"flower-bloom-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));return 0;
 }
}
