using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

// Stands in for every bundled tool: writes the files each step must leave behind, with invented content and no game data.
static class FakeTools
{
 const string Build="++Ares-Core+release-13.10",Map="/Game/Maps/Rook/Rook";
 internal static int? Run(string[] args)
 {
  if(Path.GetFileNameWithoutExtension(Environment.ProcessPath)=="mappings")
  {
   if(File.ReadAllText(args[0]).Contains("unreadable")){Console.Error.WriteLine("The data layout of this game version is unknown.");return 4;}
   File.WriteAllText(args[1],"made from "+Hash(args[0]));File.WriteAllText(args[2],"{}");return 0;
  }
  if(args.Length<4||args[0]!="-B")return null;
  string Value(string name)=>args[Array.IndexOf(args,name)+1];
  if(!args.Skip(1).Take(2).SequenceEqual(new[]{"-E","-s"}))return 9;
  switch(Path.GetFileNameWithoutExtension(args[3]))
  {
   case "build_scan":WriteBuildScan(Value("--output"),Hash(Value("--executable")),Build);return 0;
   case "mapkit":
    if(Environment.GetEnvironmentVariable("MVM_USMAP") is not { } usmap||!File.ReadAllText(usmap).StartsWith("made from ")||Environment.GetEnvironmentVariable("MVM_PAKS") is null){Console.Error.WriteLine("The run did not pass its mappings on.");return 1;}
    if(File.Exists("busy-here")){File.Delete("busy-here");Console.Error.WriteLine("The PC has too little free memory.");return 75;}
    Console.WriteLine("other line");Console.WriteLine("PROGRESS Exporting part 2 of 3");
    Directory.CreateDirectory(Path.Combine(Value("--out"),"census"));File.WriteAllText(Path.Combine(Value("--out"),"census","census.json"),"{}");File.WriteAllText(Path.Combine(Value("--out"),"atlas-check.txt"),Environment.GetEnvironmentVariable("MVM_ATLAS_CHECK")??"skipped");return 0;
   case "archive_sample" when File.Exists("fail-here"):Console.Error.WriteLine("A file differs from the signed list.");return 1;
   case "archive_sample" or "compatibility":File.WriteAllText(Value("--output"),"{}");return 0;
   case "package_map":Pack(Value("--out"));return 0;
   case "characters":
    if(Path.GetFileName(Environment.GetEnvironmentVariable("MVM_CHARACTER_EXPORT"))!="character_export.exe"||Path.GetFileName(Environment.GetEnvironmentVariable("MVM_ANIMATION_EXPORT"))!="animation_export.exe"||Path.GetFileName(Environment.GetEnvironmentVariable("MVM_SOUND_EXPORT"))!="sound_export.exe"||!File.ReadAllText(Value("--build-scan")).Contains("release-13.10")){Console.Error.WriteLine("The run did not pass its tools or game version on.");return 1;}
    if(File.Exists("busy-here")){File.Delete("busy-here");Console.Error.WriteLine("The PC has too little free memory.");return 75;}
    Console.WriteLine("PROGRESS Exporting agent 2 of 3");Directory.CreateDirectory(Value("--out"));Directory.CreateDirectory(Value("--pack"));File.WriteAllText(Path.Combine(Value("--pack"),"characters-manifest.json"),"made");return 0;
   default:return 9;
  }
 }
 internal static void WriteBuildScan(string file,string executableSha,string build)=>File.WriteAllText(file,JsonSerializer.Serialize(new{schema="mvm-installed-native-build-scan-1",source_sha256=executableSha,complete_scan=true,matches=new[]{new{value=build},new{value=build}}}));
 static string Hash(string file)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
 static void Pack(string folder)
 {
  Directory.CreateDirectory(folder);object Pin(string name,string text){var path=Path.Combine(folder,name);File.WriteAllText(path,text);return new{file=name,sha256=Hash(path)};}
  var scene=Pin("scene.glb","scene");var layers=new Dictionary<string,object>{{"lightmaps",Pin("lightmaps.bin","a")},{"volume",Pin("volume.bin","b")},{"sun",Pin("sun.json","c")}};
  var receipt=Pin("receipt.json",JsonSerializer.Serialize(new{schema="mapkit-packaging-receipt/1",map=Map,scene_sha256=Hash(Path.Combine(folder,"scene.glb")),layers=layers.Keys}));
  File.WriteAllText(Path.Combine(folder,"map-manifest.json"),JsonSerializer.Serialize(new{schema="mvm-map-pack-1",placeholder=false,codename="Rook",scene,layers,native_compatibility=new{native_package=Map,replay_builds=new[]{Build},evidence=Pin("evidence.json","{}")},generated_pass=receipt}));
 }
 internal static async Task WholeRunAsync(string root,Action<string,bool> check)
 {
  var app=Path.Combine(root,"app");var tools=Path.Combine(app,"map-tools");var work=Path.Combine(root,"work");var install=Path.Combine(root,"install");var pins=new List<object>();
  var exe=new GamePaths(install).Executable;Directory.CreateDirectory(Path.GetDirectoryName(exe)!);File.WriteAllText(exe,"synthetic program");Directory.CreateDirectory(new GamePaths(install).Paks);
  void Add(string relative,Action<string> write){var path=Path.Combine(tools,relative);Directory.CreateDirectory(Path.GetDirectoryName(path)!);write(path);pins.Add(new{path=relative,sha256=Hash(path),bytes=new FileInfo(path).Length});}
  void Self(string folder,string name)
  {
   Add(folder+"/"+name,path=>File.Copy(Environment.ProcessPath!,path));
   foreach(var file in Directory.GetFiles(AppContext.BaseDirectory).Where(f=>Path.GetExtension(f) is ".dll" or ".json"))Add(folder+"/"+Path.GetFileName(file),path=>File.Copy(file,path));
  }
  Self("python","python.exe");Self("mappings","mappings.exe");
  var roles=MapPreparationBundle.RequiredTools.ToDictionary(r=>r,r=>r switch{"mappings"=>"mappings/mappings.exe","guard"=>"tools/guard.ps1","mapkit" or "package_map" or "build_scan" or "archive_sample" or "compatibility" or "characters"=>"tools/"+r+".py",_=>"tools/"+r+".exe"});
  foreach(var role in roles.Where(r=>r.Key!="mappings"))Add(role.Value,path=>File.WriteAllText(path,role.Key=="guard"?"param([string]$Exe,[string[]]$Arguments,[int]$TimeoutMinutes)\nif($Arguments.Count -ne 6){exit 5}\nif(Test-Path 'guard-busy'){Remove-Item 'guard-busy';'GUARD: TIMEOUT waiting for offline/GPU mutex';'exit=98';exit 98}\nexit 0\n":"stand-in"));
  Add("dependencies/a.dll",path=>File.WriteAllText(path,"stand-in"));Add("renderer/a.dll",path=>File.WriteAllText(path,"stand-in"));
  File.WriteAllText(Path.Combine(tools,"preparation-tools.json"),JsonSerializer.Serialize(new{schema="mvm-map-preparation-tools-1",version="stand-in",python="python/python.exe",tools=roles,dependency_root="dependencies",renderer_root="renderer",files=pins,supported_inputs=Array.Empty<object>()}));
  var seen=new List<MapPreparationProgress>();var inventory=new List<string>();var changed=0;
  MapPreparationService Service(bool graphics=true,Func<MapPreparationGate>? running=null,bool keep=true)=>new(new(){KeepWorkFiles=keep,AppRoot=app,WorkspaceRoot=work,GameRunning=()=>false,ResourceGate=()=>new(true),RunningGate=running,GraphicsCheck=graphics,ValidateInventoryAsync=(_,package,build,_)=>{inventory.Add(package+" "+build);return Task.CompletedTask;},InventoryChanged=()=>changed++});
  var selection=new MapPreparationSelection(install,null,Map,"Corrode");
  var result=await Service().RunAsync(selection,seen.Add,CancellationToken.None);if(!result.Completed)Console.WriteLine(result.Message);
  check("A whole run on an unlisted game version adds the map",result.Completed&&File.Exists(result.ManifestPath)&&result.ManifestPath!.StartsWith(Path.Combine(work,"packs","maps","generated-"))&&changed==1&&inventory.SequenceEqual([Map+" "+Build]));
  check("The result says it was not tested",result.Message.Contains("13.10")&&result.Message.Contains("Not tested with this game version."));
  if(!result.Completed)return;
  check("The long step tells how far it is",seen.Count(p=>p.Message=="Step 3 of 7: Exporting part 2 of 3. Not tested with this game version."&&p.Stage.StartsWith("Build geometry"))==1&&seen.RemoveAll(p=>p.Message.Contains("Exporting part"))==1);
  check("Seven steps ran in order, starting with the mappings",seen.Count(p=>p.State=="preparing")==7&&seen.First(p=>p.State=="preparing").Message.StartsWith("Step 1 of 7: Read the game's data layout")&&seen.Last(p=>p.State=="preparing").Message.Contains("Step 7 of 7: Pack the map")&&Enumerable.Range(1,7).All(i=>File.Exists(Path.Combine(result.DetailsDirectory!,$"stage-{i:00}-stdout.log"))));
  using(var request=JsonDocument.Parse(File.ReadAllText(Path.Combine(result.DetailsDirectory!,"request.json"))))check("The request keeps the untested mark and the inputs",!request.RootElement.GetProperty("tested").GetBoolean()&&request.RootElement.GetProperty("support").GetString()=="Not tested with this game version."&&request.RootElement.GetProperty("mappings_sha256").GetString()==Hash(Path.Combine(result.DetailsDirectory!,"game.usmap")));
  check("The atlas check gets its tool",File.ReadAllText(Path.Combine(result.DetailsDirectory!,"pass","atlas-check.txt")).EndsWith("atlas_check.exe"));
  var skipped=await Service(graphics:false).RunAsync(selection,_=>{},CancellationToken.None);check("Without the graphics check the atlas tool is not offered",skipped.Completed&&File.ReadAllText(Path.Combine(skipped.DetailsDirectory!,"pass","atlas-check.txt"))=="skipped");
  var tidy=await Service(keep:false).RunAsync(selection,_=>{},CancellationToken.None);check("The exported files go once the map is added, the logs and receipts stay",tidy.Completed&&File.Exists(tidy.ManifestPath)&&!Directory.Exists(Path.Combine(tidy.DetailsDirectory!,"pass"))&&!Directory.Exists(Path.Combine(tidy.DetailsDirectory!,"tmp"))&&File.Exists(Path.Combine(tidy.DetailsDirectory!,"receipt.json"))&&File.Exists(Path.Combine(tidy.DetailsDirectory!,"stage-03-stdout.log")));
  // Stopped, then started again: the same folder, only the steps that were not finished.
  string? stopAt="Step 4 of 7";var full=false;var again=new List<MapPreparationProgress>();
  MapPreparationProgress Note(MapPreparationProgress p){again.Add(p);if(stopAt is not null&&p.Message.StartsWith(stopAt))full=true;return p;}
  Task<MapPreparationResult> Start(CancellationToken token=default)=>Service(running:()=>full?new(false,"The PC is full."):new(true)).RunAsync(selection,p=>Note(p),token);
  var stopped=await Start();check("The lower limit ends a run under way without adding a map",!stopped.Completed&&stopped.Message.StartsWith("The PC is full. Prepare the same map again")&&stopped.ManifestPath is null&&changed==3);
  using(new FileStream(Path.Combine(stopped.DetailsDirectory!,"in-use"),FileMode.Create,FileAccess.ReadWrite,FileShare.None)){full=false;stopAt="Step 1 of 7";var other=await Start();check("A folder another Director works in is left alone",!other.Completed&&other.DetailsDirectory!=stopped.DetailsDirectory);Directory.Delete(other.DetailsDirectory!,true);}
  File.Delete(Path.Combine(stopped.DetailsDirectory!,"in-use"));Directory.CreateDirectory(Path.Combine(stopped.DetailsDirectory!,"primary-asset"));full=false;stopAt=null;again.Clear();
  var other2=await Service().RunAsync(selection with{DisplayName="Another name"},_=>{},CancellationToken.None);check("Another request does not take over the stopped run",other2.Completed&&other2.DetailsDirectory!=stopped.DetailsDirectory);
  using(var cancel=new CancellationTokenSource()){var service=Service();var cancelled=await service.RunAsync(selection,p=>{if(p.Message.StartsWith("Step 5 of 7"))cancel.Cancel();again.Add(p);},cancel.Token);check("Going on starts at the step that was under way",!cancelled.Completed&&cancelled.DetailsDirectory==stopped.DetailsDirectory&&again.First(p=>p.State=="preparing").Message.StartsWith("Step 4 of 7")&&again.Any(p=>p.Message.StartsWith("Going on"))&&Directory.Exists(Path.Combine(stopped.DetailsDirectory!,"primary-asset.earlier-1")));}
  File.WriteAllText(Path.Combine(stopped.DetailsDirectory!,"running"),"");again.Clear();var finished=await Start();
  check("A run that was cut off goes on to the end",finished.Completed&&finished.DetailsDirectory==stopped.DetailsDirectory&&again.First(p=>p.State=="preparing").Message.StartsWith("Step 5 of 7")&&File.Exists(Path.Combine(finished.DetailsDirectory!,"stage-05-run-4-stdout.log"))&&!File.Exists(Path.Combine(finished.DetailsDirectory!,"running")));
  again.Clear();var next=await Start();check("A finished run is not continued",next.Completed&&next.DetailsDirectory!=finished.DetailsDirectory&&again.First(p=>p.State=="preparing").Message.StartsWith("Step 1 of 7"));
  stopAt="Step 5 of 7";full=false;stopped=await Start();full=false;stopAt=null;File.WriteAllText(Path.Combine(stopped.DetailsDirectory!,"fail-here"),"");
  var firstFailure=await Start();var secondFailure=await Start();var fresh=await Start();
  check("The same failure twice leads to a new folder",firstFailure.Message.Contains("signed list. (exit 1)")&&secondFailure.DetailsDirectory==stopped.DetailsDirectory&&firstFailure.DetailsDirectory==stopped.DetailsDirectory&&fresh.Completed&&fresh.DetailsDirectory!=stopped.DetailsDirectory);
  stopAt="Step 2 of 7";full=false;stopped=await Start();full=false;stopAt=null;foreach(var name in new[]{"busy-here","guard-busy"})File.WriteAllText(Path.Combine(stopped.DetailsDirectory!,name),"");
  var starved=await Start();var waited=await Start();var after=await Start();
  check("A busy PC stops the run without counting as a failure",starved.Message=="The PC has too little free memory. Prepare the same map again to go on from here."&&waited.Message.StartsWith("Another map tool or a render is still working on this PC. Prepare")&&after.Completed&&new[]{starved,waited,after}.All(r=>r.DetailsDirectory==stopped.DetailsDirectory));
  await CharactersAsync(app,work,selection with{NativePackage=MapPreparationPlan.Characters,DisplayName=MapPreparationPlan.CharactersName},check);
  File.WriteAllText(exe,"unreadable program");var unknown=await Service().RunAsync(selection,_=>{},CancellationToken.None);check("A tool's own message reaches the user",!unknown.Completed&&unknown.Message.StartsWith("Read the game's data layout: The data layout of this game version is unknown. (exit 4)"));
 }
 // Agents and guns: the same service with its own steps, folder and check.
 static async Task CharactersAsync(string app,string work,MapPreparationSelection selection,Action<string,bool> check)
 {
  var seen=new List<MapPreparationProgress>();var refuse=false;var changed=0;var checkedFolder="";
  MapPreparationService Service(bool offered=true)=>new(new(){AppRoot=app,WorkspaceRoot=work,GameRunning=()=>false,ResourceGate=()=>new(true),ValidateInventoryAsync=(_,_,_,_)=>throw new InvalidDataException("This is not a map."),InventoryChanged=()=>changed++,
   ValidateCharactersAsync=!offered?null:(folder,build,_)=>{checkedFolder=folder+" "+build;return refuse?throw new InvalidDataException("A prepared file differs."):Task.FromResult("3 agents and the guns (without Beta)");}});
  var none=await Service(false).RunAsync(selection,_=>{},CancellationToken.None);check("A caller for maps only does not prepare agents",!none.Completed&&none.DetailsDirectory is null);
  var result=await Service().RunAsync(selection,seen.Add,CancellationToken.None);if(!result.Completed)Console.WriteLine(result.Message);
  check("Agents and guns are added beside the maps",result.Completed&&changed==1&&Path.GetFileName(result.ManifestPath)=="characters-manifest.json"&&File.Exists(result.ManifestPath)&&result.ManifestPath!.StartsWith(Path.Combine(work,"packs","characters","generated-")));
  if(!result.Completed)return;
  check("The result names what was left out and the game version",result.Message.StartsWith("3 agents and the guns (without Beta) added for game version 13.10. Not tested with this game version.")&&checkedFolder==Path.Combine(result.DetailsDirectory!,"packs","characters","candidate")+" "+Build);
  check("Agents and guns take three steps",seen.Where(p=>p.State=="preparing").Select(p=>p.Message.Split(':')[0]).Distinct().SequenceEqual(["Step 1 of 3","Step 2 of 3","Step 3 of 3"])&&seen.Any(p=>p.Message.StartsWith("Step 3 of 3: Exporting agent 2 of 3."))&&!File.Exists(Path.Combine(result.DetailsDirectory!,"primary-asset-job.json")));
  var before=Directory.GetDirectories(Path.Combine(work,"packs","characters")).Length;refuse=true;var refused=await Service().RunAsync(selection,_=>{},CancellationToken.None);
  check("Agents that fail the check are not added",!refused.Completed&&refused.Message.Contains("A prepared file differs.")&&Directory.GetDirectories(Path.Combine(work,"packs","characters")).Length==before);
  refuse=false;File.WriteAllText(Path.Combine(refused.DetailsDirectory!,"unused"),"");var again=await Service().RunAsync(selection,_=>{},CancellationToken.None);check("They are added from the same run once they pass",again.Completed&&again.DetailsDirectory==refused.DetailsDirectory);
 }
 sealed record GamePaths(string Folder){internal string Executable=>Path.Combine(Folder,"ShooterGame","Binaries","Win64","VALORANT-Win64-Shipping.exe");internal string Paks=>Path.Combine(Folder,"ShooterGame","Content","Paks");}
}
