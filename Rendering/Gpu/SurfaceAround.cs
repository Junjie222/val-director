using System.IO;
using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// A picture of six faces for the game's own shaders: a DDS file (the DX10 kind) that keeps the bytes as the game has them. Face after face, each with all its sizes.
// A flat picture that holds more light than an ordinary picture file can comes the same way, as one face.
static class SurfaceAround
{
 internal const int Head=148;const int MostSide=4096;
 // The six faces and their sizes: where each lies in the file.
 internal readonly record struct Part(int Face,int Size,int Side,int At,int Bytes,int High=0);
 internal static bool Is(byte[] file)=>file.Length>=4&&BitConverter.ToUInt32(file,0)==0x20534444;
 internal static (uint Format,IReadOnlyList<Part> Parts) Read(byte[] file,bool flat=false)
 {
  static InvalidDataException Bad()=>new("a round picture cannot be read");
  uint Word(int at)=>BitConverter.ToUInt32(file,at*4);if(file.Length<Head||Word(0)!=0x20534444||Word(1)!=124||Word(21)!=0x30315844||Word(33)!=3||(Word(34)&4)==0!=flat||Word(35)!=1)throw Bad();
  int high=(int)Word(3),side=(int)Word(4),sizes=(int)Word(7);var format=Word(32);if(side is<1 or>MostSide||high is<1 or>MostSide||!flat&&high!=side||sizes<1||sizes>System.Numerics.BitOperations.Log2((uint)Math.Max(side,high))+1)throw Bad();
  var (one,blocks)=format switch{10=>(8,false),26 or 28 or 87=>(4,false),71=>(8,true),74 or 77 or 95 or 98=>(16,true),_=>throw Bad()};
  var parts=new List<Part>();var at=Head;for(var face=0;face<(flat?1:6);face++)for(var size=0;size<sizes;size++){int s=Math.Max(1,side>>size),h=Math.Max(1,high>>size);var bytes=blocks?(s+3)/4*((h+3)/4)*one:s*h*one;if(bytes>file.Length-at)throw Bad();parts.Add(new(face,size,s,at,bytes,h));at+=bytes;}
  return at==file.Length?(format,parts):throw Bad();
 }
 internal static int Upload(byte[] file,bool srgb,bool nearest,(TextureWrapMode Across,TextureWrapMode Down)? flat=null)
 {
  var all=flat is null?TextureTarget.TextureCubeMap:TextureTarget.Texture2D;var (format,parts)=Read(file,flat is not null);var id=GL.GenTexture();GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(all,id);GL.PixelStore(PixelStoreParameter.UnpackAlignment,1);
  foreach(var p in parts)
  {
   var to=flat is null?TextureTarget.TextureCubeMapPositiveX+p.Face:all;
   void Plain(PixelInternalFormat kept,PixelFormat order,PixelType type)=>GL.TexImage2D(to,p.Size,kept,p.Side,p.High,0,order,type,ref file[p.At]);
   void Packed(InternalFormat kept)=>GL.CompressedTexImage2D(to,p.Size,kept,p.Side,p.High,0,p.Bytes,ref file[p.At]);
   switch(format)
   {
    case 10:Plain(PixelInternalFormat.Rgba16f,PixelFormat.Rgba,PixelType.HalfFloat);break;
    case 26:Plain(PixelInternalFormat.R11fG11fB10f,PixelFormat.Rgb,PixelType.UnsignedInt10F11F11FRev);break;
    case 28:Plain(srgb?PixelInternalFormat.Srgb8Alpha8:PixelInternalFormat.Rgba8,PixelFormat.Rgba,PixelType.UnsignedByte);break;
    case 87:Plain(srgb?PixelInternalFormat.Srgb8Alpha8:PixelInternalFormat.Rgba8,PixelFormat.Bgra,PixelType.UnsignedByte);break;
    case 71:Packed(srgb?InternalFormat.CompressedSrgbAlphaS3tcDxt1Ext:InternalFormat.CompressedRgbaS3tcDxt1Ext);break;
    case 74:Packed(srgb?InternalFormat.CompressedSrgbAlphaS3tcDxt3Ext:InternalFormat.CompressedRgbaS3tcDxt3Ext);break;
    case 77:Packed(srgb?InternalFormat.CompressedSrgbAlphaS3tcDxt5Ext:InternalFormat.CompressedRgbaS3tcDxt5Ext);break;
    case 95:Packed(InternalFormat.CompressedRgbBptcUnsignedFloat);break;
    default:Packed(srgb?InternalFormat.CompressedSrgbAlphaBptcUnorm:InternalFormat.CompressedRgbaBptcUnorm);break;
   }
  }
  GL.PixelStore(PixelStoreParameter.UnpackAlignment,4);GL.Enable(EnableCap.TextureCubeMapSeamless);
  GL.TexParameter(all,TextureParameterName.TextureMaxLevel,parts.Max(p=>p.Size));GL.TexParameter(all,TextureParameterName.TextureMinFilter,(int)(nearest?TextureMinFilter.NearestMipmapNearest:TextureMinFilter.LinearMipmapLinear));GL.TexParameter(all,TextureParameterName.TextureMagFilter,(int)(nearest?TextureMagFilter.Nearest:TextureMagFilter.Linear));
  GL.TexParameter(all,TextureParameterName.TextureWrapS,(int)(flat?.Across??TextureWrapMode.ClampToEdge));GL.TexParameter(all,TextureParameterName.TextureWrapT,(int)(flat?.Down??TextureWrapMode.ClampToEdge));if(flat is null)GL.TexParameter(all,TextureParameterName.TextureWrapR,(int)TextureWrapMode.ClampToEdge);
  GL.BindTexture(all,0);return id;
 }
}
