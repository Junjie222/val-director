using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

if(args.Length!=2)throw new ArgumentException("Production assembly and isolated replay manifest required.");
var assemblyPath=Path.GetFullPath(args[0]);var packPath=Path.GetFullPath(args[1]);var folder=Path.GetDirectoryName(packPath)!;
var asm=Assembly.LoadFrom(assemblyPath);var flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
using var manifest=JsonDocument.Parse(File.ReadAllBytes(packPath));var root=manifest.RootElement;var layers=root.GetProperty("layers");
var matchFile=Path.Combine(folder,layers.GetProperty("match").GetProperty("match-data.json").GetProperty("file").GetString()!);
using var match=JsonDocument.Parse(File.ReadAllBytes(matchFile));
var packType=asm.GetType("ValorantMvm.ReplayPack",true)!;var pack=Activator.CreateInstance(packType,true)!;
void Set(string name,object value)=>packType.GetProperty(name,flags)!.SetValue(pack,value);
Set("DurationMs",root.GetProperty("duration_ms").GetInt64());Set("ReplaySha256",root.GetProperty("replay_sha256").GetString()!);Set("MatchDirectory",Path.GetDirectoryName(matchFile)!);
Set("MatchDataSha256",layers.GetProperty("match").GetProperty("match-data.json").GetProperty("sha256").GetString()!);
object Layer(string name){var d=layers.GetProperty(name);return Activator.CreateInstance(asm.GetType("ValorantMvm.PackLayer",true)!,flags,null,[Path.Combine(folder,d.GetProperty("file").GetString()!),d.GetProperty("sha256").GetString()!,d.GetProperty("counts").Clone()],null)!;}
var roster=match.RootElement.GetProperty("players").EnumerateArray().Select(p=>p.GetProperty("character_guid").GetInt32()).ToArray();
var movementType=asm.GetType("ValorantMvm.RecordedMovementState",true)!;
var movementLoad=movementType.GetMethods(flags).Single(m=>m.Name=="Load"&&m.GetParameters().Length==3);
var movement=movementLoad.Invoke(null,[Layer("movement_state"),pack,roster])!;
var movementFile=Path.Combine(folder,layers.GetProperty("movement_state").GetProperty("file").GetString()!);
using var modes=JsonDocument.Parse(File.ReadAllBytes(movementFile));var owner=new Dictionary<int,int>();
foreach(var p in modes.RootElement.GetProperty("players").EnumerateArray())foreach(var g in p.GetProperty("actor_generations").EnumerateArray())owner.Add(g.GetProperty("character_guid").GetInt32(),p.GetProperty("index").GetInt32());
var modeRows=0;foreach(var row in modes.RootElement.GetProperty("raw_fields").EnumerateArray()){var actor=row.GetProperty("actor").GetInt32();var o=movementType.GetMethod("At",flags)!.Invoke(movement,[owner[actor],row.GetProperty("time_ms").GetInt64()])!;if((int)o.GetType().GetProperty("RawMode")!.GetValue(o)! !=row.GetProperty("mode_raw").GetInt32())throw new Exception("Movement observation mismatch");modeRows++;}
var weaponType=asm.GetType("ValorantMvm.RecordedWeaponState",true)!;var weaponLoad=weaponType.GetMethods(flags).Single(m=>m.Name=="Load"&&m.GetParameters().Length==3);
var weapons=weaponLoad.Invoke(null,[Layer("weapon_state"),pack,null])!;
var weaponFile=Path.Combine(folder,layers.GetProperty("weapon_state").GetProperty("file").GetString()!);using var weaponData=JsonDocument.Parse(File.ReadAllBytes(weaponFile));
var mainCount=0;var reloadCount=0;foreach(var w in weaponData.RootElement.GetProperty("weapons").EnumerateArray()){
 var actor=w.GetProperty("actor_guid").GetInt32();foreach(var state in w.GetProperty("main_states").EnumerateArray()){
  var sample=weaponType.GetMethod("AtWeapon",flags)!.Invoke(weapons,[actor,state.GetProperty("start_ms").GetInt64()])!;var native=sample.GetType().GetProperty("MainState")!.GetValue(sample)!;
  if((int)native.GetType().GetProperty("StateGuid")!.GetValue(native)! !=state.GetProperty("state_guid").GetInt32())throw new Exception("Native state lookup mismatch");mainCount++;
 }
 foreach(var reload in w.GetProperty("reloads").EnumerateArray()){
  var sample=weaponType.GetMethod("AtWeapon",flags)!.Invoke(weapons,[actor,reload.GetProperty("start_ms").GetInt64()])!;
  if(sample.GetType().GetProperty("Reload")!.GetValue(sample)==null)throw new Exception("Reload lookup absent");reloadCount++;
 }
}
Console.WriteLine(JsonSerializer.Serialize(new{status="passed",assembly_sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assemblyPath))).ToLowerInvariant(),movement_observations=modeRows,native_main_states=mainCount,reload_windows=reloadCount,native_packing_validated=false,visual_acceptance=false}));
