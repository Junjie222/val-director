using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 readonly Dictionary<(string File,string Role),int> nativeCosmeticTextures=[];
 int sourceMeleeSurfaceLoc,sourceMeleeMaskLoc;bool? lastSourceMeleeSurface,lastSourceMeleeMask;int nativeGlowLoc,lastNativeGlow=-1;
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
  // The glow of a weapon surface sits in the alpha of its metal/roughness picture (NativeCosmeticMaterials.SurfaceMasks); 2 = times the base colour.
  var glow=material.NativeGlowFile is null?0:material.NativeGlowTimesBase?2:1;if(lastNativeGlow!=glow){GL.Uniform1(nativeGlowLoc,glow);lastNativeGlow=glow;}
  if(glow!=0&&sMraTex!=material.MraTexture){GL.ActiveTexture(TextureUnit.Texture3);GL.BindTexture(TextureTarget.Texture2D,material.MraTexture);GL.ActiveTexture(TextureUnit.Texture0);sMraTex=material.MraTexture;}
  if((glow!=0||material.SourceMeleeSurface||material.NativeUniformEmission||material.NativeParticle)&&lastNativeEmission!=material.NativeEmission){GL.Uniform3(nativeEmissionLoc,material.NativeEmission.X,material.NativeEmission.Y,material.NativeEmission.Z);lastNativeEmission=material.NativeEmission;}
  SetFx(material);
 }
 int NativeCosmeticTexture(string file,string role)
 {
  var key=(file,role);if(nativeCosmeticTextures.TryGetValue(key,out var texture))return texture;
  var (bytes,width,height)=NativeCosmeticMaterials.Pixels(file);
  // The path tracer reads the glow from a picture of its own: in red as it is, or coded as sRGB in all three.
  if(role is "glow" or "glow-srgb")for(var i=0;i<bytes.Length;i+=4){var v=role=="glow"?bytes[i+1]:(byte)MathF.Round(255*NativeSrgb(bytes[i+1]/255f));bytes[i]=bytes[i+1]=bytes[i+2]=v;bytes[i+3]=255;}
  texture=UploadBgra(width,height,bytes);nativeCosmeticTextures.Add(key,texture);return texture;
 }
 // MRS has specular in blue where the shared shader expects ambient occlusion: that comes from the red of AEM, whose green says how much the surface glows.
 int NativeCosmeticMasks(string? mrs,string? aem)
 {
  var key=(mrs+"|"+aem,"masks");if(nativeCosmeticTextures.TryGetValue(key,out var texture))return texture;
  var (bytes,width,height)=NativeCosmeticMaterials.SurfaceMasks(mrs,aem);texture=UploadBgra(width,height,bytes);nativeCosmeticTextures.Add(key,texture);return texture;
 }
 static float NativeLinear(float srgb)=>srgb<=.04045f?srgb/12.92f:MathF.Pow((srgb+.055f)/1.055f,2.4f);
 static float NativeSrgb(float linear)=>linear<=.0031308f?12.92f*linear:1.055f*MathF.Pow(linear,1/2.4f)-.055f;
 GpuMaterial ApplyNativeCosmeticMaterial(Material source,GpuMaterial result)
 {
  if(!NativeCosmeticMaterials.TryGet(source,out var optional)||optional is not { } binding)return result;
  var normal=binding.NormalFile is { } n?NativeCosmeticTexture(n,"normal"):0;
  var mrs=binding.SpecularMasksFile is { } s&&binding.SpecularPacking.StartsWith("MRS:",StringComparison.Ordinal)?s:null;var textured=binding.BaseColourFile is not null;
  var glows=binding.GlowLinear!=System.Numerics.Vector3.Zero&&binding.AemFile is not null&&!binding.Unlit&&!binding.UniformGlow&&!binding.CoreGlow;var masks=mrs is not null||glows?NativeCosmeticMasks(mrs,binding.AemFile):0;
  var tint=textured?binding.TintLinear:System.Numerics.Vector3.One;
  if(binding.CoreGlow&&binding.ConstantBaseColourLinear is { } core)
   return result with{R=core.X,G=core.Y,B=core.Z,A=1,Blend=false,OpaqueAlpha=true,SourceMeleeSurface=true,NativeEmission=binding.EmissionLinear,NormalMapped=normal!=0,NormalTexture=normal,MraTexture=masks,Emissive=false};
  var uniformEmission=binding.UniformGlow||binding.Unlit&&!textured&&binding.ConstantBaseColourLinear is null&&binding.EmissionLinear.LengthSquared()>0;
  return result with{R=result.R*NativeSrgb(Math.Max(0,tint.X)),G=result.G*NativeSrgb(Math.Max(0,tint.Y)),B=result.B*NativeSrgb(Math.Max(0,tint.Z)),
   A=result.A*(textured?binding.Opacity:1),Blend=binding.BlendMode>=2,OpaqueAlpha=binding.BlendMode==0,
   SourceTranslucent=binding.BlendMode>=2,AlphaTexture=binding.BlendMode==1?result.Texture:0,Clip=binding.BlendMode==1?binding.Clip:0,
   NormalMapped=normal!=0,NormalTexture=normal,MraTexture=masks,
   Emissive=result.Emissive||binding.Unlit,NativeUniformEmission=uniformEmission,NativeEmission=glows?binding.GlowLinear:binding.EmissionLinear,NativeGlowFile=glows?binding.AemFile:null,NativeGlowTimesBase=binding.GlowTimesBase};
 }
}
