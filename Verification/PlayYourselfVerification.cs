using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace ValorantMvm;

// CPU-only checks of Play yourself: the request, the status file, finding the player, listing takes and the single instance.
static class PlayYourselfVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool okay,string name){if(!okay)throw new InvalidOperationException(name);checks.Add(name);}
  var root=Path.Combine(Path.GetTempPath(),"play-yourself-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
  var old=(PlayYourself.TakesFolder,PlayYourself.DataFolder,PlayYourself.PlayerRegistration,PlayYourself.OldPlayerRegistration);
  try
  {
   PlayYourself.TakesFolder=Path.Combine(root,"Tåkes folder");PlayYourself.DataFolder=Path.Combine(root,"data");PlayYourself.PlayerRegistration=Path.Combine(root,"player","install.json");PlayYourself.OldPlayerRegistration=Path.Combine(root,"older","install.json");
   // finding the player
   var app=Path.Combine(root,"app");Directory.CreateDirectory(Path.Combine(app,"play"));
   Require(PlayYourself.FindPlayer(app) is null,"Without val-sim nothing is offered");
   var installed=Path.Combine(root,"player",PlayYourself.PlayerExe);Directory.CreateDirectory(Path.GetDirectoryName(installed)!);File.WriteAllText(installed,"x");
   void Register(string schema,params string[] protocols)=>File.WriteAllText(PlayYourself.PlayerRegistration,new JsonObject{["schema"]=schema,["exe"]=installed,["protocols"]=new JsonArray([..protocols.Select(p=>(JsonNode)p)])}.ToJsonString());
   Register("other-1",PlayYourself.RequestSchema);Require(PlayYourself.FindPlayer(app) is null,"An unknown registration is ignored");
   Register(PlayYourself.InstallSchema,"director-play-request-0");Require(PlayYourself.FindPlayer(app) is null,"A player that can't read the request is not offered");
   Register(PlayYourself.InstallSchema,PlayYourself.RequestSchema);Require(PlayYourself.FindPlayer(app)==installed,"The registered player is found");
   var picked=Path.Combine(root,"picked",PlayYourself.PlayerExe);Directory.CreateDirectory(Path.GetDirectoryName(picked)!);File.WriteAllText(picked,"x");PlayYourself.ChoosePlayer(picked);
   PlayYourself.Save("map","Triad");Require(PlayYourself.FindPlayer(app)==picked&&PlayYourself.Setting("map")=="Triad","A located player wins over the registration and settings are kept side by side");
   File.Delete(picked);Require(PlayYourself.FindPlayer(app)==installed,"A located player that is gone falls back to the registration");
   File.WriteAllText(PlayYourself.PlayerRegistration,"{broken");Require(PlayYourself.FindPlayer(app) is null,"A damaged registration is ignored");
   var older=Path.Combine(root,"older",PlayYourself.OldPlayerExe);Directory.CreateDirectory(Path.GetDirectoryName(older)!);File.WriteAllText(older,"x");
   File.WriteAllText(PlayYourself.OldPlayerRegistration,new JsonObject{["schema"]=PlayYourself.InstallSchema,["exe"]=older,["protocols"]=new JsonArray(PlayYourself.RequestSchema)}.ToJsonString());Require(PlayYourself.FindPlayer(app)==older,"A copy registered under the old name is still found");
   Register(PlayYourself.InstallSchema,PlayYourself.RequestSchema);Require(PlayYourself.FindPlayer(app)==installed,"The registration under the new name comes first");
   var oldBundled=Path.Combine(app,"play",PlayYourself.OldPlayerExe);File.WriteAllText(oldBundled,"x");Require(PlayYourself.FindPlayer(app)==oldBundled,"A shipped copy with the old name is still found");
   var bundled=Path.Combine(app,"play",PlayYourself.PlayerExe);File.WriteAllText(bundled,"x");Require(PlayYourself.FindPlayer(app)==bundled,"The player shipped with the app comes first");
   PlayYourself.RegisterThisApp(@"C:\Director\Valorant-Director.exe");using(var mine=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"data","install.json"))))Require(mine.RootElement.GetProperty("schema").GetString()==PlayYourself.InstallSchema&&mine.RootElement.GetProperty("exe").GetString()==@"C:\Director\Valorant-Director.exe","This app registers itself for val-sim");
   // the request
   var start=PlayStart.FromCamera(new CameraPose(1200,-300,540,0,10,0,90));Require(Math.Abs(start.Yaw-90)<1e-9&&Math.Abs(start.Z-378)<1e-9&&start is {X:1200,Y:-300,Pitch:10},"A camera facing +Y starts a player facing +Y, with the feet below the lens");
   var turned=PlayStart.FromCamera(new CameraPose(0,0,0,-90,-89,0,90));Require(Math.Abs(Math.Abs(turned.Yaw)-180)<1e-9&&turned.Pitch==-87,"Turning the camera left turns the player left, and a view straight down stays playable");
   var map=new MapPack{Codename="Triad",Name="Haven",BuiltIn=false,Placeholder=false,ScenePath=Path.Combine(root,"scene.glb"),SceneSha256=new string('a',64),ManifestPath=Path.Combine(root,"map-manifest.json"),ManifestSha256=new string('b',64)};
   var status=Path.Combine(root,"status.json");var id=Guid.NewGuid().ToString("N");var request=PlayYourself.Request(id,map,start,"Wushu",null,status,app);
   Require((string?)request["schema"]==PlayYourself.RequestSchema&&(string?)request["map"]!["codename"]=="Triad"&&(string?)request["map"]!["manifest_sha256"]==new string('b',64)&&(double)request["start"]!["yaw"]! ==start.Yaw&&request["start"]!["position_cm"]!.AsArray().Count==3&&(string?)request["agent"]=="Wushu"&&request["weapon"] is null&&(string?)request["app_root"]==app&&(bool)request["return_to_director"]!,"The request names the map, the start and the folders");
   // a session
   Directory.CreateDirectory(PlayYourself.TakesFolder);var take=Path.Combine(PlayYourself.TakesFolder,"First run.take.json");File.WriteAllBytes(take,TakeImportVerification.Take());
   void Status(string state,string useId,params string[] takes)=>File.WriteAllText(status,new JsonObject{["schema"]=PlayYourself.StatusSchema,["id"]=useId,["state"]=state,["message"]="",["takes"]=new JsonArray([..takes.Select(t=>(JsonNode)new JsonObject{["path"]=t})])}.ToJsonString());
   Process Wait(int seconds)=>Process.Start(new ProcessStartInfo("ping.exe",$"-n {seconds+1} 127.0.0.1"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true})!;
   bool Until(Func<bool> done){var clock=Stopwatch.StartNew();while(clock.Elapsed<TimeSpan.FromSeconds(20)){if(done())return true;Thread.Sleep(50);}return false;}
   using(var process=new PlaySession(id,map,status,Wait(5)))
   {
    var events=0;process.Changed+=_=>Interlocked.Increment(ref events);
    Status("playing",Guid.NewGuid().ToString("N"));Thread.Sleep(900);Require(process.State==PlayState.Starting,"Another session's status is ignored");
    Status("playing",id,take,@"C:\Windows\win.ini",Path.Combine(root,"elsewhere.take.json"));Require(Until(()=>process.State==PlayState.Playing&&process.NewTakes.Count==1)&&process.NewTakes[0]==take,"Only takes in the takes folder are picked up");
    Require(Until(()=>process.State==PlayState.Closed)&&events>=2,"The session ends with its process, even without a last status");
   }
   using(var process=new PlaySession(Guid.NewGuid().ToString("N"),map,Path.Combine(root,"none.json"),Wait(0)))Require(Until(()=>process.State==PlayState.Failed)&&process.Message.Length>0,"A player that closes at once is reported");
   // takes
   var second=Path.Combine(PlayYourself.TakesFolder,"Second.take.json");File.WriteAllBytes(second,TakeImportVerification.Take(4));File.SetLastWriteTimeUtc(take,DateTime.UtcNow.AddMinutes(-5));File.WriteAllText(Path.Combine(PlayYourself.TakesFolder,"Broken.take.json"),"{");
   var takes=PlayYourself.Takes();Require(takes.Count==2&&takes[0].Name=="Second"&&takes[0].Seconds==4&&takes[1] is {Seconds:8,MapName:"Haven"},"Takes are listed newest first with map and length; damaged files are left out");
   // one instance
   var name="ValorantDirectorCheck-"+Guid.NewGuid().ToString("N");using(var first=SingleInstance.Claim(null,name)!)
   {
    var got=new System.Collections.Concurrent.BlockingCollection<string>();first.Listen(p=>got.Add(p??""));
    Require(SingleInstance.Claim(take,name) is null&&got.TryTake(out var one,3000)&&one==take,"A second start hands its file to the first");
    Require(SingleInstance.Claim(null,name) is null&&got.TryTake(out var none,3000)&&none=="","A second start without a file only brings the first forward");
    Require(SingleInstance.Claim(@"C:\Windows\notepad.exe",name) is null&&got.TryTake(out var other,3000)&&other=="","Files the app can't open are not passed on");
   }
   using(var silent=SingleInstance.Claim(null,name+"b")!){using var next=SingleInstance.Claim(null,name+"b",400);Require(next is not null,"A first copy that does not answer never blocks a new start");}
   return checks;
  }
  finally{(PlayYourself.TakesFolder,PlayYourself.DataFolder,PlayYourself.PlayerRegistration,PlayYourself.OldPlayerRegistration)=old;try{Directory.Delete(root,true);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){}}
 }
 // Off-screen pictures of Home and the Play page with generated takes and this PC's installed maps.
 internal static async Task CaptureAsync(string folder)
 {
  folder=Path.GetFullPath(folder);if(Directory.Exists(folder)||!NativePlacement.Offscreen)throw new InvalidOperationException("Use a new folder and MVM_OFFSCREEN=1.");Directory.CreateDirectory(folder);
  PlayYourself.TakesFolder=Path.Combine(folder,"sandbox","Takes");PlayYourself.DataFolder=Path.Combine(folder,"sandbox","data");Directory.CreateDirectory(PlayYourself.TakesFolder);
  var player=Path.Combine(folder,"sandbox",PlayYourself.PlayerExe);File.WriteAllText(player,"x");PlayYourself.ChoosePlayer(player);PlayYourself.Save("agent","Wushu");
  foreach(var (name,seconds) in new[]{("Haven long push",32),("One tap from garage",9),("Bhop route",21)})File.WriteAllBytes(Path.Combine(PlayYourself.TakesFolder,name+SourceTakeFile.Extension),TakeImportVerification.Take(seconds));
  LoaderLaunch.Store=new CineProjectStore(Path.Combine(folder,"sandbox","Projects"),Path.Combine(folder,"sandbox","recent.json"));
  async Task Shot(string name)=>await LoaderLaunch.OnLoaderAsync(w=>{w.Capture(Path.Combine(folder,name));return 0;});
  var choice=LoaderLaunch.ShowAsync(StudioLauncher.Cards(),StudioLauncher.Inspect);
  for(var i=0;i<100&&await LoaderLaunch.OnLoaderAsync(w=>w.PageName)!="home";i++)await Task.Delay(100);await Task.Delay(3000);await Shot("home.png");
  await LoaderLaunch.OnLoaderAsync(w=>{w.Press("play-yourself");return 0;});await Task.Delay(2500);await Shot("play.png");
  await LoaderLaunch.OnLoaderAsync(w=>{w.ShowPlay(new("Triad",new(0,0,0,0,0),"Smonk"));return 0;});await Task.Delay(2500);await Shot("play-from-editor.png");
  File.WriteAllText(Path.Combine(folder,"state.json"),JsonSerializer.Serialize(await LoaderLaunch.OnLoaderAsync(w=>new{w.PageName,w.PlayStatusText,Takes=w.TakesShown})));
  await LoaderLaunch.OnLoaderAsync(w=>{w.Close();return 0;});await choice;
 }
}
