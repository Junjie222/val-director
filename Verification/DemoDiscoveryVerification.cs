using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// CPU/file-system and loader-only checks. Test writes stay in the new evidence directory, never in VALORANT's folder.
static class DemoDiscoveryVerification
{
 internal static async Task RunAsync(string output)
 {
  if(Directory.Exists(output))throw new IOException("Use a new evidence directory.");
  Directory.CreateDirectory(output);var checks=new List<object>();var root=Path.Combine(output,"fixture-demos");Directory.CreateDirectory(root);
  void Check(bool ok,string name,object? detail=null){checks.Add(new{Name=name,Passed=ok,Detail=detail});File.WriteAllText(Path.Combine(output,"demo-discovery.json"),JsonSerializer.Serialize(new{Passed=checks.All(c=>(bool)c.GetType().GetProperty("Passed")!.GetValue(c)!),Count=checks.Count,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));if(!ok)throw new InvalidOperationException(name);}
  var reads=0;var active=0;var peak=0;var thread=Environment.CurrentManagedThreadId;var workerOnly=true;
  DemoInfo Inspect(string path)
  {
   var n=Interlocked.Increment(ref active);peak=Math.Max(peak,n);workerOnly&=Environment.CurrentManagedThreadId!=thread;
   try{Interlocked.Increment(ref reads);if(Path.GetFileName(path)=="concurrent.vrf")Thread.Sleep(35);using var stream=File.OpenRead(path);var sha=Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();return new(path,Path.GetFileName(path),"Fixture replay",[],true,null){Sha256=sha};}
   finally{Interlocked.Decrement(ref active);}
  }
  var a=Path.Combine(root,"first.vrf");await File.WriteAllTextAsync(a,"first recorded replay");await File.WriteAllTextAsync(Path.Combine(root,"ignore.txt"),"not a replay");
  using var discovery=new DemoDiscovery(root,Inspect,TimeSpan.FromMilliseconds(40));
  var initial=await discovery.ScanOnceAsync();
  Check(initial.Demos.Count==1&&initial.Demos[0].InspectionPending&&reads==0,"Initial scan lists a replay immediately without hashing an unsettled file");
  var stable=await discovery.ScanOnceAsync();Check(stable.Demos.Single().Supported&&reads==1&&workerOnly,"Stable replay is inspected on a worker thread",new{UiThread=thread,WorkerOnly=workerOnly});
  for(var i=0;i<4;i++)await discovery.ScanOnceAsync();Check(reads==1,"Unchanged metadata avoids repeated replay hashing",reads);
  await File.AppendAllTextAsync(a," changed");var changing=await discovery.ScanOnceAsync();Check(changing.Demos.Single().InspectionPending&&reads==1,"Changed file is debounced before reinspection");
  stable=await discovery.ScanOnceAsync();Check(stable.Demos.Single().Supported&&reads==2,"Changed stable replay is re-inspected");
  var b=Path.Combine(root,"added.VRF");await File.WriteAllTextAsync(b,"second replay");await discovery.ScanOnceAsync();var added=await discovery.ScanOnceAsync();Check(added.Demos.Count==2&&reads==3,"New replay is discovered case-insensitively; unchanged replay stays cached");
  var renamed=Path.Combine(root,"renamed.vrf");File.Move(b,renamed);await discovery.ScanOnceAsync();var rename=await discovery.ScanOnceAsync();Check(rename.Demos.Any(d=>d.Path==renamed)&&rename.Demos.All(d=>d.Path!=b),"Rename removes the old path and discovers the new path");
  File.Delete(a);var deleted=await discovery.ScanOnceAsync();Check(deleted.Demos.Count==1&&deleted.Demos[0].Path==renamed,"Deletion removes the actual file entry");
  var actual=deleted.Demos[0];var bundle=actual with{Path=Path.Combine(output,"bundled.vrf")};var manual=actual with{Path=Path.Combine(output,"manual.vrf")};
  var merged=DemoDiscovery.Merge([actual],[manual],[bundle]);Check(merged.Count==1&&merged[0].Path==renamed,"SHA dedup prefers the actual VALORANT file over manual and bundled copies");
  Check(DemoDiscovery.Merge([],[],[bundle]).Single()==bundle,"Bundled ready replay remains a fallback when its actual counterpart is absent");
  Check(DemoDiscovery.Select(merged,bundle)==actual,"Selection follows matching replay identity when its preferred path changes");
  var missing=Path.Combine(output,"missing");using var absent=new DemoDiscovery(missing,Inspect,TimeSpan.FromMilliseconds(40));var noFolder=await absent.ScanOnceAsync();Check(noFolder.Demos.Count==0&&noFolder.Status.Contains("not found",StringComparison.OrdinalIgnoreCase),"Missing demo folder is harmless and clearly reported");
  Directory.CreateDirectory(missing);await File.WriteAllTextAsync(Path.Combine(missing,"late.vrf"),"late");await absent.ScanOnceAsync();Check((await absent.ScanOnceAsync()).Demos.Single().Supported,"Folder appearing after startup is discovered");
  var locked=Path.Combine(root,"locked.vrf");await File.WriteAllTextAsync(locked,"locked replay");await discovery.ScanOnceAsync();
  using(var held=new FileStream(locked,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){var waiting=await discovery.ScanOnceAsync();Check(waiting.Demos.Single(d=>d.Path==locked).InspectionPending,"Locked file is pending rather than a crash or permanently unsupported");}
  await Task.Delay(100);var retry=await discovery.ScanOnceAsync();Check(retry.Demos.Single(d=>d.Path==locked).Supported,"Transient read failure retries even when metadata is unchanged");
  var blockedFolder=Path.Combine(output,"folder-is-a-file");await File.WriteAllTextAsync(blockedFolder,"not a directory");using var blocked=new DemoDiscovery(blockedFolder,Inspect,TimeSpan.FromMilliseconds(40));Check((await blocked.ScanOnceAsync()).Demos.Count==0,"An unavailable folder does not crash discovery");
  var c=Path.Combine(root,"concurrent.vrf");await File.WriteAllTextAsync(c,"three");await discovery.ScanOnceAsync();await Task.WhenAll(Enumerable.Range(0,8).Select(_=>discovery.ScanOnceAsync()));Check(peak==1,"Concurrent scan requests never overlap inspection",peak);
  var events=0;var stopped=new DemoDiscovery(root,Inspect,TimeSpan.FromMilliseconds(40));stopped.Changed+=_=>Interlocked.Increment(ref events);stopped.Start();await Task.Delay(160);stopped.Dispose();var countAtStop=events;await Task.Delay(150);Check(events==countAtStop,"Disposal stops polling and suppresses later callbacks",events);
  var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);using var release=new ManualResetEventSlim();var afterDispose=0;
  using(var draining=new DemoDiscovery(root,p=>{entered.TrySetResult();release.Wait();return Inspect(p);},TimeSpan.FromMilliseconds(40)))
  {
   await draining.ScanOnceAsync();draining.Changed+=_=>afterDispose++;var inFlight=draining.ScanOnceAsync();await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));draining.Dispose();release.Set();await inFlight;Check(afterDispose==0,"Closing during an in-flight inspection cannot publish into a disposed loader",afterDispose);
  }
  await VerifyLoaderAsync(output,root,Inspect,Check);
  // Actual folder is read-only here. This checks production pack matching and actual-path preference, not decoding.
  if(Directory.Exists(DemoDiscovery.DefaultFolder))
  {
   var cards=await Task.Run(StudioLauncher.Cards);using var real=new DemoDiscovery(DemoDiscovery.DefaultFolder,StudioLauncher.Inspect,TimeSpan.FromSeconds(1));await real.ScanOnceAsync();var snapshot=await real.ScanOnceAsync();var mergedReal=DemoDiscovery.Merge(snapshot.Demos,[],cards);
   Check(snapshot.Demos.Count>0&&snapshot.Demos.All(d=>!d.InspectionPending),"Actual VALORANT folder is read and inspected without test writes",snapshot.Demos.Select(d=>new{d.Path,d.Supported,d.Sha256,d.UnsupportedReason}).ToArray());
   Check(snapshot.Demos.Where(d=>d.Supported).All(d=>mergedReal.Any(m=>m.Path==d.Path))&&mergedReal.Where(d=>d.Sha256 is not null).GroupBy(d=>d.Sha256).All(g=>g.Count()==1),"Production cards deduplicate prepared copies and prefer actual demo paths",mergedReal.Select(d=>new{d.Path,d.Supported}).ToArray());
   await VerifyRealLoaderAsync(output,cards,snapshot.Demos,Check);
   var source=ReplayPacks.Pearl;var noCopy=new ReplayPack{Id=source.Id,Title=source.Title,ReplaySha256=source.ReplaySha256,ReplayBytes=source.ReplayBytes,Build=source.Build,DurationMs=source.DurationMs,MapCodename=source.MapCodename,MapName=source.MapName,ReplayPath=Path.Combine(output,"missing-bundled-copy.vrf"),BuiltIn=source.BuiltIn,MatchDirectory=source.MatchDirectory,MatchDataSha256=source.MatchDataSha256,TracksSha256=source.TracksSha256,GunfireSha256=source.GunfireSha256,ManifestSha256=source.ManifestSha256,Counts=source.Counts};
   var actualPearl=snapshot.Demos.Single(d=>d.Sha256==source.ReplaySha256);var actualCard=StudioLauncher.Card(noCopy,actualPearl.Path);
   Check(actualCard.Supported&&actualCard.Path==actualPearl.Path&&actualCard.Facts.Single(f=>f.Label=="File").Value==actualPearl.Facts.Single(f=>f.Label=="File").Value,"Actual known replay readiness and size do not depend on the bundled VRF copy",new{actualCard.Supported,actualCard.Path,actualCard.UnsupportedReason});
  }
 }
 static async Task VerifyRealLoaderAsync(string output,List<DemoInfo> cards,IReadOnlyList<DemoInfo> actual,Action<bool,string,object?> check)
 {
  var oldStore=LoaderLaunch.Store;LoaderLaunch.Store=new CineProjectStore(Path.Combine(output,"real-ui-projects"),Path.Combine(output,"real-ui-recents.json"));
  var window=new LoaderWindow{Left=-15000,Top=-15000,ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=System.Windows.WindowStartupLocation.Manual};
  try
  {
   window.SetDemos(cards,StudioLauncher.Inspect,true);window.Show();window.Press("new-project");window.SetField("name","Preserve selected bundled Pearl");var original=window.SelectedDemo!;
   // An installed match whose replay is not in the game's folder stays in the list; every other installed copy gives way to the file there.
   var expected=DemoDiscovery.Merge(actual,[],cards);
   for(var i=0;i<120&&(window.Demos.Any(d=>d.InspectionPending)||window.Demos.Any(d=>!expected.Any(a=>a.Path==d.Path)));i++)await Task.Delay(25);
   check(window.Demos.Count==expected.Count&&window.Demos.All(d=>expected.Any(a=>a.Path==d.Path))&&actual.All(a=>window.Demos.Any(d=>d.Path==a.Path)),"Actual startup shows all local VRFs and removes duplicate bundled cards",window.Demos.Select(d=>new{d.Path,d.Supported}).ToArray());
   check(window.SelectedDemo?.Sha256==original.Sha256&&window.SelectedDemo?.Path!=original.Path&&window.PageName=="new"&&window.FieldText("name")=="Preserve selected bundled Pearl","Bundled-to-actual replacement preserves the selected replay and active form",window.SelectedDemo?.Path);
   window.Press("back");await Task.Delay(1200);window.Capture(Path.Combine(output,"actual-demos-home.png"));check(window.DemoStatusText==DemoInfo.Count(expected)&&expected.All(d=>window.Demos.Any(x=>x.Path==d.Path)),"Home counts every replay, the ones that are not ready too",window.DemoStatusText);
  }
  finally{window.Close();LoaderLaunch.Store=oldStore;}
 }
 static async Task VerifyLoaderAsync(string output,string root,Func<string,DemoInfo> inspect,Action<bool,string,object?> check)
 {
  var oldStore=LoaderLaunch.Store;LoaderLaunch.Store=new CineProjectStore(Path.Combine(output,"projects"),Path.Combine(output,"recents.json"));
  var window=new LoaderWindow{DiscoveryFolderOverride=root,DiscoveryPollInterval=TimeSpan.FromMilliseconds(40),Left=-15000,Top=-15000,ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=System.Windows.WindowStartupLocation.Manual};
  async Task Until(Func<bool> predicate){for(var i=0;i<120&&!predicate();i++)await Task.Delay(25);if(!predicate())throw new InvalidOperationException("Loader discovery did not settle.");}
  try
  {
   window.SetDemos([],inspect,true);window.Show();await Until(()=>window.Demos.Count==3&&window.Demos.All(d=>d.Supported));check(window.PageName=="home","Loader startup populates actual demo cards without navigating away",window.Demos.Select(d=>d.Path).ToArray());
   window.Press("new-project");window.SetField("name","Keep my project name");var selected=window.SelectedDemo;var extra=Path.Combine(root,"while-open.vrf");await File.WriteAllTextAsync(extra,"new while open");await Until(()=>window.Demos.Count==4&&window.Demos.All(d=>d.Supported));
   check(window.PageName=="new"&&window.SelectedDemo?.Path==selected?.Path&&window.FieldText("name")=="Keep my project name","Background refresh preserves page, selection, and typed project fields",window.PageName);
   var moved=Path.Combine(root,"selected-renamed.vrf");File.Move(selected!.Path,moved);await Until(()=>window.SelectedDemo?.Path==moved);check(window.PageName=="new"&&window.FieldText("name")=="Keep my project name","Selected replay rename follows its SHA identity without losing the new-project form",window.SelectedDemo?.Path);
   var external=Path.Combine(output,"browsed.vrf");await File.WriteAllTextAsync(external,"manual remains");window.Press("back");await window.AddDemoAsync(external);await Task.Delay(150);check(window.Demos.Any(d=>d.Path==external),"Manual Browse additions remain alongside automatic discovery",null);
   File.Delete(extra);await Until(()=>window.Demos.All(d=>d.Path!=extra));check(window.Demos.Any(d=>d.Path==external),"Live deletion does not remove a manually browsed external replay",null);
   var unknown=Path.Combine(root,"unsupported.vrf");await File.WriteAllTextAsync(unknown,"unsupported");
   window.SetDemos([],p=>p==unknown?new(p,"New replay","VALORANT replay",[],false,"Not supported yet: this replay has no data pack."){Sha256="unknown"}:inspect(p),false);
   await Until(()=>window.Demos.Any(d=>d.Path==unknown&&!d.InspectionPending));check(window.Demos.Single(d=>d.Path==unknown) is{Supported:false,UnsupportedReason:not null}&&window.DemoStatusText.Contains("not supported",StringComparison.OrdinalIgnoreCase),"Unprepared replay stays visible with an honest unsupported status",window.DemoStatusText);
   var heartbeat=0;var slow=Path.Combine(root,"slow.vrf");await File.WriteAllTextAsync(slow,"slow hashing");window.SetDemos([],p=>{if(p==slow)Thread.Sleep(350);return inspect(p);},false);
   var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(20)};timer.Tick+=(_,_)=>heartbeat++;timer.Start();await Until(()=>window.Demos.Any(d=>d.Path==slow&&d.Supported));timer.Stop();check(heartbeat>=6,"Loader dispatcher remains responsive while replay inspection is slow",heartbeat);
  }
  finally{window.Close();LoaderLaunch.Store=oldStore;}
 }
}
