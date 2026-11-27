using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Text.Json;
namespace ValorantMvm;

// A map's authored sky dome (map pack layer "sky_dome", written by the map-pack preparation tool from the map's
// <code>-sky.glb and its evidence): {mesh:{file,sha256,triangles}, texture:{file,sha256,width,height}, emissive_linear:[r,g,b]}.
// The mesh is the placed dome in the world GLB's units and axes; the texture is the full-resolution source image the GLB embeds at 384 px;
// Optional additional:[{mesh,texture,emissive_linear},...] parts keep manifest order after the base dome and share a private sky depth pass.
// These are opaque authored layers (for example Bind's native Sun mesh), not general transparent sky-material composition.
// emissive_linear is the MI's DiffuseColor x Brightness of its unlit emissive base material (the multiplier rule is inferred from the
// parameter names; the material graph is not translated). It is drawn behind the world and seen by tracer camera rays that miss the scene;
// it lights nothing (the bake and the recorded SkyLight cubemap keep lighting the map). The built-in Pitt map has no dome (its sky is
// the SkyLight cubemap only, never mapped onto a dome).
static class SourceSkyDome
{
 internal const int MaxTriangles=200_000;
 internal const double MaxCoordinateCm=300_000_000;
 internal sealed record Dome(IReadOnlyList<GeometryModel3D> Models,int Width,int Height,byte[] Bgra,(float R,float G,float B) Emission,int Triangles,string TextureSha256,Rect3D Bounds,float? PanoramaTurns);
 sealed record Part(MapPack.LayerFile Mesh,MapPack.LayerFile Texture,(float R,float G,float B) Emission,int Triangles,float? PanoramaTurns);
 // Existing callers intentionally keep the original base-dome result and metrics.
 internal static Dome Load(MapPack map)=>LoadPart(ReadPart(map,Specification(map)));
 internal static IReadOnlyList<Dome> LoadAll(MapPack map)
 {
  var spec=Specification(map);
  if(!spec.TryGetProperty("additional",out var additional))return [LoadPart(ReadPart(map,spec))];
  if(additional.ValueKind!=JsonValueKind.Array||additional.GetArrayLength()>16)throw new InvalidDataException("Sky dome additional parts must be an array of at most 16 entries.");
  if(additional.GetArrayLength()==0)return [LoadPart(ReadPart(map,spec))];
  var parts=new[]{ReadPart(map,spec)}.Concat(additional.EnumerateArray().Select(part=>ReadPart(map,part))).ToArray();
  // Check the complete set before GLB/bitmap allocations. A legacy single dome retains its original 8192² bound.
  long pixels=0;var triangles=0;
  foreach(var part in parts)
  {
   var width=part.Texture.Int("width",-1);var height=part.Texture.Int("height",-1);
   if(width is <1 or >8192||height is <1 or >8192)throw new InvalidDataException("Multi-part sky textures require bounded width and height.");
   pixels+=(long)width*height;triangles+=part.Triangles;
  }
  if(pixels>64_000_000||triangles>MaxTriangles)throw new InvalidDataException("Multi-part sky exceeds its combined texture or triangle budget.");
  return parts.Select(LoadPart).ToArray();
 }
 static JsonElement Specification(MapPack map)
 {
  if(map.Layers.ValueKind!=JsonValueKind.Object||!map.Layers.TryGetProperty("sky_dome",out var spec)||spec.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("This map has no sky dome.");
  return spec;
 }
 static Part ReadPart(MapPack map,JsonElement spec)
 {
  if(spec.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Sky dome part must be an object.");
  MapPack.LayerFile File(string name)
  {
   if(!spec.TryGetProperty(name,out var file)||file.ValueKind!=JsonValueKind.Object||!file.TryGetProperty("file",out var path)||path.ValueKind!=JsonValueKind.String||path.GetString() is not {Length:>0} relative||!file.TryGetProperty("sha256",out var hash)||hash.ValueKind!=JsonValueKind.String||hash.GetString() is not {Length:64} sha||!sha.All(Uri.IsHexDigit))throw new InvalidDataException("Sky dome "+name+" requires a pack-relative file and SHA-256 pin.");
   return new(ReplayPacks.Inside(map.Root??AppContext.BaseDirectory,relative),sha.ToLowerInvariant(),file);
  }
  var mesh=File("mesh");var texture=File("texture");var e=spec.GetProperty("emissive_linear").EnumerateArray().Select(x=>x.GetDouble()).ToArray();
  if(e.Length!=3||!e.All(v=>double.IsFinite(v)&&v>=0&&v<=16))throw new InvalidDataException("Sky dome emissive multiplier is out of range.");
  var triangles=mesh.Int("triangles",-1);if(triangles is <1 or >MaxTriangles)throw new InvalidDataException("Sky dome triangle count is out of range.");
  float? panorama=null;
  if(spec.TryGetProperty("panorama_turns",out var turns))
  {
   if(turns.ValueKind!=JsonValueKind.Number||!turns.TryGetSingle(out var value)||!float.IsFinite(value)||Math.Abs(value)>1)
    throw new InvalidDataException("Sky panorama rotation must be within one turn.");
   panorama=value;
  }
  return new(mesh,texture,((float)e[0],(float)e[1],(float)e[2]),triangles,panorama);
 }
 static Dome LoadPart(Part part)
 {
  var mesh=part.Mesh;var texture=part.Texture;var triangles=part.Triangles;
  if(ProjectSession.Hash(texture.Path)!=texture.Sha256)throw new InvalidDataException("Sky dome texture changed.");
  var scene=GltfScene.LoadSkyDomeMesh(mesh.Path,mesh.Sha256,triangles);
  var models=scene.Model.Children.OfType<GeometryModel3D>().ToArray();var counted=models.Sum(m=>m.Geometry is MeshGeometry3D g?g.TriangleIndices.Count/3:0);
  if(models.Length==0||counted!=triangles||scene.CameraRelativeModel.Children.Count>0)throw new InvalidDataException($"Sky dome mesh holds {counted} triangles, its pack states {triangles}.");
  using var stream=File.OpenRead(texture.Path);var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
  BitmapSource bitmap=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);int w=bitmap.PixelWidth,h=bitmap.PixelHeight;
  if(w is <1 or >8192||h is <1 or >8192||w!=texture.Int("width",w)||h!=texture.Int("height",h))throw new InvalidDataException("Sky dome texture size changed.");
  var px=new byte[w*h*4];bitmap.CopyPixels(px,w*4,0);
  return new(models,w,h,px,part.Emission,triangles,texture.Sha256,scene.Bounds,part.PanoramaTurns);
 }

 // A corner bounds every view-axis depth even when the camera is outside the dome.
 internal static float FarDistance(Rect3D bounds,Point3D eye)
 {
  const float defaultFar=4_000_000f;
  if(bounds.IsEmpty)return defaultFar;
  static double Extent(double min,double size,double eye)=>Math.Max(Math.Abs(min-eye),Math.Abs(min+size-eye));
  var x=Extent(bounds.X,bounds.SizeX,eye.X);var y=Extent(bounds.Y,bounds.SizeY,eye.Y);var z=Extent(bounds.Z,bounds.SizeZ,eye.Z);
  return Math.Max(defaultFar,(float)(1.01*Math.Sqrt(x*x+y*y+z*z)));
 }
}
