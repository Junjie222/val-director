using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

[assembly: InternalsVisibleTo("ProjectCheckpoints")]
namespace ValorantMvm;

internal sealed record CheckpointIdentity(string Session,int Pid,DateTimeOffset StartedUtc)
{
 internal static CheckpointIdentity Current {get;}=Create();
 static CheckpointIdentity Create(){using var process=Process.GetCurrentProcess();return new(Guid.NewGuid().ToString("N"),process.Id,process.StartTime.ToUniversalTime());}
}
internal sealed record CheckpointCapture(byte[] Bytes,string? OriginalPath,string? SavedHash,string MediaFolder,string ProjectsFolder,DateTimeOffset CapturedUtc);
internal sealed class CheckpointGeneration
{
 internal string Id {get;}=Guid.NewGuid().ToString("N");
 internal readonly object Gate=new();
 internal bool Active=true;
 internal readonly Dictionary<string,string> Owned=new(StringComparer.OrdinalIgnoreCase);
}
internal sealed record CheckpointSummary(string FilePath,string FileHash,string Generation,string Name,DateTimeOffset CapturedUtc,string? OriginalPath,CheckpointIdentity Identity);

// One atomic envelope per immutable capture. No originals, recents, live project objects or media are written on a tick.
// Retention only touches hashes this store wrote in this binding. Unknown/edited files remain user-owned.
internal sealed class ProjectCheckpoints
{
 const string Format="mvm-checkpoint-1";
 const int EnvelopeLimit=6*1024*1024;
 internal const int Keep=3;
 internal string Root {get;}
 internal bool InjectedRoot {get;}
 readonly CheckpointIdentity identity;
 readonly Func<CheckpointIdentity,bool?> alive;
 internal Action<string>? BeforeStage {get;set;}
 internal string? LastRecoveryWarning {get;private set;}
 internal string? LastDiagnostic {get;private set;}
 sealed record Envelope(string Format,string Id,string Generation,CheckpointIdentity Identity,CheckpointCapture Capture,string Sha256);
 internal ProjectCheckpoints(string? root=null,CheckpointIdentity? identity=null,Func<CheckpointIdentity,bool?>? alive=null)
 {
  InjectedRoot=root is not null;Root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VALORANT Movie Maker","Checkpoints")));
  this.identity=identity??CheckpointIdentity.Current;this.alive=alive??IsAlive;
 }
 // Preview override is explicit; offscreen application paths never discover, clean or write anything.
 internal static ProjectCheckpoints? ForApplication()=>NativePlacement.Offscreen?null:new(Environment.GetEnvironmentVariable("MVM_CHECKPOINT_ROOT"));
 internal CheckpointGeneration NewGeneration()=>new();
 internal static bool? IsAlive(CheckpointIdentity owner)
 {
  try{using var p=Process.GetProcessById(owner.Pid);return !p.HasExited&&Math.Abs((p.StartTime.ToUniversalTime()-owner.StartedUtc.UtcDateTime).TotalSeconds)<2;}
  catch(ArgumentException){return false;}catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){return null;}
 }
 internal static void SafePath(string path)
 {
  for(var item=new DirectoryInfo(Path.GetFullPath(path));item is not null;item=item.Parent)
   if((Directory.Exists(item.FullName)||File.Exists(item.FullName))&&(File.GetAttributes(item.FullName)&FileAttributes.ReparsePoint)!=0)
    throw new IOException("Linked checkpoint or recovery paths are not supported: "+item.FullName);
 }
 static void ValidateCapture(CheckpointCapture capture)
 {
  if(capture.Bytes is null||capture.Bytes.Length>CineProjectStore.MaxBytes)throw new InvalidDataException("Checkpoint exceeds the project size limit.");
  CineProjectStore.Parse(capture.Bytes);
  if(capture.CapturedUtc.Year is <2000 or >2200||!Path.IsPathFullyQualified(capture.MediaFolder)||!Path.IsPathFullyQualified(capture.ProjectsFolder)||capture.OriginalPath is { } path&&!Path.IsPathFullyQualified(path)||capture.SavedHash is { } sha&&!ScreenSettings.Sha(sha))throw new InvalidDataException("Invalid checkpoint identity or paths.");
 }
 static void WriteNew(string file,byte[] bytes){using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);output.Write(bytes);output.Flush(true);}
 string Retired(string generation,CheckpointIdentity owner)=>Path.Combine(Root,owner.Session+"-"+generation+".retired");
 internal Task WriteAsync(CheckpointGeneration generation,CheckpointCapture capture)
 {
  // Detach even for callers other than Studio. The worker never sees a buffer subsequently mutated by its caller.
  var detached=capture with{Bytes=(byte[])capture.Bytes.Clone()};
  return Task.Run(()=>
  {
   ValidateCapture(detached);var id=Guid.NewGuid().ToString("N");var value=new Envelope(Format,id,generation.Id,identity,detached,CineProjectStore.Hash(detached.Bytes));
   var bytes=JsonSerializer.SerializeToUtf8Bytes(value);var final=Path.Combine(Root,id+".checkpoint");var temporary=final+".tmp";
   SafePath(Root);Directory.CreateDirectory(Root);SafePath(Root);
   try
   {
    BeforeStage?.Invoke("write");
    using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(bytes);BeforeStage?.Invoke("flush");output.Flush(true);}
    BeforeStage?.Invoke("publish");
    lock(generation.Gate)
    {
     if(!generation.Active)return;
     SafePath(Root);File.Move(temporary,final,false);generation.Owned[final]=CineProjectStore.Hash(bytes);
    }
    // Hash/parse and cleanup stay outside the publication gate: the UI can invalidate without waiting for those reads.
    KeyValuePair<string,string>[] candidates;lock(generation.Gate)candidates=generation.Owned.ToArray();
    var owned=candidates.Select(k=>(k.Key,k.Value,Read(k.Key))).Where(k=>k.Item3 is { } r&&r.Hash==k.Value&&r.Value.Generation==generation.Id&&r.Value.Identity==identity)
     .OrderByDescending(k=>k.Item3!.Value.Capture.CapturedUtc).ToArray();
    foreach(var old in owned.Skip(Keep))
     if(DeleteOwned(old.Key,old.Value)!=DeleteOutcome.Failed)lock(generation.Gate)generation.Owned.Remove(old.Key);
   }
   finally{try{SafePath(temporary);if(File.Exists(temporary))File.Delete(temporary);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){LastDiagnostic=e.Message;}}
  });
 }
 internal Task RetireAsync(CheckpointGeneration generation)
 {
  // The only UI lock overlaps publication, never capture serialization, payload writes, flushes or recovery media copies.
  lock(generation.Gate)generation.Active=false;
  return Task.Run(()=>
  {
   SafePath(Root);if(!Directory.Exists(Root))return;
   BeforeStage?.Invoke("retire");
   // Persist retirement before best-effort pruning, so an interrupted cleanup cannot offer an accepted old binding again.
   var marker=Retired(generation.Id,identity);if(!File.Exists(marker))WriteNew(marker,JsonSerializer.SerializeToUtf8Bytes(identity));
   KeyValuePair<string,string>[] owned;lock(generation.Gate)owned=generation.Owned.ToArray();
   foreach(var pair in owned)DeleteOwned(pair.Key,pair.Value);
  });
 }
 sealed record ReadResult(Envelope Value,string Hash);
 static ReadResult ReadEnvelope(string file,Stream input)
 {
  if(input.Length>EnvelopeLimit)throw new InvalidDataException("Checkpoint envelope is too large.");
  var bytes=new byte[(int)input.Length];input.ReadExactly(bytes);var value=JsonSerializer.Deserialize<Envelope>(bytes,CineProjectStore.Options);
  if(value is null||value.Format!=Format||!Guid.TryParseExact(value.Id,"N",out _)||!Guid.TryParseExact(value.Generation,"N",out _)||value.Identity is null||!Guid.TryParseExact(value.Identity.Session,"N",out _)||value.Identity.Pid<=0||Path.GetFileName(file)!=value.Id+".checkpoint")throw new InvalidDataException("Unrecognized checkpoint metadata.");
  ValidateCapture(value.Capture);if(CineProjectStore.Hash(value.Capture.Bytes)!=value.Sha256)throw new InvalidDataException("Checkpoint bytes changed.");
  return new(value,CineProjectStore.Hash(bytes));
 }
 ReadResult? Read(string file)
 {
  try
  {
   SafePath(Root);SafePath(file);if(!string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)),Root,StringComparison.OrdinalIgnoreCase))return null;
   using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);return ReadEnvelope(file,input);
  }
  catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or NullReferenceException){LastDiagnostic=e.Message;return null;}
 }
 enum DeleteOutcome {Deleted,Missing,Changed,Failed}
 DeleteOutcome DeleteOwned(string file,string hash)
 {
  try
  {
   SafePath(Root);SafePath(file);var full=Path.GetFullPath(file);
   if(!string.Equals(Path.GetDirectoryName(full),Root,StringComparison.OrdinalIgnoreCase))return DeleteOutcome.Changed;
   var native=full.StartsWith(@"\\?\",StringComparison.Ordinal)?full:full.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+full[2..]:@"\\?\"+full;
   // GENERIC_READ | DELETE, FILE_SHARE_READ, OPEN_EXISTING, OPEN_REPARSE_POINT.
   // Keep this handle through validation and disposition: writers and replacements cannot enter the ownership gap.
   using var handle=CreateFileW(native,0x80010000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
   if(handle.IsInvalid)
   {
    var error=Marshal.GetLastWin32Error();if(error is 2 or 3)return DeleteOutcome.Missing;
    throw new IOException("Checkpoint cleanup could not open the file.",new System.ComponentModel.Win32Exception(error));
   }
   using var input=new FileStream(handle,FileAccess.Read);var read=ReadEnvelope(full,input);
   if(read.Hash!=hash)return DeleteOutcome.Changed;
   BeforeStage?.Invoke("delete-validated");SafePath(full);
   byte delete=1;if(!SetFileInformationByHandle(handle,4,ref delete,1))throw new IOException("Checkpoint cleanup could not delete the file.",new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
   return DeleteOutcome.Deleted;
  }
  catch(Exception e)when(e is InvalidDataException or JsonException or ArgumentException or NullReferenceException){LastDiagnostic=e.Message;return DeleteOutcome.Changed;}
  catch(Exception e)when(e is IOException or UnauthorizedAccessException){LastDiagnostic=e.Message;return DeleteOutcome.Failed;}
 }
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
 [DllImport("kernel32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]static extern bool SetFileInformationByHandle(SafeFileHandle file,int information,ref byte value,uint size);
 bool IsRetired(Envelope value)
 {
  var marker=Retired(value.Generation,value.Identity);
  // Even unknown/corrupt retirement records are conservatively protected and never cleaned.
  return File.Exists(marker)||Directory.Exists(marker);
 }
 internal IReadOnlyList<CheckpointSummary> Discover()
 {
  try
  {
   SafePath(Root);if(!Directory.Exists(Root))return [];
   var list=new List<CheckpointSummary>();
   foreach(var file in Directory.EnumerateFiles(Root,"*.checkpoint"))
    if(Read(file) is { } r&&alive(r.Value.Identity)==false&&!IsRetired(r.Value))
    {var e=r.Value;var p=CineProjectStore.Parse(e.Capture.Bytes);list.Add(new(file,r.Hash,e.Generation,p.Name,e.Capture.CapturedUtc,e.Capture.OriginalPath,e.Identity));}
   return list.OrderByDescending(s=>s.CapturedUtc).ToArray();
  }
  catch(Exception e)when(e is IOException or UnauthorizedAccessException){LastDiagnostic=e.Message;return [];}
 }
 Envelope RequireRecoverable(CheckpointSummary summary)
 {
  var read=Read(summary.FilePath);if(read is null||read.Hash!=summary.FileHash||read.Value.Generation!=summary.Generation||read.Value.Identity!=summary.Identity||alive(read.Value.Identity)!=false||IsRetired(read.Value))throw new InvalidOperationException("This checkpoint changed or its session is still running. Refresh Home before recovering it.");
  return read.Value;
 }
 internal void Discard(CheckpointSummary summary)
 {
  RequireRecoverable(summary);var outcome=DeleteOwned(summary.FilePath,summary.FileHash);
  if(outcome==DeleteOutcome.Failed)throw new IOException(LastDiagnostic??"The checkpoint could not be discarded.");
  if(outcome==DeleteOutcome.Changed)throw new InvalidOperationException("The checkpoint changed and was preserved. Refresh Home before discarding it.");
 }
 internal string Recover(CheckpointSummary summary)
 {
  var value=RequireRecoverable(summary);var capture=value.Capture;var project=CineProjectStore.Parse(capture.Bytes);LastRecoveryWarning=null;
  var originalFolder=capture.OriginalPath is { } original?Path.GetDirectoryName(original):null;
  if(originalFolder is not null&&Directory.Exists(originalFolder))
  {
   try{SafePath(originalFolder);if(CineProjectSession.WriteRecoveryCopy(capture.OriginalPath,project.Name,originalFolder,capture.Bytes) is { } beside)return beside;}
   catch(Exception e)when(e is IOException or UnauthorizedAccessException){LastRecoveryWarning=e.Message;}
  }
  SafePath(capture.ProjectsFolder);Directory.CreateDirectory(capture.ProjectsFolder);SafePath(capture.ProjectsFolder);
  // Recovery only: reuse Save As containment/hash contracts. Missing media never destroys the surviving document.
  try{ScreenMedia.CarryTo(project.SceneObjects,capture.MediaFolder,capture.ProjectsFolder);SprayPaint.CarryTo(project.SceneObjects,capture.MediaFolder,capture.ProjectsFolder);}
  catch(Exception e)when(e is IOException or UnauthorizedAccessException){LastRecoveryWarning="Some media could not be copied: "+e.Message;}
  return CineProjectSession.WriteRecoveryCopy(null,project.Name,capture.ProjectsFolder,capture.Bytes)??throw new IOException("A recovery copy could not be written. The checkpoint is still available.");
 }
}
