using static ValorantMvm.CompositionProcessor;
namespace ValorantMvm;
// Native16 counterpart of the shared lens algorithm; only metering uses a display8 grid.
static class DeepLook
{
 static readonly float[] Linear16=Enumerable.Range(0,65536).Select(i=>(float)DeepOverlays.ToLinear(i/65535d)).ToArray();
 static ushort Quantize(float v)=>(ushort)Math.Clamp((int)Math.Round(Math.Clamp(RequireFiniteDisplayColour(v),0f,1f)*65535f),0,65535);
 internal static ushort[] Compose(ushort[] pixels,int width,int height,CompositionSettings s,LookFrame frame)
 {
  var output=(ushort[])pixels.Clone();
  var p=Params(s,ExposureFor(s,frame,()=>AutoExposureMath.MeteredLog2(AutoExposureMath.MeterGrid(DeepFrame.Display(pixels,width,height).QuantizedBgra(),width,height))));
  (float R,float G,float B) Lin(int x,int y){var k=(Math.Clamp(y,0,height-1)*width+Math.Clamp(x,0,width-1))*4;return(Linear16[pixels[k]],Linear16[pixels[k+1]],Linear16[pixels[k+2]]);}
  // Bilinear linear-light sample at texel coordinates (pixel centres at integers), clamped at the frame edge.
  float Sample(float tx,float ty,int channel)
  {
   var fx0=MathF.Floor(tx);var fy0=MathF.Floor(ty);var fx=tx-fx0;var fy=ty-fy0;var x=(int)Math.Clamp(fx0,-2f,width+1f);var y=(int)Math.Clamp(fy0,-2f,height+1f);var c=channel;
   float At(int xx,int yy)=>Linear16[pixels[(Math.Clamp(yy,0,height-1)*width+Math.Clamp(xx,0,width-1))*4+c]];
   var a=At(x,y);var b=At(x+1,y);var d=At(x,y+1);var e=At(x+1,y+1);var top=a+(b-a)*fx;var bottom=d+(e-d)*fx;return top+(bottom-top)*fy;
  }
  var maps=s.FlareActive?LensFlareMath.Compute(width,height,(x,y)=>{var c=Lin(x,y);return s.ClassicFlare?c:GradeF(c.R,c.G,c.B,p);},s,frame.Sun,Lin):null;
  var bloomStep=Math.Max(1,(int)Math.Floor(Math.Min(width,height)*.006));var barHalf=s.LetterboxAspect>0?Math.Min(1,width/(s.LetterboxAspect*height)):1;var k=AberrationScale(s);var cx=width*.5f;var cy=height*.5f;
  var bloom=(float)s.Bloom;var vignette=(float)s.Vignette;
  Parallel.For(0,height,y=>
  {
   Span<float> scratch=stackalloc float[4];var ny=(y+.5)*2/height-1;
   for(var x=0;x<width;x++)
   {
    var i=(y*width+x)*4;if(Math.Abs(ny)>barHalf){output[i]=output[i+1]=output[i+2]=0;output[i+3]=65535;continue;}
    var own=Lin(x,y);float lr=own.R,lg=own.G,lb=own.B;
    if(k>0){var dx=x+.5f-cx;var dy=y+.5f-cy;lr=Sample(cx+dx*(1f+k)-.5f,cy+dy*(1f+k)-.5f,0);lb=Sample(cx+dx*(1f-k)-.5f,cy+dy*(1f-k)-.5f,2);}
    var c=GradeF(lr,lg,lb,p);var red=c.R;var green=c.G;var blue=c.B;
    if(bloom>0)
    {
     float br=0,bg=0,bb=0;
     for(var oy=-1;oy<=1;oy++)for(var ox=-1;ox<=1;ox++){var t=Lin(x+ox*bloomStep,y+oy*bloomStep);var q=GradeF(t.R,t.G,t.B,p);var weight=(ox==0?2f:1f)*(oy==0?2f:1f)/16f;var l=.2126f*q.R+.7152f*q.G+.0722f*q.B;var bright=Math.Max(0f,l-.65f)/Math.Max(l,.00001f);br+=q.R*bright*weight;bg+=q.G*bright*weight;bb+=q.B*bright*weight;}
     red+=br*bloom*.8f;green+=bg*bloom*.8f;blue+=bb*bloom*.8f;
    }
    var nx=(x+.5f)*2f/width-1f;var nyf=(y+.5f)*2f/height-1f;var shade=Math.Clamp(1f-vignette*(nx*nx+nyf*nyf)*.6f,0f,1f);
    float dr=EncodeF(red*shade),dg=EncodeF(green*shade),db=EncodeF(blue*shade);
    if(maps is not null){var f=LensFlareMath.Composite(maps,(x+.5f)/width,(y+.5f)/height,dr,dg,db,s,scratch);dr=f.R;dg=f.G;db=f.B;}
    output[i]=Quantize(dr);output[i+1]=Quantize(dg);output[i+2]=Quantize(db);
   }
  });return output;
 }
}
