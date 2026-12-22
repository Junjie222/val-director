using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// A gun's outline from the side, muzzle to the right, drawn from the gun mesh the replay itself uses: a white picture with coverage as alpha.
static class GunSilhouette
{
 const int Width=384,Super=3;
 // Parts hold 12 floats per vertex, position first, in gun space: X along the barrel, Z up.
 internal static BitmapSource? Build(IReadOnlyList<(float[] Vertices,int[] Indices)> parts)
 {
  float x0=float.MaxValue,x1=float.MinValue,z0=float.MaxValue,z1=float.MinValue;foreach(var (v,index) in parts)foreach(var i in index){var x=v[i*12];var z=v[i*12+2];x0=Math.Min(x0,x);x1=Math.Max(x1,x);z0=Math.Min(z0,z);z1=Math.Max(z1,z);}
  if(!(x1-x0>1)||!(z1-z0>.5))return null;var w=Width*Super;var scale=(w-2)/(x1-x0);var h=(int)Math.Ceiling((z1-z0)*scale)+2;if(h>w*2)return null;h=(h+Super-1)/Super*Super;var filled=new bool[w*h];
  foreach(var (v,index) in parts)for(var t=0;t+2<index.Length;t+=3)Fill(v,index[t],index[t+1],index[t+2]);
  var outW=Width;var outH=h/Super;var pixels=new byte[outW*outH*4];for(var y=0;y<outH;y++)for(var x=0;x<outW;x++){var n=0;for(var b=0;b<Super;b++)for(var a=0;a<Super;a++)if(filled[(y*Super+b)*w+x*Super+a])n++;var c=(byte)Math.Round(n*244d/(Super*Super));var o=(y*outW+x)*4;pixels[o]=pixels[o+1]=pixels[o+2]=c;pixels[o+3]=(byte)Math.Round(n*255d/(Super*Super));}
  var bitmap=BitmapSource.Create(outW,outH,96,96,PixelFormats.Pbgra32,null,pixels,outW*4);bitmap.Freeze();return bitmap;

  void Fill(float[] v,int i,int j,int k)
  {
   (double X,double Y) At(int n)=>((v[n*12]-x0)*scale+1,(z1-v[n*12+2])*scale+1);var a=At(i);var b=At(j);var c=At(k);var area=(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);if(Math.Abs(area)<1e-9)return;if(area<0)(b,c)=(c,b);
   int left=Math.Max(0,(int)Math.Floor(Math.Min(a.X,Math.Min(b.X,c.X)))),right=Math.Min(w-1,(int)Math.Ceiling(Math.Max(a.X,Math.Max(b.X,c.X)))),top=Math.Max(0,(int)Math.Floor(Math.Min(a.Y,Math.Min(b.Y,c.Y)))),bottom=Math.Min(h-1,(int)Math.Ceiling(Math.Max(a.Y,Math.Max(b.Y,c.Y))));
   static double Side((double X,double Y) p,(double X,double Y) q,double x,double y)=>(q.X-p.X)*(y-p.Y)-(q.Y-p.Y)*(x-p.X);
   for(var y=top;y<=bottom;y++)for(var x=left;x<=right;x++)if(!filled[y*w+x]&&Side(a,b,x+.5,y+.5)>=0&&Side(b,c,x+.5,y+.5)>=0&&Side(c,a,x+.5,y+.5)>=0)filled[y*w+x]=true;
  }
 }
}
