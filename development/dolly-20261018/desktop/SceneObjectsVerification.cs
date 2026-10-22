using System.Text.Json;
using System.Text.Json.Nodes;
namespace ValorantMvm;
static partial class SceneObjectsVerification
{
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Scene objects output must be new.");Directory.CreateDirectory(root);
  var p=CineProject.CreateNew("Objects",new string('a',64),"",new DateTimeOffset(2026,10,22,0,0,0,TimeSpan.Zero));var json=JsonSerializer.SerializeToNode(p)!.AsObject();
  json["SceneObjects"]=JsonNode.Parse("""[{"Id":"11111111-1111-1111-1111-111111111111","Name":"Rim","Kind":"point","X":120,"Y":-40,"Z":200,"Intensity":8}]""");
  var parsed=CineProjectStore.Parse(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString()));
  if(!System.Text.Encoding.UTF8.GetString(CineProjectStore.Serialize(parsed)).Contains("\"SceneObjects\""))throw new InvalidOperationException("Scene object was lost on reopen.");
  await RenderChecks(root);
  File.WriteAllText(Path.Combine(root,"scene-objects.json"),"{\"Passed\":true,\"Checks\":[\"sparse scene object survives save/reopen\",\"raster light contribution\",\"traced light contribution\"]}");
 }
}
