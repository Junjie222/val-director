using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 readonly Dictionary<(string File,string Role),int> nativeCosmeticTextures=[];
 int sourceMeleeSurfaceLoc,sourceMeleeMaskLoc;bool? lastSourceMeleeSurface,lastSourceMeleeMask;
 int nativeUniformEmissionLoc,nativeEmissionLoc,nativeParticleLoc,nativeSubUvLoc,nativeVertexColorLoc;bool? lastNativeUniformEmission,lastNativeParticle,lastNativeSubUv,lastNativeAdditive,lastNativeVertexColor;System.Numerics.Vector3 lastNativeEmission=new(float.NaN);
 void SetNativeEmission(GpuMaterial material)
 {
  var hasMask=material.SourceMeleeMask!=0;
  if(lastSourceMeleeMask!=hasMask){GL.Uniform1(sourceMeleeMaskLoc,hasMask?1:0);lastSourceMeleeMask=hasMask;}
  // Supplemental surfaces have no packed metal/roughness texture; their mask can reuse its unit.
  if(hasMask&&sMraTex!=material.SourceMeleeMask){GL.ActiveTexture(TextureUnit.Texture3);GL.BindTexture(TextureTarget.Texture2D,material.SourceMeleeMask);GL.ActiveTexture(TextureUnit.Texture0);sMraTex=material.SourceMeleeMask;}
  if(lastSourceMeleeSurface!=material.SourceMeleeSurface){GL.Uniform1(sourceMeleeSurfaceLoc,material.SourceMeleeSurface?1:0);lastSourceMeleeSurface=material.SourceMeleeSurface;}
  if(lastNativeUniformEmission!=material.NativeUniformEmission){GL.Uniform1(nativeUniformEmissionLoc,material.NativeUniformEmission?1:0);lastNativeUniformEmission=material.NativeUniformEmission;}
  if(lastNativeParticle!=material.NativeParticle){GL.Uniform1(nativeParticleLoc,material.NativeParticle?1:0);lastNativeParticle=material.NativeParticle;}
  if(lastNativeSubUv!=material.NativeSubUv){GL.Uniform1(nativeSubUvLoc,material.NativeSubUv?1:0);lastNativeSubUv=material.NativeSubUv;}
  if(lastNativeVertexColor!=material.NativeVertexColor){GL.Uniform1(nativeVertexColorLoc,material.NativeVertexColor?1:0);lastNativeVertexColor=material.NativeVertexColor;}
  if(lastNativeAdditive!=material.NativeAdditive){Blend(BlendingFactor.SrcAlpha,material.NativeAdditive?BlendingFactor.One:BlendingFactor.OneMinusSrcAlpha);lastNativeAdditive=material.NativeAdditive;}
  if((material.SourceMeleeSurface||material.NativeUniformEmission||material.NativeParticle)&&lastNativeEmission!=material.NativeEmission){GL.Uniform3(nativeEmissionLoc,material.NativeEmission.X,material.NativeEmission.Y,material.NativeEmission.Z);lastNativeEmission=material.NativeEmission;}
  SetFx(material);
 }
 int NativeCosmeticTexture(string file,string role)
 {
  var key=(file,role);if(nativeCosmeticTextures.TryGetValue(key,out var texture))return texture;
  using var stream=File.OpenRead(file);var image=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
  BitmapSource bitmap=image.Format==PixelFormats.Bgra32?image:new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
  var bytes=new byte[checked(bitmap.PixelWidth*bitmap.PixelHeight*4)];bitmap.CopyPixels(bytes,bitmap.PixelWidth*4,0);
  // MRS has specular in blue. The shared shader expects AO there: retain source
  // metal/roughness and neutral AO rather than treating specular as occlusion.
  if(role=="mrs")for(var i=0;i<bytes.Length;i+=4){bytes[i]=255;bytes[i+3]=255;}
  texture=UploadBgra(bitmap.PixelWidth,bitmap.PixelHeight,bytes);nativeCosmeticTextures.Add(key,texture);return texture;
 }
 static float NativeSrgb(float linear)=>linear<=.0031308f?12.92f*linear:1.055f*MathF.Pow(linear,1/2.4f)-.055f;
 GpuMaterial ApplyNativeCosmeticMaterial(Material source,GpuMaterial result)
 {
  if(!NativeCosmeticMaterials.TryGet(source,out var optional)||optional is not { } binding)return result;
  var normal=binding.NormalFile is { } n?NativeCosmeticTexture(n,"normal"):0;
  var masks=binding.SpecularMasksFile is { } s&&binding.SpecularPacking.StartsWith("MRS:",StringComparison.Ordinal)?NativeCosmeticTexture(s,"mrs"):0;
  var textured=binding.BaseColourFile is not null;
  var tint=textured?binding.TintLinear:System.Numerics.Vector3.One;
  var uniformEmission=binding.Unlit&&!textured&&binding.ConstantBaseColourLinear is null&&binding.EmissionLinear.LengthSquared()>0;
  return result with{R=result.R*NativeSrgb(Math.Max(0,tint.X)),G=result.G*NativeSrgb(Math.Max(0,tint.Y)),B=result.B*NativeSrgb(Math.Max(0,tint.Z)),
   A=result.A*(textured?binding.Opacity:1),Blend=binding.BlendMode>=2,OpaqueAlpha=binding.BlendMode==0,
   SourceTranslucent=binding.BlendMode>=2,AlphaTexture=binding.BlendMode==1?result.Texture:0,Clip=binding.BlendMode==1?binding.Clip:0,
   NormalMapped=normal!=0,NormalTexture=normal,MraTexture=masks,
   Emissive=result.Emissive||binding.Unlit,NativeUniformEmission=uniformEmission,NativeEmission=binding.EmissionLinear};
 }
}
