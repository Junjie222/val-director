using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

// Loads one staged agent pack (tools/agentkit) through the app's own readers, without opening a window:
//   AgentPack.exe <app folder> <pack folder> <new-report.json>
// The app folder must hold Valorant-Director.dll and the shared libraries (source-players, source-pov). The check passes when the
// pack's manifest is accepted, the body and first-person rigs load with geometry, and their skeletons carry the bones the shared
// animation libraries drive. It says nothing about how the agent looks in a frame.
internal static class Program
{
 const BindingFlags Any=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
 static string Sha(string path){using var s=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();}
 [STAThread]
 static int Main(string[] args)
 {
  if(args.Length!=3){Console.Error.WriteLine("Usage: AgentPack <app folder> <pack folder> <new-report.json>");return 2;}
  var app=Path.GetFullPath(args[0]);var pack=Path.GetFullPath(args[1]);var output=Path.GetFullPath(args[2]);
  if(File.Exists(output)){Console.Error.WriteLine("The report already exists; choose a new file.");return 2;}
  AssemblyLoadContext.Default.Resolving+=(context,name)=>{var file=Path.Combine(app,name.Name+".dll");return File.Exists(file)?context.LoadFromAssemblyPath(file):null;};
  try{return Run(app,pack,output);}
  catch(Exception error){File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=false,Error=(error is TargetInvocationException{InnerException:{ } inner}?inner:error).ToString()},new JsonSerializerOptions{WriteIndented=true}));Console.Error.WriteLine("FAIL: see "+output);return 1;}
 }
 // Calls a method by name with the leading arguments given; trailing optional parameters take their defaults.
 static object? Call(Type type,object? target,string name,params object[] given)
 {
  foreach(var m in type.GetMethods(Any).Where(m=>m.Name==name))
  {
   var ps=m.GetParameters();if(ps.Length<given.Length||ps.Skip(given.Length).Any(p=>!p.IsOptional))continue;
   if(!given.Select((g,i)=>ps[i].ParameterType.IsInstanceOfType(g)).All(ok=>ok))continue;
   return m.Invoke(m.IsStatic?null:target,[..given,..ps.Skip(given.Length).Select(p=>p.DefaultValue)]);
  }
  throw new MissingMethodException(type.Name,name);
 }
 [MethodImpl(MethodImplOptions.NoInlining)]
 static int Run(string app,string pack,string output)
 {
  var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(app,"Valorant-Director.dll"));
  Type T(string name)=>assembly.GetType("ValorantMvm."+name,true)!;
  var manifestPath=Path.Combine(pack,"agents-manifest.json");using var manifest=JsonDocument.Parse(File.ReadAllBytes(manifestPath));
  Call(T("ReplayPacks"),null,"ReadAgents",manifestPath);
  var body=manifest.RootElement.GetProperty("players")[0];var pov=manifest.RootElement.GetProperty("pov")[0];var code=body.GetProperty("code").GetString()!;
  string Pin(JsonElement descriptor)
  {
   var path=Path.GetFullPath(Path.Combine(pack,descriptor.GetProperty("file").GetString()!));
   if(!path.StartsWith(pack+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||Sha(path)!=descriptor.GetProperty("sha256").GetString())throw new InvalidDataException("A pinned pack file is outside the pack or differs from its hash: "+path);
   return path;
  }
  var players=T("RecordedPlayers");var playerInstance=RuntimeHelpers.GetUninitializedObject(players);
  using var clips=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(app,"source-players","clips-library.json")));
  var coreNames=clips.RootElement.GetProperty("skeleton").GetProperty("bones").EnumerateArray().Select(b=>b.GetProperty("name").GetString()!).ToArray();
  players.GetField("coreNames",Any)!.SetValue(playerInstance,coreNames);
  var share=Activator.CreateInstance(T("GltfScene").GetNestedType("TextureShare",Any)!,true)!;
  var bodyRig=Call(players,playerInstance,"ReadRig",code,Pin(body.GetProperty("rig")),Pin(body.GetProperty("appearance")),Pin(body.GetProperty("skeleton")),share)!;
  var povType=T("PovRigAnimation");var povInstance=RuntimeHelpers.GetUninitializedObject(povType);
  var imageCache=povType.GetField("imageCache",Any)!;imageCache.SetValue(povInstance,Activator.CreateInstance(imageCache.FieldType));
  var povRig=Call(povType,povInstance,"ReadRig",code,pov,pack)!;
  int Count(object target,string field)=>((Array)target.GetType().GetField(field,Any)!.GetValue(target)!).Length;
  string[] Names(object target)=>(string[])target.GetType().GetField("Names",Any)!.GetValue(target)!;
  var bodyNames=Names(bodyRig);var povNames=Names(povRig);
  using var povLibrary=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(app,"source-pov","pov-manifest.json")));
  var armsClips=povLibrary.RootElement.GetProperty("clips").EnumerateArray().Where(c=>c.GetProperty("target").GetString()=="arms").ToArray();
  var armBones=armsClips.SelectMany(c=>c.GetProperty("bones").EnumerateArray().Select(n=>n.GetString()!)).Distinct(StringComparer.Ordinal).ToArray();
  var bodyParts=Count(bodyRig,"Primitives");var povParts=Count(povRig,"Parts");
  if(bodyParts<1||povParts<1||!bodyNames.Contains("Head")||!bodyNames.Contains("Spine1")||!povNames.Contains("L_Hand")||!povNames.Contains("R_Hand"))throw new InvalidDataException("The pack loads but lacks geometry or the bones the shared animation libraries drive.");
  var proof=new{Passed=true,Code=code,AssemblySha256=Sha(Path.Combine(app,"Valorant-Director.dll")),ManifestSha256=Sha(manifestPath),
   Readers=new[]{"ReplayPacks.ReadAgents","RecordedPlayers.ReadRig","PovRigAnimation.ReadRig"},BodyParts=bodyParts,BodyJoints=Count(bodyRig,"Joints"),PovParts=povParts,PovJoints=Count(povRig,"Joints"),
   LibraryBodyBones=coreNames.Length,BodyBonesMatched=coreNames.Intersect(bodyNames,StringComparer.Ordinal).Count(),LibraryArmBones=armBones.Length,ArmBonesMatched=armBones.Intersect(povNames,StringComparer.Ordinal).Count(),ArmClips=armsClips.Length,
   Scope="The app's own readers accept the pack and load both rigs; bone names are compared with the shared animation libraries. How the agent looks, its materials in a frame and its animation are not checked."};
  File.WriteAllText(output,JsonSerializer.Serialize(proof,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(proof));return 0;
 }
}
