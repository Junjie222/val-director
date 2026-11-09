using System.Text.Json;

namespace ValorantMvm;

// Recovered Pitt_Lighting ExponentialHeightFog4 (the map's only height fog). Hash-pinned. Source values:
// density, height falloff, max opacity, start distance, fog and directional inscattering colours, fog height.
// The shading is an analytic exponential height-fog line integral (density and falloff /1000 per cm, exp2 form),
// matching the exported data's units. Directional inscattering exponent 4 and start 10,000 cm are the engine's
// documented defaults, because the export omits them.
// The Ares fog shader itself is not recovered.
static class SourceFog
{
 public const string FogSha256="14d7cfa6d666028cec4cec4322bdf8e29fac1858a9be2b36ed9cd7ba62ff9ba2";
 public sealed record Fog(double Density,double HeightFalloff,double MaxOpacity,double StartDistanceCm,double FogHeightCm,(float R,float G,float B) Inscattering,(float R,float G,float B) Directional,string InscatteringHex,string DirectionalHex)
 {public const double DirectionalExponent=4,DirectionalStartCm=10000;public (float R,float G,float B) InscatteringLinear {get;init;}public (float R,float G,float B) DirectionalLinear {get;init;}}
 static (float,float,float) Display(string hex)=>(Convert.ToInt32(hex[..2],16)/255f,Convert.ToInt32(hex[2..4],16)/255f,Convert.ToInt32(hex[4..6],16)/255f);
 static (float,float,float) Linear(System.Text.Json.JsonElement c)=>((float)c.GetProperty("R").GetDouble(),(float)c.GetProperty("G").GetDouble(),(float)c.GetProperty("B").GetDouble());
 public static Fog Load()=>Load(ReplayPacks.Pitt);
 // The map pack's "fog" layer (built-in Pitt: the file above); the component must belong to the layer's named fog actor ("outer").
 public static Fog Load(MapPack map)
 {
  var layer=map.Layer("fog")??throw new InvalidDataException("This map has no recovered height fog.");var path=layer.Path;
  if(ProjectSession.Hash(path)!=layer.Sha256)throw new InvalidDataException("Recovered height fog changed.");
  using var json=JsonDocument.Parse(File.ReadAllText(path));var root=json.RootElement;
  if(root.GetProperty("Type").GetString()!="ExponentialHeightFogComponent"||root.GetProperty("Outer").GetProperty("ObjectName").GetString()!=layer.Text("outer"))
   throw new InvalidDataException(map.BuiltIn?"Recovered fog is not the Pitt height fog.":"Recovered fog is not this map's height fog.");
  var p=root.GetProperty("Properties");var a=p.GetProperty("FogInscatteringLuminance").GetProperty("Hex").GetString();var d=p.GetProperty("DirectionalInscatteringLuminance").GetProperty("Hex").GetString();
  if(a is not {Length:>=6}||d is not {Length:>=6})throw new InvalidDataException("Recovered fog colour is invalid.");
  return new(p.GetProperty("FogDensity").GetDouble(),p.GetProperty("FogHeightFalloff").GetDouble(),p.GetProperty("FogMaxOpacity").GetDouble(),p.GetProperty("StartDistance").GetDouble(),
   p.GetProperty("RelativeLocation").GetProperty("Z").GetDouble(),Display(a),Display(d),a,d){InscatteringLinear=Linear(p.GetProperty("FogInscatteringLuminance")),DirectionalLinear=Linear(p.GetProperty("DirectionalInscatteringLuminance"))};
 }
}
