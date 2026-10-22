using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// A map's authored sky dome (map pack layer "sky_dome", written by tools/replaykit/make_map_pack.py --sky-dome from the tools/mapkit
// <code>-sky.glb and its evidence): {mesh:{file,sha256,triangles}, texture:{file,sha256,width,height}, emissive_linear:[r,g,b]}.
// The mesh is the placed dome in the world GLB's units and axes; the texture is the full-resolution source image the GLB embeds at 384 px;
// emissive_linear is the MI's DiffuseColor x Brightness of its unlit emissive base material (the multiplier rule is inferred from the
// parameter names; the material graph is not translated). It is drawn behind the world and seen by tracer camera rays that miss the scene;
// it lights nothing (the bake and the recorded SkyLight cubemap keep lighting the map). The built-in Pitt map has no dome (its sky is
// the SkyLight cubemap only, never mapped onto a dome).
static class SourceSkyDome
{
 internal sealed record Dome(IReadOnlyList<GeometryModel3D> Models,int Width,int Height,byte[] Bgra,(float R,float G,float B) Emission,int Triangles,string TextureSha256);
 internal static Dome Load(MapPack map)
 {
  var mesh=map.Layer("sky_dome","mesh")??throw new InvalidDataException("This map has no sky dome.");var texture=map.Layer("sky_dome","texture")??throw new InvalidDataException("This map's sky dome has no texture.");
  var spec=map.Layers.GetProperty("sky_dome");var e=spec.GetProperty("emissive_linear").EnumerateArray().Select(x=>x.GetDouble()).ToArray();
  if(e.Length!=3||!e.All(v=>double.IsFinite(v)&&v>=0&&v<=16))throw new InvalidDataException("Sky dome emissive multiplier is out of range.");
  var triangles=mesh.Int("triangles",-1);if(triangles is <1 or >200_000)throw new InvalidDataException("Sky dome triangle count is out of range.");
  if(ProjectSession.Hash(texture.Path)!=texture.Sha256)throw new InvalidDataException("Sky dome texture changed.");
  var scene=GltfScene.Load(mesh.Path,100,null,null,(mesh.Sha256,"Sky dome mesh changed."));
  var models=scene.Model.Children.OfType<GeometryModel3D>().ToArray();var counted=models.Sum(m=>m.Geometry is MeshGeometry3D g?g.TriangleIndices.Count/3:0);
  if(models.Length==0||counted!=triangles||scene.CameraRelativeModel.Children.Count>0)throw new InvalidDataException($"Sky dome mesh holds {counted} triangles, its pack states {triangles}.");
  using var stream=File.OpenRead(texture.Path);var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
  BitmapSource bitmap=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);int w=bitmap.PixelWidth,h=bitmap.PixelHeight;
  if(w is <1 or >8192||h is <1 or >8192||w!=texture.Int("width",w)||h!=texture.Int("height",h))throw new InvalidDataException("Sky dome texture size changed.");
  var px=new byte[w*h*4];bitmap.CopyPixels(px,w*4,0);
  return new(models,w,h,px,((float)e[0],(float)e[1],(float)e[2]),triangles,texture.Sha256);
 }
}
