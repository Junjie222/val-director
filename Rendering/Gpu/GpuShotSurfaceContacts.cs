using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 ShotSurfaceQueries? shotSurfaceQueries;
 ReplayPack? shotSurfaceReplay;
 ShotSurfaceBindings? shotSurfaceBindings;
 string? shotSurfaceMetadataFailure;
 int shotSurfaceLeafCount,shotSurfaceUnknownLeaves;
 internal sealed record SurfaceContactQueryDiagnostics(string SourceSceneSha256,string? GunfireSha256,string MetadataBasis,string? BindingsSha256,string? SelectorsSha256,string? EnumsSha256,int IndexedLeaves,int UnknownPhysicalLeaves,int ComputedProjectiles,int CachedProjectiles,string? MetadataFailure,string PlacementEvidence,string PenetrationBranchEvidence,bool NativeCollisionOverrideVerified);
 internal SurfaceContactQueryDiagnostics ShotSurfaceContactDiagnostics=>new(scene.SourceSha256,shotSurfaceReplay?.GunfireSha256,shotSurfaceBindings?.Basis??"not requested",shotSurfaceBindings?.BindingsSha256,shotSurfaceBindings?.SelectorsSha256,shotSurfaceBindings?.EnumsSha256,shotSurfaceLeafCount,shotSurfaceUnknownLeaves,shotSurfaceQueries?.ComputedProjectiles??0,shotSurfaceQueries?.CachedProjectiles??0,shotSurfaceMetadataFailure,"Recorded firing ray intersected with static render geometry; wall location reconstructed","unknown; damage wallbang flags do not choose entry, exit or penetration strength",false);
 // Both raster and traced effects use this same optional callback. Its immutable
 // scene/replay service is created once; camera changes do not invalidate a shot.
 internal ShotSurfaceQueries.SurfaceQueryResult ResolveShotSurfaceContact(ShotEvents.Shot shot,int projectile)
 {
  var replay=ReplayPacks.Active;
  if(shotSurfaceQueries is null||!ReferenceEquals(shotSurfaceReplay,replay))
  {
   if(world.Count!=scene.Model.Children.Count)throw new InvalidOperationException("Shot surface queries require the complete initialized world leaf list.");
   if(ReplayPacks.MapFor(replay) is { } expected&&(expected.SceneSha256!=scene.SourceSha256||
    !ReferenceEquals(expected,mapPack)&&(expected.ManifestSha256 is null||expected.ManifestSha256!=mapPack?.ManifestSha256)))
    throw new InvalidDataException("Shot surface replay and loaded map scene differ.");
   var events=ShotEvents.LoadBundled();if(!ReferenceEquals(ReplayPacks.Active,replay))throw new InvalidOperationException("Replay changed while binding shot surface source data.");
   shotSurfaceReplay=replay;shotSurfaceBindings=null;shotSurfaceMetadataFailure=null;shotSurfaceLeafCount=shotSurfaceUnknownLeaves=0;
   shotSurfaceQueries=new(scene.SourceSha256,replay.GunfireSha256,events.All,BuildShotSurfaceLeaves);
  }
  return shotSurfaceQueries.ForProjectile(shot,projectile);
 }
 IReadOnlyList<ShotSurfaceQueries.SurfaceLeaf> BuildShotSurfaceLeaves()
 {
  var models=scene.Model.Children.OfType<GeometryModel3D>().ToArray();
  if(models.Length!=scene.Model.Children.Count||world.Count!=models.Length)throw new InvalidDataException("Shot surface model and GPU leaf order/count are incomplete.");
  var bindings=LoadShotSurfaceBindings();shotSurfaceBindings=bindings;
  var result=new ShotSurfaceQueries.SurfaceLeaf[models.Length];var padding=MaximumFloatPositionErrorCm+1e-6;
  if(!double.IsFinite(padding)||padding<0)throw new InvalidDataException("Shot surface GPU conversion error is invalid.");
  for(var index=0;index<models.Length;index++)
  {
   var model=models[index];var uploaded=world[index];
   if(model.Geometry is not MeshGeometry3D geometry||!geometry.IsFrozen||uploaded.Indices!=geometry.TriangleIndices.Count)throw new InvalidDataException("Shot surface geometry no longer matches its uploaded leaf.");
   if(model.Material is { } material&&(!materials.TryGetValue(material,out var uploadedMaterial)||!ReferenceEquals(uploadedMaterial,uploaded.Material)))throw new InvalidDataException("Shot surface material no longer matches GPU leaf order.");
   var node=-1;var mesh=-1;var primitive=-1;
   if(scene.GpuLeafSource.TryGetValue(model,out var source)){node=source.Node;mesh=source.Mesh;primitive=source.Primitive;}
   var name=model.Material is { } sourceMaterial&&scene.GpuSourceMaterialNames.TryGetValue(sourceMaterial,out var sourceName)?sourceName:null;
   var b=uploaded.Bounds;
   if(b.Empty)throw new InvalidDataException("A nonempty shot surface leaf has an empty uploaded bound.");
   result[index]=new(geometry,new Rect3D(b.X-b.ExtentX,b.Y-b.ExtentY,b.Z-b.ExtentZ,b.ExtentX*2,b.ExtentY*2,b.ExtentZ*2),new(name),node,mesh,primitive,padding);
  }
  try
  {
   if(bindings.BindingsSha256 is not null&&bindings.Primitives.Count!=models.Length)throw new InvalidDataException("Pinned shot surface primitive count differs from the loaded world.");
   for(var index=0;index<result.Length;index++){var leaf=result[index];result[index]=leaf with{Material=bindings.ResolveMaterial(leaf.Material.SourceName,leaf.Node,leaf.Mesh,leaf.Primitive)};}
  }
  catch(InvalidDataException error)
  {
   // Refuse the entire optional join, including rows resolved before a mismatch.
   // Immutable geometry/order errors above stay hard failures; metadata cannot
   // turn them into guessed material families or prevent geometry-only contacts.
   shotSurfaceMetadataFailure=error.Message;bindings=ShotSurfaceBindings.Empty(scene.SourceSha256,"shot_surfaces primitive/material join refused; native physical surface unavailable");shotSurfaceBindings=bindings;
   for(var index=0;index<result.Length;index++)result[index]=result[index] with{Material=new(result[index].Material.SourceName,PhysicalBindingBasis:bindings.Basis)};
  }
  shotSurfaceUnknownLeaves=result.Count(leaf=>leaf.Material.NativePhysSurface is null);
  shotSurfaceLeafCount=result.Length;return result;
 }
 ShotSurfaceBindings LoadShotSurfaceBindings()
 {
  try
  {
   if(mapPack?.Layer("shot_surfaces") is not { } layer)return ShotSurfaceBindings.Empty(scene.SourceSha256,"map has no pinned shot_surfaces layer; native physical surface unavailable");
   var selectors=mapPack.Layer("shot_surfaces","selectors");var enums=mapPack.Layer("shot_surfaces","enums");
   return ShotSurfaceBindings.Load(scene.SourceSha256,new(layer.Path,layer.Sha256),selectors is null?null:new(selectors.Path,selectors.Sha256),enums is null?null:new(enums.Path,enums.Sha256));
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
  {
   // A refused optional metadata layer must not become a guessed physical family.
   // Geometry stays available with exact importer names and an inspectable failure.
   shotSurfaceMetadataFailure=error.Message;return ShotSurfaceBindings.Empty(scene.SourceSha256,"shot_surfaces metadata refused; native physical surface unavailable");
  }
 }
}

// SURFACE_BINDINGS_BEGIN
// Authoring declarations and native CDO numeric enum evidence, never native collision parity.
internal sealed class ShotSurfaceBindings
{
 internal sealed record PinnedFile(string Path,string Sha256);
 internal sealed record Binding(int MaterialIndex,string Name,string SourcePackage,string? PhysicalMaterial,string PhysicalBindingBasis,string? NativeSurface,int? NativeSurfaceNumber,string? PhysicalSourcePropertiesSha256=null);
 internal sealed record PrimitiveBinding(int Node,int Mesh,int Primitive,int MaterialIndex);
 internal string SceneSha256 {get;}
 internal string Basis {get;}
 internal string? BindingsSha256 {get;private init;}
 internal string? SelectorsSha256 {get;private init;}
 internal string? EnumsSha256 {get;private init;}
 internal IReadOnlyDictionary<string,Binding> Materials {get;private init;}
 internal IReadOnlyDictionary<(int Node,int Mesh,int Primitive),PrimitiveBinding> Primitives {get;private init;}
 internal IReadOnlyDictionary<string,JsonElement> Selectors {get;private init;}
 internal const string NativeSurfaceBasis="Exact serialized PhysicalMaterial.SurfaceType number joined to pinned EAresSurfaceType numeric entries; native conversion function and collision overrides unverified";
 ShotSurfaceBindings(string sceneSha256,string basis)
 {SceneSha256=sceneSha256;Basis=basis;Materials=new Dictionary<string,Binding>(StringComparer.Ordinal);Primitives=new Dictionary<(int,int,int),PrimitiveBinding>();Selectors=new Dictionary<string,JsonElement>(StringComparer.Ordinal);}
 internal static ShotSurfaceBindings Empty(string sceneSha256,string basis)=>new(sceneSha256,basis);
 internal static ShotSurfaceBindings Load(string sceneSha256,PinnedFile bindings,PinnedFile? selectors,PinnedFile? enums)
 {
  using var source=Read(bindings,8<<20);var root=source.RootElement;
  if(Text(root,"schema")!="mvm-derived-material-physical-bindings/1"||Text(root,"scene_sha256")!=sceneSha256)throw new InvalidDataException("Shot surface bindings target a different scene or schema.");
  var native=new Dictionary<string,(string Label,int Number,string SourceSha)>(StringComparer.Ordinal);var selectorProperties=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
  if((selectors is null)!=(enums is null))throw new InvalidDataException("Native shot surface metadata requires both selector and enum pins.");
  if(selectors is not null&&enums is not null)
  {
   using var cdo=Read(selectors,2<<20);using var labels=Read(enums,256<<10);var cdoRoot=cdo.RootElement;
   if(Text(cdoRoot,"schema")!="mvm-native-world-impact-selectors/1"||!string.Equals(Text(cdoRoot.GetProperty("nativeEnumSource"),"enumDumpSha256"),enums.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Native shot surface selector/enum provenance differs.");
   var numericLabels=labels.RootElement.GetProperty("EAresSurfaceType");
   var physicalRows=cdoRoot.GetProperty("physicalMaterials");if(physicalRows.GetArrayLength()>256)throw new InvalidDataException("Native physical surface table exceeds its bounded size.");
   foreach(var physical in physicalRows.EnumerateArray())
   {
    var package=Text(physical,"package");var number=physical.GetProperty("surfaceNumber").GetInt32();var label=Text(physical,"aresSurfaceEnumLabel");var serialized=Text(physical.GetProperty("nativeProperties"),"SurfaceType");const string prefix="EPhysicalSurface::SurfaceType";
    if(number<0||number>255||!serialized.StartsWith(prefix,StringComparison.Ordinal)||!int.TryParse(serialized.AsSpan(prefix.Length),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var serializedNumber)||serializedNumber!=number||!numericLabels.TryGetProperty(number.ToString(System.Globalization.CultureInfo.InvariantCulture),out var expected)||expected.GetString()!=label)throw new InvalidDataException("Serialized physical surface number and native enum label differ.");
    var sourceSha=Hash(Text(physical,"sourcePropertiesSha256"));if(!native.TryAdd(package,(label,number,sourceSha)))throw new InvalidDataException("Native physical material package is duplicated.");
   }
   var selectorRows=cdoRoot.GetProperty("selectors");if(selectorRows.GetArrayLength()>64)throw new InvalidDataException("Native impact selector table exceeds its bounded size.");
   foreach(var selector in selectorRows.EnumerateArray())
   {
    Hash(Text(selector,"sourcePropertiesSha256"));if(!selectorProperties.TryAdd(Text(selector,"package"),selector.GetProperty("nativeProperties").Clone()))throw new InvalidDataException("Native impact selector package is duplicated.");
   }
  }
  var materialRows=root.GetProperty("rows");if(materialRows.GetArrayLength()>4096)throw new InvalidDataException("Shot surface material table exceeds its bounded size.");
  var materials=new Dictionary<string,Binding>(StringComparer.Ordinal);var indices=new HashSet<int>();
  foreach(var row in materialRows.EnumerateArray())
  {
   var index=row.GetProperty("gltf_material_index").GetInt32();var name=Text(row,"gltf_material_name");var package=Text(row,"source_material_package");var physical=OptionalText(row,"physical_material_object");var basis=Text(row,"physical_binding_basis");
   if(index<0||!indices.Add(index)||row.TryGetProperty("native_collision_override_verified",out var collision)&&collision.GetBoolean())throw new InvalidDataException("Shot surface source material index or collision evidence is invalid.");
   string? surface=null,physicalSha=null;int? number=null;
   if(physical is not null&&native.TryGetValue(ObjectPackage(physical),out var resolved)){surface=resolved.Label;number=resolved.Number;physicalSha=resolved.SourceSha;}
   if(!materials.TryAdd(name,new(index,name,package,physical,basis,surface,number,physicalSha)))throw new InvalidDataException("Shot surface source material name is duplicated.");
  }
  var primitiveRows=root.GetProperty("primitive_material_bindings");if(primitiveRows.GetArrayLength()>131072)throw new InvalidDataException("Shot surface primitive table exceeds its bounded size.");
  var primitives=new Dictionary<(int Node,int Mesh,int Primitive),PrimitiveBinding>();
  foreach(var row in primitiveRows.EnumerateArray())
  {
   var node=row.GetProperty("node").GetInt32();var mesh=row.GetProperty("mesh").GetInt32();var primitive=row.GetProperty("primitive").GetInt32();var material=row.GetProperty("material_index").GetInt32();
   if(node<0||mesh<0||primitive<0||!indices.Contains(material)||!primitives.TryAdd((node,mesh,primitive),new(node,mesh,primitive,material)))throw new InvalidDataException("Shot surface primitive has an invalid or ambiguous source material binding.");
  }
  return new(sceneSha256,selectors is null?"Scene-pinned source material declarations; native physical enum proof unavailable":NativeSurfaceBasis){BindingsSha256=Hash(bindings.Sha256),SelectorsSha256=selectors is null?null:Hash(selectors.Sha256),EnumsSha256=enums is null?null:Hash(enums.Sha256),Materials=materials,Primitives=primitives,Selectors=selectorProperties};
 }
 internal ShotSurfaceQueries.SurfaceMaterial ResolveMaterial(string? name,int node,int mesh,int primitive)
 {
  if(name is null||!Materials.TryGetValue(name,out var source))return new(name,PhysicalBindingBasis:Basis+"; source material is unmapped");
  if(!Primitives.TryGetValue((node,mesh,primitive),out var leaf))return new(name,source.SourcePackage,PhysicalBindingBasis:Basis+"; exact source primitive unavailable");
  if(leaf.MaterialIndex!=source.MaterialIndex)throw new InvalidDataException("Loaded source material differs from its pinned node/mesh/primitive binding.");
  return new(name,source.SourcePackage,source.PhysicalMaterial,source.PhysicalBindingBasis,source.NativeSurface is null?null:"EAresSurfaceType::"+source.NativeSurface);
 }
 static string ObjectPackage(string path){var at=path.LastIndexOf('.');return at>path.LastIndexOf('/')?path[..at]:path;}
 static string Text(JsonElement value,string name)
 {if(!value.TryGetProperty(name,out var element)||element.ValueKind!=JsonValueKind.String||element.GetString() is not {Length:>0} text||text.Length>4096||text.Any(char.IsControl))throw new InvalidDataException("Shot surface metadata text is invalid: "+name);return text;}
 static string? OptionalText(JsonElement value,string name)=>value.TryGetProperty(name,out var element)&&element.ValueKind!=JsonValueKind.Null?Text(value,name):null;
 static string Hash(string value){if(value.Length!=64||value.Any(c=>!Uri.IsHexDigit(c)))throw new InvalidDataException("Shot surface metadata SHA-256 is malformed.");return value.ToLowerInvariant();}
 static JsonDocument Read(PinnedFile file,int maximumBytes)
 {
  var hash=Hash(file.Sha256);using var input=File.OpenRead(file.Path);if(input.Length<2||input.Length>maximumBytes)throw new InvalidDataException("Shot surface metadata exceeds its bounded size.");
  var bytes=new byte[(int)input.Length];input.ReadExactly(bytes);if(!Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Pinned shot surface metadata changed: "+Path.GetFileName(file.Path));
  return JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=64});
 }
}
// SURFACE_BINDINGS_END
