using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

static partial class SourceNormalBindings
{
 // Optional and additive. An undeclared supplement never changes an existing map's bindings.
 // The original child MI, every raw parent export and every PNG remain independently hash-pinned.
 static JsonElement[] SupplementEntries(MapPack map)
 {
  var layer=map.Layer("normals_supplement");if(layer is null)return [];
  if(map.BuiltIn||new FileInfo(layer.Path).Length>4*1024*1024||ProjectSession.Hash(layer.Path)!=layer.Sha256)throw new InvalidDataException("Supplemental normal manifest changed.");
  using var json=JsonDocument.Parse(File.ReadAllText(layer.Path));var root=json.RootElement;
  if(root.GetProperty("Schema").GetString()!="mvm-native-normal-supplement-1"||root.GetProperty("SceneSha256").GetString()!=map.SceneSha256)throw new InvalidDataException("Supplemental normals target a different scene.");
  var entries=root.GetProperty("Bindings").EnumerateArray().Select(x=>x.Clone()).ToArray();
  if(entries.Length is <1 or >512||entries.Length!=layer.Count(-1)||entries.Select(x=>x.GetProperty("Material").GetString()).Distinct(StringComparer.Ordinal).Count()!=entries.Length)throw new InvalidDataException("Supplemental normal manifest is incomplete.");return entries;
 }
 static IReadOnlyList<Binding> LoadSupplement(MapPack map)
 {
  var entries=SupplementEntries(map);if(entries.Length==0)return [];var folder=map.Layer("normals_supplement")!.Folder;var result=new List<Binding>();var decoded=new Dictionary<string,Binding>(StringComparer.Ordinal);
  string Pin(JsonElement item,string fileKey,string hashKey,int limit)
  {
   var file=item.GetProperty(fileKey).GetString()!;var path=Safe(folder,file);var hash=item.GetProperty(hashKey).GetString();
   if(hash is not {Length:64}||new FileInfo(path).Length>limit||ProjectSession.Hash(path)!=hash)throw new InvalidDataException("Supplemental normal dependency changed: "+file);return path;
  }
  foreach(var item in entries)
  {
   var name=item.GetProperty("Material").GetString()!;var normal=item.GetProperty("Normal").GetString()!;
   using var material=JsonDocument.Parse(File.ReadAllText(Pin(item,"MaterialFile","MaterialSha256",1<<20)));var mi=material.RootElement;var parameters=mi.GetProperty("Parameters");
   var chain=new List<JsonElement>();foreach(var raw in item.GetProperty("IntensityChain").EnumerateArray())
   {using var doc=JsonDocument.Parse(File.ReadAllText(Pin(raw,"File","Sha256",4<<20)));chain.Add(doc.RootElement.Clone());if(chain.Count>16)throw new InvalidDataException("Normal inheritance chain is too long.");}
   if(chain.Count<2||chain[0].GetProperty("Name").GetString()!=name||mi.GetProperty("Textures").GetProperty("Normal").GetString()!=normal||parameters.GetProperty("BlendMode").GetInt32()!=0||
      NativeNormalIntensity.Resolve(mi,chain)!=1||!parameters.GetProperty("HasTopNormals").GetBoolean()||parameters.TryGetProperty("IsTranslucent",out var translucent)&&translucent.GetBoolean()||
      parameters.GetProperty("Properties").GetProperty("BasePropertyOverrides").GetProperty("ShadingModel").GetString()!="EMaterialShadingModel::MSM_AresEnvironment")throw new InvalidDataException("Supplemental normal no longer meets the native opaque material rule: "+name);
   var file=item.GetProperty("NormalFile").GetString()!;var hash=item.GetProperty("NormalSha256").GetString()!;
   if(!decoded.TryGetValue(file,out var texture))
   {
    using var stream=File.OpenRead(Pin(item,"NormalFile","NormalSha256",32<<20));var frame=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
    if(frame.PixelWidth is <16 or >2048||frame.PixelHeight is <16 or >2048)throw new InvalidDataException("Supplemental normal texture size refused: "+file);
    BitmapSource bitmap=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
    texture=new(name,file,hash,bitmap.PixelWidth,bitmap.PixelHeight,pixels);decoded.Add(file,texture);
   }
   else if(texture.NormalSha256!=hash)throw new InvalidDataException("Conflicting supplemental normal hashes.");result.Add(texture with{Material=name});
  }
  return result;
 }
}
