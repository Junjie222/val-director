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
internal static partial class NativeCosmeticMaterials
{
 internal sealed record Binding(string Name,string? BaseColourFile,string? NormalFile,string? SpecularMasksFile,string? EmissiveMaskFile,
  int BlendMode,float Clip,bool Unlit,Vector3 TintLinear,Vector3 EmissionLinear,float Opacity,string SpecularPacking,string Evidence,JsonElement Descriptor)
 {
  internal Vector3? ConstantBaseColourLinear{get;init;}
  // AEM: ambient occlusion in red, how much the surface glows in green. GlowLinear is zero where the material does not switch its glow on.
  internal string? AemFile{get;init;}internal Vector3 GlowLinear{get;init;}internal bool GlowTimesBase{get;init;}
  // A glow without a texture, even over the whole part: alone (UniformGlow) or on top of the lit base colour (CoreGlow).
  internal bool UniformGlow{get;init;}internal bool CoreGlow{get;init;}
  // Made on this PC: a match can show sixty of them, so the brush holds a small picture for the WPF view and the renderers take the whole one from its file.
  internal bool Prepared{get;init;}
  // The metal and roughness picture, where its channels are known; and whether the part shows its masked glow.
  internal string? MetalFile=>SpecularPacking.StartsWith("MRS:",StringComparison.Ordinal)?SpecularMasksFile:null;
  internal bool Glows=>GlowLinear!=Vector3.Zero&&AemFile is not null&&!Unlit&&!UniformGlow&&!CoreGlow;
 }
 internal sealed record UnsupportedMaterial(string Name,string Reason);
 static readonly ConditionalWeakTable<Material,Binding> bindings=new();
 static readonly Dictionary<string,WeakReference<Material>> materialCache=new(StringComparer.Ordinal);// weak: each holds its decoded picture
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
  role.Contains("lut",StringComparison.OrdinalIgnoreCase)||role.Contains("rayplane",StringComparison.OrdinalIgnoreCase)||
  new[]{"HDRI","Smokyness","Flipbook","UVdist","LightGlow","Alpha","Mask","Noise","Dissolve","Caustic","Distortion","Foam","Wave","AEM","MRS"}.Any(x=>role.Contains(x,StringComparison.OrdinalIgnoreCase));
 // PM_Diffuse is an exporter convenience alias, not a native graph output. In particular,
 // Ninja's liquid MI aliases its 128x4 Wave_Ramp_Color LUT to PM_Diffuse/base_color.
 // Explicit native colour roles win; otherwise never promote a procedural role to albedo.
 // How much of the rim colour a round part shows on average when its material blends to it by (1-facing)^exponent.
 static float Rim(float exponent)=>2/((Math.Max(0,exponent)+1)*(Math.Max(0,exponent)+2));
 // Glowing parts without a picture: two colours blended towards the rim, one colour at one or two strengths, or a colour table. The blend with the
 // viewing angle becomes its average, an animated table its mean colour. Null: not a material of these kinds.
 static Vector3? EvenGlow(JsonElement m,string directory,bool unlit)
 {
  var p=Child(m,"native_parameters");var colours=Child(p,"Colors");var scalars=Child(p,"Scalars");var rim=Rim(Number(scalars,"Fresnel Exponent",Number(scalars,"FresnelPower",1)));
  if(Colour(colours,"ColorA")is{} a&&Colour(colours,"ColorB")is{} b)return Vector3.Lerp(a,b,rim);
  var light=Number(scalars,"Emissive Intensity Light",float.NaN);
  if(Colour(colours,"Emissive Color")is{} first&&float.IsFinite(light))
   return Colour(colours,"Emissive Color 02")is{} second?Vector3.Lerp(first,second,rim)*light:first*float.Lerp(Number(scalars,"Emissive Intensity Inner Light",light),light,rim);
  if(Colour(colours,"Tritium Color")is{} tritium)return tritium*Number(scalars,"EmissivePower",1);
  if(float.IsFinite(light)&&Pin(m,directory,"LUTs")is{} table&&TableMean(table,Number(scalars,"LUT_Variant",0),Number(scalars,"Number of Luts",4))is{} mean)return mean*light;
  if((int)Number(p,"BlendMode",0)!=0)return null;
  if(Colour(colours,"Light Color")is{} lamp&&float.IsFinite(light))return lamp*light;
  if(Colour(colours,"BG Bottom Color")is{} back&&Has(scalars,"Emissive Intensity Bottom",out _))return back*Number(scalars,"Emissive Intensity Bottom",1);
  // A tube with a bright core in a darker shell.
  if(Colour(colours,"Inner Color")is{} inside&&Colour(colours,"Outer Color")is{} outside&&Has(scalars,"Core Pow",out _))
   return Vector3.Lerp(outside,inside,2/(Math.Max(0,Number(scalars,"Core Pow",1))+2))*Number(scalars,"Emissive Intensity",1);
  if(!unlit||Colour(colours,"Color")is not{} plain)return null;
  if(Has(scalars,"Intensity",out _))return plain*Number(scalars,"Intensity",1);
  return Colour(colours,"Color2")is{} other&&Has(scalars,"Emissive Color Layer 1 Rim Reverse Power",out _)?(plain+other)/2:null;
 }
 // The mean linear colour of one row of a colour table picture (one row for each look, LUT_Variant of "Number of Luts").
 static Vector3? TableMean(string path,float variant,float rows)
 {
  var (pixels,width,height)=Pixels(path);var count=(int)Math.Clamp(rows,1,height);var y=Math.Clamp((int)((Math.Clamp(variant,0,count-1)+.5f)*height/count),0,height-1);var sum=Vector3.Zero;
  for(var x=0;x<width;x++){var i=(y*width+x)*4;sum+=new Vector3(Linear(pixels[i+2]),Linear(pixels[i+1]),Linear(pixels[i]));}
  return sum.LengthSquared()>0?sum/width:null;
 }
 // Gems and orbs are drawn in the game as a hollow ball with a bright core: here a surface in the gem's dark colour with the core's mean light on it.
 static (Vector3 Base,Vector3 Glow)? Core(JsonElement m)
 {
  var p=Child(m,"native_parameters");var colours=Child(p,"Colors");var scalars=Child(p,"Scalars");
  if(Colour(colours,"Inner Color")is not{} inner||!Has(scalars,"Core Pow",out _)||!Has(scalars,"Inner Brightness",out _))return null;
  var surface=Colour(colours,"Albedo Low")??(Colour(colours,"Diffuse Tint")??Vector3.One)*.15f;
  return (surface,inner*Math.Max(0,Number(scalars,"Inner Brightness",1))*(2/(Math.Max(0,Number(scalars,"Core Pow",1))+2)));
 }
 static JsonElement? BaseColourDescriptor(JsonElement m)
 {
  var textures=Child(m,"textures");
  foreach(var role in new[]{"Albedo","Diffuse","BaseColor","Base Color"})
   if(Has(textures,role,out var explicitColour)&&TextureDescriptor(explicitColour))return explicitColour;
  // A glow that runs through a colour table has no surface picture: the alias is the table's own running order.
  if(Has(textures,"LUTs",out _)&&Has(Child(Child(m,"native_parameters"),"Scalars"),"LUT_Variant",out _))return null;
  foreach(var role in new[]{"base_color","PM_Diffuse"})
  {
   if(!Has(m,role,out var candidate)&&!Has(textures,role,out candidate))continue;
   if(!TextureDescriptor(candidate))continue;
   var procedural=textures.ValueKind==JsonValueKind.Object&&textures.EnumerateObject().Any(x=>ProceduralRole(x.Name)&&SameTexture(candidate,x.Value));
   if(!procedural)return candidate;
  }
  return null;
 }
 internal static string? PinDescriptor(JsonElement descriptor,string directory)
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
 // See-through shells without one opacity: between two limits, or rising towards the rim, which becomes its average over a round part.
 static float ViewOpacity(JsonElement scalars)=>Has(scalars,"Opacity Min",out _)&&Has(scalars,"Opacity Max",out _)?(Number(scalars,"Opacity Min",0)+Number(scalars,"Opacity Max",1))/2:
  Has(scalars,"Opacity Fresnel Exponent",out _)?Rim(Number(scalars,"Opacity Fresnel Exponent",1))*Number(scalars,"Opacity Fresnel Intensity",Number(scalars,"Opacity Fresnel Power",1)):Number(scalars,"Glass Opacity",1);
 static Binding Describe(JsonElement m,string directory)
 {
  var p=Child(m,"native_parameters");var colours=Child(p,"Colors");var scalars=Child(p,"Scalars");var properties=Child(Child(p,"Properties"),"BasePropertyOverrides");
  var blend=(int)Number(p,"BlendMode",0);var clip=Number(properties,"OpacityMaskClipValue",.3333f);
  var shading=Has(properties,"ShadingModel",out var sm)?sm.GetString():null;var unlit=shading=="EMaterialShadingModel::MSM_Unlit";
  var tint=Colour(colours,"DiffuseColor","Base Color","BaseColor","Base Color Tint","BaseColor Tint","Albedo Tint")??Vector3.One;
  var emission=Colour(colours,"Emissive Color","Emissive_Color")??Vector3.Zero;
  var intensity=Number(scalars,"Emissive Intensity",Number(scalars,"Emissive_Intensity",Number(scalars,"Emissive Intensity Light",1)));
  emission*=Math.Max(0,intensity);
  var opacity=Math.Clamp(Number(scalars,"Opacity",Number(scalars,"Glass Opacity Solo",blend>=2?ViewOpacity(scalars):1)),0,1);
  var baseDescriptor=BaseColourDescriptor(m);var baseFile=baseDescriptor is{} colourDescriptor?PinDescriptor(colourDescriptor,directory):null;
  if(baseFile is null&&blend==1)baseFile=Pin(m,directory,"Decal Texture","Sticker");
  var normal=Pin(m,directory,"normal","Normal","PM_Normals");var masks=Pin(m,directory,"mrs","MRS","MRA","PM_SpecularMasks");
  var emissive=Pin(m,directory,"emissive","AEM","PM_Emissive");
  var packing=Has(Child(m,"textures"),"MRS",out _)?"MRS: metallic/roughness/specular; third channel is not AO":Has(Child(m,"textures"),"MRA",out _)?"MRA: source labels only; channel response requires native graph":"Unverified source specular-mask packing";
  return new(Name(m),baseFile,normal,masks,emissive,blend,Math.Clamp(clip,.0001f,.9999f),unlit,tint,emission,opacity,packing,
   "Recovered source texture roles and linear parameters; static base colour/blend only. Native layered, Fresnel, projected, animated and effect graph evaluation remains unsupported.",m.Clone())
  {
   // The game's weapon material multiplies its glow with "Emissive Intensity", which is 0 unless the skin sets it.
   AemFile=Pin(m,directory,"AEM"),GlowLinear=Has(scalars,"Emissive Intensity",out _)&&Has(Child(m,"textures"),"AEM",out _)?Vector3.Max(emission,Vector3.Zero):Vector3.Zero,GlowTimesBase=Flag(Child(p,"Switches"),"UseDiffuseEmissive")
  };
 }
 internal static void Observe(Material material,JsonElement descriptor,string directory)
 {
  if(!Has(descriptor,"native_parameters",out _))return;
  lock(bindings){if(!bindings.TryGetValue(material,out _))bindings.Add(material,Describe(descriptor,directory));}
 }
 static float Srgb(float linear)=>linear<=.0031308f?linear*12.92f:1.055f*MathF.Pow(linear,1/2.4f)-.055f;
 static float Linear(byte value){var v=value/255f;return v<=.04045f?v/12.92f:MathF.Pow((v+.055f)/1.055f,2.4f);}
 static byte Byte(float value)=>(byte)Math.Clamp(MathF.Round(value*255),0,255);
 static Brush Solid(Vector3 linear,float alpha)
 {var brush=new SolidColorBrush(Color.FromArgb(Byte(alpha),Byte(Srgb(Math.Max(0,linear.X))),Byte(Srgb(Math.Max(0,linear.Y))),Byte(Srgb(Math.Max(0,linear.Z)))));brush.Freeze();return brush;}
 internal static (byte[] Bgra,int Width,int Height) Pixels(string path)
 {
  if(path.StartsWith('@'))return Compose(path);
  using var stream=File.OpenRead(path);var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
  BitmapSource converted=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);
  var pixels=new byte[checked(converted.PixelWidth*converted.PixelHeight*4)];converted.CopyPixels(pixels,converted.PixelWidth*4,0);return(pixels,converted.PixelWidth,converted.PixelHeight);
 }
 // The picture the renderers read for a weapon surface: metal, roughness, ambient occlusion, and how much it glows in the alpha channel.
 internal static (byte[] Bgra,int Width,int Height) SurfaceMasks(string? mrs,string? aem)
 {
  var (pixels,width,height)=mrs is not null?Pixels(mrs):(null!,0,0);var (marks,w,h)=aem is not null?Pixels(aem):(null!,0,0);
  if(mrs is null){(width,height)=(Math.Max(1,w),Math.Max(1,h));pixels=new byte[width*height*4];for(var i=0;i<pixels.Length;i+=4)pixels[i+1]=153;}// no metal, fairly rough
  var open=aem is null?null:OcclusionLane(marks);
  for(var y=0;y<height;y++)for(var x=0;x<width;x++)
  {
   var i=(y*width+x)*4;if(aem is null){pixels[i]=255;pixels[i+3]=0;continue;}
   pixels[i]=open is { } lane?Sample(marks,w,h,x,y,width,height,lane):(byte)255;pixels[i+3]=Sample(marks,w,h,x,y,width,height,1);
  }
  return(pixels,width,height);
 }
 // Where AEM (BGRA) holds the ambient occlusion: in red, but some skins keep a mask of their own there and the occlusion in blue. No surface lies in
 // full shade over much of its picture, so a red that is mostly black is such a mask (best guess, told from the picture). Null = in neither.
 internal static int? OcclusionLane(byte[] aem)
 {
  long dark=0,blue=0,count=aem.Length/4;for(var i=0;i<aem.Length;i+=4){if(aem[i+2]<26)dark++;blue+=aem[i];}
  return dark<count*.4?2:blue>=count*150?0:null;
 }
 static byte Sample(byte[] source,int w,int h,int x,int y,int width,int height,int lane)
 {
  if(w==width&&h==height)return source[(y*w+x)*4+lane];
  var u=Math.Clamp((x+.5f)*w/width-.5f,0,w-1);var v=Math.Clamp((y+.5f)*h/height-.5f,0,h-1);int x0=(int)u,y0=(int)v,x1=Math.Min(x0+1,w-1),y1=Math.Min(y0+1,h-1);float a=u-x0,b=v-y0;
  float At(int px,int py)=>source[(py*w+px)*4+lane];return (byte)Math.Round((At(x0,y0)*(1-a)+At(x1,y0)*a)*(1-b)+(At(x0,y1)*(1-a)+At(x1,y1)*a)*b);
 }
 // Preserve straight RGB under data alpha. Never request an RGBA resample.
 internal static void Cut(byte[] pixels,int blend,float clip){for(var i=3;i<pixels.Length;i+=4)if(blend==0)pixels[i]=255;else if(blend==1)pixels[i]=pixels[i]/255f>=clip?(byte)255:(byte)0;}
 // The picture at half its size, each channel by itself: the mean of two by two pixels.
 internal static (byte[] Bgra,int Width,int Height) Halved(byte[] source,int width,int height)
 {
  int w=Math.Max(1,width/2),h=Math.Max(1,height/2);var half=new byte[w*h*4];
  void Row(int y)
  {
   int a=Math.Min(y*2,height-1)*width*4,b=Math.Min(y*2+1,height-1)*width*4,to=y*w*4;
   for(var x=0;x<w;x++){int l=Math.Min(x*2,width-1)*4,r=Math.Min(x*2+1,width-1)*4;for(var c=0;c<4;c++)half[to++]=(byte)((source[a+l+c]+source[a+r+c]+source[b+l+c]+source[b+r+c]+2)>>2);}
  }
  if(h>=128)System.Threading.Tasks.Parallel.For(0,h,Row);else for(var y=0;y<h;y++)Row(y);
  return(half,w,h);
 }
 static Brush Texture(string path,int blend,float clip,bool small=false)
 {
  var (pixels,width,height)=Pixels(path);Cut(pixels,blend,clip);
  while(small&&Math.Max(width,height)>512)(pixels,width,height)=Halved(pixels,width,height);
  var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);image.Freeze();
  var brush=new ImageBrush(image){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.Absolute};brush.Freeze();return brush;
 }
 // A lit surface cut out by the alpha of a picture that is already in memory (straight colour, as Texture makes it).
 internal static Material Cutout(string name,byte[] bgra,int width,int height,float clip)
 {
  var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,bgra,width*4);image.Freeze();var brush=new ImageBrush(image){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.Absolute};brush.Freeze();
  var material=new DiffuseMaterial(brush);material.Freeze();lock(bindings)bindings.Add(material,new(name,null,null,null,null,1,Math.Clamp(clip,.0001f,.9999f),false,Vector3.One,Vector3.Zero,1,"none","Cut out by its own mask.",default));return material;
 }
 // Smoke, flames and outlines around a gun: see-through light whose shape is only in its mask and noise pictures. One colour over the whole sheet would
 // cover the gun with a solid blot, so such a part is left out and named as missing. An opacity of its own only scales that shape; it is enough where the
 // pictures are reflections, relief or colour tables.
 static bool ShapedByPictures(JsonElement m,Binding b)
 {
  if(b.BlendMode<2||!b.Unlit||b.BaseColourFile is not null||Child(m,"textures")is not{ValueKind:JsonValueKind.Object}pictures)return false;
  var s=Child(Child(m,"native_parameters"),"Scalars");var stated=Has(s,"Opacity",out _)||Has(s,"Glass Opacity Solo",out _);
  return pictures.EnumerateObject().Any(x=>!stated||!new[]{"HDRI","Normal","LUT"}.Any(y=>x.Name.Contains(y,StringComparison.OrdinalIgnoreCase)));
 }
 internal static Material? Create(JsonElement descriptor,string directory)
 {
  if(!Has(descriptor,"native_parameters",out _))return null;
  var identity=Path.GetFullPath(directory)+"\n"+descriptor.GetRawText();lock(materialCache)if(materialCache.TryGetValue(identity,out var kept)&&kept.TryGetTarget(out var existing))return existing;
  var binding=Made(Describe(descriptor,directory),descriptor,directory)with{Prepared=File.Exists(Path.Combine(directory,PreparedCosmetics.Record))};var p=Child(descriptor,"native_parameters");var colours=Child(p,"Colors");Brush? brush=null;var emissive=false;
  // Light strips carry a picture of the part they sit in, but show only their light.
  if(Colour(colours,"LED Emissive Color")is{} led&&Number(Child(p,"Scalars"),"LED Emissive Base Intensity",0)is>0 and var power)
  {led=HeldGlow(led*power);brush=Solid(led/Math.Max(1,Math.Max(led.X,Math.Max(led.Y,led.Z))),1);emissive=true;binding=binding with{EmissionLinear=led,UniformGlow=true,BlendMode=0,BaseColourFile=null,Evidence=binding.Evidence+" Light strip in its own colour; best guess."};}
  else if(binding.BaseColourFile is{} path)brush=Texture(path,binding.BlendMode,binding.Clip,binding.Prepared);
  else if(binding.BlendMode!=1&&!ShapedByPictures(descriptor,binding)&&Colour(colours,"DiffuseColor","Base Color","BaseColor")is{} constant)
  {brush=Solid(constant,binding.BlendMode==0?1:binding.Opacity);binding=binding with{ConstantBaseColourLinear=constant,TintLinear=Vector3.One};}
  // Glowing parts and gems have no surface picture; what they are is told by the parameters they carry.
  else if(binding.AemFile is not null&&binding.GlowLinear!=Vector3.Zero)
  {var glassBlend=binding.BlendMode>=2;brush=Solid(Vector3.Zero,glassBlend?Math.Min(binding.Opacity,.35f):1);binding=binding with{ConstantBaseColourLinear=Vector3.Zero,TintLinear=Vector3.One,GlowTimesBase=false,Unlit=false,BlendMode=glassBlend?binding.BlendMode:0,Evidence=binding.Evidence+" A dark part that shows only its masked glow."};}
  else if(Core(descriptor)is{} core)
  {brush=Solid(core.Base,1);binding=binding with{ConstantBaseColourLinear=core.Base,TintLinear=Vector3.One,EmissionLinear=core.Glow,CoreGlow=true,Unlit=false,BlendMode=0,Evidence=binding.Evidence+" Gem: its dark colour and the mean light of its core; best guess."};}
  else if(!ShapedByPictures(descriptor,binding)&&EvenGlow(descriptor,directory,binding.Unlit)is{} glow&&glow!=Vector3.Zero&&glow is{X:>=0,Y:>=0,Z:>=0})
  {var seeThrough=binding.BlendMode>=2&&Has(Child(p,"Scalars"),"Opacity",out _);brush=Solid(glow/Math.Max(1,Math.Max(glow.X,Math.Max(glow.Y,glow.Z))),seeThrough?binding.Opacity:1);emissive=true;binding=binding with{EmissionLinear=glow,UniformGlow=true,BlendMode=seeThrough?binding.BlendMode:0,Evidence=binding.Evidence+" Glowing part: its colours averaged over viewing angle and animation; best guess."};}
  else if(binding.BlendMode is 0 or 2&&Colour(colours,"Glass Tint")is{} glass)
  {brush=Solid(glass,binding.BlendMode==0?1:binding.Opacity);binding=binding with{ConstantBaseColourLinear=glass,TintLinear=Vector3.One,Evidence=binding.Evidence+" Glass uses its explicit tint and scalar opacity; native view-dependent glass/refraction is unreproduced."};}
  else if(binding.Unlit&&binding.EmissionLinear.LengthSquared()>0&&
   (Child(descriptor,"textures").ValueKind!=JsonValueKind.Object||!Child(descriptor,"textures").EnumerateObject().Any())&&
   !Has(Child(p,"Scalars"),"FresnelPower",out _)&&!Has(Child(p,"Scalars"),"Fresnel Exponent",out _)&&!Has(colours,"Emissive Color 02",out _))
  {brush=Solid(binding.EmissionLinear,binding.BlendMode==0?1:binding.Opacity);emissive=true;}
  else if(Pin(descriptor,directory,"Emissive Texture")is{} picture&&binding.BlendMode==0){brush=Texture(picture,0,binding.Clip);emissive=true;}
  if(brush is null)
  {
   unsupported[Name(descriptor)]=new(Name(descriptor),"No verified diffuse texture or uniform base-colour constant. Native ramp/rayplane/LUT/projected/emissive graph requires explicit implementation; material omitted without a substitute.");return null;
  }
  Material material=emissive||binding.Unlit?new EmissiveMaterial(brush):new DiffuseMaterial(brush);material.Freeze();
  lock(bindings)bindings.Add(material,binding);
  lock(materialCache){if(materialCache.TryGetValue(identity,out var kept)&&kept.TryGetTarget(out var existing))return existing;materialCache[identity]=new(material);}return material;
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
  string Smoke(string textures,string scalars)=>"{\"name\":\"verification smoke\",\"native_parameters\":{\"BlendMode\":2,\"Colors\":{\"BaseColor\":{\"R\":0.1,\"G\":2,\"B\":0.4}},\"Scalars\":{"+scalars+"},\"Properties\":{\"BasePropertyOverrides\":{\"ShadingModel\":\"EMaterialShadingModel::MSM_Unlit\"}}},\"textures\":{"+textures+"}}";
  const string shape="\"Alpha\":{\"file\":\"must-not-be-read.png\",\"sha256\":\"invalid\"}";
  Check("See-through light shaped by a mask is left out, not drawn as a solid blot",Make(Smoke(shape,""))is null);
  Check("An opacity of its own does not make up for the shape",Make(Smoke(shape,"\"Opacity\":0.5"))is null);
  Check("See-through light with an opacity and only a reflection, or without pictures, stays",Make(Smoke("\"HDRI\":{\"file\":\"must-not-be-read.png\",\"sha256\":\"invalid\"}","\"Opacity\":0.5"))is not null&&Make(Smoke("",""))is not null);
  var hdr=Make("""{"name":"verification unlit HDR","native_parameters":{"BlendMode":0,"Colors":{"Emissive Color":{"R":3,"G":2,"B":1}},"Scalars":{"Emissive Intensity":10},"Properties":{"BasePropertyOverrides":{"ShadingModel":"EMaterialShadingModel::MSM_Unlit"}}},"textures":{}}""");
  Check("HDR emission preserved as linear source values",hdr is EmissiveMaterial&&TryGet(hdr,out var h)&&h!.EmissionLinear==new Vector3(30,20,10));
  bool Near(Vector3 a,Vector3 b)=>(a-b).Length()<1e-3f*(1+b.Length());
  Binding? Of(string json)=>Make(json)is{} made&&TryGet(made,out var b)?b:null;
  var mark=Of("""{"name":"verification two colours","native_parameters":{"BlendMode":0,"Colors":{"ColorA":{"R":1,"G":0,"B":0},"ColorB":{"R":0,"G":3,"B":0}},"Scalars":{"Fresnel Exponent":1}},"textures":{}}""");
  Check("A mark with a facing and a rim colour glows in their mean",mark is{UniformGlow:true}&&Near(mark.EmissionLinear,new(2/3f,1,0)));
  var strong=Of("""{"name":"verification two strengths","native_parameters":{"BlendMode":2,"Colors":{"Emissive Color":{"R":0,"G":0,"B":1}},"Scalars":{"Emissive Intensity Inner Light":30,"Emissive Intensity Light":20,"Fresnel Exponent":1}},"textures":{}}""");
  Check("A glow with an inner and an outer strength keeps its colour and is solid",strong is{UniformGlow:true,BlendMode:0}&&Near(strong.EmissionLinear,new(0,0,30-10/3f)));
  var tritium=Of("""{"name":"verification single glow","native_parameters":{"BlendMode":0,"Colors":{"Tritium Color":{"R":2,"G":0.1,"B":0}},"Scalars":{"EmissivePower":2}},"textures":{}}""");
  Check("One glow colour times its power",tritium is{UniformGlow:true}&&Near(tritium.EmissionLinear,new(4,.2f,0)));
  var gem=Of("""{"name":"verification gem","native_parameters":{"BlendMode":0,"Colors":{"Inner Color":{"R":0,"G":0.5,"B":1},"Albedo Low":{"R":0.01,"G":0.02,"B":0.03}},"Scalars":{"Core Pow":2,"Inner Brightness":4}},"textures":{}}""");
  Check("A gem keeps its dark colour under the mean light of its core",gem is{CoreGlow:true,UniformGlow:false}&&gem.ConstantBaseColourLinear==new Vector3(.01f,.02f,.03f)&&Near(gem.EmissionLinear,new(0,1,2)));
  Binding? Light(string name,string colours,string scalars,int blend=0)=>Of("{\"name\":\"verification "+name+"\",\"native_parameters\":{\"BlendMode\":"+blend+",\"Colors\":{"+colours+"},\"Scalars\":{"+scalars+"},\"Properties\":{\"BasePropertyOverrides\":{\"ShadingModel\":\"EMaterialShadingModel::MSM_Unlit\"}}},\"textures\":{}}");
  Check("A plain light is its colour times its strength",Light("plain light","\"Color\":{\"R\":1,\"G\":0.5,\"B\":0}","\"Intensity\":3")is{UniformGlow:true}lit&&Near(lit.EmissionLinear,new(3,1.5f,0))&&Light("cut light","\"Color\":{\"R\":1,\"G\":0.5,\"B\":0}","\"Intensity\":3",1)is null);
  Check("A lamp and a glowing backing take their own strength",Light("lamp","\"Light Color\":{\"R\":1,\"G\":0,\"B\":0}","\"Emissive Intensity Light\":2")is{}bulb&&Near(bulb.EmissionLinear,new(2,0,0))&&
   Light("backing","\"BG Bottom Color\":{\"R\":0,\"G\":1,\"B\":0}","\"Emissive Intensity Bottom\":0.5")is{}back&&Near(back.EmissionLinear,new(0,.5f,0)));
  Check("A tube glows in the mean of its core and its shell",Light("tube","\"Inner Color\":{\"R\":0,\"G\":1,\"B\":0},\"Outer Color\":{\"R\":0,\"G\":0.5,\"B\":0}","\"Core Pow\":2,\"Emissive Intensity\":2")is{CoreGlow:false}tube&&Near(tube.EmissionLinear,new(0,1.5f,0)));
  Check("A light in two colours glows in their mean",Light("two tones","\"Color\":{\"R\":2,\"G\":0,\"B\":0},\"Color2\":{\"R\":0,\"G\":0,\"B\":2}","\"Emissive Color Layer 1 Rim Reverse Power\":1.5")is{}tones&&Near(tones.EmissionLinear,new(1,0,1)));
  var dark=Of("""{"name":"verification dark glass","native_parameters":{"BlendMode":0,"Colors":{"Glass Tint":{"R":0.08,"G":0.08,"B":0.08}},"Scalars":{"Glass Opacity Solo":0.6}}}""");
  Check("Glass in an opaque material is a plain dark surface",dark is{BlendMode:0}&&dark.ConstantBaseColourLinear==new Vector3(.08f));
  Check("A material without any known colour is left out",Make("""{"name":"verification clear part","native_parameters":{"BlendMode":2,"Colors":{},"Scalars":{"brightness":1}},"textures":{}}""")is null);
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
