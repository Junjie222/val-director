using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

internal static class SourceMeleeMaterials
{
 internal sealed record Surface(DiffuseMaterial Diffuse, Vector3 Tint, Vector3 Emission, float Opacity, bool Blend, float MaskClip, BitmapSource? EmissionMask);
 static readonly ConditionalWeakTable<Material, Surface> surfaces = new();
 static readonly ConditionalWeakTable<BitmapSource, BitmapSource> opaqueImages = new();
 internal static bool TryGet(Material material, out Surface? surface) => surfaces.TryGetValue(material, out surface);

 static float[]? Factor(JsonElement material, string field, int count)
 {
  if (!material.TryGetProperty(field, out var values) || values.ValueKind != JsonValueKind.Array || values.GetArrayLength() != count) return null;
  var result = new float[count];
  for (var i = 0; i < count; i++)
   if (values[i].ValueKind != JsonValueKind.Number || !values[i].TryGetSingle(out result[i]) ||
       !float.IsFinite(result[i]) || result[i] < 0 || result[i] > (i == 3 ? 1f : 65504f)) return null;
  return result;
 }
 static float OriginalAlpha(JsonElement gltf)=>gltf.ValueKind==JsonValueKind.Object&&gltf.TryGetProperty("pbrMetallicRoughness",out var pbr)
  &&pbr.ValueKind==JsonValueKind.Object&&Factor(pbr,"baseColorFactor",4) is {} rgba?rgba[3]:1;
 static float[]? BaseColor(JsonElement descriptor)
 {
  if(Factor(descriptor,"base_color_factor",4) is {} color)return color;
  if(descriptor.TryGetProperty("native_parameters",out var p)&&p.ValueKind==JsonValueKind.Object&&
     p.TryGetProperty("IsTranslucent",out var translucent)&&translucent.ValueKind==JsonValueKind.True&&
     p.TryGetProperty("Scalars",out var scalars)&&scalars.ValueKind==JsonValueKind.Object&&scalars.TryGetProperty("Opacity",out var opacity)&&
     opacity.ValueKind==JsonValueKind.Number&&opacity.TryGetSingle(out var alpha)&&float.IsFinite(alpha)&&alpha is >=0 and <=1)return [1,1,1,alpha];
  return null;
 }
 internal static bool Hidden(JsonElement descriptor,JsonElement gltf)=>(BaseColor(descriptor)?[3]??1)*OriginalAlpha(gltf)==0;

 static BitmapSource Opaque(BitmapSource source)
 {
  var format = source.Format;
  if (format == PixelFormats.Bgr24 || format == PixelFormats.Rgb24 || format == PixelFormats.Bgr32 || format == PixelFormats.Gray8) return source;
  return opaqueImages.GetValue(source, image =>
  {
   BitmapSource straight = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
   var stride = checked(straight.PixelWidth * 4);
   var pixels = new byte[checked(stride * straight.PixelHeight)];
   straight.CopyPixels(pixels, stride, 0);
   for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
   var result = BitmapSource.Create(straight.PixelWidth, straight.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
   result.Freeze();
   return result;
  });
 }

 static readonly byte[] linearMaskToSrgb = Enumerable.Range(0,256).Select(i =>
 {
  var linear=i/255d;
  return (byte)Math.Round(255*(linear<=.0031308?linear*12.92:1.055*Math.Pow(linear,1/2.4)-.055));
 }).ToArray();
 internal static BitmapSource PrepareMask(BitmapSource source,string channel)
 {
  // WPF and glTF expect sRGB emission textures. Pack the explicitly routed linear
  // coverage into that representation once. Both GPU paths decode it before use.
  var lane=channel switch{"r"=>2,"g"=>1,"b"=>0,"a"=>3,"rgb"=>-1,_=>throw new InvalidDataException("Unknown local melee emission channel.")};
  BitmapSource straight=source.Format==PixelFormats.Bgra32?source:new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
  var stride=checked(straight.PixelWidth*4);
  var pixels=new byte[checked(stride*straight.PixelHeight)];
  straight.CopyPixels(pixels,stride,0);
  for(int i=0;i<pixels.Length;i+=4)
  {
   if(lane>=0)pixels[i]=pixels[i+1]=pixels[i+2]=linearMaskToSrgb[pixels[i+lane]];
   else for(int c=0;c<3;c++)pixels[i+c]=linearMaskToSrgb[pixels[i+c]];
   pixels[i+3]=255;
  }
  var result=BitmapSource.Create(straight.PixelWidth,straight.PixelHeight,96,96,PixelFormats.Bgra32,null,pixels,stride);
  result.Freeze();
  return result;
 }

 internal static Material? Create(JsonElement descriptor, JsonElement gltfMaterial, BitmapSource? texture, BitmapSource? emissionMask=null)
 {
  var baseColor = BaseColor(descriptor);
  var emission = Factor(descriptor, "emissive_factor", 3);
  if(emissionMask is null && (descriptor.TryGetProperty("emissive_texture",out _) || descriptor.TryGetProperty("emissive_mask",out _) ||
      (descriptor.TryGetProperty("textures",out var textures)&&textures.ValueKind==JsonValueKind.Object&&textures.EnumerateObject().Any(t=>
       t.Name.Contains("AEM",StringComparison.OrdinalIgnoreCase)||t.Name.Contains("Emissive",StringComparison.OrdinalIgnoreCase)))))emission=null;
  if (texture is null && baseColor is null && emission is null) return null;
  var tint = baseColor is null ? Vector3.One : new Vector3(baseColor[0], baseColor[1], baseColor[2]);
  var glow = emission is null ? Vector3.Zero : new Vector3(emission[0], emission[1], emission[2]);
  float opacity = (baseColor?[3] ?? 1)*OriginalAlpha(gltfMaterial);
  var mode = "OPAQUE";
  var maskClip = 0f;
  if (gltfMaterial.ValueKind == JsonValueKind.Object)
  {
   if (gltfMaterial.TryGetProperty("alphaMode", out var alphaMode)) mode = alphaMode.GetString()??"OPAQUE";
   if (mode == "MASK") maskClip = gltfMaterial.TryGetProperty("alphaCutoff", out var cutoff) && cutoff.TryGetSingle(out var n) && float.IsFinite(n) ? Math.Clamp(n, 0, 1) : .5f;
  }
  var authoredMask=false;
  if(descriptor.TryGetProperty("alpha_mode",out var authoredMode)&&authoredMode.ValueKind==JsonValueKind.String)
  {
   if(authoredMode.GetString()=="blend"){mode="BLEND";maskClip=0;}
   else if(authoredMode.GetString()=="mask"&&descriptor.TryGetProperty("alpha_cutoff",out var cutoff)&&
    cutoff.ValueKind==JsonValueKind.Number&&cutoff.TryGetSingle(out var n)&&float.IsFinite(n)&&n is >=0 and <=1)
    {mode="MASK";maskClip=n;authoredMask=true;}
  }
  var blend = !authoredMask && (mode == "BLEND" || opacity < 1);
  Brush brush = texture is null ? Brushes.White : new ImageBrush(!blend && maskClip==0 ? Opaque(texture) : texture)
   { TileMode = TileMode.Tile, Viewport = new Rect(0,0,1,1), ViewportUnits = BrushMappingMode.Absolute };
  brush.Freeze();
  var diffuse = new DiffuseMaterial(brush) { Color = Color.FromScRgb(opacity, tint.X, tint.Y, tint.Z) };
  diffuse.Freeze();
  Material result = diffuse;
  if (glow != Vector3.Zero)
  {
   var group = new MaterialGroup();
   group.Children.Add(diffuse);
   Brush emissionBrush=emissionMask is null?Brushes.White:new ImageBrush(emissionMask)
    {TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.Absolute};
   group.Children.Add(new EmissiveMaterial(emissionBrush){Color=Color.FromScRgb(opacity,glow.X,glow.Y,glow.Z)});
   group.Freeze();
   result = group;
  }
  surfaces.Add(result, new Surface(diffuse, tint, glow, opacity, blend, maskClip, glow!=Vector3.Zero?emissionMask:null));
  return result;
 }
}

// Local source descriptors retain native texture roles and HDR linear parameters.
// A ramp, rayplane, HDRI, LUT, mask or animation curve is never treated as albedo.
// This is a bounded static material interpretation; proprietary graph evaluation is not reproduced.
internal static class NativeCosmeticMaterials
{
 internal sealed record Binding(string Name,string? BaseColourFile,string? NormalFile,string? SpecularMasksFile,string? EmissiveMaskFile,
  int BlendMode,float Clip,bool Unlit,Vector3 TintLinear,Vector3 EmissionLinear,float Opacity,string SpecularPacking,string Evidence,JsonElement Descriptor)
 {internal Vector3? ConstantBaseColourLinear{get;init;}}
 internal sealed record UnsupportedMaterial(string Name,string Reason);
 static readonly ConditionalWeakTable<Material,Binding> bindings=new();
 static readonly Dictionary<string,Material> materialCache=new(StringComparer.Ordinal);
 static readonly ConcurrentDictionary<string,UnsupportedMaterial> unsupported=new(StringComparer.Ordinal);
 internal static IReadOnlyList<UnsupportedMaterial> Unsupported=>unsupported.Values.OrderBy(x=>x.Name,StringComparer.Ordinal).ToArray();
 internal static bool TryGet(Material material,out Binding? binding)=>bindings.TryGetValue(material,out binding);
 static string Name(JsonElement m)=>m.TryGetProperty("name",out var n)?n.GetString()??"Unnamed native material":"Unnamed native material";
 static bool Has(JsonElement e,string key,out JsonElement value){value=default;return e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out value);}
 static JsonElement Child(JsonElement e,string key)=>Has(e,key,out var v)?v:default;
 static float Number(JsonElement e,string key,float fallback)=>Has(e,key,out var v)&&v.ValueKind==JsonValueKind.Number&&v.TryGetSingle(out var f)&&float.IsFinite(f)?f:fallback;
 static bool Flag(JsonElement e,string key)=>Has(e,key,out var v)&&v.ValueKind==JsonValueKind.True;
 static Vector3? Colour(JsonElement colours,params string[] keys)
 {
  foreach(var key in keys)if(Has(colours,key,out var c)&&Has(c,"R",out _)&&Has(c,"G",out _)&&Has(c,"B",out _))
  {var v=new Vector3(Number(c,"R",float.NaN),Number(c,"G",float.NaN),Number(c,"B",float.NaN));if(float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z))return v;}
  return null;
 }
 static bool TextureDescriptor(JsonElement value)=>value.ValueKind==JsonValueKind.Object&&Has(value,"file",out _)&&Has(value,"sha256",out _);
 static bool SameTexture(JsonElement a,JsonElement b)=>TextureDescriptor(a)&&TextureDescriptor(b)&&
  (a.GetProperty("sha256").GetString()==b.GetProperty("sha256").GetString()||a.GetProperty("file").GetString()==b.GetProperty("file").GetString());
 static bool ProceduralRole(string role)=>role.Equals("Water_Custom_Tex",StringComparison.OrdinalIgnoreCase)||
  role.Contains("ramp",StringComparison.OrdinalIgnoreCase)||role.Contains("gradient",StringComparison.OrdinalIgnoreCase)||
  role.Contains("lut",StringComparison.OrdinalIgnoreCase)||role.Contains("rayplane",StringComparison.OrdinalIgnoreCase);
 // PM_Diffuse is an exporter convenience alias, not a native graph output. In particular,
 // Ninja's liquid MI aliases its 128x4 Wave_Ramp_Color LUT to PM_Diffuse/base_color.
 // Explicit native colour roles win; otherwise never promote a procedural role to albedo.
 static JsonElement? BaseColourDescriptor(JsonElement m)
 {
  var textures=Child(m,"textures");
  foreach(var role in new[]{"Albedo","Diffuse","BaseColor","Base Color"})
   if(Has(textures,role,out var explicitColour)&&TextureDescriptor(explicitColour))return explicitColour;
  foreach(var role in new[]{"base_color","PM_Diffuse"})
  {
   if(!Has(m,role,out var candidate)&&!Has(textures,role,out candidate))continue;
   if(!TextureDescriptor(candidate))continue;
   var procedural=textures.ValueKind==JsonValueKind.Object&&textures.EnumerateObject().Any(x=>ProceduralRole(x.Name)&&SameTexture(candidate,x.Value));
   if(!procedural)return candidate;
  }
  return null;
 }
 static string? PinDescriptor(JsonElement descriptor,string directory)
 {
  if(!TextureDescriptor(descriptor))return null;
  var relative=descriptor.GetProperty("file").GetString();if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative))throw new InvalidDataException("Native material texture path is invalid.");
  var prefix=Path.GetFullPath(directory)+Path.DirectorySeparatorChar;var full=Path.GetFullPath(Path.Combine(directory,relative));
  if(!full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||ProjectSession.Hash(full)!=descriptor.GetProperty("sha256").GetString())throw new InvalidDataException("Native material texture changed: "+relative);
  return full;
 }
 static string? Pin(JsonElement m,string directory,params string[] keys)
 {
  foreach(var key in keys)
  {
   JsonElement descriptor;
   if(!Has(m,key,out descriptor)&&!Has(Child(m,"textures"),key,out descriptor))continue;
   if(!TextureDescriptor(descriptor))continue;return PinDescriptor(descriptor,directory);
  }
  return null;
 }
 static Binding Describe(JsonElement m,string directory)
 {
  var p=Child(m,"native_parameters");var colours=Child(p,"Colors");var scalars=Child(p,"Scalars");var properties=Child(Child(p,"Properties"),"BasePropertyOverrides");
  var blend=(int)Number(p,"BlendMode",0);var clip=Number(properties,"OpacityMaskClipValue",.3333f);
  var shading=Has(properties,"ShadingModel",out var sm)?sm.GetString():null;var unlit=shading=="EMaterialShadingModel::MSM_Unlit";
  var tint=Colour(colours,"DiffuseColor","Base Color","BaseColor","Base Color Tint","BaseColor Tint")??Vector3.One;
  var emission=Colour(colours,"Emissive Color","Emissive_Color")??Vector3.Zero;
  var intensity=Number(scalars,"Emissive Intensity",Number(scalars,"Emissive_Intensity",Number(scalars,"Emissive Intensity Light",1)));
  emission*=Math.Max(0,intensity);
  var opacity=Math.Clamp(Number(scalars,"Opacity",Number(scalars,"Glass Opacity Solo",1)),0,1);
  var baseDescriptor=BaseColourDescriptor(m);var baseFile=baseDescriptor is{} colourDescriptor?PinDescriptor(colourDescriptor,directory):null;
  if(baseFile is null&&blend==1)baseFile=Pin(m,directory,"Decal Texture","Sticker");
  var normal=Pin(m,directory,"normal","Normal","PM_Normals");var masks=Pin(m,directory,"mrs","MRS","MRA","PM_SpecularMasks");
  var emissive=Pin(m,directory,"emissive","AEM","PM_Emissive");
  var packing=Has(Child(m,"textures"),"MRS",out _)?"MRS: metallic/roughness/specular; third channel is not AO":Has(Child(m,"textures"),"MRA",out _)?"MRA: source labels only; channel response requires native graph":"Unverified source specular-mask packing";
  return new(Name(m),baseFile,normal,masks,emissive,blend,Math.Clamp(clip,.0001f,.9999f),unlit,tint,emission,opacity,packing,
   "Recovered source texture roles and linear parameters; static base colour/blend only. Native layered, Fresnel, projected, animated and effect graph evaluation remains unsupported.",m.Clone());
 }
 internal static void Observe(Material material,JsonElement descriptor,string directory)
 {
  if(!Has(descriptor,"native_parameters",out _))return;
  lock(bindings){if(!bindings.TryGetValue(material,out _))bindings.Add(material,Describe(descriptor,directory));}
 }
 static float Srgb(float linear)=>linear<=.0031308f?linear*12.92f:1.055f*MathF.Pow(linear,1/2.4f)-.055f;
 static byte Byte(float value)=>(byte)Math.Clamp(MathF.Round(value*255),0,255);
 static Brush Solid(Vector3 linear,float alpha)
 {var brush=new SolidColorBrush(Color.FromArgb(Byte(alpha),Byte(Srgb(Math.Max(0,linear.X))),Byte(Srgb(Math.Max(0,linear.Y))),Byte(Srgb(Math.Max(0,linear.Z)))));brush.Freeze();return brush;}
 static Brush Texture(string path,int blend,float clip)
 {
  using var stream=File.OpenRead(path);var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
  BitmapSource converted=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);
  var pixels=new byte[checked(converted.PixelWidth*converted.PixelHeight*4)];converted.CopyPixels(pixels,converted.PixelWidth*4,0);
  // Preserve straight RGB under data alpha. Never request an RGBA resample.
  for(var i=3;i<pixels.Length;i+=4)if(blend==0)pixels[i]=255;else if(blend==1)pixels[i]=pixels[i]/255f>=clip?(byte)255:(byte)0;
  var image=BitmapSource.Create(converted.PixelWidth,converted.PixelHeight,96,96,PixelFormats.Bgra32,null,pixels,converted.PixelWidth*4);image.Freeze();
  var brush=new ImageBrush(image){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.Absolute};brush.Freeze();return brush;
 }
 internal static Material? Create(JsonElement descriptor,string directory)
 {
  if(!Has(descriptor,"native_parameters",out _))return null;
  var identity=Path.GetFullPath(directory)+"\n"+descriptor.GetRawText();lock(materialCache)if(materialCache.TryGetValue(identity,out var existing))return existing;
  var binding=Describe(descriptor,directory);var p=Child(descriptor,"native_parameters");var colours=Child(p,"Colors");Brush? brush=null;var emissive=false;
  if(binding.BaseColourFile is{} path)brush=Texture(path,binding.BlendMode,binding.Clip);
  else if(binding.BlendMode!=1&&Colour(colours,"DiffuseColor","Base Color","BaseColor")is{} constant)
  {brush=Solid(constant,binding.BlendMode==0?1:binding.Opacity);binding=binding with{ConstantBaseColourLinear=constant,TintLinear=Vector3.One};}
  else if(binding.BlendMode==2&&Colour(colours,"Glass Tint")is{} glass)
  {brush=Solid(glass,binding.Opacity);binding=binding with{ConstantBaseColourLinear=glass,TintLinear=Vector3.One,Evidence=binding.Evidence+" Glass uses its explicit tint and scalar opacity; native view-dependent glass/refraction is unreproduced."};}
  else if(binding.Unlit&&binding.EmissionLinear.LengthSquared()>0&&
   (Child(descriptor,"textures").ValueKind!=JsonValueKind.Object||!Child(descriptor,"textures").EnumerateObject().Any())&&
   !Has(Child(p,"Scalars"),"FresnelPower",out _)&&!Has(Child(p,"Scalars"),"Fresnel Exponent",out _)&&!Has(colours,"Emissive Color 02",out _))
  {brush=Solid(binding.EmissionLinear,binding.BlendMode==0?1:binding.Opacity);emissive=true;}
  if(brush is null)
  {
   unsupported[Name(descriptor)]=new(Name(descriptor),"No verified diffuse texture or uniform base-colour constant. Native ramp/rayplane/LUT/projected/emissive graph requires explicit implementation; material omitted without a substitute.");return null;
  }
  Material material=emissive||binding.Unlit?new EmissiveMaterial(brush):new DiffuseMaterial(brush);material.Freeze();
  lock(bindings)bindings.Add(material,binding);
  lock(materialCache){if(materialCache.TryGetValue(identity,out var existing))return existing;materialCache.Add(identity,material);}return material;
 }
 internal static object VerifyConstantRules()
 {
  var results=new List<object>();
  void Check(string name,bool passed){results.Add(new{Name=name,Passed=passed});if(!passed)throw new InvalidDataException("Native cosmetic material check failed: "+name);}
  Material? Make(string json){using var d=JsonDocument.Parse(json);return Create(d.RootElement,AppContext.BaseDirectory);}
  var constant=Make("""{"name":"verification Base Color","native_parameters":{"BlendMode":0,"Colors":{"Base Color":{"R":0.3,"G":0.4,"B":0.5,"A":0}}}}""");
  Check("Source colour vector A=0 is not surface opacity",constant is DiffuseMaterial{Brush:SolidColorBrush{Color.A:255}});
  Check("Linear constant retained without a second tint",constant is not null&&TryGet(constant,out var c)&&c!.ConstantBaseColourLinear==new Vector3(.3f,.4f,.5f)&&c.TintLinear==Vector3.One);
  var ray=Make("""{"name":"verification projected graph","native_parameters":{"BlendMode":0,"Colors":{"Rayplane Emissive Color":{"R":3,"G":2,"B":1},"RayPlaneDirection":{"R":1,"G":0,"B":0}}},"textures":{"RampTex":{"file":"must-not-be-read.png","sha256":"invalid"}}}""");
  Check("Ramp and control vectors never become albedo",ray is null);
  using(var lut=JsonDocument.Parse("""{"base_color":{"file":"unread-lut.png","sha256":"lut"},"textures":{"PM_Diffuse":{"file":"unread-lut.png","sha256":"lut"},"Wave_Ramp_Color":{"file":"unread-lut.png","sha256":"lut"}}}"""))
   Check("Native LUT alias is rejected before any file read",BaseColourDescriptor(lut.RootElement)is null);
  using(var albedo=JsonDocument.Parse("""{"base_color":{"file":"unread-lut.png","sha256":"lut"},"textures":{"PM_Diffuse":{"file":"unread-lut.png","sha256":"lut"},"Wave_Ramp_Color":{"file":"unread-lut.png","sha256":"lut"},"Albedo":{"file":"unread-real-diffuse.png","sha256":"diffuse"}}}"""))
   Check("Explicit native albedo wins over an exporter LUT alias",BaseColourDescriptor(albedo.RootElement)is{} actual&&actual.GetProperty("file").GetString()=="unread-real-diffuse.png");
  var mask=Make("""{"name":"verification missing opacity mask","native_parameters":{"BlendMode":1,"Colors":{"Base Color":{"R":1,"G":0,"B":0}}}}""");
  Check("Missing masked graph stays explicitly unsupported",mask is null);
  var glass=Make("""{"name":"verification glass","native_parameters":{"BlendMode":2,"Colors":{"Glass Tint":{"R":0.9,"G":0.5,"B":0.27,"A":0}},"Scalars":{"Glass Opacity Solo":0.6}}}""");
  Check("Glass source tint and opacity retained",glass is not null&&TryGet(glass,out var g)&&g!.BlendMode==2&&g.Opacity==.6f&&g.ConstantBaseColourLinear==new Vector3(.9f,.5f,.27f));
  var hdr=Make("""{"name":"verification unlit HDR","native_parameters":{"BlendMode":0,"Colors":{"Emissive Color":{"R":3,"G":2,"B":1}},"Scalars":{"Emissive Intensity":10},"Properties":{"BasePropertyOverrides":{"ShadingModel":"EMaterialShadingModel::MSM_Unlit"}}},"textures":{}}""");
  Check("HDR emission preserved as linear source values",hdr is EmissiveMaterial&&TryGet(hdr,out var h)&&h!.EmissionLinear==new Vector3(30,20,10));
  using(var knife=JsonDocument.Parse("""{"base_color_factor":[0.25,0.5,1,0.5],"emissive_factor":[0,4,0.25]}"""))
  using(var geometry=JsonDocument.Parse("""{"alphaMode":"BLEND","pbrMetallicRoughness":{"baseColorFactor":[1,1,1,0.5]}}"""))
  {
   var surface=SourceMeleeMaterials.Create(knife.RootElement,geometry.RootElement,null);
   Check("Supplemental untextured chroma retains lit diffuse, alpha and HDR emission",surface is MaterialGroup{Children.Count:2}&&
    SourceMeleeMaterials.TryGet(surface,out var binding)&&binding is {Blend:true,Opacity:.25f}&&
    binding.Tint==new Vector3(.25f,.5f,1)&&binding.Emission==new Vector3(0,4,.25f));
  }
  foreach(var key in unsupported.Keys.Where(k=>k.StartsWith("verification ",StringComparison.Ordinal)))unsupported.TryRemove(key,out _);
  return new{Passed=results.Count,Failed=0,Results=results,Limit="CPU material rules; native proprietary graph evaluation and rendered appearance are unverified."};
 }
}
