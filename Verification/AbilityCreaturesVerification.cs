using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Creatures sent out by an ability (AbilityCreatures.cs): which clip plays for a recorded path, blending, skinning, and refused files. Uses a made-up rig.
public static class AbilityCreaturesVerification
{
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidDataException(name);lines.Add(name);}
  var root=Path.Combine(Path.GetTempPath(),"mvm-creatures-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
  try
  {
   // One joint; every clip holds the joint at its own height, and "run" moves from 0 to 10 cm along x.
   var names=new[]{"intro","run","attack_intro","attack","plant","defuse"};var data=new List<float>();var clips=new Dictionary<string,object>();
   for(var c=0;c<names.Length;c++){clips[names[c]]=new{frames=3,length=names[c]=="intro"?.4:.6,offset=data.Count*4};for(var f=0;f<3;f++)data.AddRange([1,0,0,0,1,0,0,0,1,names[c]=="run"?f*5:0,0,c*10]);}
   string Write(string name,float[] values,object clipList,string schema="mvm-ability-creatures-1",string? hash=null,string? meshFile=null)
   {
    var folder=Path.Combine(root,name);Directory.CreateDirectory(folder);var bytes=new byte[values.Length*4];Buffer.BlockCopy(values,0,bytes,0,bytes.Length);File.WriteAllBytes(Path.Combine(folder,"creatures.bin"),bytes);
    File.WriteAllText(Path.Combine(folder,"creatures.json"),JsonSerializer.Serialize(new{schema,binary=new{file="creatures.bin",sha256=hash??Convert.ToHexString(SHA256.HashData(bytes))},rigs=new[]{meshFile is null?(object)new{mesh="/Test/Mesh",id="test",joints=1,clips=clipList}:new{mesh="/Test/Mesh",mesh_file=meshFile,id="test",joints=1,clips=clipList}}}));return folder;
   }
   Dictionary<string,AbilityCreatures.Rig> Open(string folder)=>AbilityCreatures.Load(folder,Path.Combine(folder,"creatures.json"));bool Refused(string folder){try{Open(folder);return false;}catch(InvalidDataException){return true;}}
   var rig=Open(Write("good",[..data],clips))["/Test/Mesh"];Require(rig.Joints==1&&rig.Clips.Count==6,"A creature file opens");
   Require(Refused(Write("schema",[..data],clips,"other"))&&Refused(Write("hash",[..data],clips,hash:new string('0',64)))&&Refused(Write("short",[..data.Take(24)],clips))&&Refused(Write("nan",[..data.Skip(1).Prepend(float.NaN)],clips))&&Refused(Write("no-run",[..data],new Dictionary<string,object>{["intro"]=clips["intro"]})),"Files with another format, a wrong hash, missing frames, broken numbers or neither run nor idle are refused");
   var hover=Open(Write("idle-only",[..data],new Dictionary<string,object>{["idle"]=clips["run"]}))["/Test/Mesh"];
   Require(Open(Write("other-mesh",[..data],clips,meshFile:"meshes/"+Guid.NewGuid().ToString("N")+".glb")).Count==0,"Animations made for a mesh file this copy does not have are left aside");
   static string States(AbilityCreatures.Plan p)=>string.Join(" ",p.Spans.Select(s=>s.State));
   // Runs 600 cm/s until `stop`, then stands.
   static Func<double,Point3D> Path_(double stop)=>t=>new(Math.Min(t,stop)*600,0,0);
   var run=AbilityCreatures.PlanFor(rig,Path_(9),3);Require(States(run)=="intro run","It unpacks and runs");Require(States(AbilityCreatures.PlanFor(hover,Path_(9),3))=="idle","A creature that only hovers keeps its one movement on its way");
   Require(States(AbilityCreatures.PlanFor(rig,Path_(2),3))=="intro run attack_intro attack","A short stop at the end is an attack");
   Require(States(AbilityCreatures.PlanFor(rig,Path_(2),5.5))=="intro run plant","A longer stop is a plant");
   Require(States(AbilityCreatures.PlanFor(rig,Path_(2),10))=="intro run defuse","The longest stop is a defuse");
   Require(States(AbilityCreatures.PlanFor(rig,t=>new((t<1.5?t:t<1.6?1.5:t-.1)*600,0,0),3))=="intro run","A moment's pause does not break the run");
   var feet=run.Steps[^1]-run.Steps[20];var slow=AbilityCreatures.PlanFor(rig,t=>new((t<2?t:2+(t-2)*.5)*600,0,0),3);Require(Math.Abs(feet-(run.Steps.Length-21)*.05)<.01&&slow.Steps[^1]<run.Steps[^1]-.4,"Steps follow the speed");
   var planted=AbilityCreatures.PlanFor(rig,Path_(2),5.5);var turn=planted.Spans[^1].From;double Height(double t)=>AbilityCreatures.Matrices(rig,planted,t)[11];
   Require(Math.Abs(Height(turn-.01)-10)<1e-4&&Height(turn+.06) is >15 and <35&&Math.Abs(Height(turn+.2)-40)<1e-4,"One movement blends into the next");
   Require(Math.Abs(AbilityCreatures.Matrices(rig with{Lower=7},planted,turn+.2)[11]-33)<1e-4,"A creature can stand lower than its path");
   Require(Enumerable.Range(0,300).All(i=>AbilityCreatures.Matrices(rig,planted,i*.02).All(float.IsFinite)),"Every moment has a pose");
   var section=new NativeVfx.MeshSection([new(1,2,3)],[new(0,0,1)],[new(0,0)],[0,0,0],0,null,[0,0,0,0],[1,0,0,0]);var moved=AbilityCreatures.Skin(section,[0,1,0,-1,0,0,0,0,1,10,20,30]);
   Require((moved.Positions[0]-new Point3D(8,21,33)).Length<1e-6&&(moved.Normals[0]-new Vector3D(0,0,1)).Length<1e-6&&section.Positions[0]==new Point3D(1,2,3),"The mesh follows its joints and the original stays as it was");
  }
  finally{Directory.Delete(root,true);}
  return lines;
 }
}
