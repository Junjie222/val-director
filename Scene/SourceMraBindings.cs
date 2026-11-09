using System.Collections.Concurrent;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// 353 recovered opaque material instances whose JSON binds an MRA (PM_SpecularMasks) texture with top
// specular masks. Channel order R=metallic, G=roughness, B=AO is inferred from channel statistics, not from
// a recovered shader. MI roughness/specular scalars are deliberately not applied (formulas not recovered).
// Every file is hash-pinned via the manifest; maps above 1024 px are 2x box-downsampled deterministically.
// A pack binding may name "MraParameter" ("MRA A".."MRA D") for a two-layer blend MI whose exporter top-level textures mix layers
// (PM_Diffuse from one layer, PM_SpecularMasks from the other): it is accepted only when that layer's "Diffuse X" is the MI's
// PM_Diffuse and "MRA X" is the bound texture, so colour and MRA come from one layer. The built-in Pitt manifest names none.
static class SourceMraBindings
{
 public const string ManifestSha256="80892dc8893c71c391e640494f82e3654f08f374906601c4fbda43e876e11c4d";
 public sealed record Texture(string File,int Width,int Height,byte[] Rgb);
 public sealed record Set(IReadOnlyDictionary<string,string> FileByMaterial,IReadOnlyDictionary<string,Texture> Textures);
 public static string Folder=>Path.Combine(AppContext.BaseDirectory,"source-mra");
 static string Safe(string folder,string file)
 {
  if(file.Length==0||Path.IsPathRooted(file)||file!=Path.GetFileName(file))throw new InvalidDataException($"Source MRA file name refused: {file}.");
  return Path.Combine(folder,file);
 }
 public static Set Load()=>Load(ReplayPacks.Pitt);
 // The map pack's "mra" layer (built-in Pitt: 353 bindings); the manifest's SceneSha256 must be the map's scene.
 public static Set Load(MapPack map)
 {
  var layer=map.Layer("mra")??throw new InvalidDataException("This map has no recovered MRA bindings.");var manifest=layer.Path;var folder=layer.Folder;string Safe(string file)=>SourceMraBindings.Safe(folder,file);
  if(ProjectSession.Hash(manifest)!=layer.Sha256)throw new InvalidDataException("Source MRA binding manifest changed.");
  using var json=JsonDocument.Parse(File.ReadAllText(manifest));var root=json.RootElement;
  if(root.GetProperty("SceneSha256").GetString()!=map.SceneSha256)throw new InvalidDataException("Source MRA bindings target a different scene.");
  var byMaterial=new Dictionary<string,string>(StringComparer.Ordinal);var files=new Dictionary<string,string>(StringComparer.Ordinal);var checks=new List<(string Path,string Hash,string Name,string Mra,string? Param)>();
  foreach(var item in root.GetProperty("Bindings").EnumerateArray())
  {
   var name=item.GetProperty("Material").GetString()!;var file=item.GetProperty("MraFile").GetString()!;var hash=item.GetProperty("MraSha256").GetString()!;
   if(!byMaterial.TryAdd(name,file))throw new InvalidDataException($"Duplicate MRA binding {name}.");
   if(files.TryGetValue(file,out var known)&&known!=hash)throw new InvalidDataException($"Conflicting hashes for {file}.");files[file]=hash;
   checks.Add((Safe(item.GetProperty("MaterialFile").GetString()!),item.GetProperty("MaterialSha256").GetString()!,name,item.GetProperty("Mra").GetString()!,item.TryGetProperty("MraParameter",out var mp)?mp.GetString():null));
  }
  if(byMaterial.Count!=layer.Count(-1))throw new InvalidDataException("Source MRA manifest is incomplete.");
  var errors=new ConcurrentBag<string>();
  Parallel.ForEach(checks,c=>
  {
   if(ProjectSession.Hash(c.Path)!=c.Hash){errors.Add($"Recovered material parameters changed: {c.Name}.");return;}
   using var mi=JsonDocument.Parse(File.ReadAllText(c.Path));var t=mi.RootElement.GetProperty("Textures");var p=mi.RootElement.GetProperty("Parameters");
   var mra=t.TryGetProperty("MRA",out var m)?m.GetString():t.TryGetProperty("PM_SpecularMasks",out var s)?s.GetString():null;
   if(c.Param is not null)mra=c.Param is "MRA A" or "MRA B" or "MRA C" or "MRA D"&&t.TryGetProperty(c.Param,out var layerMra)&&t.TryGetProperty("Diffuse "+c.Param[^1],out var layerDiffuse)&&t.TryGetProperty("PM_Diffuse",out var top)&&layerDiffuse.GetString()==top.GetString()?layerMra.GetString():null;
   if(mra!=c.Mra||p.GetProperty("BlendMode").GetInt32()!=0||!p.GetProperty("HasTopSpecularMasks").GetBoolean())errors.Add($"Recovered MRA binding no longer meets the rule: {c.Name}.");
  });
  var textures=new ConcurrentDictionary<string,Texture>(StringComparer.Ordinal);
  // Decode original-resolution WIC/BGRA buffers serially; the retained pixels and
  // exact box-halving rule are unchanged, without a CPU-count-sized memory spike.
  Parallel.ForEach(files,new ParallelOptions{MaxDegreeOfParallelism=1},f=>
  {
   var path=Safe(f.Key);if(ProjectSession.Hash(path)!=f.Value){errors.Add($"Recovered MRA texture changed: {f.Key}.");return;}
   using var stream=File.OpenRead(path);
   var frame=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
   if(frame.PixelWidth is <2 or >4096||frame.PixelHeight is <2 or >4096){errors.Add($"MRA texture size refused: {f.Key}.");return;}
   BitmapSource bitmap=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);
   int w=bitmap.PixelWidth,h=bitmap.PixelHeight;var bgra=new byte[w*h*4];bitmap.CopyPixels(bgra,w*4,0);
   while(w>1024||h>1024)
   {
    int nw=Math.Max(1,w/2),nh=Math.Max(1,h/2);var next=new byte[nw*nh*4];
    for(var y=0;y<nh;y++)for(var x=0;x<nw;x++)for(var c=0;c<4;c++)
    {int x0=x*2,y0=y*2,x1=Math.Min(w-1,x0+1),y1=Math.Min(h-1,y0+1);next[(y*nw+x)*4+c]=(byte)((bgra[(y0*w+x0)*4+c]+bgra[(y0*w+x1)*4+c]+bgra[(y1*w+x0)*4+c]+bgra[(y1*w+x1)*4+c]+2)/4);}
    bgra=next;w=nw;h=nh;
   }
   var rgb=new byte[w*h*3];for(var i=0;i<w*h;i++){rgb[i*3]=bgra[i*4+2];rgb[i*3+1]=bgra[i*4+1];rgb[i*3+2]=bgra[i*4];}
   textures[f.Key]=new(f.Key,w,h,rgb);
  });
  if(!errors.IsEmpty)throw new InvalidDataException(string.Join(" ",errors.Order().Take(3)));
  return new(byMaterial,new Dictionary<string,Texture>(textures,StringComparer.Ordinal));
 }
}
