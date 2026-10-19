using System.Text.Json;
using System.Text.Json.Nodes;
namespace ValorantMvm;
static class CompositionState
{
 static readonly string[] Names=typeof(CompositionSettings).GetProperties().Where(p=>p.CanWrite).Select(p=>p.Name).ToArray();
 internal static CompositionSettings? Read(JsonElement? json)
 {
  if(json is not {ValueKind:JsonValueKind.Object} value||!value.EnumerateObject().Any(p=>Names.Contains(p.Name,StringComparer.OrdinalIgnoreCase)))return null;
  var result=JsonSerializer.Deserialize<CompositionSettings>(value.GetRawText(),new JsonSerializerOptions{PropertyNameCaseInsensitive=true});result?.Validate();return result;
 }
 internal static JsonElement Merge(JsonElement? original,CompositionSettings settings)
 {
  settings.Validate();var node=original is {ValueKind:JsonValueKind.Object} prior?JsonNode.Parse(prior.GetRawText())!.AsObject():new JsonObject();
  foreach(var name in node.Select(p=>p.Key).Where(k=>Names.Contains(k,StringComparer.OrdinalIgnoreCase)).ToArray())node.Remove(name);
  var values=JsonSerializer.SerializeToNode(settings)!.AsObject();foreach(var p in values)if(Names.Contains(p.Key))node[p.Key]=p.Value?.DeepClone();
  return JsonSerializer.SerializeToElement(node);
 }
}
