using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace ValorantMvm;

public sealed class DemoMetadata
{
 [JsonPropertyName("file_name")] public string FileName {get;set;}="";
 [JsonPropertyName("size_bytes")] public long SizeBytes {get;set;}
 [JsonPropertyName("source_sha256")] public string Sha256 {get;set;}="";
 [JsonPropertyName("duration_ms")] public long DurationMs {get;set;}
 [JsonPropertyName("branch")] public string Branch {get;set;}="";
 [JsonPropertyName("replay_version")] public string ReplayVersion {get;set;}="";
 [JsonPropertyName("metadata_status")] public string MetadataStatus {get;set;}="";
 [JsonPropertyName("offline_parser_known_layout")] public bool ParserKnown {get;set;}
 public string DurationLabel => $"{DurationMs/60000}:{(DurationMs/1000)%60:00}.{DurationMs%1000:000}";
 public string BuildLabel => Branch.Replace("++Ares-Core+release-","");
 public string SupportLabel => ParserKnown ? "Offline format known" : "Offline parser unavailable";
}
public sealed class DemoEntry
{
 public string Id {get;set;}="";
 public string RelativePath {get;set;}="";
 public DemoMetadata Metadata {get;set;}=new();
 public string DisplayName => Metadata.FileName;
 public string DurationLabel => Metadata.DurationLabel;
 public string BuildLabel => Metadata.BuildLabel;
 public string SupportLabel => Metadata.SupportLabel;
}
public sealed class ProjectDocument
{
 public int SchemaVersion {get;set;}=2;
 public string ProjectId {get;set;}=Guid.NewGuid().ToString("D");
 public string Name {get;set;}="Untitled film";
 public DateTimeOffset CreatedUtc {get;set;}=DateTimeOffset.UtcNow;
 public List<DemoEntry> Demos {get;set;}=[];
 public string? SelectedDemoId {get;set;}
 public CameraAuthoring Camera {get;set;}=new();
 public SceneReference? Scene {get;set;}
 [JsonExtensionData] public Dictionary<string,JsonElement>? Extra {get;set;}
}

public sealed partial class ProjectSession
{
 static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};
 public string ManifestPath {get;}
 public string Root => Path.GetDirectoryName(ManifestPath)!;
 public ProjectDocument Document {get;}
 string? expectedHash;
 byte[]? migrationBytes;
 readonly List<CameraAuthoring> undo=[];
 readonly List<CameraAuthoring> redo=[];
 public bool CanUndoCamera=>undo.Count>0;
 public bool CanRedoCamera=>redo.Count>0;
 public bool Dirty {get;private set;}
 public static string Hash(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();}
 ProjectSession(string path,ProjectDocument document,string? fingerprint)
 {ManifestPath=Path.GetFullPath(path);Document=document;expectedHash=fingerprint;}
 public static ProjectSession Create(string path)
 {
  path=ProjectFilePath(path);
  if(!string.Equals(Path.GetExtension(path),".mvmproject",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Choose a .mvmproject file.");
  if(File.Exists(path)||Directory.Exists(path))throw new IOException("A file or directory already exists here. Open it or choose a new project name.");
  var session=new ProjectSession(path,new(){Name=Path.GetFileNameWithoutExtension(path)},null);
  session.Dirty=true;return session;
 }
 public static ProjectSession Open(string path)
 {
  path=ProjectFilePath(path);
  try{return OpenCore(path);}
  catch(Exception error)when(error is JsonException or System.Text.DecoderFallbackException)
  {throw new InvalidDataException("Project metadata is unreadable. Open a valid .mvmproject or restore a backup; replay and scene copies were not modified.",error);}
 }
 static string ProjectFilePath(string path)
 {
  if(string.IsNullOrWhiteSpace(path)||path.Any(c=>char.IsControl(c)||"<>\"|?*".Contains(c)))throw new InvalidDataException("Choose a valid local project file path.");
  try{return Path.GetFullPath(path);}catch(Exception error)when(error is ArgumentException or NotSupportedException or PathTooLongException){throw new InvalidDataException("Choose a valid local project file path.",error);}
 }
 static ProjectSession OpenCore(string path)
 {
  byte[] bytes;using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){if(input.Length>4*1024*1024)throw new InvalidDataException("Project metadata is too large.");bytes=new byte[(int)input.Length];input.ReadExactly(bytes);}var text=new System.Text.UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
  using(var envelope=JsonDocument.Parse(text))
  {var node=envelope.RootElement;if(node.ValueKind!=JsonValueKind.Object||!node.TryGetProperty("SchemaVersion",out var schema)||!schema.TryGetInt32(out var value)||(value!=1&&value!=2)||!node.TryGetProperty("ProjectId",out _)||!node.TryGetProperty("Name",out _)||!node.TryGetProperty("Demos",out _)||(value==2&&!node.TryGetProperty("Camera",out _)))throw new InvalidDataException("Missing or unsupported project envelope.");}
  var document=JsonSerializer.Deserialize<ProjectDocument>(text)??throw new InvalidDataException("Empty project.");
  if(!Guid.TryParse(document.ProjectId,out _)||document.Demos is null||document.Demos.Count>10000||string.IsNullOrWhiteSpace(document.Name)||document.Name.Length>256)
   throw new InvalidDataException("Unsupported or invalid project format.");
  var session=new ProjectSession(path,document,Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
  var ids=new HashSet<string>(StringComparer.Ordinal);
  foreach(var demo in document.Demos){if(demo is null||demo.Metadata is null)throw new InvalidDataException("Invalid demo record.");ValidateMetadata(demo.Metadata);var resolved=session.ResolveMedia(demo.RelativePath);if(demo.Id!=demo.Metadata.Sha256||!ids.Add(demo.Id)||!string.Equals(resolved,session.ResolveMedia(Path.Combine("media",demo.Id+".vrf")),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Duplicate or invalid demo identity/path.");}
  if(document.SelectedDemoId is not null&&!ids.Contains(document.SelectedDemoId))throw new InvalidDataException("Selected demo is absent from this project.");
  CameraMath.Validate(document.Camera,document.Demos);
  if(document.Scene is not null)session.ValidateSceneReference();
  if(document.SchemaVersion==1){document.SchemaVersion=2;session.migrationBytes=bytes;session.Dirty=true;}
  return session;
 }
 public string ResolveMedia(string relative)
 {
  EnsurePlainProject();
  if(Path.IsPathRooted(relative)||string.IsNullOrWhiteSpace(relative))throw new InvalidDataException("Media path must stay in this project.");
  var full=Path.GetFullPath(Path.Combine(Root,relative));
  if(!full.StartsWith(Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Media path escapes the project.");
  if(!full.EndsWith(".vrf",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Expected replay media.");
  if(File.Exists(full)&&(File.GetAttributes(full)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked media files are not supported.");
  for(var directory=Path.GetDirectoryName(full);directory is not null&&directory.StartsWith(Root,StringComparison.OrdinalIgnoreCase);directory=Path.GetDirectoryName(directory))
   if(Directory.Exists(directory)&&(File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked media directories are not supported.");
  return full;
 }
 static void ValidateMetadata(DemoMetadata metadata)
 {
  if(metadata.MetadataStatus!="readable"||metadata.DurationMs<0||metadata.SizeBytes<=0||metadata.Sha256 is null||metadata.Sha256.Length!=64||metadata.Sha256.Any(c=>!"0123456789abcdef".Contains(c))||string.IsNullOrWhiteSpace(metadata.Branch)||string.IsNullOrWhiteSpace(metadata.FileName)||Path.GetFileName(metadata.FileName)!=metadata.FileName)
   throw new InvalidDataException("Replay metadata is incomplete or invalid.");
 }
 public async Task<DemoEntry> ImportAsync(string source,DemoMetadata metadata)
 {
  ValidateMetadata(metadata);
  using var writerLock=AcquireWriterLock();VerifyExpected();
  var duplicate=Document.Demos.FirstOrDefault(d=>d.Id==metadata.Sha256);
  var destination=ResolveMedia(Path.Combine("media",metadata.Sha256+".vrf"));
  Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
  var temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
  try
  {
   if(!File.Exists(destination))
   {
    await using(var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true))
    await using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
     await input.CopyToAsync(output);
    if(new FileInfo(temporary).Length!=metadata.SizeBytes||Hash(temporary)!=metadata.Sha256)throw new InvalidDataException("Replay changed while importing; original file was preserved.");
    File.Move(temporary,destination);
   }
   else if(Hash(destination)!=metadata.Sha256)throw new InvalidDataException("Existing project media does not match its hash.");
  }
  finally {if(File.Exists(temporary))File.Delete(temporary);}
  if(duplicate is not null){Select(duplicate.Id);return duplicate;}
  var entry=new DemoEntry{Id=metadata.Sha256,RelativePath=Path.GetRelativePath(Root,destination),Metadata=metadata};
  Document.Demos.Add(entry);Document.SelectedDemoId=entry.Id;Dirty=true;return entry;
 }
 public bool MediaPresent(DemoEntry demo)=>File.Exists(ResolveMedia(demo.RelativePath));
 public void Select(string? id){if(Document.SelectedDemoId!=id){Document.SelectedDemoId=id;Dirty=true;}}
 public void EditCamera(Action<CameraAuthoring> action)
 {
  var next=Document.Camera.Copy();action(next);CameraMath.Validate(next,Document.Demos);
  if(JsonSerializer.Serialize(next)==JsonSerializer.Serialize(Document.Camera))return;
  undo.Add(Document.Camera.Copy());if(undo.Count>100)undo.RemoveAt(0);redo.Clear();Document.Camera=next.Copy();Dirty=true;
 }
 public void UndoCamera(){if(!CanUndoCamera)return;redo.Add(Document.Camera.Copy());Document.Camera=undo[^1];undo.RemoveAt(undo.Count-1);Dirty=true;}
 public void RedoCamera(){if(!CanRedoCamera)return;undo.Add(Document.Camera.Copy());Document.Camera=redo[^1];redo.RemoveAt(redo.Count-1);Dirty=true;}
 public void SelectShot(string? id){if(id is not null&&!Document.Camera.Shots.Any(s=>s.Id==id))throw new InvalidDataException("Unknown shot.");if(Document.Camera.SelectedShotId!=id){Document.Camera.SelectedShotId=id;Dirty=true;}}
 void EnsurePlainProject()
 {
  for(string? directory=Root;directory is not null;directory=Path.GetDirectoryName(directory))if(Directory.Exists(directory)&&(File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked project directories are not supported.");
  foreach(var file in new[]{ManifestPath,ManifestPath+".lock"})if(File.Exists(file)&&(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked project files are not supported.");
 }
 FileStream AcquireWriterLock(){EnsurePlainProject();if(expectedHash is not null&&!Directory.Exists(Root))throw new DirectoryNotFoundException("Project folder was moved or removed. Open the project from its current folder; the old location cannot be recreated silently.");Directory.CreateDirectory(Root);return new FileStream(ManifestPath+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
 void VerifyExpected()
 {
  if(File.Exists(ManifestPath)){if(expectedHash is null||Hash(ManifestPath)!=expectedHash)throw new IOException("Project changed on disk. Reopen it to preserve external changes.");}
  else if(expectedHash is not null)throw new IOException("Project file was removed; saving cannot recreate it silently.");
 }
 public void Save()
 {
  try{SaveCore();}
  catch(IOException error)when(Dirty)
  {
   var recovery=PreserveUnsavedRecovery();
   throw new IOException(error.Message+(recovery is null?" Unsaved changes remain in this window; keep it open while restoring the project folder or write access.":" Unsaved work was preserved in a recovery project: "+recovery+". Open that recovery file to continue."),error);
  }
 }
 string? PreserveUnsavedRecovery()
 {
  if(!Directory.Exists(Root))return null;string? temporary=null;
  try
  {
   EnsurePlainProject();CameraMath.Validate(Document.Camera,Document.Demos);if(Document.Scene is not null)ValidateSceneReference();var bytes=JsonSerializer.SerializeToUtf8Bytes(Document,JsonOptions);if(bytes.Length>4*1024*1024)return null;
   var name=Path.GetFileNameWithoutExtension(ManifestPath);if(name.Length>80)name=name[..80];var destination=Path.Combine(Root,name+".unsaved-recovery."+Guid.NewGuid().ToString("N")+".mvmproject");temporary=destination+".tmp";
   using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(bytes);output.Flush(true);}File.Move(temporary,destination);temporary=null;return destination;
  }
  catch(Exception error)when(error is not OutOfMemoryException){return null;}
  finally{if(temporary is not null&&File.Exists(temporary)){try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}}}
 }
 void SaveCore()
 {
  if(Document.Scene is not null)ValidateSceneReference();
  CameraMath.Validate(Document.Camera,Document.Demos);using var writerLock=AcquireWriterLock();VerifyExpected();
  if(migrationBytes is not null)
  {var backup=ManifestPath+".v1-backup."+expectedHash![..12];if(File.Exists(backup)){if(Hash(backup)!=expectedHash)throw new IOException("Migration backup conflicts with an existing file.");}else{using var backupFile=new FileStream(backup,FileMode.CreateNew,FileAccess.Write,FileShare.None);backupFile.Write(migrationBytes);backupFile.Flush(true);}}
  var temporary=Path.Combine(Root,"."+Path.GetFileName(ManifestPath)+"."+Guid.NewGuid().ToString("N")+".tmp");
  try
  {using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(output,Document,JsonOptions);output.Flush(true);}if(new FileInfo(temporary).Length>4*1024*1024)throw new InvalidDataException("Project exceeds the 4 MiB loading limit. Prior file preserved; reduce authoring data before saving.");VerifyExpected();File.Move(temporary,ManifestPath,expectedHash is not null);expectedHash=Hash(ManifestPath);migrationBytes=null;Dirty=false;}
  finally{if(File.Exists(temporary))File.Delete(temporary);}
 }
}
