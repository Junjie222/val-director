using System.IO;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Windows.Threading;
using ValorantMvm;

internal static class Program
{
 static readonly List<string> checks=[];
 static void Check(string name,bool pass){if(!pass)throw new InvalidDataException(name);checks.Add(name);Console.WriteLine("PASS "+name);}
 static void Wait(Task task)
 {
  var frame=new DispatcherFrame();
  var dispatcher=Dispatcher.CurrentDispatcher;
  task.ContinueWith(_=>dispatcher.BeginInvoke(()=>frame.Continue=false),TaskScheduler.Default);
  if(!task.IsCompleted)Dispatcher.PushFrame(frame);task.GetAwaiter().GetResult();
 }
 [STAThread] static int Main(string[] args)
 {
  if(args.Length==3&&args[0]=="--baselines")return BaselineChecks.Run(args[1],args[2]);
  if(args.Length==3&&args[0]=="--review"){ReviewRegressionChecks.Run(Path.GetFullPath(args[2]),args[1],Check);return 0;}
  var root=Path.GetFullPath(args.Single());Directory.CreateDirectory(root);
  var projects=Path.Combine(root,"projects");Directory.CreateDirectory(projects);
  var original=Path.Combine(projects,"original.mvmcine");var p=CineProject.CreateNew("Original",new string('a',64),"fixture.demo");
  File.WriteAllBytes(original,CineProjectStore.Serialize(p));var originalHash=CineProjectStore.Hash(File.ReadAllBytes(original));
  CheckpointCapture Capture(int n,string? path=null){p.Notes="checkpoint "+n;return new(CineProjectStore.Serialize(p),path??original,originalHash,projects,Path.Combine(root,"fallback"),DateTimeOffset.UtcNow.AddSeconds(n));}
  var identity=new CheckpointIdentity(Guid.NewGuid().ToString("N"),Environment.ProcessId,DateTimeOffset.UtcNow);
  var store=new ProjectCheckpoints(Path.Combine(root,"checkpoints"),identity,_=>false);var generation=store.NewGeneration();
  for(var i=1;i<=4;i++)Wait(store.WriteAsync(generation,Capture(i)));
  var summaries=store.Discover();Check("Four successful writes retain newest three",summaries.Count==3&&summaries.All(s=>s.CapturedUtc>=Capture(2).CapturedUtc.AddSeconds(-1)));
  Check("Checkpoint never changes original",CineProjectStore.Hash(File.ReadAllBytes(original))==originalHash);
  var other=store.NewGeneration();Wait(store.WriteAsync(other,Capture(5)));Check("Binding quotas are independent",store.Discover().Count==4);
  var otherStore=new ProjectCheckpoints(store.Root,new(Guid.NewGuid().ToString("N"),1,DateTimeOffset.UtcNow),_=>false);Wait(otherStore.WriteAsync(otherStore.NewGeneration(),Capture(6)));Check("Session quotas are independent",store.Discover().Count==5);
  foreach(var stage in new[]{"write","flush","publish"})
  {
   store.BeforeStage=s=>{if(s==stage)throw new IOException("injected "+s);};
   try{Wait(store.WriteAsync(generation,Capture(7)));throw new Exception("Expected failure");}catch(IOException){}
   Check(stage+" failure retains previous snapshots",store.Discover().Count==5);
  }
  store.BeforeStage=null;
  try{Wait(store.WriteAsync(generation,Capture(8) with{Bytes=new byte[CineProjectStore.MaxBytes+1]}));throw new Exception("Expected rejection");}catch(InvalidDataException){}
  try{Wait(store.WriteAsync(generation,Capture(8) with{Bytes="{}"u8.ToArray()}));throw new Exception("Expected rejection");}catch(InvalidDataException){}
  Check("Size and schema rejection retain valid data",store.Discover().Count==5);
  File.WriteAllText(Path.Combine(store.Root,"interrupted.tmp"),"partial");File.WriteAllText(Path.Combine(store.Root,"foreign.txt"),"owner data");
  Check("Interrupted and foreign files ignored",store.Discover().Count==5);
  var modified=store.Discover().First(s=>s.Generation==generation.Id);File.AppendAllText(modified.FilePath,"edited");
  Check("Modified checkpoint ignored",store.Discover().Count==4);
  Wait(store.WriteAsync(generation,Capture(9)));Wait(store.WriteAsync(generation,Capture(10)));Wait(store.WriteAsync(generation,Capture(11)));
  Check("Modified and foreign files never pruned",File.Exists(modified.FilePath)&&File.ReadAllText(Path.Combine(store.Root,"foreign.txt"))=="owner data");
  var newest=store.Discover().First(s=>s.Generation==generation.Id);var independent=store.Recover(newest);
  Check("Recovery is a recognized independent copy",CineProjectStore.IsRecoveryFile(independent)&&Path.GetDirectoryName(independent)==projects&&CineProjectStore.Read(independent).Notes=="checkpoint 11");
  File.WriteAllText(independent,"user edited recovered copy");store.Discard(newest);
  Check("Discard preserves original and user opened recovery",File.ReadAllText(independent)=="user edited recovered copy"&&CineProjectStore.Hash(File.ReadAllBytes(original))==originalHash);
  var live=new ProjectCheckpoints(store.Root,identity,_=>true);var unknown=new ProjectCheckpoints(store.Root,identity,_=>null);
  Check("Live and unknown sessions excluded",live.Discover().Count==0&&unknown.Discover().Count==0);
  try{live.Discard(store.Discover().First());throw new Exception("Expected live exclusion");}catch(InvalidOperationException){}
  Check("Discard rechecks session liveness",store.Discover().Count>0);
  var actual=CheckpointIdentity.Current;Check("Liveness compares PID and start time",ProjectCheckpoints.IsAlive(actual)==true&&ProjectCheckpoints.IsAlive(actual with{StartedUtc=actual.StartedUtc.AddDays(-1)})==false);
  var moved=store.NewGeneration();Wait(store.WriteAsync(moved,Capture(12,Path.Combine(root,"moved","gone.mvmcine"))));var fallback=store.Recover(store.Discover().First(s=>s.Generation==moved.Id));
  Check("Moved original uses fallback without recreating original",Path.GetDirectoryName(fallback)==Path.Combine(root,"fallback")&&!Directory.Exists(Path.Combine(root,"moved")));
  File.WriteAllText(original,"external modification");var changed=store.NewGeneration();Wait(store.WriteAsync(changed,Capture(13)));var changedCopy=store.Recover(store.Discover().First(s=>s.Generation==changed.Id));
  Check("Externally changed original preserved",File.ReadAllText(original)=="external modification"&&CineProjectStore.Read(changedCopy).Notes=="checkpoint 13");
  var unsaved=store.NewGeneration();Wait(store.WriteAsync(unsaved,Capture(14) with{OriginalPath=null,SavedHash=null}));Check("Untitled project recovery",CineProjectStore.Read(store.Recover(store.Discover().First(s=>s.Generation==unsaved.Id))).Notes=="checkpoint 14");
  var png=Path.Combine(root,"image.png");var glb=Path.Combine(root,"model.glb");File.WriteAllText(png,"synthetic media, no decoder");File.WriteAllText(glb,"synthetic model, no GL");
  var media=ScreenMedia.ImportMedia(png,projects);var model=ScreenMedia.ImportModel(glb,projects);var paint=ScreenMedia.Import(png,projects,PaintSettings.Folder,[".png"]);
  p.SceneObjects=[new(){Kind="screen",Screen=new(){Model=ScreenSettings.Custom,ModelFile=model.Relative,ModelSha256=model.Sha256,ScreenPart="part:0",Media=media.Relative,MediaSha256=media.Sha256,MediaName="image.png"}},new(){Kind="decal",Paint=new(){Image=paint.Relative,ImageSha256=paint.Sha256,ImageName="image.png"}}];
  var mediaGeneration=store.NewGeneration();Wait(store.WriteAsync(mediaGeneration,Capture(16)));
  var beside=store.Recover(store.Discover().First(s=>s.Generation==mediaGeneration.Id));
  Check("Beside recovery preserves relative media",ScreenMedia.Resolve(media.Relative,media.Sha256,Path.GetDirectoryName(beside))!=null&&CineProjectStore.Read(beside).SceneObjects!.Count==2);
  var mediaFallback=store.NewGeneration();Wait(store.WriteAsync(mediaFallback,Capture(17,Path.Combine(root,"missing","media.mvmcine"))));
  var copied=store.Recover(store.Discover().First(s=>s.Generation==mediaFallback.Id));
  Check("Fallback carries screen model and spray with hash validation",new[]{media,model,paint}.All(m=>ScreenMedia.Resolve(m.Relative,m.Sha256,Path.GetDirectoryName(copied))!=null));
  Check("Recovery media copy preserves sources",File.ReadAllText(png)=="synthetic media, no decoder"&&File.ReadAllText(glb)=="synthetic model, no GL");
  p.SceneObjects=null;
  foreach(var boundary in new[]{"save","save as","switch","close"})
  {
   var fence=store.NewGeneration();using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
   store.BeforeStage=s=>{if(s=="publish"){entered.Set();if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException();}};
   var writing=store.WriteAsync(fence,Capture(15));Check(boundary+" barrier reached",entered.Wait(TimeSpan.FromSeconds(10)));
   var retiring=store.RetireAsync(fence);release.Set();Wait(Task.WhenAll(writing,retiring));store.BeforeStage=null;
   Check(boundary+" fences in flight publication",store.Discover().All(s=>s.Generation!=fence.Id));
  }
  var dispatcher=Dispatcher.CurrentDispatcher;var ui=Environment.CurrentManagedThreadId;var captures=0;var worker=0;var dirty=false;var dragging=false;
  var controllerStore=new ProjectCheckpoints(Path.Combine(root,"controller"),identity,_=>false);
  controllerStore.BeforeStage=_=>worker=Environment.CurrentManagedThreadId;
  using(var controller=new StudioCheckpoints(dispatcher,controllerStore,()=>dirty&&!dragging,()=>{Check("Capture runs on owning dispatcher",Environment.CurrentManagedThreadId==ui);captures++;return Capture(20);},offscreen:true,force:true))
  {
   Check("Default interval is 60 seconds",StudioCheckpoints.Interval==TimeSpan.FromSeconds(60));Wait(controller.TickAsync());Check("Clean state skipped",captures==0);
   dirty=true;dragging=true;Wait(controller.TickAsync());Check("Active drag skipped",captures==0);dragging=false;Wait(controller.TickAsync());Check("Dirty state writes on worker",captures==1&&worker!=ui&&controllerStore.Discover().Count==1);
   var sessionStore=new CineProjectStore(projects,Path.Combine(root,"controller-recents.json"));var failedSession=sessionStore.Open(changedCopy);File.WriteAllText(changedCopy,"changed during edit");
   try{failedSession.Save();throw new Exception("Expected save conflict");}catch(IOException){}
   Wait(controller.TickAsync());Check("Real failed save leaves protection running",captures==2&&controllerStore.Discover().Count==2&&File.ReadAllText(changedCopy)=="changed during edit");
   // A cancelled close does not call the actual Closed/Dispose boundary.
   Wait(controller.TickAsync());Check("Cancelled close keeps current binding",captures==3&&controllerStore.Discover().Count==3);
   controller.Reset();Wait(controller.Pending);Check("Successful boundary retires old binding",controllerStore.Discover().Count==0);
   controllerStore.BeforeStage=_=>throw new IOException("disk full");Wait(controller.TickAsync());Check("Worker failure observed without clearing dirty",controller.LastError is not null&&dirty);controllerStore.BeforeStage=null;
  }
  var disabledRoot=Path.Combine(root,"disabled");using(var disabled=new StudioCheckpoints(dispatcher,new ProjectCheckpoints(disabledRoot),()=>true,()=>Capture(30),offscreen:true)){Wait(disabled.TickAsync());Check("Offscreen has no writes or directories",!Directory.Exists(disabledRoot));}
  Check("Offscreen application disables discovery",ProjectCheckpoints.ForApplication() is null);
  try{using var forbidden=new StudioCheckpoints(dispatcher,new ProjectCheckpoints(),()=>true,()=>Capture(30),offscreen:true,force:true);throw new Exception("Expected explicit root requirement");}catch(ArgumentException){}
  Check("Forced automation requires injected root",true);
  var trailingStore=new ProjectCheckpoints(Path.Combine(root,"trailing")+Path.DirectorySeparatorChar,identity,_=>false);Wait(trailingStore.WriteAsync(trailingStore.NewGeneration(),Capture(30)));
  Check("Injected root accepts trailing directory separator",trailingStore.Discover().Count==1);
  var beforeDenial=store.Discover().Count;var checkpointDirectory=new DirectoryInfo(store.Root);var originalAcl=checkpointDirectory.GetAccessControl();var savedAcl=originalAcl.GetSecurityDescriptorBinaryForm();
  try
  {
   originalAcl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,FileSystemRights.CreateFiles,AccessControlType.Deny));checkpointDirectory.SetAccessControl(originalAcl);
   try{Wait(store.WriteAsync(store.NewGeneration(),Capture(30)));throw new Exception("Expected write denial");}catch(UnauthorizedAccessException){}
  }
  finally{var restored=new DirectorySecurity();restored.SetSecurityDescriptorBinaryForm(savedAcl,AccessControlSections.Access);checkpointDirectory.SetAccessControl(restored);}
  Check("Real denied checkpoint write preserves previous snapshots",store.Discover().Count==beforeDenial);
  var immutable=store.NewGeneration();var detached=Capture(31);using(var entered=new ManualResetEventSlim())using(var release=new ManualResetEventSlim())
  {
   store.BeforeStage=s=>{if(s=="publish"){entered.Set();if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException();}};
   var writing=store.WriteAsync(immutable,detached);Check("Immutable write reached barrier",entered.Wait(TimeSpan.FromSeconds(10)));Array.Fill(detached.Bytes,(byte)'x');release.Set();Wait(writing);store.BeforeStage=null;
   Check("Writer owns detached bytes",CineProjectStore.Read(store.Recover(store.Discover().First(s=>s.Generation==immutable.Id))).Notes=="checkpoint 31");
  }
  var corrupt=store.NewGeneration();Wait(store.WriteAsync(corrupt,Capture(32)));Wait(store.WriteAsync(corrupt,Capture(33)));var badNewest=store.Discover().First(s=>s.Generation==corrupt.Id);File.WriteAllText(badNewest.FilePath,"truncated");
  Check("Corrupt newest falls back to prior valid checkpoint",CineProjectStore.Read(store.Recover(store.Discover().First(s=>s.Generation==corrupt.Id))).Notes=="checkpoint 32");
  var linkTarget=Path.Combine(root,"link-target");Directory.CreateDirectory(linkTarget);var junction=Path.Combine(root,"junction");
  var info=new ProcessStartInfo("powershell.exe"){UseShellExecute=false,CreateNoWindow=true};
  foreach(var a in new[]{"-NoProfile","-NonInteractive","-Command","New-Item -ItemType Junction -Path '"+junction.Replace("'","''")+"' -Target '"+linkTarget.Replace("'","''")+"' | Out-Null"})info.ArgumentList.Add(a);
  using(var process=Process.Start(info)!){if(!process.WaitForExit(10000)){process.Kill(true);throw new TimeoutException("Junction fixture");}Check("Junction fixture created",process.ExitCode==0);}
  var linkedStore=new ProjectCheckpoints(junction,identity,_=>false);try{Wait(linkedStore.WriteAsync(linkedStore.NewGeneration(),Capture(34)));throw new Exception("Expected linked root rejection");}catch(IOException){}
  Check("Junction root refused without target writes",linkedStore.Discover().Count==0&&Directory.GetFiles(linkTarget).Length==0);
  var linkedChild=new ProjectCheckpoints(Path.Combine(junction,"child"),identity,_=>false);try{Wait(linkedChild.WriteAsync(linkedChild.NewGeneration(),Capture(34)));throw new Exception("Expected linked ancestor rejection");}catch(IOException){}
  Check("Linked ancestor refused without child creation",!Directory.Exists(Path.Combine(linkTarget,"child")));
  using(var entered=new ManualResetEventSlim())using(var release=new ManualResetEventSlim())
  {
   var closingStore=new ProjectCheckpoints(Path.Combine(root,"closing"),identity,_=>false);
   closingStore.BeforeStage=s=>{if(s=="publish"){entered.Set();if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException();}};
   var closing=new StudioCheckpoints(dispatcher,closingStore,()=>true,()=>Capture(35),offscreen:true,force:true);
   var writing=closing.TickAsync();Check("Dispose writer barrier reached",entered.Wait(TimeSpan.FromSeconds(10)));Check("Busy ticks coalesce",ReferenceEquals(writing,closing.TickAsync()));closing.Dispose();release.Set();Wait(closing.Pending);Wait(writing);
   Check("Dispose has no dispatcher deadlock or stale publication",closingStore.Discover().Count==0);
  }
  using(var entered=new ManualResetEventSlim())using(var release=new ManualResetEventSlim())
  {
   var staleStore=new ProjectCheckpoints(Path.Combine(root,"stale"),identity,_=>false);
   staleStore.BeforeStage=s=>{if(s=="publish"){entered.Set();if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException();throw new IOException("old binding failed");}};
   using var stale=new StudioCheckpoints(dispatcher,staleStore,()=>true,()=>Capture(36),offscreen:true,force:true);
   var writing=stale.TickAsync();Check("Stale status barrier reached",entered.Wait(TimeSpan.FromSeconds(10)));Wait(stale.Reset());release.Set();Wait(writing);Wait(stale.Pending);
   Check("Old binding failure cannot change new binding status",stale.LastError is null);
  }
  foreach(var outcome in new[]{"success","timeout","failure"})
  {
   var drainStore=new ProjectCheckpoints(Path.Combine(root,"drain-"+outcome),identity,_=>false);using var drainController=new StudioCheckpoints(dispatcher,drainStore,()=>true,()=>Capture(37),offscreen:true,force:true);
   Wait(drainController.TickAsync());using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
   drainStore.BeforeStage=s=>{if(s=="retire"){entered.Set();if(outcome=="failure")throw new IOException("retirement denied");if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException();}};
   var drain=drainController.DrainForCloseAsync(outcome=="timeout"?TimeSpan.FromMilliseconds(30):TimeSpan.FromSeconds(3));
   Check(outcome+" accepted close reaches retirement fence",entered.Wait(TimeSpan.FromSeconds(10)));
   if(outcome=="success"){Check("Accepted close awaits durable retirement",!drain.IsCompleted&&drainStore.Discover().Count==1);release.Set();}
   Wait(drain);Check(outcome+" close outcome reported",drain.Result==(outcome=="success"));
   if(outcome!="success")Check(outcome+" preserves conservative recovery and reports error",drainController.LastError is not null&&drainStore.Discover().Count==1);
   release.Set();try{Wait(drainController.Pending);}catch(IOException){}
  }
  ReviewRegressionChecks.Run(Path.Combine(root,"review-regressions"),"all",Check);
  File.WriteAllText(Path.Combine(root,"results.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));return 0;
 }
}
