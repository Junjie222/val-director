using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// 284 scene materials whose GLB base colour (mostly 256 px) is a reduced copy of a recovered source PNG: the PNG
// box-downscaled to the GLB size differs by <= 4/255 mean RGB (texture-match.json). The GPU path uses the source PNG
// (capped at 1024 px by 2x box halving) with the importer's own tint/alpha rules. Hash-pinned manifest and files.
static class SourceTextureBindings
{
 public const string ManifestSha256="98866d10d9c6ab94c61a157a31d9f59c080fdfcea1f5ce5b8a58b9f59aea2db2";
 public const string ColourManifestSha256="18d76485703f75ce9699139763b73f0039e55dbbda9b2d24ae402583153e1011";
 public const string AlphaTextureManifestSha256="8d7632852330cb7017acccd49b00ef98131ce6bbc54948bee2539cd2e0283a69";
 public sealed record Texture(int Width,int Height,byte[] Bgra);
 sealed record Bound(IReadOnlyDictionary<string,string> FileByMaterial,IReadOnlyDictionary<string,string> Hashes,IReadOnlyDictionary<string,string> Paths);
 static readonly Dictionary<MapPack,Bound> bound=new(ReferenceEqualityComparer.Instance);
 public static IReadOnlyDictionary<string,string> Materials()=>Materials(ReplayPacks.Pitt);
 // The map pack's "textures", "colour" and "alpha_textures" layers (built-in Pitt: 284 / 455 / 88 bindings); cached per map.
 public static IReadOnlyDictionary<string,string> Materials(MapPack map)=>Bind(map).FileByMaterial;
 static Bound Bind(MapPack pack)
 {
  lock(bound)if(bound.TryGetValue(pack,out var cached))return cached;
  var layer=pack.Layer("textures");var manifest=layer?.Path;
  if(manifest is null||!File.Exists(manifest)){var none=new Bound(new Dictionary<string,string>(),new Dictionary<string,string>(),new Dictionary<string,string>());lock(bound)bound[pack]=none;return none;}
  if(ProjectSession.Hash(manifest)!=layer!.Sha256)throw new InvalidDataException("Source texture manifest changed.");
  using var json=JsonDocument.Parse(File.ReadAllText(manifest));
  if(json.RootElement.GetProperty("SceneSha256").GetString()!=pack.SceneSha256)throw new InvalidDataException("Source textures target a different scene.");
  var map=new Dictionary<string,string>(StringComparer.Ordinal);var hashes=new Dictionary<string,string>(StringComparer.Ordinal);
  foreach(var b in json.RootElement.GetProperty("Bindings").EnumerateArray())
  {
   var file=b.GetProperty("File").GetString()!;if(file!=Path.GetFileName(file)||Path.IsPathRooted(file))throw new InvalidDataException($"Source texture file name refused: {file}.");
   map.Add(b.GetProperty("Material").GetString()!,file);var h=b.GetProperty("Sha256").GetString()!;if(hashes.TryGetValue(file,out var k)&&k!=h)throw new InvalidDataException($"Conflicting hashes for {file}.");hashes[file]=h;
  }
  if(map.Count!=layer.Count(-1))throw new InvalidDataException("Source texture manifest is incomplete.");
  var paths=hashes.Keys.ToDictionary(file=>file,file=>Path.Combine(layer.Folder,file),StringComparer.Ordinal);
  // The old RGBA/Lanczos export premultiplied RGB by an alpha channel that opaque
  // source materials use as data. Restore verified original colour, without
  // changing the scene, material alpha roles or lighting.
  var colourLayer=pack.Layer("colour");var colour=colourLayer?.Path;
  if(Environment.GetEnvironmentVariable("MVM_SOURCE_COLOUR_OFF")!="1"&&colour is not null&&File.Exists(colour))
  {
   if(ProjectSession.Hash(colour)!=colourLayer!.Sha256)throw new InvalidDataException("Source colour manifest changed.");
   using var corrected=JsonDocument.Parse(File.ReadAllBytes(colour));var c=corrected.RootElement;
   if(c.GetProperty("SceneSha256").GetString()!=pack.SceneSha256||c.GetProperty("Bindings").GetArrayLength()!=colourLayer.Count(-1))throw new InvalidDataException("Source colour targets a different scene or is incomplete.");
   foreach(var b in c.GetProperty("Bindings").EnumerateArray())
   {
    var file=b.GetProperty("File").GetString()!;var hash=b.GetProperty("Sha256").GetString()!;
    if(file!=Path.GetFileName(file)||Path.IsPathRooted(file)||b.GetProperty("EffectiveBlendMode").GetInt32()!=0||b.GetProperty("IsTranslucent").GetBoolean())throw new InvalidDataException("Source colour is not an approved opaque texture.");
    if(hashes.TryGetValue(file,out var existing)&&existing!=hash)throw new InvalidDataException("Source colour file identity conflicts.");
    hashes[file]=hash;paths[file]=Path.Combine(colourLayer.Folder,file);map[b.GetProperty("Material").GetString()!]=file;
   }
  }
  // Alpha-aware source colours use a separate dataset: never weaken the opaque-only
  // correction above or turn source mask/transmittance data into an opaque texture.
  var alphaLayer=pack.Layer("alpha_textures");var alphaTextures=alphaLayer?.Path;
  if(Environment.GetEnvironmentVariable("MVM_SOURCE_SURFACE_ALPHA_OFF")!="1"&&alphaTextures is not null&&File.Exists(alphaTextures))
  {
   if(ProjectSession.Hash(alphaTextures)!=alphaLayer!.Sha256)throw new InvalidDataException("Source alpha texture manifest changed.");
   using var restored=JsonDocument.Parse(File.ReadAllBytes(alphaTextures));var a=restored.RootElement;
   if(a.GetProperty("SceneSha256").GetString()!=pack.SceneSha256||a.GetProperty("Bindings").GetArrayLength()!=alphaLayer.Count(-1))throw new InvalidDataException("Source alpha textures target a different scene or are incomplete.");
   var alphaRoles=pack.Has("alpha")?SourceAlphaBindings.Load(pack):new Dictionary<string,SourceAlphaBindings.Binding>();var seen=new HashSet<string>(StringComparer.Ordinal);
   foreach(var b in a.GetProperty("Bindings").EnumerateArray())
   {
    var name=b.GetProperty("Material").GetString()!;var file=b.GetProperty("File").GetString()!;var hash=b.GetProperty("Sha256").GetString()!;var mode=b.GetProperty("EffectiveBlendMode").GetInt32();
    if(!seen.Add(name)||mode is not(1 or 2)||file!=Path.GetFileName(file)||Path.IsPathRooted(file))throw new InvalidDataException("Source alpha texture is not an approved nonopaque source material.");
    // OPAQUE glTF exports must have their recovered alpha role, including both new
    // paintings. A missing companion manifest must fail instead of exposing a rectangle.
    if(b.GetProperty("Provenance").EnumerateArray().Any(p=>p.GetProperty("GlbAlphaMode").GetString()=="OPAQUE")&&
       (!alphaRoles.TryGetValue(name,out var role)||role.Translucent!=(mode==2)))throw new InvalidDataException("Source texture is missing its recovered alpha binding: "+name);
    if(hashes.TryGetValue(file,out var existing)&&existing!=hash)throw new InvalidDataException("Source alpha texture file identity conflicts.");
    hashes[file]=hash;paths[file]=Path.Combine(alphaLayer.Folder,file);map[name]=file;
   }
  }
  var result=new Bound(map,hashes,paths);lock(bound)bound[pack]=result;return result;
 }
 // Decodes every bound file once, verifying its hash; returns BGRA at <= 1024 px.
 // WIC and the first BGRA copy both hold the original resolution. Keep one full-size
 // decode active so large maps do not multiply these temporary buffers by CPU count.
 public static IReadOnlyDictionary<string,Texture> DecodeAll()=>DecodeAll(ReplayPacks.Pitt);
 public static IReadOnlyDictionary<string,Texture> DecodeAll(MapPack pack)=>DecodeAll(pack,skipUnavailable:false);
 internal static IReadOnlyDictionary<string,Texture> DecodeForStartup(MapPack pack)=>DecodeAll(pack,skipUnavailable:true);
 static IReadOnlyDictionary<string,Texture> DecodeAll(MapPack pack,bool skipUnavailable)
 {
  var result=new Dictionary<string,Texture>(StringComparer.Ordinal);
  VisitDecoded(pack,result.Add,skipUnavailable);
  return result;
 }
 internal static void VisitDecoded(MapPack pack,Action<string,Texture> visit,bool skipUnavailable)
 {
  var bindings=Bind(pack);
  foreach(var file in bindings.FileByMaterial.Values.Distinct(StringComparer.Ordinal))
  {
   Texture decoded;
   try{decoded=DecodeFile(file,bindings.Paths[file],bindings.Hashes[file]);}
   catch(Exception error)when(skipUnavailable&&!pack.BuiltIn&&error is
    (IOException or InvalidDataException or UnauthorizedAccessException or FormatException or NotSupportedException))
   {
    System.Diagnostics.Trace.TraceWarning("{0} source texture {1} is unavailable. {2}",pack.Codename,file,error.Message);
    continue;
   }
   visit(file,decoded);
  }
 }
 static Texture DecodeFile(string file,string path,string pin)
 {
  using var stream=File.OpenRead(path);
  if(Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant()!=pin)throw new InvalidDataException($"Source texture changed: {file}.");
  stream.Position=0;
  var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
  BitmapSource bitmap=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);int w=bitmap.PixelWidth,h=bitmap.PixelHeight;var px=new byte[w*h*4];bitmap.CopyPixels(px,w*4,0);
  while(w>1024||h>1024){int nw=Math.Max(1,w/2),nh=Math.Max(1,h/2);var next=new byte[nw*nh*4];for(var y=0;y<nh;y++)for(var x=0;x<nw;x++)for(var c=0;c<4;c++){int x0=x*2,y0=y*2,x1=Math.Min(w-1,x0+1),y1=Math.Min(h-1,y0+1);next[(y*nw+x)*4+c]=(byte)((px[(y0*w+x0)*4+c]+px[(y0*w+x1)*4+c]+px[(y1*w+x0)*4+c]+px[(y1*w+x1)*4+c]+2)/4);}px=next;w=nw;h=nh;}
  return new(w,h,px);
 }
}
