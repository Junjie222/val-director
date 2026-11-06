using System.Text.Json;
namespace ValorantMvm;

static class SourceColourVerification
{
 internal static void Run(string output)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Use a new colour verification file.");
  var checks=new List<string>();void Check(bool okay,string text){if(!okay)throw new InvalidDataException(text);checks.Add(text);}
  var root=AppContext.BaseDirectory;using var old=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"source-textures","source-texture-bindings.json")));using var corrected=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"source-colour","source-colour-bindings.json")));
  var bindings=corrected.RootElement.GetProperty("Bindings").EnumerateArray().ToArray();var map=SourceTextureBindings.Materials();
  var alphaTexturePath=Path.Combine(root,"source-alpha-textures","source-alpha-texture-bindings.json");
  using var alphaTextureJson=File.Exists(alphaTexturePath)?JsonDocument.Parse(File.ReadAllBytes(alphaTexturePath)):null;
  var alphaTextures=alphaTextureJson?.RootElement.GetProperty("Bindings").EnumerateArray().ToArray()??[];
  Check(ProjectSession.Hash(Path.Combine(root,"source-colour","source-colour-bindings.json"))==SourceTextureBindings.ColourManifestSha256,"Correction manifest keeps its independently verified source identity.");
  Check(bindings.Length==455&&bindings.All(b=>map.TryGetValue(b.GetProperty("Material").GetString()!,out var file)&&file==b.GetProperty("File").GetString()),"All 455 verified opaque source colours replace the damaged intermediate bindings.");
  var names=bindings.Select(b=>b.GetProperty("Material").GetString()!).ToHashSet(StringComparer.Ordinal);
  var alphaNames=alphaTextures.Select(b=>b.GetProperty("Material").GetString()!).ToHashSet(StringComparer.Ordinal);
  foreach(var b in old.RootElement.GetProperty("Bindings").EnumerateArray())if(!names.Contains(b.GetProperty("Material").GetString()!)&&!alphaNames.Contains(b.GetProperty("Material").GetString()!))Check(map[b.GetProperty("Material").GetString()!]==b.GetProperty("File").GetString(),"Uncorrected original texture binding stays intact: "+b.GetProperty("Material").GetString());
  var pixels=SourceTextureBindings.DecodeAll();
  foreach(var name in new[]{"Plaster_M0_WallPeelingLargeStoneCathedral_MI","Plaster_M0_WallPeelingLargeStoneA_MI","Prop_0_VendingMachineB_MI"})
  {
   Check(names.Contains(name),"Exact reported surface has a source-colour binding: "+name);var texture=pixels[map[name]];var alphaZero=0;double hiddenRgb=0;for(var i=0;i<texture.Bgra.Length;i+=4)if(texture.Bgra[i+3]==0){alphaZero++;hiddenRgb+=(texture.Bgra[i]+texture.Bgra[i+1]+texture.Bgra[i+2])/3d;}
   Check(alphaZero>0&&hiddenRgb/alphaZero>30,"Opaque source RGB remains visible beneath its data alpha after runtime decoding: "+name);
  }
  Check(bindings.All(b=>b.GetProperty("EffectiveBlendMode").GetInt32()==0&&!b.GetProperty("IsTranslucent").GetBoolean()),"The correction never changes masked or translucent material roles.");
  if(alphaTextureJson is not null)
  {
   Check(ProjectSession.Hash(alphaTexturePath)==SourceTextureBindings.AlphaTextureManifestSha256&&alphaTextures.Length==88,"All 88 nonopaque source textures retain their independently verified identities.");
   Check(!alphaNames.Overlaps(names)&&alphaTextures.All(b=>b.GetProperty("EffectiveBlendMode").GetInt32()is 1 or 2),"Opaque colour restoration and alpha-aware restoration keep separate source material roles.");
   Check(alphaTextures.All(b=>map.TryGetValue(b.GetProperty("Material").GetString()!,out var file)&&file==b.GetProperty("File").GetString()),"Runtime uses original source RGBA for every approved nonopaque material.");
   var roles=SourceAlphaBindings.Load();Check(roles.Count==86,"The original 82 alpha roles and four omitted masked materials are present.");
   foreach(var b in new[]{"Decal_1_M0_DefPathAMural_MI1","SignageArt_0_M1_CeilingPaintingAMask_MI1"})
   {
    Check(roles.TryGetValue(b,out var role)&&!role.Translucent&&Math.Abs(role.Clip-.3333f)<1e-6f,"Exact reported painting retains its source masked cutoff: "+b);
    var texture=pixels[map[b]];var zero=0;var painted=0;
    for(var i=3;i<texture.Bgra.Length;i+=4){if(texture.Bgra[i]==0)zero++;if(texture.Bgra[i]/255f>=role!.Clip)painted++;}
    Check(zero>texture.Width*texture.Height/5&&painted>texture.Width*texture.Height/5,"Painting texture retains both a discarded background and visible painted region: "+b);
    var kept=GltfScene.TintLikeImport(texture.Bgra,System.Numerics.Vector4.One,SharpGLTF.Schema2.AlphaMode.OPAQUE,.5f,true);
    var forced=GltfScene.TintLikeImport(texture.Bgra,System.Numerics.Vector4.One,SharpGLTF.Schema2.AlphaMode.OPAQUE,.5f,false);
    var keptZero=0;var forcedZero=0;for(var i=3;i<kept.Length;i+=4){if(kept[i]==0)keptZero++;if(forced[i]==0)forcedZero++;}
    Check(keptZero==zero&&forcedZero==0,"Recovered GPU alpha path preserves the native empty area that the old opaque path exposed: "+b);
   }
  }
  File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=true,Checks=checks,CorrectedMaterials=455,AlphaAwareMaterials=alphaTextures.Length,SourceFiles=pixels.Count,Scope="Actual runtime binding and straight-channel image decode; scene GPU A/B is verified separately. Source mask-power formulas remain unreproduced."},new JsonSerializerOptions{WriteIndented=true}));
 }
}
