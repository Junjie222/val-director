using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Seven recovered opaque material instances whose source JSON binds a tangent-space normal
// under the same rule as the verified WallPanelA trial (BlendMode 0, NMINT A 1, top normals,
// MSM_AresEnvironment). Every file is hash-pinned through the manifest; any mismatch refuses
// the binding instead of guessing. Roughness/MRA, intensity scaling and lighting stay untouched.
static partial class SourceNormalBindings
{
 public const string ManifestSha256="fc62e615670582a413b1bf1a2dc83027ef8949f0afa9d0ad5565168bad597de7";
 public static readonly IReadOnlySet<string> Materials=new HashSet<string>(StringComparer.Ordinal){
  "Concrete_M7_PouredConcreteWhiteChips_MI","Concrete_M7_PouredConcreteWhiteChips_Dark_MI","StoneBrickWall_B_M0_MI",
  "Metal_M2_FlatMed_MI","Tile_M0_MosaicA_MI","Wood_M16_DeckA_MI","Gate_2_M0_MI"};
 public sealed record Binding(string Material,string NormalFile,string NormalSha256,int Width,int Height,byte[] Bgra);
 public static string Folder=>Path.Combine(AppContext.BaseDirectory,"source-normals");
 // Material names a map binds: Pitt's fixed seven; another map's are the names its manifest lists (each still checked against the rule).
 public static IReadOnlySet<string> MaterialsFor(MapPack map)
 {
  if(map.BuiltIn)return Materials;
  lock(names)
  {
   if(names.TryGetValue(map,out var known))return known;var layer=map.Layer("normals");var set=new HashSet<string>(StringComparer.Ordinal);
   if(layer is not null){if(ProjectSession.Hash(layer.Path)!=layer.Sha256)throw new InvalidDataException("Source normal binding manifest changed.");using var json=JsonDocument.Parse(File.ReadAllText(layer.Path));foreach(var item in json.RootElement.GetProperty("Bindings").EnumerateArray())set.Add(item.GetProperty("Material").GetString()!);}
   foreach(var item in SupplementEntries(map))if(!set.Add(item.GetProperty("Material").GetString()!))throw new InvalidDataException("Supplemental normals cannot replace an existing binding.");
   names[map]=set;return set;
  }
 }
 static readonly Dictionary<MapPack,IReadOnlySet<string>> names=new(ReferenceEqualityComparer.Instance);
 public static IReadOnlyList<Binding> Load()=>Load(ReplayPacks.Pitt);
 public static IReadOnlyList<Binding> Load(MapPack map)
 {
  var layer=map.Layer("normals")??throw new InvalidDataException("This map has no recovered normal bindings.");var manifest=layer.Path;var folder=layer.Folder;var allowed=MaterialsFor(map);string Safe(string file)=>SourceNormalBindings.Safe(folder,file);
  if(ProjectSession.Hash(manifest)!=layer.Sha256)throw new InvalidDataException("Source normal binding manifest changed.");
  using var json=JsonDocument.Parse(File.ReadAllText(manifest));var root=json.RootElement;
  if(root.GetProperty("SceneSha256").GetString()!=map.SceneSha256)throw new InvalidDataException("Source normal bindings target a different scene.");
  var result=new List<Binding>();var decoded=new Dictionary<string,Binding>(StringComparer.Ordinal);
  foreach(var item in root.GetProperty("Bindings").EnumerateArray())
  {
   var name=item.GetProperty("Material").GetString()!;var normal=item.GetProperty("Normal").GetString()!;
   if(!allowed.Contains(name)||result.Any(x=>x.Material==name))throw new InvalidDataException($"Unexpected source normal binding {name}.");
   var materialPath=Safe(item.GetProperty("MaterialFile").GetString()!);
   if(ProjectSession.Hash(materialPath)!=item.GetProperty("MaterialSha256").GetString())throw new InvalidDataException($"Recovered material parameters changed: {name}.");
   using(var mi=JsonDocument.Parse(File.ReadAllText(materialPath)))
   {
    var parameters=mi.RootElement.GetProperty("Parameters");
    if(mi.RootElement.GetProperty("Textures").GetProperty("Normal").GetString()!=normal||parameters.GetProperty("BlendMode").GetInt32()!=0||
       parameters.GetProperty("Scalars").GetProperty("NMINT A").GetDouble()!=1||!parameters.GetProperty("HasTopNormals").GetBoolean()||
       parameters.TryGetProperty("IsTranslucent",out var translucent)&&translucent.GetBoolean()||
       parameters.GetProperty("Properties").GetProperty("BasePropertyOverrides").GetProperty("ShadingModel").GetString()!="EMaterialShadingModel::MSM_AresEnvironment")
     throw new InvalidDataException($"Recovered normal material binding no longer meets the WallPanelA rule: {name}.");
   }
   var file=item.GetProperty("NormalFile").GetString()!;var hash=item.GetProperty("NormalSha256").GetString()!;
   if(!decoded.TryGetValue(file,out var texture))
   {
    var path=Safe(file);if(ProjectSession.Hash(path)!=hash)throw new InvalidDataException($"Recovered normal texture changed: {file}.");
    using var stream=File.OpenRead(path);
    var frame=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
    if(frame.PixelWidth is <16 or >2048||frame.PixelHeight is <16 or >2048)throw new InvalidDataException($"Recovered normal texture size refused: {file}.");
    BitmapSource bitmap=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);
    var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
    texture=new(name,file,hash,bitmap.PixelWidth,bitmap.PixelHeight,pixels);decoded.Add(file,texture);
   }
   else if(texture.NormalSha256!=hash)throw new InvalidDataException($"Conflicting hashes for shared normal texture {file}.");
   result.Add(texture with{Material=name});
  }
  if(result.Count!=layer.Count(result.Count))throw new InvalidDataException("Source normal binding manifest is incomplete.");
  foreach(var binding in LoadSupplement(map)){if(result.Any(x=>x.Material==binding.Material))throw new InvalidDataException("Supplemental normals cannot replace an existing binding.");result.Add(binding);}
  if(result.Count!=allowed.Count)throw new InvalidDataException("Source normal binding manifest is incomplete.");
  return result;
 }
 // Streams base and supplemental normal PNGs one decoded texture at a time so large map packs never retain all BGRA
 // arrays in RAM before GPU upload. Shared NormalFile aliases pass an empty Bgra array after hash verification.
 internal static void VisitDecoded(MapPack map,Action<Binding> onBinding)
 {
  var layer=map.Layer("normals")??throw new InvalidDataException("This map has no recovered normal bindings.");var manifest=layer.Path;var folder=layer.Folder;var allowed=MaterialsFor(map);string Safe(string file)=>SourceNormalBindings.Safe(folder,file);
  if(ProjectSession.Hash(manifest)!=layer.Sha256)throw new InvalidDataException("Source normal binding manifest changed.");
  using var json=JsonDocument.Parse(File.ReadAllText(manifest));var root=json.RootElement;
  if(root.GetProperty("SceneSha256").GetString()!=map.SceneSha256)throw new InvalidDataException("Source normal bindings target a different scene.");
  var seenMaterials=new HashSet<string>(StringComparer.Ordinal);var seenFiles=new Dictionary<string,(string Sha256,int Width,int Height)>(StringComparer.Ordinal);
  foreach(var item in root.GetProperty("Bindings").EnumerateArray())
  {
   var name=item.GetProperty("Material").GetString()!;var normal=item.GetProperty("Normal").GetString()!;
   if(!allowed.Contains(name)||!seenMaterials.Add(name))throw new InvalidDataException($"Unexpected source normal binding {name}.");
   var materialPath=Safe(item.GetProperty("MaterialFile").GetString()!);
   if(ProjectSession.Hash(materialPath)!=item.GetProperty("MaterialSha256").GetString())throw new InvalidDataException($"Recovered material parameters changed: {name}.");
   using(var mi=JsonDocument.Parse(File.ReadAllText(materialPath)))
   {
    var parameters=mi.RootElement.GetProperty("Parameters");
    if(mi.RootElement.GetProperty("Textures").GetProperty("Normal").GetString()!=normal||parameters.GetProperty("BlendMode").GetInt32()!=0||
       parameters.GetProperty("Scalars").GetProperty("NMINT A").GetDouble()!=1||!parameters.GetProperty("HasTopNormals").GetBoolean()||
       parameters.TryGetProperty("IsTranslucent",out var translucent)&&translucent.GetBoolean()||
       parameters.GetProperty("Properties").GetProperty("BasePropertyOverrides").GetProperty("ShadingModel").GetString()!="EMaterialShadingModel::MSM_AresEnvironment")
     throw new InvalidDataException($"Recovered normal material binding no longer meets the WallPanelA rule: {name}.");
   }
   var file=item.GetProperty("NormalFile").GetString()!;var hash=item.GetProperty("NormalSha256").GetString()!;
   if(!seenFiles.TryGetValue(file,out var info))
   {
    var path=Safe(file);if(ProjectSession.Hash(path)!=hash)throw new InvalidDataException($"Recovered normal texture changed: {file}.");
    using var stream=File.OpenRead(path);
    var frame=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
    if(frame.PixelWidth is <16 or >2048||frame.PixelHeight is <16 or >2048)throw new InvalidDataException($"Recovered normal texture size refused: {file}.");
    BitmapSource bitmap=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);
    var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
    info=(hash,bitmap.PixelWidth,bitmap.PixelHeight);seenFiles.Add(file,info);
    onBinding(new(name,file,hash,info.Width,info.Height,pixels));
   }
   else
   {
    if(info.Sha256!=hash)throw new InvalidDataException($"Conflicting hashes for shared normal texture {file}.");
    onBinding(new(name,file,hash,info.Width,info.Height,[]));
   }
  }
  if(seenMaterials.Count!=layer.Count(seenMaterials.Count))throw new InvalidDataException("Source normal binding manifest is incomplete.");
  var supplementEntries=SupplementEntries(map);
  if(supplementEntries.Length>0)
  {
   var suppFolder=map.Layer("normals_supplement")!.Folder;var seenSuppFiles=new Dictionary<string,(string Sha256,int Width,int Height)>(StringComparer.Ordinal);
   string PinSupp(JsonElement item,string fileKey,string hashKey,int limit)
   {
    var f=item.GetProperty(fileKey).GetString()!;var path=SourceNormalBindings.Safe(suppFolder,f);var h=item.GetProperty(hashKey).GetString();
    if(h is not {Length:64}||new FileInfo(path).Length>limit||ProjectSession.Hash(path)!=h)throw new InvalidDataException("Supplemental normal dependency changed: "+f);return path;
   }
   foreach(var item in supplementEntries)
   {
    var name=item.GetProperty("Material").GetString()!;var normal=item.GetProperty("Normal").GetString()!;
    if(!seenMaterials.Add(name))throw new InvalidDataException("Supplemental normals cannot replace an existing binding.");
    using var material=JsonDocument.Parse(File.ReadAllText(PinSupp(item,"MaterialFile","MaterialSha256",1<<20)));var mi=material.RootElement;var parameters=mi.GetProperty("Parameters");
    var chain=new List<JsonElement>();foreach(var raw in item.GetProperty("IntensityChain").EnumerateArray())
    {using var doc=JsonDocument.Parse(File.ReadAllText(PinSupp(raw,"File","Sha256",4<<20)));chain.Add(doc.RootElement.Clone());if(chain.Count>16)throw new InvalidDataException("Normal inheritance chain is too long.");}
    if(chain.Count<2||chain[0].GetProperty("Name").GetString()!=name||mi.GetProperty("Textures").GetProperty("Normal").GetString()!=normal||parameters.GetProperty("BlendMode").GetInt32()!=0||
       NativeNormalIntensity.Resolve(mi,chain)!=1||!parameters.GetProperty("HasTopNormals").GetBoolean()||parameters.TryGetProperty("IsTranslucent",out var translucent)&&translucent.GetBoolean()||
       parameters.GetProperty("Properties").GetProperty("BasePropertyOverrides").GetProperty("ShadingModel").GetString()!="EMaterialShadingModel::MSM_AresEnvironment")throw new InvalidDataException("Supplemental normal no longer meets the native opaque material rule: "+name);
    var file=item.GetProperty("NormalFile").GetString()!;var hash=item.GetProperty("NormalSha256").GetString()!;
    if(!seenSuppFiles.TryGetValue(file,out var info))
    {
     using var stream=File.OpenRead(PinSupp(item,"NormalFile","NormalSha256",32<<20));var frame=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
     if(frame.PixelWidth is <16 or >2048||frame.PixelHeight is <16 or >2048)throw new InvalidDataException("Supplemental normal texture size refused: "+file);
     BitmapSource bitmap=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
     info=(hash,bitmap.PixelWidth,bitmap.PixelHeight);seenSuppFiles.Add(file,info);
     onBinding(new(name,file,hash,info.Width,info.Height,pixels));
    }
    else
    {
     if(info.Sha256!=hash)throw new InvalidDataException("Conflicting supplemental normal hashes.");
     onBinding(new(name,file,hash,info.Width,info.Height,[]));
    }
   }
  }
  if(seenMaterials.Count!=allowed.Count)throw new InvalidDataException("Source normal binding manifest is incomplete.");
 }
 static string Safe(string folder,string file)
 {
  if(file.Length==0||Path.IsPathRooted(file)||file!=Path.GetFileName(file))throw new InvalidDataException($"Source normal file name refused: {file}.");
  return Path.Combine(folder,file);
 }
}
