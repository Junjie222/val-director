// What an effect surface is made of: the values each placement paints it with, and the compiled shader that draws it (as text, with its
// inputs). Glows, water, mist and holograms have no picture that shows them; their look is worked out by these few lines of shader.
// Read like everything else here: from the named unencrypted containers only, nothing is started, kept in the private output folder.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CUE4Parse.Compression;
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
 const int MostMaterials=4096,ShaderLibrary=8;
 [DllImport("d3dcompiler_47.dll")]static extern int D3DDisassemble(byte[] code,nint size,uint flags,IntPtr comments,out IntPtr blob);
 // Constants as hex, so none is rounded.
 static unsafe string Text(byte[] code)
 {
  if(D3DDisassemble(code,code.Length,0x80,IntPtr.Zero,out var blob)<0||blob==IntPtr.Zero)throw new InvalidDataException("shader text");var table=*(IntPtr**)blob;
  try{return Marshal.PtrToStringAnsi(((delegate* unmanaged<IntPtr,IntPtr>)table[3])(blob))??"";}finally{((delegate* unmanaged<IntPtr,uint>)table[2])(blob);}
 }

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
 sealed record Library(IoStoreReader Reader,FIoStoreShaderCodeArchive Index,Dictionary<string,int> Maps);
 static List<Library> Libraries(DefaultFileProvider provider)
 {
  var found=new List<Library>();
  foreach(var reader in provider.MountedVfs.OfType<IoStoreReader>())foreach(var id in reader.TocResource.ChunkIds.Where(c=>c.ChunkType==ShaderLibrary))
  {
   using var archive=new FByteArchive("shader library",reader.Read(id),provider.Versions);archive.Read<uint>();// version
   var index=new FIoStoreShaderCodeArchive(archive);var maps=new Dictionary<string,int>();for(var i=0;i<index.ShaderMapHashes.Length;i++)maps[index.ShaderMapHashes[i].ToString()!]=i;found.Add(new(reader,index,maps));
  }
  return found;
 }
 // The game stores these names as hashes; one that is not known by its text stays a hash and matches nothing.
 static string Name(FHashedName name)=>HashedNamesProvider.TryGetEntry(name.Hash,out var text)&&text is not null?text:name.ToString();
 static object Program(Library library,FMaterialShaderMap map,FShader shader)
 {
  var entry=library.Index.ShaderMapEntries[library.Maps[map.ResourceHash!.Value.ToString()!]];if((uint)shader.ResourceIndex>=entry.NumShaders)throw new InvalidDataException("shader place");
  var code=library.Index.ShaderEntries[library.Index.ShaderIndices[entry.ShaderIndicesOffset+shader.ResourceIndex]];var group=library.Index.ShaderGroupEntries[code.ShaderGroupIndex];
  if(group.UncompressedSize>64<<20)throw new InvalidDataException("shader group size");
  var data=library.Reader.Read(library.Index.ShaderGroupIoHashes[code.ShaderGroupIndex]);if(group.CompressedSize!=group.UncompressedSize)data=Compression.Decompress(data,(int)group.UncompressedSize,CompressionMethod.Oodle,null);
  var from=(int)code.UncompressedOffsetInGroup;var head=data.AsSpan(from).IndexOf("DXBC"u8);if(head<0)throw new InvalidDataException("not a Direct3D 11 shader");
  var size=BitConverter.ToInt32(data,from+head+24);if(size<32||from+head+size>data.Length)throw new InvalidDataException("shader size");
  return new{Buffers=shader.UniformBufferParameters.Select((b,i)=>new{Slot=(int)b.BaseIndex,Name=Name(shader.UniformBufferParameterStructs[i])}).ToArray(),Slots=shader.ParameterMapInfo.UniformBuffers.Select(b=>(int)b.BaseIndex).ToArray(),
   Resources=Convert.ToHexString(data.AsSpan(from,head)),Text=Text(data.AsSpan(from+head,size).ToArray())};
 }
 static object? Drawn(List<Library> libraries,UMaterialInterface material)
 {
  int Rank(FMaterialShaderMap? m)=>m!.ShaderMapId.QualityLevel.ToString() switch{"High"=>4,"Num"=>3,"Epic"=>2,"Medium"=>1,_=>0};
  var map=material.LoadedMaterialResources.Select(r=>r.LoadedShaderMap).Where(m=>m is not null&&m.ShaderPlatform.ToString()=="SP_PCD3D_SM5"&&m.ResourceHash is not null).OrderByDescending(Rank).FirstOrDefault();
  if(map?.Content is not FMaterialShaderMapContent content)return null;
  var library=libraries.FirstOrDefault(l=>l.Maps.ContainsKey(map.ResourceHash!.Value.ToString()!))??throw new InvalidDataException("its shaders are in no open library");
  var mesh=content.OrderedMeshShaderMaps.FirstOrDefault(m=>Name(m.VertexFactoryTypeName)==Factory)??throw new InvalidDataException("no shader for a plain mesh");
  FShader? Named(string start,string without)=>mesh.Shaders.FirstOrDefault(s=>Name(s.Type) is { } n&&n.StartsWith(start,StringComparison.Ordinal)&&n.Contains("NoLightMapPolicy")&&!n.Contains(without));
  var vertex=Named("TMobileBasePassVS","\0");var pixel=Named("TMobileBasePassPS","LOCAL_LIGHTS_ENABLED");
  if(vertex is null||pixel is null)throw new InvalidDataException("no drawing shader; it has "+string.Join(", ",mesh.Shaders.Select(s=>Name(s.Type)).Distinct()));
  return new{Quality=map.ShaderMapId.QualityLevel.ToString(),Vertex=Program(library,map,vertex),Pixel=Program(library,map,pixel),Values=content.MaterialCompilationOutput.UniformExpressionSet};
 }
 [MethodImpl(MethodImplOptions.NoInlining)]
 public static object[] Write(DefaultFileProvider provider,string[] asked,Func<string,string,object> write,Func<string?,string?> packageOf,List<object> errors)
 {
  provider.ReadShaderMaps=true;var libraries=Libraries(provider);var rows=new List<object>();var todo=new Queue<string>(asked);var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
