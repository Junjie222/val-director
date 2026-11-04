using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Path tracer side of the atmosphere: the sky on camera misses (display-referred, accumulated per pixel like the flat background it
// replaces), rain streaks and splashes from the raster lattices (same cells, seeds and times) added to the primary ray, and the uniforms.
sealed partial class GpuWorldRenderer
{
 internal const string AtmosphereTraceGlsl="""
uniform int uAtmWorldTris;uniform float uAtmNight;uniform int uAtmNightLamps;uniform ivec3 uRainBase,uRainMove,uRainDims;uniform vec3 uRainFrac,uRainCell,uRainHalf;uniform float uRainStreak,uRainDensity,uRainPixel;
uniform int uAtmPovMatFirst,uAtmPovMatLast;
uniform ivec2 uSplashBase,uSplashDims;uniform float uSplashCell,uSplashRange,uSplashPeriod;
float atmRnd(uint h){return float(h&16777215u)/16777216.0;}
// Rain streaks crossed by a camera ray before tmax: the raster streak (same cell, seed, axis, length and width) as a soft segment.
vec3 atmRainStreaks(vec3 o,vec3 d,float tmax){
 if(uAtmWet.w<=0.0||uRainDims.x<=0)return vec3(0.0);vec3 total=vec3(0.0);vec3 axis=normalize(uAtmFall.xyz);
 vec3 lo=vec3(uRainBase)*uRainCell+uRainFrac;vec3 hi=lo+vec3(uRainDims)*uRainCell;vec3 inv=1.0/(abs(d)+1e-20)*sign(d+1e-30);vec3 t0=(lo-o)*inv,t1=(hi-o)*inv;
 float tn=max(max(min(t0.x,t1.x),min(t0.y,t1.y)),max(min(t0.z,t1.z),0.0)),tf=min(min(max(t0.x,t1.x),max(t0.y,t1.y)),min(max(t0.z,t1.z),tmax));if(tn>=tf)return total;
 vec3 q=(o+d*tn-uRainFrac)/uRainCell;ivec3 cell=ivec3(floor(q));ivec3 stp=ivec3(sign(d));vec3 next=((vec3(cell)+max(vec3(stp),0.0))*uRainCell+uRainFrac-o)*inv;vec3 delta=abs(uRainCell*inv);float tc=tn;
 if(stp.x==0){next.x=1e30;delta.x=1e30;}if(stp.y==0){next.y=1e30;delta.y=1e30;}if(stp.z==0){next.z=1e30;delta.z=1e30;}
 for(int i=0;i<160&&tc<tf;i++){
  // Candidate anchor cells whose streak can reach this ray interval, including wind-slanted lateral neighbours. Restrict the
  // accepted hit to this half-open interval so a single seeded drop contributes exactly once across adjacent DDA cells.
   float te=min(tf,min(next.x,min(next.y,next.z)));vec3 a0=o+d*tc,a1=o+d*te;vec3 reach=abs(axis)*(uRainStreak*.575)+vec3(max(.245,tf*uRainPixel*.65));
  ivec3 first=max(uRainBase,ivec3(floor((min(a0,a1)-reach-uRainFrac)/uRainCell))),last=min(uRainBase+uRainDims-1,ivec3(floor((max(a0,a1)+reach-uRainFrac)/uRainCell)));
  for(int iz=first.z;iz<=last.z;iz++)for(int iy=first.y;iy<=last.y;iy++)for(int ix=first.x;ix<=last.x;ix++){
   ivec3 j=ivec3(ix,iy,iz);ivec3 id=j-uRainMove;uint h=pcg(uint(id.x)*73856093u^pcg(uint(id.y)*19349663u^pcg(uint(id.z)*83492791u+7u)));
   if(atmRnd(pcg(h+4u))>uRainDensity)continue;vec3 jit=vec3(atmRnd(h),atmRnd(pcg(h+1u)),atmRnd(pcg(h+2u)));float size=atmRnd(pcg(h+3u));
   vec3 p=(vec3(j)+jit)*uRainCell+uRainFrac;vec3 rel=(p-uEye)/uRainHalf;float alpha=1.0-smoothstep(0.72,1.0,length(rel));if(alpha<=0.0)continue;
    vec2 profile=atmRainProfile(size);float len=uRainStreak*profile.x;vec3 a=p-axis*len*0.5;vec3 w0=o-a;float b=dot(d,axis);float den=1.0-b*b;if(den<1e-6)continue;
   float s=clamp((dot(w0,axis)-b*dot(w0,d))/den,0.0,len);vec3 c=a+axis*s;float tm=dot(c-o,d);if(tm<=25.0||tm<tc||tm>=te)continue;float dist2=dot(o+d*tm-c,o+d*tm-c);
   float dist=length(p-uEye);float width=atmRainWidth(size,dist,uRainPixel);if(dist2>width*width)continue;
   float shape=atmRainShape(vec2(sqrt(max(dist2,0.0))/width,s/len*2.0-1.0));if(shape<=0.0)continue;if(atmCoverHeight(p.xy)>p.z-5.0)continue;
   alpha*=0.85*(0.45+0.55*uAtmWet.w)*min(1.0,atmRainRadius(size)/width)*smoothstep(25.0,140.0,dist)*profile.y;
   vec3 towardEye=normalize(uEye-p);total+=(atmRainRadiance(p,towardEye)+atmRainObjectRadiance(p,towardEye))*shape*alpha;}
  if(next.x<next.y&&next.x<next.z){tc=next.x;next.x+=delta.x;cell.x+=stp.x;}else if(next.y<next.z){tc=next.y;next.y+=delta.y;cell.y+=stp.y;}else{tc=next.z;next.z+=delta.z;cell.z+=stp.z;}
 }
 return total;}
// Splashes crossed by a camera ray: the raster splash of each ground cell along the ray's ground track (within the splash range).
vec3 atmSplashes(vec3 o,vec3 d,float tmax){
 if(uAtmFall.w<=0.0||uSplashDims.x<=0||uAtmCoverOn==0)return vec3(0.0);vec3 total=vec3(0.0);vec2 dd=d.xy;float l=length(dd);if(l<1e-4)return total;vec2 dn=dd/l;
 float range=min(tmax,uSplashRange*1.6);vec2 q=o.xy/uSplashCell;ivec2 cell=ivec2(floor(q));ivec2 stp=ivec2(sign(dn));vec2 inv=1.0/(abs(dn)+1e-20)*sign(dn+1e-30);
 vec2 next=((vec2(cell)+max(vec2(stp),0.0))*uSplashCell-o.xy)*inv;vec2 delta=abs(uSplashCell*inv);float ground=0.0;
 vec3 sky=atmSkyBase(vec3(0.0,0.0,1.0));vec3 colour=(sky*0.95+uAtmLightColor*0.25+vec3(0.62,0.70,1.0)*uAtmFlash.w*0.6)*0.6;
 for(int i=0;i<96&&ground/l<range;i++){
  uint h=pcg(uint(cell.x)*73856093u^pcg(uint(cell.y)*19349663u+11u));float x=uAtmMotion.w/uSplashPeriod+atmRnd(h);float k=floor(x);float age=(x-k)*uSplashPeriod;uint e=pcg(h^uint(int(k))*2654435761u);
  if(age<0.13&&atmRnd(e)<uAtmFall.w*(0.30+0.50*uAtmWet.w)){
   vec2 xy=(vec2(cell)+vec2(atmRnd(pcg(e+1u)),atmRnd(pcg(e+2u))))*uSplashCell;float z=atmCoverHeight(xy);
   if(z>-1e8&&length(xy-uEye.xy)<uSplashRange){float g=smoothstep(0.0,0.12,age);vec3 c=vec3(xy,z+1.0+2.0*g);float tm=dot(c-o,d);
    if(tm>40.0&&tm<tmax){float r=(1.2+4.5*g)*(0.7+0.6*atmRnd(pcg(e+3u)));float wide=max(r,tm*uRainPixel*1.2);vec3 m=o+d*tm-c;float d2=dot(m,m);
     if(d2<wide*wide){float rr=sqrt(d2)/wide;float crown=(1.0-smoothstep(0.4,1.0,rr))*(0.6+0.4*smoothstep(0.1,0.5,rr));total+=colour*crown*min(1.0,r*r/(wide*wide))*(1.0-smoothstep(0.06,0.13,age))*0.45*(1.0-age*4.0);}}}}
  if(next.x<next.y){ground=next.x;next.x+=delta.x;cell.x+=stp.x;}else{ground=next.y;next.y+=delta.y;cell.y+=stp.y;}
 }
 return total;}
""";
 static string TraceShaderSource=>TraceShader.Replace("ATMOSPHERE_COMMON",AtmosphereGlsl+ObjectLightGlsl+RainObjectLightGlsl).Replace("ATMOSPHERE_TRACE",AtmosphereTraceGlsl);
 bool traceAtmosphereSky,traceAtmosphereEffects=true;float traceAtmosphereNight;
  int tracePovMatFirst=int.MaxValue,tracePovMatLast=-1;
 // Night in the tracer: the map lamps become explicit lights on lightmapped surfaces too (shadowed, with specular), replacing the bake's
 // lamp share as Night rises. They need lamp lists that reach as far as each lamp does (capped at 30 m like the raster lamp grid); the
 // daytime lists keep their earlier contents, so day frames are unchanged.
 int nightCells,nightLampIndex;bool nightCellsFailed;System.Numerics.Vector3 nightGridMin;(int X,int Y,int Z) nightGridDim;internal int NightLampListEntries {get;private set;}
 void EnsureNightLampCells()
 {
  if(nightCells!=0||nightCellsFailed)return;float[] data;try{data=LoadMapLamps();}catch(Exception){nightCellsFailed=true;return;}
  var count=data.Length/28;if(count==0){nightCellsFailed=true;return;}const float Reach=3000;
  float x0=float.MaxValue,y0=float.MaxValue,z0=float.MaxValue,x1=float.MinValue,y1=float.MinValue,z1=float.MinValue;
  for(var i=0;i<count;i++){var b=i*28;var r=Math.Min(data[b+17],Reach);x0=Math.Min(x0,data[b+1]-r);y0=Math.Min(y0,data[b+2]-r);z0=Math.Min(z0,data[b+3]-r);x1=Math.Max(x1,data[b+1]+r);y1=Math.Max(y1,data[b+2]+r);z1=Math.Max(z1,data[b+3]+r);}
  var dim=((int)Math.Ceiling((x1-x0)/LampCellCm),(int)Math.Ceiling((y1-y0)/LampCellCm),(int)Math.Ceiling((z1-z0)/LampCellCm));if((long)dim.Item1*dim.Item2*dim.Item3>8_000_000){nightCellsFailed=true;return;}
  var lists=new List<uint>?[dim.Item1*dim.Item2*dim.Item3];
  for(var i=0;i<count;i++)
  {
   var b=i*28;var r=Math.Min(data[b+17],Reach);var c=new System.Numerics.Vector3(data[b+1],data[b+2],data[b+3]);
   int ax=(int)((c.X-r-x0)/LampCellCm),bx=(int)((c.X+r-x0)/LampCellCm),ay=(int)((c.Y-r-y0)/LampCellCm),by=(int)((c.Y+r-y0)/LampCellCm),az=(int)((c.Z-r-z0)/LampCellCm),bz=(int)((c.Z+r-z0)/LampCellCm);
   for(var z=Math.Max(0,az);z<=Math.Min(dim.Item3-1,bz);z++)for(var y=Math.Max(0,ay);y<=Math.Min(dim.Item2-1,by);y++)for(var x=Math.Max(0,ax);x<=Math.Min(dim.Item1-1,bx);x++)
   {var mn=new System.Numerics.Vector3(x0+x*LampCellCm,y0+y*LampCellCm,z0+z*LampCellCm);var q=System.Numerics.Vector3.Clamp(c,mn,mn+new System.Numerics.Vector3(LampCellCm));if(System.Numerics.Vector3.DistanceSquared(q,c)>r*r)continue;(lists[(z*dim.Item2+y)*dim.Item1+x]??=[]).Add((uint)i);}
  }
  var cells=new uint[lists.Length*2];var index=new List<uint>();for(var k=0;k<lists.Length;k++){cells[k*2]=(uint)index.Count;cells[k*2+1]=(uint)(lists[k]?.Count??0);if(lists[k] is { } l)index.AddRange(l);}if(index.Count==0)index.Add(0);
  nightCells=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,nightCells);GL.BufferData(BufferTarget.ShaderStorageBuffer,cells.Length*4,cells,BufferUsageHint.StaticDraw);
  var ix=index.ToArray();nightLampIndex=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,nightLampIndex);GL.BufferData(BufferTarget.ShaderStorageBuffer,ix.Length*4,ix,BufferUsageHint.StaticDraw);
  nightGridMin=new(x0,y0,z0);nightGridDim=dim;NightLampListEntries=ix.Length;
 }
 // After the sample's own lamp bindings: at night, the reaching lamp lists and grid.
 void ApplyNightLamps(int p)
 {
  var on=traceAtmosphereNight>0&&Environment.GetEnvironmentVariable("MVM_ATMOSPHERE_TRACE_LAMPS_OFF")!="1";if(on)EnsureNightLampCells();on&=nightCells!=0;GL.Uniform1(AtmLoc(p,"uAtmNightLamps"),on?1:0);if(!on)return;
  GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,5,nightCells);GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,6,nightLampIndex);
  GL.Uniform3(AtmLoc(p,"uGridMin"),nightGridMin.X,nightGridMin.Y,nightGridMin.Z);GL.Uniform3(AtmLoc(p,"uGridDim"),nightGridDim.X,nightGridDim.Y,nightGridDim.Z);
 }
 // Sets the atmosphere for one trace sample on the active trace program (the frame's settings and time).
 void SetTraceAtmosphere(int p,ReplayFrame frame,CompositionSettings lens,bool inRealm)
 {
  var a=sourceLight is not null&&Environment.GetEnvironmentVariable("MVM_ATMOSPHERE_OFF")!="1"?AtmosphereModel.Frame(lens,frame.TimeMs,sourceLight.SunDirectionNative,inRealm):AtmosphereFrame.Off;
  if(a.Wet||a.RainOn)EnsureCoverMap(frame.Camera);if(a.Night>0)EnsureLampGrid();GL.UseProgram(p);
  var pixel=2*Math.Tan(frame.Camera.Fov*Math.PI/360)/Math.Max(1,traceW);SetAtmosphereUniforms(p,a,pixel,true);traceAtmosphereSky=a.Sky;traceAtmosphereNight=a.Night;
  int L(string n)=>AtmLoc(p,n);GL.Uniform1(L("uAtmWorldTris"),worldTris);GL.Uniform1(L("uAtmWetOn"),a.Active?1:0);GL.Uniform1(L("uAtmNight"),a.Night);
   GL.Uniform1(L("uAtmPovWetOn"),a.Wet?1:0);GL.Uniform3(L("uAtmPovEye"),(float)frame.Camera.X,(float)frame.Camera.Y,(float)frame.Camera.Z);GL.Uniform1(L("uAtmPovMatFirst"),tracePovMatFirst);GL.Uniform1(L("uAtmPovMatLast"),tracePovMatLast);
  // Rain and splashes belong to Effects; wet film, sky, clouds and lightning remain part of the World treatment.
  if(traceAtmosphereEffects&&a.RainOn&&a.Rain>0)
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
