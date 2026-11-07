namespace ValorantMvm;

// The picture on a screen, composed on the CPU so the raster viewport, Fast exports and the path tracer show the same texture:
// the media fitted into the screen's aspect (fill crops, fit letterboxes, stretch fills), then the CRT look: tube curvature (barrel
// distortion with rounded black corners and a soft vignette), scanlines (240 per screen height, averaged over each pixel so they never
// alias), phosphor glow (a wide blur added back) and flicker (a rolling bright band in the picture; the frame-to-frame brightness
// dip is in Emission). Pure functions of the inputs and replay time: renders are deterministic.
static class ScreenImage
{
 public const int Lines=240;
 internal sealed record Picture(byte[] Bgra,int Width,int Height,double R,double G,double B);
 static double Lin(double c)=>c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);
 static double Hash(long n){var x=(ulong)n*0x9E3779B97F4A7C15UL;x^=x>>31;x*=0xBF58476D1CE4E5B9UL;x^=x>>29;return(x>>11)/(double)(1UL<<53);}
 // The emission multiplier: brightness, dipping a little frame to frame (60 Hz) with flicker.
 internal static double Emission(ScreenSettings s,long timeMs)=>s.Brightness*(1-s.Flicker*(.05+.1*Hash((long)Math.Floor(timeMs*.06))));
 internal static (double X,double Y,double W,double H) MediaRect(string fit,double screenAspect,double mediaAspect)
 {
  if(fit==ScreenSettings.StretchMode||!(mediaAspect>0))return(0,0,1,1);
  var wide=mediaAspect>screenAspect;double w,h;
  if(fit==ScreenSettings.FitMode){w=wide?1:mediaAspect/screenAspect;h=wide?screenAspect/mediaAspect:1;}else{w=wide?mediaAspect/screenAspect:1;h=wide?1:screenAspect/mediaAspect;}
  return((1-w)/2,(1-h)/2,w,h);
 }
 internal static Picture Compose(byte[] src,int sw,int sh,ScreenSettings s,double aspect,int outWidth,long timeMs)
 {
  var w=Math.Max(2,outWidth);var h=Math.Max(2,(int)Math.Round(w/Math.Clamp(aspect,.1,10)));var rect=MediaRect(s.Fit,w/(double)h,sw/(double)sh);
  var k=s.Curvature*.2;var roll=s.Flicker>0?(timeMs/1000.0*.23)%1:-10;var rollGain=s.Flicker*.14;
  var colour=new float[w*h*3];var scan=new float[w*h];
  Parallel.For(0,h,y=>
  {
   for(var x=0;x<w;x++)
   {
    double cx=(x+.5)/w*2-1,cy=(y+.5)/h*2-1,r2=cx*cx+cy*cy,f=(1+k*r2)/(1+k);var px=cx*f;var py=cy*f;
    var o=y*w+x;var edge=Math.Min(1-Math.Abs(px),1-Math.Abs(py));if(edge<=0){scan[o]=0;continue;}
    var tube=k>0?Math.Clamp(edge/.012,0,1)*(1-.3*s.Curvature*r2):1;
    double u=(px+1)/2,v=(py+1)/2,mu=(u-rect.X)/rect.W,mv=(v-rect.Y)/rect.H;
    if(mu>=0&&mu<1&&mv>=0&&mv<1)
    {
     // Bilinear source sample.
     double fx=mu*sw-.5,fy=mv*sh-.5;int x0=(int)Math.Floor(fx),y0=(int)Math.Floor(fy);double ax=fx-x0,ay=fy-y0;int x1=Math.Min(sw-1,Math.Max(0,x0+1)),y1=Math.Min(sh-1,Math.Max(0,y0+1));x0=Math.Clamp(x0,0,sw-1);y0=Math.Clamp(y0,0,sh-1);
     for(var c=0;c<3;c++){double a=src[(y0*sw+x0)*4+c],b=src[(y0*sw+x1)*4+c],d=src[(y1*sw+x0)*4+c],e=src[(y1*sw+x1)*4+c];colour[o*3+c]=(float)(((a*(1-ax)+b*ax)*(1-ay)+(d*(1-ax)+e*ax)*ay)/255);}
    }
    // Scanlines: the mean of sin² over the pixel's height in tube space, so each line keeps its brightness at any size.
    double sl=1;if(s.Scanlines>0){var p0=(py+1)/2*Lines;var p1=p0+f*Lines/h;var span=Math.Max(1e-6,p1-p0);var mean=.5-(Math.Sin(2*Math.PI*p1)-Math.Sin(2*Math.PI*p0))/(4*Math.PI*span);sl=1-s.Scanlines*.6*mean;}
    var band=roll>-1?1+rollGain*Math.Exp(-Math.Pow((v-roll)/.06,2)):1;scan[o]=(float)(tube*sl*band);
   }
  });
  float[]? glow=null;if(s.Glow>0){glow=(float[])colour.Clone();var radius=Math.Max(1,w/48);for(var pass=0;pass<3;pass++){BoxBlur(glow,w,h,radius,true);BoxBlur(glow,w,h,radius,false);}}
  var bgra=new byte[w*h*4];double sr=0,sg=0,sb=0;var gain=s.Glow*.75;
  for(var o=0;o<w*h;o++)
  {
   // Channels stay in the source's B,G,R byte order.
   double b=colour[o*3]*scan[o],g=colour[o*3+1]*scan[o],r=colour[o*3+2]*scan[o];if(glow is not null&&scan[o]>0){b+=gain*glow[o*3];g+=gain*glow[o*3+1];r+=gain*glow[o*3+2];}
   bgra[o*4]=(byte)Math.Round(Math.Clamp(b,0,1)*255);bgra[o*4+1]=(byte)Math.Round(Math.Clamp(g,0,1)*255);bgra[o*4+2]=(byte)Math.Round(Math.Clamp(r,0,1)*255);bgra[o*4+3]=255;
   if((o&3)==0){sr+=Lin(Math.Clamp(r,0,1));sg+=Lin(Math.Clamp(g,0,1));sb+=Lin(Math.Clamp(b,0,1));}
  }
  var n=(w*h+3)/4;return new(bgra,w,h,sr/n,sg/n,sb/n);
 }
 static void BoxBlur(float[] c,int w,int h,int r,bool horizontal)
 {
  var lines=horizontal?h:w;var len=horizontal?w:h;
  Parallel.For(0,lines,l=>
  {
   var tmp=new float[len*3];int At(int i)=>(horizontal?l*w+i:i*w+l)*3;
   for(var ch=0;ch<3;ch++){double sum=0;for(var i=-r;i<=r;i++)sum+=c[At(Math.Clamp(i,0,len-1))+ch];for(var i=0;i<len;i++){tmp[i*3+ch]=(float)(sum/(2*r+1));sum+=c[At(Math.Min(len-1,i+r+1))+ch]-c[At(Math.Max(0,i-r))+ch];}}
   for(var i=0;i<len;i++)for(var ch=0;ch<3;ch++)c[At(i)+ch]=tmp[i*3+ch];
  });
 }
}
