using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace ValorantMvm;

// Render passes: one render job writes frame-synced image sequences per layer group x pass beside its normal output.
//  Layer groups  Everything | World (the map alone) | Players (bodies, carried guns, actor 968) | First-person (gun and arms) |
//                Effects (abilities, native VFX, muzzle flashes, tracers, impacts).
//  Passes        Beauty | Depth (16-bit linear + 32-bit float EXR) | Normal (camera space) | Matte (the layer's alpha).
// Recompose bottom to top with premultiplied "over": World, Players, First-person, Effects. Everything is the ordinary frame,
// byte for byte; World is opaque; the other beauties are premultiplied RGBA and their alpha is their matte.
// Raster draws each group on its own with the groups in front as depth holdouts (2x2 supersampled like every export). Path tracing
// traces once with a per-sample primary-visibility AOV: mattes, depth and normals share the beauty's samples, so noise, edges and
// depth of field match it exactly, and the group layers are cut from that traced image (World is a second trace of the map alone).
enum RenderLayer{Everything,World,Players,FirstPerson,Effects}
enum RenderPass{Beauty,Depth,Normal,Matte}

static class RenderPassNames
{
 internal static readonly RenderLayer[] Layers=[RenderLayer.Everything,RenderLayer.World,RenderLayer.Players,RenderLayer.FirstPerson,RenderLayer.Effects];
 internal static readonly RenderPass[] Passes=[RenderPass.Beauty,RenderPass.Depth,RenderPass.Normal,RenderPass.Matte];
 internal static readonly RenderLayer[] Stack=[RenderLayer.World,RenderLayer.Players,RenderLayer.FirstPerson,RenderLayer.Effects];
 internal static string Id(RenderLayer layer)=>layer switch{RenderLayer.Everything=>"everything",RenderLayer.World=>"world",RenderLayer.Players=>"players",RenderLayer.FirstPerson=>"firstperson",_=>"effects"};
 internal static string Id(RenderPass pass)=>pass switch{RenderPass.Beauty=>"beauty",RenderPass.Depth=>"depth",RenderPass.Normal=>"normal",_=>"matte"};
 internal static string Label(RenderLayer layer)=>layer switch{RenderLayer.Everything=>"Everything",RenderLayer.World=>"World",RenderLayer.Players=>"Players",RenderLayer.FirstPerson=>"First-person",_=>"Effects"};
 internal static string Label(RenderPass pass)=>pass switch{RenderPass.Beauty=>"Beauty",RenderPass.Depth=>"Depth",RenderPass.Normal=>"Normal",_=>"Matte"};
 internal static string Detail(RenderLayer layer)=>layer switch{RenderLayer.Everything=>"The full frame",RenderLayer.World=>"The map alone (no players, gun or effects)",RenderLayer.Players=>"Player bodies and carried guns",RenderLayer.FirstPerson=>"First-person gun and arms",_=>"Abilities, native VFX, muzzle flashes, tracers, impacts"};
 // Layer group index used by the renderers (GpuRenderLayers.cs); -1 = every group.
 internal static int Group(RenderLayer layer)=>layer switch{RenderLayer.World=>GpuWorldRenderer.LayerWorld,RenderLayer.Players=>GpuWorldRenderer.LayerPlayers,RenderLayer.FirstPerson=>GpuWorldRenderer.LayerFirstPerson,RenderLayer.Effects=>GpuWorldRenderer.LayerEffects,_=>-1};
 internal static string Key(RenderLayer layer,RenderPass pass)=>Id(layer)+"."+Id(pass);
 internal static bool TryParse(string key,out RenderLayer layer,out RenderPass pass)
 {
  layer=default;pass=default;var dot=key.IndexOf('.');if(dot<=0)return false;var l=key[..dot];var p=key[(dot+1)..];
  foreach(var x in Layers)if(Id(x)==l){foreach(var y in Passes)if(Id(y)==p){layer=x;pass=y;return true;}}return false;
 }
}

// The Passes grid in the Render dialog. Streams holds "layer.pass" keys in grid order; an empty grid is no passes (not stored).
sealed record RenderPassSettings
{
 public const double MinFarM=1,MaxFarM=1000;
 public string[] Streams {get;init;}=[];
 public double DepthFarM {get;init;}=100;   // 16-bit depth maps 0 .. DepthFarM linearly; the EXR keeps raw centimetres
 public bool DepthExr {get;init;}=true;
 // Players / First-person / Effects beauties: premultiplied (default), or straight alpha plus a <layer>_glow stream with the light
 // above the alpha (NLEs that assume straight PNG alpha then composite correctly: straight over, then add the glow).
 public bool StraightAlpha {get;init;}
 [JsonIgnore] public bool IsEmpty=>Streams.Length==0;
 public bool Has(RenderLayer layer,RenderPass pass)=>Streams.Contains(RenderPassNames.Key(layer,pass),StringComparer.Ordinal);
 public bool HasLayer(RenderLayer layer)=>RenderPassNames.Passes.Any(p=>Has(layer,p));
 public RenderPassSettings With(RenderLayer layer,RenderPass pass,bool on)
 {
  var keys=new List<string>();foreach(var l in RenderPassNames.Layers)foreach(var p in RenderPassNames.Passes){var selected=l==layer&&p==pass?on:Has(l,p);if(selected)keys.Add(RenderPassNames.Key(l,p));}
  return this with{Streams=[..keys]};
 }
 internal IEnumerable<(RenderLayer Layer,RenderPass Pass)> Selected(){foreach(var l in RenderPassNames.Layers)foreach(var p in RenderPassNames.Passes)if(Has(l,p))yield return(l,p);}
 [JsonIgnore] public int Count=>Streams.Length+(DepthExr?RenderPassNames.Layers.Count(l=>Has(l,RenderPass.Depth)):0)+(StraightAlpha?RenderPassNames.Stack.Count(l=>l!=RenderLayer.World&&Has(l,RenderPass.Beauty)):0);
 public void Validate()
 {
  if(Streams is null)throw new InvalidDataException("Render passes need a stream list.");
  if(Streams.Distinct(StringComparer.Ordinal).Count()!=Streams.Length)throw new InvalidDataException("Render passes list a stream twice.");
  foreach(var s in Streams)if(!RenderPassNames.TryParse(s,out _,out _))throw new InvalidDataException("Unknown render pass stream: "+s);
  if(!double.IsFinite(DepthFarM)||DepthFarM<MinFarM||DepthFarM>MaxFarM)throw new InvalidDataException($"Depth range must be {MinFarM}–{MaxFarM} m.");
 }
 internal static RenderPassSettings? ForProject(RenderPassSettings value)=>value.IsEmpty&&value.DepthFarM==100&&value.DepthExr&&!value.StraightAlpha?null:value;
}

// One frame of every requested layer at output size. Beauty is BGRA top-down (premultiplied except Everything and World), Matte
// and Surface are coverage bytes, Depth is planar camera depth in cm (+infinity = no surface), Normal camera-space xyz.
sealed class PassLayerImage
{
 public byte[]? Beauty;public byte[]? Matte;public float[]? Depth;public float[]? Normal;public byte[]? Surface;
 // Players / First-person / Effects: the same matte at 16-bit precision (0..65535), for the Thumbnail still; pass streams stay 8-bit.
 public ushort[]? Matte16;
}
sealed class PassFrame(int width,int height)
{
 public int Width=>width;public int Height=>height;
 public Dictionary<RenderLayer,PassLayerImage> Layers {get;}=[];
 public object? Metrics {get;set;}
 // Everything's primary-visibility coverage per layer group (world, players, first-person, effects), 4 bytes a pixel; checks use it.
 public byte[]? EverythingGroups {get;set;}
 public PassLayerImage Layer(RenderLayer layer){if(!Layers.TryGetValue(layer,out var image))Layers[layer]=image=new();return image;}
}

// Raster: raw supersampled buffers from GpuReplayViewport, reduced to output size here.
sealed class RasterPassRaw
{
 public required int Width,Height,Supersample;public long FrameKey;
 public readonly Dictionary<RenderLayer,byte[]> Colour=[];                       // BGRA top-down at supersampled size
 public readonly Dictionary<RenderLayer,(float[] Data,byte[] Group)> Data=[];   // xyz normal + planar depth, group+1 (0 = nothing)
}
static class RenderPassComposer
{
 internal static PassFrame Raster(RasterPassRaw raw,RenderPassSettings settings,CompositionSettings composition)
 {
  int w=raw.Width,h=raw.Height,ss=raw.Supersample;var frame=new PassFrame(w,h);
  if(raw.Data.TryGetValue(RenderLayer.Everything,out var everything))frame.EverythingGroups=GroupCoverage(everything.Group,w,h,ss);
  // the Everything beauty is always produced: it is the job's ordinary frame (MP4 or PNG), selected as a stream or not
  frame.Layer(RenderLayer.Everything).Beauty=CompositionProcessor.ApplyFilm(GpuReplayViewport.DownsampleBgra(raw.Colour[RenderLayer.Everything],w,h,ss),w,h,composition,raw.FrameKey);
  foreach(var layer in RenderPassNames.Layers)
  {
   if(!settings.HasLayer(layer))continue;var image=frame.Layer(layer);var group=RenderPassNames.Group(layer);
   var wantsBeauty=settings.Has(layer,RenderPass.Beauty);var wantsMatte=settings.Has(layer,RenderPass.Matte);
   if(layer!=RenderLayer.Everything&&(wantsBeauty||wantsMatte&&layer!=RenderLayer.World)&&raw.Colour.TryGetValue(layer,out var colour))
   {
    var small=GpuReplayViewport.DownsampleBgra(colour,w,h,ss);
    // the group layers are premultiplied and ungraded on the GPU: grade them here, unpremultiplied (no bloom)
    if(layer is not (RenderLayer.Everything or RenderLayer.World))small=CompositionProcessor.ApplyPremultipliedBgra(small,w,h,composition);
    image.Beauty=small;
    if(layer is not (RenderLayer.Everything or RenderLayer.World)){var m=new byte[w*h];for(var i=0;i<m.Length;i++)m[i]=small[i*4+3];image.Matte=m;image.Matte16=Alpha16(colour,m,w,h,ss);}
   }
   if(raw.Data.TryGetValue(layer,out var data))
   {
    var (matte,depth,normal,surface)=ReduceData(data.Data,data.Group,w,h,ss,group);
    if(layer is RenderLayer.Everything or RenderLayer.World)image.Matte=matte;image.Depth=depth;image.Normal=normal;image.Surface=surface;
   }
   if(!wantsBeauty&&layer!=RenderLayer.Everything)image.Beauty=null;
  }
  return frame;
 }
 // The supersampled alpha mean at 16 bits; zero where the 8-bit matte is (letterbox bars clear a layer's alpha after grading).
 static ushort[] Alpha16(byte[] big,byte[] matte,int w,int h,int ss)
 {
  var result=new ushort[w*h];var bw=w*ss;var d=ss*ss*255;
  Parallel.For(0,h,y=>{for(var x=0;x<w;x++){var o=y*w+x;if(matte[o]==0)continue;var sum=0;for(var yy=0;yy<ss;yy++)for(var xx=0;xx<ss;xx++)sum+=big[((y*ss+yy)*bw+x*ss+xx)*4+3];result[o]=(ushort)((sum*65535L+d/2)/d);}});
  return result;
 }
 internal static byte[] GroupCoverage(byte[] groups,int w,int h,int ss)
 {
  var result=new byte[w*h*4];var bw=w*ss;var n=ss*ss;
  Parallel.For(0,h,y=>{Span<int> c=stackalloc int[5];for(var x=0;x<w;x++){c.Clear();for(var yy=0;yy<ss;yy++)for(var xx=0;xx<ss;xx++){var g=groups[(y*ss+yy)*bw+x*ss+xx];if(g is >=1 and <=4)c[g]++;}for(var k=0;k<4;k++)result[(y*w+x)*4+k]=(byte)((c[k+1]*255+n/2)/n);}});
  return result;
 }
 // Coverage of the group's solid surfaces (any group when group<0), the nearest planar depth among those subsamples (depth is
 // not filtered across edges) and their mean camera-space normal.
 internal static (byte[] Matte,float[] Depth,float[] Normal,byte[] Surface) ReduceData(float[] data,byte[] groups,int w,int h,int ss,int group)
 {
  var matte=new byte[w*h];var depth=new float[w*h];var normal=new float[w*h*3];var bw=w*ss;var n=ss*ss;
  Parallel.For(0,h,y=>
  {
   for(var x=0;x<w;x++)
   {
    int count=0;var z=float.PositiveInfinity;double nx=0,ny=0,nz=0;
    for(var yy=0;yy<ss;yy++)for(var xx=0;xx<ss;xx++)
    {
     var s=(y*ss+yy)*bw+(x*ss+xx);var g=groups[s];if(g==0||group>=0&&g!=group+1)continue;var d=data[s*4+3];if(!float.IsFinite(d)||d<0)continue;
     count++;if(d<z)z=d;nx+=data[s*4];ny+=data[s*4+1];nz+=data[s*4+2];
    }
    var o=y*w+x;matte[o]=(byte)((count*255+n/2)/n);depth[o]=z;var len=Math.Sqrt(nx*nx+ny*ny+nz*nz);if(count>0&&len>1e-9){normal[o*3]=(float)(nx/len);normal[o*3+1]=(float)(ny/len);normal[o*3+2]=(float)(nz/len);}
   }
  });
  return(matte,depth,normal,(byte[])matte.Clone());
 }
}

// Encoders for the data passes: PNG gray 8/16-bit and RGBA 16-bit (no gamma/colour chunks: values are data), and OpenEXR
// (single-part scanline FLOAT channels, ZIP compression in 16-line blocks, OpenEXR 2 file layout).
static class PassEncoders
{
 static readonly uint[] crcTable=Enumerable.Range(0,256).Select(n=>{var c=(uint)n;for(var k=0;k<8;k++)c=(c&1)!=0?0xEDB88320u^(c>>1):c>>1;return c;}).ToArray();
 static uint Crc(ReadOnlySpan<byte> data,uint crc=0xFFFFFFFFu){foreach(var b in data)crc=crcTable[(crc^b)&0xFF]^(crc>>8);return crc;}
 static void Chunk(Stream s,string type,ReadOnlySpan<byte> data)
 {
  Span<byte> len=stackalloc byte[4];System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(len,data.Length);s.Write(len);
  var t=System.Text.Encoding.ASCII.GetBytes(type);s.Write(t);s.Write(data);var crc=Crc(data,Crc(t))^0xFFFFFFFFu;System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(len,crc);s.Write(len);
 }
 // rows = raw big-endian scanlines (no filter byte). colourType 0 = gray, 6 = RGBA.
 internal static byte[] Png(int width,int height,int colourType,int bitDepth,byte[] rows)
 {
  var channels=colourType==6?4:1;var stride=width*channels*bitDepth/8;if(rows.Length!=stride*height)throw new ArgumentException("PNG row data size.");
  using var output=new MemoryStream();output.Write([0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A]);
  var ihdr=new byte[13];System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr,width);System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4),height);ihdr[8]=(byte)bitDepth;ihdr[9]=(byte)colourType;Chunk(output,"IHDR",ihdr);
  using(var compressed=new MemoryStream())
  {
   using(var z=new ZLibStream(compressed,CompressionLevel.Fastest,true))
   {
    var line=new byte[stride+1];line[0]=2;// Up filter: smooth data compresses well
    for(var y=0;y<height;y++){for(var i=0;i<stride;i++)line[i+1]=(byte)(rows[y*stride+i]-(y>0?rows[(y-1)*stride+i]:0));z.Write(line);}
   }
   Chunk(output,"IDAT",compressed.ToArray());
  }
  Chunk(output,"IEND",[]);return output.ToArray();
 }
 internal static byte[] Gray8(byte[] values,int width,int height)=>Png(width,height,0,8,values);
 // 0 = camera plane, 65535 = far distance or no surface.
 internal static byte[] Depth16(float[] depthCm,int width,int height,double farCm)
 {
  var rows=new byte[width*height*2];for(var i=0;i<depthCm.Length;i++){var d=depthCm[i];var v=float.IsFinite(d)?(ushort)Math.Round(Math.Clamp(d/farCm,0,1)*65535):(ushort)65535;rows[i*2]=(byte)(v>>8);rows[i*2+1]=(byte)v;}
  return Png(width,height,0,16,rows);
 }
 // rgb = n*0.5+0.5 (camera space, x right, y up, z toward the camera), alpha = solid-surface coverage; background (0.5,0.5,0.5,0).
 internal static byte[] Normal16(float[] normal,byte[] surface,int width,int height)
 {
  var rows=new byte[width*height*8];
  for(var i=0;i<width*height;i++){for(var c=0;c<3;c++){var v=(ushort)Math.Round(Math.Clamp(normal[i*3+c]*.5+.5,0,1)*65535);rows[i*8+c*2]=(byte)(v>>8);rows[i*8+c*2+1]=(byte)v;}var a=(ushort)(surface[i]*257);rows[i*8+6]=(byte)(a>>8);rows[i*8+7]=(byte)a;}
  return Png(width,height,6,16,rows);
 }
 // Straight (unassociated) colour of a premultiplied BGRA layer: colour up to the alpha divided by it. The light above the alpha
 // (glows, additive effects) goes to GlowOf on opaque black. Straight over + glow added = premultiplied over, within 8-bit rounding.
 internal static byte[] Straight(byte[] premultiplied)
 {
  var r=new byte[premultiplied.Length];
  for(var i=0;i<r.Length;i+=4){int a=premultiplied[i+3];if(a==0)continue;for(var c=0;c<3;c++)r[i+c]=(byte)Math.Min(255,(Math.Min((int)premultiplied[i+c],a)*255+a/2)/a);r[i+3]=(byte)a;}
  return r;
 }
 internal static byte[] GlowOf(byte[] premultiplied){var r=new byte[premultiplied.Length];for(var i=0;i<r.Length;i+=4){int a=premultiplied[i+3];for(var c=0;c<3;c++)r[i+c]=(byte)Math.Max(0,premultiplied[i+c]-a);r[i+3]=255;}return r;}
 internal const float ExrNoSurface=1e10f;
 // FLOAT channels carrying the same samples, INCREASING_Y, ZIP_COMPRESSION; a block is stored raw when zlib would not shrink it.
 // Depth is written twice: "Y" opens as a grey image in hosts that read only colour/luminance (After Effects, Resolve, viewers,
 // ffmpeg), "depth.Z" is Nuke's depth layer. A bare "Z" is avoided: ffmpeg reads X/Y/Z as colour channels and refuses a lone Z
 // or Y + Z ("not yet implemented"), which is what a Z-only file did.
 internal static readonly string[] DepthChannels=["Y","depth.Z"];
 internal static byte[] Exr(float[] values,int width,int height,string[]? channelNames=null)
 {
  var channels=channelNames??DepthChannels;
  if(values.Length!=width*height)throw new ArgumentException("EXR sample count.");if(channels.Length==0||!channels.SequenceEqual(channels.Order(StringComparer.Ordinal)))throw new ArgumentException("EXR channels must be sorted.");
  using var output=new MemoryStream();using var bw=new BinaryWriter(output);
  bw.Write(20000630);bw.Write(2);
  void Attr(string name,string type,byte[] value){bw.Write(System.Text.Encoding.ASCII.GetBytes(name));bw.Write((byte)0);bw.Write(System.Text.Encoding.ASCII.GetBytes(type));bw.Write((byte)0);bw.Write(value.Length);bw.Write(value);}
  byte[] Bytes(Action<BinaryWriter> write){using var m=new MemoryStream();using(var w=new BinaryWriter(m))write(w);return m.ToArray();}
  Attr("channels","chlist",Bytes(w=>{foreach(var channel in channels){w.Write(System.Text.Encoding.ASCII.GetBytes(channel));w.Write((byte)0);w.Write(2);w.Write((byte)0);w.Write((byte)0);w.Write((byte)0);w.Write((byte)0);w.Write(1);w.Write(1);}w.Write((byte)0);}));
  Attr("compression","compression",[3]);
  var box=Bytes(w=>{w.Write(0);w.Write(0);w.Write(width-1);w.Write(height-1);});Attr("dataWindow","box2i",box);Attr("displayWindow","box2i",box);
  Attr("lineOrder","lineOrder",[0]);Attr("pixelAspectRatio","float",BitConverter.GetBytes(1f));Attr("screenWindowCenter","v2f",Bytes(w=>{w.Write(0f);w.Write(0f);}));Attr("screenWindowWidth","float",BitConverter.GetBytes(1f));
  bw.Write((byte)0);
  const int Lines=16;var blocks=(height+Lines-1)/Lines;var tablePosition=output.Position;for(var i=0;i<blocks;i++)bw.Write(0L);var offsets=new long[blocks];
  for(var b=0;b<blocks;b++)
  {
   // each scanline holds every channel's samples in channel order
   var y0=b*Lines;var lines=Math.Min(Lines,height-y0);var row=width*4;var raw=new byte[lines*channels.Length*row];for(var l=0;l<lines;l++)for(var c=0;c<channels.Length;c++)Buffer.BlockCopy(values,(y0+l)*row,raw,(l*channels.Length+c)*row,row);
   // ZIP predictor: split even/odd bytes, then delta-code with a 128 bias, then zlib.
   var tmp=new byte[raw.Length];int t1=0,t2=(raw.Length+1)/2;for(var i=0;i<raw.Length;i++){if((i&1)==0)tmp[t1++]=raw[i];else tmp[t2++]=raw[i];}
   for(var i=tmp.Length-1;i>0;i--)tmp[i]=(byte)(tmp[i]-tmp[i-1]+128);
   byte[] packed;using(var m=new MemoryStream()){using(var z=new ZLibStream(m,CompressionLevel.Fastest,true))z.Write(tmp);packed=m.ToArray();}
   var data=packed.Length<raw.Length?packed:raw;offsets[b]=output.Position;bw.Write(y0);bw.Write(data.Length);bw.Write(data);
  }
  bw.Flush();output.Position=tablePosition;foreach(var o in offsets)bw.Write(o);bw.Flush();return output.ToArray();
 }
 // Reader for the files Exr writes (checks): returns one channel's samples; channels lists every channel in the file.
 internal static float[] ReadExr(byte[] file,out int width,out int height,string channel="depth.Z")=>ReadExr(file,out width,out height,out _,channel);
 internal static float[] ReadExr(byte[] file,out int width,out int height,out string[] channels,string channel="depth.Z")
 {
  using var r=new BinaryReader(new MemoryStream(file));if(r.ReadInt32()!=20000630||r.ReadInt32()!=2)throw new InvalidDataException("Not a single-part scanline EXR.");
  string Z(){var b=new List<byte>();for(byte c;(c=r.ReadByte())!=0;)b.Add(c);return System.Text.Encoding.ASCII.GetString(b.ToArray());}
  int x0=0,y0=0,x1=-1,y1=-1;int compression=-1;var names=new List<string>();
  for(string name;(name=Z()).Length>0;)
  {
   var type=Z();var size=r.ReadInt32();var value=r.ReadBytes(size);if(name=="dataWindow"){x0=BitConverter.ToInt32(value,0);y0=BitConverter.ToInt32(value,4);x1=BitConverter.ToInt32(value,8);y1=BitConverter.ToInt32(value,12);}if(name=="compression")compression=value[0];
   if(name=="channels"&&type=="chlist")for(var k=0;k<value.Length&&value[k]!=0;){var end=Array.IndexOf(value,(byte)0,k);names.Add(System.Text.Encoding.ASCII.GetString(value,k,end-k));if(BitConverter.ToInt32(value,end+1)!=2)throw new InvalidDataException("EXR channel is not FLOAT.");k=end+17;}
  }
  channels=[..names];width=x1-x0+1;height=y1-y0+1;var index=names.IndexOf(channel);if(compression!=3||width<=0||height<=0||index<0)throw new InvalidDataException("Unexpected EXR header.");var row=width*4;
  var blocks=(height+15)/16;var offsets=new long[blocks];for(var i=0;i<blocks;i++)offsets[i]=r.ReadInt64();var result=new float[width*height];
  for(var b=0;b<blocks;b++)
  {
   r.BaseStream.Position=offsets[b];var y=r.ReadInt32();var size=r.ReadInt32();var data=r.ReadBytes(size);var lines=Math.Min(16,height-y);var rawSize=lines*names.Count*row;byte[] raw;
   if(size<rawSize)
   {
    using var z=new ZLibStream(new MemoryStream(data),CompressionMode.Decompress);var tmp=new byte[rawSize];var read=0;while(read<rawSize){var k=z.Read(tmp,read,rawSize-read);if(k==0)break;read+=k;}
    for(var i=1;i<tmp.Length;i++)tmp[i]=(byte)(tmp[i-1]+tmp[i]-128);raw=new byte[rawSize];int t1=0,t2=(rawSize+1)/2;for(var i=0;i<rawSize;i++)raw[i]=(i&1)==0?tmp[t1++]:tmp[t2++];
   }
   else raw=data;
   for(var l=0;l<lines;l++)Buffer.BlockCopy(raw,(l*names.Count+index)*row,result,(y+l)*row,row);
  }
  return result;
 }
}

// Writes one job's pass streams: <root>/<layer>_<pass>/<layer>_<pass>.<frame>.png (+ <layer>_depth_raw/*.exr) and passes.json.
sealed class RenderPassWriter
{
 sealed record Stream(string Id,RenderLayer Layer,RenderPass Pass,bool Raw,string Folder,string Extension,string Encoding,bool Glow=false);
 readonly List<Stream> streams=[];readonly List<object> frames=[];readonly string root;readonly RenderPassSettings settings;readonly int width,height,digits;
 public string Root=>root;public int FramesWritten=>frames.Count;
 internal IReadOnlyList<string> StreamFolders=>streams.Select(s=>s.Folder).ToArray();
 public RenderPassWriter(string root,RenderPassSettings settings,int width,int height,int frameCount)
 {
  settings.Validate();if(settings.IsEmpty)throw new InvalidOperationException("No render passes are selected.");if(Directory.Exists(root)||File.Exists(root))throw new IOException("Render pass output must be new.");
  this.root=root;this.settings=settings;this.width=width;this.height=height;digits=Math.Max(4,Math.Max(0,frameCount-1).ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
  foreach(var (layer,pass) in settings.Selected())
  {
   var id=RenderPassNames.Id(layer)+"_"+RenderPassNames.Id(pass);var premul=layer is not (RenderLayer.Everything or RenderLayer.World);
   var glow=RenderPassNames.Id(layer)+"_glow";var straight=premul&&settings.StraightAlpha;
   streams.Add(new(id,layer,pass,false,id,".png",pass switch{RenderPass.Beauty=>straight?$"8-bit RGBA, straight (unassociated) alpha = this layer's matte; the light above the alpha is in {glow}":premul?"8-bit RGBA, premultiplied alpha (alpha = this layer's matte)":"8-bit RGBA, opaque",RenderPass.Depth=>"16-bit gray, linear planar depth: value/65535 x DepthFarCm from the camera plane; 65535 = far or no surface",RenderPass.Normal=>"16-bit RGBA: rgb = camera-space normal x 0.5 + 0.5 (x right, y up, z toward the camera), alpha = surface coverage",_=>"8-bit gray coverage"}));
   if(pass==RenderPass.Beauty&&straight)streams.Add(new(glow,layer,pass,false,glow,".png","8-bit RGB on opaque black: the layer's light above its alpha (glows, additive effects); add it after the straight beauty",true));
   if(pass==RenderPass.Depth&&settings.DepthExr){var raw=RenderPassNames.Id(layer)+"_depth_raw";streams.Add(new(raw,layer,pass,true,raw,".exr","OpenEXR (ZIP), two 32-bit float channels with the same planar depth along the camera axis in centimetres (UE units), 1e10 = no surface: Y (grey in colour-only hosts and ffmpeg) and depth.Z (Nuke's depth layer)"));}
  }
  Directory.CreateDirectory(root);foreach(var s in streams)Directory.CreateDirectory(Path.Combine(root,s.Folder));
 }
 string FileName(Stream s,int index)=>s.Id.Replace("_depth_raw","_depth")+"."+index.ToString(new string('0',digits),System.Globalization.CultureInfo.InvariantCulture)+s.Extension;
 internal string PathFor(RenderLayer layer,RenderPass pass,int index,bool raw=false)=>streams.First(s=>s.Layer==layer&&s.Pass==pass&&s.Raw==raw) is var s?Path.Combine(root,s.Folder,FileName(s,index)):"";
 public async Task WriteFrameAsync(int index,long timeMs,PassFrame frame,Func<byte[],int,int,byte[]> encodeBeauty,CancellationToken cancellation)
 {
  if(index!=frames.Count)throw new InvalidOperationException("Pass frames must be written in order.");if(frame.Width!=width||frame.Height!=height)throw new InvalidDataException("Pass frame size changed.");
  var hashes=new string[streams.Count];
  await Task.WhenAll(streams.Select((s,k)=>Task.Run(()=>
  {
   cancellation.ThrowIfCancellationRequested();var image=frame.Layers.GetValueOrDefault(s.Layer)??throw new InvalidDataException($"The renderer returned no {s.Layer} layer.");
   byte[] bytes=s.Pass switch
   {
    RenderPass.Beauty=>encodeBeauty(Layered(image.Beauty??throw new InvalidDataException($"No {s.Layer} beauty."),s),width,height),
    RenderPass.Matte=>PassEncoders.Gray8(image.Matte??throw new InvalidDataException($"No {s.Layer} matte."),width,height),
    RenderPass.Normal=>PassEncoders.Normal16(image.Normal??throw new InvalidDataException($"No {s.Layer} normals."),image.Surface??image.Matte!,width,height),
    _=>s.Raw?PassEncoders.Exr(ExrDepth(image.Depth??throw new InvalidDataException($"No {s.Layer} depth.")),width,height):PassEncoders.Depth16(image.Depth??throw new InvalidDataException($"No {s.Layer} depth."),width,height,settings.DepthFarM*100)
   };
   var file=Path.Combine(root,s.Folder,FileName(s,index));NativeStage.WriteAtomicFile(file,o=>o.Write(bytes));hashes[k]=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
  },cancellation)));
  frames.Add(new{Index=index,TimeMs=timeMs,Files=streams.Select((s,k)=>new{Stream=s.Id,File=s.Folder+"/"+FileName(s,index),Sha256=hashes[k]}).ToArray()});
 }
 // a group layer's beauty as written: premultiplied (default), straight, or the glow part (StraightAlpha)
 byte[] Layered(byte[] beauty,Stream s)=>s.Glow?PassEncoders.GlowOf(beauty):settings.StraightAlpha&&s.Layer is not (RenderLayer.Everything or RenderLayer.World)?PassEncoders.Straight(beauty):beauty;
 static float[] ExrDepth(float[] depth){var r=new float[depth.Length];for(var i=0;i<r.Length;i++)r[i]=float.IsFinite(depth[i])?depth[i]:PassEncoders.ExrNoSurface;return r;}
 public void Complete(object job)
 {
  var manifest=new
  {
   Format="mvm-render-passes-1",Complete=true,Job=job,Width=width,Height=height,FrameCount=frames.Count,FrameDigits=digits,DepthFarCm=settings.DepthFarM*100,
   CompositeOrder=RenderPassNames.Stack.Select(RenderPassNames.Id).ToArray(),
   Conventions=new
   {
    Recompose=settings.StraightAlpha?"Bottom to top: world_beauty; then for players, firstperson and effects: <layer>_beauty over (straight alpha), then <layer>_glow added. everything_beauty is the ordinary frame.":"Over, premultiplied, bottom to top: world_beauty, players_beauty, firstperson_beauty, effects_beauty. everything_beauty is the ordinary frame.",
    LayerAlpha=settings.StraightAlpha?"straight+glow":"premultiplied",
    Alpha=settings.StraightAlpha?"Players, First-person and Effects beauties are straight (unassociated) alpha, the default PNG interpretation; their alpha equals their matte stream. Light above the alpha (glows, additive effects) is in <layer>_glow on black: composite it with Add.":"Players, First-person and Effects beauties are premultiplied (associated) alpha: interpret as Premultiplied / matted with black. Their alpha equals their matte stream.",
    Matte="Everything: every surface in front of the sky (sky = 0). World: the map's surfaces in the World plate (sky = 0). Raster counts opaque and cut-out surfaces only, so glass and other translucent map surfaces read as sky in the raster Everything/World matte, depth and normal; path tracing counts them by their opacity. Players / First-person / Effects: the layer's alpha. Additive light (glows) adds colour without alpha.",
    Depth="Planar distance along the camera axis from the camera plane. 16-bit PNG: linear 0 .. DepthFarCm. EXR (channels Y and depth.Z, identical): raw centimetres, 1e10 = no surface. First-person depth is measured in the gun's own camera space (it is drawn over the world).",
    Normal="Camera space, x right, y up, z toward the camera; the shading normal (normal maps included), flipped to face the camera. 16-bit PNG rgb = n x 0.5 + 0.5, alpha = coverage.",
    Layers=RenderPassNames.Layers.ToDictionary(RenderPassNames.Id,RenderPassNames.Detail),
    Raster="Each group is drawn on its own (2x2 supersampled): Players hold out behind the map, Effects behind the map and players and under the first-person gun (beauty, matte, depth and normal), First-person draws alone; World is the map alone (no player shadows). Mattes are exact 2x2 coverage; depth is the nearest supersample, normals the supersample mean.",
    PathTraced="One trace with a per-sample primary-visibility AOV: mattes, depth and normals use the beauty's own samples, so noise, edges and depth of field match it. Group colour is cut from that traced frame (a single trace never sees behind a translucent effect, so a layer under one carries the mixed colour), alphas are normalised for the over stack, additive glows become alpha-free colour on their layer; World is a second trace of the map alone. Depth is the per-group sample mean; normals are the pixel's mean primary normal over all groups, kept where the group has coverage."
   },
   Streams=streams.Select(s=>new{s.Id,Layer=RenderPassNames.Id(s.Layer),Pass=RenderPassNames.Id(s.Pass),s.Folder,Pattern=s.Id.Replace("_depth_raw","_depth")+".%0"+digits+"d"+s.Extension,s.Encoding}).ToArray(),
   Frames=frames
  };
  NativeStage.WriteAtomicFile(Path.Combine(root,"passes.json"),o=>JsonSerializer.Serialize(o,manifest,new JsonSerializerOptions{WriteIndented=true}));
 }
}
