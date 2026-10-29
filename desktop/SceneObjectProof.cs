using System.Text.Json;
namespace ValorantMvm;
static class SceneObjectProof
{
 internal static void Write(string path,object proof,IReadOnlyList<SceneObject>? objects,IReadOnlyList<SceneKeyTrack>? keys=null)
 {
  if(objects is not {Count:>0}&&keys is null){NativeStage.WriteAtomicFile(path,s=>JsonSerializer.Serialize(s,proof,new JsonSerializerOptions{WriteIndented=true}));return;}
  var node=JsonSerializer.SerializeToNode(proof)!.AsObject();if(keys is not null){node["SceneKeys"]=JsonSerializer.SerializeToNode(keys);node["SceneKeySampling"]="Every frame samples the scene keys at its FrameTimesMs; outside a property's keys its Composition value applies.";}
  if(objects is {Count:>0}){node["SceneObjects"]=JsonSerializer.SerializeToNode(objects);node["NativePropsManifestSha256"]=NativePropCatalog.ManifestHash;}
  NativeStage.WriteAtomicFile(path,s=>{using var writer=new Utf8JsonWriter(s,new JsonWriterOptions{Indented=true});node.WriteTo(writer);});
 }
}
