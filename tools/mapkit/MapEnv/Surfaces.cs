// What an effect surface is made of: the values each placement paints it with, and the compiled shader that draws it (as text, with its
// inputs). Glows, water, mist and holograms have no picture that shows them; their look is worked out by these few lines of shader.
// The shader text itself: ShaderText.cs. Read like everything else here: from the named unencrypted containers only, nothing is started, kept in the private output folder.
using System.Runtime.CompilerServices;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Shaders;

static class Surfaces
{
 const string Factory="FLocalVertexFactory";// one placed mesh; the same surface on instances is drawn as single placements
 const int MostMaterials=4096;
 // ---- placements: their own values for the material (CustomPrimitiveData), their drawing order and how far they are drawn
 public static object Placement(UObject obj,Func<UObject,string,object?> set)
 {
  float[]? values=null;UObject? at=obj;
  for(var depth=0;at!=null&&depth<8&&values is null;depth++)
  {
   if(at.Properties.FirstOrDefault(p=>p.Name.Text=="CustomPrimitiveData")?.Tag?.GenericValue is FScriptStruct{StructType:FStructFallback data}&&data.Properties.FirstOrDefault(p=>p.Name.Text=="Data")?.Tag?.GenericValue is UScriptArray list)
    values=list.Properties.Select(p=>p.GenericValue is float f?f:0f).ToArray();
   try{at=at.Template?.Load();}catch{break;}
  }
  var own=obj.GetType().GetField("PerInstanceSMCustomData")?.GetValue(obj) as float[]??obj.GetType().GetProperty("PerInstanceSMCustomData")?.GetValue(obj) as float[];
  return new{Values=values,InstanceValues=own is{Length:>0}?own:null,InstanceValueCount=set(obj,"NumCustomDataFloats"),SortPriority=set(obj,"TranslucencySortPriority"),SortDistance=set(obj,"TranslucencySortDistanceOffset"),
   Farthest=set(obj,"LDMaxDrawDistance"),Nearest=set(obj,"MinDrawDistance")};
 }

 // ---- materials
 static object? Drawn(List<ShaderText.Library> libraries,UMaterialInterface material)
 {
  if(ShaderText.Compiled(libraries,material) is not var (library,map,content))return null;
  var mesh=content.OrderedMeshShaderMaps.FirstOrDefault(m=>ShaderText.Name(m.VertexFactoryTypeName)==Factory)??throw new InvalidDataException("no shader for a plain mesh");
  var (vertex,pixel)=ShaderText.Drawing(mesh);
  if(vertex is null||pixel is null)throw new InvalidDataException("no drawing shader; it has "+string.Join(", ",mesh.Shaders.Select(s=>ShaderText.Name(s.Type)).Distinct()));
  return new{Quality=map.ShaderMapId.QualityLevel.ToString(),Vertex=ShaderText.Program(library,map,vertex),Pixel=ShaderText.Program(library,map,pixel),Values=content.MaterialCompilationOutput.UniformExpressionSet};
 }
 [MethodImpl(MethodImplOptions.NoInlining)]
 public static object[] Write(DefaultFileProvider provider,string[] asked,Func<string,string,object> write,Func<string?,string?> packageOf,List<object> errors)
 {
  provider.ReadShaderMaps=true;var libraries=ShaderText.Libraries(provider);var rows=new List<object>();var todo=new Queue<string>(asked);var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  while(todo.TryDequeue(out var package))
  {
   if(!seen.Add(package))continue;if(seen.Count>MostMaterials)throw new InvalidDataException("Too many materials");PackageExports.Trim();
   try
   {
    if(!provider.TryGetGameFile(package,out var file))throw new InvalidDataException("not in the open containers");
    var material=provider.LoadPackage(file).GetExports().OfType<UMaterialInterface>().First();string? parent=null;
    if(material is UMaterialInstance instance){parent=packageOf(instance.Parent?.GetPathName());if(parent!=null)todo.Enqueue(parent);}
    object? drawn=null;string? why=null;try{drawn=Drawn(libraries,material);}catch(Exception e) when(e is not OutOfMemoryException){why=e.GetBaseException().Message;}
    var name=$"surfaces/{rows.Count:0000}.json";
    write(name,Newtonsoft.Json.JsonConvert.SerializeObject(new{Package=package,Class=material.ExportType,Parent=parent,Object=material,Drawn=drawn,NotDrawn=why}));
    rows.Add(new{Package=package,Class=material.ExportType,Parent=parent,File=name,Shader=drawn!=null,NotDrawn=why});
   }
   catch(Exception e) when(e is not OutOfMemoryException){errors.Add(new{Surface=package,Error=e.GetBaseException().Message});}
  }
  Console.WriteLine($"surfaces: {rows.Count} materials");return rows.ToArray();
 }
}
