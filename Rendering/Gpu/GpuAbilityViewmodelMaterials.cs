using System.Windows.Media.Media3D;
namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 // Ability viewmodel generic-VFX emissive parts (Sova's bow glow strips and string): the shared HDR textured-emission transport
 // (texture x linear Emissive_ColorMult, tonemapped like every native particle). Opaque parts write depth and, traced, emit and
 // terminate; additive parts add in the translucent pass.
 GpuMaterial ApplyAbilityViewmodelMaterial(Material source,GpuMaterial result)
 {
  if(!AbilityViewmodels.TryGetSurface(source,out var optional)||optional is not { } surface)return result;
  return result with{R=1,G=1,B=1,A=1,Emissive=true,Blend=surface.Additive,OpaqueAlpha=!surface.Additive,SourceTranslucent=false,AlphaTexture=0,Clip=0,
   NativeParticle=true,NativeSubUv=false,NativeVertexColor=false,NativeAdditive=surface.Additive,NativeUniformEmission=false,
   NativeOpaqueTextureEmission=!surface.Additive,NativeEmission=surface.Emission};
 }
}
