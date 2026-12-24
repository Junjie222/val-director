using System.Windows.Media.Media3D;
namespace ValorantMvm;

// CPU fixtures for the inferred corpse placement, on synthetic render geometry (no map, GPU or replay needed).
internal static class CorpseContactVerification
{
 static MeshGeometry3D Box(double x0,double y0,double z0,double x1,double y1,double z1)
 {
  var m=new MeshGeometry3D();foreach(var z in new[]{z0,z1})foreach(var y in new[]{y0,y1})foreach(var x in new[]{x0,x1})m.Positions.Add(new(x,y,z));
  foreach(var i in new[]{0,1,3,0,3,2,4,6,7,4,7,5,0,4,5,0,5,1,2,3,7,2,7,6,0,2,6,0,6,4,1,5,7,1,7,3})m.TriangleIndices.Add(i);m.Freeze();return m;
 }
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new List<string>();
  void Need(bool value,string why){if(!value)throw new InvalidDataException("Corpse contact failed: "+why);checks.Add(why);}
  var floor=Box(-2000,-2000,-20,2000,2000,0);var body=new CorpseContact.Bone[]{new(new(120,0,12),true),new(new(60,0,15),true),new(new(160,20,8),false)};
  Need(CorpseContact.Solve(new("open",[floor]),new(0,0,0),body).Length<.01,"an open floor leaves the recorded anchor untouched");
  var pushed=CorpseContact.Solve(new("wall",[floor,Box(100,-300,0,140,300,300)]),new(0,0,0),body);
  Need(pushed.X<-55&&pushed.X>-90&&Math.Abs(pushed.Y)<15,"a wall in the fall path slides the body back out of it");
  var near=CorpseContact.Solve(new("low",[floor,Box(40,-300,0,400,300,30)]),new(0,0,0),[new(new(60,0,10),true)]);
  Need(near.X<0||near.Z>0,"a low block moves the torso out of it");
  var lid=CorpseContact.Solve(new("lid",[floor,Box(-400,-400,0,400,400,38)]),new(0,0,0),body);Need(Math.Abs(lid.Z-38)<.01,"a body under a lid just above its feet rises onto it");
  var crate=CorpseContact.Solve(new("crate",[floor,Box(-60,-80,0,90,80,150)]),new(0,0,0),body);Need(crate.X<=-60-30&&Math.Abs(crate.Y)<40,"a body inside a closed crate leaves through the nearest side");
  var slide=CorpseContact.Solve(new("slide",[floor,Box(150,-200,0,300,200,150)]),new(0,0,0),[new(new(200,0,12),true),new(new(240,0,15),true)]);Need(slide.X<=-(260-150)+1&&slide.X>=-(260-150)-60,"a death that slides the body into a crate is pulled back along the slide");
  var drop=CorpseContact.Solve(new("air",[floor]),new(0,0,150),body);Need(Math.Abs(drop.Z+150)<.01,"a mid-air death settles on the floor below");
  // The torso lies 150 cm past the feet; the ledge ends after 80 cm and the ground is 400 cm lower.
  var ledge=CorpseContact.Solve(new("ledge",[Box(-2000,-2000,-420,2000,2000,-400),Box(-300,-300,-400,80,300,0)]),new(0,0,0),[new(new(130,0,12),true),new(new(170,0,15),true),new(new(200,0,8),false)]);
  Need(ledge.X<=-90&&ledge.X>=-150.01&&Math.Abs(ledge.Y)<.01&&Math.Abs(ledge.Z)<.01,"a torso past a ledge goes back onto it instead of lying in the air");
  var step=CorpseContact.Solve(new("step",[Box(-2000,-2000,-40,2000,2000,-20),Box(-300,-300,-20,80,300,0)]),new(0,0,0),[new(new(130,0,12),true),new(new(170,0,15),true)]);
  Need(step.Length<.01,"a low step below the torso changes nothing");
  var boxed=CorpseContact.Solve(new("boxed",[floor,Box(100,-300,0,140,300,300),Box(-40,-300,0,-30,300,300)]),new(0,0,0),body);
  Need(boxed.X>-40,"a body never slides through the surface behind it");
  var rays=new WorldRays("ray",[Box(100,-50,-50,120,50,50)]);Need(rays.First(new(0,0,0),new(1,0,0),500) is { } d&&Math.Abs(d-100)<.01,"first surface distance");Need(rays.First(new(0,0,0),new(-1,0,0),500) is null,"no surface means no hit");Need(rays.First(new(0,0,0),new(1,0,0),50) is null,"range bounds the query");
  File.WriteAllLines(Path.Combine(output,"corpse-contact-checks.txt"),checks);return 0;
 }
}
