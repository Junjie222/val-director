using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// --verify-cine-project <new-dir>: the .mvmcine format and store, using <new-dir>\sandbox only (never the user's Documents or
// LocalAppData): round trip, concurrency conflicts refused, recovery file on a real IOException, bad schema refused, size cap,
// recent-list pruning, thumbnails, name rules, the loader's progress model and InitProfile.Marked.
// --capture-loader <new-dir> [frame.png ...]: the loader on its own STA thread, off-screen. Renders Home (empty and with three
// sample projects), New project, Loading (40%) and Error to PNGs, and drives the public API end to end.
static class CineProjectVerification
{
 sealed class Log
 {
  public readonly List<object> Items=[];
  public void Check(bool ok,string name,object? detail=null){Items.Add(new{Name=name,Passed=ok,Detail=detail});if(!ok)throw new InvalidOperationException("Check failed: "+name+(detail is null?"":" "+JsonSerializer.Serialize(detail)));}
  public void Refused<T>(Action action,string name,string? contains=null) where T:Exception
  {
   try{action();}catch(T error){Check(contains is null||error.Message.Contains(contains,StringComparison.OrdinalIgnoreCase),name,error.Message);return;}
   Check(false,name,"not refused");
  }
 }
 static readonly JsonSerializerOptions Pretty=new(){WriteIndented=true};
 sealed record ZPair(int Loader,int Other);
 static (bool Exists,DateTime Write) Stamp(string path)=>File.Exists(path)?(true,File.GetLastWriteTimeUtc(path)):Directory.Exists(path)?(true,Directory.GetLastWriteTimeUtc(path)):(false,default);
 static CameraKey Key(long time,double x,bool cut=false)=>new(){Id=Guid.NewGuid().ToString("D"),TimeMs=time,X=x,Y=-x/2,Z=180,Yaw=x%170-85,Pitch=-8,Roll=2,Fov=82,Cut=cut};
 static CineProject Sample(string name,string sha,string demo)
 {
  var p=CineProject.CreateNew(name,sha,demo);
  var a=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Retake B",DemoId=sha,Interpolation=CameraInterpolation.EaseInOut,Keys=[Key(46_927,100),Key(48_000,220.5),Key(51_000,260,true)]};
  var b=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Empty camera",DemoId=sha,Keys=[]};
  p.Shots.AddRange([a,b]);p.ActiveShotId=a.Id;p.PlayheadMs=48_000;p.ActiveTab=CineProject.TabPlayer;p.SelectedPlayer=3;
  p.Render=new(){Quality=2,Size=1,Rate=1,Look=1,Focus=2,OutputFolder=@"C:\Renders\Night market"};p.Crosshair.Enabled=false;
  using(var c=JsonDocument.Parse("""{"Version":0,"Layers":[{"Kind":"future","Opacity":0.5}]}"""))p.Composition=c.RootElement.Clone();
  using(var w=JsonDocument.Parse("""{"Preset":"Clear"}"""))p.Weather=w.RootElement.Clone();
  p.Notes="Notes keep unicode: café · ✓ · 速度";return p;
 }
 static byte[] Mutate(byte[] good,Action<JsonObject> change){var node=JsonNode.Parse(good)!.AsObject();change(node);return Encoding.UTF8.GetBytes(node.ToJsonString());}
 static JsonObject Shot0(JsonObject root)=>root["Shots"]![0]!.AsObject();
 static JsonArray Keys0(JsonObject root)=>Shot0(root)["Keys"]!.AsArray();
 public static void Verify(string root)
 {
  root=Path.GetFullPath(root);// relative or forward-slash roots work like the absolute path they name
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");
  Directory.CreateDirectory(root);var sandbox=Path.Combine(root,"sandbox");var log=new Log();var started=Stopwatch.StartNew();
  var realRecent=Stamp(CineProjectStore.DefaultRecentFile);var realProjects=Stamp(CineProjectStore.DefaultProjectsFolder);
  try
  {
   var sha=ReplayClip.ExpectedReplaySha256;var demo=@"C:\Replays\owned.vrf";
   var store=new CineProjectStore(Path.Combine(sandbox,"Documents","Projects"),Path.Combine(sandbox,"LocalAppData","recent-projects.json"));
   log.Check(store.ProjectsFolder.StartsWith(sandbox,StringComparison.OrdinalIgnoreCase)&&store.RecentFile.StartsWith(sandbox,StringComparison.OrdinalIgnoreCase),"sandbox roots are injected",new{store.ProjectsFolder,store.RecentFile});
   log.Check(CineProjectStore.DefaultProjectsFolder==Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"VALORANT Movie Maker","Projects")
    &&CineProjectStore.DefaultRecentFile==Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VALORANT Movie Maker","recent-projects.json"),"default roots (string only, not touched)",new{CineProjectStore.DefaultProjectsFolder,CineProjectStore.DefaultRecentFile});
   // names
   log.Check(CineProjectStore.NameProblem("")!=null&&CineProjectStore.NameProblem("a/b")!=null&&CineProjectStore.NameProblem("CON")!=null&&CineProjectStore.NameProblem("lpt1.final")!=null
    &&CineProjectStore.NameProblem(" padded")!=null&&CineProjectStore.NameProblem("ends.")!=null&&CineProjectStore.NameProblem(new string('x',81))!=null&&CineProjectStore.NameProblem("Night market edit")==null,"name rules");
   log.Check(CineProjectStore.FolderProblem(@"relative\folder")!=null&&CineProjectStore.FolderProblem("")!=null&&CineProjectStore.FolderProblem(@"C:\a|b")!=null&&CineProjectStore.FolderProblem(store.ProjectsFolder)==null,"folder rules");
   log.Check(store.SuggestName()=="Untitled film","suggested name");
   // create + save + round trip
   var session=store.Create(store.ProjectsFolder,"Night market edit",sha,demo);
   log.Check(session.IsNew&&!File.Exists(session.PathName),"create does not write until save");
   foreach(var shot in Sample("x",sha,demo).Shots)session.Project.Shots.Add(shot);
   var sample=Sample("Night market edit",sha,demo);session.Project.ActiveShotId=session.Project.Shots[0].Id;session.Project.PlayheadMs=sample.PlayheadMs;session.Project.ActiveTab=sample.ActiveTab;
   session.Project.SelectedPlayer=sample.SelectedPlayer;session.Project.Render=sample.Render;session.Project.Crosshair=sample.Crosshair;session.Project.Composition=sample.Composition;session.Project.Weather=sample.Weather;session.Project.Notes=sample.Notes;
   var path=session.Save();var bytes=File.ReadAllBytes(path);
   log.Check(File.Exists(path)&&path.EndsWith(".mvmcine",StringComparison.Ordinal)&&!File.Exists(path+".lock")&&Directory.GetFiles(store.ProjectsFolder,"*.tmp").Length==0&&Directory.GetFiles(store.ProjectsFolder,".*").Length==0,"save writes only the project (no lock or temp left)",Directory.GetFiles(store.ProjectsFolder).Select(Path.GetFileName).ToArray());
   log.Check(session.SavedHash==CineProjectStore.Hash(bytes)&&bytes.Length<CineProjectStore.MaxBytes,"saved hash matches the file",new{session.SavedHash,bytes.Length});
   log.Check(store.SuggestName()=="Untitled film"&&store.SuggestName(store.ProjectsFolder)=="Untitled film","suggested name unaffected by other names");
   log.Refused<IOException>(()=>store.Create(store.ProjectsFolder,"Night market edit",sha,demo),"create refuses an existing project","already exists");
   var reopened=store.Open(path);
   var a=CineProjectStore.Serialize(session.Project);var b=CineProjectStore.Serialize(reopened.Project);
   log.Check(a.AsSpan().SequenceEqual(b)&&b.AsSpan().SequenceEqual(bytes),"round trip is byte-identical",new{Bytes=bytes.Length});
   var shot0=reopened.Project.Shots[0];
   log.Check(shot0.Keys.Count==3&&shot0.Keys[2].Cut&&!shot0.Keys[0].Cut&&shot0.Interpolation==CameraInterpolation.EaseInOut&&reopened.Project.Shots[1].Keys.Count==0,"cameras keep keys, Cut and interpolation; 0-key camera allowed");
   log.Check(JsonSerializer.Serialize(reopened.Project.Composition)==JsonSerializer.Serialize(sample.Composition)&&JsonSerializer.Serialize(reopened.Project.Weather)==JsonSerializer.Serialize(sample.Weather)&&reopened.Project.Notes==sample.Notes,"reserved Composition/Weather and unicode notes round-trip",JsonSerializer.Serialize(reopened.Project.Composition));
   log.Check(reopened.Project.Render.Quality==2&&reopened.Project.Render.OutputFolder==sample.Render.OutputFolder&&!reopened.Project.Crosshair.Enabled&&reopened.Project.ActiveTab=="player"&&reopened.Project.SelectedPlayer==3&&reopened.Project.PlayheadMs==48_000,"settings round-trip");
   var text=Encoding.UTF8.GetString(bytes);
   log.Check(text.Contains("\"Format\": \"mvm-cine-project-1\"")&&text.Contains("\"Cut\": true")&&text.Contains("\"Interpolation\": \"EaseInOut\""),"file is readable JSON with the format id");
   reopened.Project.Notes+=" (second save)";var before=reopened.Project.ModifiedUtc;reopened.Save(before.AddMinutes(1));
   log.Check(CineProjectStore.Read(path).Notes.EndsWith("(second save)")&&CineProjectStore.Read(path).ModifiedUtc==before.AddMinutes(1),"second save replaces the file and stamps ModifiedUtc");
   // local-offset times are stored as UTC instead of failing validation
   var offsetTime=new DateTimeOffset(2026,10,18,9,30,0,TimeSpan.FromHours(-4));reopened.Save(offsetTime);var storedTime=CineProjectStore.Read(path).ModifiedUtc;
   reopened.Save(DateTimeOffset.Now);var nowStored=CineProjectStore.Read(path).ModifiedUtc;var offsetNew=CineProject.CreateNew("Offset test",sha,demo,offsetTime);
   log.Check(storedTime.Offset==TimeSpan.Zero&&storedTime==offsetTime&&nowStored.Offset==TimeSpan.Zero&&offsetNew.CreatedUtc.Offset==TimeSpan.Zero&&offsetNew.CreatedUtc==offsetTime,
    "Save(now) and CreateNew(now) accept any offset (DateTimeOffset.Now included) and store UTC",new{Given=offsetTime.ToString("O"),Stored=storedTime.ToString("O"),LocalOffset=DateTimeOffset.Now.Offset.ToString(),NowStored=nowStored.ToString("O")});
   // concurrency
   var first=store.Open(path);var second=store.Open(path);second.Project.Notes="written by the other window";second.Save();first.Project.Notes="stale edit";
   string? conflictMessage=null;try{first.Save();}catch(IOException error){conflictMessage=error.Message;}
   log.Check(conflictMessage is not null&&conflictMessage.Contains("changed on disk")&&CineProjectStore.Read(path).Notes=="written by the other window","stale save refused; external change kept",conflictMessage);
   var conflictRecovery=Regex.Match(conflictMessage??"",@"recovery project: (.+\.mvmcine)\.").Groups[1].Value;
   log.Check(File.Exists(conflictRecovery)&&CineProjectStore.Read(conflictRecovery).Notes=="stale edit","the refused edit is preserved in a recovery file",conflictRecovery);
   static string Rx(string? message)=>Regex.Match(message??"",@"recovery project: (.+\.mvmcine)\.").Groups[1].Value;
   int RecoveryCount()=>Directory.GetFiles(store.ProjectsFolder,"Night market edit.unsaved-recovery.*.mvmcine").Length;
   var countAfterConflict=RecoveryCount();first.Project.Notes="stale edit, second try";string? retryMessage=null;try{first.Save();}catch(IOException error){retryMessage=error.Message;}
   log.Check(retryMessage is not null&&Rx(retryMessage)==conflictRecovery&&CineProjectStore.Read(conflictRecovery).Notes=="stale edit, second try"&&RecoveryCount()==countAfterConflict&&CineProjectStore.Read(path).Notes=="written by the other window",
    "a retry after the same stale conflict refreshes that one recovery copy (no new file, original kept)",new{Recovery=Rx(retryMessage),Files=RecoveryCount()});
   var third=store.Open(path);third.Project.Notes="blocked by another writer";string? lock1=null,lock2=null;
   using(new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
   {try{third.Save();}catch(IOException error){lock1=error.Message;}third.Project.Notes+=" (retry)";try{third.Save();}catch(IOException error){lock2=error.Message;}}
   log.Check(lock1 is not null&&lock2 is not null,"save refused while another writer holds the lock",lock1);
   log.Check(Rx(lock1).Length>0&&Rx(lock1)==Rx(lock2)&&CineProjectStore.Read(Rx(lock2)).Notes=="blocked by another writer (retry)","retries under the same held lock reuse one recovery copy",new{First=Rx(lock1),Second=Rx(lock2)});
   log.Check(CineProjectStore.Read(path).Notes=="written by the other window","file unchanged after lock refusal");
   // recovery on a real IOException (the project file held open exclusively)
   var held=store.Open(path);held.Project.Notes="kept through a disk error";string? recoveryMessage=null;
   using(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None)){try{held.Save();}catch(IOException error){recoveryMessage=error.Message;}}
   var recovery=Regex.Match(recoveryMessage??"",@"recovery project: (.+\.mvmcine)\.").Groups[1].Value;
   log.Check(recoveryMessage is not null&&File.Exists(recovery)&&Regex.IsMatch(Path.GetFileName(recovery),@"^Night market edit\.unsaved-recovery\.[0-9a-f]{32}\.mvmcine$"),"IOException writes *.unsaved-recovery.<guid>.mvmcine and names it",recoveryMessage);
   log.Check(CineProjectStore.Read(recovery).Notes=="kept through a disk error"&&CineProjectStore.Read(path).Notes=="written by the other window","recovery holds the unsaved edit; original untouched");
   var moved=store.Create(Path.Combine(sandbox,"Removable"),"Moved away",sha,demo);moved.Save();Directory.Move(Path.Combine(sandbox,"Removable"),Path.Combine(sandbox,"Removable-gone"));
   moved.Project.Notes="folder vanished";string? movedMessage=null;try{moved.Save();}catch(IOException error){movedMessage=error.Message;}
   var movedRecovery=Regex.Match(movedMessage??"",@"recovery project: (.+\.mvmcine)\.").Groups[1].Value;
   log.Check(movedMessage is not null&&File.Exists(movedRecovery)&&movedRecovery.StartsWith(store.ProjectsFolder,StringComparison.OrdinalIgnoreCase)&&!Directory.Exists(Path.Combine(sandbox,"Removable")),"removed folder: not recreated, recovery goes to the default folder",movedMessage);
   // access denied (UnauthorizedAccessException) is a save failure like any other: an IOException naming a recovery copy
   var ro=store.Create(store.ProjectsFolder,"Read-only file",sha,demo);ro.Save();ro.Project.Notes="edit on a read-only file";string? roMessage=null;Exception? roInner=null;
   File.SetAttributes(ro.PathName,File.GetAttributes(ro.PathName)|FileAttributes.ReadOnly);
   try{try{ro.Save();}catch(IOException error){roMessage=error.Message;roInner=error.InnerException;}}finally{File.SetAttributes(ro.PathName,File.GetAttributes(ro.PathName)&~FileAttributes.ReadOnly);}
   var roRecovery=Rx(roMessage);
   log.Check(roInner is UnauthorizedAccessException&&roMessage!.Contains("denied write access")&&File.Exists(roRecovery)&&CineProjectStore.Read(roRecovery).Notes=="edit on a read-only file"&&CineProjectStore.Read(ro.PathName).Notes==""
    &&Directory.GetFiles(store.ProjectsFolder,"*.tmp").Length==0&&!File.Exists(ro.PathName+".lock"),"a read-only project file: access denied is thrown as an IOException naming a recovery copy; the file is unchanged, no temp or lock left",new{Message=roMessage,Inner=roInner?.GetType().Name});
   var lockedFolder=Path.Combine(sandbox,"Write-protected");Directory.CreateDirectory(lockedFolder);var denied=store.Create(lockedFolder,"Protected folder",sha,demo);denied.Project.Notes="edit in a write-protected folder";
   var lockedInfo=new DirectoryInfo(lockedFolder);var acl=lockedInfo.GetAccessControl();var deny=new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,FileSystemRights.CreateFiles|FileSystemRights.CreateDirectories,AccessControlType.Deny);
   acl.AddAccessRule(deny);lockedInfo.SetAccessControl(acl);string? deniedMessage=null;Exception? deniedInner=null;var probeDenied=false;
   try
   {
    try{File.WriteAllBytes(Path.Combine(lockedFolder,"probe.bin"),[1]);}catch(UnauthorizedAccessException){probeDenied=true;}
    try{denied.Save();}catch(IOException error){deniedMessage=error.Message;deniedInner=error.InnerException;}
   }
   finally{acl.RemoveAccessRule(deny);lockedInfo.SetAccessControl(acl);}
   var deniedRecovery=Rx(deniedMessage);
   log.Check(probeDenied&&deniedInner is UnauthorizedAccessException&&File.Exists(deniedRecovery)&&deniedRecovery.StartsWith(store.ProjectsFolder,StringComparison.OrdinalIgnoreCase)&&CineProjectStore.Read(deniedRecovery).Notes=="edit in a write-protected folder"&&Directory.GetFileSystemEntries(lockedFolder).Length==0,
    "a write-protected folder (a deny create-files ACE, as on a read-only share; Controlled folder access itself was not exercised): IOException, recovery copy in the default folder",new{Message=deniedMessage,Inner=deniedInner?.GetType().Name,ProbeDenied=probeDenied});
   // bad schema
   var good=File.ReadAllBytes(path);
   void Bad(string name,byte[] data,long max=CineProjectStore.MaxTimeMs)=>log.Refused<InvalidDataException>(()=>CineProjectStore.Parse(data,max),"refused: "+name);
   Bad("unknown format",Mutate(good,r=>r["Format"]="mvm-cine-project-2"));
   Bad("no format",Mutate(good,r=>r.Remove("Format")));
   Bad("missing Shots",Mutate(good,r=>r.Remove("Shots")));
   Bad("missing Render",Mutate(good,r=>r.Remove("Render")));
   Bad("missing Notes",Mutate(good,r=>r.Remove("Notes")));
   Bad("missing Demo.Sha256",Mutate(good,r=>r["Demo"]!.AsObject().Remove("Sha256")));
   Bad("missing key Cut",Mutate(good,r=>Keys0(r)[0]!.AsObject().Remove("Cut")));
   Bad("unknown member",Mutate(good,r=>r["Extra"]=1));
   Bad("unknown nested member",Mutate(good,r=>r["Render"]!.AsObject()["Bloom"]=0.25));
   Bad("duplicate member",Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(good).Replace("\"Notes\":","\"Notes\": \"dup\",\n  \"Notes\":")));
   Bad("uppercase SHA-256",Mutate(good,r=>r["Demo"]!["Sha256"]=sha.ToUpperInvariant()));
   Bad("camera from another demo",Mutate(good,r=>Shot0(r)["DemoId"]=new string('0',64)));
   Bad("duplicate key id",Mutate(good,r=>Keys0(r)[1]!["Id"]=Keys0(r)[0]!["Id"]!.GetValue<string>()));
   Bad("duplicate camera id",Mutate(good,r=>r["Shots"]![1]!["Id"]=Shot0(r)["Id"]!.GetValue<string>()));
   Bad("key times not increasing",Mutate(good,r=>Keys0(r)[1]!["TimeMs"]=46_000));
   Bad("first key cut",Mutate(good,r=>Keys0(r)[0]!["Cut"]=true));
   Bad("pitch out of range",Mutate(good,r=>Keys0(r)[0]!["Pitch"]=120));
   Bad("key after the match",good,40_000);
   Bad("unknown active camera",Mutate(good,r=>r["ActiveShotId"]=Guid.NewGuid().ToString("D")));
   Bad("unknown tab",Mutate(good,r=>r["ActiveTab"]="replay"));
   Bad("player out of range",Mutate(good,r=>r["SelectedPlayer"]=99));
   Bad("render index out of range",Mutate(good,r=>r["Render"]!["Quality"]=9));
   Bad("relative output folder",Mutate(good,r=>r["Render"]!["OutputFolder"]="renders"));
   Bad("Composition not an object",Mutate(good,r=>r["Composition"]=new JsonArray(1,2)));
   Bad("interpolation unknown",Mutate(good,r=>Shot0(r)["Interpolation"]="Bogus"));
   Bad("empty name",Mutate(good,r=>r["Name"]=" "));
   Bad("local time offset",Mutate(good,r=>r["CreatedUtc"]="2026-10-18T10:00:00+02:00"));
   Bad("playhead negative",Mutate(good,r=>r["PlayheadMs"]=-1));
   Bad("root is an array",Encoding.UTF8.GetBytes("[1,2]"));
   Bad("truncated JSON",good[..(good.Length/2)]);
   Bad("not UTF-8",[0x7B,0xFF,0xFE,0x7D]);
   log.Refused<InvalidDataException>(()=>CineProjectStore.Read(Path.ChangeExtension(path,".json")),"open refuses a non-.mvmcine path");
   log.Check(CineProjectStore.Parse(good).Name=="Night market edit","the unmodified file still parses");
   // parser failures read as one plain sentence (no .NET type names); the raw parser text stays on the inner exception
   var plain=new List<object>();var plainOk=true;
   foreach(var (name,data,expect) in new[]{("missing Name",Mutate(good,r=>r.Remove("Name")),"(missing: Name)"),("missing Demo.Sha256",Mutate(good,r=>r["Demo"]!.AsObject().Remove("Sha256")),"(missing: Sha256 in Demo)"),
    ("unknown member",Mutate(good,r=>r["Extra"]=1),"(\"Extra\")."),("unknown nested member",Mutate(good,r=>r["Render"]!.AsObject()["Bloom"]=0.25),"(\"Bloom\" in Render)"),("duplicate member",Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(good).Replace("\"Notes\":","\"Notes\": \"dup\",\n  \"Notes\":")),"\"Notes\" twice."),
    ("wrong kind",Mutate(good,r=>r["PlayheadMs"]="soon"),"wrong kind (at PlayheadMs)"),("truncated",good[..(good.Length/2)],"not valid JSON (line ")})
   {
    try{CineProjectStore.Parse(data);plainOk=false;plain.Add(new{Case=name,Shown="not refused"});}
    catch(InvalidDataException error)
    {
     var ok=error.Message.Contains(expect,StringComparison.Ordinal)&&!error.Message.Contains("ValorantMvm",StringComparison.Ordinal)&&!error.Message.Contains("System.",StringComparison.Ordinal)&&error.InnerException is JsonException;
     plainOk&=ok;plain.Add(new{Case=name,Ok=ok,Shown=error.Message,Raw=error.InnerException?.Message});
    }
   }
   log.Check(plainOk,"damaged files are refused in plain words (field names as in the file, no .NET type names); the parser's own text is kept as the inner exception",plain);
   // campaths follow the merged shots contract (CameraMath.ValidateDraft): Spline round-trips, Spline never cuts, key ids are unique per campath
   var splined=store.Create(store.ProjectsFolder,"Spline cameras",sha,demo);
   var dolly=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Dolly",DemoId=sha,Interpolation=CameraInterpolation.Spline,Keys=[Key(1000,10),Key(2000,40),Key(3000,90),Key(4000,160)]};
   var twin=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Twin",DemoId=sha,Keys=[new CameraKey{Id=dolly.Keys[0].Id,TimeMs=500,X=1,Y=2,Z=180,Fov=80},Key(900,3)]};
   splined.Project.Shots.AddRange([dolly,twin]);splined.Save();var splineBytes=File.ReadAllBytes(splined.PathName);var splineBack=CineProjectStore.Read(splined.PathName);
   log.Check(splineBack.Shots[0].Interpolation==CameraInterpolation.Spline&&Encoding.UTF8.GetString(splineBytes).Contains("\"Interpolation\": \"Spline\"")&&splineBack.Shots[1].Keys[0].Id==splineBack.Shots[0].Keys[0].Id
    &&CameraMath.Sample(splineBack.Shots[0],2500)==CameraMath.Sample(dolly,2500),"a Spline camera round-trips (same samples); the same key id in two different cameras is accepted (unique per camera, as ValidateDraft)");
   string? cutMessage=null;try{CineProjectStore.Parse(Mutate(splineBytes,r=>Keys0(r)[2]!["Cut"]=true));}catch(InvalidDataException error){cutMessage=error.Message;}
   log.Check(cutMessage is not null&&cutMessage.StartsWith("Camera \"Dolly\": ",StringComparison.Ordinal)&&cutMessage.Contains("spline",StringComparison.OrdinalIgnoreCase),"a cut key on a Spline camera is refused (ValidateDraft), named by camera",cutMessage);
   Bad("duplicate key id inside one Spline camera",Mutate(splineBytes,r=>Keys0(r)[3]!["Id"]=Keys0(r)[1]!["Id"]!.GetValue<string>()));
   Bad("1,001 keys",Mutate(splineBytes,r=>{var keys=Keys0(r);var template=keys[0]!.ToJsonString();keys.Clear();for(var i=0;i<1001;i++){var k=JsonNode.Parse(template)!.AsObject();k["Id"]=Guid.NewGuid().ToString("D");k["TimeMs"]=i*10;keys.Add(k);}}));
   // size cap
   var padded=Path.Combine(store.ProjectsFolder,"Padded.mvmcine");var pad=new byte[CineProjectStore.MaxBytes+1];Array.Fill(pad,(byte)' ');good.CopyTo(pad,0);File.WriteAllBytes(padded,pad);
   log.Refused<InvalidDataException>(()=>store.Open(padded),"open refuses a file over 16 MB","16 MB");
   var big=store.Open(path);var hashBefore=ProjectSession.Hash(path);var stamp=big.Project.ModifiedUtc;
   for(var s=0;s<90;s++)big.Project.Shots.Add(new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Bulk "+s,DemoId=sha,Keys=Enumerable.Range(0,1000).Select(i=>Key(i*20L,i)).ToList()});
   log.Refused<InvalidDataException>(()=>big.Save(),"save refuses a project over 16 MB","16 MB");
   log.Check(ProjectSession.Hash(path)==hashBefore&&big.Project.ModifiedUtc==stamp,"oversized save leaves the file and ModifiedUtc unchanged");
   // recent list
   var recentStore=new CineProjectStore(Path.Combine(sandbox,"Recent","Projects"),Path.Combine(sandbox,"Recent","recent-projects.json"));var made=new List<string>();var t0=DateTimeOffset.UtcNow.AddHours(-1);
   for(var i=1;i<=14;i++){var s=recentStore.Create(recentStore.ProjectsFolder,$"Recent {i:00}",sha,demo);s.Save();recentStore.Touch(s.PathName,s.Project,t0.AddMinutes(i));made.Add(s.PathName);}
   var recent=recentStore.Recent();
   log.Check(recent.Count==12&&recent[0].Name=="Recent 14"&&recent[^1].Name=="Recent 03","at most 12, newest first",recent.Select(r=>r.Name).ToArray());
   File.Delete(made[13]);File.Delete(made[10]);recent=recentStore.Recent();
   var onDisk=JsonDocument.Parse(File.ReadAllBytes(recentStore.RecentFile)).RootElement.GetProperty("Projects").GetArrayLength();
   log.Check(recent.Count==10&&recent.All(r=>File.Exists(r.Path))&&onDisk==10,"missing files pruned and the pruned list written back",new{recent.Count,onDisk});
   recentStore.Touch(made[2].ToUpperInvariant(),CineProjectStore.Read(made[2]));recent=recentStore.Recent();
   log.Check(recent[0].Path.Equals(made[2],StringComparison.OrdinalIgnoreCase)&&recent.Count(r=>r.Path.Equals(made[2],StringComparison.OrdinalIgnoreCase))==1&&recent.Count==10,"touching moves to the top without duplicates");
   recentStore.Forget(made[2]);log.Check(recentStore.Recent().All(r=>!r.Path.Equals(made[2],StringComparison.OrdinalIgnoreCase))&&recentStore.Recent().Count==9,"forget removes one entry");
   // Recent's prune never overwrites a Touch that lands between its read and its write-back (another store, same file)
   var raceStore=new CineProjectStore(Path.Combine(sandbox,"Race","Projects"),Path.Combine(sandbox,"Race","recent-projects.json"));var mainStore=new CineProjectStore(raceStore.ProjectsFolder,raceStore.RecentFile);
   var kept=raceStore.Create(raceStore.ProjectsFolder,"Kept",sha,demo);kept.Save();var vanished=raceStore.Create(raceStore.ProjectsFolder,"Vanished",sha,demo);vanished.Save();
   var late=raceStore.Create(raceStore.ProjectsFolder,"Saved during the prune",sha,demo);late.Save();raceStore.Forget(late.PathName);File.Delete(vanished.PathName);var hookRan=false;
   raceStore.BeforePruneWrite=()=>{hookRan=true;mainStore.Touch(late.PathName,late.Project);};
   try{raceStore.Recent();}finally{raceStore.BeforePruneWrite=null;}
   var raceDisk=JsonDocument.Parse(File.ReadAllBytes(raceStore.RecentFile)).RootElement.GetProperty("Projects").EnumerateArray().Select(e=>Path.GetFileName(e.GetProperty("Path").GetString()!)).ToArray();
   log.Check(hookRan&&raceDisk.Contains("Saved during the prune.mvmcine")&&raceDisk.Contains("Kept.mvmcine")&&!raceDisk.Contains("Vanished.mvmcine"),"a Touch between Recent's probe and its prune write-back is kept (no lost update); the missing entry is still pruned",raceDisk);
   // and under real contention: Touch on one thread, Touch(missing)+Recent on another, through two store instances
   var stressA=new CineProjectStore(Path.Combine(sandbox,"Stress","Projects"),Path.Combine(sandbox,"Stress","recent-projects.json"));var stressB=new CineProjectStore(stressA.ProjectsFolder,stressA.RecentFile);
   var stressFiles=Enumerable.Range(1,8).Select(i=>{var s=stressA.Create(stressA.ProjectsFolder,$"Stress {i}",sha,demo);s.Save();return s;}).ToList();var stressErrors=new ConcurrentBag<string>();var stressClock=Stopwatch.StartNew();
   var touching=Task.Run(()=>{for(var i=0;i<240;i++)try{var s=stressFiles[i%stressFiles.Count];stressA.Touch(s.PathName,s.Project);}catch(Exception error){stressErrors.Add("touch: "+error.Message);}});
   var pruning=Task.Run(()=>{for(var i=0;i<120;i++)try{stressB.Touch(Path.Combine(stressA.ProjectsFolder,$"ghost {i}.mvmcine"),stressFiles[0].Project);stressB.Recent();}catch(Exception error){stressErrors.Add("prune: "+error.Message);}});
   Task.WaitAll(touching,pruning);var stressShown=stressA.Recent();var stressDisk=JsonDocument.Parse(File.ReadAllBytes(stressA.RecentFile)).RootElement.GetProperty("Projects").EnumerateArray().Select(e=>Path.GetFileName(e.GetProperty("Path").GetString()!)).ToArray();
   log.Check(stressErrors.IsEmpty&&stressShown.Count==8&&stressFiles.All(f=>stressShown.Any(r=>r.Path==f.PathName))&&!stressDisk.Any(f=>f.StartsWith("ghost",StringComparison.Ordinal))&&stressDisk.Length==8,
    "240 touches racing 120 touch-and-prune rounds: no errors, the list stays valid, every real project is listed and every ghost pruned",new{Errors=stressErrors.Take(3).ToArray(),Shown=stressShown.Count,OnDisk=stressDisk,Ms=stressClock.ElapsedMilliseconds});
   File.WriteAllText(recentStore.RecentFile,"{not json");log.Check(recentStore.Recent().Count==0,"a corrupt recent list reads as empty (no crash)");
   recentStore.Touch(made[0],CineProjectStore.Read(made[0]));log.Check(recentStore.Recent().Count==1,"the next touch rewrites a valid list");
   File.WriteAllText(recentStore.RecentFile,"""{"Format":"something-else","Projects":[]}""");log.Check(recentStore.Recent().Count==0,"unknown recent-list format reads as empty");
   var listed=store.Recent();
   log.Check(listed.Any(r=>r.Path.Equals(path,StringComparison.OrdinalIgnoreCase))&&!listed.Any(r=>r.IsRecovery||r.Path.Contains(".unsaved-recovery.")),"saves appear in the recent list; recovery copies stay out of it (the error message names them)",listed.Select(r=>Path.GetFileName(r.Path)).ToArray());
   store.Open(recovery);listed=store.Recent();
   log.Check(listed[0].Path.Equals(recovery,StringComparison.OrdinalIgnoreCase)&&listed[0].IsRecovery&&listed.Count(r=>r.IsRecovery)==1&&listed.Count(r=>r.Name=="Night market edit")==2,"a recovery copy the user opens is listed once and flagged as a recovered copy",listed.Select(r=>new{File=Path.GetFileName(r.Path),r.IsRecovery}).ToArray());
   // availability: an entry on a drive that is not there (unplugged) is hidden but never pruned; UNC is classified without network access
   var free=Enumerable.Range('D','Z'-'D'+1).Reverse().Select(c=>$"{(char)c}:\\").FirstOrDefault(r=>!Directory.Exists(r)&&!DriveInfo.GetDrives().Any(d=>d.Name.Equals(r,StringComparison.OrdinalIgnoreCase)));
   log.Check(free is not null,"a free drive letter exists for the unplugged-drive case",free);
   var ghost=Path.Combine(free!,"Unplugged","Away project.mvmcine");var away=CineProject.CreateNew("Away project",sha,demo);recentStore.Touch(ghost,away);
   var real=recentStore.Create(recentStore.ProjectsFolder,"Still here",sha,demo);real.Save();var shownNow=recentStore.Recent();
   var stored=JsonDocument.Parse(File.ReadAllBytes(recentStore.RecentFile)).RootElement.GetProperty("Projects").EnumerateArray().Select(e=>e.GetProperty("Path").GetString()).ToArray();
   log.Check(!shownNow.Any(r=>r.Path==ghost)&&shownNow.Any(r=>r.Path==real.PathName)&&stored.Contains(ghost),"an entry on an absent drive is hidden, not pruned (kept for when the drive returns)",new{Ghost=ghost,Shown=shownNow.Select(r=>r.Name).ToArray(),Stored=stored.Length});
   log.Check(CineProjectStore.IsNetworkPath(@"\\nas\films\Edit.mvmcine")&&!CineProjectStore.IsNetworkPath(path)&&CineProjectStore.LocalReach(@"\\nas\films\Edit.mvmcine")==CineProjectStore.Reach.Unavailable,"UNC paths are network paths from the string alone (never probed on save, probed off-thread with a "+CineProjectStore.NetworkProbeMs+" ms budget on Home)");
   // thumbnails
   const int W=1280,H=720;var frame=new byte[W*H*4];
   for(var y=0;y<H;y++)for(var x=0;x<W;x++){var i=(y*W+x)*4;frame[i]=(byte)(x<W/2?40:200);frame[i+1]=(byte)(y*255/(H-1));frame[i+2]=90;frame[i+3]=0;}
   var thumbPath=session.SaveThumbnail(frame,W,H);var decoded=new FormatConvertedBitmap(BitmapDecoder.Create(new Uri(thumbPath),BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0],PixelFormats.Bgra32,null,0);
   var px=new byte[decoded.PixelWidth*decoded.PixelHeight*4];decoded.CopyPixels(px,decoded.PixelWidth*4,0);
   log.Check(thumbPath==path+".png"&&decoded.PixelWidth==480&&decoded.PixelHeight==270,"thumbnail beside the project, 480x270",thumbPath);
   log.Check(Enumerable.Range(0,px.Length/4).All(i=>px[i*4+3]==255)&&px[0]==40&&px[(480-1)*4]==200&&px[2]==90,"thumbnail is opaque and area-averaged",new{B0=px[0],BRight=px[(480-1)*4],R=px[2]});
   session.SaveThumbnail(new byte[1000*1000*4],1000,1000);log.Check(Directory.GetFiles(store.ProjectsFolder,"*.partial").Length==0&&File.Exists(thumbPath),"square frame centre-cropped; thumbnail replaced atomically");
   log.Refused<InvalidDataException>(()=>session.SaveThumbnail(new byte[10],1280,720),"thumbnail refuses a short frame buffer");
   File.SetAttributes(thumbPath,FileAttributes.ReadOnly);Exception? thumbError=null;try{session.SaveThumbnail(frame,W,H);}catch(Exception error){thumbError=error;}finally{File.SetAttributes(thumbPath,FileAttributes.Normal);}
   log.Check(thumbError is IOException{InnerException:UnauthorizedAccessException}&&Directory.GetFiles(store.ProjectsFolder,"*.partial").Length==0,"a write-protected thumbnail fails as an IOException (no stray .partial)",thumbError?.Message);
   // loader progress model
   var steps=new LoaderStep[]{new("A",1,"a"),new("B",2,"b"),new("C",1,"c","c2"),new("D",1,"d")};var m=new LoaderProgress(steps,10);var seen=new List<double>();
   seen.Add(m.Fraction(10));m.Mark("unknown first",10.2);seen.Add(m.Fraction(10.2));
   log.Check(m.Current==0&&m.Unknown==1&&seen[1]>seen[0],"unknown mark advances inside the step without completing it",seen);
   m.Mark("a",11);seen.Add(m.Fraction(11));m.Mark("c2",13);seen.Add(m.Fraction(13));
   log.Check(m.Current==3&&Math.Abs(m.Durations[0]-1)<1e-9&&double.IsNaN(m.Durations[1])&&Math.Abs(m.Durations[2]-2)<1e-9,"known marks complete their step and any skipped before it",m.Durations.Select(d=>double.IsNaN(d)?-1:d).ToArray());
   m.Mark("a",13.5);log.Check(m.Current==3&&m.Unknown==2,"a mark for an already completed step only nudges");
   for(var t=13.0;t<60;t+=0.5)seen.Add(m.Fraction(t));
   log.Check(seen.Zip(seen.Skip(1)).All(p=>p.Second>=p.First-1e-12)&&seen[^1]<1&&seen[^1]<=(1+2+1+0.92)/5+1e-9&&Math.Abs(m.Bound-(1+2+1+0.92)/5)<1e-9,"fraction never goes backwards; with the last step active it stays below 92% of that step",new{Last=seen[^1],m.Bound});
   m.Complete(61);log.Check(m.Done&&m.Fraction(61)==1,"complete fills the bar");
   var overdue=new LoaderProgress([new("A",1,"a"),new("B",1,"b"),new("C",8,"c")],0);var o5=overdue.Fraction(5);var o10=overdue.Fraction(10);var o600=overdue.Fraction(600);
   log.Check(overdue.Current==0&&o10>0.1&&o10>o5&&o600<=overdue.Bound+1e-9&&Math.Abs(overdue.Bound-(0.92+0.6*9)/10)<1e-9,"an overdue first step creeps past its own end (0.1) into the remaining work, no tick, bounded at 0.632",new{At5=Math.Round(o5,3),At10=Math.Round(o10,3),At600=Math.Round(o600,3),overdue.Bound});
   // The documented bound with steps remaining on both sides: done + 0.92*active + 0.6*rest (not the active step's end).
   var bounded=new LoaderProgress([new("A",1,"a"),new("B",2,"b"),new("C",3,"c"),new("D",4,"d")],0);bounded.Mark("a",1);var trace=new List<(double T,double F)>();
   for(var t=1.0;t<400;t+=0.5)trace.Add((t,bounded.Fraction(t)));var activeEnd=(1+2)/10.0;var bound=(1+0.92*2+0.6*7)/10;
   log.Check(bounded.Current==1&&Math.Abs(bounded.Bound-bound)<1e-9&&trace.All(x=>x.F<=bound+1e-9)&&trace.Zip(trace.Skip(1)).All(p=>p.Second.F>=p.First.F)&&trace.Max(x=>x.F)>activeEnd&&trace.First(x=>x.T>=3).F<activeEnd,
    "with steps remaining, the bar stays inside the active step while it is on time, then creeps past its end, never above done+0.92*active+0.6*rest",
    new{ActiveStepEnds=activeEnd,Bound=Math.Round(bound,3),AtT2=Math.Round(trace.First(x=>x.T>=2).F,3),AtT3=Math.Round(trace.First(x=>x.T>=3).F,3),AtT10=Math.Round(trace.First(x=>x.T>=10).F,3),AtT399=Math.Round(trace[^1].F,3)});
   log.Check(LoaderWindow.Footer("glb parsed",4.21)=="Map read  ·  4.2 s"&&LoaderWindow.Footer("renderer world uploaded",12)=="Map uploaded  ·  12.0 s"&&LoaderWindow.Footer("some internal mark",-3)=="Working  ·  0.0 s"
    &&LoaderLaunch.DefaultSteps.SelectMany(s=>s.Marks).All(k=>LoaderLaunch.Friendly(k)!="Working"),"the Loading footer shows plain labels and seconds since loading began, never raw mark names",
    new{Known=LoaderWindow.Footer("glb parsed",4.21),Unknown=LoaderWindow.Footer("some internal mark",-3)});
   var f=new LoaderProgress(LoaderLaunch.DefaultSteps,0);f.Force(0.4);log.Check(f.Fraction(100)==0.4&&f.Current==1,"forced 40% sits inside 'Reading map'",new{f.Current});
   // InitProfile.Marked
   var marks=new List<(string,double)>();Action<string,double> good1=(s,t)=>marks.Add((s,t));Action<string,double> bad1=(_,_)=>throw new InvalidOperationException("subscriber failure");
   InitProfile.Marked+=bad1;InitProfile.Marked+=good1;
   try{InitProfile.Mark("cine-project-check");}finally{InitProfile.Marked-=bad1;InitProfile.Marked-=good1;}
   log.Check(marks.Count==1&&marks[0].Item1=="cine-project-check"&&marks[0].Item2>0,"Marked raised on every Mark (profile file "+(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MVM_PROFILE_INIT"))?"off":"on")+"); a throwing subscriber is isolated",marks.Select(x=>new{Step=x.Item1,Seconds=x.Item2}).ToArray());
   var clockSamples=new double[5000];for(var i=0;i<clockSamples.Length;i++)clockSamples[i]=InitProfile.Seconds;
   var wallSeconds=(DateTime.Now-Process.GetCurrentProcess().StartTime).TotalSeconds;var profileSeconds=InitProfile.Seconds;
   log.Check(clockSamples.Zip(clockSamples.Skip(1)).All(p=>p.Second>=p.First)&&Math.Abs(profileSeconds-wallSeconds)<1,"InitProfile.Seconds is monotonic (Stopwatch) and anchored to the process start",new{Profile=Math.Round(profileSeconds,3),Wall=Math.Round(wallSeconds,3)});
   // Maximized WindowChrome margin from the per-DPI frame metrics (the window itself is never maximized: it would land on a real monitor)
   var insets=new[]{1.0,1.25,1.5,2.0}.Select(s=>(Scale:s,Inset:LoaderWindow.MaximizedInset(s))).ToArray();
   log.Check(insets.All(x=>x.Inset.Left>0&&x.Inset.Left<=16&&x.Inset.Top>0&&x.Inset.Top<=16)&&insets.Zip(insets.Skip(1)).All(p=>p.Second.Inset.Left*p.Second.Scale>=p.First.Inset.Left*p.First.Scale),
    "maximized margin follows SM_CXFRAME+SM_CXPADDEDBORDER at each DPI (pixels grow with DPI)",insets.Select(x=>new{x.Scale,Dip=Math.Round(x.Inset.Left,3),Pixels=Math.Round(x.Inset.Left*x.Scale,2),OldHardCodedDip=Math.Round(SystemParameters.WindowResizeBorderThickness.Left+4,3)}).ToArray());
   // the user's real folders were not touched
   log.Check(Stamp(CineProjectStore.DefaultRecentFile)==realRecent&&Stamp(CineProjectStore.DefaultProjectsFolder)==realProjects,"real Documents/LocalAppData roots untouched",new{RecentExists=realRecent.Exists,ProjectsExists=realProjects.Exists});
   File.WriteAllText(Path.Combine(root,"cine-project-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=log.Items.Count,Seconds=Math.Round(started.Elapsed.TotalSeconds,2),Sandbox=sandbox,Results=log.Items},Pretty));
  }
  catch(Exception error)
  {
   File.WriteAllText(Path.Combine(root,"cine-project-verification.json"),JsonSerializer.Serialize(new{Passed=false,Error=error.ToString(),Results=log.Items},Pretty));throw;
  }
 }
 // ---------------- loader capture ----------------
 static byte[] Bgra(string png,out int width,out int height)
 {
  using var stream=File.OpenRead(png);var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
  var bgra=new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);width=bgra.PixelWidth;height=bgra.PixelHeight;var pixels=new byte[width*height*4];bgra.CopyPixels(pixels,width*4,0);return pixels;
 }
 static async Task<LoaderChoice> Within(Task<LoaderChoice?> task,int ms,string what)=>await task.WaitAsync(TimeSpan.FromMilliseconds(ms))??throw new InvalidOperationException(what+" returned null.");
 // "choice", "null" (the user closed the window), "cancelled" (replaced or finished) or "faulted: <message>".
 static async Task<string> Outcome(Task<LoaderChoice?> task,int ms=5000)
 {try{return await task.WaitAsync(TimeSpan.FromMilliseconds(ms)) is null?"null":"choice";}catch(OperationCanceledException){return "cancelled";}catch(InvalidOperationException error){return "faulted: "+error.Message;}catch(TimeoutException){return $"hung (no result in {ms} ms)";}}
 [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint GetTopWindow(nint parent);
 [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint GetWindow(nint hwnd,uint command);
 // Position in the desktop's top-level z-order (0 = topmost), -1 if absent.
 static int Z(nint hwnd){var i=0;for(var h=GetTopWindow(0);h!=0;h=GetWindow(h,2),i++)if(h==hwnd)return i;return -1;}
 static nint Hwnd(Window window)=>new System.Windows.Interop.WindowInteropHelper(window).Handle;
 static Window Dummy(string title)=>new(){Title=title,Width=480,Height=300,WindowStyle=WindowStyle.None,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,
  Left=NativePlacement.Left+40,Top=NativePlacement.Top+40,Background=Brushes.DimGray};

 // --verify-loader-live <new-dir> (heavy: run through run-app.ps1): the loader's Loading page while the real bundled replay scene
 // is imported and the GPU renderer initialises on the main thread. Samples the loader every 250 ms from the thread pool and a
 // main-thread heartbeat every 50 ms, so the JSON shows the loader rendering through the longest main-thread block.
 public static async Task LiveAsync(string root)
 {
  root=Path.GetFullPath(root);
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Live loader output must be new.");
  if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1 (run-app.ps1).");
  Directory.CreateDirectory(root);var log=new Log();var clock=Stopwatch.StartNew();var samples=new List<(double T,int Step,double Fraction,double ActiveEnd,double Bound,long Ticks,string Page)>();
  var marks=new List<(string Step,double Seconds,double T)>();var beats=new List<double>();string? midCapture=null;NativeStageWindow? viewer=null;
  Action<string,double> onMark=(s,t)=>{lock(marks)marks.Add((s,t,clock.Elapsed.TotalSeconds));};InitProfile.Marked+=onMark;
  var heartbeat=new DispatcherTimer(DispatcherPriority.Normal){Interval=TimeSpan.FromMilliseconds(50)};heartbeat.Tick+=(_,_)=>beats.Add(clock.Elapsed.TotalSeconds);heartbeat.Start();
  using var stop=new CancellationTokenSource();
  try
  {
   LoaderLaunch.BeginLoading("Owned replay","Pitt  ·  loading the real scene",null);await LoaderLaunch.OnLoaderAsync(w=>{w.CountRenderTicks(true);return w.PageName;});
   var sampler=Task.Run(async()=>
   {
    while(!stop.IsCancellationRequested)
    {
     try
     {
      var s=await LoaderLaunch.OnLoaderAsync(w=>(w.PageName,w.Progress?.Current??-1,w.Progress?.Fraction(InitProfile.Seconds)??0,w.Progress?.ActiveEnd??0,w.Progress?.Bound??0,w.RenderTicks));
      lock(samples)samples.Add((clock.Elapsed.TotalSeconds,s.Item2,s.Item3,s.Item4,s.Item5,s.Item6,s.PageName));
      bool scene;lock(marks)scene=marks.Any(m=>m.Step=="scene loaded");
      if(scene&&midCapture is null){midCapture=Path.Combine(root,"live-loading.png");var file=midCapture;await LoaderLaunch.OnLoaderAsync(w=>{w.Capture(file);return 0;});}
     }
     catch(Exception error)when(error is InvalidOperationException or TaskCanceledException){}
     try{await Task.Delay(250,stop.Token);}catch(TaskCanceledException){}
    }
   });
   var loadStart=clock.Elapsed.TotalSeconds;
   viewer=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
   viewer.ShowActivated=false;viewer.ShowInTaskbar=false;viewer.WindowStartupLocation=WindowStartupLocation.Manual;viewer.Left=NativePlacement.Left;viewer.Top=NativePlacement.Top;viewer.Width=1600;viewer.Height=930;
   var loaderHwnd=LoaderLaunch.Handle;LoaderLaunch.KeepAbove(viewer);viewer.Show();
   for(var i=0;i<1200&&viewer.GpuViewport is not {RenderCallbacks:>=1};i++)await Task.Delay(50);
   log.Check(viewer.GpuViewport is {RenderCallbacks:>=1},"the real viewer presented its first GPU frame",new{viewer.StatusText});
   InitProfile.Mark("first frame");var firstFrame=clock.Elapsed.TotalSeconds;await Task.Delay(300);var viewerHwnd=Hwnd(viewer);var zFirst=new ZPair(Z(loaderHwnd),Z(viewerHwnd));
   var before=await LoaderLaunch.OnLoaderAsync(w=>(w.Progress?.Current??-1,w.Progress?.Done??false,w.FooterText??""));
   stop.Cancel();await sampler;heartbeat.Stop();
   var finishing=LoaderLaunch.FinishAsync();await Task.Delay(250);var zFill=new ZPair(Z(loaderHwnd),Z(viewerHwnd));await Task.Delay(300);var zSlide=new ZPair(Z(loaderHwnd),Z(viewerHwnd));
   await finishing.WaitAsync(TimeSpan.FromSeconds(10));
   (double T,int Step,double Fraction,double ActiveEnd,double Bound,long Ticks,string Page)[] s;lock(samples)s=[..samples];(string Step,double Seconds,double T)[] m;lock(marks)m=[..marks];
   var gaps=beats.Zip(beats.Skip(1),(a,b)=>(Start:a,End:b,Length:b-a)).Where(g=>g.Start>=loadStart).OrderByDescending(g=>g.Length).ToArray();
   var worst=gaps.FirstOrDefault();var inside=s.Where(x=>x.T>=worst.Start&&x.T<=worst.End).ToArray();
   var tickRate=inside.Length>=2?(inside[^1].Ticks-inside[0].Ticks)/(inside[^1].T-inside[0].T):0;
   log.Check(worst.Length>1,"the main thread really was blocked during the load (longest heartbeat gap)",new{Seconds=Math.Round(worst.Length,2),From=Math.Round(worst.Start,2)});
   log.Check(inside.Length>=3&&tickRate>=20,"the loader's UI thread kept ticking (CompositionTarget.Rendering callbacks, not presented frames) and answering through that block",new{Samples=inside.Length,TicksPerSecond=Math.Round(tickRate,1)});
   string[] known=["replay opened","glb parsed","scene loaded","renderer initialized"];
   log.Check(known.All(k=>m.Any(x=>x.Step==k)),"the real launch raised the marks steps 1-5 map to ('first frame' is marked by this check after RenderCallbacks>=1)",m.Select(x=>x.Step).ToArray());
   log.Check(s.Zip(s.Skip(1)).All(p=>p.Second.Fraction>=p.First.Fraction-1e-9&&p.Second.Step>=p.First.Step),"progress and step only move forward");
   var past=s.Where(x=>x.Page=="loading"&&x.Fraction>x.ActiveEnd+1e-9).ToArray();
   log.Check(s.Where(x=>x.Page=="loading").All(x=>x.Fraction<=x.Bound+1e-9),"the bar never exceeded the documented bound (done+0.92*active+0.6*rest); it passed the active step's end in "+past.Length+" samples (overdue creep)",
    new{SamplesPastActiveEnd=past.Length,Examples=past.Take(3).Select(x=>new{T=Math.Round(x.T,2),x.Step,Fraction=Math.Round(x.Fraction,3),ActiveEnd=Math.Round(x.ActiveEnd,3),Bound=Math.Round(x.Bound,3)}).ToArray()});
   log.Check(before.Item2&&before.Item1==LoaderLaunch.DefaultSteps.Count,"all six steps completed from real marks before Finish",new{Current=before.Item1});
   var footer=Regex.Match(before.Item3,@"^(.+)  ·  ([0-9]+\.[0-9]) s$");var footerLabel=footer.Groups[1].Value;
   log.Check(footer.Success&&m.Any(x=>LoaderLaunch.Friendly(x.Step)==footerLabel)&&!m.Any(x=>x.Step==footerLabel)&&double.Parse(footer.Groups[2].Value,System.Globalization.CultureInfo.InvariantCulture)<=firstFrame-loadStart+5,
    "the footer shows a real mark as plain words (never its raw name), timed from BeginLoading",new{Footer=before.Item3});
   log.Check(zFirst.Loader>=0&&zFirst.Other>zFirst.Loader&&zFill.Other>zFill.Loader&&zSlide.Loader>=0&&zSlide.Other>zSlide.Loader,"KeepAbove: the real viewer stayed below the loader at its first frame and through the fill and slide-out",new{zFirst,zFill,zSlide});
   log.Check(!LoaderLaunch.IsOpen&&midCapture is not null&&File.Exists(midCapture),"Finish closed the loader; a mid-load capture was taken",midCapture);
   File.WriteAllText(Path.Combine(root,"loader-live.json"),JsonSerializer.Serialize(new{Passed=true,Checks=log.Items.Count,FirstFrameSeconds=Math.Round(firstFrame-loadStart,2),
    LongestMainThreadBlock=new{Seconds=Math.Round(worst.Length,2),From=Math.Round(worst.Start,2),LoaderRenderTicksPerSecond=Math.Round(tickRate,1)},
    TopBlocks=gaps.Take(5).Select(g=>new{From=Math.Round(g.Start,2),Seconds=Math.Round(g.Length,2)}).ToArray(),
    ZOrder=new{Note="0 = top of the desktop z-order; the loader must have the smaller index",AtFirstFrame=zFirst,FinishFill250ms=zFill,FinishSlide550ms=zSlide},
    Marks=m.Select(x=>new{x.Step,Shown=LoaderLaunch.Friendly(x.Step),ProcessSeconds=Math.Round(x.Seconds,2),T=Math.Round(x.T,2)}).ToArray(),
    Samples=s.Select(x=>new{T=Math.Round(x.T,2),x.Step,Fraction=Math.Round(x.Fraction,3),ActiveEnd=Math.Round(x.ActiveEnd,3),Bound=Math.Round(x.Bound,3),RenderTicks=x.Ticks,x.Page}).ToArray(),Results=log.Items},Pretty));
  }
  catch(Exception error)
  {
   File.WriteAllText(Path.Combine(root,"loader-live.json"),JsonSerializer.Serialize(new{Passed=false,Error=error.ToString(),Results=log.Items},Pretty));throw;
  }
  finally{stop.Cancel();heartbeat.Stop();InitProfile.Marked-=onMark;viewer?.Close();if(LoaderLaunch.IsOpen)try{await LoaderLaunch.FinishAsync().WaitAsync(TimeSpan.FromSeconds(5));}catch(Exception){}}
 }
 public static async Task CaptureLoaderAsync(string root,IReadOnlyList<string> frames)
 {
  root=Path.GetFullPath(root);frames=frames.Select(Path.GetFullPath).ToList();
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Capture output must be new.");
  if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1 so the loader opens off-screen.");
  Directory.CreateDirectory(root);var sandbox=Path.Combine(root,"sandbox");var log=new Log();var files=new List<string>();var timings=new Dictionary<string,double>();var clock=Stopwatch.StartNew();
  var watched=Path.Combine(sandbox,"Watched");Directory.CreateDirectory(watched);
  var realRecent=Stamp(CineProjectStore.DefaultRecentFile);var realProjects=Stamp(CineProjectStore.DefaultProjectsFolder);var previousStore=LoaderLaunch.Store;
  async Task Shot(string name){var file=Path.Combine(root,name);await LoaderLaunch.OnLoaderAsync(w=>{w.Capture(file);return 0;});files.Add(file);}
  try
  {
   var bundled=ReplayViewerLauncher.BundledReplay;log.Check(File.Exists(bundled),"bundled replay present",bundled);
   var good=new DemoInfo(bundled,"Owned replay  ·  Pitt","owned.vrf  ·  your recording  ·  validated SHA-256 "+ReplayClip.ExpectedReplaySha256[..8],
    [("Map","Pitt"),("Mode","Swiftplay"),("Length","16:56"),("Rounds","9"),("Players","10"),("Build","13.08")],true,null){DurationMs=1_016_006,Map="Pearl"};
   MapPictures.Folder=Path.Combine(sandbox,"map-pictures");if(frames.Count>0){Directory.CreateDirectory(MapPictures.Folder);File.Copy(frames[0],MapPictures.PathOf("Pearl")!);}
   var other=new DemoInfo(Path.Combine(sandbox,"Demos","public-12-08.vrf"),"public-12-08.vrf","Public capture  ·  sample entry for this capture",[("Build","12.08")],false,
    "Only the validated owned 13.08 replay can be loaded in this build. Other replays are listed, never loaded.");
   DemoInfo Inspect(string path)=>string.Equals(Path.GetFullPath(path),Path.GetFullPath(bundled),StringComparison.OrdinalIgnoreCase)?good:new(path,Path.GetFileName(path),"Not inspected in this capture",[],false,"Only the validated owned 13.08 replay can be loaded in this build.");
   var unprepared=good with{Path=Path.Combine(sandbox,"Demos","not-prepared.vrf"),Title="Sunset",Map="Sunset",Prepared=false,ToPrepare="5 parts to prepare, about 3.3 GB."};
   IReadOnlyList<DemoInfo> list=[good,other,unprepared];
   // 0. a start screen that cannot be built faults the pending ShowAsync (no silent hang) and frees its thread; the next call recovers
   LoaderLaunch.Factory=()=>throw new InvalidOperationException("simulated start screen failure");string unbuilt;Thread? brokenThread;
   try{var failing=LoaderLaunch.ShowAsync(list,_=>throw new InvalidOperationException("unused"));brokenThread=LoaderLaunch.LastUiThread;unbuilt=await Outcome(failing);}finally{LoaderLaunch.Factory=()=>new LoaderWindow{DiscoveryFolderOverride=watched};}
   for(var i=0;i<40&&LoaderLaunch.IsOpen;i++)await Task.Delay(50);
   log.Check(unbuilt.StartsWith("faulted: The start screen could not open: simulated",StringComparison.Ordinal)&&!LoaderLaunch.IsOpen&&LoaderLaunch.Handle==0&&brokenThread is not null&&brokenThread.Join(3000),
    "a window that fails to build faults ShowAsync with the reason; the loader thread ends",new{Outcome=unbuilt,Thread=brokenThread?.Name,ThreadEnded=brokenThread is {IsAlive:false}});
   // 1. empty store
   LoaderLaunch.Store=new CineProjectStore(Path.Combine(sandbox,"empty","Projects"),Path.Combine(sandbox,"empty","recent-projects.json"));
   FirstStart.Folder=Path.Combine(sandbox,"fresh");var startup=Stopwatch.StartNew();var firstChoice=LoaderLaunch.ShowAsync(list,Inspect);timings["ShowAsync returned ms"]=startup.Elapsed.TotalMilliseconds;
   var ui=LoaderLaunch.UiThread;log.Check(LoaderLaunch.IsOpen&&ui is {IsAlive:true,IsBackground:true}&&ui.GetApartmentState()==ApartmentState.STA&&ui!=Thread.CurrentThread,"loader runs on its own background STA thread",ui?.Name);
   var page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName);timings["window ready ms"]=startup.Elapsed.TotalMilliseconds;log.Check(page=="setup","the first start opens Setup",page);await Task.Delay(1200);await Shot("00-first-start.png");
   await LoaderLaunch.OnLoaderAsync(w=>{w.PressKey(System.Windows.Input.Key.Escape);return 0;});page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName);log.Check(page=="home","Esc leaves Setup for Home",page);
   await Task.Delay(1700);await Shot("00-home-empty.png");
   // 2. three sample projects
   var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"LocalAppData","recent-projects.json"));
   var samples=new[]{("Round 7 clutch",5*24.0,2),("Mid push study",26.0,1),("B site retake",2.0,3)};var now=DateTimeOffset.UtcNow;var paths=new List<string>();
   for(var i=0;i<samples.Length;i++)
   {
    var (name,hoursAgo,shots)=samples[i];var s=store.Create(store.ProjectsFolder,name,ReplayClip.ExpectedReplaySha256,bundled);
    for(var k=0;k<shots;k++)s.Project.Shots.Add(new CameraShot{Id=Guid.NewGuid().ToString("D"),Name=$"Camera {k+1}",DemoId=ReplayClip.ExpectedReplaySha256,Interpolation=CameraInterpolation.EaseInOut,Keys=[Key(460_000+k*4000,100+k),Key(462_000+k*4000,180+k)]});
    s.Save(now.AddHours(-hoursAgo));var frameIndex=samples.Length-1-i;
    if(frameIndex<frames.Count){var px=Bgra(frames[frameIndex],out var w,out var h);s.SaveThumbnail(px,w,h);}
    store.Touch(s.PathName,s.Project,now.AddMinutes(-60+i));paths.Add(s.PathName);
   }
   LoaderLaunch.Store=store;var secondChoice=LoaderLaunch.ShowAsync(list,Inspect);
   var superseded=await Outcome(firstChoice);log.Check(superseded=="cancelled","a superseded ShowAsync is cancelled, not null (null only means the user closed the window)",superseded);
   page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName);log.Check(page=="home","later starts open Home",page);
   await Task.Delay(1900);await Shot("01-home.png");
   {var file=Path.Combine(root,"01a-prepare-map.png");await LoaderLaunch.OnLoaderAsync(w=>{w.CaptureMapPreparation(file);return 0;});files.Add(file);}
   {var file=Path.Combine(root,"01c-prepare-match.png");await LoaderLaunch.OnLoaderAsync(w=>{w.CaptureMatchPreparation(file);return 0;});files.Add(file);}
   await LoaderLaunch.OnLoaderAsync(w=>{w.Hover("recent-0",true);w.Hover("demo-0",true);return 0;});await Task.Delay(300);await Shot("01b-home-hover.png");
   await LoaderLaunch.OnLoaderAsync(w=>{w.Hover("recent-0",false);w.Hover("demo-0",false);return 0;});await Task.Delay(500);
   // 3. New project: the page is there at once, nothing slides
   page=await LoaderLaunch.OnLoaderAsync(async w=>{w.Press("new-project");await w.AfterRenderTickAsync();return w.PageName;});
   page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName);log.Check(page=="new","New project page",page);
   await Task.Delay(900);await Shot("02-new-project.png");
   await LoaderLaunch.OnLoaderAsync(w=>{w.PressKey(System.Windows.Input.Key.Escape);return 0;});await Task.Delay(500);page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName);log.Check(page=="home","Esc on New project goes back Home",page);
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("tab-demos");w.Press("demo-1");return 0;});await Task.Delay(300);await Shot("01d-demos-not-ready.png");
   AutomaticReplayImport.ProgressForChecks=_=>(.62,"Building weapons and shots");await LoaderLaunch.OnLoaderAsync(w=>{w.Press("demo-0");w.Press("demo-1");return 0;});await Task.Delay(700);await Shot("01f-demos-reading.png");AutomaticReplayImport.ProgressForChecks=null;
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("demo-0");return 0;});await Task.Delay(300);await Shot("01e-demos.png");page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName+" "+w.HomeTab);log.Check(page=="home demos","clicking a demo shows its details and stays on the list",page);
   var held=await LoaderLaunch.OnLoaderAsync(w=>{w.Press("demo-2");return(Prepare:w.Has("chosen-prepare"),New:w.Has("chosen-new")||w.CanPress("new-project"),w.PageName);});await Task.Delay(300);await Shot("01g-demos-not-prepared.png");
   var bar=await LoaderLaunch.OnLoaderAsync(w=>{(bool,bool,bool) Seen()=>(w.Sees("new-project"),w.Sees("open-project"),w.Sees("browse-demo"));var demoTab=Seen();w.Press("tab-projects");var projectTab=Seen();w.Press("tab-demos");return(demoTab,projectTab);});log.Check(bar==((false,false,true),(true,true,false)),"each tab shows only its own buttons",bar.ToString());
   log.Check(held is {Prepare:true,New:false,PageName:"home"},"a match that still has parts to prepare offers that instead of a new project",held.ToString());await LoaderLaunch.OnLoaderAsync(w=>{w.Press("demo-0");return 0;});
   var revealed=new List<string>();LoaderWindow.RevealForChecks=revealed.Add;await LoaderLaunch.OnLoaderAsync(w=>{w.Press("chosen-location");return 0;});await Task.Delay(400);LoaderWindow.RevealForChecks=null;log.Check(revealed.SequenceEqual([bundled]),"Open file location shows the demo's own file",revealed);
   // the change from one tab to the next, part of the way and settled
   LoaderWindow.MotionForChecks(true);
   foreach(var (tab,name) in new[]{("tab-projects","projects"),("tab-demos","demos")}){await LoaderLaunch.OnLoaderAsync(w=>{w.Press(tab);return 0;});await Task.Delay(60);await Shot($"08-moving-to-{name}.png");await Task.Delay(500);await Shot($"08-at-{name}.png");}
   LoaderWindow.MotionForChecks(false);
   // Setup with every kind of answer
   ReadinessItem Line(string feature,ReadinessState state,ReadinessAction action,string text="",string found="")=>new(feature,state,text,action,found);
   ReadinessSnapshot Setup(ReadinessState maps,ReadinessState folder)=>new([Line("Native stills",ReadinessState.Ready,ReadinessAction.Instructions),Line("Preparation workspace",folder,ReadinessAction.Instructions,found:"D:\\Valorant Director\\workspace"),Line("Replay preparation",ReadinessState.Ready,ReadinessAction.Recheck),
    Line("Map preparation",maps,ReadinessAction.PrepareMap,found:maps==ReadinessState.Ready?"13.11\nC:\\Riot Games\\VALORANT\\live":""),Line("H.265 and ProRes movies",ReadinessState.Missing,ReadinessAction.ChooseFfmpeg),Line("Photographic GPU stills",ReadinessState.Missing,ReadinessAction.ChooseBlender)],true);
   await LoaderLaunch.OnLoaderAsync(w=>{w.ShowSetupForChecks(Setup(ReadinessState.Ready,ReadinessState.Ready));return 0;});await Task.Delay(900);await Shot("09-setup.png");
   var setup=await LoaderLaunch.OnLoaderAsync(w=>{var maps=w.Has("setup-prepare");w.Press("setup-row-4");var ffmpeg=w.Has("setup-ffmpeg")&&!w.Has("setup-prepare");w.PressKey(System.Windows.Input.Key.Down);return(maps,ffmpeg,Blender:w.Has("setup-blender")&&!w.Has("setup-ffmpeg"),w.SetupHeadline);});
   log.Check(setup.maps&&setup.ffmpeg&&setup.Blender&&setup.SetupHeadline=="Ready to use","Setup shows the chosen line's own action, follows the arrow keys, and extras do not count against it",setup.ToString());await Shot("09b-setup-extra.png");
   await LoaderLaunch.OnLoaderAsync(w=>{w.ShowSetupForChecks(Setup(ReadinessState.Missing,ReadinessState.Error));return 0;});await Task.Delay(500);await Shot("09c-setup-problems.png");var trouble=await LoaderLaunch.OnLoaderAsync(w=>w.SetupHeadline);log.Check(trouble=="2 things need a look","Setup says how many needed things are missing",trouble);
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("tab-demos");w.Press("demo-0");return 0;});await Task.Delay(300);
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("chosen-new");return 0;});await Task.Delay(500);page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName);log.Check(page=="new","New project on a ready demo opens the form",page);
   var suggested=await LoaderLaunch.OnLoaderAsync(w=>w.HintText??"");log.Check(suggested.Contains("Untitled film.mvmcine"),"suggested name and target path shown",suggested);
   await LoaderLaunch.OnLoaderAsync(w=>{w.SetField("name","B site retake");return 0;});var typedNow=await LoaderLaunch.OnLoaderAsync(w=>w.HintText??"");await Task.Delay(700);var typedLater=await LoaderLaunch.OnLoaderAsync(w=>w.HintText??"");
   log.Check(typedNow.StartsWith("Saves as ",StringComparison.Ordinal)&&typedLater.Contains("already exists"),"typing an existing name: rules apply at once, the off-thread existence check (debounced) then flags it without pressing Create",new{AtKeystroke=typedNow,After700ms=typedLater});
   await LoaderLaunch.OnLoaderAsync(w=>{w.SetField("name","Untitled film");return 0;});await Task.Delay(300);
   await LoaderLaunch.OnLoaderAsync(w=>{w.SetField("name","B site retake");w.Press("create");return 0;});await Task.Delay(450);
   var duplicate=await LoaderLaunch.OnLoaderAsync(w=>(w.PageName,w.HintText??""));log.Check(duplicate.PageName=="new"&&duplicate.Item2.Contains("already exists"),"an existing project name is refused in place",duplicate.Item2);
   await Shot("02b-new-project-refused.png");
   await LoaderLaunch.OnLoaderAsync(w=>{w.SetField("name","Night market edit");w.PressKey(System.Windows.Input.Key.Enter);return 0;});
   var created=await Within(secondChoice,5000,"New project choice");
   log.Check(created.DemoPath==bundled&&created.ProjectPath is null&&created.NewProjectName=="Night market edit"&&created.NewProjectFolder==store.ProjectsFolder,"New project resolves ShowAsync with name, folder and demo",created);
   // 4. loading, driven by real InitProfile marks from this (main) thread
   LoaderLaunch.BeginLoading("Night market edit","Owned replay  ·  Pitt",null);
   InitProfile.Mark("open replay");InitProfile.Mark("replay opened");InitProfile.Mark("glb parsed");await Task.Delay(400);
   var state=await LoaderLaunch.OnLoaderAsync(w=>(w.PageName,w.Progress!.Current,w.Progress.Unknown,w.Progress.Fraction(InitProfile.Seconds),w.FooterText??"",InitProfile.Seconds-w.Progress.Started));
   log.Check(state.PageName=="loading"&&state.Current==2&&state.Unknown==1,"marks drive the steps (2 done; the unknown 'open replay' only advanced)",new{state.Current,state.Unknown,Fraction=Math.Round(state.Item4,3)});
   var footerSeconds=double.Parse(Regex.Match(state.Item5,@"·  ([0-9.]+) s$").Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
   log.Check(state.Item5.StartsWith("Map read  ·  ",StringComparison.Ordinal)&&!state.Item5.Contains("glb")&&footerSeconds<=state.Item6+0.05&&footerSeconds<5,"the footer names the last mark in plain words, timed from BeginLoading (same clock as Elapsed)",new{Footer=state.Item5,SinceBegin=Math.Round(state.Item6,2)});
   await LoaderLaunch.OnLoaderAsync(w=>{w.CountRenderTicks(true);return 0;});await Task.Delay(300);var ticksBefore=await LoaderLaunch.OnLoaderAsync(w=>w.RenderTicks);
   var block=Stopwatch.StartNew();Thread.Sleep(2000);block.Stop();// the main thread is blocked, as during renderer init
   var ticksAfter=await LoaderLaunch.OnLoaderAsync(w=>w.RenderTicks);await LoaderLaunch.OnLoaderAsync(w=>{w.CountRenderTicks(false);return 0;});
   var tickRate=(ticksAfter-ticksBefore)/block.Elapsed.TotalSeconds;timings["loader UI render ticks per second while main thread blocked"]=Math.Round(tickRate,1);
   log.Check(tickRate>=30,"the loader's UI thread keeps ticking (CompositionTarget.Rendering callbacks, not presented frames) while the main thread is blocked",new{Ticks=ticksAfter-ticksBefore,Seconds=Math.Round(block.Elapsed.TotalSeconds,2),TicksPerSecond=Math.Round(tickRate,1)});
   await LoaderLaunch.OnLoaderAsync(w=>{w.ForceProgress(0.40,7.4,"map textures decoded",5.9);return 0;});await Task.Delay(1000);await Shot("03-loading-40.png");
   // 5. error, then back home and open a recent project
   LoaderLaunch.Fail("The replay scene does not match this validated slice (SHA-256 mismatch). Your project file was not changed.");await Task.Delay(1300);
   page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName);log.Check(page=="error","Fail shows the Error page",page);await Shot("04-error.png");
   var thirdChoice=LoaderLaunch.ShowAsync(list,Inspect);await Task.Delay(300);page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName);log.Check(page=="error","ShowAsync keeps the Error page until Back",page);
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("back");return 0;});await Task.Delay(900);page=await LoaderLaunch.OnLoaderAsync(w=>w.PageName);log.Check(page=="home","Back returns Home",page);
   // Browse demo / Open project edge cases, through the same methods the file dialogs call
   var otherDemo=Path.Combine(sandbox,"Demos","other-replay.vrf");Directory.CreateDirectory(Path.GetDirectoryName(otherDemo)!);File.WriteAllBytes(otherDemo,[1,2,3,4]);
   await LoaderLaunch.OnLoaderAsync(w=>w.AddDemoAsync(otherDemo));await Task.Delay(900);
   var listed=await LoaderLaunch.OnLoaderAsync(w=>w.Demos.Select(d=>(d.Path,d.Supported)).ToArray());
   log.Check(listed.Length==list.Count+1&&listed[0].Path==otherDemo&&!listed[0].Supported,"a browsed unsupported demo is listed as not supported (never loaded)",listed.Select(d=>new{d.Path,d.Supported}).ToArray());
   await Shot("05-home-browsed-unsupported.png");
   await LoaderLaunch.OnLoaderAsync(w=>w.AddDemoAsync(bundled));log.Check(await LoaderLaunch.OnLoaderAsync(w=>w.Demos.Count)==list.Count+1,"browsing an already listed demo does not duplicate it");
   var side=new CineProjectStore(Path.Combine(sandbox,"Elsewhere"),Path.Combine(sandbox,"Elsewhere","recent-projects.json"));// keeps these out of the loader's recent list
   var orphan=side.Create(Path.Combine(sandbox,"Elsewhere"),"Unknown demo project",new string('b',64),"");orphan.Save();
   await LoaderLaunch.OnLoaderAsync(w=>w.OpenProjectAsync(orphan.PathName));await Task.Delay(900);
   var missing=await LoaderLaunch.OnLoaderAsync(w=>(w.PageName,w.ErrorText??""));
   log.Check(missing.PageName=="error"&&missing.Item2.Contains("not available"),"a project whose demo is missing shows the Error page",missing.Item2);await Shot("06-error-missing-demo.png");
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("back");return 0;});await Task.Delay(700);
   var hinted=side.Create(Path.Combine(sandbox,"Elsewhere"),"Unsupported demo project",new string('c',64),otherDemo);hinted.Save();
   await LoaderLaunch.OnLoaderAsync(w=>w.OpenProjectAsync(hinted.PathName));await Task.Delay(500);
   var unsupported=await LoaderLaunch.OnLoaderAsync(w=>(w.PageName,w.ErrorText??""));
   log.Check(unsupported.PageName=="error"&&unsupported.Item2.Contains("not supported yet"),"a project on an unsupported demo is refused with the reason",unsupported.Item2);
   var damaged=Path.Combine(sandbox,"Elsewhere","Damaged.mvmcine");File.WriteAllText(damaged,"{\"Format\":\"mvm-cine-project-1\"}");
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("back");return 0;});await Task.Delay(700);await LoaderLaunch.OnLoaderAsync(w=>w.OpenProjectAsync(damaged));await Task.Delay(500);
   var broken=await LoaderLaunch.OnLoaderAsync(w=>(w.PageName,w.ErrorText??"",w.ErrorDetails??""));
   log.Check(broken.PageName=="error"&&broken.Item2.Contains("damaged or incomplete (missing: ")&&broken.Item2.Contains("Name")&&!broken.Item2.Contains("ValorantMvm")&&!broken.Item2.Contains("JSON deserialization")&&broken.Item3.Contains("missing required properties"),
    "a damaged project file is refused on the Error page in plain words; Copy details keeps the parser's own text",new{Shown=broken.Item2,CopyDetails=broken.Item3});
   await Task.Delay(800);await Shot("06b-error-damaged.png");
   // the demo's recorded length (DemoInfo.DurationMs) bounds the preview, as CineProjectStore.Open(path,durationMs) will
   var tooLong=side.Create(Path.Combine(sandbox,"Elsewhere"),"Past the end",ReplayClip.ExpectedReplaySha256,bundled);
   tooLong.Project.Shots.Add(new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Late camera",DemoId=ReplayClip.ExpectedReplaySha256,Keys=[Key(1_000_000,1),Key(1_100_000,2)]});tooLong.Save();
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("back");return 0;});await Task.Delay(700);await LoaderLaunch.OnLoaderAsync(w=>w.OpenProjectAsync(tooLong.PathName));await Task.Delay(500);
   var past=await LoaderLaunch.OnLoaderAsync(w=>(w.PageName,w.ErrorText??""));
   log.Check(past.PageName=="error"&&past.Item2.Contains("\"Late camera\"")&&past.Item2.Contains("1016006"),"a project with keys past the demo's recorded length is refused at preview (the same bound Open uses)",past.Item2);
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("back");return 0;});await Task.Delay(800);await LoaderLaunch.OnLoaderAsync(w=>w.RecentsLoading??Task.CompletedTask);
   await LoaderLaunch.OnLoaderAsync(w=>{w.Press("tab-projects");w.Press("recent-1");w.Press("recent-0");w.Press("chosen-open");return 0;});var opened=await Within(thirdChoice,8000,"Recent project choice");
   log.Check(opened.ProjectPath==paths[^1]&&opened.DemoPath==bundled&&opened.NewProjectName is null,"Open on the chosen project opens it (demo matched by SHA-256)",opened);
   // a failed save's recovery copy stays out of Recent; once the user opens it, Home labels it as a recovered copy
   var heldSession=store.Open(paths[0]);heldSession.Project.Notes="kept through a disk error";
   using(new FileStream(paths[0],FileMode.Open,FileAccess.Read,FileShare.None)){try{heldSession.Save();}catch(IOException){}}
   var recoveryCopy=heldSession.RecoveryPath;log.Check(recoveryCopy is not null&&File.Exists(recoveryCopy)&&!store.Recent().Any(r=>r.IsRecovery),"a failed save writes a recovery copy without adding it to Recent",recoveryCopy);
   store.Open(recoveryCopy!);var fourth=LoaderLaunch.ShowAsync(list,Inspect);await Task.Delay(1700);
   var shownRecents=await LoaderLaunch.OnLoaderAsync(w=>w.RecentShown.Select(r=>new{r.Name,r.IsRecovery}).ToArray());
   log.Check(shownRecents.Length==4&&shownRecents[0].IsRecovery&&shownRecents.Count(r=>r.IsRecovery)==1,"Home labels an opened recovery copy 'Recovered copy' (it never passes for the original)",shownRecents);
   await Shot("07-home-recovered-copy.png");
   // 6. finish with KeepAbove: a viewer shown during loading opens below the loader and stays below it through fill and slide-out
   LoaderLaunch.BeginLoading("B site retake");InitProfile.Mark("replay opened");await Task.Delay(500);
   var loaderHwnd=LoaderLaunch.Handle;
   var plain=Dummy("control window");plain.Show();await Task.Delay(150);var plainZ=new ZPair(Z(loaderHwnd),Z(Hwnd(plain)));plain.Close();
   var stand=Dummy("viewer stand-in");LoaderLaunch.KeepAbove(stand);stand.Show();await Task.Delay(150);var zShown=new ZPair(Z(loaderHwnd),Z(Hwnd(stand)));
   var finish=Stopwatch.StartNew();var finishing=LoaderLaunch.FinishAsync();
   await Task.Delay(250);var zFill=new ZPair(Z(loaderHwnd),Z(Hwnd(stand)));await Task.Delay(300);var zSlide=new ZPair(Z(loaderHwnd),Z(Hwnd(stand)));
   await finishing.WaitAsync(TimeSpan.FromSeconds(10));timings["finish ms"]=finish.Elapsed.TotalMilliseconds;
   log.Check(plainZ.Other>=0&&plainZ.Other<plainZ.Loader,"control: a window shown without KeepAbove lands above the loader (Finish would play behind it)",plainZ);
   log.Check(zShown.Loader>=0&&zShown.Other>zShown.Loader&&zFill.Other>zFill.Loader&&zSlide.Loader>=0&&zSlide.Other>zSlide.Loader,"KeepAbove: the viewer opens below the loader and stays below it through the fill (250 ms) and the slide-out (550 ms)",new{zShown,zFill,zSlide});
   stand.Close();
   var fourthOutcome=await Outcome(fourth);log.Check(fourthOutcome=="cancelled","a ShowAsync still pending when Finish closes the window is cancelled (not null)",fourthOutcome);
   var thread=LoaderLaunch.LastUiThread;for(var i=0;i<40&&LoaderLaunch.IsOpen;i++)await Task.Delay(50);
   log.Check(!LoaderLaunch.IsOpen&&thread is not null&&thread.Join(3000),"Finish closes the loader window and its thread ends",new{Ended=thread is {IsAlive:false}});
   // 7. after Finish, BeginLoading and Fail are no-ops: a viewer-side error never pops a new start screen
   LoaderLaunch.Fail("A viewer-side error after Finish");LoaderLaunch.BeginLoading("After Finish");await Task.Delay(500);
   log.Check(!LoaderLaunch.IsOpen&&LoaderLaunch.Handle==0&&LoaderLaunch.LastUiThread==thread,"after Finish, Fail and BeginLoading are no-ops (no new loader window or thread)",new{LoaderLaunch.IsOpen,SameThread=LoaderLaunch.LastUiThread==thread});
   // 8. a user close that lands between ShowAsync opening the loader and registering the call resolves it with null (no hang)
   var closedEvents=0;Action onClosed=()=>Interlocked.Increment(ref closedEvents);LoaderLaunch.Closed+=onClosed;Task<LoaderChoice?> racing;
   LoaderLaunch.BeforeShowGate=()=>LoaderLaunch.OnLoaderAsync(w=>{w.Close();return 0;}).Wait(5000);
   try{racing=LoaderLaunch.ShowAsync(list,Inspect);}finally{LoaderLaunch.BeforeShowGate=null;}
   var raceOutcome=await Outcome(racing);var raceThread=LoaderLaunch.LastUiThread;for(var i=0;i<40&&LoaderLaunch.IsOpen;i++)await Task.Delay(50);
   log.Check(raceOutcome=="null"&&!LoaderLaunch.IsOpen&&Volatile.Read(ref closedEvents)==1&&raceThread is not null&&raceThread!=thread&&raceThread.Join(3000),"a user close racing ShowAsync resolves it with null, Closed fires once, the thread ends",new{Outcome=raceOutcome,ClosedEvents=closedEvents});
   LoaderLaunch.Fail("After the user closed it");await Task.Delay(400);LoaderLaunch.Closed-=onClosed;
   log.Check(!LoaderLaunch.IsOpen&&LoaderLaunch.LastUiThread==raceThread,"after a user close, Fail is a no-op as well (only ShowAsync opens the loader again)");
   log.Check(Stamp(CineProjectStore.DefaultRecentFile)==realRecent&&Stamp(CineProjectStore.DefaultProjectsFolder)==realProjects,"real Documents/LocalAppData roots untouched");
   // The loader never touched the application's resources: every one is usable on the main thread, and app-styled controls render.
   var app=Application.Current;var foreign=new List<string>();
   foreach(var key in app.Resources.Keys.Cast<object>().ToList())
   {
    var value=app.Resources[key];if(value is DispatcherObject d&&!d.CheckAccess())foreign.Add(key.ToString()??"?");
    if(value is Style style)foreach(var setter in style.Setters.OfType<Setter>())if(setter.Value is DispatcherObject v&&!v.CheckAccess())foreign.Add(key+"."+setter.Property.Name);
   }
   var probe=new StackPanel{Children={new TextBlock{Text="probe"},new Button{Content="probe",Style=(Style)app.FindResource("Primary")},new TextBox{Text="probe"},new CheckBox{Content="probe"},new ListBox{Items={"probe"}}}};
   probe.Measure(new Size(400,400));probe.Arrange(new Rect(0,0,400,400));var probeBitmap=new RenderTargetBitmap(400,400,96,96,PixelFormats.Pbgra32);probeBitmap.Render(probe);
   log.Check(foreign.Count==0,"application resources stay main-thread usable after the loader (none created on its thread); app-styled controls render",new{Resources=app.Resources.Count,Foreign=foreign});
   var hashes=files.Where(File.Exists).ToDictionary(f=>Path.GetFileName(f)??f,ProjectSession.Hash);
   File.WriteAllText(Path.Combine(root,"capture-loader.json"),JsonSerializer.Serialize(new{Passed=true,Checks=log.Items.Count,Seconds=Math.Round(clock.Elapsed.TotalSeconds,1),Offscreen=true,
    Note="Sample DemoInfo facts and the three projects are capture fixtures in the sandbox folder; the real caller supplies its own facts.",ThumbnailSources=frames,Timings=timings,Files=hashes,Results=log.Items},Pretty));
  }
  catch(Exception error)
  {
   File.WriteAllText(Path.Combine(root,"capture-loader.json"),JsonSerializer.Serialize(new{Passed=false,Error=error.ToString(),Timings=timings,Results=log.Items},Pretty));throw;
  }
  finally{LoaderLaunch.Store=previousStore;if(LoaderLaunch.IsOpen)try{await LoaderLaunch.FinishAsync().WaitAsync(TimeSpan.FromSeconds(5));}catch(Exception){}}
 }
}
