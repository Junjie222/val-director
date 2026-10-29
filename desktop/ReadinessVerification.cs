using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace ValorantMvm;
static class ReadinessVerification
{
 public static void Run(ProjectSession source,string root,Action<bool,string> check)
 {
  var directory=Path.Combine(root,"release-review");Directory.CreateDirectory(directory);
  var malformedPath=Path.Combine(directory,"Synthetic malformed.mvmproject");var original=JsonNode.Parse(JsonSerializer.Serialize(source.Document))!.AsObject();
  void Refused(byte[] data,string label){File.WriteAllBytes(malformedPath,data);var digest=ProjectSession.Hash(malformedPath);var rejected=false;try{ProjectSession.Open(malformedPath);}catch(Exception error)when(error is JsonException or InvalidDataException or DecoderFallbackException){rejected=true;}check(rejected&&ProjectSession.Hash(malformedPath)==digest,label);}
  var bad=original.DeepClone().AsObject();bad["Name"]="MARKER";var encoded=Encoding.UTF8.GetBytes(bad.ToJsonString());encoded[bad.ToJsonString().IndexOf("MARKER",StringComparison.Ordinal)]=0xff;Refused(encoded,"Invalid UTF-8 project bytes are refused without silent replacement");
  bad=original.DeepClone().AsObject();bad["Camera"]!.AsObject().Remove("Shots");Refused(Encoding.UTF8.GetBytes(bad.ToJsonString()),"Missing schema-2 shot collection cannot silently erase authoring");
  bad=original.DeepClone().AsObject();bad["Camera"]!["Shots"]![0]!["Keys"]![0]!.AsObject().Remove("Cut");Refused(Encoding.UTF8.GetBytes(bad.ToJsonString()),"Missing cut field is refused rather than assumed linear");
  Refused(Encoding.UTF8.GetBytes(original.ToJsonString()[..^3]),"Truncated project JSON is refused with original bytes intact");
  Refused(Encoding.UTF8.GetBytes("[]"),"Non-object project root is refused");
  foreach(var field in new[]{"X","TimeMs","Id"}){bad=original.DeepClone().AsObject();bad["Camera"]!["Shots"]![0]!["Keys"]![0]!.AsObject().Remove(field);Refused(Encoding.UTF8.GetBytes(bad.ToJsonString()),"Missing required camera "+field+" is refused");}
  bad=original.DeepClone().AsObject();bad["Camera"]!["Shots"]![0]!["Keys"]![1]!["TimeMs"]=0;Refused(Encoding.UTF8.GetBytes(bad.ToJsonString()),"Duplicate key time in persisted JSON is refused");
  bad=original.DeepClone().AsObject();bad["Demos"]![0]!["RelativePath"]="../outside.vrf";Refused(Encoding.UTF8.GetBytes(bad.ToJsonString()),"Persisted media traversal is refused without touching outside paths");
  var existingDirectory=Path.Combine(directory,"Existing.mvmproject");Directory.CreateDirectory(existingDirectory);File.WriteAllText(Path.Combine(existingDirectory,"keep.txt"),"Unrelated contents");var refused=false;try{ProjectSession.Create(existingDirectory);}catch(IOException){refused=true;}check(refused&&File.ReadAllText(Path.Combine(existingDirectory,"keep.txt"))=="Unrelated contents","Existing directory cannot be treated as a new manifest");
  var upper=ProjectSession.Create(Path.Combine(directory,"Upper.MVMPROJECT"));upper.Save();check(ProjectSession.Open(upper.ManifestPath).Document.ProjectId==upper.Document.ProjectId,"Windows project extension matching is case insensitive");
  var heldProject=ProjectSession.Create(Path.Combine(directory,"Held.mvmproject"));heldProject.Save();var heldHash=ProjectSession.Hash(heldProject.ManifestPath);using(var held=new FileStream(heldProject.ManifestPath,FileMode.Open,FileAccess.Read,FileShare.None)){refused=false;try{heldProject.Save();}catch(IOException){refused=true;}check(refused,"Sharing-denied save reports failure");}check(ProjectSession.Hash(heldProject.ManifestPath)==heldHash&&!Directory.GetFiles(directory,"*.tmp").Any(),"Sharing-denied save preserves prior manifest and temporary-file hygiene");
  var shot=CameraMath.CreateShot(source.Document.Demos.First(d=>d.Metadata.FileName=="harbor.vrf"),"Synthetic interpolation edge test");shot.Keys[0].TimeMs=100;shot.Keys[0].Yaw=0;shot.Keys[1].TimeMs=1100;shot.Keys[1].X=10;shot.Keys[1].Yaw=180;
  check(CameraMath.Sample(shot,0).X==0&&CameraMath.Sample(shot,600).X==5&&CameraMath.Sample(shot,600).Yaw==-90,"Before-first endpoint clamp and exact 180-degree negative tie are deterministic");
  shot.Keys[1].Cut=true;shot.Keys.Add(new(){Id=Guid.NewGuid().ToString("D"),TimeMs=2100,X=30,Yaw=-160,Fov=110});check(CameraMath.Sample(shot,1099).X==0&&CameraMath.Sample(shot,1100).X==10&&CameraMath.Sample(shot,1600).X==20&&CameraMath.Sample(shot,1600).Yaw==-170,"Interior cut resumes interpolation toward the following key");
 }
}
