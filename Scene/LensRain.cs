namespace ValorantMvm;

// Rain on lens (Scene > Weather > Rain on lens): drops land on the camera lens as small splash dots, refract the picture behind them (a
// water bead is a tiny ball lens: the view through it is inverted and magnified, with a darker rim and a highlight), then bead, dry out or
// run down the glass leaving a wet trail. A final screen-space pass on the output grid, after supersampling and before film grain: on the
// CPU here for Fast raster exports, traced frames and the Rendered viewport, and in GLSL (GpuRainLens.cs, the same drops and formulas) for
// the live viewport. Stateless: every drop is a seeded slot that cycles on replay time, so seeking renders exactly what playback reaches
// and every render of a frame is the same. A slot lands a drop only when it rains at its landing time (Intensity x Amount, sampled from the
// scene keys). While it rains new drops keep replacing the old; once the rain is off nothing knocks them off and the drops left on the glass dry
// slowly over several seconds, so keying the rain off mid-shot lets the lens dry instead of clearing it.
// Shapes are placed in frame heights, so the pattern is the same at every output size. MVM_RAIN_LENS_OFF=1 draws no drops.
static class LensRain
{
 internal const int Slots=128,Stride=8;
 const double MinPeriodS=1.6,PeriodRangeS=3.2,DryStepMs=50;
 internal const double MaxLifeS=MinPeriodS+PeriodRangeS,DryRate=.7,MaxDryS=MaxLifeS/DryRate;
 internal static bool Off=>Environment.GetEnvironmentVariable("MVM_RAIN_LENS_OFF")=="1";
 internal readonly record struct State(double Intensity,double Amount,double Size);
 // One shape on the glass, in frame heights from the top left: a segment (X0,Y0)-(X1,Y1) of this radius (a dot when the ends meet).
 // Kind 0 = a drop, 1 = the wet trail behind a running drop, 2 = a splash dot. LandedS and Slot name the drop (checks only).
 internal readonly record struct Drop(float X0,float Y0,float X1,float Y1,float Radius,float Alpha,int Kind,double LandedS,int Slot);
 // The rain at another replay time: a keyed property from its scene keys (its Scene value outside the keyed span), the rest from this frame.
 internal static Func<double,State> History(CompositionSettings frame)
 {
  var own=new State(frame.RainIntensity,frame.RainLensAmount,frame.RainLensDropSize);var keys=RenderSettings.SceneKeys;
  bool ki=keys.Has("rain.intensity"),ka=keys.Has("rain.lens-amount"),ks=keys.Has("rain.lens-size");if(!ki&&!ka&&!ks)return _=>own;var baseline=RenderSettings.Composition;
  double V(bool keyed,string id,double t,double scene,double unkeyed)=>!keyed?unkeyed:keys.SampleProperty(id,t) is { } v?v[0]:scene;
  return t=>new(V(ki,"rain.intensity",t,baseline.RainIntensity,own.Intensity),V(ka,"rain.lens-amount",t,baseline.RainLensAmount,own.Amount),V(ks,"rain.lens-size",t,baseline.RainLensDropSize,own.Size));
 }
 static double R(int slot,long epoch,int channel){unchecked{var h=FilmGrain.Hash((uint)slot*0x9E3779B9u^0x68E31DA4u);h=FilmGrain.Hash(h^(uint)epoch);h=FilmGrain.Hash(h^(uint)(epoch>>32)*0x27D4EB2Du);h=FilmGrain.Hash(h+(uint)channel*0x85EBCA6Bu);return (h>>8)/16777216d;}}
 static double Smooth(double a,double b,double x){var t=Math.Clamp((x-a)/(b-a),0,1);return t*t*(3-2*t);}
 // The shapes on the lens at this replay time, in drawing order: trails, then splash dots, then the drops over them.
 internal static Drop[] Drops(CompositionSettings s,double timeMs,double aspect,Func<double,State>? history=null)
 {
  if(!s.RainLensActive||Off||!double.IsFinite(timeMs)||!(aspect>0))return [];
  history??=History(s);var t=timeMs/1000;
  // Drying clock: one second per second while it rains, slower (DryRate) once it is off; piecewise constant on an absolute 50 ms grid.
  var steps=(int)Math.Ceiling(MaxDryS*1000/DryStepMs)+2;var first=Math.Floor(timeMs/DryStepMs)-steps+1;var rate=new double[steps];var clock=new double[steps+1];
  for(var i=0;i<steps;i++){rate[i]=1-(1-DryRate)*(1-Math.Clamp(history((first+i)*DryStepMs).Intensity/.1,0,1));clock[i+1]=clock[i]+rate[i]*DryStepMs/1000;}
  double Clock(double ms){var u=Math.Clamp(ms/DryStepMs-first,0,steps);var i=Math.Min((int)Math.Floor(u),steps-1);return clock[i]+rate[i]*(u-i)*DryStepMs/1000;}
  var now=Clock(timeMs);var trails=new List<Drop>();var dots=new List<Drop>();var drops=new List<Drop>();
  for(var j=0;j<Slots;j++)
  {
   var period=MinPeriodS+PeriodRangeS*R(j,0,100);var phase=R(j,0,101)*period;var current=(long)Math.Floor((t-phase)/period);
   // This slot's landings that can still be wet: the current one, and older ones only while the rain is off (they outlive their cycle).
   for(var k=current-(long)Math.Ceiling(MaxDryS/MinPeriodS);k<=current;k++)
   {
    var landed=phase+k*period;var age=t-landed;if(age<0||now-Clock(landed*1000)>=period*.98)continue;
    var st=history(landed*1000);var chance=Math.Clamp(st.Intensity,0,1)*Math.Clamp(st.Amount,0,1);if(chance<=0||R(j,k,0)>=chance)continue;
    var size=Math.Clamp(st.Size,.25,3);var type=R(j,k,1);var runner=type<.12+.18*Smooth(.8,2.2,size);var bead=!runner&&type<.6;
    var r0=size*(.007+.026*R(j,k,2)*R(j,k,2))*(runner?1.25:1);
    var life=runner?period*.98:bead?period*(.55+.4*R(j,k,3)):Math.Min(.8+1.4*R(j,k,3),period*.98);
    var wet=now-Clock(landed*1000);if(wet>=life)continue;
    var alpha=(1-Smooth(.5*life,life,wet))*(.7+.3*R(j,k,4));var r=r0*(.55+.45*Smooth(0,.07,age))*(1-.35*Smooth(.25*life,life,wet));
    double x=R(j,k,5)*aspect,y=R(j,k,6),x1=x,y1=y;
    // A heavy drop holds, then slides down, speeding up and wavering a little, and leaves a thin wet trail from where it landed.
    if(runner)
    {
     var hold=.2+.8*R(j,k,7);
     if(age>hold){var a=age-hold;y1=y+.5*(.25+.45*R(j,k,8))*a*a;x1=x+.006*Math.Sin(6*a+j);if(y1-r>1.05)continue;trails.Add(new((float)x,(float)y,(float)x1,(float)y1,(float)(.32*r),(float)(.5*alpha),1,landed,j));}
    }
    // The splash: two to four satellite dots around the impact that dry within a second.
    var count=2+(int)(R(j,k,9)*3);
    for(var m=0;m<count;m++)
    {
     var dotLife=.25+.45*R(j,k,20+m);if(wet>=dotLife)continue;var a2=(1-Smooth(.4*dotLife,dotLife,wet))*.8*Smooth(0,.04,age);if(a2<=0)continue;
     var angle=2*Math.PI*R(j,k,30+m);var dist=(1.5+1.3*R(j,k,40+m))*r0;var dx=(float)(x+Math.Cos(angle)*dist);var dy=(float)(y+Math.Sin(angle)*dist);
     dots.Add(new(dx,dy,dx,dy,(float)((.16+.16*R(j,k,50+m))*r0),(float)a2,2,landed,j));
    }
    drops.Add(new((float)x1,(float)y1,(float)x1,(float)y1,(float)r,(float)alpha,0,landed,j));
   }
  }
  return [..trails,..dots,..drops];
 }
 internal static float[] Pack(Drop[] drops)
 {
  var p=new float[drops.Length*Stride];for(var i=0;i<drops.Length;i++){var d=drops[i];var o=i*Stride;p[o]=d.X0;p[o+1]=d.Y0;p[o+2]=d.X1;p[o+3]=d.Y1;p[o+4]=d.Radius;p[o+5]=d.Alpha;p[o+6]=d.Kind;}return p;
 }
 internal static double BarHalf(CompositionSettings s,int width,int height)=>s.LetterboxAspect>0?Math.Min(1,width/(s.LetterboxAspect*height)):1;
 // Top-down BGRA (Fast and traced frames). Without rain on the lens the input itself is returned (ApplyFilm's grain step copies it).
 internal static byte[] Apply(byte[] pixels,int width,int height,CompositionSettings s,long timeMs)
 {
  ArgumentNullException.ThrowIfNull(pixels);ArgumentNullException.ThrowIfNull(s);if(!s.RainLensActive||Off)return pixels;
  if(width<=0||height<=0||pixels.Length!=checked(width*height*4))throw new ArgumentException("Rain on the lens needs one complete BGRA frame.");
  var drops=Drops(s,timeMs,(double)width/height);return drops.Length==0?pixels:Shade(pixels,width,height,drops,BarHalf(s,width,height));
 }
 // 16-bit display RGBA (deep exports); alpha is kept.
 internal static ushort[] Apply(ushort[] pixels,int width,int height,CompositionSettings s,long timeMs)
 {
  ArgumentNullException.ThrowIfNull(pixels);ArgumentNullException.ThrowIfNull(s);if(!s.RainLensActive||Off)return pixels;
  if(width<=0||height<=0||pixels.Length!=checked(width*height*4))throw new ArgumentException("Rain on the lens needs one complete RGBA16 frame.");
  var drops=Drops(s,timeMs,(double)width/height);if(drops.Length==0)return pixels;var output=(ushort[])pixels.Clone();
  static ushort Q(float v)=>(ushort)Math.Clamp((int)MathF.Round(Math.Clamp(v,0f,1f)*65535f,MidpointRounding.AwayFromZero),0,65535);
  Run(width,height,drops,BarHalf(s,width,height),(x,y,c)=>pixels[(Math.Clamp(y,0,height-1)*width+Math.Clamp(x,0,width-1))*4+c]/65535f,(x,y,r,g,b)=>{var i=(y*width+x)*4;output[i]=Q(r);output[i+1]=Q(g);output[i+2]=Q(b);});
  return output;
 }
 internal static byte[] Shade(byte[] pixels,int width,int height,Drop[] drops,double barHalf=1)
 {
  var output=(byte[])pixels.Clone();static byte Q(float v)=>(byte)Math.Clamp((int)MathF.Round(Math.Clamp(v,0f,1f)*255f,MidpointRounding.AwayFromZero),0,255);
  Run(width,height,drops,barHalf,(x,y,c)=>pixels[(Math.Clamp(y,0,height-1)*width+Math.Clamp(x,0,width-1))*4+2-c]/255f,(x,y,r,g,b)=>{var i=(y*width+x)*4;output[i+2]=Q(r);output[i+1]=Q(g);output[i]=Q(b);});
  return output;
 }
 static float Sstep(float a,float b,float x){var t=Math.Clamp((x-a)/(b-a),0f,1f);return t*t*(3f-2f*t);}
 // Display values 0-1 (channel 0 R, 1 G, 2 B); each shape blends over the result in order, always refracting the unchanged input.
 // Float arithmetic in the order of the GLSL in GpuRainLens.cs.
 static void Run(int width,int height,Drop[] drops,double barHalf,Func<int,int,int,float> at,Action<int,int,float,float,float> put)
 {
  var H=(float)height;
  Parallel.For(0,height,y=>
  {
   var ny=(y+.5)*2/height-1;if(Math.Abs(ny)>barHalf)return;var py=(y+.5f)/H;float[]? row=null;bool[]? touched=null;
   (float R,float G,float B) Tap(float sx,float sy)
   {
    var tx=sx*H-.5f;var ty=sy*H-.5f;var fx0=MathF.Floor(tx);var fy0=MathF.Floor(ty);var fx=tx-fx0;var fy=ty-fy0;var x0=(int)fx0;var y0=(int)fy0;
    float C(int c){float a=at(x0,y0,c),b=at(x0+1,y0,c),d=at(x0,y0+1,c),e=at(x0+1,y0+1,c);var top=a+(b-a)*fx;var bottom=d+(e-d)*fx;return top+(bottom-top)*fy;}
    return(C(0),C(1),C(2));
   }
   foreach(var d in drops)
   {
    if(py<Math.Min(d.Y0,d.Y1)-d.Radius||py>Math.Max(d.Y0,d.Y1)+d.Radius)continue;
    var xa=Math.Max(0,(int)MathF.Floor((Math.Min(d.X0,d.X1)-d.Radius)*H)-1);var xb=Math.Min(width-1,(int)MathF.Ceiling((Math.Max(d.X0,d.X1)+d.Radius)*H)+1);if(xa>xb)continue;
    if(row is null){row=new float[width*3];touched=new bool[width];for(var x=0;x<width;x++){row[x*3]=at(x,y,0);row[x*3+1]=at(x,y,1);row[x*3+2]=at(x,y,2);}}
    float abx=d.X1-d.X0,aby=d.Y1-d.Y0;var ll=abx*abx+aby*aby;
    for(var x=xa;x<=xb;x++)
    {
     var px=(x+.5f)/H;var h=ll>0f?Math.Clamp(((px-d.X0)*abx+(py-d.Y0)*aby)/ll,0f,1f):0f;var qx=d.X0+abx*h;var qy=d.Y0+aby*h;var dx=(px-qx)/d.Radius;var dy=(py-qy)/d.Radius;var l2=dx*dx+dy*dy;if(l2>=1f)continue;
     var len=MathF.Sqrt(l2);var cov=Math.Clamp((1f-len)*d.Radius*H/1.2f,0f,1f);float cr,cg,cb;
     if(d.Kind!=1)
     {
      var m=d.Radius*2.6f;var sx=qx-dx*m;var sy=qy-dy*m;var k=.3f*d.Radius;var t0=Tap(sx,sy);var t1=Tap(sx+k,sy);var t2=Tap(sx-k,sy);var t3=Tap(sx,sy+k);var t4=Tap(sx,sy-k);
      cr=(t0.R+t1.R+t2.R+t3.R+t4.R)*.2f;cg=(t0.G+t1.G+t2.G+t3.G+t4.G)*.2f;cb=(t0.B+t1.B+t2.B+t3.B+t4.B)*.2f;
      var rim=1f-.45f*l2*l2;cr=cr*rim*1.03f+.02f;cg=cg*rim*1.03f+.02f;cb=cb*rim*1.03f+.02f;
      var hx=dx+.35f;var hy=dy+.42f;var spec=.45f*MathF.Exp(-(hx*hx+hy*hy)/.025f);cr+=spec*(1f-cr);cg+=spec*(1f-cg);cb+=spec*(1f-cb);
      var glint=.25f*Sstep(.7f,.95f,len)*Math.Max(0f,dy);cr+=glint*(1f-cr);cg+=glint*(1f-cg);cb+=glint*(1f-cb);
     }
     else{var m=d.Radius*1.2f;var t=Tap(qx-dx*m,qy-dy*m);cr=t.R*.94f;cg=t.G*.94f;cb=t.B*.94f;}
     var a=cov*d.Alpha;var o=x*3;row[o]+=(Math.Clamp(cr,0f,1f)-row[o])*a;row[o+1]+=(Math.Clamp(cg,0f,1f)-row[o+1])*a;row[o+2]+=(Math.Clamp(cb,0f,1f)-row[o+2])*a;touched![x]=true;
    }
   }
   if(row is not null)for(var x=0;x<width;x++)if(touched![x])put(x,y,row[x*3],row[x*3+1],row[x*3+2]);
  });
 }
}
