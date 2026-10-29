using System.Text.Json;

namespace ValorantMvm;

// 82 scene materials that the glTF export marks OPAQUE (so the importer forces alpha to 255) although the recovered
// material instance is Masked (46, cutout at its OpacityMaskClipValue) or Translucent (36, blended with the embedded
// texture alpha). GPU path only; the WPF fallback keeps its opaque brushes. Hash-pinned manifest and MI files.
// Inferred: texture alpha as the translucent opacity (MI opacity scalars such as Opacity_Near/Far are not applied).
static class SourceAlphaBindings
{
 public const string ManifestSha256="f6b2515b8dbee1b6e26b78811b43e501881404e0b21c3776cc2abaadad36932a";
 public const string AdditionalManifestSha256="617348ffec0e5a9dc70a13159ecd6c83e00a076735d0ce0cf2da5f9967ea9201";
 public sealed record Binding(bool Translucent,float Clip);
 static readonly Dictionary<MapPack,IReadOnlyDictionary<string,Binding>> loaded=new(ReferenceEqualityComparer.Instance);
 public static IReadOnlyDictionary<string,Binding> Load()=>Load(ReplayPacks.Pitt);
 // The map pack's "alpha" layer (built-in Pitt: 82 bindings plus the four approved additional Pitt overrides); cached per map.
 public static IReadOnlyDictionary<string,Binding> Load(MapPack map)
 {
  lock(loaded)if(loaded.TryGetValue(map,out var cached))return cached;
  var layer=map.Layer("alpha")??throw new InvalidDataException("This map has no recovered alpha bindings.");var folder=layer.Folder;var manifest=layer.Path;
  if(ProjectSession.Hash(manifest)!=layer.Sha256)throw new InvalidDataException("Source alpha binding manifest changed.");
  using var json=JsonDocument.Parse(File.ReadAllText(manifest));var root=json.RootElement;
  if(root.GetProperty("SceneSha256").GetString()!=map.SceneSha256)throw new InvalidDataException("Source alpha bindings target a different scene.");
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
  if(result.Count!=layer.Count(-1))throw new InvalidDataException("Source alpha manifest is incomplete.");
  // These four source overrides were omitted by the original candidate audit. Their
  // GLB materials are OPAQUE, while their recovered MIs explicitly override Masked.
  // Retain the existing 82 bindings and add only independently pinned source roles.
  // A map pack may carry its own "additional" part (same per-binding rule; Pitt's four-name approval list applies to Pitt only).
  var extraLayer=map.BuiltIn?null:map.Layer("alpha","additional");var additional=extraLayer?.Path??Path.Combine(folder,"source-alpha-additional-bindings.json");
  if((map.BuiltIn||extraLayer is not null)&&Environment.GetEnvironmentVariable("MVM_SOURCE_SURFACE_ALPHA_OFF")!="1"&&File.Exists(additional))
  {
   if(ProjectSession.Hash(additional)!=(extraLayer?.Sha256??AdditionalManifestSha256))throw new InvalidDataException("Additional source alpha manifest changed.");
   using var extra=JsonDocument.Parse(File.ReadAllBytes(additional));var e=extra.RootElement;
   if(e.GetProperty("SceneSha256").GetString()!=map.SceneSha256||e.GetProperty("Bindings").GetArrayLength()!=(extraLayer?.Count(-1)??4))throw new InvalidDataException("Additional source alpha targets a different scene or is incomplete.");
   foreach(var item in e.GetProperty("Bindings").EnumerateArray())
   {
    var name=item.GetProperty("Material").GetString()!;var file=item.GetProperty("MaterialFile").GetString()!;var clip=item.GetProperty("Clip").GetSingle();
    if(map.BuiltIn&&name is not("Decal_1_M0_DefPathAMural_MI1" or "SignageArt_0_M1_CeilingPaintingAMask_MI1" or "Tree_0_M0_BougainveliiaCanopy_MI" or "SignageArt_0_M1_Ginjinha_MI")||file!=Path.GetFileName(file)||Path.IsPathRooted(file)||item.GetProperty("Mode").GetString()!="Masked"||clip is <=0 or >=1)throw new InvalidDataException("Additional alpha binding is not an approved masked source material.");
    var path=Path.Combine(Path.GetDirectoryName(additional)!,file);if(ProjectSession.Hash(path)!=item.GetProperty("MaterialSha256").GetString())throw new InvalidDataException("Additional source alpha material changed: "+name);
    using var mi=JsonDocument.Parse(File.ReadAllBytes(path));var p=mi.RootElement.GetProperty("Parameters");var overrides=p.GetProperty("Properties").GetProperty("BasePropertyOverrides");
    if(p.GetProperty("BlendMode").GetInt32()!=1||p.GetProperty("IsTranslucent").GetBoolean()||overrides.GetProperty("BlendMode").GetString()!="EBlendMode::BLEND_Masked"||Math.Abs(overrides.GetProperty("OpacityMaskClipValue").GetSingle()-clip)>1e-6f)throw new InvalidDataException("Additional source alpha no longer matches its recovered masked role: "+name);
    if(!result.TryAdd(name,new(false,clip)))throw new InvalidDataException("Duplicate additional alpha binding: "+name);
   }
  }
  lock(loaded)loaded[map]=result;return result;
 }
}
