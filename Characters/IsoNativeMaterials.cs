using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Recovered native source textures and parameters. Wall1 is the opaque background only;
// translucent/state-driven Wall2/Wall3 are not baked into its depth-writing surface.
// Stripped cooked expression graphs, refraction and animation/random state remain unavailable.
internal static class IsoNativeMaterials
{
 internal const string ManifestSha256="9b912eba05980e703b4027e26ddf71b5c9bcdc43a6a1b7197653b3c398a319bb";
 internal sealed record Binding(Vector3 Emission,bool Textured,string Role,float Opacity=1,bool Translucent=false);
 static readonly ConditionalWeakTable<Material,Binding> bindings=new();
 sealed record Assets(Material Wall,Material Floor,Material Water,string FloorSourceName,string WaterSourceName);
 static readonly object gate=new();static string? loadedDirectory;static Assets? assets;
 internal static bool TryGet(Material material,out Binding? binding)=>bindings.TryGetValue(material,out binding);
 // The same light for a material read from the effects prepared on this PC (NativeVfxIsoWorld.cs).
 internal static Material Bind(Material material,Binding binding){bindings.AddOrUpdate(material,binding);return material;}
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
   var names=root.GetProperty("native_material_bindings");assets=new(Background(),Texture("floor"),waterMaterial,names.GetProperty("floor").GetString()!,names.GetProperty("water").GetString()!);loadedDirectory=full;return assets;
   Material Background()
   {
    string Source(string name)=>Pin(full,root.GetProperty("sources").EnumerateArray().Single(x=>x.GetProperty("file").GetString()=="iso-materials/source/"+name));
    using var instance=JsonDocument.Parse(File.ReadAllBytes(Source("SEQ_X_Wall_Background_MI.properties.json")));
    using var parent=JsonDocument.Parse(File.ReadAllBytes(Source("SEQ_C_Wall_Background_MAT.properties.json")));
    Vector3 Colour(string name){var v=instance.RootElement.GetProperty("Properties").GetProperty("VectorParameterValues").EnumerateArray().Single(x=>x.GetProperty("ParameterInfo").GetProperty("Name").GetString()==name).GetProperty("ParameterValue");return new(v.GetProperty("R").GetSingle(),v.GetProperty("G").GetSingle(),v.GetProperty("B").GetSingle());}
    var cached=parent.RootElement.GetProperty("CachedExpressionData");var parameterNames=cached.GetProperty("RuntimeEntries").GetProperty("ParameterInfoSet").EnumerateArray().Select(x=>x.GetProperty("Name").GetString()).ToArray();
    var background=cached.GetProperty("ScalarValues")[Array.IndexOf(parameterNames,"Background Emissive")].GetSingle();Need(background is >0 and <=1,"native background emission");
    var dark=Colour("Dark Color");var bright=Colour("Bright Color");using var file=File.OpenRead(Source("SEQ_Wall_Background_Patterns_T.png"));
    var source=new FormatConvertedBitmap(BitmapDecoder.Create(file,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0],PixelFormats.Bgra32,null,0);
    var input=new byte[source.PixelWidth*source.PixelHeight*4];source.CopyPixels(input,source.PixelWidth*4,0);const int size=1024;var pixels=new byte[size*size*4];
    static byte Encode(float linear){var c=Math.Clamp(linear,0,1);return (byte)Math.Round((c<=.0031308?12.92*c:1.055*Math.Pow(c,1/2.4)-.055)*255);}
    for(var y=0;y<size;y++)for(var x=0;x<size;x++)
    {
     // This background source packs its continuous relief artwork in G (245 levels); B is uniformly zero.
     // It is an interpolation mask, not emissive RGB. Keep its source pattern and native twofold tiling.
     // That mask-to-colour binding is inferred; unknown Wall2/Wall3 LUTs, contact highlights and border emission are omitted.
     var sx=x*2*source.PixelWidth/size%source.PixelWidth;var sy=y*2*source.PixelHeight/size%source.PixelHeight;var mask=input[(sy*source.PixelWidth+sx)*4+1]/255f;
     var colour=Vector3.Lerp(dark,bright,mask)*background;var i=(y*size+x)*4;pixels[i]=Encode(colour.Z);pixels[i+1]=Encode(colour.Y);pixels[i+2]=Encode(colour.X);pixels[i+3]=255;
    }
    var bitmap=BitmapSource.Create(size,size,96,96,PixelFormats.Bgra32,null,pixels,size*4);bitmap.Freeze();var brush=new ImageBrush(bitmap);brush.Freeze();var result=new EmissiveMaterial(brush);result.Freeze();
    bindings.Add(result,new(Vector3.One,true,"wall"));return result;
   }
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
