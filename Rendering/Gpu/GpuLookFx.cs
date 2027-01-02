using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;

namespace ValorantMvm;

// GPU side of the look tools: the extended composition (auto exposure, chromatic aberration, lens flare), the metering pass, the sun
// visibility probe, film grain and the viewport-only focus aids. Every pass mirrors LookFx.cs / CompositionProcessor.ApplyLens on the
// same precomputed tables (linear-light lookup, ring/halo directions, ghost constants, aperture kernel, streak weights), so the live
// viewport and raster exports match the CPU resolve of traced frames. Work maps are stored with row 0 at the TOP of the frame.
sealed partial class GpuWorldRenderer
{
 const string FxCommon="""
  #version 410 core
  out vec4 outColor;
  uniform float uLinear[256];
  float sstep(float a,float b,float x){if(a==b)return x<a?0.0:1.0;float t=clamp((x-a)/(b-a),0.0,1.0);return t*t*(3.0-2.0*t);}
  float luma(vec3 c){return 0.2126*c.r+0.7152*c.g+0.0722*c.b;}
  vec4 bil(sampler2D t,ivec2 size,vec2 uv){vec2 p=uv*vec2(size)-0.5;vec2 f0=floor(p);vec2 f=p-f0;ivec2 i=ivec2(clamp(f0,vec2(-2.0),vec2(size)+1.0));ivec2 lo=clamp(i,ivec2(0),size-1);ivec2 hi=clamp(i+1,ivec2(0),size-1);
   vec4 a=texelFetch(t,lo,0);vec4 b=texelFetch(t,ivec2(hi.x,lo.y),0);vec4 c=texelFetch(t,ivec2(lo.x,hi.y),0);vec4 d=texelFetch(t,hi,0);vec4 top=a+(b-a)*f.x;vec4 bottom=c+(d-c)*f.x;return top+(bottom-top)*f.y;}
  uniform sampler2D uSrc;uniform ivec2 uSrcSize;uniform bool uDeepInput;
  ivec3 bytes(vec3 c){return ivec3(c*255.0+0.5);}
  vec3 srcLin(int x,int y){vec3 c=texelFetch(uSrc,ivec2(clamp(x,0,uSrcSize.x-1),uSrcSize.y-1-clamp(y,0,uSrcSize.y-1)),0).rgb;if(uDeepInput)return mix(c/12.92,pow((c+0.055)/1.055,vec3(2.4)),step(vec3(0.04045),c));ivec3 k=bytes(c);return vec3(uLinear[k.r],uLinear[k.g],uLinear[k.b]);}
  uniform vec3 uGain;uniform float uContrast,uSaturation;
  vec3 gradeF(vec3 c){c=c*uGain;c=max(vec3(0.0),(c-0.18)*uContrast+0.18);float l=luma(c);return max(vec3(0.0),vec3(l)+(c-vec3(l))*uSaturation);}
  ivec2 cell(int index,int cells,int size){int a=min(index*size/cells,size-1);int b=max(a+1,(index+1)*size/cells);return ivec2(a,b);}
  """;
 const string FxMeter="""
  void main(){ivec2 q=ivec2(gl_FragCoord.xy);ivec2 xs=cell(q.x,64,uSrcSize.x);ivec2 ys=cell(q.y,36,uSrcSize.y);float sum=0.0;
   for(int y=ys.x;y<ys.y;y++)for(int x=xs.x;x<xs.y;x++){vec3 c=srcLin(x,y);sum+=0.2126*c.r+0.7152*c.g+0.0722*c.b;}
   outColor=vec4(sum/float((ys.y-ys.x)*(xs.y-xs.x)),0.0,0.0,1.0);}
  """;
 const string FxBright="""
  uniform ivec2 uWork;uniform float uThreshold,uFlareWhite;uniform int uClassic;
  // The share of a pixel's light above the threshold (LensFlareMath.Gate). Over White world the map is paper, not light: a neutral
  // pixel stops counting as a flare source as White world rises (LensFlareMath.WhiteWorldGate).
  float gate(float lum){return clamp((lum-uThreshold)/((1.0-uThreshold)*max(lum,1e-4)+1e-4),0.0,1.0);}
  void main(){ivec2 q=ivec2(gl_FragCoord.xy);ivec2 xs=cell(q.x,uWork.x,uSrcSize.x);ivec2 ys=cell(q.y,uWork.y,uSrcSize.y);float r=0.0,g=0.0,b=0.0,l=0.0;
   for(int y=ys.x;y<ys.y;y++)for(int x=xs.x;x<xs.y;x++){vec3 raw=srcLin(x,y);vec3 c=uClassic!=0?raw*3.0:gradeF(raw);float lum=luma(c);float pass=gate(lum);if(uFlareWhite>0.0){float mx=max(raw.r,max(raw.g,raw.b)),mn=min(raw.r,min(raw.g,raw.b));pass*=1.0-uFlareWhite*(1.0-sstep(0.08,0.25,mx>1e-4?(mx-mn)/mx:0.0));}r+=c.r*pass;g+=c.g*pass;b+=c.b*pass;l+=lum;}
   float n=float((ys.y-ys.x)*(xs.y-xs.x));outColor=vec4(r/n,g/n,b/n,l/n);}
  """;
 const string FxSource="""
  uniform sampler2D uBright;uniform ivec2 uWork;uniform float uAspect,uSunStrength;uniform vec3 uSun;uniform vec2 uRing[16];
  float edge(vec2 uv){float a=clamp(min(uv.x,1.0-uv.x)*uAspect/0.06,0.0,1.0);float b=clamp(min(uv.y,1.0-uv.y)/0.06,0.0,1.0);return a*a*b*b;}
  void main(){ivec2 q=ivec2(gl_FragCoord.xy);vec4 own=texelFetch(uBright,q,0);float u=(float(q.x)+0.5)/float(uWork.x);float v=(float(q.y)+0.5)/float(uWork.y);
   float nearR=0.035*float(uWork.y);float farR=0.11*float(uWork.y);float nearPeak=0.0,farMean=0.0;
   for(int k=0;k<16;k++){vec2 d=uRing[k];nearPeak=max(nearPeak,bil(uBright,uWork,vec2(u+d.x*nearR/float(uWork.x),v+d.y*nearR/float(uWork.y))).a);farMean+=bil(uBright,uWork,vec2(u+d.x*farR/float(uWork.x),v+d.y*farR/float(uWork.y))).a;}
   float centre=max(own.a,1e-4);float compact=clamp((own.a-nearPeak)/(centre*0.35),0.0,1.0);float alone=clamp((own.a-farMean/16.0)/(centre*0.5),0.0,1.0);float lit=clamp((luma(own.rgb)-0.05)/0.2,0.0,1.0);float keep=compact*alone*lit*edge(vec2(u,v));
   float sr=own.r*keep,sg=own.g*keep,sb=own.b*keep;
   if(uSun.z>0.0&&uSunStrength>0.0){float dx=(u-uSun.x)*uAspect;float dy=v-uSun.y;float disc=exp(-(dx*dx+dy*dy)/(2.0*0.010*0.010))*uSun.z*uSunStrength;sr+=disc;sg+=0.95*disc;sb+=0.88*disc;}
   outColor=vec4(sr,sg,sb,1.0);}
  """;
 const string FxHalf="""
  uniform sampler2D uMap;uniform ivec2 uWork;
  void main(){ivec2 q=ivec2(gl_FragCoord.xy);float r=0.0,g=0.0,b=0.0;for(int y=0;y<2;y++)for(int x=0;x<2;x++){vec4 c=texelFetch(uMap,ivec2(min(2*q.x+x,uWork.x-1),min(2*q.y+y,uWork.y-1)),0);r+=c.r;g+=c.g;b+=c.b;}outColor=vec4(r*0.25,g*0.25,b*0.25,1.0);}
  """;
 const string FxBlob="""
  uniform sampler2D uMap,uKernel;uniform ivec2 uBlobSize;uniform int uHalf;
  void main(){ivec2 q=ivec2(gl_FragCoord.xy);float r=0.0,g=0.0,b=0.0,ws=0.0;
   for(int y=-uHalf;y<=uHalf;y++)for(int x=-uHalf;x<=uHalf;x++){float wt=texelFetch(uKernel,ivec2(x+uHalf,y+uHalf),0).r;if(wt<=0.0)continue;vec4 c=texelFetch(uMap,clamp(q+ivec2(x,y),ivec2(0),uBlobSize-1),0);r+=c.r*wt;g+=c.g*wt;b+=c.b*wt;ws+=wt;}
   float mr=40.0*r/ws,mg=40.0*g/ws,mb=40.0*b/ws;outColor=vec4(mr/(1.0+mr),mg/(1.0+mg),mb/(1.0+mb),1.0);}
  """;
 const string FxGhost="""
  uniform sampler2D uBlob;uniform ivec2 uWork,uBlobSize;uniform float uAspect,uHalo;uniform int uGhostCount;uniform float uGhostScale[8],uGhostFringe[8];uniform vec3 uGhostTint[8];
  float edge(float bu,float bv){float a=clamp(min(bu,1.0-bu)*uAspect/0.06,0.0,1.0);float b=clamp(min(bv,1.0-bv)/0.06,0.0,1.0);return a*a*b*b;}
  float blob(float bu,float bv,int c){return bil(uBlob,uBlobSize,vec2(bu,bv))[c]*edge(bu,bv);}
  void main(){ivec2 q=ivec2(gl_FragCoord.xy);float u=(float(q.x)+0.5)/float(uWork.x);float v=(float(q.y)+0.5)/float(uWork.y);float r=0.0,g=0.0,b=0.0;
   for(int k=0;k<8;k++){if(k>=uGhostCount)break;float scale=uGhostScale[k];float fr=uGhostFringe[k];vec3 t=uGhostTint[k];float su=0.5+(u-0.5)/scale;float sv=0.5+(v-0.5)/scale;float dx=(su-0.5)*uAspect;float dy=sv-0.5;float fade=1.0/(1.0+3.0*(dx*dx+dy*dy));
    r+=blob(0.5+(su-0.5)*(1.0+fr),0.5+(sv-0.5)*(1.0+fr),0)*t.r*fade;g+=blob(su,sv,1)*t.g*fade;b+=blob(0.5+(su-0.5)*(1.0-fr),0.5+(sv-0.5)*(1.0-fr),2)*t.b*fade;}
   if(uHalo>0.0){float cx=(0.5-u)*uAspect;float cy=0.5-v;float len=max(sqrt(cx*cx+cy*cy),1e-5);float hx=cx/len;float hy=cy/len;
    for(int c=0;c<3;c++){float reach=0.42*(1.0+float(1-c)*0.03);float h=blob(u+hx*reach/uAspect,v+hy*reach,c)*0.3*uHalo;if(c==0)r+=h;else if(c==1)g+=h;else b+=h;}}
   outColor=vec4(r,g,b,1.0);}
  """;
 const string FxPrefilter="""
  uniform sampler2D uMap;uniform ivec2 uWork;uniform int uTapCount;uniform float uOffsets[65],uWeights[65];
  void main(){ivec2 q=ivec2(gl_FragCoord.xy);float r=0.0,g=0.0,b=0.0;for(int k=0;k<65;k++){if(k>=uTapCount)break;vec4 t=bil(uMap,uWork,vec2((float(q.x)+0.5)/float(uWork.x),(float(q.y)+0.5+uOffsets[k])/float(uWork.y)));r+=t.r*uWeights[k];g+=t.g*uWeights[k];b+=t.b*uWeights[k];}outColor=vec4(r,g,b,1.0);}
  """;
 const string FxStreak="""
  uniform sampler2D uMap,uWeightsTex;uniform ivec2 uWork;uniform vec3 uTint;uniform float uStreak;
  void main(){ivec2 q=ivec2(gl_FragCoord.xy);float r=0.0,g=0.0,b=0.0;for(int x=0;x<uWork.x;x++){float w=texelFetch(uWeightsTex,ivec2(abs(x-q.x),0),0).r;if(w==0.0)continue;vec4 c=texelFetch(uMap,ivec2(x,q.y),0);r+=c.r*w;g+=c.g*w;b+=c.b*w;}
   float l=luma(vec3(r,g,b));float tr=220.0*(r*0.2+uTint.r*l*1.12),tg=220.0*(g*0.2+uTint.g*l*1.12),tb=220.0*(b*0.2+uTint.b*l*1.12);outColor=vec4(tr/(1.0+tr)*uStreak,tg/(1.0+tg)*uStreak,tb/(1.0+tb)*uStreak,1.0);}
  """;
 const string FxBudget="""
  uniform sampler2D uBright;uniform ivec2 uWork;uniform float uSunVisibility;uniform int uClassic;
  void main(){float mean=0.0;for(int y=0;y<8;y++)for(int x=0;x<8;x++)mean+=bil(uBright,uWork,vec2((float(x)+0.5)/8.0,(float(y)+0.5)/8.0)).a;mean/=64.0;
   float budget=clamp((0.6-mean)/(0.6-0.3),0.2,1.0);if(uSunVisibility>0.0)budget=max(budget,uSunVisibility);outColor=vec4(uClassic!=0?1.0:budget,0.0,0.0,1.0);}
  """;
 const string FxComposite="""
  uniform float uBloom,uVignette,uBarHalf,uCa;uniform vec2 uCenter;uniform int uFlare;uniform sampler2D uGhost,uStreak,uBudget;uniform ivec2 uWork;uniform vec3 uFlareTint;uniform float uFlareGain;
  float sampleLin(float tx,float ty,int channel){float fx0=floor(tx);float fy0=floor(ty);float fx=tx-fx0;float fy=ty-fy0;int x=int(clamp(fx0,-2.0,float(uSrcSize.x)+1.0));int y=int(clamp(fy0,-2.0,float(uSrcSize.y)+1.0));
   float a=srcLin(x,y)[channel];float b=srcLin(x+1,y)[channel];float d=srcLin(x,y+1)[channel];float e=srcLin(x+1,y+1)[channel];float top=a+(b-a)*fx;float bottom=d+(e-d)*fx;return top+(bottom-top)*fy;}
  float encode(float c){c=clamp(c,0.0,1.0);return c<=0.0031308?c*12.92:1.055*pow(c,1.0/2.4)-0.055;}
  void main(){ivec2 p=ivec2(gl_FragCoord.xy);int x=p.x;int y=uSrcSize.y-1-p.y;float alpha=texelFetch(uSrc,p,0).a;float ny=(float(y)+0.5)*2.0/float(uSrcSize.y)-1.0;if(abs(ny)>uBarHalf){outColor=vec4(0.0,0.0,0.0,1.0);return;}
   vec3 own=srcLin(x,y);if(uCa>0.0){float dx=float(x)+0.5-uCenter.x;float dy=float(y)+0.5-uCenter.y;own.r=sampleLin(uCenter.x+dx*(1.0+uCa)-0.5,uCenter.y+dy*(1.0+uCa)-0.5,0);own.b=sampleLin(uCenter.x+dx*(1.0-uCa)-0.5,uCenter.y+dy*(1.0-uCa)-0.5,2);}
   vec3 c=gradeF(own);
   if(uBloom>0.0){int stride=max(1,int(floor(float(min(uSrcSize.x,uSrcSize.y))*0.006)));float br=0.0,bg=0.0,bb=0.0;for(int oy=-1;oy<=1;oy++)for(int ox=-1;ox<=1;ox++){vec3 t=gradeF(srcLin(x+ox*stride,y+oy*stride));float weight=float((ox==0?2:1)*(oy==0?2:1))/16.0;float l=luma(t);float bright=max(0.0,l-0.65)/max(l,0.00001);br+=t.r*bright*weight;bg+=t.g*bright*weight;bb+=t.b*bright*weight;}
    c.r+=br*uBloom*0.8;c.g+=bg*uBloom*0.8;c.b+=bb*uBloom*0.8;}
   float nx=(float(x)+0.5)*2.0/float(uSrcSize.x)-1.0;float nyf=(float(y)+0.5)*2.0/float(uSrcSize.y)-1.0;float shade=clamp(1.0-uVignette*(nx*nx+nyf*nyf)*0.6,0.0,1.0);
   vec3 d=vec3(encode(c.r*shade),encode(c.g*shade),encode(c.b*shade));
   if(uFlare!=0){float gain=uFlareGain*texelFetch(uBudget,ivec2(0),0).r;vec2 uv=vec2((float(x)+0.5)/float(uSrcSize.x),(float(y)+0.5)/float(uSrcSize.y));vec4 gh=bil(uGhost,uWork,uv);vec4 st=bil(uStreak,uWork,uv);
    float xr=max((gh.r*uFlareTint.r+st.r)*gain,0.0),xg=max((gh.g*uFlareTint.g+st.g)*gain,0.0),xb=max((gh.b*uFlareTint.b+st.b)*gain,0.0);float fr=xr/(1.0+xr),fg=xg/(1.0+xg),fb=xb/(1.0+xb);d=vec3(1.0-(1.0-d.r)*(1.0-fr),1.0-(1.0-d.g)*(1.0-fg),1.0-(1.0-d.b)*(1.0-fb));}
   outColor=vec4(d,alpha);}
  """;
 const string FxGrain="""
  uniform uint uKey;uniform float uInv,uAmount,uBarHalf;uniform int uColour;
  uint hash(uint x){x^=x>>16u;x*=0x7feb352du;x^=x>>15u;x*=0x846ca68bu;x^=x>>16u;return x;}
  float lattice(int x,int y,uint ch){uint h=hash(uint(x)^hash(uint(y)^hash(uKey+ch*0x85EBCA6Bu)));uint g=hash(h);return (float(h>>8u)+float(g>>8u))*(1.0/16777216.0)-1.0;}
  float noise(float gx,float gy,uint ch){float fx0=floor(gx);float fy0=floor(gy);float fx=gx-fx0;float fy=gy-fy0;int x=int(fx0);int y=int(fy0);fx=fx*fx*(3.0-2.0*fx);fy=fy*fy*(3.0-2.0*fy);
   float a=lattice(x,y,ch);float b=lattice(x+1,y,ch);float c=lattice(x,y+1,ch);float d=lattice(x+1,y+1,ch);float top=a+(b-a)*fx;float bottom=c+(d-c)*fx;return top+(bottom-top)*fy;}
  void main(){ivec2 p=ivec2(gl_FragCoord.xy);vec4 src=texelFetch(uSrc,p,0);int x=p.x;int y=uSrcSize.y-1-p.y;float ny=(float(y)+0.5)*2.0/float(uSrcSize.y)-1.0;if(abs(ny)>uBarHalf){outColor=src;return;}
   ivec3 k=bytes(src.rgb);float r=float(k.r)*(1.0/255.0);float g=float(k.g)*(1.0/255.0);float b=float(k.b)*(1.0/255.0);float l=0.2126*r+0.7152*g+0.0722*b;float w=(0.2+0.8*(4.0*l*(1.0-l)))*uAmount;float gx=(float(x)+0.5)*uInv;float gy=(float(y)+0.5)*uInv;
   if(uColour!=0){r+=w*noise(gx,gy,0u);g+=w*noise(gx,gy,1u);b+=w*noise(gx,gy,2u);}else{float n=w*noise(gx,gy,0u);r+=n;g+=n;b+=n;}
   outColor=vec4(clamp(r,0.0,1.0),clamp(g,0.0,1.0),clamp(b,0.0,1.0),src.a);}
  """;
 // Viewport-only focus aids from the tracer's thin-lens CoC (in output pixels): 1 focus (what is sharp is painted green over a
 // dimmed, mostly grey picture), 2 blur map (sharp stays grey; in front of focus red, behind it teal, strongest at 1.5 % of the
 // frame width), 3 stripes (alternating light and dark diagonal bars over what is sharp).
 const string FxFocusAid="""
  uniform sampler2D uDepth,uAux,uAux2,uViewDepth;uniform int uMode,uTraced,uViewDepthOn;uniform ivec2 uTraceSize;uniform float uNear,uFar,uFocus,uCocScale,uOutputWidth,uTanH,uTanV;
  void main(){ivec2 p=ivec2(gl_FragCoord.xy);vec3 orig=texelFetch(uSrc,p,0).rgb;vec2 uv=(vec2(p)+0.5)/vec2(uSrcSize);float inv=0.0;
   if(uTraced!=0){ivec2 t=clamp(ivec2(int(uv.x*float(uTraceSize.x)),int((1.0-uv.y)*float(uTraceSize.y))),ivec2(0),uTraceSize-1);float hits=texelFetch(uAux2,t,0).a;if(hits>0.0){float radial=texelFetch(uAux,t,0).a/hits;vec2 n=uv*2.0-1.0;float along=radial/sqrt(1.0+n.x*n.x*uTanH*uTanH+n.y*n.y*uTanV*uTanV);inv=1.0/max(along,0.001);}}
   else{float d=texelFetch(uDepth,p,0).r;if(d<1.0){float z=d*2.0-1.0;float a=(uFar+uNear)/(uFar-uNear);float b=2.0*uFar*uNear/(uFar-uNear);inv=(a-z)/b;}
    if(uViewDepthOn!=0){float vd=texelFetch(uViewDepth,p,0).r;if(vd<1.0)inv=(1000.05-(vd*2.0-1.0)*999.95)/100.0;}}
   float blur=abs(uCocScale*(1.0/uFocus-inv)*uOutputWidth);bool front=inv>1.0/uFocus;vec3 grey=vec3(luma(orig));vec3 col=orig;
   if(uMode==1){float sharp=1.0-smoothstep(0.4,1.2,blur);col=mix(mix(grey,orig,0.25)*0.7,vec3(0.35,1.0,0.2),sharp*0.55);}
   else if(uMode==2){float amount=smoothstep(0.75,1.5,blur)*(0.25+0.75*sqrt(clamp(blur/(0.015*uOutputWidth),0.0,1.0)));col=grey*0.4+(front?vec3(0.95,0.2,0.35):vec3(0.1,0.75,0.7))*amount*0.8;}
   else if(uMode==3&&blur<0.6){int bar=(p.x-p.y+65536)/5;col=(bar&1)==0?mix(orig,vec3(1.0),0.85):orig*0.25;}
   outColor=vec4(col,1.0);}
  """;
 const string FxProbeVertex="""
  #version 410 core
  uniform vec2 uCenter,uRadius;
  void main(){int tri=gl_VertexID/3;int corner=gl_VertexID%3;float a=float(tri+(corner==2?1:0))*(6.2831853/32.0);vec2 p=corner==0?uCenter:uCenter+vec2(cos(a),sin(a))*uRadius;gl_Position=vec4(p,0.999999,1.0);}
  """;
 const string FxProbeFragment="""
  #version 410 core
  out vec4 outColor;void main(){outColor=vec4(1.0);}
  """;

 readonly Dictionary<string,int> fxPrograms=[];int fxVao,probeProgram,probeVao,probeQueryPassed,probeQueryTotal;
 sealed class DeferredSunProbe
 {
  internal int Passed,Total;internal bool Pending;internal float Visibility,U,V;internal int Width,Height;
 }
 readonly DeferredSunProbe movingWorldSun=new(),movingViewmodelSun=new();
 sealed class FxTarget{public int Texture,Framebuffer,Width,Height;}
 readonly Dictionary<string,FxTarget> fxTargets=[];int kernelTexture,streakTexture;
 int depthCopyTexture,depthCopyFramebuffer,depthCopyWidth,depthCopyHeight;SizedInternalFormat depthCopyFormat;
 (int Source,int Width,int Height,int DepthBits,int StencilBits,int ComponentType,SizedInternalFormat Format)? depthCopyMeta;
 int meterPbo0,meterPbo1,meterPendingPbo=-1,meterFrameCounter;float[]? lastMeterGrid,meterStaging;
 void DisposeLookFx()
 {
  foreach(var p in fxPrograms.Values)if(p!=0)GL.DeleteProgram(p);
  fxPrograms.Clear();
  if(fxVao!=0){GL.DeleteVertexArray(fxVao);fxVao=0;}
  if(probeProgram!=0){GL.DeleteProgram(probeProgram);probeProgram=0;}
  if(probeVao!=0){GL.DeleteVertexArray(probeVao);probeVao=0;}
  if(probeQueryPassed!=0){GL.DeleteQuery(probeQueryPassed);probeQueryPassed=0;}
  if(probeQueryTotal!=0){GL.DeleteQuery(probeQueryTotal);probeQueryTotal=0;}
  foreach(var probe in new[]{movingWorldSun,movingViewmodelSun})
  {
   if(probe.Passed!=0){GL.DeleteQuery(probe.Passed);probe.Passed=0;}
   if(probe.Total!=0){GL.DeleteQuery(probe.Total);probe.Total=0;}
   probe.Pending=false;
  }
  foreach(var t in fxTargets.Values){if(t.Framebuffer!=0)GL.DeleteFramebuffer(t.Framebuffer);if(t.Texture!=0)GL.DeleteTexture(t.Texture);}
  fxTargets.Clear();
  if(kernelTexture!=0){GL.DeleteTexture(kernelTexture);kernelTexture=0;}
  if(streakTexture!=0){GL.DeleteTexture(streakTexture);streakTexture=0;}
  if(depthCopyFramebuffer!=0){GL.DeleteFramebuffer(depthCopyFramebuffer);depthCopyFramebuffer=0;}
  if(depthCopyTexture!=0){GL.DeleteTexture(depthCopyTexture);depthCopyTexture=0;}
  depthCopyWidth=depthCopyHeight=0;depthCopyMeta=null;
  if(meterPbo0!=0){GL.DeleteBuffer(meterPbo0);meterPbo0=0;}
  if(meterPbo1!=0){GL.DeleteBuffer(meterPbo1);meterPbo1=0;}
  meterPendingPbo=-1;meterFrameCounter=0;lastMeterGrid=null;meterStaging=null;
 }
 static readonly float[] LinearUniform=CompositionProcessor.LinearF;
 int FxProgram(string name,string body)
 {
  if(fxPrograms.TryGetValue(name,out var id))return id;
  var vertex=Compile(ShaderType.VertexShader,CompositionVertex);var fragment=Compile(ShaderType.FragmentShader,FxCommon+body);id=GL.CreateProgram();GL.AttachShader(id,vertex);GL.AttachShader(id,fragment);GL.LinkProgram(id);GL.GetProgram(id,GetProgramParameterName.LinkStatus,out var linked);GL.DeleteShader(vertex);GL.DeleteShader(fragment);
  if(linked==0)throw new InvalidOperationException("OpenGL look pass "+name+" rejected: "+GL.GetProgramInfoLog(id));
  if(fxVao==0)fxVao=GL.GenVertexArray();GL.UseProgram(id);GL.Uniform1(GL.GetUniformLocation(id,"uLinear"),256,LinearUniform);fxPrograms[name]=id;return id;
 }
 FxTarget Target(string name,int width,int height,PixelInternalFormat format=PixelInternalFormat.Rgba32f)
 {
  if(fxTargets.TryGetValue(name,out var t)&&t.Width==width&&t.Height==height)return t;
  if(t is not null){GL.DeleteFramebuffer(t.Framebuffer);GL.DeleteTexture(t.Texture);}
  t=new FxTarget{Width=width,Height=height,Texture=GL.GenTexture()};GL.BindTexture(TextureTarget.Texture2D,t.Texture);GL.TexImage2D(TextureTarget.Texture2D,0,format,width,height,0,GlPixelFormat.Rgba,PixelType.Float,IntPtr.Zero);
  foreach(var p in new[]{TextureParameterName.TextureMinFilter,TextureParameterName.TextureMagFilter})GL.TexParameter(TextureTarget.Texture2D,p,(int)TextureMinFilter.Nearest);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
  t.Framebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,t.Framebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,t.Texture,0);
  var status=GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);if(status!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("OpenGL look target rejected: "+status);fxTargets[name]=t;return t;
 }
 static int DataTexture(ref int id,int width,int height,float[] data)
 {
  if(id==0)id=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,id);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.R32f,width,height,0,GlPixelFormat.Red,PixelType.Float,data);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);return id;
 }
 // Draw one full-screen pass into a target; textures are bound to units 1.. in order.
 void Pass(int program,FxTarget target,params (string Name,int Texture)[] textures)
 {
  GL.BindFramebuffer(FramebufferTarget.Framebuffer,target.Framebuffer);GL.Viewport(0,0,target.Width,target.Height);GL.UseProgram(program);GL.BindVertexArray(fxVao);
  for(var i=0;i<textures.Length;i++){GL.ActiveTexture(TextureUnit.Texture1+i);GL.BindTexture(TextureTarget.Texture2D,textures[i].Texture);GL.Uniform1(GL.GetUniformLocation(program,textures[i].Name),1+i);}
  GL.DrawArrays(PrimitiveType.Triangles,0,3);GL.ActiveTexture(TextureUnit.Texture0);
 }
 void SetSource(int program,int width,int height,CompositionProcessor.GradeParams? grade=null)
 {
  GL.UseProgram(program);GL.Uniform1(GL.GetUniformLocation(program,"uDeepInput"),compositionDeep?1:0);GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,compositionTexture);GL.Uniform1(GL.GetUniformLocation(program,"uSrc"),0);GL.Uniform2(GL.GetUniformLocation(program,"uSrcSize"),width,height);
  if(grade is { } g){GL.Uniform3(GL.GetUniformLocation(program,"uGain"),g.GainR,g.GainG,g.GainB);GL.Uniform1(GL.GetUniformLocation(program,"uContrast"),g.Contrast);GL.Uniform1(GL.GetUniformLocation(program,"uSaturation"),g.Saturation);}
 }
 // Mean linear luminance per 64 × 36 cell of the composition copy (top-down cells, as AutoExposureMath.MeterGrid).
 // During interactive playback/flying, meters at most every 4th frame through double-buffered async PBOs so the GPU
 // pipeline never stalls on a synchronous CPU readback. Idle, paused, export and check frames stay exact and synchronous.
 float[] MeterComposition(int width,int height)
 {
  const int cells=AutoExposureMath.GridWidth*AutoExposureMath.GridHeight;
  if(!AtmosphereInteractionActive||lastMeterGrid is null)
  {
   var program=FxProgram("meter",FxMeter);var target=Target("meter",AutoExposureMath.GridWidth,AutoExposureMath.GridHeight);SetSource(program,width,height);Pass(program,target);
   meterStaging??=new float[cells*4];
   GL.BindBuffer(BufferTarget.PixelPackBuffer,0);
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,target.Framebuffer);GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
   GL.ReadPixels(0,0,AutoExposureMath.GridWidth,AutoExposureMath.GridHeight,GlPixelFormat.Rgba,PixelType.Float,meterStaging);
   var result=new float[cells];for(var i=0;i<cells;i++)result[i]=meterStaging[i*4];
   lastMeterGrid=result;meterPendingPbo=-1;meterFrameCounter=0;
   return result;
  }
  meterFrameCounter++;
  if((meterFrameCounter&3)!=0)return lastMeterGrid;
  if(meterPbo0==0)
  {
   var bytes=cells*4*sizeof(float);
   meterPbo0=GL.GenBuffer();GL.BindBuffer(BufferTarget.PixelPackBuffer,meterPbo0);GL.BufferData(BufferTarget.PixelPackBuffer,bytes,IntPtr.Zero,BufferUsageHint.StreamRead);
   meterPbo1=GL.GenBuffer();GL.BindBuffer(BufferTarget.PixelPackBuffer,meterPbo1);GL.BufferData(BufferTarget.PixelPackBuffer,bytes,IntPtr.Zero,BufferUsageHint.StreamRead);
   GL.BindBuffer(BufferTarget.PixelPackBuffer,0);
  }
  try
  {
   if(meterPendingPbo>=0)
   {
    meterStaging??=new float[cells*4];
    GL.BindBuffer(BufferTarget.PixelPackBuffer,meterPendingPbo==0?meterPbo0:meterPbo1);
    GL.GetBufferSubData(BufferTarget.PixelPackBuffer,IntPtr.Zero,meterStaging.Length*sizeof(float),meterStaging);
    var updated=new float[cells];for(var i=0;i<cells;i++)updated[i]=meterStaging[i*4];
    lastMeterGrid=updated;
   }
   var program=FxProgram("meter",FxMeter);var target=Target("meter",AutoExposureMath.GridWidth,AutoExposureMath.GridHeight);SetSource(program,width,height);Pass(program,target);
   var writeSlot=meterPendingPbo==0?1:0;
   GL.BindBuffer(BufferTarget.PixelPackBuffer,writeSlot==0?meterPbo0:meterPbo1);
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,target.Framebuffer);GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
   GL.ReadPixels(0,0,AutoExposureMath.GridWidth,AutoExposureMath.GridHeight,GlPixelFormat.Rgba,PixelType.Float,IntPtr.Zero);
   meterPendingPbo=writeSlot;
  }
  finally{GL.BindBuffer(BufferTarget.PixelPackBuffer,0);}
  return lastMeterGrid;
 }
 // How much of the sun's disc is open sky in the bound framebuffer's depth (an occlusion query against the far plane), before edge fade.
 float ProbeSunVisibility(float u,float v,int width,int height,DeferredSunProbe? deferred=null)
 {
  if(probeProgram==0)
  {
   var vertex=Compile(ShaderType.VertexShader,FxProbeVertex);var fragment=Compile(ShaderType.FragmentShader,FxProbeFragment);probeProgram=GL.CreateProgram();GL.AttachShader(probeProgram,vertex);GL.AttachShader(probeProgram,fragment);GL.LinkProgram(probeProgram);GL.GetProgram(probeProgram,GetProgramParameterName.LinkStatus,out var linked);GL.DeleteShader(vertex);GL.DeleteShader(fragment);
   if(linked==0)throw new InvalidOperationException("OpenGL sun probe rejected: "+GL.GetProgramInfoLog(probeProgram));probeVao=GL.GenVertexArray();probeQueryPassed=GL.GenQuery();probeQueryTotal=GL.GenQuery();
  }
  var passedQuery=probeQueryPassed;var totalQuery=probeQueryTotal;
  if(deferred is not null)
  {
   if(deferred.Passed==0){deferred.Passed=GL.GenQuery();deferred.Total=GL.GenQuery();}
   if(deferred.Width!=width||deferred.Height!=height||Math.Abs(deferred.U-u)+Math.Abs(deferred.V-v)>.05f)deferred.Visibility=0;
   if(deferred.Pending)
   {
    GL.GetQueryObject(deferred.Passed,GetQueryObjectParam.QueryResultAvailable,out int passedReady);GL.GetQueryObject(deferred.Total,GetQueryObjectParam.QueryResultAvailable,out int totalReady);
    if(passedReady==0||totalReady==0)return deferred.Visibility;
    GL.GetQueryObject(deferred.Passed,GetQueryObjectParam.QueryResult,out int previousPassed);GL.GetQueryObject(deferred.Total,GetQueryObjectParam.QueryResult,out int previousTotal);
    if(deferred.Width==width&&deferred.Height==height&&Math.Abs(deferred.U-u)+Math.Abs(deferred.V-v)<=.05f)deferred.Visibility=previousTotal<=0?0f:Math.Clamp((float)previousPassed/previousTotal,0f,1f);
    deferred.Pending=false;
   }
   passedQuery=deferred.Passed;totalQuery=deferred.Total;
  }
  var radius=LookLens.ProbeRadius(height);var (cx,cy)=LookLens.ProbeCentre(u,v,width,height,radius);
  GL.UseProgram(probeProgram);GL.BindVertexArray(probeVao);GL.Uniform2(GL.GetUniformLocation(probeProgram,"uCenter"),cx/width*2f-1f,1f-cy/height*2f);GL.Uniform2(GL.GetUniformLocation(probeProgram,"uRadius"),radius/width*2f,radius/height*2f);
  GL.ColorMask(false,false,false,false);GL.DepthMask(false);GL.Enable(EnableCap.DepthTest);GL.Disable(EnableCap.CullFace);GL.Disable(EnableCap.Blend);
  GL.DepthFunc(DepthFunction.Lequal);GL.BeginQuery(QueryTarget.SamplesPassed,passedQuery);GL.DrawArrays(PrimitiveType.Triangles,0,96);GL.EndQuery(QueryTarget.SamplesPassed);
  GL.DepthFunc(DepthFunction.Always);GL.BeginQuery(QueryTarget.SamplesPassed,totalQuery);GL.DrawArrays(PrimitiveType.Triangles,0,96);GL.EndQuery(QueryTarget.SamplesPassed);
  GL.DepthFunc(DepthFunction.Lequal);GL.ColorMask(true,true,true,true);GL.DepthMask(true);GL.Disable(EnableCap.DepthTest);
  if(deferred is not null){deferred.Pending=true;deferred.U=u;deferred.V=v;deferred.Width=width;deferred.Height=height;return deferred.Visibility;}
  GL.GetQueryObject(passedQuery,GetQueryObjectParam.QueryResult,out int passed);GL.GetQueryObject(totalQuery,GetQueryObjectParam.QueryResult,out int total);
  return total<=0?0f:Math.Clamp((float)passed/total,0f,1f);
 }
 // The sun on screen for a raster frame: projected from the (custom or recorded) sun direction, probed against the scene depth.
 internal LookSun? RasterSun(CameraPose camera,CompositionSettings s,int width,int height)
  =>RasterSun(camera,s,width,height,null);
 LookSun? RasterSun(CameraPose camera,CompositionSettings s,int width,int height,DeferredSunProbe? deferred)
 {
  if(s.FlareAnchor!=0)return LookLens.Anchored(camera,s,width,height);
  if(sourceLight is null||realmLightingForFrame||s.FlareSun<=0)return null;var at=LookLens.Project(camera,-EnvironmentSunDirection(s,sourceLight.SunDirectionNative),width,height);if(at is not { } uv)return null;
  return new LookSun(uv.U,uv.V,ProbeSunVisibility(uv.U,uv.V,width,height,deferred)*LookLens.EdgeFade(uv.U,uv.V));
 }
 // The raster look reads the WORLD depth right after the world pass: the first-person viewmodel then clears depth for the gun (drawn with its
 // own near-field projection), so a probe after it would find open sky everywhere except the gun. ProbeWorldSun runs before DrawViewmodel,
 // SunPastViewmodel after it removes the share of the disc that the gun itself covers (the gun is all that the cleared buffer then holds).
 internal LookSun? ProbeWorldSun(CameraPose camera,CompositionSettings s,int width,int height)
 {
  s.Validate();LookSun? sun=null;if(s.HasImageEffects&&s.HasLensEffects&&s.FlareActive&&width>0&&height>0)Guarded(width,height,_=>sun=RasterSun(camera,s,width,height),copyColour:false);
  LastWorldSun=sun;return sun;
 }
 // Moving previews reuse completed visibility queries. Idle views and every export keep the exact blocking probe above.
 internal LookSun? ProbeWorldSunInteractive(CameraPose camera,CompositionSettings s,int width,int height)
 {
  s.Validate();LookSun? sun=null;if(s.HasImageEffects&&s.HasLensEffects&&s.FlareActive&&width>0&&height>0)Guarded(width,height,_=>sun=RasterSun(camera,s,width,height,movingWorldSun),copyColour:false);
  LastWorldSun=sun;return sun;
 }
 internal LookSun? SunPastViewmodel(LookSun? sun,int width,int height)
 {
  if(sun is not { } s||s.Visibility<=0)return sun;var open=1f;Guarded(width,height,_=>open=ProbeSunVisibility(s.U,s.V,width,height),copyColour:false);return s with{Visibility=s.Visibility*open};
 }
 internal LookSun? SunPastViewmodelInteractive(LookSun? sun,int width,int height)
 {
  if(sun is not { } s||s.Visibility<=0)return sun;var open=1f;Guarded(width,height,_=>open=ProbeSunVisibility(s.U,s.V,width,height,movingViewmodelSun),copyColour:false);return s with{Visibility=s.Visibility*open};
 }
 internal LookSun? LastWorldSun {get;private set;}
 // The same for a traced frame, from the tracer's own record of which camera rays reached the sky (no extra rays are traced).
 internal LookSun? TracedSun(CameraPose camera,CompositionSettings s)
 {
  if(s.FlareAnchor!=0)return LookLens.Anchored(camera,s,traceW,traceH);
  if(sourceLight is null||traceW<=0||s.FlareSun<=0||traceInRealm)return null;var at=LookLens.Project(camera,-EnvironmentSunDirection(s,sourceLight.SunDirectionNative),traceW,traceH);if(at is not { } uv)return null;
  var radius=LookLens.ProbeRadius(traceH);var (cx,cy)=LookLens.ProbeCentre(uv.U,uv.V,traceW,traceH,radius);float open=0;var bg=new float[4];var hit=new float[4];
  for(var y=-1;y<=1;y++)for(var x=-1;x<=1;x++)
  {
   var px=Math.Clamp((int)(cx+x*radius),0,traceW-1);var py=Math.Clamp((int)(cy+y*radius),0,traceH-1);
   GL.GetTextureSubImage(accumBgTex,0,px,py,0,1,1,1,GlPixelFormat.Rgba,PixelType.Float,16,bg);GL.GetTextureSubImage(aux2Tex,0,px,py,0,1,1,1,GlPixelFormat.Rgba,PixelType.Float,16,hit);
   var total=bg[0]+hit[3];open+=total>0?bg[0]/total:0;
  }
  return new LookSun(uv.U,uv.V,open/9f*LookLens.EdgeFade(uv.U,uv.V));
 }
 static float[] Flatten((float X,float Y)[] v)=>[..v.SelectMany(p=>new[]{p.X,p.Y})];
 static readonly float[] RingUniform=Flatten([..Enumerable.Range(0,16).Select(k=>{var a=(k+.5f)*(2f*MathF.PI/16f);return(MathF.Cos(a),MathF.Sin(a));})]);
 // The look-tools composition. Reads the composition copy of the bound draw framebuffer and writes the graded frame back into it.
 // `supersample` > 1: the frame is drawn at that multiple of the output size; the flare work maps follow the OUTPUT size, so a supersampled
 // raster export and a traced frame of the same output size use identical work maps.
 void ApplyLensComposition(int draw,int width,int height,CompositionSettings s,LookFrame frame,CameraPose? camera,Func<float[],double>? exposure,int supersample=1)
 {
  double ev;
  if(!s.AutoExposure)ev=s.ExposureEv;else if(frame.AutoExposureEv is { } fixedEv)ev=fixedEv;else{var grid=MeterComposition(width,height);ev=exposure?.Invoke(grid)??AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(grid),s.AutoExposureCompensation);}
  LastAutoExposureEv=s.AutoExposure?ev:null;var grade=CompositionProcessor.Params(s,ev);
  var flare=s.FlareActive;FxTarget? ghost=null,streak=null,budget=null;var work=LensFlareMath.WorkSize(Math.Max(1,width/Math.Max(1,supersample)),Math.Max(1,height/Math.Max(1,supersample)));
  // Streak convolution is cubic in map width and the halo takes 192 taps per texel. While navigating, use smaller
  // intermediate maps; the existing interaction scope ends before captures/exports and idle redraws restore full quality.
  work=InteractiveLensPreview.FlareWorkSize(work,AtmosphereInteractionActive);
  if(flare)
  {
   LookSun? sun=frame.Sun;if(sun is null&&camera is not null){GL.BindFramebuffer(FramebufferTarget.Framebuffer,draw);GL.Viewport(0,0,width,height);sun=RasterSun(camera,s,width,height);}LastSun=sun;
   var (qw,qh)=work;var blobSize=LensFlareMath.BlobSize(work);
   var bright=Target("bright",qw,qh);var bp=FxProgram("bright",FxBright);SetSource(bp,width,height,grade);GL.Uniform2(GL.GetUniformLocation(bp,"uWork"),qw,qh);GL.Uniform1(GL.GetUniformLocation(bp,"uThreshold"),(float)s.FlareThreshold);GL.Uniform1(GL.GetUniformLocation(bp,"uClassic"),s.ClassicFlare?1:0);GL.Uniform1(GL.GetUniformLocation(bp,"uFlareWhite"),LensFlareMath.WhiteWorldShare(s));Pass(bp,bright);
   var source=Target("source",qw,qh);var sp=FxProgram("source",FxSource);GL.UseProgram(sp);GL.Uniform2(GL.GetUniformLocation(sp,"uWork"),qw,qh);GL.Uniform1(GL.GetUniformLocation(sp,"uAspect"),(float)width/height);GL.Uniform1(GL.GetUniformLocation(sp,"uSunStrength"),(float)s.FlareSun);
   GL.Uniform3(GL.GetUniformLocation(sp,"uSun"),sun?.U??0f,sun?.V??0f,sun?.Visibility??0f);GL.Uniform2(GL.GetUniformLocation(sp,"uRing"),16,RingUniform);Pass(sp,source,("uBright",bright.Texture));
   var half=Target("half",blobSize.Width,blobSize.Height);var hp=FxProgram("half",FxHalf);GL.UseProgram(hp);GL.Uniform2(GL.GetUniformLocation(hp,"uWork"),qw,qh);Pass(hp,half,("uMap",source.Texture));
   var (kh,kw)=LensFlareMath.BlobKernel(blobSize);DataTexture(ref kernelTexture,2*kh+1,2*kh+1,kw);
   var blob=Target("blob",blobSize.Width,blobSize.Height);var blp=FxProgram("blob",FxBlob);GL.UseProgram(blp);GL.Uniform2(GL.GetUniformLocation(blp,"uBlobSize"),blobSize.Width,blobSize.Height);GL.Uniform1(GL.GetUniformLocation(blp,"uHalf"),kh);Pass(blp,blob,("uMap",half.Texture),("uKernel",kernelTexture));
   ghost=Target("ghost",qw,qh);var gp=FxProgram("ghost",FxGhost);GL.UseProgram(gp);var ghosts=LensFlareMath.Ghosts();
   GL.Uniform2(GL.GetUniformLocation(gp,"uWork"),qw,qh);GL.Uniform2(GL.GetUniformLocation(gp,"uBlobSize"),blobSize.Width,blobSize.Height);GL.Uniform1(GL.GetUniformLocation(gp,"uAspect"),(float)width/height);GL.Uniform1(GL.GetUniformLocation(gp,"uHalo"),(float)s.FlareHalo);GL.Uniform1(GL.GetUniformLocation(gp,"uGhostCount"),s.FlareGhosts);
   GL.Uniform1(GL.GetUniformLocation(gp,"uGhostScale"),8,ghosts.Select(g=>g.Scale).ToArray());GL.Uniform1(GL.GetUniformLocation(gp,"uGhostFringe"),8,ghosts.Select(g=>g.Fringe).ToArray());GL.Uniform3(GL.GetUniformLocation(gp,"uGhostTint"),8,ghosts.SelectMany(g=>new[]{g.R,g.G,g.B}).ToArray());GL.Uniform2(GL.GetUniformLocation(gp,"uHaloDir"),LensFlareMath.HaloTaps,Flatten(LensFlareMath.HaloDirections));
   Pass(gp,ghost,("uBlob",blob.Texture));
   streak=Target("streak",qw,qh);
   if(s.FlareStreak>0)
   {
    var pre=Target("prefilter",qw,qh);var pp=FxProgram("prefilter",FxPrefilter);GL.UseProgram(pp);var filter=LensFlareMath.StreakPrefilter(s.FlareStreakThickness);GL.Uniform2(GL.GetUniformLocation(pp,"uWork"),qw,qh);GL.Uniform1(GL.GetUniformLocation(pp,"uTapCount"),filter.Offsets.Length);GL.Uniform1(GL.GetUniformLocation(pp,"uOffsets"),filter.Offsets.Length,filter.Offsets);GL.Uniform1(GL.GetUniformLocation(pp,"uWeights"),filter.Weights.Length,filter.Weights);Pass(pp,pre,("uMap",source.Texture));
    DataTexture(ref streakTexture,qw,1,LensFlareMath.StreakWeights(qw,s.FlareStreakLength));var tint=LensFlareMath.StreakTints[s.FlareStreakTint];
    var stp=FxProgram("streak",FxStreak);GL.UseProgram(stp);GL.Uniform2(GL.GetUniformLocation(stp,"uWork"),qw,qh);GL.Uniform3(GL.GetUniformLocation(stp,"uTint"),tint.R,tint.G,tint.B);GL.Uniform1(GL.GetUniformLocation(stp,"uStreak"),(float)s.FlareStreak);Pass(stp,streak,("uMap",pre.Texture),("uWeightsTex",streakTexture));
   }
   else{GL.BindFramebuffer(FramebufferTarget.Framebuffer,streak.Framebuffer);GL.ClearColor(0,0,0,0);GL.Clear(ClearBufferMask.ColorBufferBit);}
   budget=Target("budget",1,1);var bu=FxProgram("budget",FxBudget);GL.UseProgram(bu);GL.Uniform2(GL.GetUniformLocation(bu,"uWork"),qw,qh);GL.Uniform1(GL.GetUniformLocation(bu,"uClassic"),s.ClassicFlare?1:0);GL.Uniform1(GL.GetUniformLocation(bu,"uSunVisibility"),s.FlareSun>0?sun?.Visibility??0f:0f);Pass(bu,budget,("uBright",bright.Texture));
  }
  else LastSun=null;
  GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,draw);GL.Viewport(0,0,width,height);
  var cp=FxProgram("composite",FxComposite);SetSource(cp,width,height,grade);int U(string n)=>GL.GetUniformLocation(cp,n);
  GL.Uniform1(U("uBloom"),(float)s.Bloom);GL.Uniform1(U("uVignette"),(float)s.Vignette);GL.Uniform1(U("uBarHalf"),(float)(s.LetterboxAspect>0?Math.Min(1,width/(s.LetterboxAspect*height)):1));GL.Uniform1(U("uCa"),CompositionProcessor.AberrationScale(s));GL.Uniform2(U("uCenter"),width*.5f,height*.5f);
  GL.Uniform1(U("uFlare"),flare?1:0);GL.Uniform2(U("uWork"),work.Width,work.Height);var flareTint=LensFlareMath.Tints[s.FlareTint];GL.Uniform3(U("uFlareTint"),flareTint.R,flareTint.G,flareTint.B);GL.Uniform1(U("uFlareGain"),LensFlareMath.CompositeGain(s));
  GL.BindVertexArray(fxVao);
  if(flare){GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,ghost!.Texture);GL.Uniform1(U("uGhost"),1);GL.ActiveTexture(TextureUnit.Texture2);GL.BindTexture(TextureTarget.Texture2D,streak!.Texture);GL.Uniform1(U("uStreak"),2);GL.ActiveTexture(TextureUnit.Texture3);GL.BindTexture(TextureTarget.Texture2D,budget!.Texture);GL.Uniform1(U("uBudget"),3);GL.ActiveTexture(TextureUnit.Texture0);}
  else{GL.Uniform1(U("uGhost"),0);GL.Uniform1(U("uStreak"),0);GL.Uniform1(U("uBudget"),0);}
  GL.DrawArrays(PrimitiveType.Triangles,0,3);
 }
 internal double? LastAutoExposureEv {get;private set;}internal LookSun? LastSun {get;private set;}
 // Film grain on the bound draw framebuffer (the last step of the live viewport; exports apply FilmGrain on the CPU after downsampling).
 public void ApplyFilmGrain(int width,int height,CompositionSettings? settings,long frameKey)
 {
  var s=settings??RenderSettings.Composition;if(!s.HasFilmEffects||width<=0||height<=0)return;
  Guarded(width,height,draw=>
  {
   var gp=FxProgram("grain",FxGrain);SetSource(gp,width,height);int U(string n)=>GL.GetUniformLocation(gp,n);GL.Uniform1(U("uKey"),FilmGrain.Key(frameKey,s.GrainSeed));GL.Uniform1(U("uInv"),FilmGrain.CellScale(s,height));GL.Uniform1(U("uAmount"),(float)s.GrainAmount*FilmGrain.Strength);
   GL.Uniform1(U("uBarHalf"),(float)(s.LetterboxAspect>0?Math.Min(1,width/(s.LetterboxAspect*height)):1));GL.Uniform1(U("uColour"),s.GrainColour?1:0);GL.BindVertexArray(fxVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);
  });
 }
 // Copies the bound draw framebuffer into the composition texture, runs `body` drawing back into it, and restores every changed state.
 void Guarded(int width,int height,Action<int> body,bool copyColour=true,bool deep=false)
 {
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);GL.GetInteger(GetPName.CurrentProgram,out var oldProgram);GL.GetInteger(GetPName.VertexArrayBinding,out var oldVao);GL.GetInteger(GetPName.ActiveTexture,out var active);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);
  var bound=new int[5];for(var i=0;i<bound.Length;i++){GL.ActiveTexture(TextureUnit.Texture0+i);GL.GetInteger(GetPName.TextureBinding2D,out bound[i]);}var clear=new float[4];GL.GetFloat(GetPName.ColorClearValue,clear);GL.GetInteger(GetPName.DepthFunc,out var depthFunc);GL.GetInteger(GetPName.DepthWritemask,out var depthMask);
  var caps=new[]{EnableCap.DepthTest,EnableCap.CullFace,EnableCap.Blend,EnableCap.ScissorTest,EnableCap.FramebufferSrgb,EnableCap.Dither};var enabled=caps.Select(GL.IsEnabled).ToArray();
  try
  {
   foreach(var cap in caps)GL.Disable(cap);
   if(copyColour){EnsureComposition(width,height,deep);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,compositionFramebuffer);GL.BlitFramebuffer(0,0,width,height,0,0,width,height,ClearBufferMask.ColorBufferBit,BlitFramebufferFilter.Nearest);}
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,draw);GL.Viewport(0,0,width,height);body(draw);
  }
  finally
  {
   for(var i=0;i<caps.Length;i++){if(enabled[i])GL.Enable(caps[i]);else GL.Disable(caps[i]);}GL.DepthFunc((DepthFunction)depthFunc);GL.DepthMask(depthMask!=0);GL.ColorMask(true,true,true,true);GL.ClearColor(clear[0],clear[1],clear[2],clear[3]);
   for(var i=bound.Length-1;i>=0;i--){GL.ActiveTexture(TextureUnit.Texture0+i);GL.BindTexture(TextureTarget.Texture2D,bound[i]);}GL.ActiveTexture((TextureUnit)active);GL.BindVertexArray(oldVao);GL.UseProgram(oldProgram);
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);ResetDrawState();
  }
 }
 // A single-sample copy of the bound framebuffer's depth, in the same depth format (required by a depth blit).
 bool CopyDepth(int source,int width,int height)
 {
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var draw);
  GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);
  var scissor=GL.IsEnabled(EnableCap.ScissorTest);
  depthCopyError=null;
  if(depthCopyMeta is { } cached&&cached.Source==source&&cached.Width==width&&cached.Height==height&&depthCopyFramebuffer!=0&&depthCopyWidth==width&&depthCopyHeight==height&&depthCopyFormat==cached.Format)
  {
   try
   {
    if(scissor)GL.Disable(EnableCap.ScissorTest);
    GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,source);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,depthCopyFramebuffer);
    GL.BlitFramebuffer(0,0,width,height,0,0,width,height,ClearBufferMask.DepthBufferBit,BlitFramebufferFilter.Nearest);
    return true;
   }
   finally
   {
    if(scissor)GL.Enable(EnableCap.ScissorTest);
    GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);
    GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);
   }
  }
  GL.GetInteger(GetPName.TextureBinding2D,out var texture);
  try
  {
   int depthBits,stencilBits,componentType;SizedInternalFormat format;
   if(depthCopyMeta is { } meta&&meta.Source==source&&meta.Width==width&&meta.Height==height)
   {
    depthBits=meta.DepthBits;stencilBits=meta.StencilBits;componentType=meta.ComponentType;format=meta.Format;
   }
   else
   {
    GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,source);var attachment=source==0?FramebufferAttachment.Depth:FramebufferAttachment.DepthAttachment;
    GL.GetFramebufferAttachmentParameter(FramebufferTarget.ReadFramebuffer,attachment,FramebufferParameterName.FramebufferAttachmentDepthSize,out depthBits);
    GL.GetFramebufferAttachmentParameter(FramebufferTarget.ReadFramebuffer,source==0?FramebufferAttachment.Stencil:FramebufferAttachment.StencilAttachment,FramebufferParameterName.FramebufferAttachmentStencilSize,out stencilBits);
    GL.GetFramebufferAttachmentParameter(FramebufferTarget.ReadFramebuffer,attachment,FramebufferParameterName.FramebufferAttachmentComponentType,out componentType);
    while(GL.GetError()!=ErrorCode.NoError){}
    if(depthBits<=0){depthCopyError="no depth attachment";return false;}var isFloat=componentType==(int)All.Float;
    format=stencilBits>0?(isFloat?SizedInternalFormat.Depth32fStencil8:SizedInternalFormat.Depth24Stencil8):isFloat?SizedInternalFormat.DepthComponent32f:depthBits>=32?SizedInternalFormat.DepthComponent32:depthBits<=16?SizedInternalFormat.DepthComponent16:SizedInternalFormat.DepthComponent24;
   }
   if(depthCopyFramebuffer==0||depthCopyWidth!=width||depthCopyHeight!=height||depthCopyFormat!=format)
   {
    if(depthCopyFramebuffer!=0)
    {
     if(draw==depthCopyFramebuffer)draw=0;
     if(read==depthCopyFramebuffer)read=0;
     if(texture==depthCopyTexture)texture=0;
     GL.DeleteFramebuffer(depthCopyFramebuffer);GL.DeleteTexture(depthCopyTexture);
    }
    depthCopyTexture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,depthCopyTexture);GL.TexStorage2D(TextureTarget2d.Texture2D,1,format,width,height);
    GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureCompareMode,(int)All.None);
    // ReadBuffer applies to the read binding. Set it on the copy, never on the source.
    depthCopyFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,depthCopyFramebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,stencilBits>0?FramebufferAttachment.DepthStencilAttachment:FramebufferAttachment.DepthAttachment,TextureTarget.Texture2D,depthCopyTexture,0);
    GL.DrawBuffer(DrawBufferMode.None);GL.ReadBuffer(ReadBufferMode.None);depthCopyWidth=width;depthCopyHeight=height;depthCopyFormat=format;
   }
   if(scissor)GL.Disable(EnableCap.ScissorTest);
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,source);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,depthCopyFramebuffer);GL.BlitFramebuffer(0,0,width,height,0,0,width,height,ClearBufferMask.DepthBufferBit,BlitFramebufferFilter.Nearest);
   var error=GL.GetError();
   if(error!=ErrorCode.NoError){depthCopyError=$"{error} (depth {depthBits} bits, stencil {stencilBits}, type {componentType})";depthCopyMeta=null;return false;}
   depthCopyMeta=(source,width,height,depthBits,stencilBits,componentType,format);
   return true;
  }
  finally
  {
   if(scissor)GL.Enable(EnableCap.ScissorTest);
   GL.BindTexture(TextureTarget.Texture2D,texture);
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);
  }
 }
 internal string? FocusAidProblem {get;private set;}string? depthCopyError;bool focusDepthReady;
 internal double? LastFocusAidFocusCm {get;private set;}
 // Raster focus aid: copy the WORLD depth before the viewmodel clears it (see ProbeWorldSun); DrawFocusAid uses this copy once.
 internal void CaptureFocusDepth(int width,int height,int mode,CompositionSettings s)
 {
  focusDepthReady=false;if(mode<=0||!s.DepthOfField||width<=0||height<=0)return;depthCopyError=null;Guarded(width,height,draw=>focusDepthReady=CopyDepth(draw,width,height),copyColour:false);
 }
 // Viewport-only: paints the shared thin-lens CoC over the shown frame. Use the gun's own near-field projection at gun pixels and
 // the retained world projection everywhere else. Rendered uses its combined first-hit distances. Never included in exports.
 public void DrawFocusAid(int width,int height,int mode,CameraPose camera,CompositionSettings s,bool traced,int outputWidth)
 {
  var depthReady=focusDepthReady;focusDepthReady=false;if(mode<=0||!s.DepthOfField||width<=0||height<=0)return;
  if(!traced&&!depthReady){FocusAidProblem="The focus aid needs a readable depth buffer: "+(depthCopyError??"the world depth was not captured for this frame");return;}
  if(traced&&(traceW<=0||auxTex==0)){FocusAidProblem="The focus aid needs a traced frame.";return;}
  FocusAidProblem=null;
  Guarded(width,height,draw=>
  {
   var tanH=Math.Tan(camera.Fov*Math.PI/360);var tanV=tanH*height/width;double focus;
   if(traced&&TraceFocusCm>0)focus=TraceFocusCm;else if(!traced&&rasterFocusCm is { } drawn)focus=drawn;else if(!s.AutoFocus)focus=s.FocusDistanceCm;else focus=traced?LookLens.SkyFocusCm:CentreDepthCm(width,height);LastFocusAidFocusCm=focus;
   var fp=FxProgram("focus",FxFocusAid);SetSource(fp,width,height);int U(string n)=>GL.GetUniformLocation(fp,n);
   GL.Uniform1(U("uMode"),mode);GL.Uniform1(U("uTraced"),traced?1:0);GL.Uniform1(U("uNear"),1f);GL.Uniform1(U("uFar"),50000f);GL.Uniform1(U("uFocus"),(float)Math.Max(focus,10));GL.Uniform1(U("uCocScale"),(float)(LookLens.ApertureRadiusCm(camera.Fov,s.ApertureFStop,s.BlurStrength)/(2*tanH)));GL.Uniform1(U("uOutputWidth"),(float)outputWidth);
   GL.Uniform1(U("uTanH"),(float)tanH);GL.Uniform1(U("uTanV"),(float)tanV);GL.Uniform2(U("uTraceSize"),Math.Max(1,traceW),Math.Max(1,traceH));
   GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,traced?0:depthCopyTexture);GL.Uniform1(U("uDepth"),1);GL.ActiveTexture(TextureUnit.Texture2);GL.BindTexture(TextureTarget.Texture2D,traced?auxTex:0);GL.Uniform1(U("uAux"),2);GL.ActiveTexture(TextureUnit.Texture3);GL.BindTexture(TextureTarget.Texture2D,traced?aux2Tex:0);GL.Uniform1(U("uAux2"),3);
   var gunDepth=!traced&&rasterViewmodelDepthReady&&rasterViewmodelDepthWidth==width&&rasterViewmodelDepthHeight==height;GL.ActiveTexture(TextureUnit.Texture4);GL.BindTexture(TextureTarget.Texture2D,gunDepth?rasterViewmodelDepthTexture:0);GL.Uniform1(U("uViewDepth"),4);GL.Uniform1(U("uViewDepthOn"),gunDepth?1:0);GL.ActiveTexture(TextureUnit.Texture0);
   GL.BindVertexArray(fxVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);
  });
 }
 // The tracer's autofocus distance for a raster frame: the depth at the screen centre, else 10 m (sky).
 double CentreDepthCm(int width,int height)
 {
  var value=new float[1];GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,depthCopyFramebuffer);GL.ReadPixels(width/2,height/2,1,1,GlPixelFormat.DepthComponent,PixelType.Float,value);
  if(!(value[0]<1f))return LookLens.SkyFocusCm;double n=1,f=50000;var z=value[0]*2.0-1;return 2*f*n/((f+n)-z*(f-n));
 }
 // Checks only: the share of the last raster world-depth copy at the far plane, and of the last traced frame's pixels whose camera rays mostly
 // reached the sky (the tracer's own record, as TracedSun reads it).
 internal double WorldDepthSkyFractionForChecks()
 {
  if(depthCopyFramebuffer==0)return double.NaN;GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);var depth=new float[depthCopyWidth*depthCopyHeight];
  GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,depthCopyFramebuffer);GL.ReadPixels(0,0,depthCopyWidth,depthCopyHeight,GlPixelFormat.DepthComponent,PixelType.Float,depth);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);
  return depth.Count(z=>!(z<1f))/(double)depth.Length;
 }
 internal double TracedSkyFractionForChecks()
 {
  if(traceW<=0)return double.NaN;var n=traceW*traceH;var bg=new float[n*4];var hit=new float[n*4];
  GL.GetTextureImage(accumBgTex,0,GlPixelFormat.Rgba,PixelType.Float,bg.Length*4,bg);GL.GetTextureImage(aux2Tex,0,GlPixelFormat.Rgba,PixelType.Float,hit.Length*4,hit);
  var sky=0;for(var i=0;i<n;i++)if(bg[i*4]>hit[i*4+3])sky++;return sky/(double)n;
 }
 // Checks only: run the GPU composition and grain over an uploaded top-down BGRA frame (depth cleared to the far plane).
 internal byte[] CompositeForChecks(byte[] topDown,int width,int height,CompositionSettings s,LookFrame frame,bool grain=true)
 {
  GL.GetInteger(GetPName.FramebufferBinding,out var prior);var t=Target("checks",width,height,PixelInternalFormat.Rgba8);var depth=GL.GenRenderbuffer();
  try
  {
   GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,depth);GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.Depth24Stencil8,width,height);GL.BindFramebuffer(FramebufferTarget.Framebuffer,t.Framebuffer);GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthStencilAttachment,RenderbufferTarget.Renderbuffer,depth);
   var bottomUp=new byte[topDown.Length];var row=width*4;for(var y=0;y<height;y++)System.Buffer.BlockCopy(topDown,y*row,bottomUp,(height-1-y)*row,row);
   GL.BindTexture(TextureTarget.Texture2D,t.Texture);GL.TexSubImage2D(TextureTarget.Texture2D,0,0,0,width,height,GlPixelFormat.Bgra,PixelType.UnsignedByte,bottomUp);GL.ClearDepth(1);GL.Clear(ClearBufferMask.DepthBufferBit);
   ApplyComposition(width,height,s,frame);if(grain)ApplyFilmGrain(width,height,s,frame.FrameKey);GL.BindFramebuffer(FramebufferTarget.Framebuffer,t.Framebuffer);return ReadbackBgra(width,height);
  }
  finally{GL.BindFramebuffer(FramebufferTarget.Framebuffer,t.Framebuffer);GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthStencilAttachment,RenderbufferTarget.Renderbuffer,0);GL.DeleteRenderbuffer(depth);GL.BindFramebuffer(FramebufferTarget.Framebuffer,prior);}
 }
}
