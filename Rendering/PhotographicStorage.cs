using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ValorantMvm;

// Work directories belong to this component, never to the installation or the user's output folder.
sealed class PhotographicStorage : IDisposable
{
 const string Schema="mvm-photographic-job-1";
 internal const string MarkerName=".mvm-photographic-job.json";
 const string LeaseName=".mvm-photographic-active.lock";
 static readonly Lazy<PhotographicStorage> shared=new(()=>new());
 internal static PhotographicStorage Shared=>shared.Value;
 internal static string Root=>ResolveRoot();
 internal static string ResolveRoot(Func<string,string?>? environment=null,string? localApplicationData=null)
 {
  var configured=(environment??Environment.GetEnvironmentVariable)("MVM_PHOTOGRAPHIC_WORK");
  var path=string.IsNullOrWhiteSpace(configured)?Path.Combine(localApplicationData??Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VALORANT Movie Maker","photographic-work"):configured;
  if(!Path.IsPathFullyQualified(path))throw new ArgumentException("The photographic work folder must be an absolute path.");
  return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
 }
 readonly string root,owner,session;
 FileStream? sessionLease;
 bool disposed;
 internal PhotographicStorage(string? root=null,string? owner=null,string? session=null)
 {
  this.root=root is null?Root:ResolveRoot(_=>root);this.owner=owner??("VALORANT Movie Maker/"+Environment.UserDomainName+"/"+Environment.UserName);this.session=session??Guid.NewGuid().ToString("N");
  if(string.IsNullOrWhiteSpace(this.owner)||string.IsNullOrWhiteSpace(this.session))throw new ArgumentException("A storage owner and session are required.");
  EnsureSafeRoot();Directory.CreateDirectory(this.root);EnsureSafeRoot();
  EnsureNoLinks(SessionPath(this.session));sessionLease=new FileStream(SessionPath(this.session),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
 }
 internal sealed record JobInfo(string Directory,string State,string? Owner,string? Session,bool Owned,bool Active,string? Error);
 internal sealed record CleanupResult(int Deleted,int Skipped,IReadOnlyList<string> Errors);
 internal sealed record Marker(string Schema,string Id,string Owner,string Session,string State,DateTimeOffset CreatedUtc,string? Receipt);
 string SessionPath(string value)=>Path.Combine(root,".mvm-photographic-session-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))+".lock");
 static bool IsLink(string path)=>(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;
 static void EnsureNoLinks(string path)
 {
  for(string? at=Path.GetFullPath(path);at is not null;at=Path.GetDirectoryName(at))
   if((Directory.Exists(at)||File.Exists(at))&&IsLink(at))throw new IOException("Photographic storage refuses redirected files or folders: "+at);
 }
 void EnsureSafeRoot()
 {
  if(string.Equals(root,Path.GetPathRoot(root),StringComparison.OrdinalIgnoreCase))throw new IOException("A drive root cannot be photographic storage.");
  EnsureNoLinks(root);
 }
 static void EnsureSafeTree(string path)
 {
  EnsureNoLinks(path);
  foreach(var entry in Directory.EnumerateFileSystemEntries(path))
  {
   if(IsLink(entry))throw new IOException("Photographic work contains a redirected file or folder: "+entry);
   if(Directory.Exists(entry))EnsureSafeTree(entry);
  }
 }
 static void DeleteTree(string path)
 {
  // Do not ask the filesystem to recursively follow a tree. Recheck each entry before removal.
  EnsureNoLinks(path);
  foreach(var entry in Directory.EnumerateFileSystemEntries(path))
  {
   EnsureNoLinks(entry);
   if(Directory.Exists(entry))DeleteTree(entry);else File.Delete(entry);
  }
  EnsureNoLinks(path);Directory.Delete(path,false);
 }
 void WriteMarker(string directory,Marker marker)
 {
  EnsureNoLinks(directory);var target=Path.Combine(directory,MarkerName);EnsureNoLinks(target);
  var temporary=Path.Combine(directory,".marker-"+Guid.NewGuid().ToString("N")+".tmp");
  File.WriteAllText(temporary,JsonSerializer.Serialize(marker));File.Move(temporary,target,true);
 }
 Marker? ReadMarker(string directory)
 {
  if(Path.GetDirectoryName(directory)!=root||!Regex.IsMatch(Path.GetFileName(directory),@"^\d{8}-\d{6}-\d{3}-[a-f0-9]{32}$",RegexOptions.CultureInvariant))return null;
  EnsureNoLinks(directory);var path=Path.Combine(directory,MarkerName);EnsureNoLinks(path);
  if(!File.Exists(path))return null;
  var marker=JsonSerializer.Deserialize<Marker>(File.ReadAllText(path));
  return marker is not null&&marker.Schema==Schema&&marker.Id==Path.GetFileName(directory)&&!string.IsNullOrWhiteSpace(marker.Owner)&&!string.IsNullOrWhiteSpace(marker.Session)&&marker.CreatedUtc!=default&&marker.State is "active" or "completed" or "failed" or "cancelled"?marker:null;
 }
 static FileStream OpenLease(string path)
 {
  EnsureNoLinks(path);return new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
 }
 bool SessionActive(string value)
 {
  if(value==session)return false;
  var path=SessionPath(value);if(!File.Exists(path))return true; // Missing session provenance is unknown, not stale.
  try{using var lease=OpenLease(path);return false;}catch(IOException){return true;}catch(UnauthorizedAccessException){return true;}
 }
 static string? ValidateReceipt(string receipt)
 {
  using var json=JsonDocument.Parse(File.ReadAllBytes(receipt));
  if(json.RootElement.ValueKind!=JsonValueKind.Object||!json.RootElement.TryGetProperty("complete",out var complete)||complete.ValueKind!=JsonValueKind.True)throw new InvalidDataException("Only a completed photographic receipt can complete a work job.");
  if(!json.RootElement.TryGetProperty("output",out var output))return null;
  if(output.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(output.GetString()))throw new InvalidDataException("The photographic receipt output path is invalid.");
  return output.GetString();
 }
 static bool ContainsPath(string directory,string path)
 {
  path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
  return path.Equals(directory,StringComparison.OrdinalIgnoreCase)||path.StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
 }
 internal static void ValidateOutputFolder(string folder,string? workRoot=null)
 {
  folder=Path.GetFullPath(folder);workRoot=ResolveRoot(_=>workRoot??Root);
  if(ContainsPath(workRoot,folder))throw new IOException("Choose a final render folder outside photographic working storage.");
  for(string? at=folder;at is not null;at=Path.GetDirectoryName(at))
   if(File.Exists(Path.Combine(at,MarkerName)))throw new IOException("Choose a final render folder outside retained photographic work.");
 }
 static void PreserveFinalArtifacts(string directory)
 {
  foreach(var entry in Directory.EnumerateFileSystemEntries(directory))
  {
   EnsureNoLinks(entry);
   if(Directory.Exists(entry)){PreserveFinalArtifacts(entry);continue;}
   // A report exists from render start, so another render's active and finished output is protected.
   if(entry.EndsWith(".render.json",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("This work folder contains another render's report; preserve it.");
   if(!entry.EndsWith(".photographic.json",StringComparison.OrdinalIgnoreCase))continue;
   if(new FileInfo(entry).Length>1024*1024)throw new InvalidDataException("This work folder contains an unrecognized photographic receipt; preserve it.");
   using var document=JsonDocument.Parse(File.ReadAllBytes(entry));
   if(document.RootElement.ValueKind!=JsonValueKind.Object||!document.RootElement.TryGetProperty("schema",out var schema)||schema.ValueKind!=JsonValueKind.String||schema.GetString()!="mvm-photographic-render-1")
    throw new InvalidDataException("This work folder contains a final or unrecognized photographic receipt; preserve it.");
  }
 }
 static void ValidateCleanupReceipt(string directory,string receipt)
 {
  if(!Path.IsPathFullyQualified(receipt)||ContainsPath(directory,receipt))throw new InvalidDataException("A final photographic receipt is inside the selected work job; preserve it.");
  EnsureNoLinks(receipt);var output=ValidateReceipt(receipt);
  if(output is null)return;
  if(!Path.IsPathFullyQualified(output)||ContainsPath(directory,output))throw new InvalidDataException("A final photographic output is inside the selected work job; preserve it.");
  EnsureNoLinks(output);
 }
 internal Job CreateJob()
 {
  ObjectDisposedException.ThrowIf(disposed,this);EnsureSafeRoot();
  var id=DateTime.Now.ToString("yyyyMMdd-HHmmss-fff",CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N");var directory=Path.Combine(root,id);
  Directory.CreateDirectory(directory);EnsureNoLinks(directory);var lease=new FileStream(Path.Combine(directory,LeaseName),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
  var marker=new Marker(Schema,id,owner,session,"active",DateTimeOffset.UtcNow,null);
  try{WriteMarker(directory,marker);return new Job(this,directory,marker,lease);}catch{lease.Dispose();throw;}
 }
 internal IReadOnlyList<JobInfo> ListJobs()
 {
  ObjectDisposedException.ThrowIf(disposed,this);EnsureSafeRoot();var result=new List<JobInfo>();
  foreach(var directory in Directory.EnumerateDirectories(root))
  {
   try
   {
    var marker=ReadMarker(directory);if(marker is null){result.Add(new(directory,"unknown",null,null,false,false,null));continue;}
    var active=SessionActive(marker.Session);
    try{using var lease=OpenLease(Path.Combine(directory,LeaseName));}catch(IOException){active=true;}
    result.Add(new(directory,marker.State,marker.Owner,marker.Session,marker.Owner==owner,active,null));
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException){result.Add(new(directory,"unknown",null,null,false,false,error.Message));}
  }
  return result;
 }
 internal CleanupResult CleanupCompleted(IEnumerable<string> directories)
 {
  ObjectDisposedException.ThrowIf(disposed,this);var deleted=0;var skipped=0;var errors=new List<string>();EnsureSafeRoot();
  foreach(var selection in directories.Distinct(StringComparer.OrdinalIgnoreCase))
  {
   try
   {
    var directory=Path.TrimEndingDirectorySeparator(Path.GetFullPath(selection));var marker=ReadMarker(directory);
    if(marker is null||marker.Owner!=owner||marker.State!="completed"||marker.Receipt is null||SessionActive(marker.Session)){skipped++;continue;}
    EnsureSafeTree(directory);ValidateCleanupReceipt(directory,marker.Receipt);PreserveFinalArtifacts(directory);
    // Claim the job before deleting anything. A live renderer keeps this lease open exclusively.
    using(var lease=OpenLease(Path.Combine(directory,LeaseName)))
    {
     var current=ReadMarker(directory);if(current!=marker){skipped++;continue;}
     // Removing the lock itself while open is disallowed on Windows; remove other entries under the claim.
     foreach(var entry in Directory.EnumerateFileSystemEntries(directory).Where(p=>Path.GetFileName(p)!=LeaseName))
     {
      EnsureNoLinks(entry);if(Directory.Exists(entry))DeleteTree(entry);else File.Delete(entry);
     }
    }
    EnsureNoLinks(directory);File.Delete(Path.Combine(directory,LeaseName));Directory.Delete(directory,false);deleted++;
   }
   catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException){skipped++;errors.Add(selection+": "+error.Message);}
  }
  return new(deleted,skipped,errors);
 }
 internal sealed class Job : IDisposable
 {
  readonly PhotographicStorage storage;Marker marker;FileStream? lease;
  internal string Directory{get;}
  // The exporter requires a new directory. Ownership and leases live one level above its output.
  internal string SceneDirectory=>Path.Combine(Directory,"scene");
  internal Job(PhotographicStorage storage,string directory,Marker marker,FileStream lease){this.storage=storage;Directory=directory;this.marker=marker;this.lease=lease;}
  void Finish(string state,string? receipt=null)
  {
   ObjectDisposedException.ThrowIf(lease is null,this);if(marker.State!="active")throw new InvalidOperationException("The photographic work job already ended.");
   var next=marker with{State=state,Receipt=receipt};storage.WriteMarker(Directory,next);marker=next;
  }
  internal void Complete(string receipt){receipt=Path.GetFullPath(receipt);ValidateReceipt(receipt);Finish("completed",receipt);}
  internal void Fail()=>Finish("failed");
  internal void Cancel()=>Finish("cancelled");
  public void Dispose()
  {
   if(lease is null)return;
   try{if(marker.State=="active")Finish("failed");}catch(IOException){}catch(UnauthorizedAccessException){}finally{lease.Dispose();lease=null;}
  }
 }
 public void Dispose(){if(disposed)return;disposed=true;sessionLease?.Dispose();sessionLease=null;}
}
