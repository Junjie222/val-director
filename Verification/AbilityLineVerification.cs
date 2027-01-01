using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Abilities along a line, with made-up classes and a made-up floor and wall: which classes they are, the spots and their times, and where a spot
// lies on the map. CPU only.
static class AbilityLineVerification
{
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Ability lines: "+name);passed.Add(name);}
  NativeVfx.Component Part(string name,double x,double sx,double sz)=>new(name+"_GEN_VARIABLE","StaticMeshComponent",null,null,new(x,0,0),default,new(sx,8,sz),true,null,null,[]);
  NativeVfx.Actor Class(string[] templates,NativeVfx.Component[] parts,params (string,double)[] s)=>new("/Game/Characters/Alpha/S0/Ability_E/GameObject_Alpha",parts,s.ToDictionary(x=>x.Item1,x=>x.Item2),default,[],templates.ToDictionary(t=>t,t=>"/Game/P_"+t));
  string[] cracks=["FloorEmitterTelegraph","FloorEmitterErupt","WallEmitterTelegraph","WallEmitterErupt"];
  var crack=Class(cracks,[Part("LineCollision",600,12,10)],("InitialDelay",1),("FloorDecalStep",300),("FissureMoveSpeed",3000));
  Check(NativeVfxScene.LineOf(crack) is{Kind:NativeVfxScene.LineKind.Crack,From:0,To:1200,Step:300,Down:500},"a crack is as long as its class's area");
  var spots=NativeVfxScene.LineSpots(crack,NativeVfxScene.LineOf(crack)!,4).ToArray();var second=spots.Where(s=>s.Along==450&&!s.Wall).ToArray();
  Check(spots.Length==16&&second.Length==2&&second[0].Template=="FloorEmitterTelegraph"&&Math.Abs(second[0].From-.15)<1e-9&&Math.Abs(second[0].Until-1.15)<1e-9&&Math.Abs(second[1].From-1.15)<1e-9&&second[1].Until==4,"a warning runs along the crack and breaks open after the class's delay");
  var boxed=Class(cracks,[]) with{Other=[new("CollisionArea_GEN_VARIABLE","BoxComponent",[]){Box=(new(450,400,300),new(450,0,0))}]};Check(NativeVfxScene.LineOf(boxed) is{From:0,To:900,Up:300},"an area without a mesh gives the same");
  Check(NativeVfxScene.LineOf(Class(cracks,[])) is null&&NativeVfxScene.LineOf(Class([],[Part("LineCollision",600,12,10)])) is null,"a class without an area or without such effects is no line");
  var row=Class(["AlphaJetEmitter","AlphaJetEmitterFoe","UltTelegraph"],[Part("Zone2",600,4,18),Part("Zone1",200,4,18),Part("Zone10",1000,4,18),Part("ZoneX",9999,4,18)],("InitialDelay",.5),("DelayBetweenZones",.25));
  var zones=NativeVfxScene.LineSpots(row,NativeVfxScene.LineOf(row)!,4).Where(s=>s.Template=="AlphaJetEmitter").ToArray();
  Check(zones.Select(s=>(s.Along,s.From)).SequenceEqual(new[]{(200d,.75),(600d,1d),(1000d,1.25)}),"zones go off one after the other");
  var beam=Class(["FloatingParticleAlly","DustParticleAlly"],[],("ActivationDelay",1));Check(NativeVfxScene.LineSpots(beam,NativeVfxScene.LineOf(beam)!,3).Select(s=>(s.Template,s.From)).SequenceEqual(new[]{("FloatingParticle",0d),("DustParticle",1d)}),"a beam warns first and then strikes");
  // Floor at height 100 and a wall across the way at 700 along +Y; the map's own Y points the other way.
  static MeshGeometry3D Quad(Point3D a,Point3D b,Point3D c,Point3D d)=>new(){Positions=[a,b,c,d],TriangleIndices=[0,1,2,0,2,3]};
  var rays=new WorldRays("made up",[Quad(new(-500,500,100),new(500,500,100),new(500,-2000,100),new(-500,-2000,100)),Quad(new(-500,-700,100),new(500,-700,100),new(500,-700,900),new(-500,-700,900))]);
  var layout=NativeVfxScene.LineOf(crack)!;var start=new Point3D(0,0,250);
  Check(NativeVfxScene.LinePlace(rays,start,90,layout,450,false) is { } floor&&Math.Abs(floor.OffsetX)<1e-6&&Math.Abs(floor.OffsetY-450)<1e-6&&Math.Abs(floor.OffsetZ-102)<1e-6,"a spot lies on the floor below the line");
  Check(NativeVfxScene.LinePlace(rays,start,90,layout,750,true) is { } wall&&Math.Abs(wall.OffsetY-698)<1e-6&&wall.M12<-.99,"a wall in the way gets the wall's effect, looking out of it");
  Check(NativeVfxScene.LinePlace(rays,start,90,layout,450,true) is null&&NativeVfxScene.LinePlace(rays,new(0,-5000,250),90,layout,450,false) is null,"no wall or no floor, no effect");
  return passed;
 }
}
