using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Synthetic WPF characterization of the same ImageBrush configuration used by
// the source scene. No game/replay asset is loaded by this diagnostic.
static class WorldBrushMappingProbe
{
 public static void Run(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Brush probe output must be a new path.");
  Directory.CreateDirectory(root);
  var colors=new byte[]{0,0,255,255,0,255,0,255,0,0,255,255,0,255,0,255};
  var image=BitmapSource.Create(2,2,96,96,PixelFormats.Bgra32,null,colors,8);image.Freeze();
  var brush=new ImageBrush(image){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.RelativeToBoundingBox};
  var material=new DiffuseMaterial(brush);
  var mesh=new MeshGeometry3D{Positions=new Point3DCollection{new(5,5,5),new(5,-5,5),new(5,5,-5),new(5,-5,-5)},TextureCoordinates=new PointCollection{new(0,0),new(2,0),new(0,1),new(2,1)},TriangleIndices=new Int32Collection{0,1,2,1,3,2}};
  var model=new GeometryModel3D(mesh,material){BackMaterial=material};
  var group=new Model3DGroup();group.Children.Add(new AmbientLight(Colors.White));group.Children.Add(model);
  var viewport=new Viewport3D{Width=256,Height=256,Camera=new PerspectiveCamera{Position=new(0,0,0),LookDirection=new(1,0,0),UpDirection=new(0,0,1),FieldOfView=90,NearPlaneDistance=.1,FarPlaneDistance=100}};
  viewport.Children.Add(new ModelVisual3D{Content=group});viewport.Measure(new Size(256,256));viewport.Arrange(new Rect(0,0,256,256));viewport.UpdateLayout();
  object Render(string name)
  {
   var bitmap=new RenderTargetBitmap(256,256,96,96,PixelFormats.Pbgra32);bitmap.Render(viewport);
   var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(root,name+"-brush-u-0-to-2.png"),png.Save);
   var pixels=new byte[256*256*4];bitmap.CopyPixels(pixels,256*4,0);
   return new{Mode=name,Samples=new[]{32,96,160,224}.Select(x=>{var k=(128*256+x)*4;return new{X=x,R=pixels[k+2],G=pixels[k+1],B=pixels[k]};}).ToArray()};
  }
  var relative=Render("relative");brush.ViewportUnits=BrushMappingMode.Absolute;var absolute=Render("absolute");
  File.WriteAllText(Path.Combine(root,"brush-mapping.json"),JsonSerializer.Serialize(new{Synthetic=true,MeshU="0..2",TileMode="Tile",Viewport="0,0,1,1",Results=new[]{relative,absolute}},new JsonSerializerOptions{WriteIndented=true}));
 }
}
