using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

// Stands in for every bundled tool: writes the files each step must leave behind, with invented content and no game data.
static class FakeTools
{
 const string Build="++Ares-Core+release-13.10",Map="/Game/Maps/Rook/Rook";const int Kit=7;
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
    if(Path.GetFileName(Environment.GetEnvironmentVariable("MVM_CHARACTER_EXPORT"))!="character_export.exe"||Path.GetFileName(Environment.GetEnvironmentVariable("MVM_ANIMATION_EXPORT"))!="animation_export.exe"||!File.ReadAllText(Value("--build-scan")).Contains("release-13.10")){Console.Error.WriteLine("The run did not pass its tools or game version on.");return 1;}
    if(File.Exists("busy-here")){File.Delete("busy-here");Console.Error.WriteLine("The PC has too little free memory.");return 75;}
    Console.WriteLine("PROGRESS Exporting agent 2 of 3");Directory.CreateDirectory(Value("--out"));Directory.CreateDirectory(Value("--pack"));File.WriteAllText(Path.Combine(Value("--pack"),"characters-manifest.json"),"made");return 0;
   case "effects" or "sounds" or "cosmetics":
    if(Path.GetFileNameWithoutExtension(args[3])=="effects"&&Path.GetFileName(Environment.GetEnvironmentVariable("MVM_EFFECT_EXPORT"))!="effect_export.exe"){Console.Error.WriteLine("The run did not name the effect exporter.");return 1;}
    if(Path.GetFileNameWithoutExtension(args[3])=="sounds"&&Path.GetFileName(Environment.GetEnvironmentVariable("MVM_SOUND_EXPORT"))!="sound_export.exe"){Console.Error.WriteLine("The run did not name the sound exporter.");return 1;}
    if(File.Exists("busy-here")){File.Delete("busy-here");Console.Error.WriteLine("The PC has too little free memory.");return 75;}
    Console.WriteLine("PROGRESS Exporting part 1 of 2");Assets(MapPreparationAssets.All.First(a=>a.Role==Path.GetFileNameWithoutExtension(args[3])),Value("--pack"),args.Contains("--tuples")?Value("--tuples"):null);return 0;
   default:return 9;
  }
 }
 // A finished set with its list. Skins: one folder per key, made with the weapon the list names; a chroma called "gone" cannot be made, one called "strange" gets another form.
 static void Assets(MapPreparationAssets assets,string folder,string? list)
 {
  Directory.CreateDirectory(folder);var files=new List<object>();var made=new List<string>();var left=new List<object>();
  void Put(string name,string? text=null){var path=Path.Combine(folder,name);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,text??"made "+name);files.Add(new{path=name,bytes=new FileInfo(path).Length,sha256=Hash(path)});}
  if(list is null){Put("one.bin");Put("folder/two.bin");made.Add("first");left.Add(new{part="second",reason="It is not in this game version."});}
  else foreach(var t in JsonDocument.Parse(File.ReadAllText(list)).RootElement.GetProperty("tuples").EnumerateArray()){var key=t.GetProperty("key").GetString()!;var chroma=t.GetProperty("chroma").GetString();if(chroma=="gone")left.Add(new{part=key,reason="It is not in this game version."});else{Put(key+"/cosmetic-manifest.json",chroma=="strange"?"old":"made with "+t.GetProperty("class_path").GetString()+" "+t.GetProperty("primary").GetString());made.Add(key);}}
  File.WriteAllText(Path.Combine(folder,assets.Manifest),JsonSerializer.Serialize(new{schema=assets.Schema,game_version=Build,kit=Kit,made,left_out=left,files}));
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
  var roles=MapPreparationBundle.RequiredTools.Concat(MapPreparationBundle.OptionalTools).ToDictionary(r=>r,r=>r switch{"mappings"=>"mappings/mappings.exe","guard"=>"tools/guard.ps1","mapkit" or "package_map" or "build_scan" or "archive_sample" or "compatibility" or "characters" or "effects" or "cosmetics" or "sounds"=>"tools/"+r+".py",_=>"tools/"+r+".exe"});
  foreach(var role in roles.Where(r=>r.Key!="mappings"))Add(role.Value,path=>File.WriteAllText(path,role.Key=="guard"?"param([string]$Exe,[string[]]$Arguments,[int]$TimeoutMinutes)\nif($Arguments.Count -ne 6){exit 5}\nif($Arguments[4] -like '*map-pictures'){if(Test-Path 'no-pictures'){'The game has no such picture.';exit 1};New-Item -ItemType Directory (Join-Path $Arguments[4] 'export')|Out-Null;Copy-Item $Arguments[3] (Join-Path $Arguments[4] 'export/asked.json')}\nif(Test-Path 'guard-busy'){Remove-Item 'guard-busy';'GUARD: TIMEOUT waiting for offline/GPU mutex';'exit=98';exit 98}\nexit 0\n":"stand-in"));
  Add("dependencies/a.dll",path=>File.WriteAllText(path,"stand-in"));Add("renderer/a.dll",path=>File.WriteAllText(path,"stand-in"));
  File.WriteAllText(Path.Combine(tools,"preparation-tools.json"),JsonSerializer.Serialize(new{schema="mvm-map-preparation-tools-1",version="stand-in",python="python/python.exe",tools=roles,dependency_root="dependencies",renderer_root="renderer",files=pins,supported_inputs=Array.Empty<object>()}));
  var seen=new List<MapPreparationProgress>();var inventory=new List<string>();var changed=0;
  MapPreparationService Service(bool graphics=true,Func<MapPreparationGate>? running=null,bool keep=true)=>new(new(){KeepWorkFiles=keep,AppRoot=app,WorkspaceRoot=work,GameRunning=()=>false,ResourceGate=()=>new(true),RunningGate=running,GraphicsCheck=graphics,ValidateInventoryAsync=(_,package,build,_)=>{inventory.Add(package+" "+build);return Task.CompletedTask;},InventoryChanged=()=>changed++});
  var selection=new MapPreparationSelection(install,null,Map,"Corrode");
  var result=await Service().RunAsync(selection,seen.Add,CancellationToken.None);if(!result.Completed)Console.WriteLine(result.Message);
  check("A whole run on an unlisted game version adds the map",result.Completed&&File.Exists(result.ManifestPath)&&result.ManifestPath!.StartsWith(Path.Combine(work,"packs","maps","generated-"))&&changed==1&&inventory.SequenceEqual([Map+" "+Build]));
  check("The result says it was not tested",result.Message.Contains("13.10")&&result.Message.Contains("Not tested with this game version."));
  if(!result.Completed)return;
  check("The long step tells how far it is",seen.Count(p=>p.Message=="Step 3 of 7: Exporting part 2 of 3."&&p.Stage.StartsWith("Build geometry"))==1&&seen.RemoveAll(p=>p.Message.Contains("Exporting part"))==1);
  check("Seven steps ran in order, starting with the mappings",seen.Count(p=>p.State=="preparing")==7&&seen.First(p=>p.State=="preparing").Message.StartsWith("Step 1 of 7: Read the game's data layout")&&seen.Last(p=>p.State=="preparing").Message.Contains("Step 7 of 7: Pack the map")&&Enumerable.Range(1,7).All(i=>File.Exists(Path.Combine(result.DetailsDirectory!,$"stage-{i:00}-stdout.log"))));
  using(var request=JsonDocument.Parse(File.ReadAllText(Path.Combine(result.DetailsDirectory!,"request.json"))))check("The request keeps the untested mark and the inputs",!request.RootElement.GetProperty("tested").GetBoolean()&&request.RootElement.GetProperty("support").GetString()=="Not tested with this game version."&&request.RootElement.GetProperty("mappings_sha256").GetString()==Hash(Path.Combine(result.DetailsDirectory!,"game.usmap")));
  check("The atlas check gets its tool",File.ReadAllText(Path.Combine(result.DetailsDirectory!,"pass","atlas-check.txt")).EndsWith("atlas_check.exe"));
  var skipped=await Service(graphics:false).RunAsync(selection,_=>{},CancellationToken.None);check("Without the graphics check the atlas tool is not offered",skipped.Completed&&File.ReadAllText(Path.Combine(skipped.DetailsDirectory!,"pass","atlas-check.txt"))=="skipped");
  var tidy=await Service(keep:false).RunAsync(selection,_=>{},CancellationToken.None);check("The exported files go once the map is added, the logs and receipts stay",tidy.Completed&&File.Exists(tidy.ManifestPath)&&!Directory.Exists(Path.Combine(tidy.DetailsDirectory!,"pass"))&&!Directory.Exists(Path.Combine(tidy.DetailsDirectory!,"tmp"))&&File.Exists(Path.Combine(tidy.DetailsDirectory!,"receipt.json"))&&File.Exists(Path.Combine(tidy.DetailsDirectory!,"stage-03-stdout.log")));
  // The game's own map pictures come along with any run that is made while they are missing, and never end it.
  string? asked=null;var broken=false;var shown=new List<string>();MapPreparationService WithPictures()=>new(new(){KeepWorkFiles=true,AppRoot=app,WorkspaceRoot=work,GameRunning=()=>false,ResourceGate=()=>new(true),ValidateInventoryAsync=(_,_,_,_)=>Task.CompletedTask,MapPicturesWanted=()=>true,SaveMapPictures=folder=>{if(broken)throw new NotSupportedException("The picture cannot be read.");asked=File.ReadAllText(Path.Combine(folder,"asked.json"));}});
  var pictured=await WithPictures().RunAsync(selection,p=>shown.Add(p.Message),CancellationToken.None);
  check("A run brings the game's picture of every map",pictured.Completed&&shown.Any(m=>m.StartsWith("Step 3 of 8: Read the pictures of the maps"))&&shown.Any(m=>m.StartsWith("Step 8 of 8: Pack the map"))&&asked is not null&&JsonDocument.Parse(asked).RootElement.GetProperty("items").GetArrayLength()==MapPreparationPlan.Maps.Length&&asked.Contains("TX_UI_Background_Map_Lotus_Secondary.uasset"));
  broken=true;var unreadable=await WithPictures().RunAsync(selection,_=>{},CancellationToken.None);check("Pictures that cannot be used do not end the run",unreadable.Completed&&File.ReadAllText(Path.Combine(unreadable.DetailsDirectory!,"map-pictures-skipped.txt")).Contains("cannot be read"));broken=false;
  var without=await WithPictures().RunAsync(selection with{DisplayName="No pictures"},p=>{if(p.Message.StartsWith("Step 1 of 8"))File.WriteAllText(Path.Combine(p.DetailsDirectory!,"no-pictures"),"");},CancellationToken.None);check("A game without such pictures still gives the map",without.Completed&&File.Exists(Path.Combine(without.DetailsDirectory!,"map-pictures-skipped.txt")));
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
  Directory.Delete(secondFailure.DetailsDirectory!,true);
  // Updated tools: a stopped map goes on in its folder with every step run again; two failures of the older tools do not count against the new ones.
  var list=Path.Combine(tools,"preparation-tools.json");var first=File.ReadAllText(list);void Update(string version)=>File.WriteAllText(list,first.Replace("\"stand-in\"","\""+version+"\""));
  stopAt="Step 4 of 7";full=false;stopped=await Start();full=false;stopAt=null;Directory.CreateDirectory(Path.Combine(stopped.DetailsDirectory!,"primary-asset"));File.WriteAllText(Path.Combine(stopped.DetailsDirectory!,"pass","kept.bin"),"exported before");
  Update("second");again.Clear();File.WriteAllText(Path.Combine(stopped.DetailsDirectory!,"fail-here"),"");var updated=await Start();
  check("A stopped map goes on after a tools update, from the first step",updated.DetailsDirectory==stopped.DetailsDirectory&&again.Any(p=>p.Message.StartsWith("Going on"))&&again.First(p=>p.State=="preparing").Message.StartsWith("Step 1 of 7")&&File.Exists(Path.Combine(stopped.DetailsDirectory!,"game.usmap.earlier-1"))&&File.ReadAllText(Path.Combine(stopped.DetailsDirectory!,"pass","kept.bin"))=="exported before");
  await Start();Update("third");var third=await Start();File.Delete(Path.Combine(stopped.DetailsDirectory!,"fail-here"));var fixedRun=await Start();
  check("Failures of the older tools do not count against the new ones",!third.Completed&&third.DetailsDirectory==stopped.DetailsDirectory&&fixedRun.Completed&&fixedRun.DetailsDirectory==stopped.DetailsDirectory);
  again.Clear();Update("fourth");var whole=await Start();check("A finished map is not continued after a tools update",whole.Completed&&whole.DetailsDirectory!=stopped.DetailsDirectory);File.WriteAllText(list,first);
  await CharactersAsync(app,work,selection with{NativePackage=MapPreparationPlan.Characters,DisplayName=MapPreparationPlan.CharactersName},check);
  await AssetsAsync(app,work,install,check);await MatchAsync(app,Path.Combine(root,"match-work"),install,check);
  File.WriteAllText(exe,"unreadable program");var unknown=await Service().RunAsync(selection,_=>{},CancellationToken.None);check("A tool's own message reaches the user",!unknown.Completed&&unknown.Message.StartsWith("Read the game's data layout: The data layout of this game version is unknown. (exit 4)"));
 }
 // Agents and guns: the same service with its own steps, folder and check.
 static async Task CharactersAsync(string app,string work,MapPreparationSelection selection,Action<string,bool> check)
 {
  var seen=new List<MapPreparationProgress>();var refuse=false;var changed=0;var checkedFolder="";
  MapPreparationService Service(bool offered=true)=>new(new(){AppRoot=app,WorkspaceRoot=work,GameRunning=()=>false,ResourceGate=()=>new(true),ValidateInventoryAsync=(_,_,_,_)=>throw new InvalidDataException("This is not a map."),InventoryChanged=()=>changed++,
   ValidateAssetsAsync=!offered?null:(_,folder,build,_)=>{checkedFolder=folder+" "+build;return refuse?throw new InvalidDataException("A prepared file differs."):Task.FromResult("3 agents and the guns (without Beta)");}});
  var none=await Service(false).RunAsync(selection,_=>{},CancellationToken.None);check("A caller for maps only does not prepare agents",!none.Completed&&none.DetailsDirectory is null);
  var result=await Service().RunAsync(selection,seen.Add,CancellationToken.None);if(!result.Completed)Console.WriteLine(result.Message);
  check("Agents and guns are added beside the maps",result.Completed&&changed==1&&Path.GetFileName(result.ManifestPath)=="characters-manifest.json"&&File.Exists(result.ManifestPath)&&result.ManifestPath!.StartsWith(Path.Combine(work,"packs","characters","generated-")));
  if(!result.Completed)return;
  check("The result names what was left out and the game version",result.Message.StartsWith("3 agents and the guns (without Beta) added for game version 13.10. Not tested with this game version.")&&checkedFolder==Path.Combine(result.DetailsDirectory!,"packs","characters","candidate")+" "+Build);
  check("Agents and guns take three steps",seen.Where(p=>p.State=="preparing").Select(p=>p.Message.Split(':')[0]).Distinct().SequenceEqual(["Step 1 of 3","Step 2 of 3","Step 3 of 3"])&&seen.Any(p=>p.Message.StartsWith("Step 3 of 3: Exporting agent 2 of 3."))&&!File.Exists(Path.Combine(result.DetailsDirectory!,"primary-asset-job.json")));
  var before=Directory.GetDirectories(Path.Combine(work,"packs","characters")).Length;refuse=true;var refused=await Service().RunAsync(selection,_=>{},CancellationToken.None);
  check("Agents that fail the check are not added",!refused.Completed&&refused.Message.Contains("A prepared file differs.")&&Directory.GetDirectories(Path.Combine(work,"packs","characters")).Length==before);
  refuse=false;File.WriteAllText(Path.Combine(refused.DetailsDirectory!,"unused"),"");var again=await Service().RunAsync(selection,_=>{},CancellationToken.None);check("They are added from the same run once they pass",again.Completed&&again.DetailsDirectory==refused.DetailsDirectory);
  refuse=true;refused=await Service().RunAsync(selection,_=>{},CancellationToken.None);refuse=false;var list=Path.Combine(app,"map-tools","preparation-tools.json");var first=File.ReadAllText(list);File.WriteAllText(list,first.Replace("\"stand-in\"","\"second\""));
  var newer=await Service().RunAsync(selection,_=>{},CancellationToken.None);File.WriteAllText(list,first);check("Agents of older tools are not mixed with newer ones",newer.Completed&&newer.DetailsDirectory!=refused.DetailsDirectory);
 }
 // Abilities, sounds and skins: one way in, each with its own folder, and the general check of the finished files.
 static async Task AssetsAsync(string app,string work,string install,Action<string,bool> check)
 {
  Action<string>? spoil=null;var full=false;
  MapPreparationService Service()=>new(new(){AppRoot=app,WorkspaceRoot=work,GameRunning=()=>false,ResourceGate=()=>new(true),RunningGate=()=>full?new(false,"The PC is full."):new(true),ValidateInventoryAsync=(_,_,_,_)=>throw new InvalidDataException("This is not a map."),
   ValidateAssetsAsync=(assets,folder,build,token)=>{spoil?.Invoke(folder);return MapPreparationAssetFiles.ValidateAsync(assets,folder,build,token);},AcceptsSkin=folder=>!File.ReadAllText(Path.Combine(folder,"cosmetic-manifest.json")).StartsWith("old")});
  MapPreparationSelection Wanted(MapPreparationAssets assets,string? list=null)=>new(install,null,assets.Package,assets.Name,list);
  foreach(var assets in new[]{MapPreparationAssets.Effects,MapPreparationAssets.Sounds})
  {
   var result=await Service().RunAsync(Wanted(assets),_=>{},CancellationToken.None);if(!result.Completed)Console.WriteLine(result.Message);
   check(assets.Name+" are added in their own folder",result.Completed&&Path.GetFileName(result.ManifestPath)==assets.Manifest&&File.Exists(result.ManifestPath)&&result.ManifestPath!.StartsWith(Path.Combine(work,"packs",assets.Folder,"generated-"))&&result.Message.StartsWith(assets.Name+" (1 part left out) added for game version 13.10."));
   check(assets.Name+" are found again by game version",MapPreparationAssetFiles.Sets(assets,[Path.Combine(work,"packs")]).Select(s=>s.Version).SequenceEqual([Build])&&!MapPreparationAssetFiles.Sets(assets,[Path.Combine(work,"nothing")]).Any());
  }
  foreach(var (name,change,message) in new (string,Action<string>,string)[]{("changed",f=>File.AppendAllText(Path.Combine(f,"one.bin"),"x"),"differs from its list"),("added",f=>File.WriteAllText(Path.Combine(f,"extra.bin"),"x"),"missing from its list"),("lost",f=>File.Delete(Path.Combine(f,"one.bin")),"one.bin")})
  {
   spoil=change;var before=Directory.GetDirectories(Path.Combine(work,"packs","effects")).Length;var refused=await Service().RunAsync(Wanted(MapPreparationAssets.Effects),_=>{},CancellationToken.None);spoil=null;
   check("A set with a file "+name+" is not added",!refused.Completed&&!refused.Stopped&&refused.Message.Contains(message)&&Directory.GetDirectories(Path.Combine(work,"packs","effects")).Length==before);
   Directory.Delete(refused.DetailsDirectory!,true); // the next case starts with whole files
  }
  static string List(params (string Key,string Chroma)[] skins)=>PreparationSkin.List(skins.Select(s=>new PreparationSkin(s.Key,"Gun_"+s.Key+"_PrimaryAsset","Level1",s.Chroma,"/Game/Gun","Gun_PrimaryAsset")));
  var cosmetics=Path.Combine(work,"packs","cosmetics");string Skin(string key)=>Path.Combine(cosmetics,key,"cosmetic-manifest.json");
  var nothing=await Service().RunAsync(Wanted(MapPreparationAssets.Skins),_=>{},CancellationToken.None);check("Skins need a match",!nothing.Completed&&nothing.Message.Contains("Choose the match"));
  var skins=await Service().RunAsync(Wanted(MapPreparationAssets.Skins,List(("aa1","x"),("bb2","y"),("cc3","gone"))),_=>{},CancellationToken.None);if(!skins.Completed)Console.WriteLine(skins.Message);
  check("Each skin gets its own folder",skins.Completed&&skins.Message.StartsWith("2 skins (1 part left out) added")&&File.Exists(Skin("aa1"))&&File.Exists(Skin("bb2"))&&MapPreparationAssetFiles.Keys(cosmetics).Order().SequenceEqual(["aa1","bb2"])&&Directory.GetFiles(cosmetics,"list-*.json").Length==1);
  check("A skin this game version does not have is remembered for it",MapPreparationAssetFiles.LeftOut(cosmetics,Build,Kit) is{Count:1} left&&left["cc3"]=="It is not in this game version."&&MapPreparationAssetFiles.LeftOut(cosmetics,"another version",Kit).Count==0&&MapPreparationAssetFiles.LeftOut(cosmetics,Build,Kit+1).Count==0);
  check("A skin is made with the weapon it was on",File.ReadAllText(Skin("aa1"))=="made with /Game/Gun Gun_PrimaryAsset");
  File.WriteAllText(Skin("bb2"),"from the first match");var second=await Service().RunAsync(Wanted(MapPreparationAssets.Skins,List(("bb2","y"),("dd4","x"))),_=>{},CancellationToken.None);
  check("The next match adds only what is new",second.Completed&&File.ReadAllText(Skin("bb2"))=="from the first match"&&File.Exists(Skin("dd4")));
  File.WriteAllText(Skin("bb2"),"old");var renewed=await Service().RunAsync(Wanted(MapPreparationAssets.Skins,List(("bb2","y"),("aa1","x"),("hh8","strange"))),_=>{},CancellationToken.None);
  check("A skin the app cannot read is made again and takes the old one's place",renewed.Completed&&File.ReadAllText(Skin("bb2")).StartsWith("made with")&&MapPreparationAssetFiles.Keys(cosmetics).Order().SequenceEqual(["aa1","bb2","dd4"])&&Directory.GetDirectories(cosmetics).Length==3);
  check("A new skin the app cannot show is not added and says why",!Directory.Exists(Path.Combine(cosmetics,"hh8"))&&MapPreparationAssetFiles.LeftOut(cosmetics,Build,Kit)["hh8"].Contains("cannot show it"));
  var lost=Wanted(MapPreparationAssets.Skins,List(("gg7","gone")));var none=await Service().RunAsync(lost,_=>{},CancellationToken.None);var tried=await Service().RunAsync(lost,_=>{},CancellationToken.None);
  check("When none can be made the reasons are kept, and another try starts anew",!none.Completed&&!none.Stopped&&none.Message.StartsWith("None of them could be made")&&MapPreparationAssetFiles.LeftOut(cosmetics,Build,Kit).ContainsKey("gg7")&&!Directory.Exists(Path.Combine(cosmetics,"gg7"))&&!tried.Completed&&tried.DetailsDirectory!=none.DetailsDirectory);
  var one=Wanted(MapPreparationAssets.Skins,List(("ee5","x")));var stopped=await Service().RunAsync(one,p=>{if(p.Message.StartsWith("Step 2 of 3"))full=true;},CancellationToken.None);full=false;
  var other=await Service().RunAsync(Wanted(MapPreparationAssets.Skins,List(("ff6","x"))),_=>{},CancellationToken.None);var resumed=await Service().RunAsync(one,_=>{},CancellationToken.None);
  check("A stopped run goes on only for the same skins",stopped.Stopped&&!stopped.Completed&&other.Completed&&other.DetailsDirectory!=stopped.DetailsDirectory&&resumed.Completed&&resumed.DetailsDirectory==stopped.DetailsDirectory&&File.Exists(Skin("ee5")));
 }
 // "Prepare this match": which parts, in which order, and what pausing and failing do.
 static async Task MatchAsync(string app,string work,string install,Action<string,bool> check)
 {
  using var cosmetics=JsonDocument.Parse("""
   {"asset_tuples":[{"key":"aa1","skin":"Gun_One_PrimaryAsset","level":"L","chroma":"C","class_path":"/Game/Gun","primary":"Gun_PrimaryAsset"},{"key":"bb2","skin":"Gun_Standard_PrimaryAsset","level":"L","chroma":"C"},
    {"key":"../up","skin":"Gun_Two_PrimaryAsset","level":"L","chroma":"C"},{"key":"cc3","skin":"Gun_Three_PrimaryAsset","level":"L","chroma":null},{"key":"dd4","skin":"/Game/Melee/Knife_Standard_PrimaryAsset","level":"L","chroma":"C","class_path":null}],
    "weapons":[{"appearance_states":[{"fields":{"charm":{"path":"Star"},"charm_level":{"path":"Star_Lv1"}}},{"fields":{"charm":{"path":"Star"},"charm_level":{"path":"Star_Lv1"}}},{"fields":{"charm":{"path":null},"charm_level":{"path":"Star_Lv1"}}},{"fields":{"charm":{"path":"Star"}}},{"fields":{}}]}]}
   """);
  var read=PreparationSkin.Read(cosmetics.RootElement);check("Skins are read from a replay's own list",read.Take(3).Select(s=>s.Key).SequenceEqual(["aa1","bb2","dd4"])&&!read[0].IsDefault&&read[1].IsPlainGun&&read[2] is{IsDefault:true,IsPlainGun:false});
  check("A skin is asked for with the weapon it was on",read[0] is{ClassPath:"/Game/Gun",Primary:"Gun_PrimaryAsset"}&&read[1] is{ClassPath:null,Primary:null}&&JsonDocument.Parse(PreparationSkin.List([read[0]])).RootElement.GetProperty("tuples")[0] is var asked&&asked.GetProperty("class_path").GetString()=="/Game/Gun"&&asked.GetProperty("primary").GetString()=="Gun_PrimaryAsset");
  check("Every gun buddy is asked for once, as a row without colours",read.Length==4&&read[3] is{IsBuddy:true,Skin:"Star",Level:"Star_Lv1",Chroma:""}&&read[3].Key==PreparationSkin.BuddyKey("Star","Star_Lv1")&&read[3].Key.Length==20&&!read[0].IsBuddy);
  var skins=read.Where(s=>!s.IsDefault&&!s.IsBuddy).ToArray();var tools=MapPreparationAssetFiles.Tools(app);var facts=new MatchFacts(install,("Corrode",Map),false,false,skins,false,false,tools);string Keys(IEnumerable<MatchStep> steps)=>string.Join(' ',steps.Select(s=>s.Key));
  var all=MapPreparationMatch.Steps(facts);check("A match needs its map, agents, skins, abilities and sounds, in this order",Keys(all)=="map agents skins effects sounds"&&all.All(s=>s.State==MatchStepState.Needed&&s.Selection is not null)&&all[0].Text=="About 350 MB"&&all[2].Name=="1 skin"&&all[2].Selection!.List!.Contains("aa1")&&all[4].Text=="About 250 MB"&&MapPreparationMatch.Summary(all)=="5 parts to prepare, about 2.8 GB.");
  var lacking=MapPreparationMatch.Steps(facts with{MapReady=true,Tools=new HashSet<string>(tools.Except(MapPreparationBundle.OptionalTools))});check("A part without its tool is off with a plain reason",lacking[0].State==MatchStepState.Ready&&lacking[1].State==MatchStepState.Needed&&lacking.Skip(2).All(s=>s.State==MatchStepState.Unavailable&&s.Selection is null&&s.Text.StartsWith("This copy of Director has no tool for")));
  check("Without the game or a read replay the parts say so",MapPreparationMatch.Steps(facts with{GameFound=false}).All(s=>s.State==MatchStepState.Unavailable&&s.Text=="VALORANT was not found on this PC.")&&MapPreparationMatch.Steps(facts with{Skins=null,Map=null}) is var unread&&unread[0].State==MatchStepState.Unavailable&&unread[2].Text=="The skins of this replay were not read.");
  check("Buddies and plain guns are named beside the skins",MapPreparationMatch.Steps(facts with{Skins=read})[2] is{Name:"1 skin",Text:"About 36 MB, with 1 gun buddy and 2 plain guns"}&&MapPreparationMatch.Steps(facts with{Skins=[read[3]]})[2] is{Name:"1 gun buddy",Text:"About 9 MB"});
  check("The sounds of a match are asked for with its effects and skins",MapPreparationMatch.Steps(facts with{SoundsList="{\"wanted\":1}"})[4] is{State:MatchStepState.Needed,Text:"About 800 MB",Selection.List:"{\"wanted\":1}"}&&all[4].Selection!.List is null);
  check("A match with everything has nothing to prepare",MapPreparationMatch.Summary(MapPreparationMatch.Steps(facts with{MapReady=true,AgentsReady=true,Skins=[],EffectsReady=true,SoundsReady=true}))=="Everything for this match is ready.");
  // What the installed game could not give: the reason instead of "to prepare" for ever, and another try when it is asked for.
  static MapPreparationAssetFiles.PreparedSet Set(string[] made,params (string Part,string Reason)[] unmade)=>new(Build,default,made.ToHashSet(),unmade.ToDictionary(u=>u.Part,u=>u.Reason));
  string? Why(string[] lacking,params MapPreparationAssetFiles.PreparedSet[] sets)=>MapPreparationMatch.WhyNot(lacking,sets,code=>code+"!")?.Text;
  check("A part is still to be made while no finished set tried what it lacks",Why(["Alpha"]) is null&&Why([],Set([],("Alpha","no picture"))) is null&&Why(["Alpha"],Set(["Alpha"]),Set([],("Alpha","no picture"))) is null);
  check("A part that could not be made says what it lacks and why",Why(["Alpha"],Set(["Beta"],("Alpha","no picture\r\n in it."))) =="Without Alpha!. No picture in it."&&Why(["Alpha","Beta"],Set([]))=="Without Alpha! and Beta!. Not found in the installed game."&&Why(["Alpha","Beta","Gamma","Delta","Epsilon"],Set([],("Alpha",new string('x',400)))) is { } many&&many.StartsWith("Without Alpha!, Beta!, Gamma! and 2 more. Xxx")&&many.EndsWith("xxx and so on, among other reasons.")&&many.Length<260);
  check("The spike is judged by the newest set: one that does not know it is made again, one that left it out says why",Why(["spike"],Set(["Alpha"]),Set([],("spike","no mesh"))) is null&&Why(["spike"],Set(["Alpha"],("spike","no mesh")),Set(["Alpha"]))=="Without the spike. No mesh."&&Why(["Beta","spike"],Set(["Alpha"],("spike","no mesh"),("Beta","no mesh")))=="Without Beta! and the spike. No mesh."&&Why(["Beta","spike"],Set(["Alpha"],("Beta","no mesh"))) is null);
  var partly=facts with{MapReady=true,Skins=[],SoundsReady=true,Unmade=[(skins[0],"It is not in this game version.")],Obstacles=new Dictionary<string,MatchObstacle>{["agents"]=new("Without Alpha!. No picture."),["effects"]=new("They do not fit.",false)}};
  var unfinished=MapPreparationMatch.Steps(partly);check("The reason stands where the size would be",unfinished[1] is{State:MatchStepState.Failed,Text:"Without Alpha!. No picture.",Selection:not null}&&unfinished[2] is{State:MatchStepState.Failed,Text:"Without 1 skin. It is not in this game version."}&&unfinished[2].Selection!.List!.Contains("aa1")&&unfinished[3] is{State:MatchStepState.Unavailable,Text:"They do not fit.",Selection:null}&&MapPreparationMatch.Summary(unfinished)=="3 parts are not complete."&&MapPreparationMatch.CanTryAgain(unfinished));
  check("A part that is ready has no obstacle",MapPreparationMatch.Steps(partly with{AgentsReady=true,EffectsReady=true,Unmade=[]}).All(s=>s.State==MatchStepState.Ready));
  var both=partly with{MapReady=false};check("What can still be made comes first",MapPreparationMatch.Summary(MapPreparationMatch.Steps(both))=="1 part to prepare, about 350 MB. 3 parts are not complete."&&!MapPreparationMatch.CanTryAgain(MapPreparationMatch.Steps(both)));
  async Task<(string Ran,IReadOnlyList<MatchStep> Steps,MapPreparationResult Result)> Tried(MatchFacts now,bool more,bool works=true){var tried=new List<string>();var (after,outcome)=await MapPreparationMatch.RunAsync(()=>MapPreparationMatch.Steps(now),(s,_,_)=>{tried.Add(s.NativePackage);return Task.FromResult(new MapPreparationResult(works,"said",null,null));},_=>{},CancellationToken.None,more);return (string.Join(' ',tried),after,outcome);}
  check("Only what is needed runs, also when trying again was asked for",(await Tried(both,true)).Ran==Map&&(await Tried(partly,false)) is{Ran:"",Result:{Completed:false,Skipped:true}});
  var second=await Tried(partly,true);check("Trying again runs each incomplete part once and still says what it lacks",second.Ran=="/Game/Characters /Game/Cosmetics"&&second.Result is{Completed:false,Skipped:true,Message:"Not ready: Agents and guns: Without Alpha!. No picture; Skins of this match: Without 1 skin. It is not in this game version; Abilities: They do not fit."}&&second.Steps[1].Text=="Without Alpha!. No picture.");
  check("A try that fails names its own reason",(await Tried(partly,true,false)) is{Result:{Completed:false,Skipped:false,Message:"Not made: Agents and guns: said; Skins of this match: said. Not ready: Abilities: They do not fit."}});
  var kept=Path.Combine(work,"packs","effects","generated-made-up");Directory.CreateDirectory(kept);File.WriteAllText(Path.Combine(kept,"effects-manifest.json"),"{\"schema\":\"mvm-effects-set-1\",\"game_version\":\""+Build+"\",\"agents\":[{\"code\":\"Alpha\"},{\"code\":\"Gamma\"}],\"left_out\":[{\"agent\":\"Alpha\",\"class\":\"Small\",\"reason\":\"a part\"},{\"agent\":\"Gamma\",\"class\":\"animations\",\"reason\":\"out of memory\"},{\"agent\":\"Beta\",\"class\":null,\"reason\":\"too little memory\"}]}");
  var known=MapPreparationAssetFiles.Sets(MapPreparationAssets.Effects,[Path.Combine(work,"packs")]);check("A finished set says which agents it lacks, not every missing class",known is[{Version:Build} only]&&only.Made.SetEquals(["Alpha"])&&only.Unmade is{Count:2}&&Why(["Beta"],only)=="Without Beta!. Too little memory."&&Why(["Gamma"],only)=="Without Gamma!. Out of memory.");Directory.Delete(Path.Combine(work,"packs"),true);
  check("Progress counts steps and parts",MapPreparationMatch.Fraction("Step 1 of 4: Read")==0&&MapPreparationMatch.Fraction("Step 3 of 4: Exporting part 2 of 2.")==0.625&&MapPreparationMatch.Fraction("Checking 3 of 4")==0);
  var ran=new List<string>();var (steps,result)=await MapPreparationMatch.RunAsync(()=>MapPreparationMatch.Steps(facts),(s,_,_)=>{ran.Add(s.NativePackage);return Task.FromResult(new MapPreparationResult(s.NativePackage!=MapPreparationAssets.Characters.Package,"said",null,null));},_=>{},CancellationToken.None);
  check("A part that cannot be made does not hold up the others",ran.SequenceEqual([Map,"/Game/Characters","/Game/Cosmetics","/Game/Effects","/Game/Audio"])&&!result.Completed&&!result.Stopped&&result.Message=="Not made: Agents and guns: said."&&steps.Count(s=>s.State==MatchStepState.Done)==4);
  // A replay that was not read, because there were no agents: once they are made it is read, and its map and skins are made in the same run.
  var isRead=false;var nowMade=new HashSet<string>();async Task<(string Ran,MapPreparationResult Result)> Fresh(string? why){isRead=false;nowMade.Clear();var order=new List<string>();var (_,outcome)=await MapPreparationMatch.RunAsync(()=>MapPreparationMatch.Steps(facts with{Map=isRead?("Corrode",Map):null,Unread=!isRead,Skins=isRead?skins:null,AgentsReady=nowMade.Contains("/Game/Characters")}),(s,_,_)=>{order.Add(s.NativePackage);nowMade.Add(s.NativePackage);return Task.FromResult(new MapPreparationResult(true,"said",null,null));},_=>{},CancellationToken.None,false,(say,_)=>{say("Reading the match");isRead=why is null;return Task.FromResult(why);});return (string.Join(' ',order),outcome);}
  check("The match is read after its agents are made, and then its map and skins are made",await Fresh(null) is{Ran:"/Game/Characters "+Map+" /Game/Cosmetics /Game/Effects /Game/Audio",Result:{Completed:true,Message:"Everything for this match is ready."}});
  check("A match that stays unread never ends as ready",await Fresh("Out of memory.") is{Ran:"/Game/Characters /Game/Effects /Game/Audio",Result:{Completed:false,Skipped:true,Message:"Not ready: Map: The map is known once the match is read; Skins of this match: The skins are known once the match is read. The match was not read: Out of memory."}});
  // The real runs, paused in the skins and started again.
  var service=new MapPreparationService(new(){AppRoot=app,WorkspaceRoot=work,GameRunning=()=>false,ResourceGate=()=>new(true),ValidateInventoryAsync=(_,_,_,_)=>Task.CompletedTask,ValidateAssetsAsync=(assets,folder,build,token)=>assets==MapPreparationAssets.Characters?Task.FromResult("All agents"):MapPreparationAssetFiles.ValidateAsync(assets,folder,build,token)});
  bool Has(string folder)=>Directory.Exists(Path.Combine(work,"packs",folder))&&Directory.GetDirectories(Path.Combine(work,"packs",folder)).Length>0;
  IReadOnlyList<MatchStep> Look()=>MapPreparationMatch.Steps(facts with{MapReady=Has("maps"),AgentsReady=Has("characters"),Skins=Has("cosmetics")?[]:skins,EffectsReady=Has("effects"),SoundsReady=Has("audio")});
  using var pause=new CancellationTokenSource();var progress=0d;
  var (paused,first)=await MapPreparationMatch.RunAsync(Look,service.RunAsync,s=>{progress=Math.Max(progress,s[0].Progress);if(s[2].State==MatchStepState.Working&&s[2].Text.StartsWith("Step 2 of 3"))pause.Cancel();},pause.Token);
  check("Pausing keeps the finished parts",first.Stopped&&!first.Completed&&string.Join(' ',paused.Select(s=>s.State))=="Done Done Paused Needed Needed"&&Has("maps")&&Has("characters")&&!Has("cosmetics")&&progress==1);
  var again=new List<string>();var (done,last)=await MapPreparationMatch.RunAsync(Look,(s,p,t)=>{again.Add(s.NativePackage);return service.RunAsync(s,p,t);},_=>{},CancellationToken.None);if(!last.Completed)Console.WriteLine(last.Message);
  check("Going on makes only what is left",last.Completed&&last.Message=="Everything for this match is ready."&&again.SequenceEqual(["/Game/Cosmetics","/Game/Effects","/Game/Audio"])&&done.All(s=>s.State is MatchStepState.Ready or MatchStepState.Done)&&Directory.GetDirectories(Path.Combine(work,".map-preparation")).Length==5);
  // Optional step selection (fast-start): map and agents are core; skins, abilities and sounds can be skipped cleanly.
  check("Map and agents are core; skins, abilities and sounds are optional",!MapPreparationMatch.IsOptional("map")&&!MapPreparationMatch.IsOptional("agents")&&MapPreparationMatch.IsOptional("skins")&&MapPreparationMatch.IsOptional("effects")&&MapPreparationMatch.IsOptional("sounds"));
  var mapOnlyFacts=facts with{AgentsReady=true};var mapOnlySteps=MapPreparationMatch.Steps(mapOnlyFacts);
  check("Skipping optional parts updates summary and never skips core parts",
   MapPreparationMatch.Summary(mapOnlySteps,s=>!MapPreparationMatch.IsOptional(s))=="1 part to prepare, about 350 MB. (3 optional parts skipped — you can add them later.)"&&
   MapPreparationMatch.Summary(mapOnlySteps,_=>false)=="1 part to prepare, about 350 MB. (3 optional parts skipped — you can add them later.)"&&
   MapPreparationMatch.Summary(MapPreparationMatch.Steps(facts with{MapReady=true,AgentsReady=true,EffectsReady=true,SoundsReady=true}),s=>s.Key!="skins")=="Ready to open. (1 optional part skipped — you can add it later.)");
  var fastRan=new List<string>();var (fastSteps,fastResult)=await MapPreparationMatch.RunAsync(()=>MapPreparationMatch.Steps(mapOnlyFacts),(s,_,_)=>{fastRan.Add(s.NativePackage);return Task.FromResult(new MapPreparationResult(true,"Ready",null,null));},_=>{},CancellationToken.None,include:s=>!MapPreparationMatch.IsOptional(s));
  check("Fast-start runs only core steps and completes without failing or pausing skipped optional parts",
   fastRan.SequenceEqual([Map])&&fastResult.Completed&&fastResult.Skipped&&fastResult.Message=="Ready to open. (3 optional parts skipped — you can add them later.)"&&
   fastSteps[0].State==MatchStepState.Done&&fastSteps[1].State==MatchStepState.Ready&&fastSteps.Skip(2).All(s=>s.State==MatchStepState.Needed));
  var partialRan=new List<string>();var (partialSteps,partialResult)=await MapPreparationMatch.RunAsync(()=>MapPreparationMatch.Steps(facts),(s,_,_)=>{partialRan.Add(s.NativePackage);return Task.FromResult(new MapPreparationResult(true,"Ready",null,null));},_=>{},CancellationToken.None,include:s=>s.Key=="skins");
  check("Partial optional selection runs core plus chosen optional parts only",
   partialRan.SequenceEqual([Map,"/Game/Characters","/Game/Cosmetics"])&&partialResult.Completed&&partialResult.Message=="Ready to open. (2 optional parts skipped — you can add them later.)"&&
   partialSteps[2].State==MatchStepState.Done&&partialSteps[3].State==MatchStepState.Needed&&partialSteps[4].State==MatchStepState.Needed);
  var coreFailRan=new List<string>();var (_,coreFailResult)=await MapPreparationMatch.RunAsync(()=>MapPreparationMatch.Steps(mapOnlyFacts),(s,_,_)=>{coreFailRan.Add(s.NativePackage);return Task.FromResult(new MapPreparationResult(false,"disk full",null,null));},_=>{},CancellationToken.None,include:s=>!MapPreparationMatch.IsOptional(s));
  check("Core failure during fast-start fails cleanly without blaming skipped optional parts",
   coreFailRan.SequenceEqual([Map])&&!coreFailResult.Completed&&!coreFailResult.Skipped&&coreFailResult.Message=="Not made: Corrode: disk full.");
  var failedAgentsWithOptional=MapPreparationMatch.Steps(facts with{MapReady=true,Obstacles=new Dictionary<string,MatchObstacle>{["agents"]=new("Without Alpha. No mesh.")}});
  check("CanTryAgain respects optional selection",!MapPreparationMatch.CanTryAgain(failedAgentsWithOptional)&&MapPreparationMatch.CanTryAgain(failedAgentsWithOptional,s=>!MapPreparationMatch.IsOptional(s)));
  var matchSounds=MapPreparationMatch.Steps(facts with{BaseSoundsReady=true,SoundsReady=false,SoundsList="{}"})[4];
  check("When base sounds are ready and match-specific sounds remain, the step is clearly labelled Match sounds",matchSounds is{Key:"sounds",Name:"Match sounds",State:MatchStepState.Needed,Megabytes:550}&&matchSounds.Text.Contains("base gun sounds ready",StringComparison.OrdinalIgnoreCase));
 }
 sealed record GamePaths(string Folder){internal string Executable=>Path.Combine(Folder,"ShooterGame","Binaries","Win64","VALORANT-Win64-Shipping.exe");internal string Paks=>Path.Combine(Folder,"ShooterGame","Content","Paks");}
}
