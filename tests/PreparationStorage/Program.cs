using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
var appDll=Path.GetFullPath(args[0]);System.Runtime.Loader.AssemblyLoadContext.Default.Resolving+=(_,name)=>{var path=Path.Combine(Path.GetDirectoryName(appDll)!,name.Name+".dll");return File.Exists(path)?Assembly.LoadFrom(path):null;};
var assembly=Assembly.LoadFrom(appDll);var root=Path.GetFullPath(args[1]);var python=Path.GetFullPath(args[2]);Directory.CreateDirectory(root);
var checks=new List<object>();var failures=0;
void Check(string name,bool pass){checks.Add(new{name,pass});Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)failures++;}
object? Call(Type type,string name,params object?[] values)=>type.GetMethod(name,All)!.Invoke(null,values);
var storage=assembly.GetType("ValorantMvm.PreparationStorage");
Check("Preparation storage separates writable workspace from installation",storage is not null);
if(storage is null)return 1;
var app=Path.Combine(root,"installation");var workspace=Path.Combine(root,"workspace");Directory.CreateDirectory(app);
string Resolve(string? configured,string? local=null)=>(string)Call(storage,"ResolveRoot",app,configured,local)!;
Check("Default workspace uses injected LocalApplicationData",Resolve(null,Path.Combine(root,"profile"))==Path.Combine(root,"profile","VALORANT Movie Maker","workspace"));
void Refuses(string name,Action action){var refused=false;try{action();}catch(TargetInvocationException e)when(e.InnerException is IOException or InvalidDataException or ArgumentException){refused=true;}Check(name,refused);}
Refuses("Relative workspace is refused",()=>Resolve("relative"));Refuses("Volume workspace is refused",()=>Resolve(Path.GetPathRoot(root)));
Refuses("Installation cannot be workspace",()=>Resolve(app));Refuses("Installation descendants cannot be workspace",()=>Resolve(Path.Combine(app,"outputs")));Refuses("Installation ancestors cannot be workspace",()=>Resolve(root));
var tools=Path.Combine(app,"replay-tools");Directory.CreateDirectory(tools);
var script=Path.Combine(tools,"worker.py");File.WriteAllText(script,"""
import argparse,hashlib,json,pathlib,shutil
p=argparse.ArgumentParser()
for n in ('request','status','result'): p.add_argument('--'+n)
a=p.parse_args();r=json.loads(pathlib.Path(a.request).read_text());log=pathlib.Path(r['attempt_root'])/'proof.log';log.write_text('pinned worker ran')
dest=pathlib.Path(r['publish_root'])/r['source_sha256'];dest.mkdir(parents=True,exist_ok=True)
replay=dest/'replay.vrf';shutil.copyfile(r['source_file'],replay)
map_pin=r['inventory']['maps'][0]
pack=dict(schema='mvm-replay-pack-1',source_sha256=r['source_sha256'],replay_sha256=r['source_sha256'],source_bytes=r['source_bytes'],replay_bytes=r['source_bytes'],tool_version=r['tool_version'],parser_completed=True,parser_diagnostics=0,build='++Ares-Core+release-13.08',map=dict(codename='Pitt',package='/Game/Maps/Pitt/Pitt'),replay=dict(file='replay.vrf',sha256=r['source_sha256'],bytes=r['source_bytes']),preparation=dict(schema='mvm-replay-preparation-receipt-1',map_inventory=map_pin),counts=dict(players=10,rounds=1,track_samples=20),files=[dict(path='replay.vrf',sha256=r['source_sha256'],bytes=r['source_bytes'])])
manifest=dest/'replay-manifest.json';manifest.write_text(json.dumps(pack))
pathlib.Path(a.result).write_text(json.dumps(dict(schema='mvm-replay-preparation-result-1',status='ready',source_sha256=r['source_sha256'],source_bytes=r['source_bytes'],tool_version=r['tool_version'],parser_completed=True,parser_diagnostics=0,published_manifest_path=str(manifest),published_manifest_sha256=hashlib.sha256(manifest.read_bytes()).hexdigest(),log_paths=[str(log)],message='fixture worker completed')))
""");
string Hash(string p)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(p)));
var manifest=Path.Combine(tools,"preparation-tools.json");File.WriteAllText(manifest,JsonSerializer.Serialize(new{schema="mvm-replay-preparation-tools-1",version="fixture-1",python=new{path=python,sha256=Hash(python)},worker=new{path="worker.py",sha256=Hash(script)},files=new[]{new{path="worker.py",sha256=Hash(script)}}}));
var sourceFolder=Path.Combine(root,"demos");Directory.CreateDirectory(sourceFolder);var source=Path.Combine(sourceFolder,"fixture.vrf");File.WriteAllText(source,"fixture replay identity");
var external=Path.Combine(root,"external-packs");Directory.CreateDirectory(external);var mapManifest=Path.Combine(external,"map-manifest.json");File.WriteAllText(mapManifest,"{}");
var jsonOptions=(JsonSerializerOptions)assembly.GetType("ValorantMvm.ReplayPreparationJson",true)!.GetField("Options",All)!.GetValue(null)!;
var inventoryType=assembly.GetType("ValorantMvm.ReplayPreparationInventory",true)!;
var inventory=JsonSerializer.Deserialize(JsonSerializer.Serialize(new{maps=new[]{new{codename="Pitt",manifest_path=mapManifest,manifest_sha256=Hash(mapManifest),native_package="/Game/Maps/Pitt/Pitt",replay_builds=new[]{"++Ares-Core+release-13.08"}}},agents=Array.Empty<object>()}),inventoryType,jsonOptions)!;
var inventoryProviderType=assembly.GetType("ValorantMvm.AutomaticReplayInventory",true)!;var mapClass=assembly.GetType("ValorantMvm.MapPack",true)!;var builtInLayers=(JsonElement)Call(mapClass,"PittLayers")!;
void SeedReferencedFiles(JsonElement value){if(value.ValueKind==JsonValueKind.Object){if(value.TryGetProperty("file",out var file)){var path=Path.Combine(app,file.GetString()!);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,"synthetic inventory existence fixture; not matching real game assets");}foreach(var property in value.EnumerateObject())SeedReferencedFiles(property.Value);}else if(value.ValueKind==JsonValueKind.Array)foreach(var item in value.EnumerateArray())SeedReferencedFiles(item);}
SeedReferencedFiles(builtInLayers);Directory.CreateDirectory(Path.Combine(app,"playback-data"));File.WriteAllText(Path.Combine(app,"playback-data","B Site Replay Slice.glb"),"synthetic scene existence fixture");
var optionType=assembly.GetType("ValorantMvm.ReplayPreparationOptions",true)!;
object Options(string work){var options=Activator.CreateInstance(optionType,true)!;foreach(var (key,value) in new (string,object)[]{("AppRoot",app),("WorkspaceRoot",work),("SourceFolder",sourceFolder),("CacheRoot",Path.Combine(work,"prepared-replays")),("BundleManifestPath",manifest),("StableFor",TimeSpan.Zero)})optionType.GetProperty(key,All)!.SetValue(options,value);optionType.GetProperty("InventoryProvider",All)!.SetValue(options,typeof(Factory).GetMethod("Provider")!.MakeGenericMethod(inventoryType).Invoke(null,new[]{inventory}));return options;}
var serviceType=assembly.GetType("ValorantMvm.ReplayPreparationService",true)!;
var identity=Environment.UserDomainName+"\\"+Environment.UserName;
int Run(string exe,params string[] arguments){var start=new System.Diagnostics.ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var a in arguments)start.ArgumentList.Add(a);using var process=System.Diagnostics.Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();if(!process.WaitForExit(15000)){process.Kill(true);throw new TimeoutException(exe);}if(process.ExitCode!=0)Console.WriteLine(stdout.Result+stderr.Result);return process.ExitCode;}
var denied=Run("icacls.exe",app,"/deny",identity+":(OI)(CI)(WD,AD)")==0;
try
{
 var blocked=false;try{File.WriteAllText(Path.Combine(app,"must-not-write.txt"),"no");}catch(UnauthorizedAccessException){blocked=true;}Check("Installation is actually denied file creation",denied&&blocked);
 var temporaryOverride=Environment.GetEnvironmentVariable("MVM_WORKSPACE_ROOT");Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",workspace);
 try
 {
  var mapList=(System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(assembly.GetType("ValorantMvm.ReplayPreparationMap",true)!))!;
  Call(inventoryProviderType,"AddPitt",app,mapList,new Dictionary<string,string>(),new Func<string,string,string,bool>((_,_,_)=>true));
  var actualReceipt=(string)Call(storage,"PittReceiptPath",app)!;var entry=mapList.Cast<object>().Single();using var receipt=JsonDocument.Parse(File.ReadAllBytes(actualReceipt));
  Check("Actual legacy inventory synthesis writes only to writable compatibility storage",File.Exists(actualReceipt)&&!File.Exists(Path.Combine(app,".automatic-replay-pitt-map.json"))&&(string)entry.GetType().GetProperty("AssetRoot")!.GetValue(entry)! == app);
  Check("Actual compatibility receipt retains original relative references and pins",receipt.RootElement.GetProperty("scene").GetProperty("file").GetString()=="playback-data/B Site Replay Slice.glb"&&JsonSerializer.Serialize(receipt.RootElement.GetProperty("layers"))==JsonSerializer.Serialize(builtInLayers)&&(string)entry.GetType().GetProperty("ManifestSha256")!.GetValue(entry)! == Hash(actualReceipt));
 }
 finally{Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",temporaryOverride);}
 using var service=(IDisposable)Activator.CreateInstance(serviceType,All,null,new object?[]{Options(workspace),null},null)!;
 serviceType.GetMethod("Enqueue",All)!.Invoke(service,new object[]{source});
 for(var i=0;i<100;i++){await (Task)serviceType.GetMethod("RefreshAsync",All)!.Invoke(service,null)!;await Task.Delay(50);if(Directory.EnumerateFiles(workspace,"cleanup-result.json",SearchOption.AllDirectories).Any())break;}
 var proof=Directory.EnumerateFiles(workspace,"proof.log",SearchOption.AllDirectories).SingleOrDefault();
 Check("Pinned installed Python worker runs with all output in separate workspace",proof is not null&&File.ReadAllText(proof)=="pinned worker ran"&&!Directory.Exists(Path.Combine(app,"prepared-replays")));
 Check("Actual C# validation accepts publication and seals Ready receipt in workspace",Directory.EnumerateFiles(Path.Combine(workspace,"prepared-replays","records"),"*.json").Any());
 if(proof is not null){using var request=JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(proof)!,"request.json")));Check("C# passes distinct installation and workspace to Python",request.RootElement.GetProperty("app_root").GetString()==app&&request.RootElement.GetProperty("workspace_root").GetString()==workspace);}
 Refuses("Service rejects installation output before writes",()=>Activator.CreateInstance(serviceType,All,null,new object?[]{Options(app),null},null));
}
finally{if(Run("icacls.exe",app,"/remove:d",identity)!=0)throw new IOException("Could not restore controlled fixture ACL");}
// Regression fixtures exercise Create itself: only built-in lightmap verification is injected.
// Every other manifest/reference uses genuine SHA-256 pins of these controlled files.
var fixWorkBefore=Environment.GetEnvironmentVariable("MVM_WORKSPACE_ROOT");var fixAssetsBefore=Environment.GetEnvironmentVariable("MVM_DATA_ROOTS");
var legacyReceipt=Path.Combine(app,".automatic-replay-pitt-map.json");File.Copy(Path.Combine(workspace,"compatibility",".automatic-replay-pitt-map.json"),legacyReceipt);
var legacyReceiptBytes=File.ReadAllBytes(legacyReceipt);
void SeedInventory(string packRoot,string code)
{
 Directory.CreateDirectory(packRoot);var asset=Path.Combine(packRoot,"asset.bin");File.WriteAllText(asset,"controlled "+code);var pin=new{file="asset.bin",sha256=Hash(asset)};var package="/Game/Maps/"+code+"/"+code;var builds=new[]{"++Ares-Core+release-13.08"};
 var proof=Path.Combine(packRoot,"proof.json");File.WriteAllText(proof,JsonSerializer.Serialize(new{schema="mvm-map-compatibility-evidence-1",codename=code,native_package=package,replay_builds=builds,kind="source_native_metadata",native_property_proof="controlled proof",property_chain=new[]{new{source=pin,json_pointer="/identity",value=code}}}));
 File.WriteAllText(Path.Combine(packRoot,"map-manifest.json"),JsonSerializer.Serialize(new{schema="mvm-map-pack-1",codename=code,placeholder=false,scene=pin,layers=new{volume=pin},native_compatibility=new{native_package=package,replay_builds=builds,basis="controlled fixture",evidence=new{file="proof.json",sha256=Hash(proof)}}}));
 File.WriteAllText(Path.Combine(packRoot,"agents-manifest.json"),JsonSerializer.Serialize(new{schema="mvm-agent-pack-1",players=new[]{new{code,rig=pin,appearance=pin,skeleton=pin}},pov=Array.Empty<object>()}));
}
SeedInventory(Path.Combine(app,"packs","fixture"),"InstalledFixture");SeedInventory(Path.Combine(external,"fixture"),"ExternalFixture");
object? CreateInventory(){try{return Call(inventoryProviderType,"Create",app,new Func<string,string,string,bool>((path,pin,scenePin)=>path==Path.GetFullPath(Path.Combine(app,builtInLayers.GetProperty("lightmaps").GetProperty("file").GetString()!))&&pin.Length==64&&scenePin.Length==64));}catch(TargetInvocationException e)when(e.InnerException is IOException or UnauthorizedAccessException or InvalidDataException){return null;}}
bool Has(object? value,string property,string field,string expected)=>value is not null&&((System.Collections.IEnumerable)value.GetType().GetProperty(property)!.GetValue(value)!).Cast<object>().Any(entry=>Equals(entry.GetType().GetProperty(field)!.GetValue(entry),expected));
try
{
 Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",external);
 foreach(var shape in new[]{"workspace-file","blocked-compatibility"})
 {
  var unusable=Path.Combine(root,shape);if(shape=="workspace-file")File.WriteAllText(unusable,"owner");else{Directory.CreateDirectory(unusable);File.WriteAllText(Path.Combine(unusable,"compatibility"),"owner");}
  Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",unusable);var found=CreateInventory();
  Check("Create preserves installed/external maps and agents with "+shape,Has(found,"Maps","Codename","InstalledFixture")&&Has(found,"Maps","Codename","ExternalFixture")&&Has(found,"Agents","ManifestPath",Path.Combine(external,"fixture","agents-manifest.json"))&&Has(found,"Agents","ManifestPath",Path.Combine(app,"packs","fixture","agents-manifest.json")));
  Check("Create falls back to exact unchanged legacy receipt with "+shape,Has(found,"Maps","ManifestPath",legacyReceipt)&&File.ReadAllBytes(legacyReceipt).SequenceEqual(legacyReceiptBytes));
 }
 File.WriteAllText(legacyReceipt,"invalid legacy receipt");var noFallback=CreateInventory();Check("Create omits only optional Pitt when legacy receipt is invalid",noFallback is not null&&!Has(noFallback,"Maps","Codename","Pitt")&&Has(noFallback,"Maps","Codename","ExternalFixture"));File.WriteAllBytes(legacyReceipt,legacyReceiptBytes);
 var defaultInventory=Call(inventoryProviderType,"Create",app,null);Check("Injected lightmap results never populate the default inventory cache",!Has(defaultInventory,"Maps","Codename","Pitt")&&Has(defaultInventory,"Maps","Codename","ExternalFixture"));
 foreach(var shape in new[]{"equal","parent","child"})
 {
  var work=Path.Combine(root,"protected-"+shape);var target=Path.Combine(work,"prepared-replays");var assetRoot=shape=="equal"?target:shape=="parent"?work:Path.Combine(target,"unknown-assets");Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",assetRoot);Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",work);
  Refuses("Service preflights empty explicit external root "+shape,()=>Activator.CreateInstance(serviceType,All,null,new object?[]{Options(work),null},null));Check("Service refusal creates no cache directories "+shape,!Directory.Exists(target));
  foreach(var output in new[]{"compatibility",".map-preparation","packs/maps"})
  {var outputPath=Path.Combine(work,output);Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",shape=="equal"?outputPath:shape=="parent"?work:Path.Combine(outputPath,"unknown-assets"));Refuses("Output excludes explicit root "+shape+" "+output,()=>Call(storage,"EnsureDirectory",work,outputPath));Check("Protected output remains absent "+shape+" "+output,!Directory.Exists(outputPath));}
  Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",work);var found=CreateInventory();Check("Create does not synthesize receipt inside explicitly protected workspace "+shape,found is not null&&Has(found,"Maps","ManifestPath",legacyReceipt)&&!Directory.Exists(Path.Combine(work,"compatibility")));
 }
 var safe=Path.Combine(root,"safe-with-generated-input");Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",Path.Combine(safe,"packs"));Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",safe);SeedInventory(Path.Combine(safe,"packs","maps","existing"),"GeneratedFixture");var generatedInventory=CreateInventory();Check("Create retains generated workspace packs as read-only inputs",Has(generatedInventory,"Maps","Codename","GeneratedFixture"));using(var safeService=(IDisposable)Activator.CreateInstance(serviceType,All,null,new object?[]{Options(safe),null},null)!)Check("Generated workspace inputs allow disjoint replay cache",Directory.Exists(Path.Combine(safe,"prepared-replays","records")));Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",null);
 var fakePython=Path.Combine(root,"python-overlap","Python312","python.exe");var pythonWork=Path.GetDirectoryName(fakePython)!;var originalTools=File.ReadAllBytes(manifest);using(var doc=JsonDocument.Parse(originalTools)){var data=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(originalTools)!;data["python"]=JsonSerializer.SerializeToElement(new{path=fakePython,sha256=new string('0',64)});File.WriteAllText(manifest,JsonSerializer.Serialize(data));}
 try{Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",pythonWork);var found=CreateInventory();Check("Create excludes pinned external Python from compatibility writes",Has(found,"Maps","ManifestPath",legacyReceipt)&&!Directory.Exists(Path.Combine(pythonWork,"compatibility")));var configured=Options(pythonWork);optionType.GetProperty("InstalledPythonPath",All)!.SetValue(configured,fakePython);Refuses("Replay constructor excludes external pinned Python before cache creation",()=>Activator.CreateInstance(serviceType,All,null,new object?[]{configured,null},null));Check("External Python refusal creates no cache",!Directory.Exists(Path.Combine(pythonWork,"prepared-replays")));}finally{File.WriteAllBytes(manifest,originalTools);}
}
finally{Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",fixWorkBefore);Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",fixAssetsBefore);}
var recovery=assembly.GetType("ValorantMvm.ReplayPreparationRecovery",true)!;var sha=Hash(source);var cache=Path.Combine(workspace,"prepared-replays");
var recoveredTask=(Task)Call(recovery,"FindCachedSourceAsync",cache,cache,sha,CancellationToken.None)!;await recoveredTask;var recovered=recoveredTask.GetType().GetProperty("Result")!.GetValue(recoveredTask)!;
Check("Reopen recovery verifies exact SHA in the writable cache",(string)recovered.GetType().GetProperty("SourcePath")!.GetValue(recovered)! == Path.Combine(cache,"packs",sha,"replay.vrf"));
var legacyCache=Path.Combine(app,"prepared-replays");var legacyPack=Path.Combine(legacyCache,"packs",sha);Directory.CreateDirectory(legacyPack);File.Copy(source,Path.Combine(legacyPack,"replay.vrf"));File.WriteAllText(Path.Combine(legacyPack,"replay-manifest.json"),"damaged legacy manifest");var legacyBefore=File.ReadAllBytes(Path.Combine(legacyPack,"replay-manifest.json"));
var legacyTask=(Task)Call(recovery,"FindCachedSourceAsync",legacyCache,legacyCache,sha,CancellationToken.None)!;await legacyTask;
Check("Legacy installed cache remains an unchanged exact-SHA recovery input",legacyTask.GetType().GetProperty("Result")!.GetValue(legacyTask) is not null&&File.ReadAllBytes(Path.Combine(legacyPack,"replay-manifest.json")).SequenceEqual(legacyBefore));
var overrideBefore=Environment.GetEnvironmentVariable("MVM_WORKSPACE_ROOT");var assetsBefore=Environment.GetEnvironmentVariable("MVM_DATA_ROOTS");
Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",workspace);Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",external);
try
{
 Directory.CreateDirectory(Path.Combine(app,"packs"));Directory.CreateDirectory(Path.Combine(workspace,"packs","maps"));var packs=assembly.GetType("ValorantMvm.ReplayPacks",true)!;var roots=((IEnumerable<string>)Call(packs,"AssetRoots",app)!).ToArray();Check("Inventory retains installed external and writable packs without developer marker",roots.Contains(Path.Combine(app,"packs"))&&roots.Contains(external)&&roots.Contains(Path.Combine(workspace,"packs"))&&!File.Exists(Path.Combine(app,"AGENTS.md")));
 var agentFile=Path.Combine(external,"agents-manifest.json");File.WriteAllText(agentFile,"{}");var inventoryProvider=assembly.GetType("ValorantMvm.AutomaticReplayInventory",true)!;Check("Preparation inventory discovers explicit external roots outside developer ancestors",((string[])Call(inventoryProvider,"AgentManifests",app)!).Contains(agentFile));
 var generated=Path.Combine(workspace,"packs","maps","generated-fixture");Directory.CreateDirectory(generated);File.WriteAllText(Path.Combine(generated,"scene.glb"),"synthetic scene");var generatedManifest=Path.Combine(generated,"map-manifest.json");File.WriteAllText(generatedManifest,JsonSerializer.Serialize(new{schema="mvm-map-pack-1",codename="StorageFixture",name="Storage fixture",placeholder=false,scene=new{file="scene.glb",sha256=Hash(Path.Combine(generated,"scene.glb"))}}));
 var active=packs.GetProperty("Active",All)!.GetValue(null);var findMap=packs.GetMethods(All).Single(m=>m.Name=="MapFor"&&m.GetParameters()[0].ParameterType==typeof(string));var foundMap=findMap.Invoke(null,new object[]{"StorageFixture"});Check("Normal map discovery includes writable generated packs",foundMap is not null&&Path.GetFullPath((string)foundMap.GetType().GetProperty("ManifestPath",All)!.GetValue(foundMap)!)==generatedManifest);Check("Inventory discovery preserves the original active project selection",ReferenceEquals(active,packs.GetProperty("Active",All)!.GetValue(null)));
 var pitt=packs.GetProperty("Pitt",All)!.GetValue(null)!;var builtInScene=(string)pitt.GetType().GetProperty("ScenePath",All)!.GetValue(pitt)!;var builtInPin=(string)pitt.GetType().GetProperty("SceneSha256",All)!.GetValue(pitt)!;
 var receiptBytes=JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-map-pack-1",codename="Pitt",name="Pearl",placeholder=false,scene=new{file="playback-data/B Site Replay Slice.glb",sha256=builtInPin}});
 var oldReceipt=Path.Combine(AppContext.BaseDirectory,".automatic-replay-pitt-map.json");var newReceipt=(string)Call(storage,"PittReceiptPath",AppContext.BaseDirectory)!;Directory.CreateDirectory(Path.GetDirectoryName(newReceipt)!);File.WriteAllBytes(oldReceipt,receiptBytes);File.WriteAllBytes(newReceipt,receiptBytes);
 var receiptSha=Hash(oldReceipt);var replayType=assembly.GetType("ValorantMvm.ReplayPack",true)!;var mapPinType=assembly.GetType("ValorantMvm.PreparedMapPin",true)!;var boundReplay=Activator.CreateInstance(replayType,true)!;replayType.GetProperty("MapCodename",All)!.SetValue(boundReplay,"Pitt");replayType.GetProperty("Build",All)!.SetValue(boundReplay,"++Ares-Core+release-13.08");var forReplay=packs.GetMethods(All).Single(m=>m.Name=="MapFor"&&m.GetParameters()[0].ParameterType==replayType);
 foreach(var location in new[]{oldReceipt,newReceipt}){replayType.GetProperty("MapPin",All)!.SetValue(boundReplay,Activator.CreateInstance(mapPinType,All,null,new object?[]{"/Game/Maps/Pitt/Pitt",receiptSha,location},null));var bound=forReplay.Invoke(null,new[]{boundReplay});Check("Saved compatibility binding keeps original installed scene: "+Path.GetFileName(Path.GetDirectoryName(location)),bound is not null&&(string)bound.GetType().GetProperty("ScenePath",All)!.GetValue(bound)! == builtInScene);}
 Check("Relocated compatibility receipt preserves exact legacy bytes and hash",File.ReadAllBytes(oldReceipt).SequenceEqual(receiptBytes)&&File.ReadAllBytes(newReceipt).SequenceEqual(receiptBytes)&&Hash(newReceipt)==receiptSha);
 File.WriteAllText(newReceipt,"corrupt relocated receipt");Call(packs,"RediscoverInventory");replayType.GetProperty("MapPin",All)!.SetValue(boundReplay,Activator.CreateInstance(mapPinType,All,null,new object?[]{"/Game/Maps/Pitt/Pitt",receiptSha,oldReceipt},null));Check("Corrupt relocated receipt cannot hide valid original saved binding",forReplay.Invoke(null,new[]{boundReplay}) is not null);
 replayType.GetProperty("MapPin",All)!.SetValue(boundReplay,Activator.CreateInstance(mapPinType,All,null,new object?[]{"/Game/Maps/Pitt/Pitt",receiptSha,newReceipt},null));Check("Explicit relocated binding cannot silently borrow legacy receipt validation",forReplay.Invoke(null,new[]{boundReplay}) is null);
 File.WriteAllBytes(newReceipt,receiptBytes);using(var revised=JsonDocument.Parse(receiptBytes)){var value=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(receiptBytes)!;value["note"]=JsonSerializer.SerializeToElement("preserved legacy receipt provenance");File.WriteAllText(oldReceipt,JsonSerializer.Serialize(value));}Call(packs,"RediscoverInventory");replayType.GetProperty("MapPin",All)!.SetValue(boundReplay,Activator.CreateInstance(mapPinType,All,null,new object?[]{"/Game/Maps/Pitt/Pitt",Hash(oldReceipt),oldReceipt},null));Check("Distinct valid legacy receipt retains its own location and manifest pin",forReplay.Invoke(null,new[]{boundReplay}) is not null);File.WriteAllBytes(oldReceipt,receiptBytes);
 Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT","relative-invalid");var retained=((IEnumerable<string>)Call(packs,"AssetRoots",app)!).ToArray();Check("Invalid workspace override preserves installed and external discovery",retained.Contains(external)&&retained.Contains(Path.Combine(app,"packs")));
 var recoveredRoots=((IEnumerable<string>)Call(storage,"RecoveryRoots",app)!).ToArray();Check("Invalid workspace override preserves legacy cache recovery",recoveredRoots.Contains(legacyCache));
 var acceptedMethod=assembly.GetType("ValorantMvm.AutomaticReplayImport",true)!.GetMethods(All).Single(m=>m.Name=="IsCurrentRunAcceptedSha"&&m.GetParameters().Length==1);Check("Invalid workspace override reports no accepted new publication without throwing",!(bool)acceptedMethod.Invoke(null,new object[]{sha})!);
 var resource=Call(assembly.GetType("ValorantMvm.AutomaticReplayImport",true)!,"Resources")!;Check("Resource gate reports invalid writable workspace before unrelated memory/disk checks",!(bool)resource.GetType().GetProperty("CanRun")!.GetValue(resource)!&&((string)resource.GetType().GetProperty("Reason")!.GetValue(resource)!).Contains("workspace",StringComparison.OrdinalIgnoreCase));
 var deniedWork=Path.Combine(root,"denied-workspace");Directory.CreateDirectory(deniedWork);var restrictedWork=Run("icacls.exe",deniedWork,"/deny",identity+":(OI)(CI)(WD,AD)")==0;
 try
 {
  var failedCleanly=false;try{using var bad=(IDisposable)Activator.CreateInstance(serviceType,All,null,new object?[]{Options(deniedWork),null},null)!;}catch(TargetInvocationException e)when(e.InnerException is UnauthorizedAccessException&&e.InnerException.Message.Length>0){failedCleanly=true;}
  Check("Unwritable workspace fails preparation with an actionable filesystem error",restrictedWork&&failedCleanly&&!Directory.Exists(Path.Combine(deniedWork,"prepared-replays")));
  Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",deniedWork);var visible=((IEnumerable<string>)Call(packs,"AssetRoots",app)!).ToArray();Check("Unwritable workspace preserves installed and external discovery",visible.Contains(external)&&visible.Contains(Path.Combine(app,"packs")));
 }
 finally{if(Run("icacls.exe",deniedWork,"/remove:d",identity)!=0)throw new IOException("Could not restore controlled workspace ACL");}
}
finally{Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",overrideBefore);Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",assetsBefore);}
var linked=Path.Combine(root,"linked-workspace");Check("Junction fixture created",Run("cmd.exe","/d","/c","mklink","/J",linked,workspace)==0);Refuses("Workspace junction refused",()=>Resolve(linked));
var migSrc=Path.Combine(root,"migrate-src");var migDst=Path.Combine(root,"migrate-dst");
Directory.CreateDirectory(Path.Combine(migSrc,"packs","maps","m1"));File.WriteAllText(Path.Combine(migSrc,"packs","maps","m1","a.txt"),"mapdata");
Directory.CreateDirectory(Path.Combine(migSrc,"prepared-replays","packs","p1"));File.WriteAllText(Path.Combine(migSrc,"prepared-replays","packs","p1","b.txt"),"replaydata");
Check("HasCachedData detects existing packs and replays",(bool)Call(storage,"HasCachedData",migSrc)!&&!(bool)Call(storage,"HasCachedData",migDst)!);
Call(storage,"MigrateWorkspace",migSrc,migDst,null);
Check("MigrateWorkspace moves packs and replays cleanly to the new folder",File.Exists(Path.Combine(migDst,"packs","maps","m1","a.txt"))&&File.Exists(Path.Combine(migDst,"prepared-replays","packs","p1","b.txt"))&&!(bool)Call(storage,"HasCachedData",migSrc)!&&(bool)Call(storage,"HasCachedData",migDst)!);
File.WriteAllText(Path.Combine(root,"results.json"),JsonSerializer.Serialize(new{Passed=failures==0,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));return failures==0?0:1;

static class Factory { public static Func<T> Provider<T>(object value)=>()=> (T)value; }
