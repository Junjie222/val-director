using System.Reflection;
using System.Text.Json;

if(args.FirstOrDefault()=="--read-only")
{
 var denied=false;try{File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"must-not-write.txt"),"write");}catch(UnauthorizedAccessException){denied=true;}
 if(!denied)return 3;
 var storageType=Assembly.GetExecutingAssembly().GetType("ValorantMvm.PhotographicStorage",true)!;
 using var storage=(IDisposable)Activator.CreateInstance(storageType,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,new object?[]{args[1],"readonly-fixture","readonly-session"},null)!;
 using var job=(IDisposable)storageType.GetMethod("CreateJob",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(storage,null)!;
 return 0;
}
var root=Path.GetFullPath(args.Single());Directory.CreateDirectory(root);var checks=new List<object>();var failed=0;
void Check(string name,bool pass){checks.Add(new{Name=name,Passed=pass});Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)failed++;}
const BindingFlags All=BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
var type=Assembly.GetExecutingAssembly().GetType("ValorantMvm.PhotographicStorage");
Check("Owned storage lifecycle exists independently of the install directory",type is not null);
if(type is not null)
{
 string Resolve(string? configured,string local)=>(string)type.GetMethod("ResolveRoot",All)!.Invoke(null,new object?[]{new Func<string,string?>(_=>configured),local})!;
 var local=Path.Combine(root,"profile");Check("Default root uses injected per-user LocalApplicationData",Resolve(null,local)==Path.Combine(local,"VALORANT Movie Maker","photographic-work"));
 var explicitRoot=Path.Combine(root,"explicit work");Check("Explicit override is normalized",Resolve(Path.Combine(explicitRoot,"..","explicit work"),local)==explicitRoot);Check("Blank override uses per-user storage",Resolve("  ",local)==Resolve(null,local));
 var savedOverride=Environment.GetEnvironmentVariable("MVM_PHOTOGRAPHIC_WORK");Environment.SetEnvironmentVariable("MVM_PHOTOGRAPHIC_WORK",explicitRoot);
 try{using var configuredStore=(IDisposable)Activator.CreateInstance(type,All,null,new object?[]{null,"configured-owner","configured-session"},null)!;using var configuredJob=(IDisposable)type.GetMethod("CreateJob",All)!.Invoke(configuredStore,null)!;var configuredPath=(string)configuredJob.GetType().GetProperty("Directory",All)!.GetValue(configuredJob)!;Check("Default storage constructor honors the environment override",Path.GetDirectoryName(configuredPath)==explicitRoot);}
 finally{Environment.SetEnvironmentVariable("MVM_PHOTOGRAPHIC_WORK",savedOverride);}
 var relativeRejected=false;try{Resolve("relative-work",local);}catch(TargetInvocationException e)when(e.InnerException is ArgumentException){relativeRejected=true;}Check("Ambiguous relative override is rejected",relativeRejected);
 var installation=Path.Combine(root,"read-only-install");Directory.CreateDirectory(installation);foreach(var file in Directory.EnumerateFiles(AppContext.BaseDirectory))File.Copy(file,Path.Combine(installation,Path.GetFileName(file)));
 int Run(string executable,params string[] arguments){var start=new System.Diagnostics.ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=installation,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var argument in arguments)start.ArgumentList.Add(argument);using var process=System.Diagnostics.Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();if(!process.WaitForExit(10000)){process.Kill(true);throw new TimeoutException(executable);}if(process.ExitCode!=0)Console.WriteLine(executable+" exit "+process.ExitCode+": "+stdout.GetAwaiter().GetResult()+stderr.GetAwaiter().GetResult());return process.ExitCode;}
 var identity=Environment.UserDomainName+"\\"+Environment.UserName;var restricted=Run("icacls.exe",installation,"/deny",identity+":(WD,AD)")==0;
 try{Check("Actual read-only installation can create work in an injected user folder",restricted&&Run("dotnet.exe",Path.Combine(installation,"PhotographicStorage.dll"),"--read-only",Path.Combine(root,"read-only-user-work"))==0&&!File.Exists(Path.Combine(installation,"must-not-write.txt")));}
 finally{if(Run("icacls.exe",installation,"/remove:d",identity)!=0)throw new IOException("Could not restore controlled installation fixture permissions");}
 dynamic Store(string path,string owner="fixture-owner",string session="fixture-session")=>Activator.CreateInstance(type,All,null,new object?[]{path,owner,session},null)!;
 var work=Resolve(null,local);dynamic store=Store(work);dynamic active=store.CreateJob();var activePath=(string)active.Directory;
 Check("Job is created under user root without touching installed binaries",Path.GetDirectoryName(activePath)==work&&!Directory.Exists(Path.Combine(AppContext.BaseDirectory,"photographic-work")));
 var unknown=Path.Combine(work,"owner-files");Directory.CreateDirectory(unknown);File.WriteAllText(Path.Combine(unknown,"preserve.txt"),"owner");
 string Complete(dynamic job,string name){var receipt=Path.Combine(root,name+".photographic.json");File.WriteAllText(receipt,"{\"complete\":true}");job.Complete(receipt);return (string)job.Directory;}
 dynamic completed=store.CreateJob();var completedPath=Complete(completed,"complete");Directory.CreateDirectory(completed.SceneDirectory);File.WriteAllText(Path.Combine((string)completed.SceneDirectory,"cycles-base.png.photographic.json"),"{\"schema\":\"mvm-photographic-render-1\",\"complete\":true}");
 dynamic locked=store.CleanupCompleted(new[]{completedPath});Check("Live job lease prevents cleanup even after completion",(int)locked.Deleted==0&&Directory.Exists(completedPath));completed.Dispose();
 dynamic badReceipt=store.CreateJob();var invalid=Path.Combine(root,"incomplete.json");File.WriteAllText(invalid,"{\"complete\":false}");var rejected=false;try{badReceipt.Complete(invalid);}catch(InvalidDataException){rejected=true;}Check("Incomplete render receipt cannot complete a job",rejected);badReceipt.Fail();var badPath=(string)badReceipt.Directory;badReceipt.Dispose();
 dynamic cancelled=store.CreateJob();cancelled.Cancel();var cancelPath=(string)cancelled.Directory;cancelled.Dispose();
 dynamic failedJob=store.CreateJob();failedJob.Fail();var failedPath=(string)failedJob.Directory;File.WriteAllText(Path.Combine(failedPath,"error.log"),"diagnostics");failedJob.Dispose();
 dynamic foreignStore=Store(work,"other-owner","foreign-session");dynamic foreign=foreignStore.CreateJob();var foreignPath=Complete(foreign,"foreign");foreign.Dispose();foreignStore.Dispose();
 dynamic liveStore=Store(work,"fixture-owner","other-session");dynamic otherSession=liveStore.CreateJob();var otherSessionPath=Complete(otherSession,"other-session");otherSession.Dispose();
 dynamic priorStore=Store(work,"fixture-owner","prior-session");dynamic priorJob=priorStore.CreateJob();var priorPath=Complete(priorJob,"prior-session");priorJob.Dispose();priorStore.Dispose();
 dynamic nested=store.CreateJob();var nestedPath=Complete(nested,"nested");nested.Dispose();var external=Path.Combine(root,"external");Directory.CreateDirectory(external);File.WriteAllText(Path.Combine(external,"keep.txt"),"keep");
 // Windows junctions need no elevated symlink privilege. This fixture only links controlled workspace paths.
 var link=Path.Combine(nestedPath,"linked");var psi=new System.Diagnostics.ProcessStartInfo("cmd.exe"){UseShellExecute=false,CreateNoWindow=true};foreach(var a in new[]{"/d","/c","mklink","/J",link,external})psi.ArgumentList.Add(a);using(var p=System.Diagnostics.Process.Start(psi)!){p.WaitForExit();if(p.ExitCode!=0)throw new IOException("Could not create junction fixture");}
 dynamic result=store.CleanupCompleted(new[]{unknown,activePath,badPath,cancelPath,failedPath,foreignPath,otherSessionPath,nestedPath,completedPath,work,external});
 Check("Only explicitly selected owned completed inactive jobs are removed",(int)result.Deleted==1&&!Directory.Exists(completedPath));
 Check("Unknown active failed cancelled foreign and other-session jobs survive",new[]{unknown,activePath,badPath,cancelPath,failedPath,foreignPath,otherSessionPath}.All(Directory.Exists));
 Check("Linked descendants and their targets survive cleanup",Directory.Exists(nestedPath)&&File.ReadAllText(Path.Combine(external,"keep.txt"))=="keep");
 Check("Cleanup reports rejected selections",(int)result.Skipped>=10);
 dynamic historical=store.CleanupCompleted(new[]{priorPath});Check("Completed jobs from an inactive prior session can be explicitly cleaned",(int)historical.Deleted==1&&!Directory.Exists(priorPath));
 dynamic imageJob=store.CreateJob();var imageJobPath=(string)imageJob.Directory;var userImage=Path.Combine(imageJobPath,"user-final.png");File.WriteAllText(userImage,"final image");var imageReceipt=Path.Combine(root,"internal-output.photographic.json");File.WriteAllText(imageReceipt,JsonSerializer.Serialize(new{complete=true,output=userImage}));imageJob.Complete(imageReceipt);imageJob.Dispose();
 dynamic imageCleanup=store.CleanupCompleted(new[]{imageJobPath});Check("A final output referenced inside work is preserved rather than pruned",(int)imageCleanup.Deleted==0&&File.Exists(userImage));
 dynamic receiptJob=store.CreateJob();var receiptJobPath=(string)receiptJob.Directory;var internalReceipt=Path.Combine(receiptJobPath,"final.photographic.json");File.WriteAllText(internalReceipt,"{\"complete\":true}");receiptJob.Complete(internalReceipt);receiptJob.Dispose();dynamic receiptCleanup=store.CleanupCompleted(new[]{receiptJobPath});Check("A final receipt stored inside work is preserved rather than pruned",(int)receiptCleanup.Deleted==0&&File.Exists(internalReceipt));
 dynamic destinationJob=store.CreateJob();var destinationPath=Complete(destinationJob,"cross-job-destination");destinationJob.Dispose();dynamic sourceJob=store.CreateJob();var crossImage=Path.Combine(destinationPath,"another-final.png");var crossReceipt=crossImage+".photographic.json";var crossLog=crossImage+".render.json";File.WriteAllText(crossLog,"{\"Format\":\"mvm-render-log-1\",\"Status\":\"rendering\"}");
 dynamic activeDestinationCleanup=store.CleanupCompleted(new[]{destinationPath});Check("An active render report in another completed job prevents cleanup",(int)activeDestinationCleanup.Deleted==0&&File.Exists(crossLog));
 destinationJob=store.CreateJob();destinationPath=Complete(destinationJob,"cross-job-completed-destination");destinationJob.Dispose();crossImage=Path.Combine(destinationPath,"another-final.png");crossReceipt=crossImage+".photographic.json";File.WriteAllText(crossImage,"another final image");File.WriteAllText(crossReceipt,JsonSerializer.Serialize(new{schema="mvm-photographic-finished-1",complete=true,output=crossImage}));sourceJob.Complete(crossReceipt);sourceJob.Dispose();
 dynamic crossCleanup=store.CleanupCompleted(new[]{destinationPath});Check("Another job's final image and receipt survive destination cleanup",(int)crossCleanup.Deleted==0&&File.Exists(crossImage)&&File.Exists(crossReceipt));
 var outputGuard=type.GetMethod("ValidateOutputFolder",All);var outputGuardWorks=false;
 if(outputGuard is not null){var ownBlocked=false;var oldBlocked=false;try{outputGuard.Invoke(null,new object?[]{destinationPath,work});}catch(TargetInvocationException e)when(e.InnerException is IOException){ownBlocked=true;}try{outputGuard.Invoke(null,new object?[]{destinationPath,Path.Combine(root,"different-current-root")});}catch(TargetInvocationException e)when(e.InnerException is IOException){oldBlocked=true;}outputGuard.Invoke(null,new object?[]{Path.Combine(root,"final-output"),work});outputGuardWorks=ownBlocked&&oldBlocked;}
 Check("Final output excludes current work and marked older work across roots",outputGuardWorks);
 var listed=(System.Collections.IEnumerable)store.ListJobs();Check("Listing identifies retained jobs without pruning",listed.Cast<object>().Count()>=8);
 active.Dispose();
 liveStore.Dispose();foreignStore.Dispose();store.Dispose();
 // Root itself may be a redirected folder: no writes or cleanup through it.
 var rootLink=Path.Combine(root,"redirected-root");var junction=new System.Diagnostics.ProcessStartInfo("cmd.exe"){UseShellExecute=false,CreateNoWindow=true};foreach(var a in new[]{"/d","/c","mklink","/J",rootLink,work})junction.ArgumentList.Add(a);using(var p=System.Diagnostics.Process.Start(junction)!){p.WaitForExit();if(p.ExitCode!=0)throw new IOException("Could not create root junction fixture");}
 var linkedRejected=false;try{Store(rootLink).CreateJob();}catch(TargetInvocationException e)when(e.InnerException is IOException){linkedRejected=true;}Check("Reparse work root is refused before creating a job",linkedRejected);
}
File.WriteAllText(Path.Combine(root,"results.json"),JsonSerializer.Serialize(new{Passed=failed==0,Failed=failed,Checks=checks.Count,Results=checks},new JsonSerializerOptions{WriteIndented=true}));return failed==0?0:1;
