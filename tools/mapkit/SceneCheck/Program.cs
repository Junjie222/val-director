// SceneCheck (mapkit): loads a scene GLB with SharpGLTF 1.0.6 (the app's own glTF library, Strict validation) and replays
// the acceptance rules of the app importer (desktop/GltfScene.cs LoadLegacy) without WPF: preflight (GLB 2 container, JSON
// <= 16 MiB, no URIs, only KHR_materials_unlit may be required), no skins/animation/morphs, triangles only, no vertex
// colours, positions required, a textured primitive needs its UV set, no texture transforms, PNG/JPEG base colour, the
// decoded-pixel budget charged per material (decode width min(2048, w), <= 64 M, height <= 8192), transformed positions
// within +-1e6 (scale 100, the replay scene's), per-vertex normals valid after the normal matrix, and the 3.2 M triangle cap
// (reported, not enforced, so an over-budget scene still yields its numbers). A primitive becomes a leaf when at least one
// triangle survives the same degenerate-face test (|cross|^2 >= 1e-16 after transform). Camera-relative and replay-bolt
// nodes (asset extras) are counted apart from world leaves, so the Pearl app scene must report its 9,271 world leaves.
// Far scenery the assembler names may reach 1.5e6 and a sky dome 3e8, as in the app (MapFarVista.cs, SourceSkyDome.cs).
// Usage: SceneCheck <scene.glb> <new-report.json> [--sky | --far <node,node,...>]
using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using SharpGLTF.Schema2;

var sky=args.Length==3&&args[2]=="--sky";var farNodes=args.Length==4&&args[2]=="--far"?args[3].Split(',').Select(int.Parse).ToHashSet():[];
if(args.Length!=2&&!sky&&farNodes.Count==0){Console.Error.WriteLine("usage: SceneCheck <scene.glb> <new-report.json> [--sky | --far <node,node,...>]");return 2;}
if(File.Exists(args[1])){Console.Error.WriteLine("report exists; refusing");return 2;}
var bytes=File.ReadAllBytes(args[0]);var refusals=new List<string>();
uint U(int o)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(o,4));
if(bytes.Length<20||bytes.Length>256*1024*1024)refusals.Add("GLB size must be between 20 bytes and 256 MiB");
if(U(0)!=0x46546c67||U(4)!=2||U(8)!=bytes.Length||U(16)!=0x4e4f534a)refusals.Add("Invalid GLB 2 container");
var jsonLength=(int)U(12);if(jsonLength==0||jsonLength>16*1024*1024)refusals.Add("Invalid GLB JSON chunk (size)");
using var doc=JsonDocument.Parse(bytes.AsMemory(20,jsonLength));var root=doc.RootElement;
foreach(var name in new[]{"buffers","images"})if(root.TryGetProperty(name,out var entries))foreach(var e in entries.EnumerateArray())if(e.TryGetProperty("uri",out _))refusals.Add("URI resource");
if(root.TryGetProperty("extensionsRequired",out var req))foreach(var e in req.EnumerateArray())if(e.GetString()!="KHR_materials_unlit")refusals.Add("required extension "+e.GetString());
var relative=new HashSet<int>();var bolt=-1;string note="";
if(root.GetProperty("asset").TryGetProperty("extras",out var ex)&&ex.ValueKind==JsonValueKind.Object)
{
 if(ex.TryGetProperty("mvmCameraRelativeNodes",out var rn))foreach(var i in rn.EnumerateArray())relative.Add(i.GetInt32());
 if(ex.TryGetProperty("mvmReplayBoltNode",out var b))bolt=b.GetInt32();
 if(ex.TryGetProperty("mvmScopeNote",out var n)){note=n.GetString()??"";if(note.Length>512||note.Any(char.IsControl))refusals.Add("scope note exceeds 512 characters or has control characters");}
}
ModelRoot model;
try{using var stream=new MemoryStream(bytes,false);model=ModelRoot.ReadGLB(stream,new SharpGLTF.Schema2.ReadSettings{Validation=SharpGLTF.Validation.ValidationMode.Strict});}
catch(Exception e){refusals.Add("SharpGLTF Strict read failed: "+e.GetBaseException().Message);Write(new{Refusals=refusals});return 1;}
if(model.LogicalSkins.Count>0||model.LogicalAnimations.Count>0)refusals.Add("skins or animations");
var scene=model.DefaultScene??model.LogicalScenes.First();
long triangles=0,emitted=0,degenerate=0,decoded=0;int worldLeaves=0,relativeLeaves=0,boltLeaves=0,emptyPrimitives=0,textured=0;double maxAbs=0,maxFar=0;
var materials=new HashSet<Material>();var visited=new HashSet<Node>();var leafHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
void Charge(Material? m)
{
 if(m is null||!materials.Add(m))return;var channel=m.FindChannel("BaseColor");if(channel?.Texture is not Texture t)return;
 if(channel.Value.TextureTransform is not null)refusals.Add("texture transform on "+m.Name);
 var content=t.PrimaryImage.Content;if(!content.IsPng&&!content.IsJpg){refusals.Add("base colour not PNG/JPEG: "+m.Name);return;}
 int w=0,h=0;if(content.IsPng){var s=content.Content.Span;w=BinaryPrimitives.ReadInt32BigEndian(s.Slice(16,4));h=BinaryPrimitives.ReadInt32BigEndian(s.Slice(20,4));}
 var pw=Math.Min(2048,w);var ph=Math.Max(1,(long)h*pw/Math.Max(1,w));if(ph>8192||pw*ph+decoded>64_000_000)refusals.Add("decoded texture budget exceeded at "+m.Name);decoded+=pw*ph;textured++;
}
void Visit(Node node,int depth)
{
 if(depth>128||!visited.Add(node)){refusals.Add("invalid hierarchy");return;}
 var isRelative=relative.Contains(node.LogicalIndex);var isBolt=node.LogicalIndex==bolt;
 if(node.Mesh is Mesh mesh)
 {
  var matrix=node.WorldMatrix;if(!Matrix4x4.Invert(matrix,out var inverse)){refusals.Add("singular node transform "+node.LogicalIndex);return;}
  var isFar=farNodes.Contains(node.LogicalIndex);
  var normalMatrix=Matrix4x4.Transpose(inverse);var reversed=matrix.GetDeterminant()<0;
  foreach(var primitive in mesh.Primitives)
  {
   if(primitive.MorphTargetsCount>0||primitive.DrawPrimitiveType!=PrimitiveType.TRIANGLES){refusals.Add("non-triangle or morph primitive");continue;}
   if(primitive.GetVertexAccessor("COLOR_0") is not null||primitive.GetVertexAccessor("COLOR_1") is not null){refusals.Add("vertex colours");continue;}
   var positions=primitive.GetVertexAccessor("POSITION")?.AsVector3Array();if(positions is null){refusals.Add("primitive without positions");continue;}
   var normals=primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();var channel=primitive.Material?.FindChannel("BaseColor");
   var uv=primitive.GetVertexAccessor("TEXCOORD_"+(channel?.Texture is not null?channel.Value.TextureCoordinate:0))?.AsVector2Array();
   if(channel?.Texture is not null&&uv is null){refusals.Add("textured primitive without its UV set");continue;}
   var leafVertices=0;
   foreach(var tri in primitive.GetTriangleIndices())
   {
    triangles++;if(isRelative)continue;
    var idx=reversed?new[]{tri.Item1,tri.Item3,tri.Item2}:new[]{tri.Item1,tri.Item2,tri.Item3};
    var p=idx.Select(i=>{var v=Vector3.Transform(positions[i],matrix);var q=new Vector3d(v.X*100d,-v.Z*100d,v.Y*100d);var reach=Math.Max(Math.Abs(q.X),Math.Max(Math.Abs(q.Y),Math.Abs(q.Z)));if(isFar)maxFar=Math.Max(maxFar,reach);else maxAbs=Math.Max(maxAbs,reach);return q;}).ToArray();
    var face=Vector3d.Cross(p[1]-p[0],p[2]-p[0]);if(face.LengthSquared<1e-16){degenerate++;continue;}
    emitted++;leafVertices+=3;
    if(normals is not null)foreach(var i in idx){var n=Vector3.TransformNormal(normals[i],normalMatrix);var d=new Vector3d(n.X,-n.Z,n.Y);if(!double.IsFinite(d.LengthSquared)||d.LengthSquared<1e-16)refusals.Add("invalid normal at node "+node.LogicalIndex);}
    if(uv is not null)foreach(var i in idx)if(!float.IsFinite(uv[i].X)||!float.IsFinite(uv[i].Y))refusals.Add("invalid UV at node "+node.LogicalIndex);
   }
   if(isRelative){relativeLeaves++;Charge(primitive.Material);continue;}
   if(leafVertices==0){emptyPrimitives++;continue;}
   Charge(primitive.Material);
   if(isBolt)boltLeaves++;else{worldLeaves++;leafHash.AppendData(BitConverter.GetBytes(node.LogicalIndex));leafHash.AppendData(BitConverter.GetBytes(primitive.LogicalIndex));}
  }
 }
 foreach(var child in node.VisualChildren)Visit(child,depth+1);
}
foreach(var node in scene.VisualChildren)Visit(node,0);
if(maxAbs>(sky?300_000_000:1_000_000))refusals.Add(sky?"sky positions exceed +-3e8":"transformed positions exceed +-1e6");
if(maxFar>1_500_000)refusals.Add("far scenery positions exceed +-1.5e6");
var distinct=refusals.Distinct().ToArray();
Write(new{Schema="mapkit-scene-check/1",Glb=Path.GetFullPath(args[0]),Sha256=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),Bytes=bytes.Length,JsonBytes=jsonLength,
 SharpGltf=typeof(ModelRoot).Assembly.GetName().Version?.ToString(),Nodes=model.LogicalNodes.Count,Meshes=model.LogicalMeshes.Count,Materials=model.LogicalMaterials.Count,Images=model.LogicalImages.Count,
 WorldLeaves=worldLeaves,CameraRelativeLeaves=relativeLeaves,ReplayBoltLeaves=boltLeaves,PrimitivesWithoutEmittedTriangles=emptyPrimitives,
 IndexedTriangles=triangles,EmittedTriangles=emitted,DegenerateTrianglesSkipped=degenerate,TriangleCap=3_200_000,FitsTriangleCap=triangles<=3_200_000,
 DecodedBaseColourPixels=decoded,PixelBudget=64_000_000,TexturedMaterials=textured,MaxAbsPositionCm=maxAbs,MaxFarPositionCm=maxFar,ScopeNoteLength=note.Length,
 WorldLeafOrderSha256=Convert.ToHexString(leafHash.GetHashAndReset()).ToLowerInvariant(),Refusals=distinct,AcceptedApartFromTriangleCap=distinct.Length==0});
Console.WriteLine($"world leaves {worldLeaves}, triangles {triangles} (emitted {emitted}), pixels {decoded}, refusals {distinct.Length}");
return distinct.Length==0?0:1;
void Write(object value){using var s=new FileStream(args[1],FileMode.CreateNew,FileAccess.Write);JsonSerializer.Serialize(s,value,new JsonSerializerOptions{WriteIndented=true});}
readonly record struct Vector3d(double X,double Y,double Z)
{
 public static Vector3d operator-(Vector3d a,Vector3d b)=>new(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
 public static Vector3d Cross(Vector3d a,Vector3d b)=>new(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
 public double LengthSquared=>X*X+Y*Y+Z*Z;
}
