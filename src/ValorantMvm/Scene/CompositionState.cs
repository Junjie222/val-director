using System.Text.Json;
using System.Text.Json.Nodes;
namespace ValorantMvm;
static class CompositionState
{
 static readonly string[] Names=typeof(CompositionSettings).GetProperties().Where(p=>p.CanWrite&&p.Name!=nameof(CompositionSettings.Objects)).Select(p=>p.Name).ToArray();
 internal static CompositionSettings? Read(JsonElement? json)
 {
  if(json is not {ValueKind:JsonValueKind.Object} value||!value.EnumerateObject().Any(p=>Names.Contains(p.Name,StringComparer.OrdinalIgnoreCase)))return null;
  var result=JsonSerializer.Deserialize<CompositionSettings>(value.GetRawText(),new JsonSerializerOptions{PropertyNameCaseInsensitive=true});result?.Validate();return result;
 }
 internal static JsonElement Merge(JsonElement? original,CompositionSettings settings)
 {
  settings.Validate();var node=original is {ValueKind:JsonValueKind.Object} prior?JsonNode.Parse(prior.GetRawText())!.AsObject():new JsonObject();
  foreach(var name in node.Select(p=>p.Key).Where(k=>Names.Contains(k,StringComparer.OrdinalIgnoreCase)).ToArray())node.Remove(name);
  // Look-tool and atmosphere fields left at their defaults are not written, so a project that does not use them saves exactly as before.
  var values=JsonSerializer.SerializeToNode(settings)!.AsObject();var defaults=JsonSerializer.SerializeToNode(new CompositionSettings())!.AsObject();
  foreach(var p in values)if(Names.Contains(p.Key)&&!(CompositionSettings.OptionalFields.Contains(p.Key)&&JsonNode.DeepEquals(p.Value,defaults[p.Key])))node[p.Key]=p.Value?.DeepClone();
  return JsonSerializer.SerializeToElement(node);
 }
}
