using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using ValorantMvm;

static class PreparationIdleChecks
{
 internal static async Task RunAsync(string root,string app,Action<string,bool> check)
 {
  const BindingFlags flags=BindingFlags.Static|BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
  var host=typeof(AutomaticReplayImport);var serviceField=host.GetField("service",flags)!;var pausesField=host.GetField("pauses",flags)!;var previous=serviceField.GetValue(null);
  bool Paused()=>(int)pausesField.GetValue(null)!>0;
  Task Idle(ReplayPreparationService service,TimeSpan timeout,CancellationToken token=default)=>(Task?)typeof(ReplayPreparationService).GetMethod("WaitForIdleAsync",flags)?.Invoke(service,[timeout,token])??Task.CompletedTask;
  ReplayPreparationOptions Options(string name)=>new(){AppRoot=app,WorkspaceRoot=Path.Combine(root,name,"work"),SourceFolder=Path.Combine(root,name,"demos"),CacheRoot="prepared-replays",BundleManifestPath="replay-tools/preparation-tools.json",StableFor=TimeSpan.Zero,ResourceGate=()=>new(!Paused()),InventoryProvider=()=>new([],[])};
  async Task Start(ReplayPreparationService service,ReplayPreparationOptions options)
  {
   Directory.CreateDirectory(options.SourceFolder);File.WriteAllText(Path.Combine(options.SourceFolder,"first.vrf"),"controlled replay source "+options.SourceFolder);await service.RefreshAsync();await service.RefreshAsync();
  }
  try
  {
   var options=Options("idle-delayed");var worker=new DelayedWorker();using(var service=new ReplayPreparationService(options,worker))
   {
    serviceField.SetValue(null,service);await Start(service,options);await worker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
    using(var pause=AutomaticReplayImport.PauseForRender())
    {
     var idle=Idle(service,TimeSpan.FromSeconds(3));await worker.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
     check("Preparation idle waits for delayed worker process cleanup",!idle.IsCompleted&&!worker.Finalized);
     File.WriteAllText(Path.Combine(options.SourceFolder,"second.vrf"),"another controlled replay source");await service.RefreshAsync();worker.Release.SetResult();await idle;
     await service.RefreshAsync();check("No new preparation starts while render pause is held",worker.Calls==1&&worker.Finalized);
    }
    check("Render reservation is released after a successful idle wait",!Paused());
   }
   foreach(var cancel in new[]{false,true})
   {
    options=Options(cancel?"idle-cancel":"idle-timeout");worker=new DelayedWorker();using var service=new ReplayPreparationService(options,worker);serviceField.SetValue(null,service);await Start(service,options);await worker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
    var refused=false;
    using(var pause=AutomaticReplayImport.PauseForRender())
    {
     using var stop=new CancellationTokenSource();if(cancel)stop.CancelAfter(80);
     try{await Idle(service,cancel?TimeSpan.FromSeconds(3):TimeSpan.FromMilliseconds(80),stop.Token);}catch(TimeoutException){refused=!cancel;}catch(OperationCanceledException){refused=cancel;}
     check(cancel?"Cancelled idle wait never authorizes preflight":"Timed out idle wait never authorizes preflight",refused&&!worker.Finalized);
     worker.Release.SetResult();await Idle(service,TimeSpan.FromSeconds(3));
    }
    check(cancel?"Cancellation releases the render reservation":"Timeout releases the render reservation",!Paused());
   }
   // Reading a match uses memory itself: less room than a start needs must not stop it, a render or a PC that stays full must.
   {
    var room=true;options=Options("running-memory");
    options=new(){AppRoot=options.AppRoot,WorkspaceRoot=options.WorkspaceRoot,SourceFolder=options.SourceFolder,CacheRoot=options.CacheRoot,BundleManifestPath=options.BundleManifestPath,StableFor=TimeSpan.Zero,ResourceGate=()=>new(room),RunningGate=()=>new(!Paused()),InventoryProvider=()=>new([],[])};
    worker=new DelayedWorker();using var service=new ReplayPreparationService(options,worker);serviceField.SetValue(null,service);await Start(service,options);await worker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
    room=false;await service.RefreshAsync();await service.RefreshAsync();check("A match being read goes on with less memory than a start needs",!worker.Cancelled.Task.IsCompleted);
    using(var pause=AutomaticReplayImport.PauseForRender()){await worker.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));worker.Release.SetResult();await Idle(service,TimeSpan.FromSeconds(3));}
    ulong? free=100UL<<20;var now=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);var gate=AutomaticReplayImport.RunningResources(()=>free,()=>now);
    var first=gate().CanRun;now=now.AddSeconds(20);var dip=gate().CanRun;free=900UL<<20;var back=gate().CanRun;free=100UL<<20;now=now.AddSeconds(20);var again=gate().CanRun;now=now.AddSeconds(31);
    check("Only a PC that stays full for half a minute pauses a match being read",first&&dip&&back&&again&&!gate().CanRun);
   }
   // A real accepted publication, followed by a deliberately delayed final callback.
   options=Options("idle-accepted");var assetRoot=Directory.CreateDirectory(Path.Combine(root,"idle-assets")).FullName;var map=Path.Combine(assetRoot,"idle-map.json");File.WriteAllText(map,"{}");var inventory=new ReplayPreparationInventory([new("Pitt",map,Hash(map),false,"/Game/Maps/Pitt/Pitt",["++Ares-Core+release-13.08"])],[]);
   options=new(){AppRoot=options.AppRoot,WorkspaceRoot=options.WorkspaceRoot,SourceFolder=options.SourceFolder,CacheRoot=options.CacheRoot,BundleManifestPath=options.BundleManifestPath,StableFor=TimeSpan.Zero,ResourceGate=()=>new(!Paused()),InventoryProvider=()=>inventory};
   using(var service=new ReplayPreparationService(options,new ReadyWorker()))
   using(var release=new ManualResetEventSlim())
   {
    var accepted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);service.Published+=(_,_)=>{accepted.TrySetResult();release.Wait(TimeSpan.FromSeconds(5));};serviceField.SetValue(null,service);await Start(service,options);await accepted.Task.WaitAsync(TimeSpan.FromSeconds(3));
    using var pause=AutomaticReplayImport.PauseForRender();var idle=Idle(service,TimeSpan.FromSeconds(3));await Task.Delay(40);check("Accepted publication finalization must retire before preflight",!idle.IsCompleted);release.Set();await idle;
   }
   options=Options("idle-overlapping-finalizations");
   options=new(){AppRoot=options.AppRoot,WorkspaceRoot=options.WorkspaceRoot,SourceFolder=options.SourceFolder,CacheRoot=options.CacheRoot,BundleManifestPath=options.BundleManifestPath,StableFor=TimeSpan.Zero,ResourceGate=()=>new(!Paused()),InventoryProvider=()=>inventory};
   using(var service=new ReplayPreparationService(options,new ReadyWorker()))
   using(var releaseFirst=new ManualResetEventSlim())
   {
    var firstPublished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var secondPublished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var firstExited=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var calls=0;
    service.Published+=(_,_)=>{if(Interlocked.Increment(ref calls)==1){firstPublished.TrySetResult();releaseFirst.Wait(TimeSpan.FromSeconds(10));firstExited.TrySetResult();}else secondPublished.TrySetResult();};
    serviceField.SetValue(null,service);
    try
    {
     await Start(service,options);await firstPublished.Task.WaitAsync(TimeSpan.FromSeconds(3));
     File.WriteAllText(Path.Combine(options.SourceFolder,"second.vrf"),"second independently accepted replay");await service.RefreshAsync();await service.RefreshAsync();await secondPublished.Task.WaitAsync(TimeSpan.FromSeconds(3));
     using var pause=AutomaticReplayImport.PauseForRender();var timedOut=false;
     try{await Idle(service,TimeSpan.FromMilliseconds(150));}catch(TimeoutException){timedOut=true;}
     check("Later publication cannot hide an earlier unfinished accepted callback",timedOut&&!firstExited.Task.IsCompleted);
     releaseFirst.Set();await Idle(service,TimeSpan.FromSeconds(3));check("Idle completes only after all accepted callbacks retire",firstExited.Task.IsCompleted&&calls==2);
    }
    finally{releaseFirst.Set();await firstExited.Task.WaitAsync(TimeSpan.FromSeconds(3));}
   }
   // An installed pack from an older version: used as it is, until its replay is prepared again.
   options=Options("prepare-again");
   options=new(){AppRoot=options.AppRoot,WorkspaceRoot=options.WorkspaceRoot,SourceFolder=options.SourceFolder,CacheRoot=options.CacheRoot,BundleManifestPath=options.BundleManifestPath,StableFor=TimeSpan.Zero,InventoryProvider=()=>inventory,IsInstalledReplaySha=_=>true};
   using(var service=new ReplayPreparationService(options,new ReadyWorker()))
   {
    var published=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);service.Published+=(_,_)=>published.TrySetResult();await Start(service,options);await service.RefreshAsync();
    var item=service.Snapshot.Items.Single();check("An installed replay is not prepared by itself",item is{State:ReplayPreparationState.Ready,Stage:"installed"}&&!published.Task.IsCompleted);
    service.PrepareAgain(item.SourcePath,item.Sha256!);await published.Task.WaitAsync(TimeSpan.FromSeconds(3));
    check("Prepare again prepares an installed replay with this version",service.Snapshot.Items.Single() is{State:ReplayPreparationState.Ready,Stage:not "installed"}&&File.Exists(Path.Combine(options.WorkspaceRoot!,"prepared-replays","records",item.Sha256+"-"+service.ToolVersion+".json")));
   }
   // The percentage of a match being read only goes up, follows this PC's speed and never says 100 too early.
   {
    var clock=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);var progress=new ReplayPreparationProgress(20L<<20,clock);var values=new List<double>{progress.At(clock)};
    void Step(string stage,string message,double seconds){progress.Report(stage,message,clock);for(var i=0;i<10;i++){clock=clock.AddSeconds(seconds/10);values.Add(progress.At(clock));}}
    Step("starting","Preparing",1);Step("metadata","Reading the replay header",1);foreach(var p in new[]{10,50,100})Step("decode",$"Reading the match: {p}%",16);var decoded=values[^1];
    Step("envelope","Reading rounds and kills",1);Step("build_match","Building player movement",50);var half=values[^1];var remainingAtHalf=progress.RemainingSeconds(clock);Step("validate_match","Checking player movement",400);var slow=values[^1];var remainingAtSlow=progress.RemainingSeconds(clock);
    Step("build_weapon_state","Building weapons and shots",20);Step("stage_pack","Finishing the match",4);Step("validating","Verifying",1);
    check("The percentage of a match being read only goes up and never reaches 100 early",values.Zip(values.Skip(1)).All(v=>v.Second>=v.First)&&values[0]==0&&decoded is >.2 and <.23&&half is >.4 and <.46&&slow>half&&slow<.571&&values[^1]==.99);
    check("The time left is finite, falls as the work goes on and ends near zero",double.IsFinite(remainingAtHalf)&&remainingAtHalf>remainingAtSlow&&remainingAtSlow>=0&&progress.RemainingSeconds(clock)>=0);
    check("The step is shown without its own percentage",ReplayPreparationProgress.WithoutPercent("Reading the match: 37%")=="Reading the match"&&ReplayPreparationProgress.WithoutPercent("Checking player movement")=="Checking player movement");
   }
   // A prepared match nobody touched is ready at once on the next start; a changed file or other assets are checked again.
   ReplayPreparationOptions Next(string demos,ReplayPreparationInventory assets)=>new(){AppRoot=app,WorkspaceRoot=Path.Combine(root,"next-start","work"),SourceFolder=Directory.CreateDirectory(Path.Combine(root,"next-start",demos)).FullName,CacheRoot="prepared-replays",BundleManifestPath="replay-tools/preparation-tools.json",StableFor=TimeSpan.Zero,InventoryProvider=()=>assets};
   options=Next("demos",inventory);string pack;
   using(var service=new ReplayPreparationService(options,new ReadyWorker()))
   {
    var published=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);service.Published+=(_,_)=>published.TrySetResult();await Start(service,options);await published.Task.WaitAsync(TimeSpan.FromSeconds(3));await Idle(service,TimeSpan.FromSeconds(3));
    pack=Path.GetDirectoryName(service.Snapshot.Items.First(i=>i.State==ReplayPreparationState.Ready).ManifestPath)!;
   }
   async Task<(ReplayPreparationState State,int Published,int Calls)> NextStart(ReplayPreparationInventory assets)
   {
    var worker=new CountingWorker();using var service=new ReplayPreparationService(Next("empty",assets),worker);var announced=0;service.Published+=(_,_)=>Interlocked.Increment(ref announced);
    await service.RefreshAsync();var first=service.Snapshot.Items.FirstOrDefault()?.State??ReplayPreparationState.WaitingForFile;service.Enqueue(Path.Combine(pack,"replay.vrf"));for(var i=0;i<4;i++)await service.RefreshAsync();await Idle(service,TimeSpan.FromSeconds(3));return (first,announced,worker.Calls);
   }
   check("A prepared match that did not change is ready at once on the next start",await NextStart(inventory) is(ReplayPreparationState.Ready,1,0));
   var toolsPath=Path.Combine(app,"replay-tools","preparation-tools.json");var originalToolsJson=File.ReadAllText(toolsPath);
   try
   {
    File.WriteAllText(toolsPath,originalToolsJson.Replace("\"fixture-1\"","\"fixture-2\""));
    check("A routine tool version update with the same format reuses unchanged prepared matches at once",await NextStart(inventory) is(ReplayPreparationState.Ready,1,0));
    File.WriteAllText(toolsPath,originalToolsJson.Replace("\"fixture-1\"","\"fixture-3\",\"format_version\":\"mvm-replay-pack-format-2\""));
    check("A bumped pack format version checks prepared matches again",await NextStart(inventory) is(not ReplayPreparationState.Ready,0,>0));
   }
   finally{File.WriteAllText(toolsPath,originalToolsJson);}
   check("Other maps or agents make the next start check it again",await NextStart(new(inventory.Maps,[]){AssetRevision="other"}) is(not ReplayPreparationState.Ready,0,>0));
   var kept=Path.Combine(pack,"replay.vrf");File.SetLastWriteTimeUtc(kept,File.GetLastWriteTimeUtc(kept).AddSeconds(5));
   check("A changed file in the prepared match makes the next start check it again",await NextStart(inventory) is(not ReplayPreparationState.Ready,0,>0));
   // User pause holds new queued starts gently and resumes immediately when cleared.
   try
   {
    options=Options("user-pause");options=new(){AppRoot=options.AppRoot,WorkspaceRoot=options.WorkspaceRoot,SourceFolder=options.SourceFolder,CacheRoot=options.CacheRoot,BundleManifestPath=options.BundleManifestPath,StableFor=TimeSpan.Zero,InventoryProvider=()=>inventory};
    var pauseWorker=new CountingWorker();using var pauseService=new ReplayPreparationService(options,pauseWorker);serviceField.SetValue(null,pauseService);
    AutomaticReplayImport.SetUserPaused(true);
    await Start(pauseService,options);await pauseService.RefreshAsync();
    check("User pause prevents queued replays from starting",AutomaticReplayImport.UserPaused&&pauseWorker.Calls==0&&pauseService.Snapshot.Items.Single().State==ReplayPreparationState.Queued);
    AutomaticReplayImport.SetUserPaused(false);
    var deadline=DateTime.UtcNow.AddSeconds(3);while(pauseWorker.Calls==0&&DateTime.UtcNow<deadline)await Task.Delay(15);
    await Idle(pauseService,TimeSpan.FromSeconds(3));
    check("Clearing user pause resumes queued preparation immediately",!AutomaticReplayImport.UserPaused&&pauseWorker.Calls>0);
   }
   finally{AutomaticReplayImport.SetUserPaused(false);}
   // On-demand mode (AutoQueueNewFiles = false) leaves unread demos in SourceFolder idle until explicitly requested,
   // while still restoring already-prepared unchanged matches immediately.
   {
    var onDemand=Options("on-demand");
    onDemand=new(){AppRoot=onDemand.AppRoot,WorkspaceRoot=onDemand.WorkspaceRoot,SourceFolder=onDemand.SourceFolder,CacheRoot=onDemand.CacheRoot,BundleManifestPath=onDemand.BundleManifestPath,StableFor=TimeSpan.Zero,AutoQueueNewFiles=false,InventoryProvider=()=>inventory};
    Directory.CreateDirectory(onDemand.SourceFolder);
    var firstVrf=Path.Combine(onDemand.SourceFolder,"first.vrf");var secondVrf=Path.Combine(onDemand.SourceFolder,"second.vrf");
    File.WriteAllText(firstVrf,"first on-demand replay");File.WriteAllText(secondVrf,"second on-demand replay");
    var demandWorker=new ReadyWorker();
    using(var demandService=new ReplayPreparationService(onDemand,demandWorker))
    {
     await demandService.RefreshAsync();await demandService.RefreshAsync();
     check("On-demand mode does not auto-queue unread files in the Demos folder",demandService.Snapshot.Items.Count==0);
     var published=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);demandService.Published+=(_,_)=>published.TrySetResult();
     demandService.RequestRead(firstVrf,prioritize:true);
     await published.Task.WaitAsync(TimeSpan.FromSeconds(3));await Idle(demandService,TimeSpan.FromSeconds(3));
     check("RequestRead prepares only the requested replay and leaves other unread files untouched",demandService.Snapshot.Items.Count==1&&demandService.Snapshot.Items[0].State==ReplayPreparationState.Ready&&string.Equals(demandService.Snapshot.Items[0].SourcePath,firstVrf,StringComparison.OrdinalIgnoreCase));
    }
    var restoreWorker=new CountingWorker();
    using(var restoreService=new ReplayPreparationService(onDemand,restoreWorker))
    {
     var restoredCount=0;restoreService.Published+=(_,_)=>Interlocked.Increment(ref restoredCount);
     await restoreService.RefreshAsync();await restoreService.RefreshAsync();
     check("On-demand mode still restores already-prepared unchanged matches immediately",restoredCount==1&&restoreWorker.Calls==0&&restoreService.Snapshot.Items.Single().State==ReplayPreparationState.Ready);
    }
   }
  }
  finally{serviceField.SetValue(null,previous);}
 }
 static string Hash(string path)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
 sealed class DelayedWorker : IReplayPreparationWorker
 {
  internal readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously),Cancelled=new(TaskCreationOptions.RunContinuationsAsynchronously),Release=new(TaskCreationOptions.RunContinuationsAsynchronously);internal int Calls;internal bool Finalized;
  public async Task<ReplayPreparationWorkerResult> RunAsync(ReplayPreparationRequest request,Action<string,string> status,CancellationToken token)
  {
   Interlocked.Increment(ref Calls);Entered.TrySetResult();try{await Task.Delay(60000,token);}catch(OperationCanceledException){Cancelled.TrySetResult();await Release.Task;throw;}finally{Finalized=true;}throw new InvalidOperationException();
  }
 }
 sealed class CountingWorker : IReplayPreparationWorker
 {
  internal int Calls;
  public Task<ReplayPreparationWorkerResult> RunAsync(ReplayPreparationRequest request,Action<string,string> status,CancellationToken token){Interlocked.Increment(ref Calls);throw new InvalidDataException("asked to check again");}
 }
 sealed class ReadyWorker : IReplayPreparationWorker
 {
  public Task<ReplayPreparationWorkerResult> RunAsync(ReplayPreparationRequest request,Action<string,string> status,CancellationToken token)
  {
   var dest=Path.Combine(request.PublishRoot,request.SourceSha256);Directory.CreateDirectory(dest);var replay=Path.Combine(dest,"replay.vrf");File.Copy(request.SourceFile,replay);var manifest=Path.Combine(dest,"replay-manifest.json");
   File.WriteAllText(manifest,JsonSerializer.Serialize(new{schema="mvm-replay-pack-1",source_sha256=request.SourceSha256,replay_sha256=request.SourceSha256,source_bytes=request.SourceBytes,replay_bytes=request.SourceBytes,tool_version=request.ToolVersion,parser_completed=true,parser_diagnostics=0,build="++Ares-Core+release-13.08",map=new{codename="Pitt",package="/Game/Maps/Pitt/Pitt"},replay=new{file="replay.vrf",sha256=request.SourceSha256,bytes=request.SourceBytes},preparation=new{schema="mvm-replay-preparation-receipt-1",map_inventory=JsonSerializer.SerializeToElement(request.Inventory.Maps[0],ReplayPreparationJson.Options)},counts=new{players=10,rounds=1,track_samples=20},files=new[]{new{path="replay.vrf",sha256=request.SourceSha256,bytes=request.SourceBytes}}}));
   return Task.FromResult(new ReplayPreparationWorkerResult{Status="ready",SourceSha256=request.SourceSha256,SourceBytes=request.SourceBytes,ToolVersion=request.ToolVersion,ParserCompleted=true,ParserDiagnostics=0,PublishedManifestPath=manifest,PublishedManifestSha256=Hash(manifest)});
  }
 }
}
