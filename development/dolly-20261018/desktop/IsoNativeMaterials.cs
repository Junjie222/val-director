using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Recovered native packed textures/LUTs and HDR parameters, translated offline.
// This is a settled-phase shader reconstruction; stripped cooked expression graphs,
// native refraction, animation/random state and exact depth contact are unavailable.
internal static class IsoNativeMaterials
{
 internal const string ManifestSha256="9b912eba05980e703b4027e26ddf71b5c9bcdc43a6a1b7197653b3c398a319bb";
 internal sealed record Binding(Vector3 Emission,bool Textured,string Role,float Opacity=1,bool Translucent=false);
 static readonly ConditionalWeakTable<Material,Binding> bindings=new();
 sealed record Assets(Material Wall,Material Floor,Material Water,string FloorSourceName,string WaterSourceName);
 static readonly object gate=new();static string? loadedDirectory;static Assets? assets;
 internal static bool TryGet(Material material,out Binding? binding)=>bindings.TryGetValue(material,out binding);
 static void Need(bool ok,string message){if(!ok)throw new InvalidDataException("Iso native materials: "+message);}
 static string Pin(string directory,JsonElement descriptor)
 {
  var file=descriptor.GetProperty("file").GetString()!;var prefix=Path.GetFullPath(directory)+Path.DirectorySeparatorChar;
  var path=Path.GetFullPath(Path.Combine(directory,file));Need(!Path.IsPathRooted(file)&&path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase),"resource escaped directory");
  Need(File.Exists(path)&&Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()==descriptor.GetProperty("sha256").GetString(),"resource changed: "+file);return path;
 }
 static Assets Load(string directory)
 {
  lock(gate)
  {
   var full=Path.GetFullPath(directory);if(assets is not null&&loadedDirectory==full)return assets;
   var bytes=File.ReadAllBytes(Path.Combine(full,"iso-materials-manifest.json"));Need(bytes.Length<1<<20&&Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()==ManifestSha256,"manifest changed");
   using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;Need(root.GetProperty("schema").GetString()=="mvm-iso-native-materials-1"&&root.GetProperty("source_ability_data_sha256").GetString()==AbilityData.DataSha256,"source identity");
   foreach(var source in root.GetProperty("sources").EnumerateArray())Pin(full,source);
   Material Texture(string role)
   {
    var descriptor=root.GetProperty(role);var path=Pin(full,descriptor);using var stream=File.OpenRead(path);
    var bitmap=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
    Need(bitmap.PixelWidth==descriptor.GetProperty("width").GetInt32()&&bitmap.PixelHeight==descriptor.GetProperty("height").GetInt32(),"texture dimensions");
    var brush=new ImageBrush(bitmap);brush.Freeze();var material=new EmissiveMaterial(brush);material.Freeze();
    var scale=descriptor.GetProperty("linear_scale").GetSingle();Need(float.IsFinite(scale)&&scale>0&&scale<=65,"HDR encoding scale");
    bindings.Add(material,new(new(scale),true,role));return material;
   }
   var water=root.GetProperty("water");var values=water.GetProperty("emission_linear").EnumerateArray().Select(x=>x.GetSingle()).ToArray();Need(values.Length==3&&values.All(float.IsFinite),"water source linear colour");
   var opacity=water.GetProperty("opacity").GetSingle();Need(opacity==.5f&&water.GetProperty("native_blend").GetString()=="BLEND_TranslucentGreyTransmittance","native water coverage");
   var waterMaterial=new EmissiveMaterial(Brushes.White);waterMaterial.Freeze();bindings.Add(waterMaterial,new(new(values[0],values[1],values[2]),true,"water",opacity,true));
   var names=root.GetProperty("native_material_bindings");assets=new(Texture("wall"),Texture("floor"),waterMaterial,names.GetProperty("floor").GetString()!,names.GetProperty("water").GetString()!);loadedDirectory=full;return assets;
  }
 }
 internal static Material Cover(string directory)=>Load(directory).Wall;
 internal static RecordedPlayers.Part ApplyRealmPart(string directory,RecordedPlayers.Part part,string sourceName)
 {
  var native=Load(directory);if(Environment.GetEnvironmentVariable("MVM_ISO_NATIVE_MATERIALS_OFF")=="1")return part;
  if(sourceName==native.FloorSourceName)return part with{Material=native.Floor,Blend=false,OpaqueAlpha=true};
  // Actual source WaterSurface is 13.16cm above FlowerFloor. Its native .5
  // translucent coverage must expose the pattern below instead of occluding it.
  if(sourceName==native.WaterSourceName)return part with{Material=native.Water,Blend=true,OpaqueAlpha=false};
   // The retained static realm materials were already native unlit colour subsets.
   // Interpret their sRGB brushes as linear emission so both renderers use the same
   // tone pipeline instead of the raster-only direct display-colour shortcut.
   if(part.Material is EmissiveMaterial{Brush:SolidColorBrush brush}&& !bindings.TryGetValue(part.Material,out _))
    bindings.Add(part.Material,new(new(brush.Color.ScR,brush.Color.ScG,brush.Color.ScB),false,"realm static native colour subset"));
  return part;
 }
}
