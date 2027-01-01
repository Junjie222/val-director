// The compiled shaders of the installed game's materials as text (Direct3D shader model 5), with what fills their buffers. Shared by the
// map's light sheets and water (MapEnv) and by the ability effects (EffectAssetExport). Reads only containers that are already open.
using System.Runtime.InteropServices;
using CUE4Parse.Compression;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Shaders;

static class ShaderText
{
 const int ShaderLibrary=8;
 [DllImport("d3dcompiler_47.dll")]static extern int D3DDisassemble(byte[] code,nint size,uint flags,IntPtr comments,out IntPtr blob);
 // Constants as hex, so none is rounded.
 static unsafe string Text(byte[] code)
 {
  if(D3DDisassemble(code,code.Length,0x80,IntPtr.Zero,out var blob)<0||blob==IntPtr.Zero)throw new InvalidDataException("shader text");var table=*(IntPtr**)blob;
  try{return Marshal.PtrToStringAnsi(((delegate* unmanaged<IntPtr,IntPtr>)table[3])(blob))??"";}finally{((delegate* unmanaged<IntPtr,uint>)table[2])(blob);}
 }
 public sealed record Library(IoStoreReader Reader,FIoStoreShaderCodeArchive Index,Dictionary<string,int> Maps);
 public static List<Library> Libraries(DefaultFileProvider provider)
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
 public static string Name(FHashedName name)=>HashedNamesProvider.TryGetEntry(name.Hash,out var text)&&text is not null?text:name.ToString();
 public static object Program(Library library,FMaterialShaderMap map,FShader shader)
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
 // The best version the PC build holds of this material's own shaders; null when it has none of its own and draws with its parent's.
 public static (Library Library,FMaterialShaderMap Map,FMaterialShaderMapContent Content)? Compiled(List<Library> libraries,UMaterialInterface material)
 {
  int Rank(FMaterialShaderMap? m)=>m!.ShaderMapId.QualityLevel.ToString() switch{"High"=>4,"Num"=>3,"Epic"=>2,"Medium"=>1,_=>0};
  var map=material.LoadedMaterialResources.Select(r=>r.LoadedShaderMap).Where(m=>m is not null&&m.ShaderPlatform.ToString()=="SP_PCD3D_SM5"&&m.ResourceHash is not null).OrderByDescending(Rank).FirstOrDefault();
  if(map is null&&material.LoadedMaterialResources.Any(r=>r.LoadedShaderMap is not null))throw new InvalidDataException("its own shaders are not for this kind of PC");
  if(map?.Content is not FMaterialShaderMapContent content)return null;
  return (libraries.FirstOrDefault(l=>l.Maps.ContainsKey(map.ResourceHash!.Value.ToString()!))??throw new InvalidDataException("its shaders are in no open library"),map,content);
 }
 // The two programs that draw something lit by nothing but its own look.
 public static (FShader? Vertex,FShader? Pixel) Drawing(FMeshMaterialShaderMap mesh)
 {
  FShader? Named(string start,string without)=>mesh.Shaders.FirstOrDefault(s=>Name(s.Type) is { } n&&n.StartsWith(start,StringComparison.Ordinal)&&n.Contains("NoLightMapPolicy")&&!n.Contains(without));
  return (Named("TMobileBasePassVS","\0"),Named("TMobileBasePassPS","LOCAL_LIGHTS_ENABLED"));
 }
 // How an effect may draw with this material: as sprites, as mesh particles, as trails and beams, or on a mesh of the actor itself. The first
 // shader is given for the last, for trails (it alone says what lies in the coordinates beyond the first two pairs), and for particles where it
 // works with the material's own numbers; other particles get one made for them. `keep` stores a program once and gives its name.
 static readonly (string Factory,string Kind)[] Ways=[("FParticleSpriteVertexFactory","sprite"),("FMeshParticleVertexFactory","mesh"),("FParticleBeamTrailVertexFactory","trail"),("FLocalVertexFactory","plain")];
 // Whether a first shader works with the material's own numbers: it then moves the corners or the texture coordinates itself.
 static bool ReadsMaterial(FShader vertex){var named=vertex.UniformBufferParameters.Select(b=>(int)b.BaseIndex).ToHashSet();return vertex.ParameterMapInfo.UniformBuffers.Any(b=>!named.Contains(b.BaseIndex));}
 public static object? Effect(List<Library> libraries,UMaterialInterface material,Func<object,string> keep)
 {
  if(Compiled(libraries,material) is not var (library,map,content))return null;var ways=new Dictionary<string,object>();
  foreach(var (factory,kind) in Ways)
   if(content.OrderedMeshShaderMaps.FirstOrDefault(m=>Name(m.VertexFactoryTypeName)==factory) is { } mesh&&Drawing(mesh) is {Pixel:{ } pixel} pair&&(kind!="plain"||pair.Vertex is not null))
   {
    var own=kind!="plain"&&pair.Vertex is not null&&ReadsMaterial(pair.Vertex);
    ways[kind]=new{Vertex=kind is "plain" or "trail"&&pair.Vertex is not null||own?keep(Program(library,map,pair.Vertex!)):null,Pixel=keep(Program(library,map,pixel)),Own=own};
   }
  // A mark on what is solid (a decal) is drawn by a program of its own, without a mesh: it finds the place from the depth of the picture.
  if(content.Shaders.FirstOrDefault(s=>Name(s.Type) is { } n&&n.Contains("DecalPS",StringComparison.Ordinal)) is { } mark)
   ways["decal"]=new{Vertex=(object?)null,Pixel=keep(Program(library,map,mark)),Own=false,Shader=Name(mark.Type),Loose=mark.ParameterMapInfo.LooseParameterBuffers.Select(b=>new{Slot=(int)b.BaseIndex,Bytes=(int)b.Size}).ToArray()};
  return new{Quality=map.ShaderMapId.QualityLevel.ToString(),Ways=ways,Values=content.MaterialCompilationOutput.UniformExpressionSet};
 }
}
