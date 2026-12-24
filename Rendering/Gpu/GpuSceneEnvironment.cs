using System.Windows.Media.Media3D;

namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 CompositionSettings? sceneComposition;
 // The private arena is outside Pearl's baked-light volume. Sampling its nearest
 // map probe gives unrelated illumination to agents and first-person weapons.
 bool realmLightingForFrame,traceInRealm;
 internal static Vector3D EnvironmentSunDirection(CompositionSettings settings,Vector3D nativeDirection)
 {
  if(!settings.CustomLighting)return nativeDirection;
  var azimuth=settings.SunAzimuth*Math.PI/180;var elevation=settings.SunElevation*Math.PI/180;
  // UI angles locate the sun; the lighting axis points from it toward the scene.
  return new(-Math.Cos(elevation)*Math.Cos(azimuth),-Math.Cos(elevation)*Math.Sin(azimuth),-Math.Sin(elevation));
 }
 internal static (double R,double G,double B) EnvironmentSunTint(CompositionSettings settings)
 {
  if(!settings.CustomLighting)return (1,1,1);var r=Math.Pow(2,settings.SunWarmth*.6);var b=Math.Pow(2,-settings.SunWarmth*.6);var luminance=.2126*r+.7152+.0722*b;return (r/luminance,1/luminance,b/luminance);
 }
 internal static SourceFog.Fog EnvironmentFog(CompositionSettings settings,SourceFog.Fog nativeFog)
 {
  if(!settings.CustomFog)return nativeFog;
  static float Linear(double v)=>(float)(v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4));
  return nativeFog with{Density=nativeFog.Density*settings.FogDensity,HeightFalloff=nativeFog.HeightFalloff*settings.FogHeightFalloff,FogHeightCm=settings.FogHeightCm,StartDistanceCm=settings.FogStartCm,Inscattering=((float)settings.FogRed,(float)settings.FogGreen,(float)settings.FogBlue),InscatteringLinear=(Linear(settings.FogRed),Linear(settings.FogGreen),Linear(settings.FogBlue)),Directional=(0,0,0),DirectionalLinear=(0,0,0)};
 }
}
