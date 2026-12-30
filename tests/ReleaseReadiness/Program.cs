using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using ValorantMvm;

if(args.FirstOrDefault()=="--child"){await Task.Delay(60000);return 0;}
if(args.FirstOrDefault()=="--background")
{
 using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath!){ArgumentList={"--child"},UseShellExecute=false,CreateNoWindow=true})!;
 File.WriteAllText("owned-child.pid",child.Id.ToString());File.WriteAllText("owned-parent.pid",Environment.ProcessId.ToString());await Task.Delay(60000);return 0;
}
var root=Path.GetFullPath(args.Single());Directory.CreateDirectory(root);var checks=new List<string>();
void Check(string name,bool pass){if(!pass)throw new InvalidDataException(name);checks.Add(name);Console.WriteLine("PASS "+name);}
string Hash(string file)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
var app=Path.Combine(root,"app");var work=Path.Combine(root,"work");var photoWork=Path.Combine(root,"photo-work");Directory.CreateDirectory(app);Directory.CreateDirectory(work);Directory.CreateDirectory(photoWork);
var settings=new PhotographicSettings(Path.Combine(root,"preferences","setup.json"));
var env=new Dictionary<string,string?>{{"MVM_WORKSPACE_ROOT",work},{"MVM_PHOTOGRAPHIC_WORK",photoWork}};
var blender=Path.Combine(root,"blender.exe");File.WriteAllText(blender,"fixture executable, never launched");
var probeCalls=0;BlenderFinding finding=new("fixture-build",64,"OPTIX",["Fixture GPU"],true);
Task<BlenderFinding> Probe(string exe,string script,string directory,CancellationToken token){token.ThrowIfCancellationRequested();probeCalls++;return Task.FromResult(finding);}
ReadinessOptions Options(Func<string,string?>? folder=null,Func<string,string,string,CancellationToken,Task<BlenderFinding>>? probe=null,TimeSpan? timeout=null,MapPreparationSelection? map=null,IReadOnlyList<StartupIssue>? startup=null,GameInstall? game=null)=>new(){FindGame=()=>game,AppRoot=app,Environment=key=>env.GetValueOrDefault(key),Settings=settings,ProgramsRoot=Path.Combine(root,"empty-programs"),LocalApplicationData=root,FolderProblem=folder??StartupChecks.FolderProblem,StartupIssues=()=>Task.FromResult<IReadOnlyList<StartupIssue>>(startup??[]),ProbeBlender=probe??Probe,Timeout=timeout??TimeSpan.FromSeconds(2),MapSelection=map};
var snapshot=await new ReleaseReadiness(Options()).SnapshotAsync();
Check("Missing optional Blender and tools keep native stills available",snapshot.NativeStillsAvailable&&snapshot.Items.Single(i=>i.Feature=="Photographic GPU stills").State==ReadinessState.Missing&&snapshot.Items.Single(i=>i.Feature=="Replay preparation").State==ReadinessState.Missing&&snapshot.Items.Single(i=>i.Feature=="Map preparation").State==ReadinessState.Missing&&probeCalls==0);
settings.SaveBlender(blender);Check("Selected Blender location persists atomically",settings.LoadBlender()==blender&&Directory.GetFiles(Path.Combine(root,"preferences")).Length==1);
var photo=await new ReleaseReadiness(Options()).PhotographicAsync();Check("Missing photographic script fails before a device probe",!photo.Ready&&photo.Status.State==ReadinessState.Missing&&probeCalls==0);
var script=Path.Combine(app,"tools","photographic","render_scene.py");Directory.CreateDirectory(Path.GetDirectoryName(script)!);File.WriteAllText(script,"# fixture, not executed");
photo=await new ReleaseReadiness(Options()).PhotographicAsync();Check("Missing material set fails before a device probe",photo.Status.State==ReadinessState.Missing&&probeCalls==0&&photo.Status.Explanation.StartsWith("Needs a separate material pack"));
var materials=Path.Combine(app,"assets","photographic-materials");Directory.CreateDirectory(materials);var tile=Path.Combine(materials,"tile.bin");File.WriteAllText(tile,"pinned fixture pixels");
void Material(string pin)=>File.WriteAllText(Path.Combine(materials,"manifest.json"),JsonSerializer.Serialize(new{schema="mvm-photographic-materials-1",materials=new{paint=new{diffuse="tile.bin",tileMeters=1,sha256=new Dictionary<string,string>{{"tile.bin",pin}}}}}));
Material(new string('0',64));photo=await new ReleaseReadiness(Options()).PhotographicAsync();Check("Bad material pins fail before a device probe",photo.Status.State==ReadinessState.Error&&probeCalls==0);
Material(Hash(tile));photo=await new ReleaseReadiness(Options()).PhotographicAsync();Check("GPU readiness carries actual Blender version backend and device",photo.Ready&&photo.Blender==blender&&photo.Status.Diagnostics.Contains("fixture-build")&&photo.Status.Diagnostics.Contains("Fixture GPU")&&probeCalls==1);
finding=new("fixture-build",32,"CUDA",["Fixture GPU"],true);photo=await new ReleaseReadiness(Options()).PhotographicAsync();Check("Wrong architecture is unsupported",!photo.Ready&&photo.Status.State==ReadinessState.Unsupported&&photo.Status.Diagnostics.Contains("32-bit"));
finding=new("fixture-build",64,"CPU",["CPU"],false);photo=await new ReleaseReadiness(Options()).PhotographicAsync();Check("CPU findings are shown as CPU and never GPU ready",!photo.Ready&&photo.Status.Diagnostics.Contains("CPU"));
finding=new("fixture-build",64,"OPTIX",["Fixture GPU"],true);
photo=await new ReleaseReadiness(Options(probe:(_,_,_,_)=>throw new InvalidOperationException("Cycles feature unavailable"))).PhotographicAsync();Check("Unsupported Blender feature error is actionable",photo.Status.State==ReadinessState.Error&&photo.Status.Diagnostics.Contains("Cycles feature unavailable"));
env["MVM_BLENDER_EXE"]="relative-override.exe";photo=await new ReleaseReadiness(Options()).PhotographicAsync();Check("Invalid environment override cannot silently borrow saved Blender",photo.Status.State==ReadinessState.Missing&&photo.Status.Diagnostics=="relative-override.exe");env.Remove("MVM_BLENDER_EXE");
env["MVM_PHOTOGRAPHIC_WORK"]="relative-work";photo=await new ReleaseReadiness(Options()).PhotographicAsync();Check("Invalid photographic work override fails before export",photo.Status.State==ReadinessState.Error);env["MVM_PHOTOGRAPHIC_WORK"]=photoWork;
env["MVM_WORKSPACE_ROOT"]="relative-work";snapshot=await new ReleaseReadiness(Options()).SnapshotAsync();Check("Invalid preparation override leaves native stills available",snapshot.NativeStillsAvailable&&snapshot.Items.Single(i=>i.Feature=="Preparation workspace").State==ReadinessState.Error);env["MVM_WORKSPACE_ROOT"]=work;
snapshot=await new ReleaseReadiness(Options(folder:_=>"Windows denied write access")).SnapshotAsync();Check("Read-only working storage does not block native stills",snapshot.NativeStillsAvailable&&snapshot.Items.Single(i=>i.Feature=="Preparation workspace").State==ReadinessState.Error&&snapshot.Items.Single(i=>i.Feature=="Photographic GPU stills").State==ReadinessState.Error);
var inheritedWorkspace=Environment.GetEnvironmentVariable("MVM_WORKSPACE_ROOT");env.Remove("MVM_WORKSPACE_ROOT");Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT","inherited-invalid-work");
try{snapshot=await new ReleaseReadiness(Options()).SnapshotAsync();Check("Injected default workspace ignores unrelated process overrides",snapshot.Items.Single(i=>i.Feature=="Preparation workspace").State==ReadinessState.Ready&&snapshot.Items.Single(i=>i.Feature=="Preparation workspace").Diagnostics==Path.Combine(root,"VALORANT Movie Maker","workspace"));}
finally{Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",inheritedWorkspace);env["MVM_WORKSPACE_ROOT"]=work;}
var replayTools=Path.Combine(app,"replay-tools");Directory.CreateDirectory(replayTools);foreach(var file in new[]{"python.exe","worker.py","dependency.bin"})File.WriteAllText(Path.Combine(replayTools,file),"fixture "+file);
object Pin(string name)=>new{path=name,sha256=Hash(Path.Combine(replayTools,name))};
File.WriteAllText(Path.Combine(replayTools,"preparation-tools.json"),JsonSerializer.Serialize(new{schema="mvm-replay-preparation-tools-1",version="fixture-1",python=Pin("python.exe"),worker=Pin("worker.py"),files=new[]{Pin("dependency.bin")}}));
snapshot=await new ReleaseReadiness(Options()).SnapshotAsync();Check("Existing pinned replay validator accepts matching tool files without execution",snapshot.Items.Single(i=>i.Feature=="Replay preparation").State==ReadinessState.Ready);
// Setup remembers a good answer while the files keep their size and date; Check again looks for itself.
var dependency=Path.Combine(replayTools,"dependency.bin");var wrote=File.GetLastWriteTimeUtc(dependency);var intact=File.ReadAllText(dependency);File.WriteAllText(dependency,intact[..^1]+"#");File.SetLastWriteTimeUtc(dependency,wrote);var callsBefore=probeCalls;var seen=new List<string>();
snapshot=await new ReleaseReadiness(Options()).SnapshotAsync(seen:i=>seen.Add(i.Feature));Check("An unchanged file list is not read again",snapshot.Items.Single(i=>i.Feature=="Replay preparation").State==ReadinessState.Ready&&probeCalls==callsBefore&&snapshot.Items.Single(i=>i.Feature=="Photographic GPU stills").State==ReadinessState.Ready);
Check("Each finding is reported once and the slow ones come last",seen.Count==snapshot.Items.Count&&seen.Distinct().Count()==seen.Count&&seen.TakeLast(2).SequenceEqual(["Replay preparation","Photographic GPU stills"])&&snapshot.Items.Select(i=>i.Feature).ToList().IndexOf("Replay preparation")==2);
snapshot=await new ReleaseReadiness(Options()).SnapshotAsync(fresh:true);Check("Check again reads the files and asks Blender itself",snapshot.Items.Single(i=>i.Feature=="Replay preparation").State==ReadinessState.Error&&probeCalls==callsBefore+1);
File.WriteAllText(dependency,intact);snapshot=await new ReleaseReadiness(Options()).SnapshotAsync();Check("A file with another date is read again",snapshot.Items.Single(i=>i.Feature=="Replay preparation").State==ReadinessState.Ready);
var toolManifest=Path.Combine(replayTools,"preparation-tools.json");var originalManifest=File.ReadAllText(toolManifest);File.WriteAllText(toolManifest,originalManifest.Replace("fixture-1",""));snapshot=await new ReleaseReadiness(Options()).SnapshotAsync();Check("Malformed preparation tool version cannot claim readiness",snapshot.Items.Single(i=>i.Feature=="Replay preparation").State==ReadinessState.Error);File.WriteAllText(toolManifest,originalManifest);
File.AppendAllText(Path.Combine(replayTools,"dependency.bin"),"tampered");snapshot=await new ReleaseReadiness(Options()).SnapshotAsync();Check("Bad preparation pins report feature error without an app block",snapshot.NativeStillsAvailable&&snapshot.Items.Single(i=>i.Feature=="Replay preparation").State==ReadinessState.Error);
var mapTools=Path.Combine(app,"map-tools");Directory.CreateDirectory(mapTools);File.WriteAllText(Path.Combine(mapTools,"preparation-tools.json"),"{}");snapshot=await new ReleaseReadiness(Options()).SnapshotAsync();Check("Broken map tools cannot claim readiness",snapshot.NativeStillsAvailable&&snapshot.Items.Single(i=>i.Feature=="Map preparation").State==ReadinessState.Error);
snapshot=await new ReleaseReadiness(Options(map:new(app,Path.Combine(root,"mapping.usmap"),"/Game/Maps/Rook/Rook","Corrode"))).SnapshotAsync();Check("Map bundle validator error remains local to preparation",snapshot.NativeStillsAvailable&&snapshot.Items.Single(i=>i.Feature=="Map preparation").State==ReadinessState.Error);
var toolPins=new List<object>();string Tool(string name){var path=Path.Combine(mapTools,name);File.WriteAllText(path,"fixture "+name);toolPins.Add(new{path=name,sha256=Hash(path),bytes=new FileInfo(path).Length});return name;}
var toolRoles=MapPreparationBundle.RequiredTools.ToDictionary(role=>role,role=>Tool(role+".bin"));Directory.CreateDirectory(Path.Combine(mapTools,"libraries"));Tool("python.exe");Tool("libraries/a.dll");
File.WriteAllText(Path.Combine(mapTools,"preparation-tools.json"),JsonSerializer.Serialize(new{schema="mvm-map-preparation-tools-1",version="fixture-1",python="python.exe",tools=toolRoles,dependency_root="libraries",renderer_root="libraries",files=toolPins,supported_inputs=Array.Empty<object>()}));
snapshot=await new ReleaseReadiness(Options()).SnapshotAsync();var mapItem=snapshot.Items.Single(i=>i.Feature=="Map preparation");Check("Map tools without an installed game ask for its folder",mapItem.State==ReadinessState.Missing&&mapItem.NextAction==ReadinessAction.PrepareMap&&mapItem.Explanation.Contains("VALORANT was not found"));
snapshot=await new ReleaseReadiness(Options(game:new(Path.Combine(root,"game"),"common folder"))).SnapshotAsync();mapItem=snapshot.Items.Single(i=>i.Feature=="Map preparation");Check("Map tools and an installed game are ready without a version list",mapItem.State==ReadinessState.Ready&&mapItem.NextAction==ReadinessAction.PrepareMap&&mapItem.Diagnostics.Contains("common folder"));
var library=Path.Combine(mapTools,"libraries","a.dll");var whole=File.ReadAllText(library);File.WriteAllText(library,whole[..^1]);snapshot=await new ReleaseReadiness(Options()).SnapshotAsync();Check("A cut-off map tool is not ready",snapshot.Items.Single(i=>i.Feature=="Map preparation").State==ReadinessState.Error);
File.WriteAllText(library,whole[..^1]+"#");var refused=false;try{using var tools=await MapPreparationBundle.OpenToolsAsync(app,CancellationToken.None);}catch(InvalidDataException){refused=true;}Check("A run still refuses a changed map tool of the same size",refused);File.WriteAllText(library,whole);
var cancelled=false;photo=await new ReleaseReadiness(Options(probe:async(_,_,_,token)=>{try{await Task.Delay(60000,token);}finally{cancelled=true;}return finding;},timeout:TimeSpan.FromMilliseconds(80))).PhotographicAsync();Check("Finite timeout retires a cooperative dependency probe",photo.Status.State==ReadinessState.Error&&photo.Status.TimedOut&&cancelled);
using(var stop=new CancellationTokenSource(80))
{
 var caught=false;try{await new ReleaseReadiness(Options(probe:async(_,_,_,token)=>{await Task.Delay(60000,token);return finding;})).PhotographicAsync(stop.Token);}catch(OperationCanceledException){caught=true;}Check("Caller cancellation propagates",caught);
}
var firstStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var releaseFirst=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var runs=0;var publications=0;
await using(var session=new ReadinessSession(async token=>{var n=Interlocked.Increment(ref runs);if(n==1){firstStarted.SetResult();await releaseFirst.Task;}return new([],n==2);}))
{
 var first=session.RecheckAsync(_=>publications++);await firstStarted.Task;var second=session.RecheckAsync(result=>{Check("Only the newest recheck publishes",result.NativeStillsAvailable);publications++;});Check("Recheck waits for prior probe retirement",runs==1);releaseFirst.SetResult();await Task.WhenAll(first,second);Check("Stale callback is suppressed",publications==1);
}
var closeStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var retired=false;var publishedAfterClose=false;
var closingSession=new ReadinessSession(async token=>{closeStarted.SetResult();try{await Task.Delay(60000,token);}finally{retired=true;}return new([],true);});var checking=closingSession.RecheckAsync(_=>publishedAfterClose=true);await closeStarted.Task;await closingSession.DisposeAsync();await checking;Check("Closing awaits probe cancellation and suppresses callbacks",retired&&!publishedAfterClose);
// CPU-only .NET process fixture: invokes no Blender, OpenGL, native renderer or game.
var ownedRoot=Path.Combine(root,"owned-probe");Directory.CreateDirectory(ownedRoot);using(var stop=new CancellationTokenSource())
{
 var running=BlenderDependencyProbe.RunAsync(Environment.ProcessPath!,script,ownedRoot,stop.Token);var watch=Stopwatch.StartNew();string? parentPid=null;
 while(watch.Elapsed<TimeSpan.FromSeconds(60)){parentPid=Directory.EnumerateFiles(ownedRoot,"owned-parent.pid",SearchOption.AllDirectories).FirstOrDefault();if(parentPid is not null)break;await Task.Delay(20);}
 Check("Owned dependency process fixture starts",parentPid is not null);var parentId=int.Parse(File.ReadAllText(parentPid!));var childId=int.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(parentPid!)!,"owned-child.pid")));stop.Cancel();try{await running;}catch(OperationCanceledException){}
 bool Running(int id){try{using var process=Process.GetProcessById(id);return !process.HasExited;}catch(ArgumentException){return false;}}
 Check("Cancellation reaps only the owned probe process tree",!Running(parentId)&&!Running(childId));
}
var processInfo=PhotographicRender.CreateStartInfo(blender,script,root,Path.Combine(root,"image.png"),materials,64);Check("GPU render invocation cannot silently fall back to CPU",processInfo.ArgumentList.TakeLast(2).SequenceEqual(new[]{"--device","gpu"}));
Check("Feature probe launches hidden literal arguments without rendering",!BlenderDependencyProbe.StartInfo(blender,script,root).UseShellExecute&&BlenderDependencyProbe.StartInfo(blender,script,root).CreateNoWindow&&!BlenderDependencyProbe.StartInfo(blender,script,root).ArgumentList.Contains("--render-frame"));
Check("Existing startup GL policy is reused without creating GL",StartupChecks.GlIssue(new(false,4,6,"fixture","fixture","4.0.0",null),false) is {Blocking:true}&&StartupChecks.GlIssue(new(true,4,6,"fixture","fixture","4.6.0",null),false) is null);
var before=Directory.GetFiles(work);Check("Existing startup folder probe leaves no files",StartupChecks.FolderProblem(Path.Combine(work,"not-created")) is null&&!Directory.Exists(Path.Combine(work,"not-created"))&&Directory.GetFiles(work).SequenceEqual(before));
var blockedFile=Path.Combine(work,"file");File.WriteAllText(blockedFile,"fixture");Check("Existing startup folder policy detects file in the way",StartupChecks.OutputIssue(Path.Combine(blockedFile,"render")) is {Blocking:false});
// Real Windows ACL fixtures remain confined to this new result tree.
int Acl(string path,params string[] arguments)
{
 var start=new ProcessStartInfo("icacls.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};start.ArgumentList.Add(path);foreach(var argument in arguments)start.ArgumentList.Add(argument);using var process=Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();if(!process.WaitForExit(5000)){process.Kill(true);throw new TimeoutException("Fixture ACL command");}if(process.ExitCode!=0)throw new IOException(stdout.Result+stderr.Result);return process.ExitCode;
}
var identity=Environment.UserDomainName+"\\"+Environment.UserName;
Acl(work,"/deny",identity+":(OI)(CI)(WD,AD)");
try{snapshot=await new ReleaseReadiness(Options()).SnapshotAsync();Check("Actual read-only workspace is reported without blocking native stills",snapshot.NativeStillsAvailable&&snapshot.Items.Single(i=>i.Feature=="Preparation workspace").State==ReadinessState.Error);}
finally{Acl(work,"/remove:d",identity);}
Acl(app,"/deny",identity+":(OI)(CI)(WD,AD)");
try{snapshot=await new ReleaseReadiness(Options()).SnapshotAsync();Check("Read-only installation is a valid readiness input",snapshot.NativeStillsAvailable&&snapshot.Items.Single(i=>i.Feature=="Photographic GPU stills").State==ReadinessState.Ready&&!File.Exists(Path.Combine(app,"probe.tmp")));}
finally{Acl(app,"/remove:d",identity);}
snapshot=await new ReleaseReadiness(Options(startup:[new("opengl",true,"Fixture graphics requirement","Fixture OpenGL unavailable")])).SnapshotAsync();Check("Native availability follows existing blocking startup findings",!snapshot.NativeStillsAvailable&&snapshot.Items.Single(i=>i.Feature=="Native stills").State==ReadinessState.Unsupported);
await PreparationIdleChecks.RunAsync(root,app,Check);
File.WriteAllText(Path.Combine(root,"results.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));return 0;
