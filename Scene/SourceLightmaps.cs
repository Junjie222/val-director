using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

// Recovered HQ lightmaps for the validated Pitt scene (static sun + static SkyLight, no shadow channels: direct sun,
// shadows and bounce are all baked). Raw DXT5 blocks from the copied BuiltData packages are repacked into one atlas
// (nothing re-encoded); the lightmap UV channel per primitive comes from the matching source mesh export and the
// per-node scale/bias/coefficients from MapBuildDataId -> MeshBuildData (per-instance bias for ISM/HISM).
// Everything is hash-pinned; any mismatch refuses lightmaps. The decode is this project's own reading of the
// exported HQ lightmap data format (log luminance + residual, sqrt chroma, SH directionality).
static class SourceLightmaps
{
 public const string BindingsSha256="f85e22be4658342a6ca241efcff022892b32427bb640c7ff39c0b3c58d9e338e";
 public sealed record Set(int Width,int Height,byte[][] Levels,float[] Coefficients,int CoefficientCount,float[] Uv,
  IReadOnlyDictionary<(int Mesh,int Primitive),(int Offset,int Count)> Primitives,IReadOnlyDictionary<int,float[]> Nodes,int Textures);
 public static string Folder=>Path.Combine(AppContext.BaseDirectory,"source-lightmaps");
 // Static SkyLight radiance scale for the recovered cubemap: Intensity x LightColor (8-bit sRGB -> linear, as UE's FColor).
 public static (float R,float G,float B) SkyRadiance()=>SkyRadiance(ReplayPacks.Pitt);
 public static (float R,float G,float B) SkyRadiance(MapPack map)
 {
  var sky=map.Layer("sun","sky")??throw new InvalidDataException("This map has no recovered sky light.");var path=sky.Path;if(ProjectSession.Hash(path)!=sky.Sha256)throw new InvalidDataException("Recovered sky light changed.");
  using var json=JsonDocument.Parse(File.ReadAllText(path));var p=json.RootElement.GetProperty("Properties");var intensity=p.GetProperty("Intensity").GetDouble();var c=p.GetProperty("LightColor");
  static double Lin(int v){var s=v/255d;return s<=.04045?s/12.92:Math.Pow((s+.055)/1.055,2.4);}
  if(!(intensity>0&&intensity<100))throw new InvalidDataException("Sky light intensity is out of range.");
  return ((float)(intensity*Lin(c.GetProperty("R").GetInt32())),(float)(intensity*Lin(c.GetProperty("G").GetInt32())),(float)(intensity*Lin(c.GetProperty("B").GetInt32())));
 }
 public static Set Load(string sceneSha256)=>Load(ReplayPacks.Pitt,sceneSha256);
 public static Set Load(MapPack map,string sceneSha256)=>Load(map,sceneSha256,null);
 internal static Set LoadForGpu(MapPack map,string sceneSha256,int maxTextureSize)=>Load(map,sceneSha256,maxTextureSize);
 internal static void RequireGpuTextureSize(int width,int height,int coefficientRows,int maxTextureSize)
 {
  if(maxTextureSize<=0)throw new ArgumentOutOfRangeException(nameof(maxTextureSize));
  if(width>maxTextureSize||height>maxTextureSize)
   throw new NotSupportedException($"The lightmap atlas needs {width}x{height} texels, but the GPU texture limit is {maxTextureSize}.");
  if(4>maxTextureSize||coefficientRows>maxTextureSize)
   throw new NotSupportedException($"The lightmap coefficients need 4x{coefficientRows} texels, but the GPU texture limit is {maxTextureSize}.");
 }
 internal static JsonDocument ReadBindings(string path,string pin,string sceneSha256,int? maxBytes=null)
 {
  ReplayPreparationPaths.NoReparse(path);
  using var bindings=File.OpenRead(path);
  if(maxBytes is { } limit&&bindings.Length>limit)throw new InvalidDataException("Lightmap bindings exceed their byte limit.");
  if(!Convert.ToHexStringLower(SHA256.HashData(bindings)).Equals(pin,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Recovered lightmap bindings changed.");
  bindings.Position=0;
  using var reader=new StreamReader(bindings);
  var json=JsonDocument.Parse(reader.ReadToEnd());
  if(json.RootElement.ValueKind==JsonValueKind.Object&&json.RootElement.TryGetProperty("SceneSha256",out var scene)&&
     scene.ValueKind==JsonValueKind.String&&scene.GetString()==sceneSha256)return json;
  json.Dispose();
  throw new InvalidDataException("Lightmap bindings belong to another scene.");
 }
 internal static (string File,string Sha256) ReadSidecar(JsonElement entry)
 {
  var file=entry.GetProperty("File").GetString();var sha=entry.GetProperty("Sha256").GetString();
  if(string.IsNullOrWhiteSpace(file)||!ReplayPreparationPaths.IsSha(sha))throw new InvalidDataException("Lightmap sidecar pin is invalid.");
  return (file,sha!.ToLowerInvariant());
 }
 // The map pack's "lightmaps" layer: lightmap-bindings.json beside its atlas and UV files.
 static Set Load(MapPack map,string sceneSha256,int? maxTextureSize)
 {
  var layer=map.Layer("lightmaps")??throw new InvalidDataException("This map has no recovered lightmaps.");
  using var json=ReadBindings(layer.Path,layer.Sha256,sceneSha256);var root=json.RootElement;
  var atlas=root.GetProperty("Atlas");var uv=root.GetProperty("Uv");
  int width=atlas.GetProperty("Width").GetInt32(),height=atlas.GetProperty("Height").GetInt32(),levels=atlas.GetProperty("Levels").GetInt32();
  if(width is <4 or >16384||height is <4 or >16384||levels is <1 or >8||(width>>(levels-1))==0||(height>>(levels-1))==0)
   throw new InvalidDataException("Lightmap atlas dimensions are out of range.");
  if(maxTextureSize is { } limit)RequireGpuTextureSize(width,height,root.GetProperty("Coefficients").GetArrayLength(),limit);
  FileStream OpenSidecar(string file)
  {
   var path=ReplayPacks.Inside(layer.Folder,file);
   ReplayPreparationPaths.NoReparse(path);
   return File.OpenRead(path);
  }
  // Hash the entire atlas, including padding, and read the mips from the same
  // read-shared handle. There is no second in-memory copy of the atlas.
  var atlasFile=ReadSidecar(atlas);
  using var atlasStream=OpenSidecar(atlasFile.File);var atlasLength=atlasStream.Length;
  if(atlasLength>Array.MaxLength)throw new InvalidDataException("Lightmap atlas is too large.");
  var offsets=atlas.GetProperty("LevelOffsets").EnumerateArray().Select(x=>x.GetInt64()).ToArray();var sizes=atlas.GetProperty("LevelBytes").EnumerateArray().Select(x=>x.GetInt64()).ToArray();
  if(offsets.Length<levels||sizes.Length<levels)throw new InvalidDataException("Lightmap atlas level size changed.");
  long end=0;
  foreach(var l in Enumerable.Range(0,levels).OrderBy(l=>offsets[l]))
  {
   var expected=(long)Math.Max(1,(width>>l)/4)*Math.Max(1,(height>>l)/4)*16;
   if(sizes[l]!=expected||offsets[l]<0||offsets[l]>atlasLength-expected)throw new InvalidDataException("Lightmap atlas level size changed.");
   if(offsets[l]<end)throw new InvalidDataException("Lightmap atlas level ranges overlap.");
   end=offsets[l]+expected;
  }
  var uvFile=ReadSidecar(uv);
  using var uvStream=OpenSidecar(uvFile.File);
  var floatCount=uv.GetProperty("Floats").GetInt32();
  if(floatCount<0||uvStream.Length!=(long)floatCount*sizeof(float)||uvStream.Length>Array.MaxLength)
   throw new InvalidDataException("Lightmap UVs are invalid.");
  if(Convert.ToHexStringLower(SHA256.HashData(atlasStream))!=atlasFile.Sha256)
   throw new InvalidDataException("Recovered lightmap atlas or UVs changed.");
  var floats=new float[floatCount];var uvBytes=MemoryMarshal.AsBytes(floats.AsSpan());
  uvStream.ReadExactly(uvBytes);
  if(Convert.ToHexStringLower(SHA256.HashData(uvBytes))!=uvFile.Sha256)
   throw new InvalidDataException("Recovered lightmap atlas or UVs changed.");
  if(floats.Any(x=>!float.IsFinite(x)))throw new InvalidDataException("Lightmap UVs are invalid.");
  var coef=root.GetProperty("Coefficients").EnumerateArray().Select(row=>row.EnumerateArray().Select(x=>(float)x.GetDouble()).ToArray()).ToArray();
  if(coef.Length==0||coef.Any(r=>r.Length!=16||r.Any(x=>!float.IsFinite(x))))throw new InvalidDataException("Lightmap coefficients are invalid.");
  var primitives=new Dictionary<(int,int),(int,int)>();
  foreach(var mesh in root.GetProperty("Meshes").EnumerateObject())
  {
   if(!int.TryParse(mesh.Name,out var meshId)||meshId<0)throw new InvalidDataException("Lightmap mesh index is invalid.");
   foreach(var row in mesh.Value.EnumerateArray())
   {
    var p=row.EnumerateArray().Select(x=>x.GetInt32()).ToArray();
    if(p.Length!=3||p[0]<0||p[1]<0||p[2]<0||p[1]+2L*p[2]>floats.Length)
     throw new InvalidDataException("Lightmap UV range is out of bounds.");
    primitives.Add((meshId,p[0]),(p[1],p[2]));
   }
  }
  var nodes=new Dictionary<int,float[]>();
  foreach(var node in root.GetProperty("Nodes").EnumerateObject())
  {
   var row=node.Value;
   if(!int.TryParse(node.Name,out var nodeId)||nodeId<0||row.GetArrayLength()!=8||
      !row[0].TryGetInt32(out var coefficient)||coefficient<0||coefficient>=coef.Length||
      !row[1].TryGetInt32(out var x)||x<0||!row[2].TryGetInt32(out var y)||y<0||
      !row[3].TryGetInt32(out var tile)||tile<8||tile>width-x||tile>height-y)
    throw new InvalidDataException("Lightmap node binding is out of range.");
   var n=row.EnumerateArray().Select(value=>(float)value.GetDouble()).ToArray();
   if(n.Any(value=>!float.IsFinite(value)))throw new InvalidDataException("Lightmap node binding is out of range.");
   nodes.Add(nodeId,n);
  }
  var data=new byte[levels][];
  for(var l=0;l<levels;l++)
  {
   atlasStream.Position=offsets[l];
   data[l]=new byte[(int)sizes[l]];
   atlasStream.ReadExactly(data[l]);
  }
  return new(width,height,data,coef.SelectMany(x=>x).ToArray(),coef.Length,floats,primitives,nodes,root.GetProperty("Textures").EnumerateObject().Count());
 }
}
