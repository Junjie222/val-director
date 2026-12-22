using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace ValorantMvm;
// --verify-crash-safety <new-dir> [cpu|studio]: crash reports, recovery copies, the next-start notice, startup checks and error dialogs.
// CPU: real child processes of this build (--crash-probe) crash on the UI thread and on a background thread (one report each, all fields:
// UTC time, build hash, OS, GPU, last action, replay build, project, exception; a recovery copy that opens and holds the unsaved edit while
// the original file keeps its bytes; the session marker goes), fault unobserved tasks (non-fatal reports, at most 3, no recovery, the app
// keeps running and exits normally), hang and are killed (the marker of a dead session becomes an "unrecorded" report at the next start,
// with the last action it saved; a live session's marker is left alone), exit normally (nothing left), and run with
// MVM_CRASH_REPORTS_OFF=1 or off-screen without a check forcing it (nothing written). The next start offers the newest unseen report of
// a closed session once. Startup checks: the real OpenGL probe on this PC (4.6 present; an impossible 9.9 request reports what was found),
// the wording for a missing OpenGL 4.6 / 4.1, the encoder lookup (bundled, PATH, missing), the render-folder probe (writable, missing but
// creatable without creating it, a file in the way, a missing drive, write access denied by an ACL) leaving nothing behind.
// Studio: Home shows the crash notice and the startup issues (screenshots), Open report / Copy details / Open recovered copy / dismiss work;
// a clean Home shows none. The Studio error dialog and the crash dialog copy full details (screenshots). A real off-screen Studio child
// with unsaved keys crashes: its report names the Studio renderer's GPU and OpenGL version, the last key action and the replay build, and
// its recovery copy holds the unsaved keys; a shot that cannot be imported shows the error dialog instead of a blocking message box.
static class CrashSafetyVerification
{
 public const string ProbeFlag="--crash-probe";
 const string ProbeMessage="crash-safety probe: deliberate failure";
 public static async Task RunAsync(string root,string scope)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Crash safety verification output must be new.");
  if(scope is not ("all" or "cpu" or "studio"))throw new ArgumentException("Scope must be cpu, studio or omitted.");
  if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  root=Path.GetFullPath(root);Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object?>();var images=new List<string>();var passed=false;string? failure=null;
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var realLogs=Stamp(CrashReporter.DefaultLogsFolder);
  try
  {
   if(scope!="studio")Cpu(root,Require,stats);
   if(scope!="cpu")await Studio(root,Require,stats,images);
   Require(Stamp(CrashReporter.DefaultLogsFolder)==realLogs,"The user's own logs folder was not touched by any of this");
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   CrashReporter.OpenForChecks=null;CrashReporter.CopyForChecks=null;CrashReporter.EnvironmentOffForChecks=null;StartupChecks.IssuesForChecks=null;StartupChecks.EnvironmentOffForChecks=null;
   File.WriteAllText(Path.Combine(root,"crash-safety-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Scope=scope,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(CrashSafetyVerification).Assembly.Location),Checks=checks,Stats=stats,Images=images.Select(Path.GetFileName).ToArray(),
    Limits="Crashes are deliberate exceptions in child processes of this build (no driver crash is induced; a killed process stands in for one). Home and dialogs are captured off-screen; issues shown on Home in the Studio part are supplied, the CPU part runs the real probes."},new JsonSerializerOptions{WriteIndented=true}));
  }
 }
 static string Stamp(string folder)=>Directory.Exists(folder)?string.Join("|",Directory.GetFiles(folder).Order(StringComparer.OrdinalIgnoreCase).Select(f=>f+":"+File.GetLastWriteTimeUtc(f).Ticks)):"missing";
 static string H(string file)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
 static int Keys(CineProject p)=>p.Shots.Sum(s=>s.Keys.Count);
 // ---------- child processes ----------
 sealed record ChildRun(int Exit,bool Finished,double Seconds,string Stderr);
 static ChildRun Child(string kind,string dir,int timeoutSeconds,Dictionary<string,string?>? env=null,Func<Process,bool>? whileRunning=null)
 {
  Directory.CreateDirectory(dir);
  var psi=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=AppContext.BaseDirectory,RedirectStandardError=true,RedirectStandardOutput=true};
  psi.ArgumentList.Add(ProbeFlag);psi.ArgumentList.Add(kind);psi.ArgumentList.Add(dir);psi.Environment["MVM_OFFSCREEN"]="1";
  if(env is not null)foreach(var (k,v) in env)psi.Environment[k]=v;
  var clock=Stopwatch.StartNew();using var p=Process.Start(psi)!;var err=p.StandardError.ReadToEndAsync();_=p.StandardOutput.ReadToEndAsync();
  if(whileRunning is not null&&!whileRunning(p)){try{p.Kill(true);}catch(InvalidOperationException){}p.WaitForExit();return new(-1,false,clock.Elapsed.TotalSeconds,"killed by the check");}
  var done=p.WaitForExit(timeoutSeconds*1000);if(!done){try{p.Kill(true);}catch(InvalidOperationException){}}p.WaitForExit();
  var stderr=err.Wait(5000)?err.Result:"";File.WriteAllText(Path.Combine(dir,"child-stderr.txt"),stderr);
  return new(p.ExitCode,done,clock.Elapsed.TotalSeconds,stderr.Length>2000?stderr[..2000]:stderr);
 }
 static JsonElement Ready(string dir){var f=Path.Combine(dir,"probe-ready.json");return JsonDocument.Parse(File.ReadAllBytes(f)).RootElement.Clone();}
 static string[] Reports(string dir)=>Directory.Exists(Path.Combine(dir,"logs"))?Directory.GetFiles(Path.Combine(dir,"logs"),"crash-*.txt").Order(StringComparer.Ordinal).ToArray():[];
 static string[] Markers(string dir)=>Directory.Exists(Path.Combine(dir,"logs"))?Directory.GetFiles(Path.Combine(dir,"logs"),"session-*.json"):[];
 // ---------- CPU ----------
 static void Cpu(string root,Action<bool,string> Require,Dictionary<string,object?> stats)
 {
  var sandbox=Path.Combine(root,"cpu");Directory.CreateDirectory(sandbox);
  // ---- gating and escape hatch
  Require(CrashReporter.EnvironmentOff(n=>n=="MVM_CRASH_REPORTS_OFF"?"1":null)&&!CrashReporter.EnvironmentOff(n=>null)&&!CrashReporter.EnvironmentOff(n=>"0")&&!CrashReporter.EnvironmentOff(n=>""),"MVM_CRASH_REPORTS_OFF=1 (and only 1) is the escape hatch");
  CrashReporter.EnvironmentOffForChecks=false;
  Require(CrashReporter.Enabled(false,false)&&CrashReporter.Enabled(true,true)&&!CrashReporter.Enabled(true,false),"Crash reports are on for the user's launch; off-screen runs only when a check forces them");
  CrashReporter.EnvironmentOffForChecks=true;Require(!CrashReporter.Enabled(false,false)&&!CrashReporter.Enabled(true,true),"The escape hatch turns them off everywhere");
  Require(!CrashReporter.Install(Application.Current,true)&&!CrashReporter.Installed,"With the escape hatch set, Install wires nothing");CrashReporter.EnvironmentOffForChecks=null;
  Require(StartupChecks.Enabled(false,false)&&StartupChecks.Enabled(true,true)&&!StartupChecks.Enabled(true,false),"Startup checks run for the user's launch; off-screen runs only use issues a check supplies");
  Require(StartupChecks.EnvironmentOff(n=>n=="MVM_STARTUP_CHECKS_OFF"?"1":null)&&!StartupChecks.EnvironmentOff(n=>null)&&!StartupChecks.EnvironmentOff(n=>"0"),"MVM_STARTUP_CHECKS_OFF=1 (and only 1) turns the startup checks off");
  StartupChecks.EnvironmentOffForChecks=true;Require(!StartupChecks.Enabled(false,false)&&!StartupChecks.Enabled(true,true),"and then nothing is checked or shown");StartupChecks.EnvironmentOffForChecks=null;
  // ---- 1. a crash on the UI thread
  var ui=Path.Combine(sandbox,"ui");var run=Child("ui",ui,90);stats["UiProbe"]=run;
  Require(run.Finished&&run.Exit!=0,$"The UI-thread crash still closes the app (exit {run.Exit}, {run.Seconds:0.0} s)");
  var ready=Ready(ui);var reports=Reports(ui);Require(reports.Length==1,$"Exactly one report for one crash ({reports.Length}): the UI handler and the process-wide handler do not both write");
  var text=File.ReadAllText(reports[0]);var f=CrashReporter.Fields(text);stats["UiReport"]=text.Length>6000?text[..6000]:text;
  Require(text.StartsWith("Valorant Director crash report",StringComparison.Ordinal),"The report starts with its title");
  Require(f.TryGetValue("Time (UTC)",out var t)&&t.EndsWith('Z')&&DateTimeOffset.TryParse(t,CultureInfo.InvariantCulture,DateTimeStyles.AdjustToUniversal,out var when)&&Math.Abs((DateTimeOffset.UtcNow-when).TotalMinutes)<5,"Time (UTC) is a UTC timestamp of the crash: "+f.GetValueOrDefault("Time (UTC)"));
  Require(f.GetValueOrDefault("Fatal")=="yes"&&f.GetValueOrDefault("Kind","").Contains("UI thread",StringComparison.Ordinal),"Kind: the UI thread; Fatal: yes");
  var buildHash=H(typeof(CrashSafetyVerification).Assembly.Location);Require(f.GetValueOrDefault("Build","").EndsWith("SHA-256 "+buildHash,StringComparison.Ordinal),"Build carries this build's SHA-256");
  Require(f.GetValueOrDefault("OS","").Contains(RuntimeInformation.OSDescription,StringComparison.Ordinal),"OS carries the Windows version and .NET runtime");
  Require(f.GetValueOrDefault("GPU")=="Probe vendor / Probe renderer 9000 / OpenGL 4.6.0 probe (startup check)","GPU carries the vendor, renderer and OpenGL version noted: "+f.GetValueOrDefault("GPU"));
  Require(f.GetValueOrDefault("Last action","").StartsWith("Key: "+Keybinds.Label(KeyAction.AddKey)+" (",StringComparison.Ordinal),"Last action: the last key or menu action, with its age: "+f.GetValueOrDefault("Last action"));
  Require(f.GetValueOrDefault("Replay","").Contains(ReplayPacks.Pearl.Build,StringComparison.Ordinal)&&f.GetValueOrDefault("Replay","").Contains(ReplayPacks.Pearl.ReplaySha256,StringComparison.Ordinal),"Replay: the active replay's build and SHA-256");
  var projectPath=ready.GetProperty("ProjectPath").GetString()!;Require(f.GetValueOrDefault("Project")==projectPath+" · unsaved changes: yes","Project: its file and that it had unsaved changes");
  var recovery=f.GetValueOrDefault("Recovery copy","");
  Require(CineProjectStore.IsRecoveryFile(recovery)&&File.Exists(recovery)&&string.Equals(Path.GetDirectoryName(recovery),Path.GetDirectoryName(projectPath),StringComparison.OrdinalIgnoreCase),"A recovery copy was written beside the project: "+recovery);
  var recovered=CineProjectStore.Read(recovery);Require(recovered.Notes=="unsaved edit from the crash probe (UI snapshot)","The recovery copy opens and holds the unsaved edit, captured on the UI thread");
  Require(H(projectPath)==ready.GetProperty("OriginalSha256").GetString()&&CineProjectStore.Read(projectPath).Notes=="","The original project file keeps its exact bytes");
  Require(text.Contains("\nException:",StringComparison.Ordinal)&&text.Contains("System.InvalidOperationException: "+ProbeMessage+" (UI thread)",StringComparison.Ordinal)&&text.Contains("   at ",StringComparison.Ordinal),"Exception: type, message and stack");
  Require(Markers(ui).Length==0,"The crashed session's marker is replaced by its report");
  var logs=Path.Combine(ui,"logs");var notice=CrashReporter.ReadPrevious(logs,Environment.ProcessId);
  Require(notice is not null&&notice.ReportPath==reports[0]&&notice.Recorded&&notice.RecoveryPath==recovery&&notice.Summary.StartsWith("System.InvalidOperationException: "+ProbeMessage,StringComparison.Ordinal)&&notice.Text==text,"The next start offers it: summary, report and recovery copy");
  CrashReporter.MarkSeen(notice!);Require(CrashReporter.ReadPrevious(logs,Environment.ProcessId) is null,"Once shown it is not offered again");
  // ---- 2. a crash on a background thread
  var bg=Path.Combine(sandbox,"thread");run=Child("thread",bg,90);stats["ThreadProbe"]=run;reports=Reports(bg);
  Require(run.Finished&&run.Exit!=0&&reports.Length==1,$"A background-thread crash closes the app and writes one report (exit {run.Exit}, {reports.Length} reports)");
  text=File.ReadAllText(reports[0]);f=CrashReporter.Fields(text);recovery=f.GetValueOrDefault("Recovery copy","");
  Require(f.GetValueOrDefault("Kind","").Contains("background thread; the app closed",StringComparison.Ordinal)&&f.GetValueOrDefault("Fatal")=="yes","Kind: a background thread; Fatal: yes");
  Require(File.Exists(recovery)&&CineProjectStore.Read(recovery).Notes=="unsaved edit from the crash probe (UI snapshot)","Its recovery copy is still captured on the UI thread");
  Require(text.Contains(ProbeMessage+" (background thread)",StringComparison.Ordinal)&&Markers(bg).Length==0,"Its exception is recorded and its marker is gone");
  // ---- 3. unobserved task failures do not close the app
  var task=Path.Combine(sandbox,"task");run=Child("task",task,90);stats["TaskProbe"]=run;reports=Reports(task);
  Require(run.Finished&&run.Exit==0,$"Unobserved task failures leave the app running; it then exits normally (exit {run.Exit})");
  Require(reports.Length==CrashReporter.MaxUnobservedReports,$"Five failed tasks write {CrashReporter.MaxUnobservedReports} reports, not more ({reports.Length})");
  Require(reports.All(r=>{var x=CrashReporter.Fields(File.ReadAllText(r));return x.GetValueOrDefault("Fatal")=="no"&&x.GetValueOrDefault("Recovery copy")=="Not written: the app kept running.";}),"Each is marked Fatal: no, with no recovery copy");
  Require(!Directory.Exists(Path.Combine(task,"Projects"))||!Directory.GetFiles(Path.Combine(task,"Projects")).Any(CineProjectStore.IsRecoveryFile),"No recovery file was written");
  Require(Markers(task).Length==0&&CrashReporter.ReadPrevious(Path.Combine(task,"logs"),Environment.ProcessId) is null,"A normal exit removes the marker; non-fatal reports are never offered as a closed session");
  // ---- 4. a session that dies without its handler (killed) leaves its marker; the next start turns it into a report
  var hang=Path.Combine(sandbox,"hang");string? liveCheck=null;
  run=Child("hang",hang,90,null,p=>
  {
   for(var i=0;i<300&&!File.Exists(Path.Combine(hang,"probe-ready.json"));i++)Thread.Sleep(100);
   Thread.Sleep(4500);// the marker timer saves the last action within 2 s
   var live=CrashReporter.ReadPrevious(Path.Combine(hang,"logs"),Environment.ProcessId);liveCheck=live is null&&Markers(hang).Length==1?"kept":"offered";return false;
  });
  Require(liveCheck=="kept","A running session's marker is left alone (no notice while it is alive)");
  Require(Markers(hang).Length==1&&Reports(hang).Length==0,"Killed: no handler ran, the marker stays");
  var hangNotice=CrashReporter.ReadPrevious(Path.Combine(hang,"logs"),Environment.ProcessId);reports=Reports(hang);
  Require(hangNotice is {Recorded:false}&&reports.Length==1&&Markers(hang).Length==0,"The next start turns the dead session's marker into a report and offers it");
  f=CrashReporter.Fields(File.ReadAllText(reports[0]));stats["HangReport"]=File.ReadAllText(reports[0]);
  Require(f.GetValueOrDefault("Kind","").StartsWith(CrashReporter.UnrecordedKind,StringComparison.Ordinal)&&f.GetValueOrDefault("Fatal")=="yes","It says no details were recorded");
  Require(f.GetValueOrDefault("Last action","").StartsWith("Menu: Render › Render work area (at ",StringComparison.Ordinal)&&f.GetValueOrDefault("GPU","").Contains("Probe renderer 9000",StringComparison.Ordinal)&&f.GetValueOrDefault("Replay","").Contains(ReplayPacks.Pearl.ReplaySha256,StringComparison.Ordinal),"It keeps the last action, GPU and replay the session saved: "+f.GetValueOrDefault("Last action"));
  // ---- 5. a normal exit leaves nothing
  var clean=Path.Combine(sandbox,"clean");run=Child("clean",clean,60);
  Require(run.Finished&&run.Exit==0&&Reports(clean).Length==0&&Markers(clean).Length==0,"A normal run and exit leaves no report and no marker");
  // ---- 6. the escape hatch and an off-screen run that is not forced write nothing
  var off=Path.Combine(sandbox,"off");run=Child("ui",off,90,new(){["MVM_CRASH_REPORTS_OFF"]="1"});
  Require(run.Finished&&run.Exit!=0&&Reports(off).Length==0&&Markers(off).Length==0&&!Directory.GetFiles(Path.Combine(off,"Projects")).Any(CineProjectStore.IsRecoveryFile),"MVM_CRASH_REPORTS_OFF=1: the crash closes the app as before and writes nothing");
  var unforced=Path.Combine(sandbox,"unforced");run=Child("unforced",unforced,90);
  Require(run.Finished&&run.Exit!=0&&Reports(unforced).Length==0&&Markers(unforced).Length==0,"Off-screen without a check forcing it: nothing is installed, nothing written");
  // ---- 7. which report is offered
  var pick=Path.Combine(sandbox,"pick");Directory.CreateDirectory(pick);
  string Synthetic(string name,DateTimeOffset at,bool fatal){var p=Path.Combine(pick,name);File.WriteAllText(p,$"Valorant Director crash report\nTime (UTC): {CrashReporter.Utc(at)}\nKind: synthetic\nFatal: {(fatal?"yes":"no")}\nRecovery copy: Not needed: no project was open.\n\nException:\nSystem.Exception: {name}\n");return p;}
  var now=DateTimeOffset.UtcNow;var older=Synthetic("crash-20260101-000000-000-1.txt",now.AddHours(-3),true);var newer=Synthetic("crash-20260101-000000-000-2.txt",now.AddHours(-2),true);Synthetic("crash-20260101-000000-000-3.txt",now.AddHours(-1),false);
  File.WriteAllText(Path.Combine(pick,"crash-garbage.txt"),"not a report");
  var picked=CrashReporter.ReadPrevious(pick,Environment.ProcessId);
  Require(picked?.ReportPath==newer&&File.Exists(older+".seen")&&!File.Exists(newer+".seen"),"The newest unseen fatal report is offered; older ones are marked seen; non-fatal and unreadable files are ignored");
  Require(CrashReporter.ReadPrevious(pick,Environment.ProcessId)?.ReportPath==newer,"Until it is shown it stays offered");
  // a live process's marker (this check) is kept; the same pid with another start time (pid reuse) is a dead session
  using(var me=Process.GetCurrentProcess())
  {
   var start=me.StartTime.ToUniversalTime();
   File.WriteAllText(Path.Combine(pick,"session-1.json"),JsonSerializer.Serialize(new{Format="mvm-session-1",Pid=Environment.ProcessId,ProcessStartUtc=CrashReporter.Utc(start),StartedUtc=CrashReporter.Utc(start)}));
   CrashReporter.ReadPrevious(pick,-1);Require(File.Exists(Path.Combine(pick,"session-1.json")),"A marker of a process that is still running is kept");
   File.WriteAllText(Path.Combine(pick,"session-1.json"),JsonSerializer.Serialize(new{Format="mvm-session-1",Pid=Environment.ProcessId,ProcessStartUtc=CrashReporter.Utc(start.AddHours(-1)),StartedUtc=CrashReporter.Utc(start.AddHours(-1))}));
   var reused=CrashReporter.ReadPrevious(pick,-1);Require(!File.Exists(Path.Combine(pick,"session-1.json"))&&reused is {Recorded:false},"The same process id with another start time (reused id) is a dead session");
  }
  // pruning
  var prune=Path.Combine(sandbox,"prune");Directory.CreateDirectory(prune);
  for(var i=0;i<25;i++){var p=Path.Combine(prune,$"crash-2026010{i/10}-0000{i%10}0-000-1.txt");File.WriteAllText(p,"x");File.SetLastWriteTimeUtc(p,DateTime.UtcNow.AddMinutes(-100+i));File.WriteAllText(p+".seen","");}
  CrashReporter.Prune(prune);var kept=Directory.GetFiles(prune,"crash-*.txt");
  Require(kept.Length==CrashReporter.KeepReports&&Directory.GetFiles(prune,"*.seen").Length==CrashReporter.KeepReports&&kept.All(k=>File.GetLastWriteTimeUtc(k)>DateTime.UtcNow.AddMinutes(-96)),$"The logs folder keeps the newest {CrashReporter.KeepReports} reports");
  // ---- 8. wording that never depends on culture
  var culture=CultureInfo.CurrentCulture;try{CultureInfo.CurrentCulture=new CultureInfo("de-DE");CrashReporter.Note("Key: Play");var la=CrashReporter.LastActionText(DateTimeOffset.UtcNow.AddSeconds(2.5));
   Require(System.Text.RegularExpressions.Regex.IsMatch(la,@"^Key: Play \(\d+\.\d s before\)$")&&CrashReporter.Utc(new DateTimeOffset(2026,11,6,1,2,3,456,TimeSpan.FromHours(5)))=="2026-11-05T20:02:03.456Z","Times and ages use invariant formats under any culture: "+la);}finally{CultureInfo.CurrentCulture=culture;}
  CrashReporter.NoteGpu("A","Renderer A","4.6.0 A","renderer");CrashReporter.NoteGpu("B","Renderer B","4.6.0 B","startup");
  Require(CrashReporter.GpuText=="A / Renderer A / OpenGL 4.6.0 A (Studio renderer)","The Studio renderer's own strings win over the startup probe's");
  CrashReporter.ResetForChecks();Require(CrashReporter.GpuText.StartsWith("not known yet",StringComparison.Ordinal)&&CrashReporter.LastActionText(DateTimeOffset.UtcNow)=="none recorded"&&CrashReporter.ReplayText=="none open","Unknown facts say so");
  // ---- 9. the recovery copy helper
  var rc=Path.Combine(sandbox,"recovery");var projects=Path.Combine(rc,"Projects");var bytes=CineProjectStore.Serialize(CineProject.CreateNew("Kept",ReplayPacks.Pearl.ReplaySha256,ReplayPacks.Pearl.ReplayPath));
  var beside=CineProjectSession.WriteRecoveryCopy(Path.Combine(rc,"Films","My film.mvmcine"),"My film",projects,bytes);
  Directory.CreateDirectory(Path.Combine(rc,"Films"));var beside2=CineProjectSession.WriteRecoveryCopy(Path.Combine(rc,"Films","My film.mvmcine"),"My film",projects,bytes);
  var untitled=CineProjectSession.WriteRecoveryCopy(null,"Untitled: film?",projects,bytes);
  Require(beside is not null&&Path.GetDirectoryName(beside)==projects&&beside2 is not null&&Path.GetDirectoryName(beside2)==Path.Combine(rc,"Films")&&Path.GetFileName(beside2).StartsWith("My film.unsaved-recovery.",StringComparison.Ordinal),"Recovery copies go beside the project, else into the Projects folder");
  Require(untitled is not null&&CineProjectStore.IsRecoveryFile(untitled)&&Path.GetFileName(untitled).StartsWith("Untitled_ film_.unsaved-recovery.",StringComparison.Ordinal)&&File.ReadAllBytes(untitled).AsSpan().SequenceEqual(bytes),"A project that was never saved gets a safe file name; bytes are exact");
  // ---- 10. startup checks: OpenGL
  var clock=Stopwatch.StartNew();var gl=StartupChecks.RunProbe(4,6);var glMs=clock.Elapsed.TotalMilliseconds;stats["OpenGlProbe"]=gl;stats["OpenGlProbeMs"]=glMs;
  Require(gl.Supported&&gl.Vendor is {Length:>0}&&gl.Renderer is {Length:>0}&&StartupChecks.ParseVersion(gl.Version) is {Major:4,Minor:>=6},$"This PC: an OpenGL 4.6 context is available ({gl.Vendor} / {gl.Renderer} / {gl.Version})");
  Require(glMs<5000&&StartupChecks.GlIssue(gl,false) is null,$"The probe takes {glMs:0} ms and reports no issue here");
  var impossible=StartupChecks.RunProbe(9,9);var impossibleIssue=StartupChecks.GlIssue(impossible,false);stats["ImpossibleProbe"]=impossible;stats["ImpossibleIssue"]=impossibleIssue;
  Require(!impossible.Supported&&impossible.Version is not null&&impossibleIssue is {Blocking:true,Id:"opengl"}&&impossibleIssue.Text.Contains("this PC offers OpenGL "+StartupChecks.Short(impossible.Version),StringComparison.Ordinal),"A version the driver cannot create fails with what the PC offers: "+impossibleIssue?.Text);
  var old=StartupChecks.GlIssue(new(false,4,6,"Intel","Intel(R) HD Graphics 4000","4.0.0 - Build 10.18.10.4252",null),false);
  Require(old is {Blocking:true,Title:"OpenGL 4.6 is not available"}&&old.Text.StartsWith("The Studio draws replays with OpenGL 4.6, but this PC offers OpenGL 4.0 on Intel(R) HD Graphics 4000. Update the graphics driver",StringComparison.Ordinal),"An old driver: "+old?.Text);
  Require(gl.Tracing is not null&&StartupChecks.TracingIssue(gl) is null==gl.Tracing&&StartupChecks.TracingIssue(new(true,4,6,"Intel","Intel(R) UHD Graphics","4.6.0",null){Tracing=false}) is {Blocking:false,Id:"tracing"},"A graphics card without bindless textures is told that path tracing is not available, and nothing else is blocked");
  var none=StartupChecks.GlIssue(new(false,4,6,null,null,null,"no OpenGL driver answered (a basic display driver or remote session)"),false);
  Require(none is not null&&none.Text.Contains("but no OpenGL driver answered (a basic display driver or remote session)",StringComparison.Ordinal),"No driver: "+none?.Text);
  Require(StartupChecks.GlIssue(new(false,4,1,"x","y","3.3.0",null),true)?.Title=="OpenGL 4.1 is not available","With MVM_GL_41=1 the requirement is OpenGL 4.1");
  Require(StartupChecks.Short("4.6.0 NVIDIA 581.57")=="4.6"&&StartupChecks.ParseVersion("4.1 INTEL-18.5.6") is (4,1)&&StartupChecks.ParseVersion("garbage") is null&&StartupChecks.ParseVersion(null) is null,"OpenGL version strings are read as major.minor");
  StartupChecks.LastProbe=new(false,4,6,"Intel","Intel(R) HD Graphics 4000","4.0.0 - Build 10.18.10.4252",null);
  var failed=StartupChecks.RendererFailure(new InvalidOperationException("context creation failed"));StartupChecks.LastProbe=gl;var passedFailure=StartupChecks.RendererFailure(new InvalidOperationException("context creation failed"));
  Require(failed.StartsWith("OpenGL 4.6 is not available. The Studio draws replays",StringComparison.Ordinal)&&failed.EndsWith("(context creation failed)",StringComparison.Ordinal)&&passedFailure=="The renderer could not start: context creation failed","A Studio that cannot start names OpenGL when the probe found it missing, else keeps its message");
  // ---- 11. startup checks: the movie encoder
  var enc=Path.Combine(sandbox,"encoder");var withMedia=Path.Combine(enc,"app");Directory.CreateDirectory(Path.Combine(withMedia,"media"));File.WriteAllBytes(Path.Combine(withMedia,"media","ffmpeg.exe"),[]);
  var onPath=Path.Combine(enc,"tools");Directory.CreateDirectory(onPath);File.WriteAllBytes(Path.Combine(onPath,"ffmpeg.exe"),[]);var bare=Path.Combine(enc,"bare");Directory.CreateDirectory(bare);
  Require(StartupChecks.EncoderIssue(withMedia,"",system:false)==null&&StartupChecks.EncoderIssue(bare,Path.Combine(enc,"missing")+";\""+onPath+"\"",system:false)==null&&StartupChecks.EncoderIssue(bare,"",Path.Combine(onPath,"ffmpeg.exe"),false)==null&&StartupChecks.EncoderIssue(bare,"",system:true)==null,"The bundled encoder, one chosen in Setup, one on PATH, or Windows' own is found");
  var noEncoder=StartupChecks.EncoderIssue(bare,Path.Combine(enc,"missing"),system:false);stats["EncoderIssue"]=noEncoder;
  Require(noEncoder is {Id:"ffmpeg",Blocking:false,Title:"Movie export is unavailable"}&&noEncoder.Text.Contains("PNG and EXR image sequences and stills still work",StringComparison.Ordinal),"No encoder: a warning only, saying image sequences still work");
  stats["ThisAppEncoder"]=VideoExport.TryFindEncoder(AppContext.BaseDirectory,Environment.GetEnvironmentVariable("PATH"));
  // ---- 12. startup checks: the render folder
  var outRoot=Path.Combine(sandbox,"output");var writable=Path.Combine(outRoot,"Renders");Directory.CreateDirectory(writable);
  string Listing(string d)=>string.Join("|",Directory.GetFileSystemEntries(d,"*",SearchOption.AllDirectories).Order(StringComparer.Ordinal));var before=Listing(outRoot);
  Require(StartupChecks.FolderProblem(writable) is null&&Listing(outRoot)==before,"A writable folder passes and the probe leaves nothing behind");
  var notYet=Path.Combine(outRoot,"Later","Renders");Require(StartupChecks.FolderProblem(notYet) is null&&!Directory.Exists(Path.Combine(outRoot,"Later"))&&Listing(outRoot)==before,"A folder that does not exist yet passes when it can be created, and it is not created");
  var aFile=Path.Combine(outRoot,"a-file");File.WriteAllText(aFile,"x");before=Listing(outRoot);
  Require(StartupChecks.FolderProblem(Path.Combine(aFile,"Renders"))==aFile+" is a file, not a folder","A file in the way is named");
  var letter=Enumerable.Range('D',23).Select(c=>(char)c).First(c=>!Directory.Exists(c+":\\"));Require(StartupChecks.FolderProblem(letter+":\\Renders")=="its drive is not available","A missing drive ("+letter+":) is reported");
  var denied=Path.Combine(outRoot,"Denied");Directory.CreateDirectory(denied);before=Listing(outRoot);string? deniedProblem;
  Icacls(denied,"/deny","*S-1-1-0:(W,AD)");try{deniedProblem=StartupChecks.FolderProblem(denied);}finally{Icacls(denied,"/remove:d","*S-1-1-0");}
  Require(deniedProblem=="Windows denied write access (a read-only folder or drive, or Controlled folder access)","A folder whose ACL denies writing is reported: "+deniedProblem);
  Require(Listing(outRoot)==before,"No probe file is left anywhere");
  Require(StartupChecks.OutputIssue(writable) is null&&StartupChecks.OutputIssue(Path.Combine(aFile,"R")) is {Id:"output",Blocking:false} oi&&oi.Text.StartsWith("Renders go to "+Path.Combine(aFile,"R")+", but ",StringComparison.Ordinal),"The issue names the folder and the reason");
  StartupChecks.IssuesForChecks=[old!];Require(StartupChecks.Issues.Result.Single()==old,"A check can supply the issues Home shows");StartupChecks.IssuesForChecks=null;
 }
 static void Icacls(string path,string verb,string who){using var p=Process.Start(new ProcessStartInfo("icacls.exe"){ArgumentList={path,verb,who},UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true})!;p.StandardOutput.ReadToEnd();p.WaitForExit();if(p.ExitCode!=0)throw new InvalidOperationException("icacls "+verb+" failed");}
 // ---------- Studio ----------
 static async Task Studio(string root,Action<bool,string> Require,Dictionary<string,object?> stats,List<string> images)
 {
  var sandbox=Path.Combine(root,"studio");Directory.CreateDirectory(sandbox);
  // a real crash report and recovery copy to offer
  var ui=Path.Combine(sandbox,"ui");var run=Child("ui",ui,90);var report=Reports(ui).SingleOrDefault();Require(run.Exit!=0&&report is not null,"A crash report to offer on Home");
  var notice=CrashReporter.ReadPrevious(Path.Combine(ui,"logs"),Environment.ProcessId)!;Require(notice.RecoveryPath is not null,"It has a recovery copy");
  var opened=new List<string>();var copied=new List<string>();CrashReporter.OpenForChecks=opened.Add;CrashReporter.CopyForChecks=copied.Add;
  var gl=StartupChecks.GlIssue(new(false,4,6,"Intel","Intel(R) HD Graphics 4000","4.0.0 - Build 10.18.10.4252",null),false)!;var enc=StartupChecks.EncoderIssue(sandbox,"",system:false)!;var output=StartupChecks.OutputIssue(Path.Combine(report!,"Renders"))!;
  var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));var previousStore=LoaderLaunch.Store;LoaderLaunch.Store=store;
  async Task Shot(string name){var file=Path.Combine(root,name);await LoaderLaunch.OnLoaderAsync(w=>w.AfterRenderTickAsync());await LoaderLaunch.OnLoaderAsync(w=>{w.Capture(file);return 0;});images.Add(file);}
  async Task Home(){for(var i=0;i<100;i++){var page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName);if(page=="home")break;await Task.Delay(50);}await LoaderLaunch.OnLoaderAsync(w=>w.NoticesLoading??Task.CompletedTask);await Task.Delay(1200);}
  var cards=new List<DemoInfo>{StudioLauncher.Bundled()};
  try
  {
   // ---- Home with the crash notice and three startup issues
   CrashReporter.Previous=notice;StartupChecks.IssuesForChecks=[gl,enc,output];
   var choice=LoaderLaunch.ShowAsync(cards,StudioLauncher.Inspect);await Home();
   var ids=await LoaderLaunch.OnLoaderAsync(w=>w.NoticeIds.ToArray());stats["HomeNotices"]=ids;
   Require(ids.SequenceEqual(["crash","opengl","ffmpeg","output"]),"Home shows the crash notice first, then the OpenGL error and the two warnings: "+string.Join(",",ids));
   var crashText=await LoaderLaunch.OnLoaderAsync(w=>w.NoticeText("crash"));stats["CrashNoticeText"]=crashText;
   Require(crashText is not null&&crashText.StartsWith("Last session closed unexpectedly",StringComparison.Ordinal)&&crashText.Contains(notice.Summary,StringComparison.Ordinal)&&crashText.Contains("recovered copy",StringComparison.Ordinal),"The notice: title, what failed, and that a recovered copy exists");
   Require(await LoaderLaunch.OnLoaderAsync(w=>w.Has("crash-open-report")&&w.Has("crash-copy-details")&&w.Has("crash-open-recovery")&&w.Has("crash-dismiss")),"Open report, Copy details, Open recovered copy and dismiss are offered");
   Require(File.Exists(notice.ReportPath+".seen")&&CrashReporter.ReadPrevious(Path.Combine(ui,"logs"),Environment.ProcessId) is null,"Shown once: the next start will not offer it again");
   Require((await LoaderLaunch.OnLoaderAsync(w=>w.NoticeText("opengl")))==gl.Title+Environment.NewLine+gl.Text,"The OpenGL issue reads in plain words");
   await Shot("1-home-crash-and-startup-notices.png");
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("crash-open-report");w.Press("crash-copy-details");return 0;});
   Require(opened.SequenceEqual([notice.ReportPath]),"Open report opens the report file");Require(copied.Count==1&&copied[0]==notice.Text,"Copy details copies the whole report");
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("crash-open-recovery");return 0;});var picked=await choice.WaitAsync(TimeSpan.FromSeconds(30));
   Require(picked?.ProjectPath==notice.RecoveryPath,"Open recovered copy opens that project");
   choice=LoaderLaunch.ShowAsync(cards,StudioLauncher.Inspect);await Home();
   Require((await LoaderLaunch.OnLoaderAsync(w=>w.NoticeIds.ToArray())).SequenceEqual(["crash","opengl","ffmpeg","output"]),"Back on Home in the same session the notice is still there");
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("crash-dismiss");return 0;});await Task.Delay(500);
   Require((await LoaderLaunch.OnLoaderAsync(w=>w.NoticeIds.ToArray())).SequenceEqual(["opengl","ffmpeg","output"])&&CrashReporter.Previous is null,"Dismiss removes the crash notice for this session");
   await Shot("2-home-startup-notices.png");
   // ---- a clean Home shows nothing
   StartupChecks.IssuesForChecks=[];choice=LoaderLaunch.ShowAsync(cards,StudioLauncher.Inspect);await Home();
   Require((await LoaderLaunch.OnLoaderAsync(w=>w.NoticeIds.Count))==0&&!await LoaderLaunch.OnLoaderAsync(w=>w.Has("crash-notice")),"No report and no issues: Home shows no notice at all");
   Require(await LoaderLaunch.OnLoaderAsync(w=>w.NoticeHostHeight)==0,"and the notice area takes no space, so Home looks as before");
   await Shot("3-home-clean.png");
   await LoaderLaunch.OnLoaderAsync(w=>{w.Close();return 0;});try{await choice.WaitAsync(TimeSpan.FromSeconds(10));}catch(OperationCanceledException){}
  }
  finally{LoaderLaunch.Store=previousStore;StartupChecks.IssuesForChecks=null;CrashReporter.Previous=null;}
  // ---- the Studio error dialog and the crash dialog
  copied.Clear();opened.Clear();
  var dialog=ErrorDialog.Show(null,"Could not import the shot camera","The shot file is not a camera take.",new InvalidDataException("inner detail for the report"));
  Require(dialog is not null&&dialog.IsVisible&&ErrorDialog.LastForChecks==dialog,"Off-screen the error dialog opens without blocking");
  await Task.Delay(300);var png=Path.Combine(root,"4-error-dialog.png");Capture(dialog!,png);images.Add(png);
  dialog!.CopyButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));var details=copied.SingleOrDefault()??"";stats["ErrorDialogDetails"]=details;
  Require(details.StartsWith("Valorant Director · Could not import the shot camera"+Environment.NewLine+"The shot file is not a camera take.",StringComparison.Ordinal)&&details.Contains("Build: ",StringComparison.Ordinal)&&details.Contains("OS: ",StringComparison.Ordinal)&&details.Contains("GPU: ",StringComparison.Ordinal)&&details.Contains("Last action: ",StringComparison.Ordinal)&&details.Contains("System.IO.InvalidDataException: inner detail for the report",StringComparison.Ordinal),"Copy details: message, build, OS, GPU, last action and the error chain");
  Require((string)dialog.CopyButton.Content=="Copied"&&dialog.ReportButton is null&&(string)dialog.OkButton.Content=="OK","The button confirms the copy; a plain error has OK and no report button");
  dialog.OkButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));await Task.Delay(100);Require(!dialog.IsVisible,"OK closes it");
  copied.Clear();ErrorDialog.ShowCrash(notice.ReportPath,notice.Summary,notice.RecoveryPath);var crash=ErrorDialog.LastForChecks!;await Task.Delay(300);
  png=Path.Combine(root,"5-crash-dialog.png");Capture(crash,png);images.Add(png);
  crash.ReportButton!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));crash.CopyButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
  Require(opened.SequenceEqual([notice.ReportPath])&&copied.Single().Contains(notice.Text.Trim(),StringComparison.Ordinal)&&(string)crash.OkButton.Content=="Close app","The crash dialog opens the report, copies it whole, and closes the app");
  crash.Close();
  // ---- a real Studio crashes with unsaved keys
  var studio=Path.Combine(sandbox,"studio-crash");run=Child("studio",studio,240);stats["StudioProbe"]=run;
  Require(run.Finished&&run.Exit!=0&&File.Exists(Path.Combine(studio,"probe-ready.json")),$"The off-screen Studio child crashed after its edits (exit {run.Exit}, {run.Seconds:0} s)");
  var ready=Ready(studio);stats["StudioReady"]=ready;var reports=Reports(studio);Require(reports.Length==1,"One report");
  var text=File.ReadAllText(reports[0]);var f=CrashReporter.Fields(text);stats["StudioReport"]=text.Length>6000?text[..6000]:text;
  var probe=StartupChecks.RunProbe(4,6);
  Require(f.GetValueOrDefault("GPU","").StartsWith($"{probe.Vendor} / {probe.Renderer} / OpenGL 4.6",StringComparison.Ordinal)&&f.GetValueOrDefault("GPU","").EndsWith(" (Studio renderer)",StringComparison.Ordinal),"GPU: the Studio renderer's vendor, renderer and OpenGL 4.6 version: "+f.GetValueOrDefault("GPU"));
  Require(f.GetValueOrDefault("Last action","").StartsWith("Key: "+Keybinds.Label(KeyAction.AddKey)+" (",StringComparison.Ordinal),"Last action: the key action that added the last key: "+f.GetValueOrDefault("Last action"));
  Require(f.GetValueOrDefault("Replay","").Contains("build "+ReplayPacks.Pearl.Build,StringComparison.Ordinal)&&f.GetValueOrDefault("Replay","").Contains(ReplayPacks.Pearl.ReplaySha256,StringComparison.Ordinal),"Replay: the open replay's build");
  var projectPath=ready.GetProperty("ProjectPath").GetString()!;var recovery=f.GetValueOrDefault("Recovery copy","");
  Require(f.GetValueOrDefault("Project")==projectPath+" · unsaved changes: yes"&&File.Exists(recovery),"The Studio's project and its recovery copy");
  var saved=CineProjectStore.Read(projectPath);var kept=CineProjectStore.Read(recovery);
  Require(H(projectPath)==ready.GetProperty("OriginalSha256").GetString()&&Keys(saved)==ready.GetProperty("SavedKeys").GetInt32(),"The saved project keeps its bytes");
  Require(Keys(kept)==ready.GetProperty("LiveKeys").GetInt32()&&Keys(kept)==Keys(saved)+2&&kept.PlayheadMs==ready.GetProperty("PlayheadMs").GetInt64(),$"The recovery copy holds the two unsaved keys and the playhead ({Keys(saved)} saved, {Keys(kept)} recovered)");
  Require(ready.GetProperty("ImportDialog").GetString()=="Could not import the shot camera"&&ready.GetProperty("ImportDialogBlocking").GetBoolean()==false,"A shot that cannot be imported shows the Studio error dialog, not a blocking message box");
 }
 static void Capture(Window w,string path)
 {
  var root=(FrameworkElement)w.Content;root.UpdateLayout();var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),(int)Math.Ceiling(root.ActualHeight),96,96,PixelFormats.Pbgra32);
  var r=new Rect(0,0,root.ActualWidth,root.ActualHeight);var v=new DrawingVisual();
  using(var dc=v.RenderOpen()){dc.DrawRectangle(w.Background,null,r);dc.DrawRectangle(new VisualBrush(root){Stretch=Stretch.None,ViewboxUnits=BrushMappingMode.Absolute,Viewbox=r,ViewportUnits=BrushMappingMode.Absolute,Viewport=r,AlignmentX=AlignmentX.Left,AlignmentY=AlignmentY.Top},null,r);}
  bmp.Render(v);var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(bmp));using var file=new FileStream(path,FileMode.CreateNew);e.Save(file);
 }
 // ---------- the child side ----------
 [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
 public static async Task ProbeAsync(Application app,string kind,string dir)
 {
  SetErrorMode(0x0001|0x0002);// no Windows error dialog for the deliberate crash
  Directory.CreateDirectory(dir);CrashReporter.LogsFolder=Path.Combine(dir,"logs");var uiDispatcher=Dispatcher.CurrentDispatcher;
  if(kind=="studio"){await StudioProbeAsync(app,dir);return;}
  var installed=CrashReporter.Install(app,kind!="unforced");
  var store=new CineProjectStore(Path.Combine(dir,"Projects"),Path.Combine(dir,"recent-projects.json"));var pearl=ReplayPacks.Pearl;
  var session=store.Create(store.ProjectsFolder,"Probe film",pearl.ReplaySha256,pearl.ReplayPath,pearl.DurationMs);session.Save();
  var original=H(session.PathName);session.Project.Notes="unsaved edit from the crash probe";
  CrashReporter.SetProject(session,()=>new(session.PathName,session.Project.Name,store.ProjectsFolder,true,()=>{var c=session.Project.Copy();c.Notes+=uiDispatcher.CheckAccess()?" (UI snapshot)":" (other thread)";return CineProjectStore.Serialize(c);},()=>CineProjectStore.Serialize(session.Project),uiDispatcher));
  CrashReporter.NoteReplay(pearl);CrashReporter.NoteGpu("Probe vendor","Probe renderer 9000","4.6.0 probe","startup");CrashReporter.Note(kind=="hang"?"Menu: Render › Render work area":"Key: "+Keybinds.Label(KeyAction.AddKey));
  File.WriteAllText(Path.Combine(dir,"probe-ready.json"),JsonSerializer.Serialize(new{Kind=kind,Installed=installed,ProjectPath=session.PathName,OriginalSha256=original,Pid=Environment.ProcessId}));
  switch(kind)
  {
   case "ui" or "unforced":_=uiDispatcher.BeginInvoke(()=>throw new InvalidOperationException(ProbeMessage+" (UI thread)"));break;
   case "thread":new Thread(()=>throw new InvalidOperationException(ProbeMessage+" (background thread)")){IsBackground=true}.Start();break;
   case "task":FaultTasks(5);for(var i=0;i<5;i++){GC.Collect();GC.WaitForPendingFinalizers();await Task.Delay(100);}await Task.Delay(500);app.Shutdown(0);return;
   case "clean":await Task.Delay(300);app.Shutdown(0);return;
   case "hang":break;
   default:throw new ArgumentException("Unknown probe "+kind);
  }
  await Task.Delay(Timeout.Infinite);
 }
 [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
 static void FaultTasks(int n){for(var i=0;i<n;i++){var k=i;_=Task.Run(()=>throw new InvalidOperationException(ProbeMessage+" (task "+k+")"));}Thread.Sleep(300);}
 static async Task StudioProbeAsync(Application app,string dir)
 {
  CrashReporter.Install(app,true);
  var store=new CineProjectStore(Path.Combine(dir,"Projects"),Path.Combine(dir,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(dir,"keybinds");Keybinds.Load();RenderSettings.OutputFolder=Path.Combine(dir,"renders");
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Crash probe",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session,Path.Combine(dir,"missing.mvmshot.json"));
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  for(var i=0;i<600&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);
  for(var i=0;i<40&&ErrorDialog.LastForChecks is null;i++)await Task.Delay(50);
  w.SelectTab(0);w.SetFreePoseForChecks(new CameraPose(1200,-800,350,35,-8,0,80));w.SeekTo(462000);w.Dispatch(KeyAction.AddKey);
  w.SetFreePoseForChecks(new CameraPose(1500,-600,380,60,-5,0,75));w.SeekTo(463000);w.Dispatch(KeyAction.AddKey);await Task.Delay(200);
  var saved=CineProjectStore.Read(session.PathName);
  File.WriteAllText(Path.Combine(dir,"probe-ready.json"),JsonSerializer.Serialize(new{Kind="studio",ProjectPath=session.PathName,OriginalSha256=H(session.PathName),SavedKeys=Keys(saved),LiveKeys=w.Editor.Shots.Sum(s=>s.Keys.Count),PlayheadMs=w.TimeMs,w.Dirty,Frames=w.Gpu.RenderCallbacks,
   ImportDialog=ErrorDialog.LastForChecks?.Title,ImportDialogBlocking=ErrorDialog.LastForChecks is null}));
  _=w.Dispatcher.BeginInvoke(()=>throw new InvalidOperationException(ProbeMessage+" (Studio)"));
  await Task.Delay(Timeout.Infinite);
 }
}
