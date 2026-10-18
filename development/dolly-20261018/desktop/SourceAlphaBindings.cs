using System.Text.Json;

namespace ValorantMvm;

// 82 scene materials that the glTF export marks OPAQUE (so the importer forces alpha to 255) although the recovered
// material instance is Masked (46, cutout at its OpacityMaskClipValue) or Translucent (36, blended with the embedded
// texture alpha). GPU path only; the WPF fallback keeps its opaque brushes. Hash-pinned manifest and MI files.
// Inferred: texture alpha as the translucent opacity (MI opacity scalars such as Opacity_Near/Far are not applied).
static class SourceAlphaBindings
{
 public const string ManifestSha256="f6b2515b8dbee1b6e26b78811b43e501881404e0b21c3776cc2abaadad36932a";
 public sealed record Binding(bool Translucent,float Clip);
 static IReadOnlyDictionary<string,Binding>? loaded;
 public static IReadOnlyDictionary<string,Binding> Load()
 {
  if(loaded is not null)return loaded;
  var folder=Path.Combine(AppContext.BaseDirectory,"source-alpha");var manifest=Path.Combine(folder,"source-alpha-bindings.json");
  if(ProjectSession.Hash(manifest)!=ManifestSha256)throw new InvalidDataException("Source alpha binding manifest changed.");
  using var json=JsonDocument.Parse(File.ReadAllText(manifest));var root=json.RootElement;
  if(root.GetProperty("SceneSha256").GetString()!=ReplayClip.ExpectedSceneSha256)throw new InvalidDataException("Source alpha bindings target a different scene.");
  var result=new Dictionary<string,Binding>(StringComparer.Ordinal);
  foreach(var item in root.GetProperty("Bindings").EnumerateArray())
  {
   var name=item.GetProperty("Material").GetString()!;var file=item.GetProperty("MaterialFile").GetString()!;
   if(file!=Path.GetFileName(file)||Path.IsPathRooted(file))throw new InvalidDataException($"Source alpha file name refused: {file}.");
   var path=Path.Combine(folder,file);if(ProjectSession.Hash(path)!=item.GetProperty("MaterialSha256").GetString())throw new InvalidDataException($"Recovered material parameters changed: {name}.");
   var translucent=item.GetProperty("Mode").GetString() switch{"Masked"=>false,"Translucent"=>true,var m=>throw new InvalidDataException($"Unknown alpha mode {m}.")};
   var clip=item.GetProperty("Clip").GetDouble();
   using var mi=JsonDocument.Parse(File.ReadAllText(path));var p=mi.RootElement.GetProperty("Parameters");
   var miClip=p.GetProperty("Properties").GetProperty("BasePropertyOverrides").GetProperty("OpacityMaskClipValue").GetDouble();
   if(p.GetProperty("BlendMode").GetInt32()!=(translucent?2:1)||Math.Abs(miClip-clip)>1e-9||clip is <=0 or >=1)throw new InvalidDataException($"Recovered alpha binding no longer matches its material: {name}.");
   if(!result.TryAdd(name,new(translucent,(float)clip)))throw new InvalidDataException($"Duplicate alpha binding {name}.");
  }
  if(result.Count!=82)throw new InvalidDataException("Source alpha manifest is incomplete.");
  return loaded=result;
 }
}
