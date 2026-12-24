// TexTool (mapkit): image checks for the material-binding stage, decoded with the same WPF/WIC PNG decoder the Studio uses
// (BitmapDecoder, PreservePixelFormat, then Bgra32). Reads local files only; every output path must be new.
// Usage: TexTool <command> <job.json> <new-report.json>
//  match  items [{key, small:{png}|{glb,image}, big:png}]: the source ("big") reduced to the small image's size and compared,
//         as the texture pass's TextureMatchAudit: integer factors -> its exact box mean; other factors -> exact area average
//         (fractional pixel coverage). Reports mean/max RGB and mean alpha difference, the same with the source RGB
//         premultiplied by its alpha (diagnoses a resize that premultiplied data alpha), and the source alpha minimum.
//  alpha  items [{key, png}|{key, glb, image}]: size, whether the decoded frame carries alpha, alpha min/mean, fractions below
//         85 / partial, per-channel RGB mean/min/max.
//  mask   items [{key, png, dst, max}]: the alpha channel, resized as Pillow's Image.resize(BILINEAR) does for an "L" image
//         (two-pass separable triangle filter with its fixed-point rounding) to (max,max) when square, else
//         (min(max,w),min(max,h)), when its larger edge exceeds max; written as a Gray8 PNG (WPF encoder).
//  normal items [{key, png, dst}]: a DirectX normal map as glTF wants it: green inverted, opaque, everything else as it is; Bgra32 PNG,
//         at most 4096 pixels a side.
//  mark   items [{key, dst, max, tint:[r,g,b], strength, colour:png|null, mask:{png, channel, srgb}|null}]: the picture of a wall mark as one
//         straight-alpha Bgra32 PNG. Colour = the colour picture (white without one) times the tint, both as the game multiplies them:
//         linear. Cover = one channel (R, G, B or A) of the mask picture, read as sRGB when the game does, times strength; without a mask, the colour picture's alpha.
//         Reduced by whole-pixel area averages weighted by cover, longest side at most max. Reports the mean and largest cover.
// Nothing here changes a source file.
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class Program
{
 static string Sha(byte[] d)=>Convert.ToHexString(SHA256.HashData(d)).ToLowerInvariant();
 sealed record Img(int W,int H,byte[] Bgra,bool FrameHasAlpha);
 static Img Decode(byte[] bytes)
 {
  using var s=new MemoryStream(bytes,false);var frame=BitmapDecoder.Create(s,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
  var hasAlpha=frame.Format==PixelFormats.Bgra32||frame.Format==PixelFormats.Pbgra32||frame.Format==PixelFormats.Prgba64||frame.Format==PixelFormats.Rgba64||frame.Format==PixelFormats.Indexed8||frame.Format==PixelFormats.Indexed4||frame.Format==PixelFormats.Indexed2||frame.Format==PixelFormats.Indexed1;
  BitmapSource b=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);int w=b.PixelWidth,h=b.PixelHeight;var px=new byte[w*h*4];b.CopyPixels(px,w*4,0);return new(w,h,px,hasAlpha);
 }
 static readonly Dictionary<string,(JsonDocument Doc,byte[] Raw,int Bin)> glbs=new(StringComparer.OrdinalIgnoreCase);
 static byte[] GlbImage(string path,int image)
 {
  lock(glbs)
  {
   if(!glbs.TryGetValue(path,out var g))
   {
    var raw=File.ReadAllBytes(path);if(BitConverter.ToUInt32(raw,0)!=0x46546C67)throw new InvalidDataException("not a GLB: "+path);var jl=BitConverter.ToInt32(raw,12);
    g=(JsonDocument.Parse(new ReadOnlyMemory<byte>(raw,20,jl)),raw,20+jl+8);glbs[path]=g;
   }
   var root=g.Doc.RootElement;var view=root.GetProperty("bufferViews")[root.GetProperty("images")[image].GetProperty("bufferView").GetInt32()];
   var offset=g.Bin+(view.TryGetProperty("byteOffset",out var o)?o.GetInt32():0);return g.Raw.AsSpan(offset,view.GetProperty("byteLength").GetInt32()).ToArray();
  }
 }
 static byte[] Source(JsonElement e)=>e.ValueKind==JsonValueKind.String?File.ReadAllBytes(e.GetString()!):e.TryGetProperty("png",out var p)?File.ReadAllBytes(p.GetString()!):GlbImage(e.GetProperty("glb").GetString()!,e.GetProperty("image").GetInt32());
 // Exact area weights of source pixels [x*f,(x+1)*f) for each output column (sum = f).
 static (int First,double[] W)[] Area(int src,int dst)
 {
  var f=(double)src/dst;var rows=new (int,double[])[dst];
  for(var o=0;o<dst;o++){double a=o*f,b=(o+1)*f;var first=(int)Math.Floor(a);var last=Math.Min(src-1,(int)Math.Ceiling(b)-1);var w=new double[last-first+1];for(var i=first;i<=last;i++)w[i-first]=Math.Max(0,Math.Min(b,i+1)-Math.Max(a,i));rows[o]=(first,w);}
  return rows;
 }
 static object Match(JsonElement item)
 {
  var key=item.GetProperty("key").GetString();var small=Decode(Source(item.GetProperty("small")));var big=Decode(Source(item.GetProperty("big")));
  int sw=small.W,sh=small.H,bw=big.W,bh=big.H;var bigAlphaMin=255;for(var i=3;i<big.Bgra.Length;i+=4)bigAlphaMin=Math.Min(bigAlphaMin,big.Bgra[i]);
  if(bw*bh<sw*sh)return new{Key=key,Status="not_larger",Small=new[]{sw,sh},Big=new[]{bw,bh},BigAlphaMin=bigAlphaMin};
  if((double)bw/sw is var fx&&(double)bh/sh is var fy&&Math.Abs(fx/fy-1)>0.02)return new{Key=key,Status="aspect_mismatch",Small=new[]{sw,sh},Big=new[]{bw,bh},BigAlphaMin=bigAlphaMin};
  double sumRgb=0,sumA=0,maxRgb=0,sumPre=0,sumAw=0,sumAwW=0;var count=0;string method;
  if(bw%sw==0&&bh%sh==0&&bw/sw==bh/sh)
  {
   method=bw==sw?"identity":"box";var f=bw/sw;
   for(var y=0;y<sh;y++)for(var x=0;x<sw;x++)
   {
    var acc=new double[4];double p0=0,p1=0,p2=0;for(var yy=0;yy<f;yy++)for(var xx=0;xx<f;xx++){var k=((y*f+yy)*bw+(x*f+xx))*4;for(var c=0;c<4;c++)acc[c]+=big.Bgra[k+c];var a=big.Bgra[k+3]/255d;p0+=big.Bgra[k]*a;p1+=big.Bgra[k+1]*a;p2+=big.Bgra[k+2]*a;}
    var j=(y*sw+x)*4;double d=0;for(var c=0;c<3;c++)d+=Math.Abs(acc[c]/(f*f)-small.Bgra[j+c]);d/=3;sumRgb+=d;maxRgb=Math.Max(maxRgb,d);sumA+=Math.Abs(acc[3]/(f*f)-small.Bgra[j+3]);
    sumPre+=(Math.Abs(p0/(f*f)-small.Bgra[j])+Math.Abs(p1/(f*f)-small.Bgra[j+1])+Math.Abs(p2/(f*f)-small.Bgra[j+2]))/3;count++;
    AlphaWeighted(acc[3],p0,p1,p2,small.Bgra,j,ref sumAw,ref sumAwW);
   }
  }
  else
  {
   method="area";var cols=Area(bw,sw);var rowsW=Area(bh,sh);double fxy=(double)bw/sw*((double)bh/sh);
   for(var y=0;y<sh;y++)for(var x=0;x<sw;x++)
   {
    var (y0,wy)=rowsW[y];var (x0,wx)=cols[x];var acc=new double[4];double p0=0,p1=0,p2=0;
    for(var iy=0;iy<wy.Length;iy++)for(var ix=0;ix<wx.Length;ix++){var w=wy[iy]*wx[ix];if(w<=0)continue;var k=((y0+iy)*bw+(x0+ix))*4;for(var c=0;c<4;c++)acc[c]+=big.Bgra[k+c]*w;var a=big.Bgra[k+3]/255d*w;p0+=big.Bgra[k]*a;p1+=big.Bgra[k+1]*a;p2+=big.Bgra[k+2]*a;}
    var j=(y*sw+x)*4;double d=0;for(var c=0;c<3;c++)d+=Math.Abs(acc[c]/fxy-small.Bgra[j+c]);d/=3;sumRgb+=d;maxRgb=Math.Max(maxRgb,d);sumA+=Math.Abs(acc[3]/fxy-small.Bgra[j+3]);
    sumPre+=(Math.Abs(p0/fxy-small.Bgra[j])+Math.Abs(p1/fxy-small.Bgra[j+1])+Math.Abs(p2/fxy-small.Bgra[j+2]))/3;count++;
    AlphaWeighted(acc[3],p0,p1,p2,small.Bgra,j,ref sumAw,ref sumAwW);
   }
  }
  return new{Key=key,Status="compared",Method=method,Small=new[]{sw,sh},Big=new[]{bw,bh},MeanRgbDiff=Math.Round(sumRgb/count,3),MaxRgbDiff=Math.Round(maxRgb,1),MeanAlphaDiff=Math.Round(sumA/count,3),
   MeanRgbDiffIfPremultiplied=Math.Round(sumPre/count,3),MeanRgbDiffAlphaWeighted=sumAwW>0?Math.Round(sumAw/sumAwW,3):(double?)null,BigAlphaMin=bigAlphaMin,SmallFrameHasAlpha=small.FrameHasAlpha};
 }
 // A resize that premultiplies, filters and un-premultiplies (Pillow on RGBA): colour = sum(w a rgb) / sum(w a), 0 where nothing is
 // covered. Compared where the small image is visible: each pixel's RGB difference weighted by its own alpha.
 static void AlphaWeighted(double alphaSum,double p0,double p1,double p2,byte[] small,int j,ref double sum,ref double weight)
 {
  var aw=alphaSum/255d;double c0=aw>0?p0/aw:0,c1=aw>0?p1/aw:0,c2=aw>0?p2/aw:0;var ea=small[j+3]/255d;
  sum+=ea*(Math.Abs(c0-small[j])+Math.Abs(c1-small[j+1])+Math.Abs(c2-small[j+2]))/3;weight+=ea;
 }
 static object Alpha(JsonElement item)
 {
  var img=Decode(Source(item.TryGetProperty("png",out var p)?p:item));int n=img.W*img.H,min=255;long sum=0;int below=0,partial=0;var ch=new long[3];var cmin=new[]{255,255,255};var cmax=new int[3];
  for(var i=0;i<n;i++){var a=img.Bgra[i*4+3];min=Math.Min(min,a);sum+=a;if(a<85)below++;if(a>16&&a<240)partial++;for(var c=0;c<3;c++){var v=img.Bgra[i*4+2-c];ch[c]+=v;cmin[c]=Math.Min(cmin[c],v);cmax[c]=Math.Max(cmax[c],v);}}
  return new{Key=item.GetProperty("key").GetString(),Width=img.W,Height=img.H,FrameHasAlpha=img.FrameHasAlpha,AlphaMin=min,AlphaMean=Math.Round((double)sum/n,1),FracBelow85=Math.Round((double)below/n,3),FracPartial=Math.Round((double)partial/n,3),
   Rgb=Enumerable.Range(0,3).Select(c=>new{Mean=Math.Round((double)ch[c]/n,1),Min=cmin[c],Max=cmax[c]}).ToArray()};
 }
 // ---- Pillow Image.resize(BILINEAR) for one 8-bit channel (Resample.c: precompute_coeffs, normalize_coeffs_8bpc, two passes)
 const int PrecisionBits=32-8-2;
 static (int[] Bounds,int[] K,int KSize) Coeffs(int inSize,int outSize)
 {
  double scale=(double)inSize/outSize,filterscale=Math.Max(1.0,scale),support=1.0*filterscale;var ksize=(int)Math.Ceiling(support)*2+1;
  var bounds=new int[outSize*2];var kk=new int[outSize*ksize];var k=new double[ksize];
  for(var xx=0;xx<outSize;xx++)
  {
   double center=(xx+0.5)*scale,ww=0,ss=1.0/filterscale;var xmin=(int)(center-support+0.5);if(xmin<0)xmin=0;var xmax=(int)(center+support+0.5);if(xmax>inSize)xmax=inSize;xmax-=xmin;
   for(var x=0;x<xmax;x++){var t=Math.Abs((x+xmin-center+0.5)*ss);var w=t<1.0?1.0-t:0.0;k[x]=w;ww+=w;}
   for(var x=0;x<xmax;x++)if(ww!=0.0)k[x]/=ww;
   for(var x=0;x<ksize;x++){var v=x<xmax?k[x]:0;kk[xx*ksize+x]=v<0?(int)(-0.5+v*(1<<PrecisionBits)):(int)(0.5+v*(1<<PrecisionBits));}
   bounds[xx*2]=xmin;bounds[xx*2+1]=xmax;
  }
  return (bounds,kk,ksize);
 }
 static byte Clip8(int v){var s=v>>PrecisionBits;return (byte)(s<0?0:s>255?255:s);}
 static byte[] PillowBilinear(byte[] src,int w,int h,int ow,int oh)
 {
  bool needH=ow!=w,needV=oh!=h;var (bh,kh,ksh)=Coeffs(w,ow);var (bv,kv,ksv)=Coeffs(h,oh);var cur=src;int cw=w,chh=h;
  if(needH)
  {
   var first=bv[0];var last=bv[oh*2-2]+bv[oh*2-1];for(var i=0;i<oh;i++)bv[i*2]-=first;var tmpH=last-first;var tmp=new byte[ow*tmpH];
   for(var yy=0;yy<tmpH;yy++)for(var xx=0;xx<ow;xx++){int xmin=bh[xx*2],xmax=bh[xx*2+1];var ss=1<<(PrecisionBits-1);for(var x=0;x<xmax;x++)ss+=cur[(yy+first)*cw+x+xmin]*kh[xx*ksh+x];tmp[yy*ow+xx]=Clip8(ss);}
   cur=tmp;cw=ow;chh=tmpH;
  }
  if(needV)
  {
   var o=new byte[cw*oh];
   for(var yy=0;yy<oh;yy++){int ymin=bv[yy*2],ymax=bv[yy*2+1];for(var xx=0;xx<cw;xx++){var ss=1<<(PrecisionBits-1);for(var y=0;y<ymax;y++)ss+=cur[(y+ymin)*cw+xx]*kv[yy*ksv+y];o[yy*cw+xx]=Clip8(ss);}}
   cur=o;chh=oh;
  }
  return cur;
 }
 static object Mask(JsonElement item)
 {
  var img=Decode(File.ReadAllBytes(item.GetProperty("png").GetString()!));var max=item.GetProperty("max").GetInt32();var dst=item.GetProperty("dst").GetString()!;
  if(File.Exists(dst))throw new IOException("mask output exists: "+dst);
  var a=new byte[img.W*img.H];for(var i=0;i<a.Length;i++)a[i]=img.Bgra[i*4+3];int ow=img.W,oh=img.H;
  if(Math.Max(img.W,img.H)>max){if(img.W==img.H)ow=oh=max;else{ow=Math.Min(max,img.W);oh=Math.Min(max,img.H);}a=PillowBilinear(a,img.W,img.H,ow,oh);}
  var bmp=BitmapSource.Create(ow,oh,96,96,PixelFormats.Gray8,null,a,ow);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
  Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dst))!);using(var fs=new FileStream(dst,FileMode.CreateNew,FileAccess.Write))enc.Save(fs);
  return new{Key=item.GetProperty("key").GetString(),Source=new[]{img.W,img.H},Size=new[]{ow,oh},Max=a.Max(),Mean=Math.Round(a.Average(x=>(double)x),2),PixelSha256=Sha(a),Dst=dst,Sha256=Sha(File.ReadAllBytes(dst))};
 }
 static object Normal(JsonElement item)
 {
  var source=item.GetProperty("png").GetString()!;var dst=item.GetProperty("dst").GetString()!;if(File.Exists(dst))throw new IOException("normal output exists: "+dst);
  var img=Decode(File.ReadAllBytes(source));if(img.W>4096||img.H>4096)throw new InvalidDataException("normal map is larger than 4096 pixels");
  for(var i=0;i<img.Bgra.Length;i+=4){img.Bgra[i+1]=(byte)(255-img.Bgra[i+1]);img.Bgra[i+3]=255;}
  var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(img.W,img.H,96,96,PixelFormats.Bgra32,null,img.Bgra,img.W*4)));
  using(var fs=new FileStream(dst,FileMode.CreateNew,FileAccess.Write))enc.Save(fs);
  return new{Key=item.GetProperty("key").GetString(),Size=new[]{img.W,img.H},PixelSha256=Sha(img.Bgra),Dst=dst};
 }
 static double Linear(double c)=>c<=0.04045?c/12.92:Math.Pow((c+0.055)/1.055,2.4);
 static byte Srgb(double c){c=Math.Clamp(c,0,1);return (byte)Math.Round(255*(c<=0.0031308?c*12.92:1.055*Math.Pow(c,1/2.4)-0.055));}
 static object Mark(JsonElement item)
 {
  var dst=item.GetProperty("dst").GetString()!;if(File.Exists(dst))throw new IOException("mark output exists: "+dst);
  static JsonElement? Some(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind!=JsonValueKind.Null?v:null;
  var colour=Some(item,"colour") is { } cp?Decode(File.ReadAllBytes(cp.GetString()!)):null;var mask=Some(item,"mask") is { } mp?Decode(File.ReadAllBytes(mp.GetProperty("png").GetString()!)):null;
  if(colour is null&&mask is null)throw new InvalidDataException("a mark needs a picture");
  var channel=mask is null?3:"BGRA".IndexOf(item.GetProperty("mask").GetProperty("channel").GetString()!,StringComparison.Ordinal);if(channel<0)throw new InvalidDataException("channel is R, G, B or A");
  var tint=item.GetProperty("tint").EnumerateArray().Select(v=>v.GetDouble()).ToArray();var strength=item.GetProperty("strength").GetDouble();var max=item.GetProperty("max").GetInt32();
  var shape=mask is null||colour is not null&&(long)colour.W*colour.H>(long)mask.W*mask.H?colour!:mask;var s=Math.Min(1.0,(double)max/Math.Max(shape.W,shape.H));int w=Math.Max(1,(int)Math.Round(shape.W*s)),h=Math.Max(1,(int)Math.Round(shape.H*s));
  var linear=new double[256];for(var i=0;i<256;i++)linear[i]=Linear(i/255d);
  var seen=new double[256];var curved=mask is not null&&channel!=3&&item.GetProperty("mask").GetProperty("srgb").GetBoolean();for(var i=0;i<256;i++)seen[i]=curved?linear[i]:i/255d;
  var cover=mask??colour!;var cx=Area(cover.W,w);var cy=Area(cover.H,h);var ox=colour is null?null:Area(colour.W,w);var oy=colour is null?null:Area(colour.H,h);
  var px=new byte[w*h*4];double sum=0;var most=0;
  for(var y=0;y<h;y++)for(var x=0;x<w;x++)
  {
   double a=0,n=0;var (y0,wy)=cy[y];var (x0,wx)=cx[x];
   for(var iy=0;iy<wy.Length;iy++)for(var ix=0;ix<wx.Length;ix++){var k=wy[iy]*wx[ix];a+=k*seen[cover.Bgra[((y0+iy)*cover.W+x0+ix)*4+channel]];n+=k;}
   a=Math.Clamp(a/n*strength,0,1);double r=1,g=1,b=1;
   if(colour is not null)
   {
    double cr=0,cg=0,cb=0,cn=0;(y0,wy)=oy![y];(x0,wx)=ox![x];
    for(var iy=0;iy<wy.Length;iy++)for(var ix=0;ix<wx.Length;ix++){var j=((y0+iy)*colour.W+x0+ix)*4;var k=wy[iy]*wx[ix]*(mask is null?colour.Bgra[j+3]/255d+1e-4:1);cb+=k*linear[colour.Bgra[j]];cg+=k*linear[colour.Bgra[j+1]];cr+=k*linear[colour.Bgra[j+2]];cn+=k;}
    r=cr/cn;g=cg/cn;b=cb/cn;
   }
   var o=(y*w+x)*4;px[o]=Srgb(b*tint[2]);px[o+1]=Srgb(g*tint[1]);px[o+2]=Srgb(r*tint[0]);px[o+3]=(byte)Math.Round(255*a);sum+=a;most=Math.Max(most,px[o+3]);
  }
  Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dst))!);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,px,w*4)));
  using(var fs=new FileStream(dst,FileMode.CreateNew,FileAccess.Write))enc.Save(fs);
  return new{Key=item.GetProperty("key").GetString(),Size=new[]{w,h},MeanCover=Math.Round(sum/(w*h),4),MostCover=most,PixelSha256=Sha(px),Dst=dst,Sha256=Sha(File.ReadAllBytes(dst))};
 }
 // ---- compare a written mask (or any gray PNG) with a reference PNG on decoded Gray8 pixels
 static object Gray(JsonElement item)
 {
  static byte[] G(string p,out int w,out int h){using var s=File.OpenRead(p);BitmapSource f=BitmapDecoder.Create(s,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];if(f.Format!=PixelFormats.Gray8)f=new FormatConvertedBitmap(f,PixelFormats.Gray8,null,0);w=f.PixelWidth;h=f.PixelHeight;var px=new byte[w*h];f.CopyPixels(px,w,0);return px;}
  var a=G(item.GetProperty("a").GetString()!,out var aw,out var ah);var b=G(item.GetProperty("b").GetString()!,out var bw,out var bh);
  if(aw!=bw||ah!=bh)return new{Key=item.GetProperty("key").GetString(),Equal=false,SizeA=new[]{aw,ah},SizeB=new[]{bw,bh}};
  var diff=0;var max=0;for(var i=0;i<a.Length;i++){var d=Math.Abs(a[i]-b[i]);if(d>0)diff++;max=Math.Max(max,d);}
  return new{Key=item.GetProperty("key").GetString(),Equal=diff==0,Size=new[]{aw,ah},DifferentPixels=diff,MaxDiff=max,PixelSha256A=Sha(a),PixelSha256B=Sha(b)};
 }
 [STAThread]
 static int Main(string[] args)
 {
  if(args.Length!=3||args[0] is not("match" or "alpha" or "mask" or "gray" or "normal" or "mark")){Console.Error.WriteLine("usage: TexTool match|alpha|mask|gray|normal|mark <job.json> <new-report.json>");return 2;}
  if(File.Exists(args[2])){Console.Error.WriteLine("report exists; refusing");return 2;}
  using var job=JsonDocument.Parse(File.ReadAllBytes(args[1]));var items=job.RootElement.GetProperty("items").EnumerateArray().ToArray();var results=new object[items.Length];var errors=0;
  Parallel.For(0,items.Length,new ParallelOptions{MaxDegreeOfParallelism=Math.Max(1,Environment.ProcessorCount/2)},i=>
  {
   try{results[i]=args[0] switch{"match"=>Match(items[i]),"alpha"=>Alpha(items[i]),"mask"=>Mask(items[i]),"normal"=>Normal(items[i]),"mark"=>Mark(items[i]),_=>Gray(items[i])};}
   catch(Exception e){Interlocked.Increment(ref errors);results[i]=new{Key=items[i].TryGetProperty("key",out var k)?k.GetString():null,Status="error",Error=e.GetBaseException().Message};}
  });
  var tmp=args[2]+".partial";File.WriteAllText(tmp,JsonSerializer.Serialize(new{Schema="mapkit-textool/1",Command=args[0],Items=results.Length,Errors=errors,Results=results},new JsonSerializerOptions{WriteIndented=true}));File.Move(tmp,args[2]);
  Console.WriteLine($"{args[0]}: {results.Length} items, {errors} errors");return errors==0?0:1;
 }
}
