using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
namespace ValorantMvm;
// A report of the last session that closed unexpectedly, offered once on the next Home screen.
// Recorded=false: the app ended without running its crash handler (a native or driver crash, power loss or a forced close); the
// report was written at the next start from that session's marker.
sealed record CrashNotice(string ReportPath,DateTimeOffset TimeUtc,string Summary,string? RecoveryPath,bool Recorded,string Text);
// Crash safety for the normal Studio launch (CrashSafetyVerification). Three handlers: an unhandled exception on the UI thread
// (DispatcherUnhandledException) or another thread (AppDomain.UnhandledException) closes the app as before, after writing
// crash-<utc>-<pid>.txt to %LOCALAPPDATA%\VALORANT Movie Maker\logs (UTC time, build hash, OS, GPU/GL vendor/renderer/version once
// known, the last action, the active replay build, memory, the exception) and an unsaved-recovery copy of the open project when it has
// unsaved changes (beside the project, else the Projects folder; the original file is never touched). A faulted task nobody observed
// (TaskScheduler.UnobservedTaskException) does not close the app: it writes a report marked "Fatal: no" (at most 3 per session) and no
// recovery copy. A session marker (session-<pid>.json, rewritten at most every 2 s while the last action changes) is removed on a normal
// exit; one left by a session that is no longer running becomes a report at the next start, so native crashes are offered too. The
// newest unseen report of a closed session is offered once on Home (Open report / Copy details / Open recovered copy).
// Off-screen (automation) runs install nothing unless a check forces it, so checks never leave notices for the user.
// MVM_CRASH_REPORTS_OFF=1 installs nothing.
static class CrashReporter
{
 public static string DefaultLogsFolder=>Path.Combine(LinkPaths.Local,"VALORANT Movie Maker","logs");
 public const int KeepReports=20,MaxUnobservedReports=3;
 internal static string LogsFolder {get{lock(gate)return logs??DefaultLogsFolder;}set{lock(gate)logs=value;}}
 internal static bool? EnvironmentOffForChecks;
 internal static Action<string>? OpenForChecks,CopyForChecks;
 static readonly bool environmentOff=EnvironmentOff(Environment.GetEnvironmentVariable);
 internal static bool EnvironmentOff(Func<string,string?> env)=>env("MVM_CRASH_REPORTS_OFF")=="1";
 internal static bool Off=>EnvironmentOffForChecks??environmentOff;
 internal static bool Enabled(bool offscreen,bool forced)=>!Off&&(!offscreen||forced);
 static readonly object gate=new();
 static string? logs,lastAction,gpu,gpuSource,replay,marker;static DateTimeOffset lastActionUtc,sessionStartUtc;static Func<ProjectState?>? project;static object? projectOwner;
 static bool installed,fatalWritten,markerDirty;static int unobserved;static Exception? lastReported;static Timer? markerTimer;static Task<string>? buildHash;
 internal static bool Installed{get{lock(gate)return installed;}}
 internal static CrashNotice? Previous {get;set;}
 internal static string? SessionMarkerPath{get{lock(gate)return marker;}}
 // The open project, read when a crash is reported. Snapshot runs on Owner (the UI thread: it captures the editor's visible state);
 // Raw serializes the document as it is, for when the UI thread does not answer within 3 s.
 internal sealed record ProjectState(string? ProjectPath,string Name,string ProjectsFolder,bool Unsaved,Func<byte[]> Snapshot,Func<byte[]>? Raw,Dispatcher? Owner);
 internal static void SetProject(object owner,Func<ProjectState?> provider){lock(gate){project=provider;projectOwner=owner;}}
 internal static void ClearProject(object owner){lock(gate){if(ReferenceEquals(projectOwner,owner)){project=null;projectOwner=null;}}}
 // ---------- what the report says ----------
 internal static void Note(string action){if(string.IsNullOrWhiteSpace(action))return;lock(gate){lastAction=action.Length>200?action[..200]:action;lastActionUtc=DateTimeOffset.UtcNow;markerDirty=installed;}}
 internal static void NoteGpu(string? vendor,string? renderer,string? version,string source)
 {
  var text=$"{Clean(vendor)} / {Clean(renderer)} / OpenGL {Clean(version)}";
  lock(gate){if(gpuSource=="renderer"&&source!="renderer")return;gpu=text;gpuSource=source;markerDirty=installed;}
 }
 internal static void NoteReplay(ReplayPack pack){var text=$"{pack.Title} · {pack.MapName} ({pack.MapCodename}) · build {pack.Build} · SHA-256 {pack.ReplaySha256}";lock(gate){replay=text;markerDirty=installed;}}
 static string Clean(string? s)=>string.IsNullOrWhiteSpace(s)?"unknown":s.Trim();
 internal static string GpuText{get{lock(gate)return gpu is null?"not known yet (no OpenGL context had started)":gpuSource=="renderer"?gpu+" (Studio renderer)":gpu+" (startup check)";}}
 internal static string ReplayText{get{lock(gate)return replay??"none open";}}
 internal static string LastActionText(DateTimeOffset now){lock(gate){if(lastAction is null)return "none recorded";var s=Math.Max(0,(now-lastActionUtc).TotalSeconds);return $"{lastAction} ({s.ToString("0.0",CultureInfo.InvariantCulture)} s before)";}}
 internal static string Utc(DateTimeOffset t)=>t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
 static string ComputeBuildHash(){var path=typeof(CrashReporter).Assembly.Location;return File.Exists(path)?Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant():"unknown (no assembly file)";}
 static readonly Lazy<string?> releaseRevision=new(ReadReleaseRevision);
 internal static string? ReleaseRevision()=>releaseRevision.Value;
 static string? ReadReleaseRevision()
 {
  try
  {
   var list=Path.Combine(AppContext.BaseDirectory,PcChecks.ReleaseList);
   if(!File.Exists(list))return null;
   using var json=ReplayPreparationPaths.ReadJson(list,4*1024*1024);
   if(!json.RootElement.TryGetProperty("schema",out var schema)||schema.GetString()!=PcChecks.ReleaseSchema)return null;
   if(json.RootElement.TryGetProperty("source_revision",out var rev)&&rev.ValueKind==JsonValueKind.String&&rev.GetString() is {Length:>0} text)return text.Trim();
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException){}
  return null;
 }
 internal static string BuildText()
 {
  var assembly=typeof(CrashReporter).Assembly;string hash;
  try{var pending=buildHash;hash=pending is {IsCompletedSuccessfully:true}?pending.Result:ComputeBuildHash();}catch(Exception error)when(error is IOException or UnauthorizedAccessException){hash="unknown ("+error.Message+")";}
  var rev=ReleaseRevision();var commit=rev is null?"":$" · commit {rev}";
  return $"{assembly.GetName().Name} {AppVersion.Text}{commit} · module {assembly.ManifestModule.ModuleVersionId} · SHA-256 {hash}";
 }
 internal static string OsText=>$"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}, process {RuntimeInformation.ProcessArchitecture}) · {RuntimeInformation.FrameworkDescription}";
 static string MemoryText(){try{return HostMemory.Read() is { } m?$"{MemoryWatchdog.Gb(m.Available)} available of {MemoryWatchdog.Gb(m.Total)}":"unknown";}catch(Exception){return "unknown";}}
 static string GpuSummary()
 {
  string? known;
  lock(gate)known=gpu is null?null:gpuSource=="renderer"?gpu+" (Studio renderer)":gpu+" (startup check)";
  if(known is not null)return known;
  try
  {
   var cards=PcChecks.Cards();
   if(cards.Count>0)return string.Join(", ",cards.OrderByDescending(c=>c.DedicatedBytes).Select(c=>$"{c.Name} ({Math.Round(c.DedicatedBytes/1073741824d):0} GB)"));
  }
  catch(Exception error)when(error is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException){}
  return GpuText;
 }
 internal static string SystemSummary()
 {
  var rev=ReleaseRevision();var version=rev is null?AppVersion.Text:$"{AppVersion.Text} ({rev})";
  return string.Join(Environment.NewLine,["Valorant Director "+version,"OS: "+OsText,"GPU: "+GpuSummary(),"RAM: "+MemoryText()]);
 }
 // Replaces user profile and LocalAppData roots with environment-variable placeholders so copied diagnostics and crash reports do not expose the Windows username.
 internal static string RedactPaths(string text)
 {
  if(string.IsNullOrEmpty(text))return text??"";
  var pairs=new List<(string Root,string Token)>();
  void Add(string? root,string token)
  {
   if(string.IsNullOrWhiteSpace(root))return;
   var clean=Path.TrimEndingDirectorySeparator(root.Trim());
   if(clean.Length<4)return;
   pairs.Add((clean,token));
   var slash=clean.Replace('\\','/');if(slash!=clean)pairs.Add((slash,token));
   var escaped=clean.Replace("\\","\\\\",StringComparison.Ordinal);if(escaped!=clean)pairs.Add((escaped,token));
  }
  Add(LinkPaths.Local,"%LOCALAPPDATA%");
  Add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"%LOCALAPPDATA%");
  Add(Environment.GetEnvironmentVariable("LOCALAPPDATA"),"%LOCALAPPDATA%");
  var profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
  if(!string.IsNullOrWhiteSpace(profile))Add(LinkPaths.Real(profile),"%USERPROFILE%");
  Add(profile,"%USERPROFILE%");
  Add(Environment.GetEnvironmentVariable("USERPROFILE"),"%USERPROFILE%");
  var result=text;
  foreach(var (root,token) in pairs.DistinctBy(p=>p.Root,StringComparer.OrdinalIgnoreCase).OrderByDescending(p=>p.Root.Length))
  {
   var idx=0;
   while((idx=result.IndexOf(root,idx,StringComparison.OrdinalIgnoreCase))>=0)
   {
    var end=idx+root.Length;
    if(end<result.Length&&IsPathWordContinuation(result,end)){idx=end;continue;}
    result=string.Concat(result.AsSpan(0,idx),token,result.AsSpan(end));
    idx+=token.Length;
   }
  }
  return result;
  static bool IsPathWordContinuation(string s,int index)=>s[index] switch
  {
   '.'=>index+1<s.Length&&(char.IsLetterOrDigit(s[index+1])||s[index+1] is '_' or '-'),
   var c=>char.IsLetterOrDigit(c)||c is '_' or '-'
  };
 }
 static string ExpandRedactedPath(string value)
 {
  if(value.StartsWith("%LOCALAPPDATA%",StringComparison.OrdinalIgnoreCase))
  {
   var tail=value["%LOCALAPPDATA%".Length..].TrimStart('\\','/');
   foreach(var root in new[]{LinkPaths.Local,Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}.Where(p=>!string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
   {
    var candidate=tail.Length==0?root:Path.Combine(root,tail);
    if(File.Exists(candidate))return candidate;
   }
   return tail.Length==0?LinkPaths.Local:Path.Combine(LinkPaths.Local,tail);
  }
  if(value.StartsWith("%USERPROFILE%",StringComparison.OrdinalIgnoreCase))
  {
   var tail=value["%USERPROFILE%".Length..].TrimStart('\\','/');
   var profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
   foreach(var root in new[]{profile,string.IsNullOrWhiteSpace(profile)?"":LinkPaths.Real(profile)}.Where(p=>!string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
   {
    var candidate=tail.Length==0?root:Path.Combine(root,tail);
    if(File.Exists(candidate))return candidate;
   }
   return string.IsNullOrWhiteSpace(profile)?value:(tail.Length==0?profile:Path.Combine(profile,tail));
  }
  return value;
 }
 // The facts every report and every "Copy details" carries.
 internal static IReadOnlyList<(string Key,string Value)> Facts(DateTimeOffset now)=>[("Build",BuildText()),("OS",OsText),("GPU",GpuText),("Replay",ReplayText),("Last action",LastActionText(now)),("Memory",MemoryText())];
 internal static string EnvironmentLines(DateTimeOffset now)=>string.Join(Environment.NewLine,Facts(now).Select(f=>f.Key+": "+f.Value));
 // ---------- install ----------
 internal static bool Install(Application app,bool forced=false)
 {
  if(!Enabled(NativePlacement.Offscreen,forced))return false;
  lock(gate){if(installed)return true;installed=true;sessionStartUtc=DateTimeOffset.UtcNow;}
  buildHash=Task.Run(ComputeBuildHash);
  var folder=LogsFolder;
  try{Previous=ReadPrevious(folder,Environment.ProcessId);Prune(folder);}catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException){Previous=null;}
  app.DispatcherUnhandledException+=OnDispatcher;AppDomain.CurrentDomain.UnhandledException+=OnDomain;TaskScheduler.UnobservedTaskException+=OnUnobserved;
  app.Exit+=(_,_)=>EndSession();
  lock(gate){marker=Path.Combine(folder,$"session-{Environment.ProcessId}.json");markerDirty=true;}
  WriteMarker();markerTimer=new Timer(_=>{bool write;lock(gate)write=markerDirty&&!fatalWritten;if(write)WriteMarker();},null,2000,2000);
  return true;
 }
 // A normal exit: the marker goes, so the next start offers nothing.
 internal static void EndSession(){markerTimer?.Dispose();markerTimer=null;string? m;lock(gate){m=marker;marker=null;}if(m is not null)try{File.Delete(m);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
 static void WriteMarker()
 {
  string? path;object doc;
  lock(gate)
  {
   path=marker;markerDirty=false;if(path is null)return;var start=sessionStartUtc;
   doc=new{Format="mvm-session-1",Pid=Environment.ProcessId,ProcessStartUtc=Utc(ProcessStart()),StartedUtc=Utc(start),Version=AppVersion.Text,Commit=ReleaseRevision(),Build=buildHash is {IsCompletedSuccessfully:true} b?b.Result:null,Gpu=gpu,Replay=replay,LastAction=lastAction,LastActionUtc=lastAction is null?null:Utc(lastActionUtc)};
  }
  try{Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(doc,new JsonSerializerOptions{WriteIndented=true}));File.Move(temp,path,true);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
 }
 static DateTimeOffset ProcessStart(){try{using var p=Process.GetCurrentProcess();return p.StartTime.ToUniversalTime();}catch(Exception){return sessionStartUtc;}}
 // ---------- the three handlers ----------
 internal static Func<string,string,string?,bool>? CrashDialog;// set by the app: (report, summary, recovery) -> shown
 static bool dialogOpen;
 static void OnDispatcher(object sender,DispatcherUnhandledExceptionEventArgs e)
 {
  // While the crash dialog is open, later UI-thread errors are swallowed so the dialog stays readable; the app still closes after it.
  if(dialogOpen){e.Handled=true;return;}
  var path=Report(e.Exception,"Unhandled exception on the UI thread; the app closed",true);
  if(path is null||CrashDialog is not { } show||NativePlacement.Offscreen)return;
  dialogOpen=true;try{var n=Parse(path);show(path,n?.Summary??e.Exception.Message,n?.RecoveryPath);}catch(Exception){}finally{dialogOpen=false;}
 }
 static void OnDomain(object sender,UnhandledExceptionEventArgs e)
 {
  var error=e.ExceptionObject as Exception??new InvalidOperationException("Non-exception error object: "+e.ExceptionObject);
  Report(error,e.IsTerminating?"Unhandled exception on a background thread; the app closed":"Unhandled exception on a background thread",e.IsTerminating);
 }
 static void OnUnobserved(object? sender,UnobservedTaskExceptionEventArgs e)
 {
  lock(gate){if(unobserved>=MaxUnobservedReports)return;unobserved++;}
  Report(e.Exception,"A background task failed and nobody observed it; the app kept running",false);
 }
 // Writes the report (and, when fatal, the recovery copy). Never throws; null when nothing could be written. The same exception
 // object reported twice (the UI thread, then the AppDomain as the process ends) is written once.
 internal static string? Report(Exception error,string kind,bool fatal)
 {
  try
  {
   lock(gate){if(ReferenceEquals(lastReported,error)||lastReported is not null&&ReferenceEquals(error.InnerException,lastReported)||fatalWritten&&fatal)return null;lastReported=error;if(fatal)fatalWritten=true;}
   var now=DateTimeOffset.UtcNow;var (recovery,recoveryNote)=fatal?Recover():(null,"Not written: the app kept running.");
   var text=new StringBuilder();
   text.AppendLine("Valorant Director crash report");
   text.AppendLine("Time (UTC): "+Utc(now));text.AppendLine("Kind: "+kind);text.AppendLine("Fatal: "+(fatal?"yes":"no"));
   foreach(var (key,value) in Facts(now))text.AppendLine(key+": "+value);
   text.AppendLine("Project: "+ProjectText());text.AppendLine("Recovery copy: "+(recovery??recoveryNote));
   text.AppendLine("Session started (UTC): "+Utc(sessionStartUtc==default?ProcessStart():sessionStartUtc));text.AppendLine("Process: "+Environment.ProcessId);
   text.AppendLine();text.AppendLine("Exception:");text.AppendLine(error.ToString());
   var path=WriteReport(LogsFolder,now,RedactPaths(text.ToString()));
   if(fatal)EndSession();// the report replaces the marker
   return path;
  }
  catch(Exception){return null;}
 }
 static string ProjectText()
 {
  Func<ProjectState?>? p;lock(gate)p=project;if(p is null)return "none open";
  try{return p() is { } s?$"{s.ProjectPath??"(not saved yet) "+s.Name} · unsaved changes: {(s.Unsaved?"yes":"no")}":"none open";}catch(Exception error){return "unknown ("+error.Message+")";}
 }
 static (string? Path,string Note) Recover()
 {
  Func<ProjectState?>? provider;lock(gate)provider=project;if(provider is null)return(null,"Not needed: no project was open.");
  ProjectState? s;try{s=provider();}catch(Exception error){return(null,"Failed: "+error.Message);}
  if(s is null)return(null,"Not needed: no project was open.");if(!s.Unsaved)return(null,"Not needed: the project had no unsaved changes.");
  byte[]? bytes=null;string? problem=null;
  try{bytes=s.Owner is null||s.Owner.CheckAccess()?s.Snapshot():s.Owner.Invoke(s.Snapshot,DispatcherPriority.Send,CancellationToken.None,TimeSpan.FromSeconds(3));}catch(Exception error){problem=error.Message;}
  if(bytes is null&&s.Raw is { } raw)try{bytes=raw();}catch(Exception error){problem=error.Message;}
  if(bytes is null)return(null,"Failed: "+(problem??"the editor did not answer"));
  try{return CineProjectSession.WriteRecoveryCopy(s.ProjectPath,s.Name,s.ProjectsFolder,bytes) is { } path?((string?)path,""):(null,"Failed: no folder could be written");}
  catch(Exception error){return(null,"Failed: "+error.Message);}
 }
 static string WriteReport(string folder,DateTimeOffset now,string text)
 {
  Directory.CreateDirectory(folder);
  var name=$"crash-{now.ToUniversalTime().ToString("yyyyMMdd-HHmmss-fff",CultureInfo.InvariantCulture)}-{Environment.ProcessId}";var path=Path.Combine(folder,name+".txt");
  for(var i=2;File.Exists(path);i++)path=Path.Combine(folder,$"{name}-{i}.txt");
  var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";File.WriteAllText(temp,text,new UTF8Encoding(false));File.Move(temp,path);return path;
 }
 // ---------- the next start ----------
 static readonly string[] fieldNames=["Time (UTC)","Kind","Fatal","Build","OS","GPU","Replay","Last action","Memory","Project","Recovery copy","Session started (UTC)","Process"];
 internal static Dictionary<string,string> Fields(string text)
 {
  var fields=new Dictionary<string,string>(StringComparer.Ordinal);
  foreach(var line in text.Split('\n').Select(l=>l.TrimEnd('\r')))
  {if(line.Length==0)break;var i=line.IndexOf(": ",StringComparison.Ordinal);if(i>0&&fieldNames.Contains(line[..i]))fields[line[..i]]=line[(i+2)..];}
  return fields;
 }
 internal static CrashNotice? Parse(string path)
 {
  string text;try{text=File.ReadAllText(path);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){return null;}
  if(!text.StartsWith("Valorant Director crash report",StringComparison.Ordinal))return null;var f=Fields(text);
  if(!f.TryGetValue("Time (UTC)",out var t)||!DateTimeOffset.TryParse(t,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var time))return null;
  var recorded=!(f.TryGetValue("Kind",out var kind)&&kind.StartsWith(UnrecordedKind,StringComparison.Ordinal));
  var at=text.IndexOf("\nException:",StringComparison.Ordinal);var first=at<0?"":text[(at+11)..].TrimStart('\r','\n').Split('\n')[0].TrimEnd('\r');
  var summary=recorded?(first.Length>0?first:kind??"Unknown error"):"No details were recorded (a driver or native crash, power loss, or a forced close)";
  if(summary.Length>240)summary=summary[..240]+"…";
  var recovery=f.TryGetValue("Recovery copy",out var r)&&ExpandRedactedPath(r) is { } expanded&&CineProjectStore.IsRecoveryFile(expanded)&&File.Exists(expanded)?expanded:null;
  return new(path,time,summary,recovery,recorded,text);
 }
 internal static bool IsFatal(string text)=>Fields(text).TryGetValue("Fatal",out var v)&&v=="yes";
 internal const string UnrecordedKind="The app ended without recording details";
 // Turns markers of sessions that are no longer running into reports, then returns the newest unseen report of a closed session
 // (older unseen ones are marked seen, so only one is ever offered).
 internal static CrashNotice? ReadPrevious(string folder,int currentPid)
 {
  if(!Directory.Exists(folder))return null;
  foreach(var file in Directory.GetFiles(folder,"session-*.json"))
  {
   try
   {
    using var doc=JsonDocument.Parse(File.ReadAllBytes(file));var root=doc.RootElement;var pid=root.GetProperty("Pid").GetInt32();if(pid==currentPid)continue;
    var started=DateTimeOffset.Parse(root.GetProperty("ProcessStartUtc").GetString()!,CultureInfo.InvariantCulture,DateTimeStyles.AdjustToUniversal);
    if(Alive(pid,started))continue;
    string? S(string name)=>root.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    var now=DateTimeOffset.UtcNow;var lastWrite=new DateTimeOffset(File.GetLastWriteTimeUtc(file),TimeSpan.Zero);
    var text=new StringBuilder();text.AppendLine("Valorant Director crash report");
    text.AppendLine("Time (UTC): "+Utc(lastWrite));text.AppendLine("Kind: "+UnrecordedKind+" (found at the next start, "+Utc(now)+"; the time above is the session's last update)");text.AppendLine("Fatal: yes");
    var buildParts=new List<string>();
    if(S("Version") is {Length:>0} ver)buildParts.Add("Valorant-Director "+ver);
    if(S("Commit") is {Length:>0} rev)buildParts.Add("commit "+rev);
    buildParts.Add("SHA-256 "+(S("Build")??"unknown"));
    text.AppendLine("Build: "+string.Join(" · ",buildParts));text.AppendLine("OS: "+OsText);text.AppendLine("GPU: "+(S("Gpu")??"not known (no OpenGL context had started)"));
    text.AppendLine("Replay: "+(S("Replay")??"none open"));text.AppendLine("Last action: "+(S("LastAction") is { } a?a+" (at "+S("LastActionUtc")+")":"none recorded"));
    text.AppendLine("Recovery copy: Not written: the app could not run its crash handler.");text.AppendLine("Session started (UTC): "+(S("StartedUtc")??"unknown"));text.AppendLine("Process: "+pid);
    text.AppendLine();text.AppendLine("Exception:");text.AppendLine("(none recorded) The session marker was left behind: the app did not close normally and its crash handler did not run.");
    var report=WriteReport(folder,lastWrite,RedactPaths(text.ToString()));File.SetLastWriteTimeUtc(report,lastWrite.UtcDateTime);File.Delete(file);
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or FormatException or InvalidOperationException){}
  }
  var reports=Directory.GetFiles(folder,"crash-*.txt").Where(f=>!File.Exists(f+".seen")).Select(Parse).OfType<CrashNotice>().Where(n=>IsFatal(n.Text)).OrderByDescending(n=>n.TimeUtc).ToList();
  foreach(var older in reports.Skip(1))MarkSeen(older);
  return reports.FirstOrDefault();
 }
 static bool Alive(int pid,DateTimeOffset started)
 {
  try{using var p=Process.GetProcessById(pid);return Math.Abs((p.StartTime.ToUniversalTime()-started.UtcDateTime).TotalSeconds)<2;}
  catch(ArgumentException){return false;}catch(Exception error)when(error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){return true;}// cannot tell: leave it
 }
 internal static void MarkSeen(CrashNotice notice){try{File.WriteAllBytes(notice.ReportPath+".seen",[]);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
 // Keeps the newest KeepReports reports (and their .seen marks).
 internal static void Prune(string folder)
 {
  if(!Directory.Exists(folder))return;
  foreach(var old in Directory.GetFiles(folder,"crash-*.txt").OrderByDescending(File.GetLastWriteTimeUtc).Skip(KeepReports))
   try{File.Delete(old);if(File.Exists(old+".seen"))File.Delete(old+".seen");}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
 }
 // ---------- the Home links ----------
 internal static void OpenReport(string path){if(OpenForChecks is { } open){open(path);return;}try{Process.Start(new ProcessStartInfo(path){UseShellExecute=true})?.Dispose();}catch(Exception error)when(error is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException){}}
 internal static void Copy(string text){if(CopyForChecks is { } copy){copy(text);return;}try{Clipboard.SetText(text);}catch(ExternalException){}}
 // Checks only: forget the session state between probes in one process.
 internal static void ResetForChecks(){EndSession();lock(gate){installed=fatalWritten=markerDirty=false;unobserved=0;lastReported=null;lastAction=gpu=gpuSource=replay=null;project=null;projectOwner=null;logs=null;}Previous=null;}
}
