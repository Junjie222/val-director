using System.IO;
using System.Text.Json;

namespace ValorantMvm;

// Light glows, water, mist and holograms of a prepared map (layer "surfaces", mvm-map-surfaces-1). No picture shows what they look like: their
// own small shader works it out. The map tools translated those shaders from the installed game and keep them, with the numbers and pictures
// each surface feeds them, in the map's private folder; this program ships none of them. A surface whose shader the tools or this program do not
// fully know is not in the list, and the map says how many are missing.
sealed class MapSurfaces
{
 internal const string Schema="mvm-map-surfaces-1",LayerName="surfaces";
 internal const int CustomValues=36;const int MostPrograms=256,MostLooks=4096,MostMeshes=2048,MostDraws=60_000,MostRows=4096,MostPictures=16,MostVertices=400_000,MaxBytes=64<<20;
 internal enum Blend{Translucent,Additive,Premultiplied,Multiplied,Solid}internal enum Edge{Wrap,Clamp,Mirror}internal enum SurfacePhase{Always,BuyPhase}
 // What a buffer or a picture slot of a program is filled with. The tools name it; a name this program does not know makes the map unreadable
 // here instead of drawn wrong.
 internal enum Source{View,Primitive,Material,Fog,Fade,Sun,Mirrored,Indirect,Mesh,Picture,Depth,TextureCoordinates,Tangents,VertexColours,NoVolumetricFog,Nothing,Around,SkyAround,NoiseVolume,NoiseFlat,Behind}
 internal sealed record Buffer(string Block,Source Kind,int Rows);
 internal sealed record Slot(string Name,Source Kind,int Picture,int Dimensions)
 {
  // Whether the pictures a look brings have one here, and of the right sort: flat, or six faces around.
  internal bool Lacks(IReadOnlyList<Picture> pictures)=>Kind is Source.Picture or Source.Around&&(Picture<0||Picture>=pictures.Count||pictures[Picture].Around!=(Kind==Source.Around));
 }
 internal sealed record Shader(string Vertex,string Pixel,IReadOnlyList<Buffer> Buffers,IReadOnlyList<Slot> Slots,bool MovesWithTime);
 internal sealed record Picture(string File,string Sha256,bool Srgb,Edge Across,Edge Down,bool Nearest,bool Around=false);
 internal sealed record Look(string Name,int Shader,Blend Blend,bool TwoSided,bool HiddenBySolid,float[] Values,IReadOnlyList<Picture> Pictures);
 // Corners in UE centimetres: place 3, tangent 3, normal 3 + side 1, then the texture coordinates, then the colour (RGBA) when there is one.
 internal sealed record Mesh(string File,string Sha256,int Vertices,int Indices,int CoordinateSets,bool Colours,double[] Low,double[] High)
 {
  internal int Stride=>10+2*CoordinateSets+(Colours?4:0);
 }
 // Matrix: the mesh's X, Y and Z axis and its place in the world, UE centimetres, rows of three.
 // Phase: Always for permanent map effects, BuyPhase for pre-round spawn barriers shown only before combat starts.
 internal sealed record Draw(int Look,int Mesh,int First,int Count,double[] Matrix,float[] Values,int Order,double SortOffset,double Nearest,double Farthest,SurfacePhase Phase=SurfacePhase.Always)
 {
  internal bool BuyPhaseOnly=>Phase==SurfacePhase.BuyPhase;
 }
 internal IReadOnlyList<Shader> Shaders {get;private init;}=[];internal IReadOnlyList<Look> Looks {get;private init;}=[];
 internal IReadOnlyList<Mesh> Meshes {get;private init;}=[];internal IReadOnlyList<Draw> Draws {get;private init;}=[];
 internal static MapSurfaces Load(MapPack map)
 {
  var layer=map.Layer(LayerName)??throw new InvalidDataException("This map has no effect surfaces.");
  return Read(LayerRows.File(layer.Path,layer.Sha256),layer.Folder,map.Codename);
 }
 // How many far away pieces, such as a storm, are among them. A list that cannot be read has none.
 internal static int Vistas(MapPack map)
 {
  if(!map.Has(LayerName))return 0;
  try{var layer=map.Layer(LayerName);if(layer is null)return 0;using var doc=JsonDocument.Parse(LayerRows.File(layer.Path,layer.Sha256));return doc.RootElement.TryGetProperty("vistas",out var n)&&n.TryGetInt32(out var count)?Math.Max(0,count):0;}
  catch(Exception e)when(LayerRows.Unreadable(e)){return 0;}
 }
 internal static MapSurfaces Read(byte[] json,string folder,string codename)
 {
  using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
  if(root.GetProperty("schema").GetString()!=Schema||!string.Equals(root.GetProperty("codename").GetString(),codename,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("the effect surfaces belong to another map or version");
  static JsonElement[] Rows(JsonElement e,string name,int most){var list=e.GetProperty(name);var n=list.GetArrayLength();if(n>most)throw new InvalidDataException($"too many {name}");return [..list.EnumerateArray()];}
  static int Whole(JsonElement e,string name,int low,int high){var n=e.GetProperty(name).GetInt32();return n>=low&&n<=high?n:throw new InvalidDataException($"{name} out of range");}
  static double Number(JsonElement e,string name,double otherwise)=>e.TryGetProperty(name,out var v)&&v.ValueKind!=JsonValueKind.Null?LayerRows.Number(v)??throw new InvalidDataException($"{name} is no number"):otherwise;
  static double[] Numbers(JsonElement e,string name,int count){var n=e.GetProperty(name).EnumerateArray().Select(v=>LayerRows.Number(v)??throw new InvalidDataException($"{name} is no number")).ToArray();return n.Length==count?n:throw new InvalidDataException($"{name} has the wrong length");}
  static bool Yes(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.True;
  static T Kind<T>(JsonElement e,string name) where T:struct,Enum=>Enum.TryParse<T>(e.GetProperty(name).GetString(),true,out var v)&&Enum.IsDefined(v)?v:throw new InvalidDataException($"unknown {name}: {e.GetProperty(name).GetString()}");
  static float[] Floats(string text,int most){var bytes=Convert.FromBase64String(text);if(bytes.Length%16!=0||bytes.Length>most*16)throw new InvalidDataException("bad shader values");var n=new float[bytes.Length/4];System.Buffer.BlockCopy(bytes,0,n,0,bytes.Length);return n;}
  string Inside(JsonElement e,string name="file")=>ReplayPacks.Inside(folder,e.GetProperty(name).GetString()!);
  static string Sha(JsonElement e,string name="sha256"){var s=e.GetProperty(name).GetString()!;return s.Length==64&&s.All(char.IsAsciiHexDigitLower)?s:throw new InvalidDataException("bad file identity");}
  var shaders=Rows(root,"shaders",MostPrograms).Select(e=>new Shader(System.Text.Encoding.UTF8.GetString(LayerRows.File(Inside(e,"vertex"),Sha(e,"vertex_sha256"))),System.Text.Encoding.UTF8.GetString(LayerRows.File(Inside(e,"pixel"),Sha(e,"pixel_sha256"))),
   [..Rows(e,"buffers",16).Select(b=>new Buffer(b.GetProperty("block").GetString()!,Kind<Source>(b,"kind"),Whole(b,"rows",1,MostRows)))],
   [..Rows(e,"slots",64).Select(s=>new Slot(s.GetProperty("name").GetString()!,Kind<Source>(s,"kind"),s.TryGetProperty("picture",out _)?Whole(s,"picture",0,MostPictures-1):-1,Whole(s,"dimensions",1,4)))],Yes(e,"moves"))).ToArray();
  foreach(var s in shaders){Check(s.Buffers,s.Slots);if(s.Buffers.Any(b=>b.Kind is Source.Sun or Source.Mirrored or Source.Indirect)||s.Slots.Any(t=>t.Kind==Source.SkyAround))throw new InvalidDataException("a surface of the map asks for the light of an ability");}
  var looks=Rows(root,"looks",MostLooks).Select(e=>new Look(e.GetProperty("name").GetString()!,Whole(e,"shader",0,shaders.Length-1),Kind<Blend>(e,"blend"),Yes(e,"two_sided"),Yes(e,"hidden_by_solid"),Floats(e.GetProperty("values").GetString()!,MostRows),
   [..Rows(e,"pictures",MostPictures).Select(p=>new Picture(Inside(p),Sha(p),Yes(p,"srgb"),Yes(p,"clamp_u")?Edge.Clamp:Edge.Wrap,Yes(p,"clamp_v")?Edge.Clamp:Edge.Wrap,Yes(p,"nearest")))])).ToArray();
  foreach(var look in looks)
  {
   var shader=shaders[look.Shader];
   if(shader.Slots.Any(s=>s.Lacks(look.Pictures)))throw new InvalidDataException("an effect surface lacks a picture");
   if(shader.Buffers.Any(b=>b.Kind==Source.Material&&b.Rows*4>look.Values.Length))throw new InvalidDataException("an effect surface lacks shader values");
  }
  static SurfacePhase PhaseOf(JsonElement e)
  {
   if(!e.TryGetProperty("phase",out var v)||v.ValueKind==JsonValueKind.Null)return SurfacePhase.Always;
   if(v.ValueKind!=JsonValueKind.String)throw new InvalidDataException("phase is no string");
   return v.GetString()!.ToLowerInvariant() switch{"always"=>SurfacePhase.Always,"buy"=>SurfacePhase.BuyPhase,var other=>throw new InvalidDataException("unknown phase: "+other)};
  }
  var meshes=Rows(root,"meshes",MostMeshes).Select(e=>new Mesh(Inside(e),Sha(e),Whole(e,"vertices",3,MostVertices),Whole(e,"indices",3,MostVertices*3),Whole(e,"coordinate_sets",1,8),Yes(e,"colours"),Numbers(e,"low",3),Numbers(e,"high",3))).ToArray();
  var draws=Rows(root,"draws",MostDraws).Select(e=>new Draw(Whole(e,"look",0,looks.Length-1),Whole(e,"mesh",0,meshes.Length-1),Whole(e,"first",0,int.MaxValue),Whole(e,"count",3,int.MaxValue),Numbers(e,"matrix",12),
   [..Numbers(e,"values",CustomValues).Select(v=>(float)v)],Whole(e,"order",-32768,32767),Number(e,"sort_offset",0),Number(e,"nearest",0),Number(e,"farthest",0),PhaseOf(e))).ToArray();
  if(draws.Any(d=>(long)d.First+d.Count>meshes[d.Mesh].Indices||d.Count%3!=0))throw new InvalidDataException("an effect surface lies outside its mesh");
  return new(){Shaders=shaders,Looks=looks,Meshes=meshes,Draws=draws};
 }
 // Every number and picture a shader asks for must have a place it comes from.
 internal static void Check(IReadOnlyList<Buffer> buffers,IReadOnlyList<Slot> slots)
 {
  if(buffers.Any(b=>b.Rows>b.Kind switch{Source.View=>GpuWorldRenderer.SurfaceViewRows,Source.Primitive=>GpuWorldRenderer.SurfacePrimitiveRows,Source.Fog=>GpuWorldRenderer.SurfaceFogRows,Source.Fade=>GpuWorldRenderer.SurfaceFadeRows,Source.Mesh=>GpuWorldRenderer.SurfaceMeshRows,Source.Sun=>GpuWorldRenderer.SurfaceSunRows,Source.Mirrored=>GpuWorldRenderer.SurfaceMirroredRows,Source.Indirect=>GpuWorldRenderer.SurfaceIndirectRows,_=>MostRows}))throw new InvalidDataException("a shader reads more than it is given");
  if(slots.Count>=GpuWorldRenderer.SurfaceUnits)throw new InvalidDataException("a shader reads more pictures than this program hands over");
  if(buffers.Any(b=>b.Kind>Source.Mesh)||slots.Any(t=>t.Kind<Source.Picture||t.Kind is Source.Picture or Source.Around&&t.Picture<0))throw new InvalidDataException("a shader is fed from a wrong place");
 }
 // The corners and the triangles of a mesh, exactly as many as the list says.
 internal static (float[] Corners,uint[] Triangles) Geometry(Mesh mesh)
 {
  using var stream=File.OpenRead(mesh.File);var expected=4L*mesh.Vertices*mesh.Stride+4L*mesh.Indices;if(stream.Length!=expected||expected>MaxBytes)throw new InvalidDataException("an effect surface's mesh has the wrong size");
  var bytes=new byte[expected];stream.ReadExactly(bytes);if(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes))!=mesh.Sha256)throw new InvalidDataException("an effect surface's mesh changed after it was made");
  var corners=new float[mesh.Vertices*mesh.Stride];var triangles=new uint[mesh.Indices];System.Buffer.BlockCopy(bytes,0,corners,0,corners.Length*4);System.Buffer.BlockCopy(bytes,corners.Length*4,triangles,0,triangles.Length*4);
  if(corners.Any(v=>!float.IsFinite(v))||triangles.Any(t=>t>=mesh.Vertices))throw new InvalidDataException("an effect surface's mesh is damaged");return (corners,triangles);
 }
}
