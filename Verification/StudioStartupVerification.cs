using System.Text.Json;
using System.Windows;
namespace ValorantMvm;
// --verify-studio-startup <new-dir>: the real launch flow off-screen with a sandboxed project store. Start screen -> New project ->
// name + Create -> loading screen -> studio editor (first GPU frame) -> the project exists on disk and in Recent -> File > Close project
// -> back on the start screen -> closing the start screen exits. Driven through the loader's own named controls.
static class StudioStartupVerification
{
 public static async Task RunAsync(string root)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Startup-flow output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));LoaderLaunch.Store=store;Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
  var exited=new TaskCompletionSource<int>();var marks=new List<string>();Action<string,double> onMark=(s,t)=>{lock(marks)marks.Add(s);};InitProfile.Marked+=onMark;
  async Task<string> Page(){for(var i=0;i<200;i++){try{return await LoaderLaunch.OnLoaderAsync(w=>w.PageName);}catch(InvalidOperationException){await Task.Delay(50);}}throw new TimeoutException("The start screen did not open.");}
  async Task WaitPage(string name){for(var i=0;i<200&&await Page()!=name;i++)await Task.Delay(50);Require(await Page()==name,"Start screen shows the "+name+" page");}
  string? opened=null;double firstFrameS=0;var arranged=StudioLayout.Default with{Left=290,Timeline=300,Page="scene",Folded=["PlayersPart"]};var watch=System.Diagnostics.Stopwatch.StartNew();
  var flow=StudioStartup.RunAsync(Application.Current,null,code=>exited.TrySetResult(code),async w=>
  {
   firstFrameS=watch.Elapsed.TotalSeconds;opened=w.Session?.PathName;
   Require(w.Gpu.RenderCallbacks>=2&&w.Session is not null&&w.Project.Name=="Startup check","The editor opens on the new project after its first GPU frame");
   Require(File.Exists(w.Session!.PathName),"The new project file exists on disk before any edit");
   Require(store.Recent().Any(r=>string.Equals(Path.GetFullPath(r.Path),Path.GetFullPath(w.Session.PathName),StringComparison.OrdinalIgnoreCase)),"The new project is in Recent");
   Require(!LoaderLaunch.IsOpen||await Page()!="loading","The loading screen has finished");
   await Task.Delay(300);w.ApplyLayout(arranged);w.CloseToStartForChecks();
  });
  await WaitPage("home");await LoaderLaunch.OnLoaderAsync(w=>{w.Press("new-project");return 0;});await WaitPage("new");
  await LoaderLaunch.OnLoaderAsync(w=>{w.SetField("name","Startup check");w.Press("create");return 0;});
  for(var i=0;i<1200&&opened is null;i++)await Task.Delay(50);Require(opened is not null,"Create on the start screen leads into the studio editor");
  await WaitPage("home");Require(!exited.Task.IsCompleted,"File > Close project returns to the start screen instead of exiting");StudioLayouts.Load();Require(StudioLayouts.Last.LooksLike(arranged),"Closing the window keeps its arrangement for the next one");
  await LoaderLaunch.OnLoaderAsync(w=>{w.Close();return 0;});var code=await exited.Task.WaitAsync(TimeSpan.FromSeconds(20));Require(code==0,"Closing the start screen exits the app");
  await flow.WaitAsync(TimeSpan.FromSeconds(20));InitProfile.Marked-=onMark;
  string[] seen;lock(marks)seen=[..marks];Require(seen.Contains("scene loaded")&&seen.Contains("match data loaded")&&seen.Contains("first frame"),"The loading screen received the real progress marks");
  File.WriteAllText(Path.Combine(root,"studio-startup-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,FirstFrameSeconds=Math.Round(firstFrameS,2),Marks=seen,Scope="Off-screen; the loader's named controls are pressed in code (no physical mouse). Window chrome, drag and the hidden cursor are not tested."},new JsonSerializerOptions{WriteIndented=true}));
 }
}
