using System.Text.Json.Serialization;
namespace ValorantMvm;
public sealed class SceneReference
{
 [JsonRequired] public string Name {get;set;}="";
 [JsonRequired] public string Sha256 {get;set;}="";
 [JsonRequired] public string RelativePath {get;set;}="";
 [JsonRequired] public double UnitScale {get;set;}=100;
 public string Format {get;set;}="glTF 2 binary static scene";
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? ScopeNote {get;set;}
}
public sealed partial class ProjectSession
{
 void ValidateSceneReference()
 {
  var scene=Document.Scene??throw new InvalidDataException("No imported scene.");
  if(string.IsNullOrWhiteSpace(scene.Name)||scene.Name.Length>256||scene.Sha256 is null||scene.Sha256.Length!=64||scene.Sha256.Any(c=>!"0123456789abcdef".Contains(c))||!double.IsFinite(scene.UnitScale)||scene.UnitScale<=0||scene.UnitScale>10000)throw new InvalidDataException("Invalid scene reference.");
  if(scene.ScopeNote is { } note&&(note.Length>512||note.Any(char.IsControl)))throw new InvalidDataException("Invalid scene scope note.");
  var resolved=ResolveScene();var expected=Path.GetFullPath(Path.Combine(Root,"scenes",scene.Sha256+".glb"));if(!string.Equals(resolved,expected,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Scene identity/path mismatch.");
 }
 public string ResolveScene()
 {
  EnsurePlainProject();var relative=Document.Scene?.RelativePath??throw new InvalidDataException("No imported scene.");
  if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative))throw new InvalidDataException("Scene path must be relative.");var full=Path.GetFullPath(Path.Combine(Root,relative));
  if(!full.StartsWith(Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!full.EndsWith(".glb",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Scene path escapes the project or has unsupported format.");
  if(File.Exists(full)&&(File.GetAttributes(full)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked scene files are refused.");
  for(var directory=Path.GetDirectoryName(full);directory is not null&&directory.StartsWith(Root,StringComparison.OrdinalIgnoreCase);directory=Path.GetDirectoryName(directory))if(Directory.Exists(directory)&&(File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked scene directories are refused.");return full;
 }
 public async Task ImportSceneAsync(string source,double scale)
 {
  var inspected=await Task.Run(()=>GltfScene.Load(source,scale));var hash=await Task.Run(()=>Hash(source));var size=new FileInfo(source).Length;using var writerLock=AcquireWriterLock();VerifyExpected();
  var old=Document.Scene;var next=new SceneReference{Name=Path.GetFileNameWithoutExtension(source),Sha256=hash,RelativePath=Path.Combine("scenes",hash+".glb"),UnitScale=scale,ScopeNote=string.IsNullOrEmpty(inspected.ScopeNote)?null:inspected.ScopeNote};
  Document.Scene=next;string destination;try{ValidateSceneReference();destination=ResolveScene();}finally{Document.Scene=old;}
  Directory.CreateDirectory(Path.GetDirectoryName(destination)!);var temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp.glb";
  try
  {if(!File.Exists(destination)){await using(var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true))await using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))await input.CopyToAsync(output);if(new FileInfo(temporary).Length!=size||Hash(temporary)!=hash)throw new InvalidDataException("Scene changed during import; original preserved.");await Task.Run(()=>GltfScene.Load(temporary,scale));File.Move(temporary,destination);}else{if(Hash(destination)!=hash)throw new InvalidDataException("Existing scene copy does not match its hash.");await Task.Run(()=>GltfScene.Load(destination,scale));}}
  finally{if(File.Exists(temporary))File.Delete(temporary);}
  Document.Scene=next;Dirty=true;
 }
 public GltfScene LoadImportedScene()
 {
  ValidateSceneReference();return LoadSceneSnapshot(ResolveScene(),Document.Scene!.Sha256,Document.Scene.UnitScale,Document.Scene.Name);
 }
 public Task<GltfScene> LoadImportedSceneAsync(CancellationToken cancellation=default)
 {
  cancellation.ThrowIfCancellationRequested();ValidateSceneReference();var path=ResolveScene();var reference=Document.Scene!;var hash=reference.Sha256;var scale=reference.UnitScale;var name=reference.Name;
  return Task.Run(()=>{cancellation.ThrowIfCancellationRequested();var scene=LoadSceneSnapshot(path,hash,scale,name);cancellation.ThrowIfCancellationRequested();return scene;},cancellation);
 }
 static GltfScene LoadSceneSnapshot(string path,string hash,double scale,string name)
 {if(!File.Exists(path))throw new FileNotFoundException("Imported scene copy is missing. Reimport the original GLB.",path);if(Hash(path)!=hash)throw new InvalidDataException("Imported scene copy changed; original identity is preserved. Reimport or restore it.");return GltfScene.Load(path,scale,name);}
}
