using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Recovered Chamber actor geometry at the recording's actual spawn transform and lifetime.
// Source component hierarchy/scale and material base colour are retained. The neutral mesh pose
// is a static subset: native formation, eye tracking, particles and material graphs are not evaluated.
internal static class HavenChamberWorld
{
 static readonly object gate=new();static IReadOnlyDictionary<string,RecordedPlayers.Part[]>? cached;
 internal static string DataDirectory=>Path.Combine(NativeVfx.DataDirectory,"chamber-world");
 internal static bool Available=>AbilityData.Available&&NativeVfx.AbilityPatchCompatible&&File.Exists(Path.Combine(DataDirectory,"world-manifest.json"))&&Environment.GetEnvironmentVariable("MVM_CHAMBER_ACTORS_OFF")!="1";
 internal static string? LoadFailure{get;private set;}
 static IReadOnlyDictionary<string,RecordedPlayers.Part[]> Load()
 {
  lock(gate)
  {
   if(cached is not null)return cached;
   var pins=new Dictionary<string,string>(StringComparer.Ordinal);
   using(var manifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(NativeVfx.DataDirectory,"manifest.json"))))
    foreach(var f in manifest.RootElement.GetProperty("files").EnumerateArray())pins.TryAdd(f.GetProperty("file").GetString()!,f.GetProperty("sha256").GetString()!);
   string FilePath(string relative)
   {
    var path=Path.GetFullPath(Path.Combine(DataDirectory,relative));
    if(Path.IsPathRooted(relative)||!path.StartsWith(Path.GetFullPath(DataDirectory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Chamber world source path escaped its bundle.");
    var key="chamber-world/"+relative.Replace('\\','/');
    if(!pins.TryGetValue(key,out var hash)||!File.Exists(path)||ProjectSession.Hash(path)!=hash)throw new InvalidDataException("Chamber world source changed: "+relative);
    return path;
   }
   using var doc=JsonDocument.Parse(File.ReadAllBytes(FilePath("world-manifest.json")));var root=doc.RootElement;
   if(root.GetProperty("schema").GetString()!="mvm-chamber-world-1")throw new InvalidDataException("Unsupported Chamber world source schema.");
   // Pin every external texture before the importer follows its GLB URI.
   if(root.TryGetProperty("files",out var files))foreach(var f in files.EnumerateArray())FilePath(f.GetProperty("file").GetString()!);
   var result=new Dictionary<string,RecordedPlayers.Part[]>(StringComparer.Ordinal);var share=new GltfScene.TextureShare();
   foreach(var actor in root.GetProperty("actors").EnumerateArray())
   {
    var classPath=actor.GetProperty("class_path").GetString()!;
    if(!classPath.StartsWith("/Game/Characters/Deadeye/",StringComparison.Ordinal))throw new InvalidDataException("Chamber world source agent mismatch.");
    var parts=new List<RecordedPlayers.Part>();
    foreach(var component in actor.GetProperty("components").EnumerateArray())
    {
     var rig=component.GetProperty("rig");var path=FilePath(rig.GetProperty("file").GetString()!);var hash=rig.GetProperty("sha256").GetString()!;
     if(ProjectSession.Hash(path)!=hash)throw new InvalidDataException("Chamber component rig pin changed.");
     var values=component.GetProperty("matrix_ue").EnumerateArray().Select(v=>v.GetDouble()).ToArray();
     if(values.Length!=16||values.Any(v=>!double.IsFinite(v)))throw new InvalidDataException("Chamber component transform invalid.");
     var matrix=new Matrix3D(values[0],values[1],values[2],values[3],values[4],values[5],values[6],values[7],values[8],values[9],values[10],values[11],values[12],values[13],values[14],values[15]);
     if(!matrix.HasInverse)throw new InvalidDataException("Chamber component transform is singular.");
     var normals=matrix;normals.OffsetX=normals.OffsetY=normals.OffsetZ=0;normals.Invert();normals=new(normals.M11,normals.M21,normals.M31,0,normals.M12,normals.M22,normals.M32,0,normals.M13,normals.M23,normals.M33,0,0,0,0,1);
     Material? materialOverride=null;var overrideDouble=false;
     if(component.TryGetProperty("material_override",out var appearance))
     {
      var texture=appearance.GetProperty("base_color");var texturePath=FilePath(texture.GetProperty("file").GetString()!);
      if(ProjectSession.Hash(texturePath)!=texture.GetProperty("sha256").GetString())throw new InvalidDataException("Chamber component base colour pin changed.");
      var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;using(var stream=File.OpenRead(texturePath)){bitmap.StreamSource=stream;bitmap.EndInit();}bitmap.Freeze();
      var brush=new ImageBrush(bitmap){TileMode=TileMode.Tile,Viewport=new System.Windows.Rect(0,0,1,1),ViewportUnits=BrushMappingMode.Absolute};brush.Freeze();materialOverride=new DiffuseMaterial(brush);materialOverride.Freeze();
      overrideDouble=appearance.TryGetProperty("double_sided",out var ds)&&ds.GetBoolean();
     }
     var scene=GltfScene.Load(path,100,classPath,share,(hash,"Chamber component rig changed."));
     foreach(var model in scene.Model.Children.OfType<GeometryModel3D>())
     {
      if(model.Geometry is not MeshGeometry3D mesh||materialOverride is null&&model.Material is null)continue;
      var vertices=new float[mesh.Positions.Count*12];
      for(var i=0;i<mesh.Positions.Count;i++)
      {
       var source=mesh.Positions[i];var position=matrix.Transform(new Point3D(source.X,-source.Y,source.Z));var n=mesh.Normals[i];n=normals.Transform(new Vector3D(n.X,-n.Y,n.Z));if(n.LengthSquared>1e-12)n.Normalize();var uv=mesh.TextureCoordinates.Count>i?mesh.TextureCoordinates[i]:default;var k=i*12;
       vertices[k]=(float)position.X;vertices[k+1]=(float)-position.Y;vertices[k+2]=(float)position.Z;vertices[k+3]=(float)n.X;vertices[k+4]=(float)-n.Y;vertices[k+5]=(float)n.Z;vertices[k+6]=(float)uv.X;vertices[k+7]=(float)uv.Y;vertices[k+11]=-1;
      }
      var material=materialOverride??model.Material!;
      parts.Add(new(vertices,mesh.TriangleIndices.ToArray(),material,overrideDouble||model.BackMaterial is not null,materialOverride is null&&scene.GpuBlendMaterials.Contains(material),materialOverride is not null||scene.GpuOpaqueAlphaMaterials.Contains(material)));
     }
    }
    if(parts.Count>0)result.Add(classPath,parts.ToArray());
   }
   return cached=result;
  }
 }
 internal static IReadOnlyList<RecordedPlayers.Instance> Sample(AbilityData data,long timeMs)
 {
  if(!Available)return [];
  try
  {
   var source=Load();return data.At(timeMs).Where(o=>source.ContainsKey(o.ClassPath)).Select(o=>new RecordedPlayers.Instance(o.ActorGuid,-1,o.LocationCm,o.YawDeg,source[o.ClassPath],source[o.ClassPath].Length,0,o.ClassPath,"chamber_native_actor_static_subset")).ToArray();
  }
  catch(Exception error)when(error is IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException)
  {LoadFailure=error.Message;lock(gate)cached??=new Dictionary<string,RecordedPlayers.Part[]>(StringComparer.Ordinal);return [];}
 }
}
