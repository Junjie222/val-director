using System.IO;
using System.Windows.Threading;
using ValorantMvm;

internal static class ReviewRegressionChecks
{
 internal static void Run(string root,string selected,Action<string,bool> check)
 {
  Directory.CreateDirectory(root);
  var project=CineProject.CreateNew("Review fixture",new string('b',64),"fixture.demo");
  var identity=new CheckpointIdentity(Guid.NewGuid().ToString("N"),Environment.ProcessId,DateTimeOffset.UtcNow);
  CheckpointCapture Capture(int n)=>new(CineProjectStore.Serialize(project),null,null,root,root,DateTimeOffset.UtcNow.AddSeconds(n));
  void Wait(Task task)
  {
   var frame=new DispatcherFrame();var dispatcher=Dispatcher.CurrentDispatcher;
   task.ContinueWith(_=>dispatcher.BeginInvoke(()=>frame.Continue=false),TaskScheduler.Default);
   if(!task.IsCompleted)Dispatcher.PushFrame(frame);task.GetAwaiter().GetResult();
  }
  if(selected is "all" or "quota")
  {
   var store=new ProjectCheckpoints(Path.Combine(root,"quota"),identity,_=>false);var generation=store.NewGeneration();
   Wait(store.WriteAsync(generation,Capture(1)));var oldest=store.Discover().Single();
   using(var locked=new FileStream(oldest.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read))
   {
    for(var i=2;i<=4;i++)Wait(store.WriteAsync(generation,Capture(i)));
    check("Locked owned checkpoint remains intact during failed prune",store.Discover().Count==4&&File.Exists(oldest.FilePath));
   }
   Wait(store.WriteAsync(generation,Capture(5)));
   check("Prune retries a transient failure after the lock is released",store.Discover().Count==3&&!File.Exists(oldest.FilePath));
  }
  if(selected is "all" or "replacement")
  {
   var store=new ProjectCheckpoints(Path.Combine(root,"replacement"),identity,_=>false);var generation=store.NewGeneration();
   for(var i=1;i<=3;i++)Wait(store.WriteAsync(generation,Capture(i)));var oldest=store.Discover().Last();
   const string userBytes="externally edited checkpoint must survive";var edited=false;var blocked=false;
   store.BeforeStage=stage=>
   {
    if(stage!="delete-validated")return;
    try{File.WriteAllText(oldest.FilePath,userBytes);edited=true;}catch(IOException){blocked=true;}
   };
   Wait(store.WriteAsync(generation,Capture(4)));store.BeforeStage=null;
   check("Deletion ownership barrier was exercised",edited||blocked);
   check("Accepted external edits are never deleted",!edited||(File.Exists(oldest.FilePath)&&File.ReadAllText(oldest.FilePath)==userBytes));
   if(blocked)File.WriteAllText(oldest.FilePath,userBytes);
   Wait(store.WriteAsync(generation,Capture(5)));
   check("Replacement after handle release remains user owned",File.ReadAllText(oldest.FilePath)==userBytes);
  }
  if(selected is "all" or "status")
  {
   var store=new ProjectCheckpoints(Path.Combine(root,"status"),identity,_=>false);store.BeforeStage=s=>{if(s=="write")throw new IOException("retired binding error");};
   using var controller=new StudioCheckpoints(Dispatcher.CurrentDispatcher,store,()=>true,()=>Capture(1),offscreen:true,force:true);
   using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
   controller.BeforeStatusPublish=()=>{entered.Set();if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Status barrier");};
   var writing=controller.TickAsync();check("Status reaches the validated publication barrier",entered.Wait(TimeSpan.FromSeconds(10)));
   Wait(controller.Reset());release.Set();Wait(writing);controller.BeforeStatusPublish=null;
   check("Reset cannot receive an already validated retired status",controller.LastError is null);
  }
  if(selected is "all" or "discard")
  {
   var store=new ProjectCheckpoints(Path.Combine(root,"discard"),identity,_=>false);Wait(store.WriteAsync(store.NewGeneration(),Capture(1)));var summary=store.Discover().Single();
   var reported=false;
   using(var locked=new FileStream(summary.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read))
    try{store.Discard(summary);}catch(IOException){reported=true;}
   check("Explicit discard reports failure while preserving the checkpoint",reported&&File.Exists(summary.FilePath));
   store.Discard(summary);check("Explicit discard succeeds after a transient lock clears",!File.Exists(summary.FilePath));
  }
 }
}
