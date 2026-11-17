using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Extra surface channels already embedded in a hash-checked character appearance GLB. Keep the imported base colour,
// alpha, emission and local volume lighting. glTF ORM is converted to the renderer's linear MRA channel convention.
static class CharacterMaterials
{
 internal sealed record Surface(string Name,BitmapSource? Normal,BitmapSource? Mra);
 static readonly ConditionalWeakTable<Material,Surface> surfaces=new();
 internal static bool TryGet(Material material,out Surface? surface)=>surfaces.TryGetValue(material,out surface);
 internal static void Register(GltfScene appearance,string file)
 {
  var available=Read(file);CharacterSurfaceLibrary.Merge(file,available,CharacterSurfaceLibrary.DefaultRoot);foreach(var (material,name) in appearance.GpuSourceMaterialNames)
   if(available.TryGetValue(name,out var surface))surfaces.AddOrUpdate(material,surface);
 }
 static float Number(JsonElement e,string name,float fallback)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var p)&&p.TryGetSingle(out var value)&&float.IsFinite(value)?value:fallback;
 static byte Byte(float value)=>(byte)Math.Clamp((int)MathF.Round(value*255),0,255);
 internal static Dictionary<string,Surface> Read(string file)
 {
  var info=new FileInfo(file);if(info.Length<28||info.Length>GltfScene.MaximumBytes)throw new InvalidDataException("Character surface GLB size is invalid.");
  var bytes=File.ReadAllBytes(file);var jsonLength=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12));
  if(!bytes.AsSpan(0,4).SequenceEqual("glTF"u8)||jsonLength<0||jsonLength>bytes.Length-28)throw new InvalidDataException("Character surface GLB is invalid.");
  using var document=JsonDocument.Parse(bytes.AsMemory(20,jsonLength));var root=document.RootElement;var binary=jsonLength+28;var decoded=new Dictionary<int,BitmapSource>();var result=new Dictionary<string,Surface>(StringComparer.Ordinal);
  BitmapSource? Texture(JsonElement material,string property)
  {
   if(!material.TryGetProperty(property,out var entry))return null;
   // The shared body renderer uses UV0 and repeat sampling. Do not silently reinterpret a different coordinate set/transform.
   if(entry.TryGetProperty("texCoord",out var uv)&&uv.GetInt32()!=0||entry.TryGetProperty("extensions",out var extension)&&extension.TryGetProperty("KHR_texture_transform",out _))return null;
   var texture=root.GetProperty("textures")[entry.GetProperty("index").GetInt32()];
   if(texture.TryGetProperty("sampler",out var samplerIndex))
   {
    var sampler=root.GetProperty("samplers")[samplerIndex.GetInt32()];
    if(sampler.TryGetProperty("wrapS",out var s)&&s.GetInt32()!=10497||sampler.TryGetProperty("wrapT",out var t)&&t.GetInt32()!=10497)return null;
   }
   var index=texture.GetProperty("source").GetInt32();if(decoded.TryGetValue(index,out var cached))return cached;
   var image=root.GetProperty("images")[index];if(!image.TryGetProperty("bufferView",out var imageView))return null;
   var view=root.GetProperty("bufferViews")[imageView.GetInt32()];var length=view.GetProperty("byteLength").GetInt32();var start=binary+(view.TryGetProperty("byteOffset",out var offset)?offset.GetInt32():0);
   if(start<binary||length<1||start>bytes.Length-length)throw new InvalidDataException("Character surface image exceeds its GLB.");
   using var stream=new MemoryStream(bytes,start,length,false);var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
   if(frame.PixelWidth is <1 or >4096||frame.PixelHeight is <1 or >4096)throw new InvalidDataException("Character surface texture exceeds its decode limit.");
   BitmapSource bitmap=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);bitmap.Freeze();decoded.Add(index,bitmap);return bitmap;
  }
  foreach(var material in root.GetProperty("materials").EnumerateArray())
  {
   // Existing transparency and native emissive transports remain authoritative; surface shading belongs to solid lit bodies.
   if(material.TryGetProperty("alphaMode",out var alpha)&&alpha.GetString()=="BLEND"||material.TryGetProperty("extensions",out var extensions)&&extensions.TryGetProperty("KHR_materials_unlit",out _))continue;
   var normal=Texture(material,"normalTexture");if(normal is not null)normal=ScaledNormal(normal,Number(material.GetProperty("normalTexture"),"scale",1));
   var pbr=material.TryGetProperty("pbrMetallicRoughness",out var value)?value:default;var orm=pbr.ValueKind==JsonValueKind.Object?Texture(pbr,"metallicRoughnessTexture"):null;var ao=Texture(material,"occlusionTexture");
   // Scalar PBR values remain meaningful without textures. Base-colour-only character carriers explicitly specify
   // metallic=0/roughness=1; dropping their surface here made matte cloth and skin use the renderer's shinier fallback.
   var mra=pbr.ValueKind==JsonValueKind.Object||orm is not null||ao is not null?PackMra(orm,ao,Number(pbr,"metallicFactor",1),Number(pbr,"roughnessFactor",1),material.TryGetProperty("occlusionTexture",out var occlusion)?Number(occlusion,"strength",1):1):null;
   if(normal is null&&mra is null)continue;var name=material.GetProperty("name").GetString()!;result.Add(name,new(name,normal,mra));
  }
  return result;
 }
 static byte[] Pixels(BitmapSource image){var pixels=new byte[checked(image.PixelWidth*image.PixelHeight*4)];image.CopyPixels(pixels,image.PixelWidth*4,0);return pixels;}
 static BitmapSource Image(int width,int height,byte[] pixels){var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);image.Freeze();return image;}
 static BitmapSource ScaledNormal(BitmapSource image,float scale)
 {
  if(scale==1)return image;var pixels=Pixels(image);
  for(var i=0;i<pixels.Length;i+=4)
  {
   var x=(pixels[i+2]/255f*2-1)*scale;var y=(pixels[i+1]/255f*2-1)*scale;var z=pixels[i]/255f*2-1;var length=MathF.Sqrt(x*x+y*y+z*z);if(length<1e-6){x=y=0;z=length=1;}
   pixels[i]=Byte(z/length*.5f+.5f);pixels[i+1]=Byte(y/length*.5f+.5f);pixels[i+2]=Byte(x/length*.5f+.5f);pixels[i+3]=255;
  }
  return Image(image.PixelWidth,image.PixelHeight,pixels);
 }
 static BitmapSource PackMra(BitmapSource? orm,BitmapSource? ao,float metallic,float roughness,float strength)
 {
  var dimensions=orm??ao;var width=dimensions?.PixelWidth??1;var height=dimensions?.PixelHeight??1;var source=orm is null?null:Pixels(orm);var occlusion=ao is null?null:ReferenceEquals(ao,orm)?source:Pixels(ao);var pixels=new byte[checked(width*height*4)];
  float SampleAo(int x,int y)
  {
   if(occlusion is null)return 1;if(ao!.PixelWidth==width&&ao.PixelHeight==height)return occlusion[(y*width+x)*4+2]/255f;
   var u=(x+.5f)*ao.PixelWidth/width-.5f;var v=(y+.5f)*ao.PixelHeight/height-.5f;var ix=(int)MathF.Floor(u);var iy=(int)MathF.Floor(v);var ax=u-ix;var ay=v-iy;
   float At(int dx,int dy){var sx=((ix+dx)%ao.PixelWidth+ao.PixelWidth)%ao.PixelWidth;var sy=((iy+dy)%ao.PixelHeight+ao.PixelHeight)%ao.PixelHeight;return occlusion[(sy*ao.PixelWidth+sx)*4+2]/255f;}
   return(At(0,0)*(1-ax)+At(1,0)*ax)*(1-ay)+(At(0,1)*(1-ax)+At(1,1)*ax)*ay;
  }
  for(var y=0;y<height;y++)for(var x=0;x<width;x++)
  {
   var i=(y*width+x)*4;pixels[i]=Byte(1+Math.Clamp(strength,0,1)*(SampleAo(x,y)-1));pixels[i+1]=Byte((source is null?1:source[i+1]/255f)*roughness);pixels[i+2]=Byte((source is null?1:source[i]/255f)*metallic);pixels[i+3]=255;
  }
  return Image(width,height,pixels);
 }
}
