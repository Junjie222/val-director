using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using SharpGLTF.Schema2;
using N=System.Numerics;
namespace ValorantMvm;
sealed record NativePropEntry(string Id,string Name,string Group,string Source)
{public override string ToString()=>Name+" · "+Group;}
// A closed catalog: project files contain catalog ids, never arbitrary disk paths. All new native assets are hash pinned.
sealed class NativePropCatalog
{
 internal const string ManifestHash="22054b3cc44a7ed9b921cc8fb7652bd5d94f26d05d1c6507bbce697838ec33cd";
 readonly GltfScene scene;readonly Dictionary<string,JsonElement> native=[];readonly Dictionary<string,GeometryModel3D[]> map=[];
 readonly Dictionary<string,RecordedPlayers.Part[]> cache=[];readonly Queue<string> order=[];
 public IReadOnlyList<NativePropEntry> Entries {get;}
 internal NativePropCatalog(GltfScene source)
 {
  scene=source;var items=new List<NativePropEntry>();var root=Path.Combine(AppContext.BaseDirectory,"source-objects");var manifest=Path.Combine(root,"manifest.json");
  if(File.Exists(manifest)){using var doc=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(manifest,ManifestHash,1<<20));foreach(var e in doc.RootElement.GetProperty("props").EnumerateArray()){var id=e.GetProperty("id").GetString()!;native.Add(id,e.Clone());items.Add(new(id,e.GetProperty("name").GetString()!,"Props",e.GetProperty("source").GetString()!));}}
  if(NativeVfx.BundleAvailable)foreach(var id in NativeVfx.LoadBundled().MeshPaths.Order(StringComparer.Ordinal))items.Add(new("vfx:"+id,Path.GetFileName(id),"Abilities",id));
  var weapons=Path.Combine(AppContext.BaseDirectory,"source-players","weapons","weapons-manifest.json");if(File.Exists(weapons)){using var d=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(weapons,GeneralPovWeapon.ManifestSha256,1<<20));foreach(var e in d.RootElement.GetProperty("weapons").EnumerateArray()){var file=e.GetProperty("file").GetString()!;var id="weapon:"+Path.GetFileNameWithoutExtension(file);native[id]=e.Clone();items.Add(new(id,Path.GetFileNameWithoutExtension(file),"Weapons",file));}}
  foreach(var group in scene.GpuLeafSource.GroupBy(p=>p.Value.Node).OrderBy(g=>g.Key))
  {var models=group.Select(p=>p.Key).ToArray();if(models.Length==0||models.Sum(m=>((MeshGeometry3D)m.Geometry).TriangleIndices.Count)>300000)continue;var id="map:"+group.Key;map[id]=models;var material=models.Select(m=>scene.GpuSourceMaterialNames.GetValueOrDefault(m.Material)).FirstOrDefault(n=>n is not null)??"Map mesh";var vegetation=HavenVegetationCatalog.Name(scene.SourceSha256,group.Key,group.First().Value.Mesh);items.Add(new(id,vegetation??material+" #"+group.Key,vegetation is null?"Map":"Vegetation",scene.SourceSha256+" node "+group.Key));}
  Entries=items;
 }
 static string Pin(string root,JsonElement e,string pathKey="file",string hashKey="sha256")
 {
  var name=e.GetProperty(pathKey).GetString()!;var path=Path.GetFullPath(Path.Combine(root,name));if(Path.IsPathRooted(name)||name.Contains("..")||!path.StartsWith(Path.GetFullPath(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Native prop path escaped its data root.");
  if(new FileInfo(path).Length>256*1024*1024||ProjectSession.Hash(path)!=e.GetProperty(hashKey).GetString())throw new InvalidDataException("Native prop asset is missing or changed.");return path;
 }
 internal static RecordedPlayers.Part Part(MeshGeometry3D g,System.Windows.Media.Media3D.Material mat,bool doubled,bool blend,bool opaque,Vector3D offset=default)
 {
  var v=new float[g.Positions.Count*12];for(var i=0;i<g.Positions.Count;i++){var p=g.Positions[i]+offset;var n=g.Normals.Count>i?g.Normals[i]:new Vector3D(0,0,1);var uv=g.TextureCoordinates.Count>i?g.TextureCoordinates[i]:default;var k=i*12;v[k]=(float)p.X;v[k+1]=(float)p.Y;v[k+2]=(float)p.Z;v[k+3]=(float)n.X;v[k+4]=(float)n.Y;v[k+5]=(float)n.Z;v[k+6]=(float)uv.X;v[k+7]=(float)uv.Y;v[k+11]=-1;}return new(v,g.TriangleIndices.ToArray(),mat,doubled,blend,opaque);
 }
 internal RecordedPlayers.Part[] Load(string id)
 {
  if(cache.TryGetValue(id,out var existing))return existing;if(!Entries.Any(e=>e.Id==id))throw new InvalidDataException("Native prop is unavailable in this asset catalog.");var parts=new List<RecordedPlayers.Part>();
  if(id.StartsWith("vfx:",StringComparison.Ordinal))
  {
   var vfx=NativeVfx.LoadBundled();var mesh=vfx.Mesh(id[4..])??throw new InvalidDataException("Native mesh could not be recovered.");
   foreach(var s in mesh.Sections){var g=new MeshGeometry3D{Positions=new(s.Positions.Select(p=>new Point3D(p.X,-p.Y,p.Z))),Normals=new(s.Normals.Select(n=>new Vector3D(n.X,-n.Y,n.Z))),TextureCoordinates=new(s.Uvs),TriangleIndices=new(s.Indices)};var surface=vfx.SurfaceFor(s.Slot<mesh.Slots.Length?mesh.Slots[s.Slot]:null);Brush brush=Brushes.LightGray;if(surface is not null){var b=BitmapSource.Create(surface.Width,surface.Height,96,96,PixelFormats.Bgra32,null,surface.Bgra,surface.Width*4);b.Freeze();brush=new ImageBrush(b){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,1,1)};brush.Freeze();}System.Windows.Media.Media3D.Material m=surface?.Unlit==true?new EmissiveMaterial(brush):new DiffuseMaterial(brush);m.Freeze();parts.Add(Part(g,m,true,surface is {Opaque:false},surface?.Opaque??true));}
  }
  else if(id.StartsWith("map:",StringComparison.Ordinal))
  {var models=map[id];var bounds=models.Aggregate(Rect3D.Empty,(b,m)=>{b.Union(m.Bounds);return b;});var offset=new Vector3D(-bounds.X-bounds.SizeX/2,-bounds.Y-bounds.SizeY/2,-bounds.Z);foreach(var m in models)parts.Add(Part((MeshGeometry3D)m.Geometry,m.Material,m.BackMaterial is not null,scene.GpuBlendMaterials.Contains(m.Material),scene.GpuOpaqueAlphaMaterials.Contains(m.Material),offset));}
  else if(id.StartsWith("weapon:",StringComparison.Ordinal))
  {var root=Path.Combine(AppContext.BaseDirectory,"source-players","weapons");var asset=GltfScene.Load(Pin(root,native[id]),100);foreach(var m in asset.Model.Children.OfType<GeometryModel3D>())parts.Add(Part((MeshGeometry3D)m.Geometry,m.Material,m.BackMaterial is not null,asset.GpuBlendMaterials.Contains(m.Material),asset.GpuOpaqueAlphaMaterials.Contains(m.Material)));}
  else
  {
   var root=Path.Combine(AppContext.BaseDirectory,"source-objects");var e=native[id];using var stream=File.OpenRead(Pin(root,e));var model=ModelRoot.ReadGLB(stream,new ReadSettings{Validation=SharpGLTF.Validation.ValidationMode.Skip});var bitmap=new BitmapImage(new Uri(Pin(root,e,"texture","textureSha256")));bitmap.Freeze();var brush=new ImageBrush(bitmap){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,1,1)};brush.Freeze();
   foreach(var node in model.LogicalNodes.Where(n=>n.Mesh is not null))foreach(var prim in node.Mesh.Primitives)
   {var ps=prim.GetVertexAccessor("POSITION").AsVector3Array();var ns=prim.GetVertexAccessor("NORMAL").AsVector3Array();var uv=prim.GetVertexAccessor("TEXCOORD_0").AsVector2Array();N.Matrix4x4.Invert(node.WorldMatrix,out var inv);var normal=N.Matrix4x4.Transpose(inv);var g=new MeshGeometry3D();for(var i=0;i<ps.Count;i++){var p=N.Vector3.Transform(ps[i],node.WorldMatrix);var n=N.Vector3.Normalize(N.Vector3.TransformNormal(ns[i],normal));g.Positions.Add(new(p.X*100,-p.Z*100,p.Y*100));g.Normals.Add(new(n.X,-n.Z,n.Y));g.TextureCoordinates.Add(new(uv[i].X,uv[i].Y));}g.TriangleIndices=new(prim.GetIndices().Select(x=>(int)x));System.Windows.Media.Media3D.Material mat=prim.Material.LogicalIndex==0?new DiffuseMaterial(brush):new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(225,255,255)));mat.Freeze();parts.Add(Part(g,mat,true,false,true));}
  }
  var result=parts.ToArray();if(result.Sum(p=>p.Indices.Length)>3_000_000)throw new InvalidDataException("Prop exceeds one million triangles.");cache[id]=result;order.Enqueue(id);while(order.Count>SceneObjects.MaxObjects)cache.Remove(order.Dequeue());return result;
 }
}
