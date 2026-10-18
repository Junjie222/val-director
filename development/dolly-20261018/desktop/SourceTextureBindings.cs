using System.Collections.Concurrent;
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
 public sealed record Texture(int Width,int Height,byte[] Bgra);
 static IReadOnlyDictionary<string,string>? fileByMaterial;
 public static IReadOnlyDictionary<string,string> Materials()
 {
  if(fileByMaterial is not null)return fileByMaterial;
  var manifest=Path.Combine(AppContext.BaseDirectory,"source-textures","source-texture-bindings.json");
  if(!File.Exists(manifest))return fileByMaterial=new Dictionary<string,string>();
  if(ProjectSession.Hash(manifest)!=ManifestSha256)throw new InvalidDataException("Source texture manifest changed.");
  using var json=JsonDocument.Parse(File.ReadAllText(manifest));
  if(json.RootElement.GetProperty("SceneSha256").GetString()!=ReplayClip.ExpectedSceneSha256)throw new InvalidDataException("Source textures target a different scene.");
  var map=new Dictionary<string,string>(StringComparer.Ordinal);var hashes=new Dictionary<string,string>(StringComparer.Ordinal);
  foreach(var b in json.RootElement.GetProperty("Bindings").EnumerateArray())
  {
   var file=b.GetProperty("File").GetString()!;if(file!=Path.GetFileName(file)||Path.IsPathRooted(file))throw new InvalidDataException($"Source texture file name refused: {file}.");
   map.Add(b.GetProperty("Material").GetString()!,file);var h=b.GetProperty("Sha256").GetString()!;if(hashes.TryGetValue(file,out var k)&&k!=h)throw new InvalidDataException($"Conflicting hashes for {file}.");hashes[file]=h;
  }
  if(map.Count!=284)throw new InvalidDataException("Source texture manifest is incomplete.");
  Hashes=hashes;return fileByMaterial=map;
 }
 static IReadOnlyDictionary<string,string> Hashes=new Dictionary<string,string>();
 // Decodes every bound file once (parallel), verifying its hash; returns BGRA at <= 1024 px.
 public static IReadOnlyDictionary<string,Texture> DecodeAll()
 {
  var files=Materials().Values.Distinct(StringComparer.Ordinal).ToArray();var result=new ConcurrentDictionary<string,Texture>(StringComparer.Ordinal);var errors=new ConcurrentBag<string>();
  Parallel.ForEach(files,new ParallelOptions{MaxDegreeOfParallelism=Math.Max(1,Environment.ProcessorCount/2)},file=>
  {
   var path=Path.Combine(AppContext.BaseDirectory,"source-textures",file);if(ProjectSession.Hash(path)!=Hashes[file]){errors.Add($"Source texture changed: {file}.");return;}
   using var stream=File.OpenRead(path);var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
   BitmapSource bitmap=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);int w=bitmap.PixelWidth,h=bitmap.PixelHeight;var px=new byte[w*h*4];bitmap.CopyPixels(px,w*4,0);
   while(w>1024||h>1024){int nw=Math.Max(1,w/2),nh=Math.Max(1,h/2);var next=new byte[nw*nh*4];for(var y=0;y<nh;y++)for(var x=0;x<nw;x++)for(var c=0;c<4;c++){int x0=x*2,y0=y*2,x1=Math.Min(w-1,x0+1),y1=Math.Min(h-1,y0+1);next[(y*nw+x)*4+c]=(byte)((px[(y0*w+x0)*4+c]+px[(y0*w+x1)*4+c]+px[(y1*w+x0)*4+c]+px[(y1*w+x1)*4+c]+2)/4);}px=next;w=nw;h=nh;}
   result[file]=new(w,h,px);
  });
  if(!errors.IsEmpty)throw new InvalidDataException(string.Join(" ",errors.Take(3)));
  return result;
 }
}
