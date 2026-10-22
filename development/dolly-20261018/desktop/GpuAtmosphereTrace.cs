using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Path tracer side of the atmosphere: the sky on camera misses (display-referred, accumulated per pixel like the flat background it
// replaces), rain streaks and splashes from the raster lattices (same cells, seeds and times) added to the primary ray, and the uniforms.
sealed partial class GpuWorldRenderer
{
 internal const string AtmosphereTraceGlsl="""
uniform int uAtmWorldTris;uniform float uAtmNight;uniform ivec3 uRainBase,uRainMove,uRainDims;uniform vec3 uRainFrac,uRainCell,uRainHalf;uniform float uRainStreak,uRainDensity,uRainPixel;
uniform ivec2 uSplashBase,uSplashDims;uniform float uSplashCell,uSplashRange,uSplashPeriod;
float atmRnd(uint h){return float(h&16777215u)/16777216.0;}
// Rain streaks crossed by a camera ray before tmax: the raster streak (same cell, seed, axis, length and width) as a soft segment.
vec3 atmRainStreaks(vec3 o,vec3 d,float tmax){
 if(uAtmWet.w<=0.0||uRainDims.x<=0)return vec3(0.0);vec3 total=vec3(0.0);vec3 axis=normalize(uAtmFall.xyz);
 vec3 lo=vec3(uRainBase)*uRainCell+uRainFrac;vec3 hi=lo+vec3(uRainDims)*uRainCell;vec3 inv=1.0/(abs(d)+1e-20)*sign(d+1e-30);vec3 t0=(lo-o)*inv,t1=(hi-o)*inv;
 float tn=max(max(min(t0.x,t1.x),min(t0.y,t1.y)),max(min(t0.z,t1.z),0.0)),tf=min(min(max(t0.x,t1.x),max(t0.y,t1.y)),min(max(t0.z,t1.z),tmax));if(tn>=tf)return total;
 vec3 sky=atmSkyBase(vec3(0.0,0.0,1.0));vec3 colour=(sky*0.85+uAtmLightColor*0.18+vec3(0.62,0.70,1.0)*uAtmFlash.w*0.6)*(0.5+0.5*uAtmWet.w)*1.6;
 vec3 q=(o+d*tn-uRainFrac)/uRainCell;ivec3 cell=ivec3(floor(q));ivec3 stp=ivec3(sign(d));vec3 next=((vec3(cell)+max(vec3(stp),0.0))*uRainCell+uRainFrac-o)*inv;vec3 delta=abs(uRainCell*inv);float tc=tn;
 for(int i=0;i<160&&tc<tf;i++){
  // The streak of this cell and of the cell above (a streak can hang into the next cell down).
  for(int k=0;k<2;k++){
   ivec3 j=cell+ivec3(0,0,k);ivec3 id=j-uRainMove;uint h=pcg(uint(id.x)*73856093u^pcg(uint(id.y)*19349663u^pcg(uint(id.z)*83492791u+7u)));
   if(atmRnd(pcg(h+4u))>uRainDensity)continue;vec3 jit=vec3(atmRnd(h),atmRnd(pcg(h+1u)),atmRnd(pcg(h+2u)));float size=atmRnd(pcg(h+3u));
   vec3 p=(vec3(j)+jit)*uRainCell+uRainFrac;if(atmCoverHeight(p.xy)>p.z-5.0)continue;vec3 rel=(p-uEye)/uRainHalf;float alpha=1.0-smoothstep(0.72,1.0,length(rel));if(alpha<=0.0)continue;
   float len=uRainStreak*(0.55+0.9*size);vec3 a=p-axis*len*0.5;vec3 w0=o-a;float b=dot(d,axis);float den=1.0-b*b;if(den<1e-6)continue;
   float s=clamp((dot(w0,axis)-b*dot(w0,d))/den,0.0,len);vec3 c=a+axis*s;float tm=dot(c-o,d);if(tm<=25.0||tm>tf)continue;float dist2=dot(o+d*tm-c,o+d*tm-c);
   float width=max(0.12+0.18*size,tm*uRainPixel*0.8);if(dist2>width*width)continue;
   float along=abs(s/len*2.0-1.0);float shape=(1.0-dist2/(width*width))*(1.0-pow(along,3.0));
   alpha*=0.55*(0.45+0.55*uAtmWet.w)*min(1.0,0.32/width)*smoothstep(25.0,140.0,tm);total+=colour*shape*alpha;}
  if(next.x<next.y&&next.x<next.z){tc=next.x;next.x+=delta.x;cell.x+=stp.x;}else if(next.y<next.z){tc=next.y;next.y+=delta.y;cell.y+=stp.y;}else{tc=next.z;next.z+=delta.z;cell.z+=stp.z;}
 }
 return total;}
// Splashes crossed by a camera ray: the raster splash of each ground cell along the ray's ground track (within the splash range).
vec3 atmSplashes(vec3 o,vec3 d,float tmax){
 if(uAtmFall.w<=0.0||uSplashDims.x<=0||uAtmCoverOn==0)return vec3(0.0);vec3 total=vec3(0.0);vec2 dd=d.xy;float l=length(dd);if(l<1e-4)return total;vec2 dn=dd/l;
 float range=min(tmax,uSplashRange*1.6);vec2 q=o.xy/uSplashCell;ivec2 cell=ivec2(floor(q));ivec2 stp=ivec2(sign(dn));vec2 inv=1.0/(abs(dn)+1e-20)*sign(dn+1e-30);
 vec2 next=((vec2(cell)+max(vec2(stp),0.0))*uSplashCell-o.xy)*inv;vec2 delta=abs(uSplashCell*inv);float ground=0.0;
 vec3 sky=atmSkyBase(vec3(0.0,0.0,1.0));vec3 colour=(sky*0.95+uAtmLightColor*0.25+vec3(0.62,0.70,1.0)*uAtmFlash.w*0.6)*1.6;
 for(int i=0;i<96&&ground/l<range;i++){
  uint h=pcg(uint(cell.x)*73856093u^pcg(uint(cell.y)*19349663u+11u));float x=uAtmMotion.w/uSplashPeriod+atmRnd(h);float k=floor(x);float age=(x-k)*uSplashPeriod;uint e=pcg(h^uint(int(k))*2654435761u);
  if(age<0.2&&atmRnd(e)<uAtmFall.w*(0.35+0.65*uAtmWet.w)){
   vec2 xy=(vec2(cell)+vec2(atmRnd(pcg(e+1u)),atmRnd(pcg(e+2u))))*uSplashCell;float z=atmCoverHeight(xy);
   if(z>-1e8&&length(xy-uEye.xy)<uSplashRange){vec3 c=vec3(xy,z+1.5+4.0*smoothstep(0.0,0.18,age));float tm=dot(c-o,d);
    if(tm>40.0&&tm<tmax){float r=(2.0+9.0*smoothstep(0.0,0.18,age))*(0.7+0.6*atmRnd(pcg(e+3u)));float wide=max(r,tm*uRainPixel*1.2);vec3 m=o+d*tm-c;float d2=dot(m,m);
     if(d2<wide*wide){float rr=sqrt(d2)/wide;float crown=smoothstep(0.35,0.6,rr)*(1.0-smoothstep(0.8,1.0,rr));total+=colour*crown*min(1.0,r*r/(wide*wide)*1.5)*(1.0-smoothstep(0.10,0.20,age))*(1.0-age*3.0);}}}}
  if(next.x<next.y){ground=next.x;next.x+=delta.x;cell.x+=stp.x;}else{ground=next.y;next.y+=delta.y;cell.y+=stp.y;}
 }
 return total;}
""";
 static string TraceShaderSource=>TraceShader.Replace("ATMOSPHERE_COMMON",AtmosphereGlsl).Replace("ATMOSPHERE_TRACE",AtmosphereTraceGlsl);
 bool traceAtmosphereSky;
 // Sets the atmosphere for one trace sample on the active trace program (the frame's settings and time).
 void SetTraceAtmosphere(int p,ReplayFrame frame,CompositionSettings lens,bool inRealm)
 {
  var a=sourceLight is not null&&Environment.GetEnvironmentVariable("MVM_ATMOSPHERE_OFF")!="1"?AtmosphereModel.Frame(lens,frame.TimeMs,sourceLight.SunDirectionNative,inRealm):AtmosphereFrame.Off;
  if(a.Wet||a.RainOn)EnsureCoverMap(frame.Camera);if(a.Night>0)EnsureLampGrid();GL.UseProgram(p);
  var pixel=2*Math.Tan(frame.Camera.Fov*Math.PI/360)/Math.Max(1,traceW);SetAtmosphereUniforms(p,a,pixel,true);traceAtmosphereSky=a.Sky;
  int L(string n)=>AtmLoc(p,n);GL.Uniform1(L("uAtmWorldTris"),worldTris);GL.Uniform1(L("uAtmWetOn"),a.Active?1:0);GL.Uniform1(L("uAtmNight"),a.Night);
  if(a.RainOn&&a.Rain>0)
  {
   var cell=AtmosphereRain.CellCm(a.Rain);var half=AtmosphereRain.Half;var w=AtmosphereRain.Lattice(a,cell,frame.Camera,frame.TimeMs);
   GL.Uniform3(L("uRainBase"),w.Base.X,w.Base.Y,w.Base.Z);GL.Uniform3(L("uRainMove"),w.Move.X,w.Move.Y,w.Move.Z);GL.Uniform3(L("uRainDims"),w.Dims.X,w.Dims.Y,w.Dims.Z);GL.Uniform3(L("uRainFrac"),(float)w.Frac.X,(float)w.Frac.Y,(float)w.Frac.Z);
   GL.Uniform3(L("uRainCell"),(float)cell.X,(float)cell.Y,(float)cell.Z);GL.Uniform3(L("uRainHalf"),(float)half.X,(float)half.Y,(float)half.Z);GL.Uniform1(L("uRainStreak"),(float)AtmosphereRain.StreakCm(a));GL.Uniform1(L("uRainDensity"),(float)(.35+.65*a.Rain));GL.Uniform1(L("uRainPixel"),(float)pixel);
   var sc=AtmosphereRain.SplashCellCm;var range=AtmosphereRain.SplashRangeCm;GL.Uniform2(L("uSplashBase"),(int)Math.Floor((frame.Camera.X-range)/sc),(int)Math.Floor((frame.Camera.Y-range)/sc));var n=(int)Math.Ceiling(2*range/sc)+1;
   GL.Uniform2(L("uSplashDims"),a.Splashes>0?n:0,n);GL.Uniform1(L("uSplashCell"),(float)sc);GL.Uniform1(L("uSplashRange"),(float)range);GL.Uniform1(L("uSplashPeriod"),(float)AtmosphereRain.SplashPeriodS(a.Rain));
  }
  else{GL.Uniform3(L("uRainDims"),0,0,0);GL.Uniform2(L("uSplashDims"),0,0);}
 }
}
