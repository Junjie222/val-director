using SharpGLTF.Schema2;
namespace ValorantMvm;
// Character materials whose appearance GLB carries a glTF alpha mode that the game's own material does not have.
// TP_Smonk_S0_Hair_MI (Clove's hair): the native material instance is opaque (BlendMode 0). Its diffuse alpha is the hair
// anisotropic-specular mask ("Enable Hair Anisotropic Specular Masking"), black on the metal hair clips; the first export
// tagged it MASK 0.5, which cut see-through holes where the clips are. MVM_NATIVE_BLEND_OVERRIDES_OFF=1 loads it as exported.
static class NativeBlendOverrides
{
 static readonly HashSet<string> opaque=new(StringComparer.Ordinal){"TP_Smonk_S0_Hair_MI"};
 static readonly bool off=Environment.GetEnvironmentVariable("MVM_NATIVE_BLEND_OVERRIDES_OFF")=="1";
 internal static void Apply(ModelRoot model)
 {
  if(off)return;
  foreach(var material in model.LogicalMaterials)if(material.Name is { } name&&opaque.Contains(name)&&material.Alpha!=AlphaMode.OPAQUE)material.Alpha=AlphaMode.OPAQUE;
 }
}
