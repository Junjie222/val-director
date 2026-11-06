using System.Text.Json;
namespace ValorantMvm;

// CPU-only: safe while the editor is running. Does not create a GL context or touch preview files.
static class WhiteWorldReflectionVerification
{
 internal static void Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new List<string>();
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException(label);checks.Add(label);}
  var names=new[]{"WhiteWorldReflectionAmount","WhiteWorldReflectionSoftness"};
  var props=names.Select(n=>typeof(CompositionSettings).GetProperty(n)).ToArray();
  Require(props.All(p=>p is not null),"Reflection controls exist in composition settings");
  var defaults=new CompositionSettings();var original=CompositionState.Merge(null,defaults);
  Require(names.All(n=>!original.TryGetProperty(n,out _)),"Unused controls preserve project field compatibility");
  var settings=new CompositionSettings();props[0]!.SetValue(settings,.65);props[1]!.SetValue(settings,.2);settings.Validate();
  var json=CompositionState.Merge(null,settings);var restored=CompositionState.Read(json)!;
  Require(props.Select(p=>(double)p!.GetValue(restored)!).SequenceEqual(new[]{.65,.2}),"Project composition save/reopen retains both controls");
  using(var preset=JsonDocument.Parse(LookPresets.Serialize(PresetKind.Look,"Glossy floor",settings))){var values=preset.RootElement.GetProperty("Values");Require(values.GetProperty(names[0]).GetDouble()==.65&&values.GetProperty(names[1]).GetDouble()==.2,"Look preset contains both authored reflection controls");}
  using(var preset=JsonDocument.Parse(LookPresets.Serialize(PresetKind.Look,"Original",defaults)))Require(names.All(n=>!preset.RootElement.GetProperty("Values").TryGetProperty(n,out _)),"Default Look preset omits unused reflection controls");
  foreach(var p in props)foreach(var invalid in new[]{-.01,1.01,double.NaN,double.PositiveInfinity}){
   var s=new CompositionSettings();p!.SetValue(s,invalid);var rejected=false;try{s.Validate();}catch(InvalidDataException){rejected=true;}
   Require(rejected,p.Name+" rejects "+invalid);
  }
  File.WriteAllText(Path.Combine(output,"cpu-checks.json"),JsonSerializer.Serialize(checks,new JsonSerializerOptions{WriteIndented=true}));
 }
 internal static void ShaderContracts(string source,string output)
 {
  var text=File.ReadAllText(source);var checks=new List<string>();
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException(label);checks.Add(label);}
  Require(text.Contains("bounce==0&&whiteWorldHit&&uWhiteWorldReflectionAmount>0.0&&uMaxBounces>0&&ng.z>0.65"),"Coat is gated to camera-visible upward world surfaces and available bounce transport");
  Require(text.Contains("vec3 wh=ggxHalf(ng,V,wa);vec3 wl=reflect(-V,wh)")&&text.Contains("o=po;d=wl;continue;"),"Reflection direction enters existing scene traversal, rather than a shadow or screen-space substitute");
  Require(text.Contains("c=c*(1.0-whiteWorldReflection)+max(vec3(0.0),fog(radiance,firstHit)-fog(vec3(0.0),firstHit))"),"Reflected RGB is combined after the white-map luminance treatment, with fog added once");
  Require(text.Contains("if(bounce==0||whiteWorldReflection<=0.0)whiteWorldHit=false"),"Reflected translucent surfaces preserve the white floor classification while disabled coats retain prior behaviour");
  Require(text.Contains("uWhiteWorldReflectionSoftness\"),(float)lens.WhiteWorldReflectionSoftness")&&text.Contains("mix(0.04,0.8,uWhiteWorldReflectionSoftness)"),"Authored softness reaches the GGX roughness lobe");
  File.WriteAllText(Path.Combine(output,"shader-contracts.json"),JsonSerializer.Serialize(checks,new JsonSerializerOptions{WriteIndented=true}));
 }
}
