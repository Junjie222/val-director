using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace ValorantMvm;

// Delivery formats. Movies stream through the bundled ffmpeg (Rec.709 matrix and tags); image sequences are written in-process.
// Display8 is the existing 8-bit gameplay/trace output. Display16 keeps the same display transform (tonemap, grade, sRGB) at 16 bits
// per channel. SceneLinear is the HDR buffer before tonemapping and grading (see docs/PRO_EXPORT.md for what each renderer stores).
enum ExportFormat{H264,H265,ProRes422HQ,ProRes4444,Png8,Png16,Exr}
enum FrameDepth{Display8,Display16,SceneLinear}
enum VideoRange{Limited,Full}

static class ExportFormats
{
 internal sealed record Info(ExportFormat Format,string Id,string Label,string Detail,string Extension,bool Movie,FrameDepth Depth,bool Alpha);
 internal static readonly Info[] All=[
  new(ExportFormat.H264,"h264","MP4 · H.264","8-bit 4:2:0 · Rec.709 · AAC audio",".mp4",true,FrameDepth.Display8,false),
  new(ExportFormat.H265,"h265","MP4 · H.265 10-bit","10-bit 4:2:0 Main 10 · Rec.709 · AAC audio",".mp4",true,FrameDepth.Display16,false),
  new(ExportFormat.ProRes422HQ,"prores422hq","QuickTime · ProRes 422 HQ","10-bit 4:2:2 · Rec.709 · PCM audio",".mov",true,FrameDepth.Display16,false),
  new(ExportFormat.ProRes4444,"prores4444","QuickTime · ProRes 4444","10-bit 4:4:4 + alpha · Rec.709 · PCM audio",".mov",true,FrameDepth.Display16,true),
  new(ExportFormat.Png8,"png","PNG sequence · 8-bit","sRGB · 8 bits per channel",".png",false,FrameDepth.Display8,false),
  new(ExportFormat.Png16,"png16","PNG sequence · 16-bit","sRGB · 16 bits per channel",".png",false,FrameDepth.Display16,true),
  new(ExportFormat.Exr,"exr","OpenEXR sequence · half float","Scene-linear Rec.709 radiance before tonemap and grade · ZIP",".exr",false,FrameDepth.SceneLinear,true)];
 internal static readonly ExportFormat[] Stills=[ExportFormat.Png8,ExportFormat.Png16,ExportFormat.Exr];
 internal static Info Of(ExportFormat format)=>All[(int)format];
 // What the chosen format holds as shown in Render (the legacy H.264 movie, MVM_MOVIE_LEGACY=1, is untagged BT.601). A raster (Fast)
 // EXR is linear but not all radiance: display-referred surfaces and the flat background are linearized display values.
 internal static string DetailOf(ExportFormat format,bool traced=true)=>format switch
 {
  ExportFormat.H264 when VideoEncoding.LegacyH264=>"8-bit 4:2:0 · legacy BT.601, untagged (MVM_MOVIE_LEGACY) · AAC audio",
   ExportFormat.Exr when !traced=>"Linear Rec.709 before tonemap and grade · Fast: display-referred surfaces and background are linearized, not radiance · ZIP",
  _=>Of(format).Detail
 };
 internal static ExportFormat? Parse(string? id)=>id is null?null:(All.FirstOrDefault(i=>i.Id==id)??throw new InvalidDataException("Unknown render format \""+id+"\".")).Format;
 internal static VideoRange? ParseRange(string? id)=>id switch{null=>null,"limited"=>VideoRange.Limited,"full"=>VideoRange.Full,_=>throw new InvalidDataException("Unknown video range \""+id+"\".")};
 internal static string RangeId(VideoRange range)=>range==VideoRange.Full?"full":"limited";
}

// One rendered frame at more than 8 bits. Rgba16: display-referred sRGB code values, straight alpha. Linear: scene-linear Rec.709
// radiance (exposure applied), premultiplied alpha. Both are RGBA, top-down. Opaque frames carry alpha 65535 / 1.0 everywhere.
sealed class DeepFrame
{
 public int Width {get;}public int Height {get;}public FrameDepth Depth {get;}public ushort[]? Rgba16 {get;}public float[]? Linear {get;}public bool Transparent {get;}
 DeepFrame(int width,int height,FrameDepth depth,ushort[]? rgba16,float[]? linear,bool transparent)
 {
  if(width<=0||height<=0)throw new ArgumentOutOfRangeException(nameof(width));var n=checked(width*height*4);
  if(depth==FrameDepth.Display16?rgba16?.Length!=n:depth==FrameDepth.SceneLinear?linear?.Length!=n:true)throw new ArgumentException("A deep frame needs one complete RGBA buffer of its own depth.");
  Width=width;Height=height;Depth=depth;Rgba16=rgba16;Linear=linear;Transparent=transparent;
 }
 public static DeepFrame Display(ushort[] rgba,int width,int height,bool transparent=false)=>new(width,height,FrameDepth.Display16,rgba,null,transparent);
 public static DeepFrame SceneLinear(float[] rgba,int width,int height,bool transparent=false)=>new(width,height,FrameDepth.SceneLinear,null,rgba,transparent);
 // Progress thumbnails only (point-sampled down to at most maxWidth): 16-bit rounds to 8 bits; scene-linear frames get the filmic
 // tonemap, so the thumbnail shows the final look rather than clipped radiance (approximate: no bloom or grade). Alpha over black.
 public (byte[] Bgra,int Width,int Height) PreviewBgra(int maxWidth=960)
 {
  var step=Math.Max(1,(Width+maxWidth-1)/maxWidth);var pw=Math.Max(1,Width/step);var ph=Math.Max(1,Height/step);var output=new byte[pw*ph*4];
  Parallel.For(0,ph,y=>
  {
   for(var x=0;x<pw;x++)
   {
    var i=(y*step*Width+x*step)*4;var o=(y*pw+x)*4;output[o+3]=255;
    if(Rgba16 is { } d){var a=d[i+3]/65535d;output[o]=(byte)((d[i+2]*a+128.5)/257);output[o+1]=(byte)((d[i+1]*a+128.5)/257);output[o+2]=(byte)((d[i]*a+128.5)/257);}
    else if(Linear is { } l){var c=FilmicTonemap.Map(Finite(l[i]),Finite(l[i+1]),Finite(l[i+2]));output[o]=(byte)Math.Round(c[2]*255);output[o+1]=(byte)Math.Round(c[1]*255);output[o+2]=(byte)Math.Round(c[0]*255);}
   }
  });
  return(output,pw,ph);
  static double Finite(float v)=>float.IsFinite(v)?Math.Max(0,v):0;
 }
 // Display16 → 8-bit BGRA with the same rounding as an 8-bit pipeline would quantize (for comparisons in checks).
 public byte[] QuantizedBgra()
 {
  var d=Rgba16??throw new InvalidOperationException("Only display frames quantize to 8 bits.");var output=new byte[Width*Height*4];
  for(var i=0;i<d.Length;i+=4){output[i]=Q(d[i+2]);output[i+1]=Q(d[i+1]);output[i+2]=Q(d[i]);output[i+3]=Q(d[i+3]);}return output;
  static byte Q(ushort v)=>(byte)((v*255+32767)/65535);
 }
}

// 16-bit PNG (RGB or RGBA, big-endian samples, adaptive row filters, zlib), tagged sRGB with matching gAMA/cHRM fallbacks.
static class Png16
{
 static readonly uint[] Crc=Enumerable.Range(0,256).Select(n=>{var c=(uint)n;for(var k=0;k<8;k++)c=(c&1)!=0?0xEDB88320u^(c>>1):c>>1;return c;}).ToArray();
 internal static uint Crc32(ReadOnlySpan<byte> data,uint crc=0xFFFFFFFFu){foreach(var b in data)crc=Crc[(crc^b)&0xFF]^(crc>>8);return crc;}
 static void Chunk(Stream s,string type,ReadOnlySpan<byte> data)
 {
  Span<byte> head=stackalloc byte[8];BinaryPrimitives.WriteInt32BigEndian(head,data.Length);Encoding.ASCII.GetBytes(type,head[4..]);s.Write(head);s.Write(data);
  var crc=Crc32(data,Crc32(head[4..]))^0xFFFFFFFFu;Span<byte> tail=stackalloc byte[4];BinaryPrimitives.WriteUInt32BigEndian(tail,crc);s.Write(tail);
 }
 public static byte[] Encode(ushort[] rgba,int width,int height,bool alpha)
 {
  ArgumentNullException.ThrowIfNull(rgba);if(width<=0||height<=0||rgba.Length!=checked(width*height*4))throw new ArgumentException("A 16-bit PNG needs one complete RGBA frame.");
  var channels=alpha?4:3;var bpp=channels*2;var stride=checked(width*bpp);
  // Bound row/filter scratch by width, retaining parallel filtering inside each small batch.
  // Slot zero carries the previous batch's last unfiltered row for PNG Up/Average/Paeth prediction.
  var batch=Math.Min(16,height);var rows=Enumerable.Range(0,batch+1).Select(_=>new byte[stride]).ToArray();
  var trials=Enumerable.Range(0,batch).Select(_=>new byte[stride]).ToArray();var filtered=new byte[checked(batch*(stride+1))];
  using var output=new MemoryStream();output.Write([137,80,78,71,13,10,26,10]);
  Span<byte> ihdr=stackalloc byte[13];BinaryPrimitives.WriteInt32BigEndian(ihdr,width);BinaryPrimitives.WriteInt32BigEndian(ihdr[4..],height);ihdr[8]=16;ihdr[9]=(byte)(alpha?6:2);Chunk(output,"IHDR",ihdr);
  Chunk(output,"sRGB",[0]);Span<byte> gama=stackalloc byte[4];BinaryPrimitives.WriteInt32BigEndian(gama,45455);Chunk(output,"gAMA",gama);
  Span<byte> chrm=stackalloc byte[32];int[] xy=[31270,32900,64000,33000,30000,60000,15000,6000];for(var i=0;i<8;i++)BinaryPrimitives.WriteInt32BigEndian(chrm[(i*4)..],xy[i]);Chunk(output,"cHRM",chrm);
  using(var packed=new MemoryStream())
  {
   using(var z=new ZLibStream(packed,CompressionLevel.Optimal,true))
   {
    for(var start=0;start<height;start+=batch)
    {
     var first=start;var count=Math.Min(batch,height-start);
     Parallel.For(0,count,j=>{var row=rows[j+1];for(int x=0,o=0,i=(first+j)*width*4;x<width;x++,i+=4)for(var c=0;c<channels;c++,o+=2)BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(o),rgba[i+c]);});
     Parallel.For(0,count,j=>Filter(rows[j+1],first+j>0?rows[j]:null,bpp,filtered.AsSpan(j*(stride+1),stride+1),trials[j]));
     z.Write(filtered,0,count*(stride+1));rows[count].CopyTo(rows[0],0);
    }
   }
   var data=packed.GetBuffer().AsSpan(0,(int)packed.Length);for(var o=0;o<data.Length;o+=1<<20)Chunk(output,"IDAT",data.Slice(o,Math.Min(1<<20,data.Length-o)));
  }
  Chunk(output,"IEND",[]);return output.ToArray();
 }
 // Each row picks the filter with the smallest sum of absolute signed residuals (the libpng heuristic).
 static void Filter(byte[] row,byte[]? prior,int bpp,Span<byte> output,Span<byte> trial)
 {
  var best=long.MaxValue;
  for(var type=0;type<5;type++)
  {
   long sum=0;
   for(var i=0;i<row.Length;i++)
   {
    int a=i>=bpp?row[i-bpp]:0,b=prior?[i]??0,c=i>=bpp&&prior is not null?prior[i-bpp]:0;
    var predicted=type switch{1=>a,2=>b,3=>(a+b)>>1,4=>Paeth(a,b,c),_=>0};var v=(byte)(row[i]-predicted);trial[i]=v;sum+=v<128?v:256-v;if(sum>=best)break;
   }
   if(sum<best){best=sum;output[0]=(byte)type;trial.CopyTo(output[1..]);}
  }
 }
 static int Paeth(int a,int b,int c){var p=a+b-c;var pa=Math.Abs(p-a);var pb=Math.Abs(p-b);var pc=Math.Abs(p-c);return pa<=pb&&pa<=pc?a:pb<=pc?b:c;}
}

// Scanline OpenEXR 2 (single part): HALF channels A,B,G,R, ZIP (16-line) compression, Rec.709/D65 chromaticities.
static class OpenExr
{
 public const int LinesPerBlock=16;
 public static ushort Half(float value){if(!float.IsFinite(value))value=float.IsPositiveInfinity(value)?65504:float.IsNegativeInfinity(value)?-65504:0;return BitConverter.HalfToUInt16Bits((Half)Math.Clamp(value,-65504f,65504f));}
 public static byte[] Encode(float[] rgba,int width,int height,IReadOnlyList<(string Name,string Value)>? strings=null)
 {
  ArgumentNullException.ThrowIfNull(rgba);if(width<=0||height<=0||rgba.Length!=checked(width*height*4))throw new ArgumentException("An EXR frame needs one complete RGBA buffer.");
  using var output=new MemoryStream();var w=new BinaryWriter(output);
  w.Write(20000630);w.Write(2);
  void Attribute(string name,string type,byte[] value){w.Write(Encoding.ASCII.GetBytes(name));w.Write((byte)0);w.Write(Encoding.ASCII.GetBytes(type));w.Write((byte)0);w.Write(value.Length);w.Write(value);}
  byte[] Bytes(Action<BinaryWriter> write){using var ms=new MemoryStream();using(var bw=new BinaryWriter(ms))write(bw);return ms.ToArray();}
  Attribute("channels","chlist",Bytes(b=>{foreach(var c in "ABGR"){b.Write((byte)c);b.Write((byte)0);b.Write(1);b.Write((byte)0);b.Write((byte)0);b.Write((byte)0);b.Write((byte)0);b.Write(1);b.Write(1);}b.Write((byte)0);}));
  Attribute("chromaticities","chromaticities",Bytes(b=>{foreach(var v in new[]{.64f,.33f,.30f,.60f,.15f,.06f,.3127f,.3290f})b.Write(v);}));
  Attribute("compression","compression",[3]);
  var box=Bytes(b=>{b.Write(0);b.Write(0);b.Write(width-1);b.Write(height-1);});Attribute("dataWindow","box2i",box);Attribute("displayWindow","box2i",box);
  Attribute("lineOrder","lineOrder",[0]);Attribute("pixelAspectRatio","float",BitConverter.GetBytes(1f));Attribute("screenWindowCenter","v2f",new byte[8]);Attribute("screenWindowWidth","float",BitConverter.GetBytes(1f));
  foreach(var (name,value) in (strings??[]).OrderBy(s=>s.Name,StringComparer.Ordinal)){if(name.Length is 0 or >31||name.Any(ch=>ch is <'!' or >'~'))throw new ArgumentException("EXR attribute names are short ASCII.");Attribute(name,"string",Encoding.UTF8.GetBytes(value));}
  w.Write((byte)0);
  var blocks=(height+LinesPerBlock-1)/LinesPerBlock;var tableAt=output.Position;w.Write(new byte[blocks*8]);var chunks=new byte[blocks][];
  Parallel.For(0,blocks,k=>chunks[k]=Block(rgba,width,height,k*LinesPerBlock));
  var offsets=new long[blocks];for(var k=0;k<blocks;k++){offsets[k]=output.Position;w.Write(k*LinesPerBlock);w.Write(chunks[k].Length);w.Write(chunks[k]);}
  w.Flush();output.Position=tableAt;foreach(var o in offsets)w.Write(o);w.Flush();return output.ToArray();
 }
 static byte[] Block(float[] rgba,int width,int height,int y0)
 {
  var lines=Math.Min(LinesPerBlock,height-y0);var raw=new byte[lines*width*4*2];var o=0;
  for(var y=y0;y<y0+lines;y++)foreach(var channel in new[]{3,2,1,0})for(var x=0;x<width;x++){BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(o),Half(rgba[(y*width+x)*4+channel]));o+=2;}
  // OpenEXR ZIP: split even/odd bytes, then a byte delta predictor, then zlib. Incompressible blocks are stored raw.
  var t=new byte[raw.Length];var half=(raw.Length+1)/2;for(var i=0;i<raw.Length;i++)t[(i&1)==0?i/2:half+i/2]=raw[i];
  for(var i=t.Length-1;i>0;i--)t[i]=(byte)(t[i]-t[i-1]+128);
  using var packed=new MemoryStream();using(var z=new ZLibStream(packed,CompressionLevel.Optimal,true))z.Write(t);
  return packed.Length<raw.Length?packed.ToArray():raw;
 }
}

// Display and scene-linear counterparts of the 8-bit overlays (crosshair, grade) so deep frames match their 8-bit render.
static class DeepOverlays
{
 static readonly double[] Linear16=Enumerable.Range(0,65536).Select(i=>{var c=i/65535d;return c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);}).ToArray();
 internal static double ToLinear(double c)=>c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);
 static ushort Srgb16(double c){c=Math.Clamp(c,0,1);return (ushort)Math.Clamp((int)Math.Round(65535*(c<=.0031308?c*12.92:1.055*Math.Pow(c,1/2.4)-.055)),0,65535);}
 // CompositionProcessor.ApplyBgra at 16 bits: same grade, bloom kernel, vignette and letterbox; alpha untouched (bars opaque).
 public static ushort[] Compose(ushort[] pixels,int width,int height,CompositionSettings settings,LookFrame? look=null)
 {
  settings.Validate();if(settings.HasLensEffects)return DeepLook.Compose(pixels,width,height,settings,look??LookFrame.None);var output=(ushort[])pixels.Clone();if(!settings.HasImageEffects)return output;var bloomStep=Math.Max(1,(int)Math.Floor(Math.Min(width,height)*.006));var barHalf=settings.LetterboxAspect>0?Math.Min(1,width/(settings.LetterboxAspect*height)):1;
  var exposure=Math.Pow(2,settings.ExposureEv);var kr=exposure*Math.Pow(2,settings.Temperature*.45+settings.Tint*.2);var kg=exposure*Math.Pow(2,-settings.Tint*.35);var kb=exposure*Math.Pow(2,-settings.Temperature*.45+settings.Tint*.2);
  (double R,double G,double B) Grade(int i)
  {
   var red=Math.Max(0,(Linear16[pixels[i]]*kr-.18)*settings.Contrast+.18);var green=Math.Max(0,(Linear16[pixels[i+1]]*kg-.18)*settings.Contrast+.18);var blue=Math.Max(0,(Linear16[pixels[i+2]]*kb-.18)*settings.Contrast+.18);var l=.2126*red+.7152*green+.0722*blue;
   return (Math.Max(0,l+(red-l)*settings.Saturation),Math.Max(0,l+(green-l)*settings.Saturation),Math.Max(0,l+(blue-l)*settings.Saturation));
  }
  Parallel.For(0,height,y=>
  {
   var ny=(y+.5)*2/height-1;
   for(var x=0;x<width;x++)
   {
    var i=(y*width+x)*4;if(Math.Abs(ny)>barHalf){output[i]=output[i+1]=output[i+2]=0;output[i+3]=65535;continue;}
    var (red,green,blue)=Grade(i);
    if(settings.Bloom>0)
    {
     double br=0,bg=0,bb=0;
     for(var oy=-1;oy<=1;oy++)for(var ox=-1;ox<=1;ox++){var xx=Math.Clamp(x+ox*bloomStep,0,width-1);var yy=Math.Clamp(y+oy*bloomStep,0,height-1);var t=Grade((yy*width+xx)*4);var weight=(ox==0?2:1)*(oy==0?2:1)/16d;var l=.2126*t.R+.7152*t.G+.0722*t.B;var bright=Math.Max(0,l-.65)/Math.Max(l,.00001);br+=t.R*bright*weight;bg+=t.G*bright*weight;bb+=t.B*bright*weight;}
     red+=br*settings.Bloom*.8;green+=bg*settings.Bloom*.8;blue+=bb*settings.Bloom*.8;
    }
    var nx=(x+.5)*2/width-1;var shade=Math.Clamp(1-settings.Vignette*(nx*nx+ny*ny)*.6,0,1);output[i]=Srgb16(red*shade);output[i+1]=Srgb16(green*shade);output[i+2]=Srgb16(blue*shade);
   }
  });return output;
 }
 // The cached premultiplied 8-bit crosshair sprite, composited over a deep frame (display: code values; linear: linearized colour).
 public static void Crosshair(DeepFrame frame,CrosshairStyle style,int offsetX=0,int offsetY=0)
 {
  var s=CrosshairRaster.Sprite(frame.Width,frame.Height,style);var p=s.Pbgra;
  for(var y=0;y<s.Height;y++)for(var x=0;x<s.Width;x++)
  {
   var fx=s.X+x+offsetX;var fy=s.Y+y+offsetY;if(fx<0||fx>=frame.Width||fy<0||fy>=frame.Height)continue;var src=(y*s.Width+x)*4;int a=p[src+3];if(a==0)continue;var dst=(fy*frame.Width+fx)*4;var k=1-a/255d;
   if(frame.Rgba16 is { } d&&frame.Transparent)
   {// Straight alpha: composite premultiplied, then divide by the new coverage, so a crosshair over transparent sky keeps its own colour.
    var below=d[dst+3]/65535d*k;var cover=a/255d+below;for(var c=0;c<3;c++)d[dst+c]=(ushort)Math.Round(cover>0?Math.Clamp((p[src+2-c]/255d+d[dst+c]/65535d*below)/cover,0,1)*65535:0);d[dst+3]=(ushort)Math.Round(cover*65535);
   }
   else if(frame.Rgba16 is { } d16){for(var c=0;c<3;c++)d16[dst+c]=(ushort)Math.Round(p[src+2-c]*257+d16[dst+c]*k);d16[dst+3]=(ushort)Math.Round(a*257+d16[dst+3]*k);}
   else if(frame.Linear is { } l){for(var c=0;c<3;c++)l[dst+c]=(float)(ToLinear(p[src+2-c]/(double)a)*a/255+l[dst+c]*k);l[dst+3]=(float)(a/255d+l[dst+3]*k);}
  }
 }
 // AgentKitStates.ApplyBgra's reconstructed screen tint (only active without the native VFX bundle), for deep frames.
 public static void ScreenTint(DeepFrame frame,ReplayFrame source)
 {
  if(AgentKitStates.Screen(source) is not { } e)return;var w=frame.Width;var h=frame.Height;
  Parallel.For(0,h,y=>{var ny=(y+.5)*2/h-1;for(var x=0;x<w;x++){var nx=(x+.5)*2/w-1;var r=Math.Sqrt(nx*nx+ny*ny)/Math.Sqrt(2);var t=Math.Clamp((r-.25)/.75,0,1);t=t*t*(3-2*t);var a=e.Center+(e.Edge-e.Center)*t;var i=(y*w+x)*4;
   if(frame.Rgba16 is { } d){d[i]=(ushort)Math.Round(d[i]*(1-a)+e.Tint.R*257*a);d[i+1]=(ushort)Math.Round(d[i+1]*(1-a)+e.Tint.G*257*a);d[i+2]=(ushort)Math.Round(d[i+2]*(1-a)+e.Tint.B*257*a);}
   else if(frame.Linear is { } l){l[i]=(float)(l[i]*(1-a)+ToLinear(e.Tint.R/255d)*a);l[i+1]=(float)(l[i+1]*(1-a)+ToLinear(e.Tint.G/255d)*a);l[i+2]=(float)(l[i+2]*(1-a)+ToLinear(e.Tint.B/255d)*a);}}});
 }
}

// The UE filmic tonemap (GpuWorldRenderer.ueTonemap) in double precision on the CPU: scene-linear previews (EXR progress thumbnails) and
// the scene-linear vs display comparisons in --verify-pro-export.
static class FilmicTonemap
{
 static readonly double[,] SrgbAp1={{0.613191478,0.339512089,0.0473663312},{0.0702069045,0.916335817,0.0134500113},{0.0206188714,0.109567294,0.869606747}};
 static readonly double[,] Ap1Srgb={{1.70505155,-0.62179068,-0.0832583971},{-0.130257144,1.14080289,-0.0105485284},{-0.024003275,-0.128968769,1.15297171}};
 static readonly double[,] Ap1Ap0={{0.695452241,0.140678697,0.163869062},{0.0447945634,0.859671118,0.0955343182},{-0.0055258826,0.0040252103,1.00150067}};
 static readonly double[,] Ap0Ap1={{1.45143932,-0.236510747,-0.214928569},{-0.0765537734,1.1762297,-0.0996759264},{0.0083161484,-0.0060324498,0.997716301}};
 static readonly double[,] Wide={{0.815769156,0.156560801,0.00510710758},{0.0256322531,0.975807515,0.00135810885},{0.00207815509,0.0327550199,1.04444266}};
 static readonly double[,] Blue={{0.938639378,0,0.0613606221},{0,0.830794133,0.169205867},{0,0,1}};
 static readonly double[,] BlueInv={{1.06537488,0,-0.0653710053},{0,1.20366352,-0.20366772},{0,0,1}};
 static readonly double[] Y={0.2722287168,0.6740817658,0.0536895174};
 static double[] M(double[,] m,double[] v)=>[m[0,0]*v[0]+m[0,1]*v[1]+m[0,2]*v[2],m[1,0]*v[0]+m[1,1]*v[1]+m[1,2]*v[2],m[2,0]*v[0]+m[2,1]*v[1]+m[2,2]*v[2]];
 static double[] Mix(double[] a,double[] b,double t)=>[a[0]+(b[0]-a[0])*t,a[1]+(b[1]-a[1])*t,a[2]+(b[2]-a[2])*t];
 static double Dot(double[] a,double[] b)=>a[0]*b[0]+a[1]*b[1]+a[2]*b[2];
 static double[] Film(double[] ap1)
 {
  const double slope=.88,toe=.55,shoulder=.26,blackClip=0,whiteClip=.04;
  var ap0=M(Ap1Ap0,ap1);double mn=Math.Min(ap0[0],Math.Min(ap0[1],ap0[2])),mx=Math.Max(ap0[0],Math.Max(ap0[1],ap0[2]));var sat=(Math.Max(mx,1e-10)-Math.Max(mn,1e-10))/Math.Max(mx,1e-2);
  var x=(sat-.4)/.2;var st=Math.Max(1-Math.Abs(.5*x),0);var s=.5*(1+Math.Sign(x)*(1-st*st));
  var ch0=Math.Sqrt(Math.Max(ap0[2]*(ap0[2]-ap0[1])+ap0[1]*(ap0[1]-ap0[0])+ap0[0]*(ap0[0]-ap0[2]),0));var yc=(ap0[2]+ap0[1]+ap0[0]+1.75*ch0)/3;var gain=.05*s;const double mid=.08;
  var glow=yc<=2.0/3*mid?gain:yc>=2*mid?0:gain*(mid/yc-.5);ap0=[ap0[0]*(1+glow),ap0[1]*(1+glow),ap0[2]*(1+glow)];
  double hue=ap0[0]==ap0[1]&&ap0[1]==ap0[2]?0:Math.Atan2(Math.Sqrt(3)*(ap0[1]-ap0[2]),2*ap0[0]-ap0[1]-ap0[2])*180/Math.PI;if(hue<0)hue+=360;var chh=hue>180?hue-360:hue;
  var hw=Math.Clamp(1-Math.Abs(2*chh/135),0,1);hw=hw*hw*(3-2*hw);hw*=hw;ap0[0]+=hw*sat*(.03-ap0[0])*(1-.82);
  var w=M(Ap0Ap1,ap0);w=[Math.Max(w[0],0),Math.Max(w[1],0),Math.Max(w[2],0)];var l=Dot(w,Y);w=[l+(w[0]-l)*.96,l+(w[1]-l)*.96,l+(w[2]-l)*.96];
  double toeScale=1+blackClip-toe,shoulderScale=1+whiteClip-shoulder;const double inMatch=.18,outMatch=.18;var bt=(outMatch+blackClip)/toeScale-1;
  var toeMatch=Math.Log10(inMatch)-.5*Math.Log((1+bt)/(1-bt))*(toeScale/slope);var straightMatch=(1-toe)/slope-toeMatch;var shoulderMatch=shoulder/slope-straightMatch;
  var tone=new double[3];
  for(var c=0;c<3;c++)
  {
   var lc=Math.Log10(Math.Max(w[c],1e-10));var straight=slope*(lc+straightMatch);var toeC=-blackClip+2*toeScale/(1+Math.Exp(-2*slope/toeScale*(lc-toeMatch)));var shoulderC=1+whiteClip-2*shoulderScale/(1+Math.Exp(2*slope/shoulderScale*(lc-shoulderMatch)));
   if(!(lc<toeMatch))toeC=straight;if(!(lc>shoulderMatch))shoulderC=straight;var t=Math.Clamp((lc-toeMatch)/(shoulderMatch-toeMatch),0,1);if(shoulderMatch<toeMatch)t=1-t;t=(3-2*t)*t*t;tone[c]=toeC+(shoulderC-toeC)*t;
  }
  var tl=Dot(tone,Y);return[Math.Max(tl+(tone[0]-tl)*.93,0),Math.Max(tl+(tone[1]-tl)*.93,0),Math.Max(tl+(tone[2]-tl)*.93,0)];
 }
 // Linear Rec.709 → sRGB-encoded display values in [0,1], exactly as the shaders write them.
 public static double[] Map(double r,double g,double b)
 {
  var ap1=M(SrgbAp1,[r,g,b]);var luma=Dot(ap1,Y);
  if(luma>1e-6){var chroma=new[]{ap1[0]/luma-1,ap1[1]/luma-1,ap1[2]/luma-1};var d=Dot(chroma,chroma);var expand=(1-Math.Pow(2,-4*d))*(1-Math.Pow(2,-4*luma*luma));ap1=Mix(ap1,M(Wide,ap1),expand);}
  ap1=Mix(ap1,M(Blue,ap1),.6);ap1=Film(ap1);ap1=Mix(ap1,M(BlueInv,ap1),.6);var c=M(Ap1Srgb,ap1);
  return c.Select(v=>{v=Math.Clamp(v,0,1);return v>=.00313067?1.055*Math.Pow(v,1/2.4)-.055:v*12.92;}).ToArray();
 }
}
