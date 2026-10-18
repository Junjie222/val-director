using System.Text.Json;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Recovered Pitt_Lighting sun (DirectionalLightComponent of actor "Sun", export 72) and SkyLight
// colour. Both JSON files are hash-pinned; any mismatch refuses the source light. What is source:
// sun rotation, sun colour, sky colour. What is inferred: the existing 90/255 ambient + 190/255
// direct split (the prior camera-light exposure) and luminance-normalised display-space tints.
// No shadows, baked lightmaps, intensity units or Unreal shading equations are reproduced.
static class SourceLighting
{
 public const string SunSha256="5dfebfa3e97a1647213dcd344294dbcd3e5c233a670576b4c5096d1e9f9f4fd8";
 public const string SkySha256="b43a98802b6a563a49c0757b8b8694cfc7657744b41b3e0c05b91e046c791cb0";
 public sealed record Light(Vector3D SunDirectionNative,double Pitch,double Yaw,double Roll,(float R,float G,float B) SunTint,(float R,float G,float B) SkyTint,string SunHex,string SkyHex);
 public static string Folder=>Path.Combine(AppContext.BaseDirectory,"source-lighting");
 static (float,float,float) Tint(JsonElement color)
 {
  double r=color.GetProperty("R").GetInt32()/255d,g=color.GetProperty("G").GetInt32()/255d,b=color.GetProperty("B").GetInt32()/255d;
  var luminance=.2126*r+.7152*g+.0722*b;if(luminance<=0)throw new InvalidDataException("Source light colour is black.");
  return ((float)(r/luminance),(float)(g/luminance),(float)(b/luminance));
 }
 public static Light Load()
 {
  var sunPath=Path.Combine(Folder,"Pitt_Lighting-Sun-LightComponent0.json");var skyPath=Path.Combine(Folder,"Pitt_Lighting-SkyLightComponent0.json");
  if(ProjectSession.Hash(sunPath)!=SunSha256||ProjectSession.Hash(skyPath)!=SkySha256)throw new InvalidDataException("Recovered source lighting changed.");
  using var sun=JsonDocument.Parse(File.ReadAllText(sunPath));using var sky=JsonDocument.Parse(File.ReadAllText(skyPath));
  var s=sun.RootElement;var k=sky.RootElement;
  if(s.GetProperty("Type").GetString()!="DirectionalLightComponent"||s.GetProperty("Outer").GetProperty("ObjectName").GetString()!="DirectionalLight'Pitt_Lighting:PersistentLevel.Sun'"||
     k.GetProperty("Type").GetString()!="SkyLightComponent")throw new InvalidDataException("Recovered source lighting is not the Pitt sun/sky pair.");
  var p=s.GetProperty("Properties");var rotation=p.GetProperty("RelativeRotation");
  double pitch=rotation.GetProperty("Pitch").GetDouble(),yaw=rotation.GetProperty("Yaw").GetDouble(),roll=rotation.GetProperty("Roll").GetDouble();
  // UE rotator forward (left-handed, Z up), then the scene's established (x,-y,z) mapping. Roll does not move a directional light's axis.
  double pr=pitch*Math.PI/180,yr=yaw*Math.PI/180;var forward=new Vector3D(Math.Cos(pr)*Math.Cos(yr),-(Math.Cos(pr)*Math.Sin(yr)),Math.Sin(pr));forward.Normalize();
  if(forward.Z>=0)throw new InvalidDataException("Recovered sun does not point downward.");
  var kp=k.GetProperty("Properties");
  return new(forward,pitch,yaw,roll,Tint(p.GetProperty("LightColor")),Tint(kp.GetProperty("LightColor")),p.GetProperty("LightColor").GetProperty("Hex").GetString()!,kp.GetProperty("LightColor").GetProperty("Hex").GetString()!);
 }
}
