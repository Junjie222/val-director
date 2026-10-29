using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Developer audit: --audit-texture-match <candidates.json> <task-root> <new.json>. For each candidate it box-downscales
// the exported source PNG to the GLB's embedded base-colour size and compares RGB/alpha, to prove the GLB image is a
// reduced copy of that texture before the hi-res file may replace it. Reads local files only.
static class TextureMatchAudit
{
 static byte[] Bgra(BitmapSource source,out int w,out int h)
 {
  BitmapSource b=source.Format==PixelFormats.Bgra32?source:new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);w=b.PixelWidth;h=b.PixelHeight;var px=new byte[w*h*4];b.CopyPixels(px,w*4,0);return px;
 }
 static BitmapSource Decode(Stream s)=>BitmapDecoder.Create(s,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
 public static void Run(string candidates,string root,string output)
 {
  if(File.Exists(output))throw new IOException("Audit output must be new.");
  var glbPath=Path.Combine(AppContext.BaseDirectory,"playback-data","B Site Replay Slice.glb");var glb=File.ReadAllBytes(glbPath);
  var jsonLength=BitConverter.ToInt32(glb,12);using var gltf=JsonDocument.Parse(new ReadOnlyMemory<byte>(glb,20,jsonLength));var binOffset=20+jsonLength+8;
  var images=gltf.RootElement.GetProperty("images");var views=gltf.RootElement.GetProperty("bufferViews");var textures=gltf.RootElement.GetProperty("textures");
  var byMaterial=new Dictionary<string,int>(StringComparer.Ordinal);
  foreach(var m in gltf.RootElement.GetProperty("materials").EnumerateArray())
   if(m.TryGetProperty("name",out var n)&&m.TryGetProperty("pbrMetallicRoughness",out var pbr)&&pbr.TryGetProperty("baseColorTexture",out var bc))byMaterial.TryAdd(n.GetString()!,textures[bc.GetProperty("index").GetInt32()].GetProperty("source").GetInt32());
  var results=new List<object>();
  using var doc=JsonDocument.Parse(File.ReadAllText(candidates));
  foreach(var row in doc.RootElement.EnumerateArray())
  {
   if(!row.TryGetProperty("export_png",out var exportPng))continue;var name=row.GetProperty("material").GetString()!;
   if(!byMaterial.TryGetValue(name,out var imageIndex))continue;
   try
   {
    var view=views[images[imageIndex].GetProperty("bufferView").GetInt32()];var offset=binOffset+(view.TryGetProperty("byteOffset",out var bo)?bo.GetInt32():0);
    var small=Bgra(Decode(new MemoryStream(glb,offset,view.GetProperty("byteLength").GetInt32(),false)),out var sw,out var sh);
    using var file=File.OpenRead(Path.Combine(root,exportPng.GetString()!));var big=Bgra(Decode(file),out var bw,out var bh);
    if(bw*bh<=sw*sh){results.Add(new{Material=name,Status="not_larger"});continue;}
    if(bw%sw!=0||bh%sh!=0||bw/sw!=bh/sh){results.Add(new{Material=name,Status="aspect_or_factor_mismatch",Small=new[]{sw,sh},Big=new[]{bw,bh}});continue;}
    var f=bw/sw;double sumRgb=0,sumA=0,maxRgb=0;var count=0;
    for(var y=0;y<sh;y++)for(var x=0;x<sw;x++)
    {
     var acc=new double[4];for(var yy=0;yy<f;yy++)for(var xx=0;xx<f;xx++){var k=((y*f+yy)*bw+(x*f+xx))*4;for(var c=0;c<4;c++)acc[c]+=big[k+c];}
     var j=(y*sw+x)*4;double d=0;for(var c=0;c<3;c++)d+=Math.Abs(acc[c]/(f*f)-small[j+c]);d/=3;sumRgb+=d;maxRgb=Math.Max(maxRgb,d);sumA+=Math.Abs(acc[3]/(f*f)-small[j+3]);count++;
    }
    results.Add(new{Material=name,Status="compared",Small=new[]{sw,sh},Big=new[]{bw,bh},MeanRgbDiff=Math.Round(sumRgb/count,3),MaxRgbDiff=Math.Round(maxRgb,1),MeanAlphaDiff=Math.Round(sumA/count,3),Export=exportPng.GetString(),ExportSha256=row.GetProperty("export_sha256").GetString()});
   }
   catch(Exception e){results.Add(new{Material=name,Status="error",Error=e.Message});}
  }
  File.WriteAllText(output,JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
 }
}
