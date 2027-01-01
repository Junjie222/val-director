using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Steam and sparks of a map, with a made-up system: one dot that lives half of every second.
static class LevelParticlesVerification
{
 const string Set="""
  {"schema":"mvm-native-vfx-1","materials":{"/Test/M_Dot":{"blend":"EBlendMode::BLEND_Translucent","shading":"EMaterialShadingModel::MSM_Unlit","textures":{}}},"meshes":{},"actors":{},
   "particles":{"/Test/Steam":{"emitters":[{"emitter":"Puff","required":{"type":"ParticleModuleRequired","properties":{"Material":{"ObjectPath":"/Test/M_Dot.0"},"bUseLocalSpace":true,"EmitterDuration":1.0,"EmitterLoops":0}},
    "spawn":{"type":"ParticleModuleSpawn","properties":{"Rate":{"Table":{"Values":[0],"Op":1,"EntryCount":1,"EntryStride":1}},"BurstList":[{"Count":1,"CountLow":-1,"Time":0.0}]}},"typedata":null,
    "modules":[{"type":"ParticleModuleLifetime","properties":{"Lifetime":{"Table":{"Values":[0.5],"Op":1,"EntryCount":1,"EntryStride":1}}}}]}]}}}
  """;
 static object Place(string name,double[] at,double farthest=0,object[]? parameters=null)=>new{name,system="/Test/Steam",location=at,rotation=new[]{0d,0,0,1},scale=new[]{1d,1,1},farthest,parameters=parameters??[],materials=Array.Empty<string>()};
 static LevelParticles Read(JsonNode list,string folder)=>LevelParticles.Read(Encoding.UTF8.GetBytes(list.ToJsonString()),folder,"Test");
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Map particles: "+name);passed.Add(name);}
  var folder=Path.Combine(Path.GetTempPath(),"mvm-level-particles-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  try
  {
   var set=Encoding.UTF8.GetBytes(Set);File.WriteAllBytes(Path.Combine(folder,"native-vfx.json"),set);File.WriteAllText(Path.Combine(folder,"manifest.json"),JsonSerializer.Serialize(new Dictionary<string,string>{["native-vfx.json"]=Convert.ToHexStringLower(SHA256.HashData(set))}));
   var list=JsonSerializer.SerializeToNode(new{schema=LevelParticles.Schema,codename="Test",placed=new[]{Place("Vent",[100,20,30]),Place("Far",[100,20,30],200),Place("Behind",[-2500,0,0]),Place("Set",[100,-20,30],500,[new{name="Size",type="PSPT_Scalar",scalar=2.0}])}})!.AsObject();
   var read=Read(list,folder);Check(read.All.Count==4&&read.Own==1&&read.All[1].Farthest==200,"a list is read as written, and what a placement sets for its own system is counted");
   IReadOnlyList<NativeVfxScene.Part> At(long time)=>NativeVfxScene.LevelParts(read,new(time,new CameraPose(-300,0,0,90,0,0,90),0,0,false,false,"level-particles-check"));
   double Middle(NativeVfxScene.Part part,int axis){var v=part.Vertices;var n=0;var sum=0d;for(var i=axis;i<v.Length;i+=12){sum+=v[i];n++;}return sum/n;}
   var seen=At(10_250);Check(seen.Count==2&&seen.Select(p=>p.Source).Order().SequenceEqual(new[]{"map / Set / /Test/Steam / Puff","map / Vent / /Test/Steam / Puff"}),"what is too far away or behind the camera is not worked out: "+string.Join(", ",seen.Select(p=>p.Source)));
   var vent=seen.Single(p=>p.Source.Contains("Vent",StringComparison.Ordinal));Check(Math.Abs(Middle(vent,0)-100)<.01&&Math.Abs(Middle(vent,1)+20)<.01&&Math.Abs(Middle(vent,2)-30)<.01,"a system stands where the map places it, in the app's axes");
   Check(At(10_750).Count==0&&At(11_250).Count==2,"it goes on in its own loop with the replay's time");
   Check(At(250).Count==2,"it already runs when the replay starts");
   var again=At(10_250);Check(again.Zip(seen).All(p=>p.First.Vertices.AsSpan().SequenceEqual(p.Second.Vertices)&&p.First.Alpha==p.Second.Alpha),"going back to a moment shows the same picture");
   var h=Math.Sqrt(.5);var turned=LevelParticles.Matrix([1,2,3],[0,0,h,h],[2,3,4]);var tip=turned.Transform(new Point3D(1,0,0));Check(Math.Abs(tip.X-1)<1e-9&&Math.Abs(tip.Y-4)<1e-9&&Math.Abs(tip.Z-3)<1e-9&&Math.Abs(turned.Determinant-24)<1e-9,"a quarter turn and a size are the game's own");
   void Refuse(string what,Action<JsonObject> change){var other=JsonNode.Parse(list.ToJsonString())!.AsObject();change(other);try{Read(other,folder);}catch(Exception e)when(LayerRows.Unreadable(e)){passed.Add("refused: "+what);return;}throw new InvalidOperationException("Map particles: accepted "+what);}
   Refuse("another map",o=>o["codename"]="Other");Refuse("a version this program does not know",o=>o["schema"]="mvm-level-particles-2");Refuse("a system that is not in the set",o=>o["placed"]![0]!["system"]="/Test/Other");Refuse("a place without a height",o=>o["placed"]![0]!["location"]=new JsonArray(1,2));
   return passed;
  }
  finally{Directory.Delete(folder,true);}
 }
}
