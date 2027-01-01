using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

// The two noise pictures the game's engine makes for itself at start: random directions towards the edges of a cube, one for each point of a
// grid. How they are packed follows from how the game's shaders read them. Which direction lies where is this app's own draw, so a crack or a
// swirl has the game's grain but not the very same lines.
static class EngineNoise
{
 internal const int Side=16,Wide=128;
 static readonly (int X,int Y,int Z)[] Ways=[(0,1,1),(1,0,1),(1,1,0),(0,1,-1),(1,0,-1),(1,-1,0),(0,-1,1),(-1,0,1),(-1,1,0),(0,-1,-1),(-1,0,-1),(-1,-1,0)];
 sealed class Draw(uint seed){uint at=seed;internal (int X,int Y,int Z) Next(){at=at*196314165+907633515;return Ways[(int)((at>>9)/8388608.0*11.9999999)];}}
 // Rows of RGBA: a direction (0 is -1, 127 is 0, 254 is 1) and how far the point lies along it, plus 127. The last point on each side is the first again.
 internal static byte[] Volume()
 {
  var draw=new Draw(0x1234);var ways=new (int X,int Y,int Z)[(Side-1)*(Side-1)*(Side-1)];for(var i=0;i<ways.Length;i++)ways[i]=draw.Next();
  var data=new byte[Side*Side*Side*4];var o=0;
  for(var z=0;z<Side;z++)for(var y=0;y<Side;y++)for(var x=0;x<Side;x++)
  {var w=ways[(z%(Side-1)*(Side-1)+y%(Side-1))*(Side-1)+x%(Side-1)];data[o++]=(byte)(127+127*w.X);data[o++]=(byte)(127+127*w.Y);data[o++]=(byte)(127+127*w.Z);data[o++]=(byte)(127+w.X*x+w.Y*y+w.Z*z);}
  return data;
 }
 // The flat one is read point by point: 0 is -1, 136 is (nearly) 0, 255 is 1.
 internal static byte[] Flat()
 {
  var draw=new Draw(12345);var data=new byte[Wide*Wide*4];static byte Part(int v)=>v<0?(byte)0:v==0?(byte)136:(byte)255;
  for(var o=0;o<data.Length;o+=4){var w=draw.Next();data[o]=Part(w.X);data[o+1]=Part(w.Y);data[o+2]=Part(w.Z);data[o+3]=255;}
  return data;
 }
 internal static (int Volume,int Flat) Upload()
 {
  var volume=GL.GenTexture();GL.BindTexture(TextureTarget.Texture3D,volume);GL.TexImage3D(TextureTarget.Texture3D,0,PixelInternalFormat.Rgba8,Side,Side,Side,0,PixelFormat.Rgba,PixelType.UnsignedByte,Volume());Read(TextureTarget.Texture3D,true);
  var flat=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,flat);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,Wide,Wide,0,PixelFormat.Rgba,PixelType.UnsignedByte,Flat());Read(TextureTarget.Texture2D,false);
  return (volume,flat);
  static void Read(TextureTarget to,bool smooth)
  {
   GL.TexParameter(to,TextureParameterName.TextureMinFilter,(int)(smooth?TextureMinFilter.Linear:TextureMinFilter.Nearest));GL.TexParameter(to,TextureParameterName.TextureMagFilter,(int)(smooth?TextureMagFilter.Linear:TextureMagFilter.Nearest));
   foreach(var side in new[]{TextureParameterName.TextureWrapS,TextureParameterName.TextureWrapT,TextureParameterName.TextureWrapR})GL.TexParameter(to,side,(int)TextureWrapMode.Repeat);GL.TexParameter(to,TextureParameterName.TextureMaxLevel,0);GL.BindTexture(to,0);
  }
 }
}
