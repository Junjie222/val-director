using System.Text.Json;
using System.Text.Json.Nodes;
namespace ValorantMvm;

// CPU/WPF bitmap decoder preflight only. Does not open a scene, window, renderer or replay.
static class SourceNormalSupplementVerification
{
 internal static void Run(string repositoryRoot,string output)
 {
  repositoryRoot=Path.GetFullPath(repositoryRoot);output=Path.GetFullPath(output);if(Directory.Exists(output)||File.Exists(output))throw new IOException("Verification output must be new.");Directory.CreateDirectory(output);
  var baseFolder=Path.Combine(repositoryRoot,".local/preview/app/packs/haven-20261023/maps/Triad");
  var supplement=Path.Combine(repositoryRoot,".local/material-assets-20261101/haven-normal-supplement/supplemental-normal-bindings.json");
  using var original=JsonDocument.Parse(File.ReadAllText(Path.Combine(baseFolder,"map-manifest.json")));var normal=original.RootElement.GetProperty("layers").GetProperty("normals");
  var baselineFile=Path.Combine(baseFolder,normal.GetProperty("file").GetString()!);var checks=new List<string>();
  void Check(bool condition,string message){if(!condition)throw new InvalidDataException(message);checks.Add(message);}
  MapPack Map(string? extra=null,string? extraHash=null,int count=134)
  {
   var layers=new Dictionary<string,object>{["normals"]=new{file=Path.GetRelativePath(repositoryRoot,baselineFile),sha256=normal.GetProperty("sha256").GetString(),count=9}};
   if(extra is not null)layers["normals_supplement"]=new{file=Path.GetRelativePath(repositoryRoot,extra),sha256=extraHash??ProjectSession.Hash(extra),count};
   return new MapPack{Codename="Triad",Name="Haven normal preflight",BuiltIn=false,Placeholder=false,Root=repositoryRoot,ScenePath=Path.Combine(baseFolder,"scene.glb"),SceneSha256=HavenVegetationCatalog.SceneSha256,Layers=JsonSerializer.SerializeToElement(layers)};
  }
  void Refuses(Action action,string message){try{action();}catch(InvalidDataException){checks.Add(message);return;}throw new InvalidDataException("Expected refusal: "+message);}
  var baseline=SourceNormalBindings.Load(Map());Check(baseline.Count==9,"Original Haven layer retains nine normal bindings.");
  var combined=SourceNormalBindings.Load(Map(supplement));Check(combined.Count==143,"Original nine plus 134 supplemental bindings decode successfully.");
  Check(baseline.All(b=>combined.Any(c=>c.Material==b.Material&&c.NormalSha256==b.NormalSha256&&c.Bgra.AsSpan().SequenceEqual(b.Bgra))),"Original binding bytes remain unchanged.");
  Refuses(()=>SourceNormalBindings.Load(Map(supplement,new string('0',64))),"Changed supplement manifest hash is refused.");
  var tamperFolder=Path.Combine(output,"tampered-dependency");Directory.CreateDirectory(tamperFolder);var root=JsonNode.Parse(File.ReadAllText(supplement))!.AsObject();var first=root["Bindings"]!.AsArray()[0]!.DeepClone();root["Bindings"]=new JsonArray(first);
  var sourceFolder=Path.GetDirectoryName(supplement)!;
  void Copy(string file)=>File.Copy(Path.Combine(sourceFolder,file),Path.Combine(tamperFolder,file),true);
  Copy(first["MaterialFile"]!.GetValue<string>());Copy(first["NormalFile"]!.GetValue<string>());foreach(var entry in first["IntensityChain"]!.AsArray())Copy(entry!["File"]!.GetValue<string>());
  File.AppendAllText(Path.Combine(tamperFolder,first["IntensityChain"]!.AsArray()[0]!["File"]!.GetValue<string>()),"\n");
  var tamperManifest=Path.Combine(tamperFolder,"manifest.json");File.WriteAllText(tamperManifest,root.ToJsonString());
  Refuses(()=>SourceNormalBindings.Load(Map(tamperManifest,count:1)),"Changed raw child dependency hash is refused.");
  File.WriteAllText(Path.Combine(output,"checks.json"),JsonSerializer.Serialize(new{Checks=checks,OriginalCount=baseline.Count,CombinedCount=combined.Count,SupplementManifestSha256=ProjectSession.Hash(supplement),NoGpu=true},new JsonSerializerOptions{WriteIndented=true}));
 }
}
