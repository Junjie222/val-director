using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using SharpGLTF.Schema2;
namespace ValorantMvm;
public sealed class GltfScene
{
 public Model3DGroup Model {get;}=new();
 public Model3DGroup CameraRelativeModel {get;}=new();
 public Model3DGroup ReplayBoltModel {get;}=new();
 public ViewmodelAnimation? ReplayAnimation {get;internal set;}
 public ViewmodelAdditive? ReplayAdditive {get;internal set;}
 public int CameraRelativeTriangleCount {get;private set;}
 public Rect3D Bounds {get;private set;}=Rect3D.Empty;
 public int TriangleCount {get;private set;}
 public int TexturedMaterials {get;private set;}
 internal int PeakVertexReuseCache {get;private set;}
 // Beyond this transient cache budget, emit vertices normally. Geometry is never dropped.
 internal const int MaximumVertexReuseCache=65_536;
 public string Name {get;private set;}="Imported static scene";
 public string ScopeNote {get;private set;}="";
 public string SourceSha256 {get;private set;}="";
 public const long MaximumBytes=256*1024*1024;
 public static GltfScene Load(string path,double scale,string? displayName=null)
 =>LoadCore(path,scale,displayName,null);
 internal static GltfScene LoadProfiled(string path,double scale,SceneLoadTiming timing)
 =>LoadCore(path,scale,null,timing);
 static GltfScene LoadCore(string path,double scale,string? displayName,SceneLoadTiming? timing)
 {
  if(!double.IsFinite(scale)||scale<=0||scale>10000)throw new InvalidDataException("Scene scale must be finite, positive and at most 10000.");
  if(!string.Equals(Path.GetExtension(path),".glb",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Select a self-contained static .glb.");
  byte[] bytes;using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){if(input.Length<20||input.Length>MaximumBytes)throw new InvalidDataException("GLB size must be between 20 bytes and 256 MiB.");bytes=new byte[(int)input.Length];input.ReadExactly(bytes);}
  try{Preflight(bytes);}catch(JsonException error){throw new InvalidDataException("Invalid GLB JSON chunk.",error);}
  try
  {
   using var stream=new MemoryStream(bytes,false);var model=ModelRoot.ReadGLB(stream,new ReadSettings{Validation=SharpGLTF.Validation.ValidationMode.Strict});
   if(model.LogicalSkins.Count>0||model.LogicalAnimations.Count>0)throw new InvalidDataException("This importer supports static scenes; skinning and animation are not supported.");
   var scene=model.DefaultScene??model.LogicalScenes.FirstOrDefault()??throw new InvalidDataException("GLB has no scene.");var result=new GltfScene{Name=displayName??Path.GetFileNameWithoutExtension(path),ScopeNote=ReadScopeNote(bytes),SourceSha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant()};var cameraRelative=ReadCameraRelativeNodes(bytes);var replayBolt=ReadReplayBoltNode(bytes);var visited=new HashSet<Node>();var materials=new Dictionary<SharpGLTF.Schema2.Material,System.Windows.Media.Media3D.Material>();long decodedPixels=0;
   Point3D Point(Vector3 point){var p=new Point3D(point.X*scale,-point.Z*scale,point.Y*scale);if(!double.IsFinite(p.X)||!double.IsFinite(p.Y)||!double.IsFinite(p.Z)||Math.Abs(p.X)>1_000_000||Math.Abs(p.Y)>1_000_000||Math.Abs(p.Z)>1_000_000)throw new InvalidDataException("Transformed scene positions exceed supported bounds.");return p;}
   Vector3D Normal(Vector3 n)=>new(n.X,-n.Z,n.Y);
   System.Windows.Media.Media3D.Material MaterialFor(SharpGLTF.Schema2.Material? source)
   {
    if(source is not null&&materials.TryGetValue(source,out var cached))return cached;
    var channel=source?.FindChannel("BaseColor");var color=channel?.Color??Vector4.One;Brush brush;
    if(channel?.Texture is Texture texture)
    {
     if(channel.Value.TextureTransform is not null)throw new InvalidDataException("Texture transforms are not supported; bake them into UV coordinates.");
     var content=texture.PrimaryImage.Content;if(!content.IsPng&&!content.IsJpg)throw new InvalidDataException("Embedded base-color texture must be PNG or JPEG.");
     using var imageStream=content.Open();var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=imageStream;var decoder=BitmapDecoder.Create(imageStream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.None);var originalWidth=decoder.Frames[0].PixelWidth;var predictedWidth=Math.Min(2048,originalWidth);var predictedHeight=Math.Max(1,(long)decoder.Frames[0].PixelHeight*predictedWidth/Math.Max(1,originalWidth));if(predictedHeight>8192||predictedWidth*predictedHeight+decodedPixels>32_000_000)throw new InvalidDataException("Texture dimensions exceed decoded pixel budget.");imageStream.Position=0;bitmap.DecodePixelWidth=predictedWidth;bitmap.EndInit();
     decodedPixels+=(long)bitmap.PixelWidth*bitmap.PixelHeight;if(decodedPixels>32_000_000||bitmap.PixelHeight>8192)throw new InvalidDataException("Decoded texture budget exceeded (32 million pixels).");
     var converted=new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);var stride=converted.PixelWidth*4;var pixels=new byte[stride*converted.PixelHeight];converted.CopyPixels(pixels,stride,0);
     var red=MaterialColorMath.TintTable(color.X);var green=MaterialColorMath.TintTable(color.Y);var blue=MaterialColorMath.TintTable(color.Z);
     for(var i=0;i<pixels.Length;i+=4){pixels[i]=blue[pixels[i]];pixels[i+1]=green[pixels[i+1]];pixels[i+2]=red[pixels[i+2]];var alpha=(byte)Math.Clamp(pixels[i+3]*color.W,0,255);pixels[i+3]=(source?.Alpha??AlphaMode.OPAQUE) switch{AlphaMode.OPAQUE=>255,AlphaMode.MASK=>alpha/255d>=(source?.AlphaCutoff??.5f)?(byte)255:(byte)0,_=>alpha};}
     var tinted=BitmapSource.Create(converted.PixelWidth,converted.PixelHeight,96,96,PixelFormats.Bgra32,null,pixels,stride);tinted.Freeze();brush=new ImageBrush(tinted){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.RelativeToBoundingBox};result.TexturedMaterials++;
    }
    else brush=new SolidColorBrush(Color.FromScRgb(color.W,color.X,color.Y,color.Z));
    brush.Freeze();System.Windows.Media.Media3D.Material material=source?.Unlit==true?new EmissiveMaterial(brush):new DiffuseMaterial(brush);material.Freeze();if(source is not null)materials.Add(source,material);return material;
   }
   void Visit(Node node,int depth)
   {
    if(depth>128||!visited.Add(node))throw new InvalidDataException("Invalid or excessively deep scene hierarchy.");
    var relative=cameraRelative.Contains(node.LogicalIndex);
    var bolt=node.LogicalIndex==replayBolt;
    if(bolt&&(relative||node.Mesh is null||node.VisualChildren.Any()))throw new InvalidDataException("Replay bolt must be a static world leaf mesh.");
    if(relative&&(node.Mesh is null||node.VisualChildren.Any()))throw new InvalidDataException("Camera-relative nodes must be static leaf meshes.");
    if(node.Mesh is Mesh mesh)
    {
     var matrix=node.WorldMatrix;if(!Matrix4x4.Invert(matrix,out var inverse))throw new InvalidDataException("Node transform is singular.");var normalMatrix=Matrix4x4.Transpose(inverse);var reversed=matrix.GetDeterminant()<0;
     foreach(var primitive in mesh.Primitives)
     {
      if(primitive.MorphTargetsCount>0||primitive.DrawPrimitiveType!=PrimitiveType.TRIANGLES)throw new InvalidDataException("Only static triangle primitives are supported.");
      if(primitive.GetVertexAccessor("COLOR_0") is not null||primitive.GetVertexAccessor("COLOR_1") is not null)throw new InvalidDataException("Vertex colors are not supported by this renderer. Bake them into base-color textures or material colors, then reimport the GLB.");
      var positions=primitive.GetVertexAccessor("POSITION")?.AsVector3Array()??throw new InvalidDataException("Primitive has no positions.");var normals=primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();var channel=primitive.Material?.FindChannel("BaseColor");var uv=channel?.Texture is not null?primitive.GetVertexAccessor("TEXCOORD_"+channel.Value.TextureCoordinate)?.AsVector2Array():null;if(channel?.Texture is not null&&uv is null)throw new InvalidDataException("Textured primitive has no matching UV coordinates.");
      var geometryClock=timing is null?null:System.Diagnostics.Stopwatch.StartNew();var geometry=new MeshGeometry3D();
      // Each primitive has one position/UV per source index. Exact normalized normals
      // split hard edges; sharing never crosses material or node boundaries.
      var vertices=new Dictionary<(int Source,Vector3D Normal),int>();
      foreach(var triangle in primitive.GetTriangleIndices())
      {
       if(++result.TriangleCount>1_000_000)throw new InvalidDataException("Scene exceeds one million triangles.");
       if(relative)result.CameraRelativeTriangleCount++;
       var indices=reversed?new[]{triangle.Item1,triangle.Item3,triangle.Item2}:new[]{triangle.Item1,triangle.Item2,triangle.Item3};var points=indices.Select(index=>Point(Vector3.Transform(positions[index],matrix))).ToArray();var face=Vector3D.CrossProduct(points[1]-points[0],points[2]-points[0]);if(face.LengthSquared<1e-16)continue;face.Normalize();
       for(var i=0;i<3;i++)
       {
        var index=indices[i];var n=normals is not null?Normal(Vector3.TransformNormal(normals[index],normalMatrix)):face;if(!double.IsFinite(n.LengthSquared)||n.LengthSquared<1e-16)throw new InvalidDataException("Invalid mesh normal.");n.Normalize();
        var texcoord=new Point();if(uv is not null){var t=uv[index];if(!float.IsFinite(t.X)||!float.IsFinite(t.Y))throw new InvalidDataException("Invalid UV coordinates.");texcoord=new Point(t.X,t.Y);}
        if(!vertices.TryGetValue((index,n),out var outputIndex))
        {
         outputIndex=geometry.Positions.Count;if(vertices.Count<MaximumVertexReuseCache){vertices.Add((index,n),outputIndex);result.PeakVertexReuseCache=Math.Max(result.PeakVertexReuseCache,vertices.Count);}geometry.Positions.Add(points[i]);geometry.Normals.Add(n);if(uv is not null)geometry.TextureCoordinates.Add(texcoord);if(!relative){var bounds=result.Bounds;bounds.Union(points[i]);result.Bounds=bounds;}
        }
        geometry.TriangleIndices.Add(outputIndex);
       }
      }
      if(geometry.Positions.Count==0)continue;geometry.Freeze();if(timing is not null)timing.GeometryMilliseconds+=geometryClock!.Elapsed.TotalMilliseconds;
      var materialClock=timing is null?null:System.Diagnostics.Stopwatch.StartNew();var material=MaterialFor(primitive.Material);if(timing is not null)timing.MaterialMilliseconds+=materialClock!.Elapsed.TotalMilliseconds;
      var visual=new GeometryModel3D(geometry,material){BackMaterial=primitive.Material?.DoubleSided==true?material:null};visual.Freeze();(relative?result.CameraRelativeModel:bolt?result.ReplayBoltModel:result.Model).Children.Add(visual);
     }
    }
    foreach(var child in node.VisualChildren)Visit(child,depth+1);
   }
   foreach(var node in scene.VisualChildren)Visit(node,0);if(cameraRelative.Any(i=>!visited.Any(n=>n.LogicalIndex==i))||(replayBolt>=0&&!visited.Any(n=>n.LogicalIndex==replayBolt)))throw new InvalidDataException("State or camera-relative node is outside the active scene.");if(result.Bounds.IsEmpty||result.Model.Children.Count==0)throw new InvalidDataException("Scene has no renderable world triangle geometry.");result.Model.Freeze();result.CameraRelativeModel.Freeze();result.ReplayBoltModel.Freeze();return result;
  }
  catch(InvalidDataException){throw;}catch(Exception error)when(error is not OutOfMemoryException){throw new InvalidDataException("GLB rejected: "+error.Message,error);}
 }
 static string ReadScopeNote(byte[] bytes)
 {
  using var document=JsonDocument.Parse(bytes.AsMemory(20,(int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12,4))));
  if(!document.RootElement.TryGetProperty("asset",out var asset)||!asset.TryGetProperty("extras",out var extras)||extras.ValueKind!=JsonValueKind.Object||!extras.TryGetProperty("mvmScopeNote",out var value))return "";
  if(value.ValueKind!=JsonValueKind.String)throw new InvalidDataException("Scene scope note must be text.");
  var note=value.GetString()!;if(note.Length>512||note.Any(char.IsControl))throw new InvalidDataException("Scene scope note exceeds supported text bounds.");return note;
 }
 static HashSet<int> ReadCameraRelativeNodes(byte[] bytes)
 {
  using var document=JsonDocument.Parse(bytes.AsMemory(20,(int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12,4))));var root=document.RootElement;
  if(!root.TryGetProperty("asset",out var asset)||!asset.TryGetProperty("extras",out var extras)||extras.ValueKind!=JsonValueKind.Object||!extras.TryGetProperty("mvmCameraRelativeNodes",out var value))return [];
  if(value.ValueKind!=JsonValueKind.Array||value.GetArrayLength()>32)throw new InvalidDataException("Camera-relative mesh list must contain at most 32 node indices.");
  var count=root.GetProperty("nodes").GetArrayLength();var indices=new HashSet<int>();foreach(var item in value.EnumerateArray())if(!item.TryGetInt32(out var index)||index<0||index>=count||!indices.Add(index))throw new InvalidDataException("Invalid camera-relative mesh node index.");return indices;
 }
 static int ReadReplayBoltNode(byte[] bytes)
 {
  using var json=JsonDocument.Parse(bytes.AsMemory(20,(int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12,4))));var root=json.RootElement;if(!root.GetProperty("asset").TryGetProperty("extras",out var extras)||extras.ValueKind!=JsonValueKind.Object||!extras.TryGetProperty("mvmReplayBoltNode",out var value))return -1;
  if(!value.TryGetInt32(out var index)||index<0||index>=root.GetProperty("nodes").GetArrayLength())throw new InvalidDataException("Invalid replay bolt mesh node.");return index;
 }
 static void Preflight(byte[] bytes)
 {
  uint U(int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset,4));
  if(U(0)!=0x46546c67||U(4)!=2||U(8)!=bytes.Length||U(16)!=0x4e4f534a)throw new InvalidDataException("Invalid GLB 2 container.");var length=U(12);if(length==0||length>16*1024*1024||length>bytes.Length-20)throw new InvalidDataException("Invalid GLB JSON chunk.");
  using var json=JsonDocument.Parse(bytes.AsMemory(20,(int)length));var root=json.RootElement;
  foreach(var name in new[]{"buffers","images"})if(root.TryGetProperty(name,out var entries))foreach(var entry in entries.EnumerateArray())if(entry.TryGetProperty("uri",out _))throw new InvalidDataException("Self-contained GLB required: external and URI resources are refused before loading.");
  if(root.TryGetProperty("extensionsRequired",out var required))foreach(var extension in required.EnumerateArray())if(extension.GetString()!="KHR_materials_unlit")throw new InvalidDataException("Required glTF extension/compression is unsupported: "+extension.GetString());
 }
 public CameraShot FrameShot(DemoEntry demo)
 {
  var shot=CameraMath.CreateShot(demo,"Imported scene framing");
  for(var i=0;i<2;i++){var key=shot.Keys[i];var pose=CameraNavigation.Frame(Bounds,60,16d/9,i==0?-.18:.18);key.X=pose.X;key.Y=pose.Y;key.Z=pose.Z;key.Yaw=pose.Yaw;key.Pitch=pose.Pitch;key.Roll=pose.Roll;key.Fov=pose.Fov;}return shot;
 }
}
internal sealed class SceneLoadTiming
{
 public double GeometryMilliseconds {get;set;}
 public double MaterialMilliseconds {get;set;}
}
