using System.Text.Json;
using System.Security.Cryptography;
using ValorantMvm;

// Synthetic files only. Never starts a native tool, game, renderer, or app window.
var root=Path.GetFullPath(args.Single());
if(Directory.Exists(root))throw new IOException("Use a new fixture directory.");
Directory.CreateDirectory(root);
var app=Directory.CreateDirectory(Path.Combine(root,"app")).FullName;
var checks=new List<object>();var failures=0;
void Check(string name,bool ok){checks.Add(new{name,passed=ok});if(!ok)failures++;Console.WriteLine((ok?"PASS ":"FAIL ")+name);}
async Task Refuses(string name,Func<Task> action,string message){try{await action();Check(name,false);}catch(Exception e){Check(name,e.Message.Contains(message,StringComparison.OrdinalIgnoreCase));}}
var selection=new MapPreparationSelection(Path.Combine(root,"install"),Path.Combine(root,"matching.usmap"),"/Game/Maps/Rook/Rook","Corrode");
await Refuses("Missing bundle stops before reading selected install",async()=>{using var b=await MapPreparationBundle.OpenAsync(app,selection,CancellationToken.None);},"map-tools");
var tools=Directory.CreateDirectory(Path.Combine(app,"map-tools")).FullName;
var pins=new List<object>();
string Add(string relative,string content){var path=Path.Combine(tools,relative);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,content);pins.Add(new{path=relative,sha256=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))),bytes=new FileInfo(path).Length});return path;}
var roles=MapPreparationBundle.RequiredTools.ToDictionary(x=>x,x=>"tools/"+x+(x is "export" or "census" or "builtdata" or "environment" or "scene_check" or "texture" or "atlas_check"?".exe":x=="guard"?".ps1":".py"));
foreach(var r in roles)Add(r.Value,"synthetic "+r.Key);
Add("python/python.exe","synthetic python");Add("dependencies/parser.dll","synthetic dependency");Add("renderer/renderer.dll","synthetic renderer");
var exe=Path.Combine(selection.InstallRoot,"ShooterGame","Binaries","Win64","VALORANT-Win64-Shipping.exe");Directory.CreateDirectory(Path.GetDirectoryName(exe)!);File.WriteAllText(exe,"synthetic game identity");Directory.CreateDirectory(Path.Combine(selection.InstallRoot,"ShooterGame","Content","Paks"));File.WriteAllText(selection.MappingsFile,"synthetic mappings");
string Hash(string path)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
var exeSha=Hash(exe);var mappingSha=Hash(selection.MappingsFile);
Add("qualification-check.json", "synthetic qualification evidence, no game data");
Add("qualification.json",JsonSerializer.Serialize(new { schema="mvm-map-tools-qualification-1",tool_version="fixture-1",executable_sha256=exeSha,mappings_sha256=mappingSha,replay_build="++Ares-Core+release-13.09",native_packages=new[]{selection.NativePackage},checks=new[]{"native_dependencies","mapkit_all_stages","primary_asset_identity","signed_archive_sample","layer_preserving_package","studio_inventory"}.ToDictionary(k=>k,k=>new{passed=true,receipt="qualification-check.json"})}));
void Manifest(string? mapping=null,string? tool=null)=>File.WriteAllText(Path.Combine(tools,"preparation-tools.json"),JsonSerializer.Serialize(new{schema="mvm-map-preparation-tools-1",version="fixture-1",python="python/python.exe",tools=tool is null?roles:roles.ToDictionary(r=>r.Key,r=>r.Key=="mapkit"?tool:r.Value),dependency_root="dependencies",renderer_root="renderer",files=pins,supported_inputs=new[]{new{executable_sha256=exeSha,mappings_sha256=mapping??mappingSha,replay_build="++Ares-Core+release-13.09",native_packages=new[]{selection.NativePackage},qualification_receipt="qualification.json"}}}));
Manifest();
using(var bundle=await MapPreparationBundle.OpenAsync(app,selection,CancellationToken.None)){
 Check("Exact executable and mappings pins select qualified build",bundle.ReplayBuild=="++Ares-Core+release-13.09");
 var attempt=Path.Combine(root,"attempt");var stages=MapPreparationPlan.Create(bundle,selection,attempt);
 Check("Actual mapkit and layer-preserving packager are scheduled",stages.Count==6&&stages[0].Arguments.Contains("run")&&stages[^1].Arguments.Contains(roles["package_map"])==false&&stages[^1].Arguments.Any(a=>a.EndsWith("package_map.py")));
 Check("Packager receives real compatibility evidence",stages[^1].Arguments.Contains("--compatibility-evidence"));
 Check("PrimaryAsset metadata uses guarded exporter",stages[1].Executable.EndsWith("powershell.exe",StringComparison.OrdinalIgnoreCase)&&stages[1].Arguments.Contains("-Command")&&stages[1].Arguments.Any(a=>a.Contains(bundle.Tools["guard"])));
 Check("All output paths stay in fresh attempt",stages.All(s=>s.WorkingDirectory==attempt));
 Check("Inherited executable overrides are replaced",bundle.Environment["MVM_AGENT_EXPORT"]==bundle.Tools["export"]);
}
Manifest(mapping:new string('0',64));await Refuses("Wrong mappings fail rather than infer filename",async()=>{using var b=await MapPreparationBundle.OpenAsync(app,selection,CancellationToken.None);},"qualified");
Manifest(tool:"../outside.py");await Refuses("Tool escape fails closed",async()=>{using var b=await MapPreparationBundle.OpenAsync(app,selection,CancellationToken.None);},"relative");
Manifest();File.WriteAllText(Path.Combine(tools,"extra.dll"),"unreviewed");await Refuses("Unpinned dependency fails closed",async()=>{using var b=await MapPreparationBundle.OpenAsync(app,selection,CancellationToken.None);},"unpinned");File.Delete(Path.Combine(tools,"extra.dll"));
File.AppendAllText(Path.Combine(tools,roles["mapkit"]),"changed");await Refuses("Changed worker fails closed",async()=>{using var b=await MapPreparationBundle.OpenAsync(app,selection,CancellationToken.None);},"pin");
await Refuses("Network install path refused",async()=>{using var b=await MapPreparationBundle.OpenAsync(app,selection with{InstallRoot=@"\\server\share"},CancellationToken.None);},"local");
File.WriteAllText(Path.Combine(tools,roles["mapkit"]),"synthetic mapkit");Manifest();
var previousAssets=Environment.GetEnvironmentVariable("MVM_DATA_ROOTS");
try
{
 foreach(var output in new[]{".map-preparation","packs/maps"})foreach(var shape in new[]{"equal","parent","child"})
 {
  var work=Path.Combine(root,"protected-"+output.Replace('/','-')+"-"+shape);var destination=Path.Combine(work,output);Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",shape=="equal"?destination:shape=="parent"?work:Path.Combine(destination,"empty-assets"));
  var guarded=new MapPreparationService(new(){AppRoot=app,WorkspaceRoot=work,GameRunning=()=>false,ResourceGate=()=>new(true),ValidateInventoryAsync=(_,_,_,_)=>Task.CompletedTask});
  var result=await guarded.RunAsync(selection,p=>{if(p.State=="preparing")throw new InvalidOperationException("Fixture stops before any tool launch");},CancellationToken.None);
  Check("Map refuses protected "+output+" "+shape+" before attempts",!result.Completed&&result.DetailsDirectory is null&&result.Message.Contains("overlap",StringComparison.OrdinalIgnoreCase)&&!Directory.Exists(Path.Combine(work,".map-preparation"))&&!Directory.Exists(Path.Combine(work,"packs")));
 }
}
finally{Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",previousAssets);}
var runtimeWork=Directory.CreateDirectory(Path.Combine(root,"protected-python","Python312")).FullName;var runtimeFile=Path.Combine(runtimeWork,"python.exe");File.WriteAllText(runtimeFile,"controlled runtime input");var replayTools=Directory.CreateDirectory(Path.Combine(app,"replay-tools")).FullName;File.WriteAllText(Path.Combine(replayTools,"preparation-tools.json"),JsonSerializer.Serialize(new{schema="mvm-replay-preparation-tools-1",python=new{path=runtimeFile,sha256=Hash(runtimeFile)}}));
var runtimeGuard=new MapPreparationService(new(){AppRoot=app,WorkspaceRoot=runtimeWork,GameRunning=()=>false,ResourceGate=()=>new(true),ValidateInventoryAsync=(_,_,_,_)=>Task.CompletedTask});var runtimeRefusal=await runtimeGuard.RunAsync(selection,p=>{if(p.State=="preparing")throw new InvalidOperationException("Fixture stops before any tool launch");},CancellationToken.None);Check("Map preflight excludes declared external Python before attempts",!runtimeRefusal.Completed&&runtimeRefusal.DetailsDirectory is null&&runtimeRefusal.Message.Contains("overlap",StringComparison.OrdinalIgnoreCase)&&!Directory.Exists(Path.Combine(runtimeWork,".map-preparation"))&&!Directory.Exists(Path.Combine(runtimeWork,"packs")));
var start=new System.Diagnostics.ProcessStartInfo();start.Environment["MVM_AGENT_EXPORT"]="untrusted.exe";start.Environment["PYTHONPATH"]="untrusted";start.Environment["DOTNET_STARTUP_HOOKS"]="untrusted.dll";
MapPreparationProcess.Sanitize(start);
Check("Child environment strips executable and runtime injection",!start.Environment.ContainsKey("MVM_AGENT_EXPORT")&&!start.Environment.ContainsKey("PYTHONPATH")&&!start.Environment.ContainsKey("DOTNET_STARTUP_HOOKS"));
var service=new MapPreparationService(new(){AppRoot=app,GameRunning=()=>true,ResourceGate=()=>new(true),ValidateInventoryAsync=(_,_,_,_)=>throw new Exception("A guarded run must never reach publication.")});
var refused=await service.RunAsync(selection,_=>{},CancellationToken.None);
Check("Running game refuses before any attempt or process",!refused.Completed&&refused.DetailsDirectory is null&&refused.Message.Contains("VALORANT is running"));
using(var cancelled=new CancellationTokenSource()){
 cancelled.Cancel();var result=await service.RunAsync(selection,_=>{},cancelled.Token);
 Check("Early cancellation does not escape or start a process",!result.Completed&&result.DetailsDirectory is null&&result.Message.Contains("cancelled"));
}
Check("Native metadata job only requests the exact PrimaryAsset",MapPreparationPlan.MetadataJob(selection).Contains("ShooterGame/Content/Maps/Rook/Rook_PrimaryAsset.uasset"));
var publish=typeof(MapPreparationPublication).GetMethod("Publish",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);
Check("Map publication has an installation-independent owned output boundary",publish is not null);
if(publish is not null)
{
 var workspace=Path.Combine(root,"workspace");var attempt=Path.Combine(workspace,".map-preparation",new string('a',32));var staged=MapPreparationPlan.PackDirectory(attempt);Directory.CreateDirectory(staged);File.WriteAllText(Path.Combine(staged,"map-manifest.json"),"synthetic validated map");
 var outside=Path.Combine(root,"external-map");Directory.CreateDirectory(outside);File.WriteAllText(Path.Combine(outside,"owner.txt"),"preserve");
 var refusedMove=false;try{publish.Invoke(null,new object[]{app,workspace,attempt,outside});}catch(System.Reflection.TargetInvocationException e)when(e.InnerException is InvalidDataException){refusedMove=true;}
 Check("Map publication refuses an external staged folder before writes",refusedMove&&File.Exists(Path.Combine(outside,"owner.txt"))&&!Directory.Exists(Path.Combine(workspace,"packs")));
 var externalBefore=Environment.GetEnvironmentVariable("MVM_DATA_ROOTS");Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",Path.Combine(workspace,"packs","maps","empty-assets"));
 try{var protectedMove=false;try{publish.Invoke(null,new object[]{app,workspace,attempt,staged});}catch(System.Reflection.TargetInvocationException e)when(e.InnerException is InvalidDataException){protectedMove=true;}Check("Publication independently refuses protected map destination before rename",protectedMove&&Directory.Exists(staged)&&!Directory.Exists(Path.Combine(workspace,"packs")));}
 finally{Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",externalBefore);}
 if(Directory.Exists(staged))
 {
  var destination=(string)publish.Invoke(null,new object[]{app,workspace,attempt,staged})!;
  Check("Generated map is atomically published under writable workspace",destination==Path.Combine(workspace,"packs","maps","generated-"+new string('a',32),"map-manifest.json")&&File.ReadAllText(destination)=="synthetic validated map"&&!Directory.Exists(staged)&&!Directory.Exists(Path.Combine(app,"packs")));
 }
}
File.WriteAllText(Path.Combine(root,"checks.json"),JsonSerializer.Serialize(checks,new JsonSerializerOptions{WriteIndented=true}));
return failures==0?0:1;

