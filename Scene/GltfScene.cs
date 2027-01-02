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
 sealed record SourceMaterialName(string Value);
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Windows.Media.Media3D.Material,SourceMaterialName> materialSourceNames=new();
 internal static string? SourceNameOf(System.Windows.Media.Media3D.Material material)=>materialSourceNames.TryGetValue(material,out var name)?name.Value:null;
 internal static void RememberSourceName(System.Windows.Media.Media3D.Material material,string name)=>materialSourceNames.GetValue(material,_=>new(name));
 public Model3DGroup Model {get;}=new();
 public Model3DGroup CameraRelativeModel {get;}=new();
 public Model3DGroup ReplayBoltModel {get;}=new();
 public ViewmodelAnimation? ReplayAnimation {get;internal set;}
 public ViewmodelAdditive? ReplayAdditive {get;internal set;}
 public BasePistolViewmodel? ReplayBasePistol {get;internal set;}
 public AkViewmodel? ReplayAk {get;internal set;}
 public ReconstructionAnimation? ReplayReconstruction {get;internal set;}
 // A whole-match replay world without the owned first-person clip layers (any replay but the first): recorded players, abilities and
 // shot effects are drawn exactly as on the first replay's scene; the bolt/viewmodel layers stay absent.
 internal bool MatchWorld {get;set;}
 public int CameraRelativeTriangleCount {get;private set;}
 public Rect3D Bounds {get;private set;}=Rect3D.Empty;
 public int TriangleCount {get;private set;}
 public int TexturedMaterials {get;private set;}
 internal HashSet<System.Windows.Media.Media3D.Material> GpuUnlitPosterMaterials {get;}=new(ReferenceEqualityComparer.Instance);
 internal HashSet<System.Windows.Media.Media3D.Material> GpuBlendMaterials {get;}=new(ReferenceEqualityComparer.Instance);
 // The map's wall marks and signs: cut out of the surfaces they lie on (tools/mapkit/mk_decals.py), so they are drawn over them and before all other see-through things.
 internal HashSet<System.Windows.Media.Media3D.Material> GpuDecalMaterials {get;}=new(ReferenceEqualityComparer.Instance);
 internal static bool IsDecal(SharpGLTF.Schema2.Material? source)=>source?.Alpha==AlphaMode.BLEND&&source.Extras is System.Text.Json.Nodes.JsonObject extras&&extras.ContainsKey("mvmDecal");
 internal HashSet<System.Windows.Media.Media3D.Material> GpuWallPanelNormalMaterials {get;}=new(ReferenceEqualityComparer.Instance);
 // glTF OPAQUE materials: the importer forces their alpha to 255, so a depth-only pass never needs their texture.
 internal HashSet<System.Windows.Media.Media3D.Material> GpuOpaqueAlphaMaterials {get;}=new(ReferenceEqualityComparer.Instance);
 // GPU-only copies with the embedded alpha kept, for glTF-OPAQUE materials whose recovered MI is Masked/Translucent.
 internal Dictionary<System.Windows.Media.Media3D.Material,(BitmapSource Bitmap,bool Translucent,float Clip)> GpuSourceAlpha {get;}=new(ReferenceEqualityComparer.Instance);
 // Textured glTF MASK materials and their alphaCutoff: the GPU draws them as cutouts at that clip (base alpha is already 0/255).
 internal Dictionary<System.Windows.Media.Media3D.Material,float> GpuMaskCutoff {get;}=new(ReferenceEqualityComparer.Instance);
 // GPU-only hi-res base colour: the source PNG plus exactly the tint/alpha rule this importer applied to the GLB image.
 internal Dictionary<System.Windows.Media.Media3D.Material,(string File,Vector4 Color,AlphaMode Mode,float Cutoff,bool KeepAlpha)> GpuSourceTexture {get;}=new(ReferenceEqualityComparer.Instance);
 internal static byte[] TintLikeImport(byte[] bgra,Vector4 color,AlphaMode mode,float cutoff,bool keepAlpha)
 {
  var red=MaterialColorMath.TintTable(color.X);var green=MaterialColorMath.TintTable(color.Y);var blue=MaterialColorMath.TintTable(color.Z);var px=(byte[])bgra.Clone();
  for(var i=0;i<px.Length;i+=4){px[i]=blue[px[i]];px[i+1]=green[px[i+1]];px[i+2]=red[px[i+2]];var alpha=(byte)Math.Clamp(px[i+3]*color.W,0,255);px[i+3]=keepAlpha?alpha:mode switch{AlphaMode.OPAQUE=>(byte)255,AlphaMode.MASK=>alpha/255d>=cutoff?(byte)255:(byte)0,_=>alpha};}
  return px;
 }
 // Further source-bound normal maps (source-normal-bindings.json); WallPanelA stays on its own pinned path.
 internal Dictionary<System.Windows.Media.Media3D.Material,string> GpuSourceNormalMaterials {get;}=new(ReferenceEqualityComparer.Instance);
 // Source material names for the validated scene only (used by the hash-pinned MRA bindings).
 internal Dictionary<System.Windows.Media.Media3D.Material,string> GpuSourceMaterialNames {get;}=new(ReferenceEqualityComparer.Instance);
 // Validated scene only: glTF node/mesh/primitive and source vertex index of every emitted world vertex (lightmap UVs).
 internal Dictionary<GeometryModel3D,(int Node,int Mesh,int Primitive,int[] Source)> GpuLeafSource {get;}=new(ReferenceEqualityComparer.Instance);
 // Imported map UV1, in the same vertex order as the corresponding geometry.
 internal Dictionary<GeometryModel3D,Vector2[]> MapSecondaryUvs {get;}=new(ReferenceEqualityComparer.Instance);
 // Releases CPU-only upload tables once the GPU world meshes and textures are resident. Preserves GpuLeafSource's
 // (Node, Mesh, Primitive) identity for shot surface contacts and native props, and preserves GpuSourceAlpha /
 // GpuSourceMaterialNames / GpuMaskCutoff / GpuBlendMaterials for PhotographicSceneExport and WorldRays.
 internal void ReleaseGpuUploadCaches()
 {
  MapSecondaryUvs.Clear();
  GpuSourceTexture.Clear();
  if(GpuLeafSource.Count>0)
  {
   foreach(var key in GpuLeafSource.Keys.ToArray())
   {
    var entry=GpuLeafSource[key];
    if(entry.Source.Length>0)GpuLeafSource[key]=(entry.Node,entry.Mesh,entry.Primitive,[]);
   }
  }
 }
 internal HashSet<GeometryModel3D> FarVistaModels {get;}=new(ReferenceEqualityComparer.Instance);
 internal int PeakVertexReuseCache {get;private set;}
 // Beyond this transient cache budget, emit vertices normally. Geometry is never dropped.
 internal const int MaximumVertexReuseCache=65_536;
 public string Name {get;private set;}="Imported static scene";
 public string ScopeNote {get;private set;}="";
 internal void UseReplayScopeNote(string note){if(string.IsNullOrWhiteSpace(note)||note.Length>512||note.Any(char.IsControl))throw new InvalidDataException("Replay scope note is invalid.");ScopeNote=note;}
 public string SourceSha256 {get;private set;}="";
 internal MapPack? SourceMap {get;private init;}
 public const long MaximumBytes=256*1024*1024;
 public static GltfScene Load(string path,double scale,string? displayName=null)
 =>LoadCore(path,scale,displayName,null);
 internal static GltfScene LoadProfiled(string path,double scale,SceneLoadTiming timing)
 =>LoadCore(path,scale,null,timing);
 // MVM_STARTUP_LEGACY=1 keeps the pre-Dolly-pass launch exactly: this sequential importer (Strict validation, per-node
 // WorldMatrix, per-triangle loop, one decode per material), the renderer's 2N+E vertex builds and the serial launcher.
 internal static readonly bool StartupLegacy=Environment.GetEnvironmentVariable("MVM_STARTUP_LEGACY")=="1";
 static GltfScene LoadCore(string path,double scale,string? displayName,SceneLoadTiming? timing)
 =>StartupLegacy?LoadLegacy(path,scale,displayName,timing):LoadFast(path,scale,displayName,timing,null,null,null);
 internal int DistinctBaseColorBitmaps {get;private set;}
 // Launch overload: optional content-keyed texture sharing across GLBs (actor 968 poses), a hash the bytes must match before
 // anything is parsed (one hash per file) and named progress steps (InitProfile marks for the replay scene only).
 internal static GltfScene Load(string path,double scale,string? displayName,TextureShare? share,(string Sha256,string Message)? expected=null,Action<string>? progress=null,MapPack? map=null)
 =>StartupLegacy?LoadLegacy(path,scale,displayName,null,expected,map):LoadFast(path,scale,displayName,null,share,expected,progress,map);
 // Sky geometry has its own draw pass and never supplies world geometry. Admit the larger coordinates
 // only for the exact mesh and triangle budget specified by the sky layer.
 internal static GltfScene LoadSkyDomeMesh(string path,string sha,int triangles)
 {
  if(triangles is <1 or >SourceSkyDome.MaxTriangles)throw new InvalidDataException("Sky dome triangle count is out of range.");
  var expected=(sha,"Sky dome mesh changed.");
  return StartupLegacy?LoadLegacy(path,100,null,null,expected,skyTriangles:triangles):
   LoadFast(path,100,null,null,null,expected,null,skyTriangles:triangles);
 }
 // Triangle cap: 3.2 M for every scene, except a scene pinned by a map pack that declares its own (scene.triangle_cap, at most 8 M;
 // the map-pack preparation tool sets it from the scene's counted triangles). The first replay's Pitt scene keeps 3.2 M.
 internal const int DefaultTriangleCap=3_200_000;
 static MapPack? ResolveMap(string path,string sha,MapPack? map,(string Sha256,string Message)? expected,bool skyDome)
 {
  if(expected is { } pin&&sha!=pin.Sha256)throw new InvalidDataException(pin.Message);
  if(skyDome)return null;
  if(map is not null&&sha!=map.SceneSha256)throw new InvalidDataException("The map scene changed. Restore its map pack.");
  return map??ReplayPacks.MapForScene(sha,path);
 }
 static string CapMessage(int cap)=>cap==DefaultTriangleCap?"Scene exceeds 3.2 million triangles.":$"Scene exceeds its map pack's triangle cap ({cap.ToString(System.Globalization.CultureInfo.InvariantCulture)}).";
 static GltfScene LoadLegacy(string path,double scale,string? displayName,SceneLoadTiming? timing,(string Sha256,string Message)? expected=null,MapPack? map=null,int? skyTriangles=null)
 {
  if(!double.IsFinite(scale)||scale<=0||scale>10000)throw new InvalidDataException("Scene scale must be finite, positive and at most 10000.");
  if(!string.Equals(Path.GetExtension(path),".glb",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Select a self-contained static .glb.");
  byte[] bytes;using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){if(input.Length<20||input.Length>MaximumBytes)throw new InvalidDataException("GLB size must be between 20 bytes and 256 MiB.");bytes=new byte[(int)input.Length];input.ReadExactly(bytes);}
  var sha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();map=ResolveMap(path,sha,map,expected,skyTriangles.HasValue);
  try{Preflight(bytes);}catch(JsonException error){throw new InvalidDataException("Invalid GLB JSON chunk.",error);}
  try
  {
   using var stream=new MemoryStream(bytes,false);var model=ModelRoot.ReadGLB(stream,new ReadSettings{Validation=SharpGLTF.Validation.ValidationMode.Strict});NativeBlendOverrides.Apply(model);
   if(model.LogicalSkins.Count>0||model.LogicalAnimations.Count>0)throw new InvalidDataException("This importer supports static scenes; skinning and animation are not supported.");
   var scene=model.DefaultScene??model.LogicalScenes.FirstOrDefault()??throw new InvalidDataException("GLB has no scene.");var result=new GltfScene{Name=displayName??Path.GetFileNameWithoutExtension(path),ScopeNote=ReadScopeNote(bytes),SourceSha256=sha,SourceMap=map};var cameraRelative=ReadCameraRelativeNodes(bytes);var replayBolt=ReadReplayBoltNode(bytes);var visited=new HashSet<Node>();var materials=new Dictionary<SharpGLTF.Schema2.Material,System.Windows.Media.Media3D.Material>();long decodedPixels=0;
   var farVistas=MapFarVista.AppliesTo(map,path,scale)?ReadFarVistaNodes(bytes,map!.FarVistas):[];
   var emittedFarVistas=new HashSet<int>();
   var cap=skyTriangles??map?.TriangleCap??DefaultTriangleCap;
   var coordinateLimit=skyTriangles.HasValue?SourceSkyDome.MaxCoordinateCm:MapFarVista.WorldLimitCm;
   // The bundled glTF sampler repeats each UV unit. A relative WPF viewport instead
   // stretches one image across the entire mesh UV bounds (including U ranges > 1).
   var legacyRelativeBrush=Environment.GetEnvironmentVariable("MVM_PROFILE_WPF_LEGACY_RELATIVE_BRUSH")=="1";
   Vector3D Normal(Vector3 n)=>new(n.X,-n.Z,n.Y);
   System.Windows.Media.Media3D.Material MaterialFor(SharpGLTF.Schema2.Material? source)
   {
    if(source is not null&&materials.TryGetValue(source,out var cached))return cached;
    var channel=source?.FindChannel("BaseColor");var color=channel?.Color??Vector4.One;Brush brush;(BitmapSource,bool,float)? pendingAlpha=null;
    if(channel?.Texture is Texture texture)
    {
     if(channel.Value.TextureTransform is not null)throw new InvalidDataException("Texture transforms are not supported; bake them into UV coordinates.");
     var content=texture.PrimaryImage.Content;if(!content.IsPng&&!content.IsJpg)throw new InvalidDataException("Embedded base-color texture must be PNG or JPEG.");
     using var imageStream=content.Open();var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=imageStream;var decoder=BitmapDecoder.Create(imageStream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.None);var originalWidth=decoder.Frames[0].PixelWidth;var predictedWidth=Math.Min(2048,originalWidth);var predictedHeight=Math.Max(1,(long)decoder.Frames[0].PixelHeight*predictedWidth/Math.Max(1,originalWidth));if(predictedHeight>8192||predictedWidth*predictedHeight+decodedPixels>64_000_000)throw new InvalidDataException("Texture dimensions exceed decoded pixel budget.");imageStream.Position=0;bitmap.DecodePixelWidth=predictedWidth;bitmap.EndInit();
     decodedPixels+=(long)bitmap.PixelWidth*bitmap.PixelHeight;if(decodedPixels>64_000_000||bitmap.PixelHeight>8192)throw new InvalidDataException("Decoded texture budget exceeded (64 million pixels).");
     var converted=new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);var stride=converted.PixelWidth*4;var pixels=new byte[stride*converted.PixelHeight];converted.CopyPixels(pixels,stride,0);
     var red=MaterialColorMath.TintTable(color.X);var green=MaterialColorMath.TintTable(color.Y);var blue=MaterialColorMath.TintTable(color.Z);
     var alphaBinding=map is { } alphaMap&&alphaMap.Has("alpha")&&(source?.Alpha??AlphaMode.OPAQUE)==AlphaMode.OPAQUE&&source?.Name is { } alphaName&&SourceAlphaBindings.Load(alphaMap).TryGetValue(alphaName,out var found)?found:null;var keptAlpha=alphaBinding is null?null:new byte[pixels.Length/4];
     for(var i=0;i<pixels.Length;i+=4){pixels[i]=blue[pixels[i]];pixels[i+1]=green[pixels[i+1]];pixels[i+2]=red[pixels[i+2]];var alpha=(byte)Math.Clamp(pixels[i+3]*color.W,0,255);if(keptAlpha is not null)keptAlpha[i/4]=alpha;pixels[i+3]=(source?.Alpha??AlphaMode.OPAQUE) switch{AlphaMode.OPAQUE=>255,AlphaMode.MASK=>alpha/255d>=(source?.AlphaCutoff??.5f)?(byte)255:(byte)0,_=>alpha};}
     var tinted=BitmapSource.Create(converted.PixelWidth,converted.PixelHeight,96,96,PixelFormats.Bgra32,null,pixels,stride);tinted.Freeze();
     if(keptAlpha is not null){var withAlpha=(byte[])pixels.Clone();for(var k=0;k<keptAlpha.Length;k++)withAlpha[k*4+3]=keptAlpha[k];var gpuBitmap=BitmapSource.Create(converted.PixelWidth,converted.PixelHeight,96,96,PixelFormats.Bgra32,null,withAlpha,stride);gpuBitmap.Freeze();pendingAlpha=(gpuBitmap,alphaBinding!.Translucent,alphaBinding.Clip);}brush=new ImageBrush(tinted){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=legacyRelativeBrush?BrushMappingMode.RelativeToBoundingBox:BrushMappingMode.Absolute};result.TexturedMaterials++;
    }
    else brush=new SolidColorBrush(Color.FromScRgb(color.W,color.X,color.Y,color.Z));
     brush.Freeze();System.Windows.Media.Media3D.Material material=source?.Unlit==true?new EmissiveMaterial(brush):new DiffuseMaterial(brush);material.Freeze();if(source is not null)materials.Add(source,material);if(map is { } textureMap&&channel?.Texture is not null&&source?.Name is { } hiName&&SourceTextureBindings.Materials(textureMap).TryGetValue(hiName,out var hiFile))result.GpuSourceTexture[material]=(hiFile,color,source.Alpha,source.AlphaCutoff,false);if((source?.Alpha??AlphaMode.OPAQUE)==AlphaMode.OPAQUE&&channel?.Texture is not null)result.GpuOpaqueAlphaMaterials.Add(material);if(source?.Alpha==AlphaMode.MASK&&channel?.Texture is not null)result.GpuMaskCutoff[material]=source.AlphaCutoff;if(pendingAlpha is { } kept){result.GpuSourceAlpha[material]=kept;pendingAlpha=null;}if(source?.Alpha==AlphaMode.BLEND)result.GpuBlendMaterials.Add(material);if(IsDecal(source))result.GpuDecalMaterials.Add(material);if(source?.Name is "Kingdom2_0_M0_AddScreenA_MI" or "Kingdom2_0_M0_AddScreenB_MI")result.GpuUnlitPosterMaterials.Add(material);if(ReferenceEquals(map,ReplayPacks.Pitt)&&source?.Name=="Kingdom2_M0_WallPanelA_MI")result.GpuWallPanelNormalMaterials.Add(material);if(map is { } normalMap&&normalMap.Has("normals")&&source?.Name is { } sourceName&&SourceNormalBindings.MaterialsFor(normalMap).Contains(sourceName))result.GpuSourceNormalMaterials.Add(material,sourceName);if(source?.Name is { } anyName){result.GpuSourceMaterialNames.TryAdd(material,anyName);RememberSourceName(material,anyName);}return material;
   }
   void Visit(Node node,int depth)
   {
    if(depth>128||!visited.Add(node))throw new InvalidDataException("Invalid or excessively deep scene hierarchy.");
    var relative=cameraRelative.Contains(node.LogicalIndex);
    var bolt=node.LogicalIndex==replayBolt;
    var far=farVistas.Contains(node.LogicalIndex);
    var limit=far?MapFarVista.VistaLimitCm:coordinateLimit;
    if(skyTriangles.HasValue&&(relative||bolt))throw new InvalidDataException("Sky dome requires static world geometry.");
    if(far&&(relative||bolt||node.Mesh is null||node.VisualChildren.Any()))throw new InvalidDataException("A map far vista must be a static world leaf.");
    if(bolt&&(relative||node.Mesh is null||node.VisualChildren.Any()))throw new InvalidDataException("Replay bolt must be a static world leaf mesh.");
    if(relative&&(node.Mesh is null||node.VisualChildren.Any()))throw new InvalidDataException("Camera-relative nodes must be static leaf meshes.");
    if(node.Mesh is Mesh mesh)
    {
     var matrix=node.WorldMatrix;if(!Matrix4x4.Invert(matrix,out var inverse))throw new InvalidDataException("Node transform is singular.");var normalMatrix=Matrix4x4.Transpose(inverse);var reversed=matrix.GetDeterminant()<0;
     foreach(var primitive in mesh.Primitives)
     {
      if(far&&primitive.Material?.Alpha==AlphaMode.BLEND)throw new InvalidDataException("Map far vistas require opaque or masked materials.");
      if(primitive.MorphTargetsCount>0||primitive.DrawPrimitiveType!=PrimitiveType.TRIANGLES)throw new InvalidDataException("Only static triangle primitives are supported.");
      if(primitive.GetVertexAccessor("COLOR_0") is not null||primitive.GetVertexAccessor("COLOR_1") is not null)throw new InvalidDataException("Vertex colors are not supported by this renderer. Bake them into base-color textures or material colors, then reimport the GLB.");
      var positions=primitive.GetVertexAccessor("POSITION")?.AsVector3Array()??throw new InvalidDataException("Primitive has no positions.");var normals=primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();var channel=primitive.Material?.FindChannel("BaseColor");var uv=primitive.GetVertexAccessor("TEXCOORD_"+(channel?.Texture is not null?channel.Value.TextureCoordinate:0))?.AsVector2Array();if(channel?.Texture is not null&&uv is null)throw new InvalidDataException("Textured primitive has no matching UV coordinates.");
      var geometryClock=timing is null?null:System.Diagnostics.Stopwatch.StartNew();var geometry=new MeshGeometry3D();
      // Each primitive has one position/UV per source index. Exact normalized normals
      // split hard edges; sharing never crosses material or node boundaries.
      var vertices=new Dictionary<(int Source,Vector3D Normal),int>();var sourceIndices=new List<int>();
      foreach(var triangle in primitive.GetTriangleIndices())
      {
       if(++result.TriangleCount>cap)throw new InvalidDataException(CapMessage(cap));
       if(relative)result.CameraRelativeTriangleCount++;
       var indices=reversed?new[]{triangle.Item1,triangle.Item3,triangle.Item2}:new[]{triangle.Item1,triangle.Item2,triangle.Item3};var points=indices.Select(index=>ScenePoint(Vector3.Transform(positions[index],matrix),scale,limit)).ToArray();var face=Vector3D.CrossProduct(points[1]-points[0],points[2]-points[0]);if(face.LengthSquared<1e-16)continue;face.Normalize();
       for(var i=0;i<3;i++)
       {
        var index=indices[i];var n=normals is not null?Normal(Vector3.TransformNormal(normals[index],normalMatrix)):face;if(!double.IsFinite(n.LengthSquared)||n.LengthSquared<1e-16)throw new InvalidDataException("Invalid mesh normal.");n.Normalize();
        var texcoord=new Point();if(uv is not null){var t=uv[index];if(!float.IsFinite(t.X)||!float.IsFinite(t.Y))throw new InvalidDataException("Invalid UV coordinates.");texcoord=new Point(t.X,t.Y);}
        if(!vertices.TryGetValue((index,n),out var outputIndex))
        {
         outputIndex=geometry.Positions.Count;if(vertices.Count<MaximumVertexReuseCache){vertices.Add((index,n),outputIndex);result.PeakVertexReuseCache=Math.Max(result.PeakVertexReuseCache,vertices.Count);}geometry.Positions.Add(points[i]);sourceIndices.Add(index);geometry.Normals.Add(n);if(uv is not null)geometry.TextureCoordinates.Add(texcoord);if(!relative&&!far){var bounds=result.Bounds;bounds.Union(points[i]);result.Bounds=bounds;}
        }
        geometry.TriangleIndices.Add(outputIndex);
       }
      }
      if(geometry.Positions.Count==0)continue;geometry.Freeze();if(timing is not null)timing.GeometryMilliseconds+=geometryClock!.Elapsed.TotalMilliseconds;
      var materialClock=timing is null?null:System.Diagnostics.Stopwatch.StartNew();var material=MaterialFor(primitive.Material);if(timing is not null)timing.MaterialMilliseconds+=materialClock!.Elapsed.TotalMilliseconds;
      var visual=new GeometryModel3D(geometry,material){BackMaterial=primitive.Material?.DoubleSided==true?material:null};visual.Freeze();if(!relative&&!bolt&&map?.Has("lightmaps")==true)result.GpuLeafSource.Add(visual,(node.LogicalIndex,mesh.LogicalIndex,primitive.LogicalIndex,sourceIndices.ToArray()));(relative?result.CameraRelativeModel:bolt?result.ReplayBoltModel:result.Model).Children.Add(visual);
      if(!relative&&!bolt&&map is {BuiltIn:false})result.KeepSecondaryUvs(primitive,visual,sourceIndices);
      if(far&&result.TagFarVista(visual,geometry,material))emittedFarVistas.Add(node.LogicalIndex);
     }
    }
    foreach(var child in node.VisualChildren)Visit(child,depth+1);
   }
   foreach(var node in scene.VisualChildren)Visit(node,0);if(!emittedFarVistas.SetEquals(farVistas))throw new InvalidDataException("Map far vista has no renderable geometry beyond ordinary world bounds.");if(cameraRelative.Any(i=>!visited.Any(n=>n.LogicalIndex==i))||(replayBolt>=0&&!visited.Any(n=>n.LogicalIndex==replayBolt)))throw new InvalidDataException("State or camera-relative node is outside the active scene.");if(result.Bounds.IsEmpty||result.Model.Children.Count==0)throw new InvalidDataException("Scene has no renderable world triangle geometry.");result.Model.Freeze();result.CameraRelativeModel.Freeze();result.ReplayBoltModel.Freeze();return result;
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
 internal static void Preflight(byte[] bytes)
 {
  uint U(int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset,4));
  if(U(0)!=0x46546c67||U(4)!=2||U(8)!=bytes.Length||U(16)!=0x4e4f534a)throw new InvalidDataException("Invalid GLB 2 container.");var length=U(12);if(length==0||length>16*1024*1024||length>bytes.Length-20)throw new InvalidDataException("Invalid GLB JSON chunk.");
  using var json=JsonDocument.Parse(bytes.AsMemory(20,(int)length));var root=json.RootElement;
  foreach(var name in new[]{"buffers","images"})if(root.TryGetProperty(name,out var entries))foreach(var entry in entries.EnumerateArray())if(entry.TryGetProperty("uri",out _))throw new InvalidDataException("Self-contained GLB required: external and URI resources are refused before loading.");
  if(root.TryGetProperty("extensionsRequired",out var required))foreach(var extension in required.EnumerateArray())if(extension.GetString()!="KHR_materials_unlit")throw new InvalidDataException("Required glTF extension/compression is unsupported: "+extension.GetString());
 }
 // ---- Fast importer (default). Output is identical to LoadLegacy (--verify-startup compares every bundled GLB):
 // * world matrices accumulate top-down (LocalMatrix*parentWorld, bit-identical to Node.WorldMatrix, whose VisualParent
 //   lookup scanned every node: ~0.5 s for the 7,892 replay nodes);
 // * each primitive builds on a worker with per-source-index transform/normal caches and, when NORMAL exists, an int[]
 //   source->output map instead of the (index,normal) dictionary (same keys: one source index always yields one normal;
 //   the 65,536-entry cap is kept); results are assembled in visit order, so bounds, counts, leaf order and GpuLeafSource match;
 // * base-colour images decode in parallel once per (image bytes, factor, alpha mode, cutoff); equal keys share one frozen
 //   BitmapSource (same pixels), and the 64 M-pixel budget is still charged per material in the original order.
 // * the 3.2 M triangle cap is enforced before work is scheduled: a primitive's triangle count is at most its index (or
 //   position) count / 3, so only the jobs up to the first one that can cross the cap are built, each with the triangle budget
 //   that upper bound leaves it; the assembly loop re-checks against the exact running total and rebuilds inline (exact budget)
 //   any job the bound skipped or stopped early, so the refusal point, message and error order equal the sequential importer;
 // * a structural refusal found while visiting nodes is raised after the jobs visited before it, where the sequential
 //   importer would have reached it (a cap or geometry error in an earlier primitive still wins).
 sealed record PrimitiveJob(int Node,int Mesh,MeshPrimitive Primitive,Matrix4x4 Matrix,Matrix4x4 NormalMatrix,bool Reversed,bool Relative,bool Bolt,bool FarVista);
 sealed class PrimitiveOut{public MeshGeometry3D? Geometry;public List<Point3D> Emitted=[];public int[] Source=[];public int Triangles,Inserted;public bool OverBudget,Sparse;public double Ms;public System.Runtime.ExceptionServices.ExceptionDispatchInfo? Error;}
 static long TriangleBound(MeshPrimitive primitive)=>(primitive.IndexAccessor?.Count??primitive.GetVertexAccessor("POSITION")!.Count)/3;
 // Fast-importer bookkeeping of the last load on this thread (--verify-startup): jobs, jobs built in parallel, jobs built
 // inline by the exact-budget check, and jobs that used the sparse (dictionary) caches.
 [ThreadStatic] static (int Jobs,int Scheduled,int Inline,int Sparse) lastFastBuild;
 internal static (int Jobs,int Scheduled,int Inline,int Sparse) LastFastBuild=>lastFastBuild;
 internal sealed record DecodedTexture(int Width,int Height,BitmapSource Tinted,BitmapSource? Alpha);
 internal readonly record struct TextureKey(string ImageSha256,int R,int G,int B,int A,AlphaMode Mode,int Cutoff);
 // Content-keyed decode cache across GLBs (actor 968's nine pose files carry the same three PNGs). One load at a time.
 internal sealed class TextureShare{internal readonly Dictionary<TextureKey,DecodedTexture> Decoded=new();internal int Reused,DecodedCount;}
 sealed record TexturePlan(int OriginalWidth,int OriginalHeight,DecodedTexture? Texture,System.Runtime.ExceptionServices.ExceptionDispatchInfo? Error);
 static Point3D ScenePoint(Vector3 point,double scale,double limit)
 {
  var p=new Point3D(point.X*scale,-point.Z*scale,point.Y*scale);
  if(!double.IsFinite(p.X)||!double.IsFinite(p.Y)||!double.IsFinite(p.Z)||Math.Abs(p.X)>limit||Math.Abs(p.Y)>limit||Math.Abs(p.Z)>limit)
   throw new InvalidDataException("Transformed scene positions exceed supported bounds.");
  return p;
 }
 static HashSet<int> ReadFarVistaNodes(byte[] bytes,IReadOnlyList<MapFarVista> vistas)
 {
  using var json=JsonDocument.Parse(bytes.AsMemory(20,(int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12,4))));
  return MapFarVista.Validate(json.RootElement,vistas);
 }
 bool TagFarVista(GeometryModel3D model,MeshGeometry3D geometry,System.Windows.Media.Media3D.Material material)
 {
  if(GpuSourceAlpha.TryGetValue(material,out var alpha)&&alpha.Translucent)
   throw new InvalidDataException("Map far vistas cannot use translucent source alpha.");
  FarVistaModels.Add(model);
  return geometry.Positions.Any(point=>Math.Abs(point.X)>MapFarVista.WorldLimitCm||Math.Abs(point.Y)>MapFarVista.WorldLimitCm||Math.Abs(point.Z)>MapFarVista.WorldLimitCm);
 }
 void KeepSecondaryUvs(MeshPrimitive primitive,GeometryModel3D model,IReadOnlyList<int> source)
 {
  if(primitive.GetVertexAccessor("TEXCOORD_1") is not { } accessor)return;
  var uv=accessor.AsVector2Array();
  if(uv.Count!=primitive.GetVertexAccessor("POSITION")!.Count)throw new InvalidDataException("UV1 count differs from the source positions.");
  var ordered=new Vector2[source.Count];
  for(var i=0;i<source.Count;i++)
  {
   var pair=uv[source[i]];
   if(!float.IsFinite(pair.X)||!float.IsFinite(pair.Y))throw new InvalidDataException("Invalid UV1 coordinates.");
   ordered[i]=pair;
  }
  MapSecondaryUvs.Add(model,ordered);
 }
 static Vector3D SceneNormal(Vector3 n)=>new(n.X,-n.Z,n.Y);
 // budget: triangles this primitive may count before the scene would pass 3.2 M (stops with OverBudget, no geometry).
 static PrimitiveOut BuildPrimitive(PrimitiveJob job,double scale,long budget,double coordinateLimit)
 {
  var output=new PrimitiveOut();
  try
  {
   var primitive=job.Primitive;var matrix=job.Matrix;var normalMatrix=job.NormalMatrix;
   var positions=primitive.GetVertexAccessor("POSITION")!.AsVector3Array();var normals=primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();var channel=primitive.Material?.FindChannel("BaseColor");
   // A recovered shader may bind its source texture after import. Preserve native
   // UV0 even when the static material subset originally had no texture binding.
   var uv=primitive.GetVertexAccessor("TEXCOORD_"+(channel?.Texture is not null?channel.Value.TextureCoordinate:0))?.AsVector2Array();
   var clock=System.Diagnostics.Stopwatch.StartNew();
   // Per-source caches are sized by the POSITION accessor (~54 B/entry). A primitive that indexes a small part of a large
   // shared accessor uses dictionaries instead (same values, first computed at the same corner), so transient memory
   // follows the primitive's index count, as the sequential importer's did.
   var count=positions.Count;var dense=count<=Math.Max(primitive.IndexAccessor?.Count??count,4096);output.Sparse=!dense;
   var points=dense?new Point3D[count]:null;var pointKnown=dense?new bool[count]:null;var sparsePoints=dense?null:new Dictionary<int,Point3D>();
   var normalCache=normals is not null&&dense?new Vector3D[count]:null;var normalKnown=normals is not null&&dense?new bool[count]:null;var sparseNormals=normals is not null&&!dense?new Dictionary<int,Vector3D>():null;
   var map=normals is not null&&dense?new int[count]:null;if(map is not null)Array.Fill(map,-1);var sparseMap=normals is not null&&!dense?new Dictionary<int,int>():null;var reuse=normals is null?new Dictionary<(int Source,Vector3D Normal),int>():null;
   var outNormals=new List<Vector3D>();var outUv=uv is null?null:new List<Point>();var outIndices=new List<int>();var source=new List<int>();var emitted=output.Emitted;
   // An index outside the accessor reaches positions[i] exactly as the sequential importer did (same exception).
   var limit=job.FarVista?MapFarVista.VistaLimitCm:coordinateLimit;
   Point3D P(int i)
   {
    if(points is null){if(!sparsePoints!.TryGetValue(i,out var p))sparsePoints[i]=p=ScenePoint(Vector3.Transform(positions[i],matrix),scale,limit);return p;}
    if((uint)i>=(uint)points.Length)return ScenePoint(Vector3.Transform(positions[i],matrix),scale,limit);
    if(!pointKnown![i]){points[i]=ScenePoint(Vector3.Transform(positions[i],matrix),scale,limit);pointKnown[i]=true;}return points[i];
   }
   Vector3D N(int index)
   {
    if(normalCache is not null&&normalKnown![index])return normalCache[index];if(sparseNormals is not null&&sparseNormals.TryGetValue(index,out var known))return known;
    var m=SceneNormal(Vector3.TransformNormal(normals![index],normalMatrix));if(!double.IsFinite(m.LengthSquared)||m.LengthSquared<1e-16)throw new InvalidDataException("Invalid mesh normal.");m.Normalize();
    if(normalCache is not null){normalCache[index]=m;normalKnown![index]=true;}else sparseNormals![index]=m;return m;
   }
   void Corner(int index,Point3D point,Vector3D face)
   {
    var n=normals is not null?N(index):face;
    int outputIndex;var found=map is not null?(outputIndex=map[index])>=0:sparseMap is not null?sparseMap.TryGetValue(index,out outputIndex):reuse!.TryGetValue((index,n),out outputIndex);
    if(!found)
    {
     var texcoord=new Point();if(uv is not null){var t=uv[index];if(!float.IsFinite(t.X)||!float.IsFinite(t.Y))throw new InvalidDataException("Invalid UV coordinates.");texcoord=new Point(t.X,t.Y);}
     outputIndex=emitted.Count;if(output.Inserted<MaximumVertexReuseCache){if(map is not null)map[index]=outputIndex;else if(sparseMap is not null)sparseMap[index]=outputIndex;else reuse!.Add((index,n),outputIndex);output.Inserted++;}
     emitted.Add(point);source.Add(index);outNormals.Add(n);outUv?.Add(texcoord);
    }
    outIndices.Add(outputIndex);
   }
   foreach(var triangle in primitive.GetTriangleIndices())
   {
    if(++output.Triangles>budget){output.OverBudget=true;output.Emitted=[];return output;}
    int a=triangle.Item1,b=job.Reversed?triangle.Item3:triangle.Item2,c=job.Reversed?triangle.Item2:triangle.Item3;
    var pa=P(a);var pb=P(b);var pc=P(c);var face=Vector3D.CrossProduct(pb-pa,pc-pa);if(face.LengthSquared<1e-16)continue;face.Normalize();
    // Without NORMAL every corner re-normalised the unit face normal; done once here (identical per corner).
    if(normals is null){if(!double.IsFinite(face.LengthSquared)||face.LengthSquared<1e-16)throw new InvalidDataException("Invalid mesh normal.");face.Normalize();}
    Corner(a,pa,face);Corner(b,pb,face);Corner(c,pc,face);
   }
   if(emitted.Count>0)
   {
    var geometry=new MeshGeometry3D{Positions=new Point3DCollection(emitted),Normals=new Vector3DCollection(outNormals),TriangleIndices=new Int32Collection(outIndices)};
    if(outUv is not null)geometry.TextureCoordinates=new PointCollection(outUv);geometry.Freeze();output.Geometry=geometry;output.Source=source.ToArray();
   }
   output.Ms=clock.Elapsed.TotalMilliseconds;
  }
  catch(Exception error){output.Error=System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);}
  return output;
 }
 static (int Width,int Height) ImageHeader(SharpGLTF.Memory.MemoryImage content){using var stream=content.Open();var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.None);return(decoder.Frames[0].PixelWidth,decoder.Frames[0].PixelHeight);}
 // The legacy decode/tint sequence verbatim (decoder header read on the same stream, DecodePixelWidth <= 2048, Bgra32, tint).
 static DecodedTexture DecodeTinted(SharpGLTF.Memory.MemoryImage content,Vector4 color,AlphaMode mode,float cutoff,bool keepAlpha)
 {
  using var imageStream=content.Open();var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=imageStream;var decoder=BitmapDecoder.Create(imageStream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.None);var originalWidth=decoder.Frames[0].PixelWidth;var predictedWidth=Math.Min(2048,originalWidth);imageStream.Position=0;bitmap.DecodePixelWidth=predictedWidth;bitmap.EndInit();
  var converted=new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);var stride=converted.PixelWidth*4;var pixels=new byte[stride*converted.PixelHeight];converted.CopyPixels(pixels,stride,0);
  var red=MaterialColorMath.TintTable(color.X);var green=MaterialColorMath.TintTable(color.Y);var blue=MaterialColorMath.TintTable(color.Z);var keptAlpha=keepAlpha?new byte[pixels.Length/4]:null;
  for(var i=0;i<pixels.Length;i+=4){pixels[i]=blue[pixels[i]];pixels[i+1]=green[pixels[i+1]];pixels[i+2]=red[pixels[i+2]];var alpha=(byte)Math.Clamp(pixels[i+3]*color.W,0,255);if(keptAlpha is not null)keptAlpha[i/4]=alpha;pixels[i+3]=mode switch{AlphaMode.OPAQUE=>255,AlphaMode.MASK=>alpha/255d>=cutoff?(byte)255:(byte)0,_=>alpha};}
  var tinted=BitmapSource.Create(converted.PixelWidth,converted.PixelHeight,96,96,PixelFormats.Bgra32,null,pixels,stride);tinted.Freeze();
  BitmapSource? withAlphaBitmap=null;if(keptAlpha is not null){var withAlpha=(byte[])pixels.Clone();for(var k=0;k<keptAlpha.Length;k++)withAlpha[k*4+3]=keptAlpha[k];withAlphaBitmap=BitmapSource.Create(converted.PixelWidth,converted.PixelHeight,96,96,PixelFormats.Bgra32,null,withAlpha,stride);withAlphaBitmap.Freeze();}
  return new(converted.PixelWidth,converted.PixelHeight,tinted,withAlphaBitmap);
 }
 static TextureKey KeyOf(string imageSha,Vector4 color,AlphaMode mode,float cutoff)=>new(imageSha,BitConverter.SingleToInt32Bits(color.X),BitConverter.SingleToInt32Bits(color.Y),BitConverter.SingleToInt32Bits(color.Z),BitConverter.SingleToInt32Bits(color.W),mode,BitConverter.SingleToInt32Bits(cutoff));
 static bool KeepsSourceAlpha(MapPack? layers,SharpGLTF.Schema2.Material? source)=>layers is not null&&layers.Has("alpha")&&(source?.Alpha??AlphaMode.OPAQUE)==AlphaMode.OPAQUE&&source?.Name is { } alphaName&&SourceAlphaBindings.Load(layers).ContainsKey(alphaName);
 // Plans every base-colour decode the assembly will need, in first-use order, and decodes the distinct ones in parallel.
 // Stops planning where the original import would stop (a failed primitive, the triangle cap, a refused texture, the
 // predicted 64 M-pixel budget, a job not built or stopped by its budget): from there MaterialFor decodes inline exactly as
 // before, so refusals are unchanged. workMs: summed header/hash and decode/tint time of the workers (SceneLoadTiming).
 static Dictionary<SharpGLTF.Schema2.Material,TexturePlan> PlanTextures(List<PrimitiveJob> jobs,PrimitiveOut?[] outputs,MapPack? layers,TextureShare? share,out double workMs)
 {
  var order=new List<SharpGLTF.Schema2.Material>();var seen=new HashSet<SharpGLTF.Schema2.Material>();long triangles=0;long work=0;
  for(var i=0;i<jobs.Count;i++){if(outputs[i] is null||outputs[i]!.OverBudget||outputs[i]!.Error is not null||(triangles+=outputs[i]!.Triangles)>(layers?.TriangleCap??DefaultTriangleCap))break;if(outputs[i]!.Geometry is not null&&jobs[i].Primitive.Material is { } m&&seen.Add(m))order.Add(m);}
  var wanted=new List<(SharpGLTF.Schema2.Material Material,Image Image,Vector4 Color,bool Keep)>();
  foreach(var m in order){var channel=m.FindChannel("BaseColor");if(channel?.Texture is not Texture texture)continue;if(channel.Value.TextureTransform is not null)break;var content=texture.PrimaryImage.Content;if(!content.IsPng&&!content.IsJpg)break;wanted.Add((m,texture.PrimaryImage,channel.Value.Color,KeepsSourceAlpha(layers,m)));}
  var images=wanted.Select(x=>x.Image).Distinct().ToArray();var imageIndex=images.Select((image,i)=>(image,i)).ToDictionary(x=>x.image,x=>x.i);var info=new (string Sha,int Width,int Height,bool Failed)[images.Length];
  Parallel.For(0,images.Length,i=>{var start=System.Diagnostics.Stopwatch.GetTimestamp();try{var content=images[i].Content;var (w,h)=ImageHeader(content);info[i]=(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content.Content.Span)),w,h,false);}catch(Exception){info[i]=("",0,0,true);}Interlocked.Add(ref work,System.Diagnostics.Stopwatch.GetTimestamp()-start);});
  long predicted=0;var planned=new List<(SharpGLTF.Schema2.Material Material,int Image,TextureKey Key)>();var jobsByKey=new Dictionary<TextureKey,(int Image,Vector4 Color,AlphaMode Mode,float Cutoff,bool Keep)>();
  foreach(var w in wanted)
  {
   var image=imageIndex[w.Image];var header=info[image];if(header.Failed)break;
   var predictedWidth=Math.Min(2048,header.Width);var predictedHeight=Math.Max(1,(long)header.Height*predictedWidth/Math.Max(1,header.Width));if(predictedHeight>8192||predictedWidth*predictedHeight+predicted>64_000_000)break;predicted+=predictedWidth*predictedHeight;
   var key=KeyOf(header.Sha,w.Color,w.Material.Alpha,w.Material.AlphaCutoff);planned.Add((w.Material,image,key));
   jobsByKey[key]=jobsByKey.TryGetValue(key,out var known)?(known.Image,known.Color,known.Mode,known.Cutoff,known.Keep||w.Keep):(image,w.Color,w.Material.Alpha,w.Material.AlphaCutoff,w.Keep);
  }
  var decoded=new Dictionary<TextureKey,(DecodedTexture? Texture,System.Runtime.ExceptionServices.ExceptionDispatchInfo? Error)>();var pending=new List<(TextureKey Key,int Image,Vector4 Color,AlphaMode Mode,float Cutoff,bool Keep)>();
  foreach(var (key,job) in jobsByKey){if(share is not null&&share.Decoded.TryGetValue(key,out var shared)&&(!job.Keep||shared.Alpha is not null)){decoded[key]=(shared,null);share.Reused++;}else pending.Add((key,job.Image,job.Color,job.Mode,job.Cutoff,job.Keep));}
  var results=new (DecodedTexture? Texture,System.Runtime.ExceptionServices.ExceptionDispatchInfo? Error)[pending.Count];
  Parallel.For(0,pending.Count,i=>{var start=System.Diagnostics.Stopwatch.GetTimestamp();var p=pending[i];try{results[i]=(DecodeTinted(images[p.Image].Content,p.Color,p.Mode,p.Cutoff,p.Keep),null);}catch(Exception error){results[i]=(null,System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error));}Interlocked.Add(ref work,System.Diagnostics.Stopwatch.GetTimestamp()-start);});
  for(var i=0;i<pending.Count;i++){decoded[pending[i].Key]=results[i];if(share is not null&&results[i].Texture is { } t){share.Decoded[pending[i].Key]=t;share.DecodedCount++;}}
  var plans=new Dictionary<SharpGLTF.Schema2.Material,TexturePlan>();
  foreach(var p in planned){var d=decoded[p.Key];plans[p.Material]=new(info[p.Image].Width,info[p.Image].Height,d.Texture,d.Error);}
  workMs=work*1000d/System.Diagnostics.Stopwatch.Frequency;return plans;
 }
 static JsonDocument PreflightDocument(byte[] bytes)
 {
  uint U(int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset,4));
  if(U(0)!=0x46546c67||U(4)!=2||U(8)!=bytes.Length||U(16)!=0x4e4f534a)throw new InvalidDataException("Invalid GLB 2 container.");var length=U(12);if(length==0||length>16*1024*1024||length>bytes.Length-20)throw new InvalidDataException("Invalid GLB JSON chunk.");
  var json=JsonDocument.Parse(bytes.AsMemory(20,(int)length));var root=json.RootElement;
  try
  {
   foreach(var name in new[]{"buffers","images"})if(root.TryGetProperty(name,out var entries))foreach(var entry in entries.EnumerateArray())if(entry.TryGetProperty("uri",out _))throw new InvalidDataException("Self-contained GLB required: external and URI resources are refused before loading.");
   if(root.TryGetProperty("extensionsRequired",out var required))foreach(var extension in required.EnumerateArray())if(extension.GetString()!="KHR_materials_unlit")throw new InvalidDataException("Required glTF extension/compression is unsupported: "+extension.GetString());
  }
  catch{json.Dispose();throw;}
  return json;
 }
 static string ScopeNoteOf(JsonElement root)
 {
  if(!root.TryGetProperty("asset",out var asset)||!asset.TryGetProperty("extras",out var extras)||extras.ValueKind!=JsonValueKind.Object||!extras.TryGetProperty("mvmScopeNote",out var value))return "";
  if(value.ValueKind!=JsonValueKind.String)throw new InvalidDataException("Scene scope note must be text.");
  var note=value.GetString()!;if(note.Length>512||note.Any(char.IsControl))throw new InvalidDataException("Scene scope note exceeds supported text bounds.");return note;
 }
 static HashSet<int> CameraRelativeNodesOf(JsonElement root)
 {
  if(!root.TryGetProperty("asset",out var asset)||!asset.TryGetProperty("extras",out var extras)||extras.ValueKind!=JsonValueKind.Object||!extras.TryGetProperty("mvmCameraRelativeNodes",out var value))return [];
  if(value.ValueKind!=JsonValueKind.Array||value.GetArrayLength()>32)throw new InvalidDataException("Camera-relative mesh list must contain at most 32 node indices.");
  var count=root.GetProperty("nodes").GetArrayLength();var indices=new HashSet<int>();foreach(var item in value.EnumerateArray())if(!item.TryGetInt32(out var index)||index<0||index>=count||!indices.Add(index))throw new InvalidDataException("Invalid camera-relative mesh node index.");return indices;
 }
 static int ReplayBoltNodeOf(JsonElement root)
 {
  if(!root.GetProperty("asset").TryGetProperty("extras",out var extras)||extras.ValueKind!=JsonValueKind.Object||!extras.TryGetProperty("mvmReplayBoltNode",out var value))return -1;
  if(!value.TryGetInt32(out var index)||index<0||index>=root.GetProperty("nodes").GetArrayLength())throw new InvalidDataException("Invalid replay bolt mesh node.");return index;
 }
 static GltfScene LoadFast(string path,double scale,string? displayName,SceneLoadTiming? timing,TextureShare? share,(string Sha256,string Message)? expected,Action<string>? progress,MapPack? map=null,int? skyTriangles=null)
 {
  if(!double.IsFinite(scale)||scale<=0||scale>10000)throw new InvalidDataException("Scene scale must be finite, positive and at most 10000.");
  if(!string.Equals(Path.GetExtension(path),".glb",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Select a self-contained static .glb.");
  byte[] bytes;using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){if(input.Length<20||input.Length>MaximumBytes)throw new InvalidDataException("GLB size must be between 20 bytes and 256 MiB.");bytes=new byte[(int)input.Length];input.ReadExactly(bytes);}
  lastFastBuild=default;var sha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();map=ResolveMap(path,sha,map,expected,skyTriangles.HasValue);
  JsonDocument json;try{json=PreflightDocument(bytes);}catch(JsonException error){throw new InvalidDataException("Invalid GLB JSON chunk.",error);}
  progress?.Invoke("map file read");
  try
  {
   var pinned=sha==ReplayClip.ExpectedSceneSha256;
   // Trade-off (documented): SharpGLTF Strict validation costs 0.4-1.1 s on the replay scene and is skipped ONLY for these
   // SHA-256-pinned bytes, which every earlier build accepted under Strict; Skip reads identical geometry and image bytes from
   // them (launch-perf harness S2/S3, --verify-startup). Every other GLB, including any changed replay scene, stays Strict.
   using var stream=new MemoryStream(bytes,false);var model=ModelRoot.ReadGLB(stream,new ReadSettings{Validation=pinned?SharpGLTF.Validation.ValidationMode.Skip:SharpGLTF.Validation.ValidationMode.Strict});NativeBlendOverrides.Apply(model);
   if(model.LogicalSkins.Count>0||model.LogicalAnimations.Count>0)throw new InvalidDataException("This importer supports static scenes; skinning and animation are not supported.");
   var scene=model.DefaultScene??model.LogicalScenes.FirstOrDefault()??throw new InvalidDataException("GLB has no scene.");var root=json.RootElement;var result=new GltfScene{Name=displayName??Path.GetFileNameWithoutExtension(path),ScopeNote=ScopeNoteOf(root),SourceSha256=sha,SourceMap=map};var cameraRelative=CameraRelativeNodesOf(root);var replayBolt=ReplayBoltNodeOf(root);
   progress?.Invoke("map glTF parsed");
   var farVistas=MapFarVista.AppliesTo(map,path,scale)?MapFarVista.Validate(root,map!.FarVistas):[];
   var visited=new HashSet<Node>();var jobs=new List<PrimitiveJob>();
   var emittedFarVistas=new HashSet<int>();
   void Visit(Node node,int depth,Matrix4x4 parentWorld,bool hasParent)
   {
    if(depth>128||!visited.Add(node))throw new InvalidDataException("Invalid or excessively deep scene hierarchy.");
    var relative=cameraRelative.Contains(node.LogicalIndex);
    var bolt=node.LogicalIndex==replayBolt;
    var far=farVistas.Contains(node.LogicalIndex);
    if(skyTriangles.HasValue&&(relative||bolt))throw new InvalidDataException("Sky dome requires static world geometry.");
    if(far&&(relative||bolt||node.Mesh is null||node.VisualChildren.Any()))throw new InvalidDataException("A map far vista must be a static world leaf.");
    if(bolt&&(relative||node.Mesh is null||node.VisualChildren.Any()))throw new InvalidDataException("Replay bolt must be a static world leaf mesh.");
    if(relative&&(node.Mesh is null||node.VisualChildren.Any()))throw new InvalidDataException("Camera-relative nodes must be static leaf meshes.");
    var world=hasParent?node.LocalMatrix*parentWorld:node.LocalMatrix;
    if(node.Mesh is Mesh mesh)
    {
     if(!Matrix4x4.Invert(world,out var inverse))throw new InvalidDataException("Node transform is singular.");var normalMatrix=Matrix4x4.Transpose(inverse);var reversed=world.GetDeterminant()<0;
     foreach(var primitive in mesh.Primitives)
     {
      if(far&&primitive.Material?.Alpha==AlphaMode.BLEND)throw new InvalidDataException("Map far vistas require opaque or masked materials.");
      if(primitive.MorphTargetsCount>0||primitive.DrawPrimitiveType!=PrimitiveType.TRIANGLES)throw new InvalidDataException("Only static triangle primitives are supported.");
      if(primitive.GetVertexAccessor("COLOR_0") is not null||primitive.GetVertexAccessor("COLOR_1") is not null)throw new InvalidDataException("Vertex colors are not supported by this renderer. Bake them into base-color textures or material colors, then reimport the GLB.");
      if(primitive.GetVertexAccessor("POSITION") is null)throw new InvalidDataException("Primitive has no positions.");var channel=primitive.Material?.FindChannel("BaseColor");if(channel?.Texture is not null&&primitive.GetVertexAccessor("TEXCOORD_"+channel.Value.TextureCoordinate) is null)throw new InvalidDataException("Textured primitive has no matching UV coordinates.");
      jobs.Add(new(node.LogicalIndex,mesh.LogicalIndex,primitive,world,normalMatrix,reversed,relative,bolt,far));
     }
    }
    foreach(var child in node.VisualChildren)Visit(child,depth+1,world,true);
   }
   // A visit refusal is raised after the jobs visited before it (the sequential importer built those first).
   System.Runtime.ExceptionServices.ExceptionDispatchInfo? visitError=null;
   try{foreach(var node in scene.VisualChildren)Visit(node,0,Matrix4x4.Identity,false);}catch(Exception error)when(error is not OutOfMemoryException){visitError=System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);}
   // Schedule only up to the first job whose upper-bound running total passes the cap; each gets the budget the bound leaves.
   var budgets=new long[jobs.Count];long bound=0;var scheduled=0;
   var cap=skyTriangles??map?.TriangleCap??DefaultTriangleCap;while(scheduled<jobs.Count){budgets[scheduled]=cap-bound;bound+=TriangleBound(jobs[scheduled].Primitive);scheduled++;if(bound>cap)break;}
   var coordinateLimit=skyTriangles.HasValue?SourceSkyDome.MaxCoordinateCm:MapFarVista.WorldLimitCm;
   var geometryClock=System.Diagnostics.Stopwatch.StartNew();var outputs=new PrimitiveOut?[jobs.Count];
   Parallel.For(0,scheduled,i=>outputs[i]=BuildPrimitive(jobs[i],scale,budgets[i],coordinateLimit));lastFastBuild=(jobs.Count,scheduled,0,outputs.Count(o=>o?.Sparse==true));
   if(timing is not null)timing.GeometryWallMilliseconds+=geometryClock.Elapsed.TotalMilliseconds;progress?.Invoke("map geometry built");
   var planClock=System.Diagnostics.Stopwatch.StartNew();var plans=PlanTextures(jobs,outputs,map,share,out var planWorkMs);progress?.Invoke("map textures decoded");
   if(timing is not null){timing.TexturePlanWallMilliseconds+=planClock.Elapsed.TotalMilliseconds;timing.MaterialMilliseconds+=planWorkMs;}
   var materials=new Dictionary<SharpGLTF.Schema2.Material,System.Windows.Media.Media3D.Material>();long decodedPixels=0;var distinctBitmaps=new HashSet<BitmapSource>(ReferenceEqualityComparer.Instance);
   var legacyRelativeBrush=Environment.GetEnvironmentVariable("MVM_PROFILE_WPF_LEGACY_RELATIVE_BRUSH")=="1";
   System.Windows.Media.Media3D.Material MaterialFor(SharpGLTF.Schema2.Material? source)
   {
    if(source is not null&&materials.TryGetValue(source,out var cached))return cached;
    var channel=source?.FindChannel("BaseColor");var color=channel?.Color??Vector4.One;Brush brush;(BitmapSource,bool,float)? pendingAlpha=null;
    if(channel?.Texture is Texture texture)
    {
     if(channel.Value.TextureTransform is not null)throw new InvalidDataException("Texture transforms are not supported; bake them into UV coordinates.");
     var content=texture.PrimaryImage.Content;if(!content.IsPng&&!content.IsJpg)throw new InvalidDataException("Embedded base-color texture must be PNG or JPEG.");
     var alphaBinding=map is { } alphaMap&&alphaMap.Has("alpha")&&(source?.Alpha??AlphaMode.OPAQUE)==AlphaMode.OPAQUE&&source?.Name is { } alphaName&&SourceAlphaBindings.Load(alphaMap).TryGetValue(alphaName,out var found)?found:null;
     var mode=source?.Alpha??AlphaMode.OPAQUE;var cutoff=source?.AlphaCutoff??.5f;
     var plan=source is not null&&plans.TryGetValue(source,out var p)&&(p.Error is not null||p.Texture is not null&&(alphaBinding is null||p.Texture.Alpha is not null))?p:null;
     var (originalWidth,originalHeight)=plan is null?ImageHeader(content):(plan.OriginalWidth,plan.OriginalHeight);
     var predictedWidth=Math.Min(2048,originalWidth);var predictedHeight=Math.Max(1,(long)originalHeight*predictedWidth/Math.Max(1,originalWidth));if(predictedHeight>8192||predictedWidth*predictedHeight+decodedPixels>64_000_000)throw new InvalidDataException("Texture dimensions exceed decoded pixel budget.");
     plan?.Error?.Throw();var decoded=plan?.Texture??DecodeTinted(content,color,mode,cutoff,alphaBinding is not null);
     decodedPixels+=(long)decoded.Width*decoded.Height;if(decodedPixels>64_000_000||decoded.Height>8192)throw new InvalidDataException("Decoded texture budget exceeded (64 million pixels).");
     if(alphaBinding is not null)pendingAlpha=(decoded.Alpha!,alphaBinding.Translucent,alphaBinding.Clip);distinctBitmaps.Add(decoded.Tinted);
     brush=new ImageBrush(decoded.Tinted){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=legacyRelativeBrush?BrushMappingMode.RelativeToBoundingBox:BrushMappingMode.Absolute};result.TexturedMaterials++;
    }
    else brush=new SolidColorBrush(Color.FromScRgb(color.W,color.X,color.Y,color.Z));
     brush.Freeze();System.Windows.Media.Media3D.Material material=source?.Unlit==true?new EmissiveMaterial(brush):new DiffuseMaterial(brush);material.Freeze();if(source is not null)materials.Add(source,material);if(map is { } textureMap&&channel?.Texture is not null&&source?.Name is { } hiName&&SourceTextureBindings.Materials(textureMap).TryGetValue(hiName,out var hiFile))result.GpuSourceTexture[material]=(hiFile,color,source.Alpha,source.AlphaCutoff,false);if((source?.Alpha??AlphaMode.OPAQUE)==AlphaMode.OPAQUE&&channel?.Texture is not null)result.GpuOpaqueAlphaMaterials.Add(material);if(source?.Alpha==AlphaMode.MASK&&channel?.Texture is not null)result.GpuMaskCutoff[material]=source.AlphaCutoff;if(pendingAlpha is { } kept){result.GpuSourceAlpha[material]=kept;pendingAlpha=null;}if(source?.Alpha==AlphaMode.BLEND)result.GpuBlendMaterials.Add(material);if(IsDecal(source))result.GpuDecalMaterials.Add(material);if(source?.Name is "Kingdom2_0_M0_AddScreenA_MI" or "Kingdom2_0_M0_AddScreenB_MI")result.GpuUnlitPosterMaterials.Add(material);if(ReferenceEquals(map,ReplayPacks.Pitt)&&source?.Name=="Kingdom2_M0_WallPanelA_MI")result.GpuWallPanelNormalMaterials.Add(material);if(map is { } normalMap&&normalMap.Has("normals")&&source?.Name is { } sourceName&&SourceNormalBindings.MaterialsFor(normalMap).Contains(sourceName))result.GpuSourceNormalMaterials.Add(material,sourceName);if(source?.Name is { } anyName){result.GpuSourceMaterialNames.TryAdd(material,anyName);RememberSourceName(material,anyName);}return material;
   }
   for(var i=0;i<jobs.Count;i++)
   {
    var job=jobs[i];var output=outputs[i];var budget=cap-(long)result.TriangleCount;
    // Not built, or stopped by an upper-bound budget the exact total does not reach: build it here with the exact budget.
    if(output is null||output.OverBudget&&output.Triangles<=budget){output=BuildPrimitive(job,scale,budget,coordinateLimit);lastFastBuild.Inline++;if(output.Sparse)lastFastBuild.Sparse++;}
    // The sequential importer counted each triangle before its corners: past the cap, the cap refusal comes first.
    if(output.Triangles>budget)throw new InvalidDataException(CapMessage(cap));
    output.Error?.Throw();result.TriangleCount+=output.Triangles;
    if(job.Relative)result.CameraRelativeTriangleCount+=output.Triangles;result.PeakVertexReuseCache=Math.Max(result.PeakVertexReuseCache,output.Inserted);
    if(output.Geometry is not { } geometry)continue;
    if(timing is not null)timing.GeometryMilliseconds+=output.Ms;
    if(!job.Relative&&!job.FarVista){var bounds=result.Bounds;foreach(var point in output.Emitted)bounds.Union(point);result.Bounds=bounds;}
    var materialClock=timing is null?0:System.Diagnostics.Stopwatch.GetTimestamp();var material=MaterialFor(job.Primitive.Material);if(timing is not null)timing.MaterialMilliseconds+=System.Diagnostics.Stopwatch.GetElapsedTime(materialClock).TotalMilliseconds;
    var visual=new GeometryModel3D(geometry,material){BackMaterial=job.Primitive.Material?.DoubleSided==true?material:null};visual.Freeze();if(!job.Relative&&!job.Bolt&&map?.Has("lightmaps")==true)result.GpuLeafSource.Add(visual,(job.Node,job.Mesh,job.Primitive.LogicalIndex,output.Source));(job.Relative?result.CameraRelativeModel:job.Bolt?result.ReplayBoltModel:result.Model).Children.Add(visual);
    if(!job.Relative&&!job.Bolt&&map is {BuiltIn:false})result.KeepSecondaryUvs(job.Primitive,visual,output.Source);
    if(job.FarVista&&result.TagFarVista(visual,geometry,material))emittedFarVistas.Add(job.Node);
   }
   visitError?.Throw();if(!emittedFarVistas.SetEquals(farVistas))throw new InvalidDataException("Map far vista has no renderable geometry beyond ordinary world bounds.");result.DistinctBaseColorBitmaps=distinctBitmaps.Count;
   if(cameraRelative.Any(i=>!visited.Any(n=>n.LogicalIndex==i))||(replayBolt>=0&&!visited.Any(n=>n.LogicalIndex==replayBolt)))throw new InvalidDataException("State or camera-relative node is outside the active scene.");if(result.Bounds.IsEmpty||result.Model.Children.Count==0)throw new InvalidDataException("Scene has no renderable world triangle geometry.");result.Model.Freeze();result.CameraRelativeModel.Freeze();result.ReplayBoltModel.Freeze();
   progress?.Invoke("map scene assembled");return result;
  }
  catch(InvalidDataException){throw;}catch(Exception error)when(error is not OutOfMemoryException){throw new InvalidDataException("GLB rejected: "+error.Message,error);}
  finally{json.Dispose();}
 }
 // --verify-startup hooks: either importer explicitly, and the top-down matrices against SharpGLTF's Node.WorldMatrix.
 internal static GltfScene LoadForStartupCheck(string path,double scale,bool legacy,TextureShare? share=null,MapPack? map=null)=>legacy?LoadLegacy(path,scale,null,null,map:map):LoadFast(path,scale,null,null,share,null,null,map);
 internal static (int Nodes,int Mismatches,int MaxDepth) CompareWorldMatrices(string path)
 {
  using var stream=File.OpenRead(path);var model=ModelRoot.ReadGLB(stream,new ReadSettings{Validation=SharpGLTF.Validation.ValidationMode.Strict});
  var scene=model.DefaultScene??model.LogicalScenes.First();int nodes=0,mismatches=0,maxDepth=0;var visited=new HashSet<Node>();
  void Down(Node node,Matrix4x4 parentWorld,bool hasParent,int depth)
  {
   if(depth>128||!visited.Add(node))return;var world=hasParent?node.LocalMatrix*parentWorld:node.LocalMatrix;var reference=node.WorldMatrix;nodes++;maxDepth=Math.Max(maxDepth,depth);
   for(var r=0;r<4;r++)for(var c=0;c<4;c++)if(BitConverter.SingleToInt32Bits(world[r,c])!=BitConverter.SingleToInt32Bits(reference[r,c])){mismatches++;r=4;break;}
   foreach(var child in node.VisualChildren)Down(child,world,true,depth+1);
  }
  foreach(var node in scene.VisualChildren)Down(node,Matrix4x4.Identity,false,0);return(nodes,mismatches,maxDepth);
 }
 public CameraShot FrameShot(DemoEntry demo)
 {
  var shot=CameraMath.CreateShot(demo,"Imported scene framing");
  for(var i=0;i<2;i++){var key=shot.Keys[i];var pose=CameraNavigation.Frame(Bounds,60,16d/9,i==0?-.18:.18);key.X=pose.X;key.Y=pose.Y;key.Z=pose.Z;key.Yaw=pose.Yaw;key.Pitch=pose.Pitch;key.Roll=pose.Roll;key.Fov=pose.Fov;}return shot;
 }
}
// --profile-render (RenderProfiling): Geometry/MaterialMilliseconds keep their meaning on both importers: the summed time of
// each emitted primitive's geometry build, and of producing materials (MaterialFor calls plus, on the fast importer, the
// workers' image header/hash and decode/tint time). On the parallel importer these are work sums, not wall time; the wall
// time of the parallel geometry build and of the texture plan are separate fields (fast importer only, 0 under legacy).
internal sealed class SceneLoadTiming
{
 public double GeometryMilliseconds {get;set;}
 public double MaterialMilliseconds {get;set;}
 public double GeometryWallMilliseconds {get;set;}
 public double TexturePlanWallMilliseconds {get;set;}
}
