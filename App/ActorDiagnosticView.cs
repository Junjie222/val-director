using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// Original diagnostic glyph renderer. It is never used by NativeStage or PNG export.
public sealed class ActorDiagnosticView:Grid
{
 readonly Viewport3D viewport=new();readonly Grid surface;readonly PerspectiveCamera camera=new(){NearPlaneDistance=1};readonly Dictionary<uint,(ModelVisual3D Visual,Model3DGroup Model)> glyphs=[];
 public ActorPlayback Data {get;private set;}
 public long TimeMs {get;private set;}
 public IReadOnlyList<ActorSeekResult> States {get;private set;}=[];
 public IReadOnlyList<uint> VisibleGuids {get;private set;}=[];
 public ActorDiagnosticView(ActorPlayback data)
 {
  Data=data;Background=new SolidColorBrush(Color.FromRgb(15,20,24));surface=new Grid{Width=1280,Height=720,Background=Background};surface.Children.Add(viewport);Children.Add(new Viewbox{Stretch=Stretch.Uniform,Child=surface});viewport.Camera=camera;
  var radius=Math.Sqrt(data.NativeBounds.SizeX*data.NativeBounds.SizeX+data.NativeBounds.SizeY*data.NativeBounds.SizeY+data.NativeBounds.SizeZ*data.NativeBounds.SizeZ)/2;var size=Math.Max(25,radius*.065);var index=0;
  foreach(var track in data.Tracks.Values.Where(t=>t.HasCharacterSamples))
  {
   var colors=new[]{Color.FromRgb(210,164,83),Color.FromRgb(104,193,188),Color.FromRgb(191,146,212),Color.FromRgb(228,157,130)};var color=colors[index++%colors.Length];var point=new Model3DGroup();
   point.Children.Add(Box(new(0,0,0),new(size*2,size*.22,size*.22),color));point.Children.Add(Box(new(0,0,0),new(size*.22,size*2,size*.22),color));point.Children.Add(Box(new(0,0,0),new(size*.22,size*.22,size*2),color));
   var direction=new Model3DGroup();direction.Children.Add(Box(new(0,size*2,0),new(size*.12,size*4,size*.12),color));direction.Children.Add(Box(new(0,size*4,0),new(size*.6,size*.3,size*.3),color));
   var model=new Model3DGroup();model.Children.Add(point);model.Children.Add(direction);var visual=new ModelVisual3D();viewport.Children.Add(visual);glyphs.Add(track.Guid,(visual,model));
  }
  FrameView();SetTime(0);
 }
 static GeometryModel3D Box(Point3D center,Vector3D extent,Color color)
 {
  var mesh=new MeshGeometry3D();var x=extent.X/2;var y=extent.Y/2;var z=extent.Z/2;foreach(var point in new[]{new Point3D(-x,-y,-z),new(x,-y,-z),new(x,y,-z),new(-x,y,-z),new(-x,-y,z),new(x,-y,z),new(x,y,z),new(-x,y,z)})mesh.Positions.Add(center+(Vector3D)point);
  foreach(var index in new[]{0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,3,7,6,3,6,2,0,4,7,0,7,3,1,2,6,1,6,5})mesh.TriangleIndices.Add(index);mesh.Freeze();var brush=new SolidColorBrush(color);brush.Freeze();var material=new EmissiveMaterial(brush);material.Freeze();var model=new GeometryModel3D(mesh,material){BackMaterial=material};model.Freeze();return model;
 }
 public void FrameView()
 {
  var pose=CameraNavigation.Frame(Data.NativeBounds,60);var basis=NativeStage.CameraBasis(pose);camera.Position=new(pose.X,pose.Y,pose.Z);camera.LookDirection=basis.Forward;camera.UpDirection=basis.Up;camera.FieldOfView=pose.Fov;camera.FarPlaneDistance=Math.Max(12000,Math.Sqrt(Data.NativeBounds.SizeX*Data.NativeBounds.SizeX+Data.NativeBounds.SizeY*Data.NativeBounds.SizeY+Data.NativeBounds.SizeZ*Data.NativeBounds.SizeZ)*8);
 }
 public void SetTime(long time)
 {
  States=Data.Sample(time);TimeMs=time;var visible=new List<uint>();foreach(var state in States)
  {
   if(!glyphs.TryGetValue(state.Guid,out var glyph))continue;var pose=state.Pose;if(pose is null||!ActorPlayback.IsCharacterClass(pose.ActorClassPath)){glyph.Visual.Content=null;continue;}
   glyph.Model.Transform=new TranslateTransform3D(pose.NativePosition.X,pose.NativePosition.Y,pose.NativePosition.Z);var rotation=new Transform3DGroup();rotation.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(1,0,0),pose.ViewPitchDeg)));rotation.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0,0,1),-pose.ViewYawDeg)));glyph.Model.Children[1].Transform=rotation;glyph.Visual.Content=glyph.Model;visible.Add(state.Guid);
  }VisibleGuids=visible.AsReadOnly();
 }
 public Point3D? RenderedOrigin(uint guid)=>glyphs.TryGetValue(guid,out var glyph)&&glyph.Visual.Content is not null?glyph.Model.Transform.Transform(new Point3D()):null;
 public Vector3D? RenderedDirection(uint guid)=>glyphs.TryGetValue(guid,out var glyph)&&glyph.Visual.Content is not null?glyph.Model.Children[1].Transform.Transform(new Vector3D(0,1,0)):null;
 public RenderTargetBitmap RenderDiagnosticFrame(int width=1280,int height=720)
 {if(width<320||height<240||width>4096||height>2160)throw new InvalidDataException("Diagnostic frame dimensions outside supported bounds.");surface.Width=width;surface.Height=height;surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);image.Render(surface);return image;}
}

