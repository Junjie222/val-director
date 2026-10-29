using System.Windows.Media.Media3D;
namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 // Called once per immutable source material through MaterialFor's existing cache.
 // NativeParticle is the shared HDR textured-emission transport, not a new sprite:
 // these opaque, depth-writing native wall/floor triangles retain their geometry.
 GpuMaterial ApplyIsoNativeMaterial(Material source,GpuMaterial result)
 {
  if(!IsoNativeMaterials.TryGet(source,out var optional)||optional is not { } binding)return result;
  return result with{R=1,G=1,B=1,A=binding.Opacity,Blend=binding.Translucent,OpaqueAlpha=!binding.Translucent,SourceTranslucent=binding.Translucent,AlphaTexture=0,Clip=0,
   Emissive=true,NativeParticle=binding.Textured,NativeSubUv=false,NativeAdditive=false,
   NativeUniformEmission=!binding.Textured,NativeTerminalEmission=!binding.Textured,NativeOpaqueTextureEmission=binding.Textured&&!binding.Translucent,NativeEmission=binding.Emission};
 }
}
