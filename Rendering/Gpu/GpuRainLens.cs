using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;

namespace ValorantMvm;

// Rain on lens in the live viewport: the drops LensRain.Drops places at this replay time (uploaded as an 8-float-per-drop table), refracting
// the composed frame, before film grain. Mirrors LensRain.Run line for line; exports and traced frames run the CPU pass after downsampling.
sealed partial class GpuWorldRenderer
{
 const string FxRainLens="""
  uniform sampler2D uDrops;uniform int uDropCount;uniform float uBarHalf;
  vec3 disp(int x,int y){return texelFetch(uSrc,ivec2(clamp(x,0,uSrcSize.x-1),uSrcSize.y-1-clamp(y,0,uSrcSize.y-1)),0).rgb;}
  vec3 tap(float sx,float sy){float H=float(uSrcSize.y);float tx=sx*H-0.5;float ty=sy*H-0.5;float fx0=floor(tx);float fy0=floor(ty);float fx=tx-fx0;float fy=ty-fy0;int x=int(fx0);int y=int(fy0);
   vec3 a=disp(x,y);vec3 b=disp(x+1,y);vec3 d=disp(x,y+1);vec3 e=disp(x+1,y+1);vec3 top=a+(b-a)*fx;vec3 bottom=d+(e-d)*fx;return top+(bottom-top)*fy;}
  float drop(int i,int c){return texelFetch(uDrops,ivec2(c,i),0).r;}
  void main(){ivec2 p=ivec2(gl_FragCoord.xy);vec4 src=texelFetch(uSrc,p,0);int x=p.x;int y=uSrcSize.y-1-p.y;float ny=(float(y)+0.5)*2.0/float(uSrcSize.y)-1.0;if(abs(ny)>uBarHalf){outColor=src;return;}
   float H=float(uSrcSize.y);float px=(float(x)+0.5)/H;float py=(float(y)+0.5)/H;vec3 o=src.rgb;
   for(int i=0;i<uDropCount;i++)
   {
    float x0=drop(i,0);float y0=drop(i,1);float x1=drop(i,2);float y1=drop(i,3);float r=drop(i,4);float alpha=drop(i,5);float kind=drop(i,6);
    float abx=x1-x0;float aby=y1-y0;float ll=abx*abx+aby*aby;float h=ll>0.0?clamp(((px-x0)*abx+(py-y0)*aby)/ll,0.0,1.0):0.0;float qx=x0+abx*h;float qy=y0+aby*h;float dx=(px-qx)/r;float dy=(py-qy)/r;float l2=dx*dx+dy*dy;if(l2>=1.0)continue;
    float len=sqrt(l2);float cov=clamp((1.0-len)*r*H/1.2,0.0,1.0);vec3 c;
    if(abs(kind-1.0)>0.5)
    {
     float m=r*2.6;float sx=qx-dx*m;float sy=qy-dy*m;float k=0.3*r;c=(tap(sx,sy)+tap(sx+k,sy)+tap(sx-k,sy)+tap(sx,sy+k)+tap(sx,sy-k))*0.2;
     float rim=1.0-0.45*l2*l2;c=c*rim*1.03+0.02;float hx=dx+0.35;float hy=dy+0.42;float spec=0.45*exp(-(hx*hx+hy*hy)/0.025);c+=spec*(1.0-c);float glint=0.25*sstep(0.7,0.95,len)*max(0.0,dy);c+=glint*(1.0-c);
    }
    else{float m=r*1.2;c=tap(qx-dx*m,qy-dy*m)*0.94;}
    o+=(clamp(c,0.0,1.0)-o)*(cov*alpha);
   }
   outColor=vec4(o,src.a);}
  """;
 int rainLensTexture;
 internal int LastRainLensDrops {get;private set;}
 // On the bound draw framebuffer (the live viewport's last look step before grain).
 public void ApplyRainLens(int width,int height,CompositionSettings s,long timeMs)
 {
  LastRainLensDrops=0;if(!s.RainLensActive||width<=0||height<=0)return;var drops=LensRain.Drops(s,timeMs,(double)width/height);if(drops.Length==0)return;LastRainLensDrops=drops.Length;
  Guarded(width,height,draw=>
  {
   var p=FxProgram("rain-lens",FxRainLens);SetSource(p,width,height);int U(string n)=>GL.GetUniformLocation(p,n);
   GL.ActiveTexture(TextureUnit.Texture1);DataTexture(ref rainLensTexture,LensRain.Stride,drops.Length,LensRain.Pack(drops));GL.Uniform1(U("uDrops"),1);GL.ActiveTexture(TextureUnit.Texture0);
   GL.Uniform1(U("uDropCount"),drops.Length);GL.Uniform1(U("uBarHalf"),(float)LensRain.BarHalf(s,width,height));GL.BindVertexArray(fxVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);
  });
 }
 // Checks only: the viewport pass over an uploaded top-down BGRA frame.
 internal byte[] RainLensForChecks(byte[] topDown,int width,int height,CompositionSettings s,long timeMs)
 {
  GL.GetInteger(GetPName.FramebufferBinding,out var prior);var t=Target("checks",width,height,PixelInternalFormat.Rgba8);
  try
  {
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,t.Framebuffer);var bottomUp=new byte[topDown.Length];var row=width*4;for(var y=0;y<height;y++)System.Buffer.BlockCopy(topDown,y*row,bottomUp,(height-1-y)*row,row);
   GL.BindTexture(TextureTarget.Texture2D,t.Texture);GL.TexSubImage2D(TextureTarget.Texture2D,0,0,0,width,height,GlPixelFormat.Bgra,PixelType.UnsignedByte,bottomUp);
   ApplyRainLens(width,height,s,timeMs);GL.BindFramebuffer(FramebufferTarget.Framebuffer,t.Framebuffer);return ReadbackBgra(width,height);
  }
  finally{GL.BindFramebuffer(FramebufferTarget.Framebuffer,prior);}
 }
}
