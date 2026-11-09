using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

// The map manifest binds a source placement to the exact scene bytes. GLB extras alone confer no permission.
internal sealed record MapFarVista(int Node,string Level,string Owner,string Component,int Instance)
{
 internal const double WorldLimitCm=1_000_000;
 internal const double VistaLimitCm=1_500_000;
 (string Level,string Owner,string Component,int Instance) Placement=>(Level,Owner,Component,Instance);

 internal static IReadOnlyList<MapFarVista> Read(JsonElement scene)
 {
  if(!scene.TryGetProperty("far_vistas",out var list))return [];
  if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength() is <1 or >32)
   throw new InvalidDataException("Map far vistas must list 1 to 32 exact source placements.");
  var nodes=new HashSet<int>();
  var placements=new HashSet<(string Level,string Owner,string Component,int Instance)>();
  var result=new List<MapFarVista>();
  foreach(var item in list.EnumerateArray())
  {
   if(item.ValueKind!=JsonValueKind.Object||item.EnumerateObject().Count()!=5||
      !Index(item,"node",out var node)||!nodes.Add(node)||!Index(item,"instance",out var instance))
    throw new InvalidDataException("Invalid or duplicate map far vista placement.");
   var vista=new MapFarVista(node,Name(item,"level"),Name(item,"owner"),Name(item,"component"),instance);
   if(!placements.Add(vista.Placement))throw new InvalidDataException("Duplicate map far vista source identity.");
   result.Add(vista);
  }
  return result.ToArray();
 }

 internal static bool AppliesTo(MapPack? map,string path,double scale)
 {
  if(scale!=100||map is not {BuiltIn:false,Placeholder:false,ManifestPath:{ } manifest,ManifestSha256:not null,FarVistas.Count:>0}||
     !string.Equals(Path.GetFullPath(path),map.ScenePath,StringComparison.OrdinalIgnoreCase))return false;
  ReplayPreparationPaths.NoReparse(path);
  var manifestBytes=ReplayPreparationPaths.ReadBytes(manifest,4<<20);
  if(!string.Equals(Convert.ToHexStringLower(SHA256.HashData(manifestBytes)),map.ManifestSha256,StringComparison.OrdinalIgnoreCase))
   throw new InvalidDataException("Map far vista manifest changed. Restore its map pack.");
  return true;
 }

 internal static HashSet<int> Validate(JsonElement root,IReadOnlyList<MapFarVista> vistas)
 {
  var indices=new HashSet<int>();
  if(vistas.Count==0)return indices;
  if(!root.TryGetProperty("nodes",out var nodes)||nodes.ValueKind!=JsonValueKind.Array)
   throw new InvalidDataException("Map far vista placement has no scene node.");
  var placements=vistas.ToDictionary(vista=>vista.Placement,vista=>vista.Node);
  for(var index=0;index<nodes.GetArrayLength();index++)
  {
   var node=nodes[index];
   if(node.ValueKind!=JsonValueKind.Object||!node.TryGetProperty("extras",out var extras)||extras.ValueKind!=JsonValueKind.Object||
      Text(extras,"mvmSourceMap") is not { } level||Text(extras,"mvmSourceOwner") is not { } owner||
      Text(extras,"mvmSourceComponent") is not { } component||!Index(extras,"mvmInstanceIndex",out var instance)||
      !placements.TryGetValue((level,owner,component,instance),out var expected))continue;
   if(index!=expected)
    throw new InvalidDataException("Map far vista source identity differs from its scene node.");
   indices.Add(index);
  }
  if(indices.Count!=vistas.Count)throw new InvalidDataException("Map far vista source identity is absent from its scene node.");
  return indices;
 }

 static bool Index(JsonElement item,string name,out int value)
 {
  value=-1;
  return item.TryGetProperty(name,out var field)&&field.ValueKind==JsonValueKind.Number&&field.TryGetInt32(out value)&&value>=0;
 }

 static string Name(JsonElement item,string name)
 {
  if(Text(item,name) is not {Length:>0 and <=512} value||string.IsNullOrWhiteSpace(value)||value.Any(char.IsControl))
   throw new InvalidDataException("Map far vista source name is invalid.");
  return value;
 }
 static string? Text(JsonElement item,string name)=>item.TryGetProperty(name,out var field)&&field.ValueKind==JsonValueKind.String?field.GetString():null;
}
