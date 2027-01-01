using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;

namespace ValorantMvm;

// In-house offline path tracer for exports (GPU compute, GLSL 4.60 with ARB_bindless_texture). It traces the same world leaves,
// textures, normal and MRA maps the rasterizer draws, with the recovered static sun (cone-sampled) and SkyLight cubemap as the
// only light sources. Unreal's per-light IndirectLightingIntensity (sun 6.0, sky 0.75) scales light that has bounced at least
// once, as Lightmass does. Camera rays that miss show the preview's flat background colour; the cubemap only lights.
// Inferred/approximate: sun cone angle, translucent glass as stochastic pass-through, unlit materials as emitters, no lamps.
sealed partial class GpuWorldRenderer
{
 const string TraceCommon="""
  #version 460
  #extension GL_ARB_bindless_texture : require
  struct Node{vec4 a;vec4 b;};uniform float uCullSign;
  struct Mat{uvec2 albedo;uvec2 normal;uvec2 mra;uvec2 emask;vec4 color;vec4 info;vec4 emit;};
  layout(std430,binding=0) readonly buffer Nodes{Node nodes[];};
  layout(std430,binding=1) readonly buffer Verts{vec4 verts[];};
  layout(std430,binding=2) readonly buffer Tris{uvec4 tris[];};
  layout(std430,binding=3) readonly buffer Mats{Mat mats[];};
  struct Lamp{vec4 a;vec4 b;vec4 c;vec4 d;vec4 e;vec4 f;vec4 g;};
  layout(std430,binding=4) readonly buffer Lamps{Lamp lamps[];};
  layout(std430,binding=5) readonly buffer Cells{uvec2 cells[];};
  layout(std430,binding=6) readonly buffer LampIndex{uint lampIndex[];};
  layout(std430,binding=7) readonly buffer Intersections{vec4 intersectionData[];};
  uniform bool uPackedTriangles;
  layout(std430,binding=9) readonly buffer MatGroups{uint matGroup[];};
  """;
 const string TraceShader="""
  // Features this sample cannot reach are compiled out (TraceFeatureDefines): the same values and random sequence, a smaller program.
  #ifdef MVM_NO_DUST
  #define GATE_DUST false
  #else
  #define GATE_DUST (uDust>0.0)
  #endif
  #ifdef MVM_NO_SHAFT
  #define GATE_SHAFT false
  #else
  #define GATE_SHAFT (uShaft>0.0)
  #endif
  uniform float uShaftGain;
  #ifdef MVM_NO_ATMOSPHERE
  #define GATE_WEATHER false
  #define GATE_CLOUD false
  #define GATE_ATMSKY false
  #define GATE_WET false
  #define GATE_POV false
  #define GATE_NIGHT false
  #define GATE_NIGHTLAMPS false
  #else
  #define GATE_WEATHER (uAtmWet.w>0.0)
  #define GATE_CLOUD (uAtmCloud.w>0.0)
  #define GATE_ATMSKY (uAtmSky.x>0.0)
  #define GATE_WET (uAtmWetOn!=0)
  #define GATE_POV true
  #define GATE_NIGHT (uAtmNight>0.0)
  #define GATE_NIGHTLAMPS (uAtmNightLamps!=0)
  #endif
  #ifdef MVM_NO_WHITE
  #define GATE_WHITE false
  #else
  #define GATE_WHITE (uWhiteWorldAmount>0.0)
  #endif
  #define GATE_WAVE (uWaveCount>0)
  #ifdef MVM_NO_OBJECTS
  #define OBJECT_LIGHTS 0
  #else
  #define OBJECT_LIGHTS uObjectLights
  #endif
  #ifdef MVM_NO_RELIGHT
  #define GATE_RELIGHT false
  #else
  #define GATE_RELIGHT uRelight
  #endif
  #ifdef MVM_NO_SMOKE
  #define GATE_SMOKE false
  #else
  #define GATE_SMOKE true
  #endif
  #ifdef MVM_NO_FX78
  #define GATE_FX78 false
  #else
  #define GATE_FX78 true
  #endif
  #ifdef MVM_NO_PARTICLES
  #define GATE_PARTICLES false
  #else
  #define GATE_PARTICLES true
  #endif
  #ifdef MVM_PACKED_ONLY
  #define GATE_PACKED true
  #else
  #define GATE_PACKED uPackedTriangles
  #endif
  layout(local_size_x=8,local_size_y=8) in;
  layout(rgba32f,binding=0) uniform image2D uAccum;layout(rgba32f,binding=1) uniform image2D uAccumBg;layout(rgba32f,binding=3) uniform image2D uAux;layout(rgba32f,binding=4) uniform image2D uAux2;layout(rgba32f,binding=6) uniform image2D uPrimaryAdditive;
  #ifdef MVM_ADAPTIVE
  layout(r32f,binding=5) uniform image2D uSampleCounts;layout(rgba32f,binding=7) uniform image2D uVariance;
  uniform float uNoiseThreshold,uTransportEvents;uniform int uMinimumSamples;uniform vec3 uBackgroundLinear;uniform float uAdaptiveExposure;
  #endif
  uniform ivec2 uSize;uniform int uRowOffset,uRowEnd;uniform bool uDebugGrey;uniform uint uSample;uniform int uMaxBounces;
  uniform vec3 uEye,uForward,uRight,uUp;uniform float uTanH,uTanV,uLensRadius,uFocus;
  uniform vec3 uSunDir,uSunRadiance,uSkyLinear;uniform float uSunCos,uSunIndirect,uSkyIndirect,uEmissiveScale;
  uniform float uWhiteWorldAmount,uWhiteWorldShadowDepthOffset;
  uniform float uWhiteWorldReflectionAmount,uWhiteWorldReflectionSoftness;
  uniform bool uWhiteReflectFix;
  // Look > World style > Player overlap: over White world a camera ray takes the nearest player (bodies and their guns) even when the
  // map stands in front of it, as the raster draws them. gPlayersOnly limits one closest-hit trace to player geometry.
  uniform bool uPlayersOver;bool gPlayersOnly=false;
  uniform int uWaveCount;uniform vec4 uWaveA[8],uWaveB[8];uniform vec3 uWaveGlowColor;
  uniform int uTurfCount,uTurfWorldMaterials;uniform vec4 uTurf[96];
  // Grass ground under flower bloom (FlowerBloom.Turf): x/y/z = linear grass albedo, w = coverage, on upward-facing world surfaces only.
  float turfHash(vec2 i){return fract(sin(dot(mod(i,4096.0),vec2(127.1,311.7)))*43758.5453);}
  float turfNoise(vec2 p){vec2 i=floor(p),f=fract(p);f=f*f*(3.0-2.0*f);return mix(mix(turfHash(i),turfHash(i+vec2(1,0)),f.x),mix(turfHash(i+vec2(0,1)),turfHash(i+vec2(1,1)),f.x),f.y);}
  vec4 turf(vec3 p,vec3 n){if(n.z<0.6)return vec4(0.0);float edge=turfNoise(p.xy/11.0)*0.6+turfNoise(p.xy/3.5)*0.4;float cover=0.0;for(int i=0;i<uTurfCount;i++){vec3 d=p-uTurf[i].xyz;if(abs(d.z)>30.0)continue;float r=uTurf[i].w;cover=max(cover,1.0-smoothstep(r*0.5,r,length(d.xy)+(edge-0.5)*r*0.6));}
   if(cover<=0.0)return vec4(0.0);float g=turfNoise(p.xy/1.6)*0.5+turfNoise(p.xy/0.55)*0.35+turfNoise(p.xy/7.0)*0.15;vec3 c=mix(vec3(0.060,0.095,0.032),vec3(0.135,0.180,0.060),g);return vec4(mix(c,vec3(dot(c,vec3(0.2126,0.7152,0.0722))),0.2),cover*0.9);}
  uniform int uBloodCount;uniform vec4 uBloodA[16],uBloodB[16];
  // Scene > Blood look (BloodFx.Look): xy = seed offset, z = splatter density (0.5 = original), w = droplet scale; its stain and traced base colour.
  uniform vec4 uBloodLook;uniform vec3 uBloodStain,uBloodBase;
  // Blood decals (BloodFx.cs): a floor pool with a noisy rim, or wall splatter blotches thinning toward the edge. w = coverage.
  float blood(vec3 p,vec3 n){float cover=0.0;for(int i=0;i<uBloodCount;i++){vec3 N=uBloodB[i].xyz;if(dot(n,N)<0.55)continue;vec3 d=p-uBloodA[i].xyz;float h=dot(d,N);if(abs(h)>12.0)continue;
   vec3 t=d-N*h;float r=length(t);float R=uBloodA[i].w;if(r>R*1.6)continue;float kind=floor(uBloodB[i].w/10.0);float s=uBloodB[i].w-kind*10.0;
   vec3 u=normalize(cross(N,abs(N.z)<0.9?vec3(0.0,0.0,1.0):vec3(1.0,0.0,0.0)));vec2 q=vec2(dot(t,u),dot(t,cross(N,u)))+uBloodA[i].xy*0.37+uBloodLook.xy;float e;
   if(kind<0.5){float rim=turfNoise(q/9.0)*0.55+turfNoise(q/3.0)*0.2;e=1.0-smoothstep(R*(0.62+rim)-4.0,R*(0.62+rim),r);}
   else{float blob=turfNoise(q/(2.6*uBloodLook.w))*0.7+turfNoise(q/(0.9*uBloodLook.w))*0.3;float fall=1.0-smoothstep(0.1*R,R*1.3,r);float dense=(uBloodLook.z-0.5)*0.7;e=smoothstep(0.78-0.5*fall-dense,0.84-0.5*fall-dense,blob);}
   cover=max(cover,e*s);}
   return cover;}
  // Blood over White world (MVM_BLOOD_WHITE_WORLD_OFF=1 = bleached): the same red stain the map's blood uses, multiplied into the white
  // target so it keeps the white map's shading; a colour-wave drain greys it like everything else.
  uniform bool uBloodWhiteWorld;
  vec3 bloodStain(float b,float drain){vec3 s=mix(vec3(1.0),uBloodStain,b);return mix(s,vec3(dot(s,vec3(0.2126,0.7152,0.0722))),drain);}
  """+PaintTraceGlsl+"""
  // Colour wave (ColourWaves.cs): x = how much to desaturate, y = front glow at a world position. Waves arrive newest first; in Colour returns
  // the newest kill alone sets the grey (it supersedes older ones), in Colour drains every wave adds its grey sphere. The glow is a thin rim.
  vec2 colourWave(vec3 p){float desat=0.0,glow=0.0;for(int i=0;i<uWaveCount;i++){float d=distance(p,uWaveA[i].xyz);float inside=1.0-smoothstep(max(0.0,uWaveA[i].w-uWaveB[i].x),uWaveA[i].w,d);if(i==0||uWaveB[i].z>0.5)desat=max(desat,uWaveB[i].y*(uWaveB[i].z<0.5?1.0-inside:inside));float f=(d-uWaveA[i].w)/max(8.0,uWaveB[i].x*0.15);glow+=uWaveB[i].w*exp(-f*f);}return vec2(desat,glow);}
  uniform samplerCube uSkyCube;uniform bool uRealmLighting;uniform vec3 uGridMin;uniform float uCell;uniform ivec3 uGridDim;uniform bool uLamps;uniform bool uGather,uBakedOnly,uHybrid,uGlassShadows;uniform int uDynRoot,uWorldRoot;uniform vec3 uBakeTint;uniform sampler2D uLightmapAtlas,uLightmapCoef;uniform bool uLightmapFill;uniform float uShaft,uShaftG,uShaftMax;uniform bool uShaftOnly;uniform bool uRelight;uniform vec3 uNativeSunDir,uNativeSunRadiance;uniform float uBakeKeep;uniform float uDust,uDustCell,uDustRadius,uDustRange,uDustGain,uDustTime;uniform vec4 uFxBright;
  uniform bool uFog;uniform float uFogCollapsed,uFogDensity,uFogFalloff,uFogStart,uFogHeight,uFogMinOpacity;uniform vec3 uFogColorLinear,uFogDirLinear;
  #ifdef MVM_SKY_DOME
  uniform sampler2D uSkyDomeBg;
  #endif
  ATMOSPHERE_COMMON
  uint seed;
  // One traversal stack for the whole invocation: trace() and transmit() never nest. A local array in each of the many inlined
  // traversal copies made the driver keep every copy in slow per-thread memory (about five times slower on an RTX 5060).
  #ifdef MVM_WIDE_BVH
  #define TRACE_STACK 96
  #else
  #define TRACE_STACK 64
  #endif
  #ifdef MVM_LOCAL_STACK
  #define STACK_DECL int stack[TRACE_STACK];
  #else
  int stack[TRACE_STACK];
  #define STACK_DECL
  #endif
  #ifdef MVM_PASS_AOVS
  layout(std430,binding=8) buffer PassAov{vec4 passAov[];};
  #define PASS_FX(v) if(bounce==0){uint pgm=matGroup[tr.w];if(pgm==3u)fxV+=(v);else if(pgm==1u)fxP+=(v);}
  #define PASS_HIT(nrm) if(pg<0&&bounce==0){pg=int(matGroup[tr.w]);pn=(nrm);pz=dot(p-uEye,uForward);}
  #else
  #define PASS_FX(v)
  #define PASS_HIT(nrm)
  #endif
  uint pcg(uint v){uint s=v*747796405u+2891336453u;uint w=((s>>((s>>28u)+4u))^s)*277803737u;return (w>>22u)^w;}
  #ifdef MVM_LOW_NOISE
  // Low-noise sampling: shuffled Owen-scrambled Sobol pairs (Burley 2020) for the camera-visible dimensions (pixel, lens, sunbeam,
  // sun disc, lobe choice and direction); deeper bounces keep PCG. A pure function of pixel, sample index and dimension.
  uint qmcPixel=0u;uvec2 qmcPair=uvec2(0u);int qmcLeft=0;
  uint qmcOwen(uint x,uint s){x=bitfieldReverse(x);x+=s;x^=x*0x6c50b47cu;x^=x*0xb82f1e52u;x^=x*0xc7afe638u;x^=x*0x8d22f6e6u;return bitfieldReverse(x);}
  void QMC(uint dim){uint h=pcg(qmcPixel+dim*2654435761u);uint i=qmcOwen(uSample,h);uint a=bitfieldReverse(i);uint b=0u,v=0x80000000u;for(uint k=i;k!=0u;k>>=1u){if((k&1u)!=0u)b^=v;v^=v>>1u;}qmcPair=uvec2(qmcOwen(a,pcg(h+1u)),qmcOwen(b,pcg(h+2u)));qmcLeft=2;}
  float rnd(){if(qmcLeft>0){qmcLeft--;return float(qmcLeft==1?qmcPair.x:qmcPair.y)*(1.0/4294967296.0);}seed=pcg(seed);return float(seed)*(1.0/4294967296.0);}
  #define QMC_AT(dim) qmcLeft=0;if(bounce==0&&glassPasses==0)QMC(dim);
  #else
  #define QMC(dim)
  #define QMC_AT(dim)
  float rnd(){seed=pcg(seed);return float(seed)*(1.0/4294967296.0);}
  #endif
  bool box(vec3 o,vec3 inv,vec3 mn,vec3 mx,float tmax,out float tn){vec3 t0=(mn-o)*inv,t1=(mx-o)*inv;vec3 lo=min(t0,t1),hi=max(t0,t1);tn=max(max(lo.x,lo.y),max(lo.z,0.0));float tf=min(min(hi.x,hi.y),min(hi.z,tmax));return tn<=tf;}
  vec2 triUv(uvec4 t,vec2 b){vec2 u0=vec2(verts[t.x*3u].w,verts[t.x*3u+1u].w),u1=vec2(verts[t.y*3u].w,verts[t.y*3u+1u].w),u2=vec2(verts[t.z*3u].w,verts[t.z*3u+1u].w);return u0*(1.0-b.x-b.y)+u1*b.x+u2*b.y;}
  vec3 srgbLin0(vec3 c);
  vec4 nativeParticleTex(uvec4 t,vec2 b){Mat m=mats[t.w];vec2 uv=triUv(t,b);vec4 aux=verts[t.x*3u+2u]*(1.0-b.x-b.y)+verts[t.y*3u+2u]*b.x+verts[t.z*3u+2u]*b.y;vec2 uv2=aux.xy;if(m.info.w>0.5){uv.y=1.0-uv.y;uv2.y=1.0-uv2.y;}if(m.emit.w<-0.5&&m.info.x<7.0){vec4 c=textureLod(sampler2D(m.albedo),uv,0.0);return vec4(srgbLin0(c.rgb)*aux.rgb,c.a*clamp(-1.0-aux.w,0.0,1.0));}vec4 a=textureLod(sampler2D(m.albedo),uv,0.0),n=textureLod(sampler2D(m.albedo),uv2,0.0);float f=clamp(aux.z,0.0,1.0);return vec4(mix(srgbLin0(a.rgb),srgbLin0(n.rgb),f),mix(a.a,n.a,f));}
  float matAlpha(uvec4 t,vec2 b){Mat m=mats[t.w];if(m.info.x>=5.0&&m.info.x<9.5)return nativeParticleTex(t,b).a*m.color.a;vec2 uv=triUv(t,b);if(m.info.w>0.5)uv.y=1.0-uv.y;return textureLod(sampler2D(m.albedo),uv,0.0).a*m.color.a;}
  """+SmokeTraceGlsl+"""
  // info.x: 0 opaque, 1 cutout, 2 translucent, 3 emissive, 4 translucent emission, 5 native alpha particle, 6 native additive particle, 10 wall mark; info.y clip.
  bool tri(vec3 o,vec3 d,uint ti,inout float best,out vec2 bary){
   vec3 p0,e1,e2;if(GATE_PACKED){p0=intersectionData[ti*3u].xyz;e1=intersectionData[ti*3u+1u].xyz;e2=intersectionData[ti*3u+2u].xyz;}
   else{uvec4 t=tris[ti];p0=verts[t.x*3u].xyz;e1=verts[t.y*3u].xyz-p0;e2=verts[t.z*3u].xyz-p0;}vec3 pv=cross(d,e2);float det=dot(e1,pv);if(abs(det)<1e-9)return false;
   float id=1.0/det;vec3 tv=o-p0;float u=dot(tv,pv)*id;if(u<0.0||u>1.0)return false;vec3 qv=cross(tv,e1);float v=dot(d,qv)*id;if(v<0.0||u+v>1.0)return false;float tt=dot(e2,qv)*id;
   if(tt<=0.01||tt>=best)return false;if(det*uCullSign<0.0&&mats[tris[ti].w].info.z<0.5)return false;if(gPlayersOnly&&matGroup[tris[ti].w]!=1u)return false;bary=vec2(u,v);best=tt;return true;}
  // Closest hit; cutout texels below the clip are skipped, translucent surfaces are hit with probability alpha.
  #ifndef MVM_FAST_BVH
  bool trace(vec3 o,vec3 d,float tmax,out float tHit,out uint triIndex,out vec2 bary){
   vec3 inv=1.0/(abs(d)+1e-20)*sign(d+1e-30);tHit=tmax;bool any=false;STACK_DECL int sp=0;if(!gPlayersOnly)stack[sp++]=0;if(uDynRoot>0)stack[sp++]=uDynRoot;
   while(sp>0){
    Node n=nodes[stack[--sp]];float tn;if(!box(o,inv,n.a.xyz,n.b.xyz,tHit,tn))continue;
    int first=floatBitsToInt(n.a.w),count=floatBitsToInt(n.b.w);
    if(count>0){for(int i=first;i<first+count;i++){float cand=tHit;vec2 b;if(!tri(o,d,uint(i),cand,b))continue;uvec4 t=tris[i];float kind=mats[t.w].info.x;
      if(kind==1.0&&matAlpha(t,b)<mats[t.w].info.y)continue;if(GATE_SMOKE&&kind==9.0&&mats[t.w].color.r>0.5&&smokeAt(t,b,o,d,cand).a<mats[t.w].color.a)continue;
      // Resolve particle coverage before it can shorten the camera's fog/shaft
      // segment or replace its first-hit depth. Zero alpha consumes no RNG.
      if(kind==4.0||kind==10.0||(GATE_PARTICLES&&kind>=5.0&&kind<7.0)){float a=clamp(matAlpha(t,b),0.0,1.0);if(a<=0.0||(kind!=6.0&&rnd()>=a))continue;}
      tHit=cand;bary=b;triIndex=uint(i);any=true;}}
    else{Node l=nodes[first],r=nodes[first+1];float tl,tr;bool hl=box(o,inv,l.a.xyz,l.b.xyz,tHit,tl),hr=box(o,inv,r.a.xyz,r.b.xyz,tHit,tr);
      if(hl&&hr){if(tl<tr){stack[sp++]=first+1;stack[sp++]=first;}else{stack[sp++]=first;stack[sp++]=first+1;}}else if(hl)stack[sp++]=first;else if(hr)stack[sp++]=first+1;}
   }
   return any;}
  #else

  #ifdef MVM_WIDE_BVH
  // Four-wide compressed nodes (GpuWideBvh.cs): 8-bit child boxes against the node origin with power-of-two quanta.
  layout(std430,binding=11) readonly buffer WideNodes{uvec4 wnodes[];};
  void wideHits(int node,vec3 o,vec3 inv,float tmax,out vec4 tn,out ivec4 child){
   uvec4 w0=wnodes[node*4],w1=wnodes[node*4+1],w2=wnodes[node*4+2];child=ivec4(wnodes[node*4+3]);
   vec3 sc=uintBitsToFloat((uvec3(w0.w,w0.w>>8u,w0.w>>16u)&255u)<<23u);vec3 a=sc*inv,b=(uintBitsToFloat(w0.xyz)-o)*inv;const uvec4 sh=uvec4(0u,8u,16u,24u);
   vec4 lx=vec4((uvec4(w1.x)>>sh)&255u)*a.x+b.x,hx=vec4((uvec4(w1.w)>>sh)&255u)*a.x+b.x,ly=vec4((uvec4(w1.y)>>sh)&255u)*a.y+b.y,hy=vec4((uvec4(w2.x)>>sh)&255u)*a.y+b.y,lz=vec4((uvec4(w1.z)>>sh)&255u)*a.z+b.z,hz=vec4((uvec4(w2.y)>>sh)&255u)*a.z+b.z;
   vec4 near=max(max(min(lx,hx),min(ly,hy)),max(min(lz,hz),vec4(0.0)));vec4 far=min(min(max(lx,hx),max(ly,hy)),min(max(lz,hz),vec4(tmax)));
   tn=mix(vec4(3e38),near,bvec4(uvec4(lessThanEqual(near,far))&uvec4(notEqual(child,ivec4(0x7fffffff)))));}
  void wideSwap(inout float ta,inout float tb,inout int ca,inout int cb){if(tb<ta){float x=ta;ta=tb;tb=x;int y=ca;ca=cb;cb=y;}}
  void wideSort(inout vec4 t,inout ivec4 c){wideSwap(t.x,t.y,c.x,c.y);wideSwap(t.z,t.w,c.z,c.w);wideSwap(t.x,t.z,c.x,c.z);wideSwap(t.y,t.w,c.y,c.w);wideSwap(t.y,t.z,c.y,c.z);}
  #endif
  #ifdef MVM_REGISTER_TRAVERSAL
  bool traceRegister(vec3 o,vec3 d,float tmax,out float tHit,out uint triIndex,out vec2 bary){
   vec3 inv=1.0/(abs(d)+1e-20)*sign(d+1e-30);tHit=tmax;bool any=false;STACK_DECL int sp=0;
   int descriptor=uWorldRoot;if(uDynRoot!=0){if(!gPlayersOnly)stack[sp++]=descriptor;descriptor=uDynRoot;}
   while(true){
    if(descriptor<0){int first=descriptor&0x07ffffff,count=int((uint(descriptor)>>27u)&15u)+1;
     for(int i=first;i<first+count;i++){float cand=tHit;vec2 b;if(!tri(o,d,uint(i),cand,b))continue;uvec4 t=tris[i];float kind=mats[t.w].info.x;
      if(kind==1.0&&matAlpha(t,b)<mats[t.w].info.y)continue;if(GATE_SMOKE&&kind==9.0&&mats[t.w].color.r>0.5&&smokeAt(t,b,o,d,cand).a<mats[t.w].color.a)continue;
      if(kind==4.0||kind==10.0||(GATE_PARTICLES&&kind>=5.0&&kind<7.0)){float a=clamp(matAlpha(t,b),0.0,1.0);if(a<=0.0||(kind!=6.0&&rnd()>=a))continue;}
      tHit=cand;bary=b;triIndex=uint(i);any=true;}
    }else{
     #ifdef MVM_WIDE_BVH
     vec4 tw;ivec4 cw;wideHits(descriptor,o,inv,tHit,tw,cw);wideSort(tw,cw);
     if(tw.w<1e38)stack[sp++]=cw.w;if(tw.z<1e38)stack[sp++]=cw.z;if(tw.y<1e38)stack[sp++]=cw.y;if(tw.x<1e38){descriptor=cw.x;continue;}
     #else
     Node l=nodes[descriptor*2],r=nodes[descriptor*2+1];float tl,tr;bool hl=box(o,inv,l.a.xyz,l.b.xyz,tHit,tl),hr=box(o,inv,r.a.xyz,r.b.xyz,tHit,tr);int li=floatBitsToInt(l.a.w),ri=floatBitsToInt(r.a.w);
     if(hl&&hr){if(tl<tr){stack[sp++]=ri;descriptor=li;}else{stack[sp++]=li;descriptor=ri;}continue;}
     if(hl){descriptor=li;continue;}if(hr){descriptor=ri;continue;}
     #endif
    }
    if(sp==0)break;descriptor=stack[--sp];
   }return any;
  }
  #endif
  bool trace(vec3 o,vec3 d,float tmax,out float tHit,out uint triIndex,out vec2 bary){
   #if defined(MVM_REGISTER_TRAVERSAL) && !defined(MVM_NEAR_CULL)
   return traceRegister(o,d,tmax,tHit,triIndex,bary);
   #else
   vec3 inv=1.0/(abs(d)+1e-20)*sign(d+1e-30);tHit=tmax;bool any=false;STACK_DECL int sp=0;if(!gPlayersOnly)stack[sp++]=uWorldRoot;if(uDynRoot!=0)stack[sp++]=uDynRoot;
   #ifdef MVM_NEAR_CULL
   // Pending siblings were bounded before nearer descendants updated tHit. Keep
   // their entry distance so those now behind the closest hit do no more work.
   float stackNear[64];for(int i=0;i<sp;i++)stackNear[i]=0.0;
   #endif
   while(sp>0){
    --sp;int descriptor=stack[sp];
    #ifdef MVM_NEAR_CULL
    float pendingNear=stackNear[sp];if(pendingNear>tHit)continue;
    #endif
    if(descriptor<0){int first=descriptor&0x07ffffff,count=int((uint(descriptor)>>27u)&15u)+1;
     for(int i=first;i<first+count;i++){float cand=tHit;vec2 b;if(!tri(o,d,uint(i),cand,b))continue;uvec4 t=tris[i];float kind=mats[t.w].info.x;
      if(kind==1.0&&matAlpha(t,b)<mats[t.w].info.y)continue;if(GATE_SMOKE&&kind==9.0&&mats[t.w].color.r>0.5&&smokeAt(t,b,o,d,cand).a<mats[t.w].color.a)continue;
      if(kind==4.0||kind==10.0||(GATE_PARTICLES&&kind>=5.0&&kind<7.0)){float a=clamp(matAlpha(t,b),0.0,1.0);if(a<=0.0||(kind!=6.0&&rnd()>=a))continue;}
      tHit=cand;bary=b;triIndex=uint(i);any=true;}continue;}
    Node l=nodes[descriptor*2],r=nodes[descriptor*2+1];float tl,tr;bool hl=box(o,inv,l.a.xyz,l.b.xyz,tHit,tl),hr=box(o,inv,r.a.xyz,r.b.xyz,tHit,tr);int li=floatBitsToInt(l.a.w),ri=floatBitsToInt(r.a.w);
    #ifdef MVM_NEAR_CULL
    if(hl&&hr){if(tl<tr){stackNear[sp]=tr;stack[sp++]=ri;stackNear[sp]=tl;stack[sp++]=li;}else{stackNear[sp]=tl;stack[sp++]=li;stackNear[sp]=tr;stack[sp++]=ri;}}else if(hl){stackNear[sp]=tl;stack[sp++]=li;}else if(hr){stackNear[sp]=tr;stack[sp++]=ri;}
    #else
    if(hl&&hr){if(tl<tr){stack[sp++]=ri;stack[sp++]=li;}else{stack[sp++]=li;stack[sp++]=ri;}}else if(hl)stack[sp++]=li;else if(hr)stack[sp++]=ri;
    #endif
   }return any;
   #endif
  }
  #endif
  vec3 srgbLin0(vec3 c){return mix(c/12.92,pow((c+0.055)/1.055,vec3(2.4)),vec3(greaterThan(c,vec3(0.04045))));}
  // Shadow ray: 0 on any opaque hit before tmax, otherwise the product of glass tints crossed (order-independent).
  #ifndef MVM_FAST_BVH
  vec3 transmit(vec3 o,vec3 d,float tmax){
   vec3 inv=1.0/(abs(d)+1e-20)*sign(d+1e-30);vec3 T=vec3(1.0);STACK_DECL int sp=0;stack[sp++]=0;if(uDynRoot>0)stack[sp++]=uDynRoot;
   while(sp>0){
    Node n=nodes[stack[--sp]];float tn;if(!box(o,inv,n.a.xyz,n.b.xyz,tmax,tn))continue;
    int first=floatBitsToInt(n.a.w),count=floatBitsToInt(n.b.w);
    if(count>0){for(int i=first;i<first+count;i++){float cand=tmax;vec2 b;if(!tri(o,d,uint(i),cand,b))continue;uvec4 t=tris[i];float kind=mats[t.w].info.x;
      if(kind==1.0&&matAlpha(t,b)<mats[t.w].info.y)continue;
      if(kind==4.0||kind>=5.0)continue;// Short-lived particles do not cast opaque shadows.
      if(kind==2.0&&!uGlassShadows)continue;// game bake: translucent glass casts no static shadow
      if(kind==2.0){Mat m=mats[t.w];vec2 uv=triUv(t,b);if(m.info.w>0.5)uv.y=1.0-uv.y;vec4 tex=textureLod(sampler2D(m.albedo),uv,0.0);float a=tex.a*m.color.a;T*=mix(vec3(1.0),((m.emit.w==4.0||m.emit.w==5.0)?srgbLin0(tex.rgb)*m.color.rgb:srgbLin0(tex.rgb*m.color.rgb)),a);continue;}
      return vec3(0.0);}}
    else{stack[sp++]=first;stack[sp++]=first+1;}
   }
   return T;}
  #elif defined(MVM_REGISTER_SHADOW)
  // Register descent, as traceRegister: the nearer child continues without a stack round trip. Binary visibility does not depend
  // on order; tinted glass keeps the right-first order and with it the float multiplication order of the stack version below.
  vec3 transmit(vec3 o,vec3 d,float tmax){
   vec3 inv=1.0/(abs(d)+1e-20)*sign(d+1e-30);vec3 T=vec3(1.0);STACK_DECL int sp=0;
   int descriptor=uWorldRoot;if(uDynRoot!=0){stack[sp++]=descriptor;descriptor=uDynRoot;}
   while(true){
    if(descriptor<0){int first=descriptor&0x07ffffff,count=int((uint(descriptor)>>27u)&15u)+1;
     for(int i=first;i<first+count;i++){float cand=tmax;vec2 b;if(!tri(o,d,uint(i),cand,b))continue;uvec4 t=tris[i];float kind=mats[t.w].info.x;
      if(kind==1.0&&matAlpha(t,b)<mats[t.w].info.y)continue;
      if(kind==4.0||kind>=5.0)continue;
      if(kind==2.0&&!uGlassShadows)continue;
      if(kind==2.0){Mat m=mats[t.w];vec2 uv=triUv(t,b);if(m.info.w>0.5)uv.y=1.0-uv.y;vec4 tex=textureLod(sampler2D(m.albedo),uv,0.0);float a=tex.a*m.color.a;T*=mix(vec3(1.0),((m.emit.w==4.0||m.emit.w==5.0)?srgbLin0(tex.rgb)*m.color.rgb:srgbLin0(tex.rgb*m.color.rgb)),a);continue;}
      return vec3(0.0);}
    }else{
     #ifdef MVM_WIDE_BVH
     // Nearer children first ends an opaque shadow sooner; tinted glass keeps the fixed slot order (deterministic products).
     vec4 tw;ivec4 cw;wideHits(descriptor,o,inv,tmax,tw,cw);if(!uGlassShadows)wideSort(tw,cw);
     if(tw.w<1e38)stack[sp++]=cw.w;if(tw.z<1e38)stack[sp++]=cw.z;if(tw.y<1e38)stack[sp++]=cw.y;if(tw.x<1e38){descriptor=cw.x;continue;}
     #else
     Node l=nodes[descriptor*2],r=nodes[descriptor*2+1];float tl,tr;bool hl=box(o,inv,l.a.xyz,l.b.xyz,tmax,tl),hr=box(o,inv,r.a.xyz,r.b.xyz,tmax,tr);int li=floatBitsToInt(l.a.w),ri=floatBitsToInt(r.a.w);
     if(hl&&hr){if(uGlassShadows||tr<tl){stack[sp++]=li;descriptor=ri;}else{stack[sp++]=ri;descriptor=li;}continue;}
     if(hl){descriptor=li;continue;}if(hr){descriptor=ri;continue;}
     #endif
    }
    if(sp==0)break;descriptor=stack[--sp];
   }return T;}
  #if defined(MVM_SHAFT_MAP)&&!defined(MVM_NO_SHAFT)
  #define MVM_SHAFT_MAP_TRAVERSAL
  #endif
  #if defined(MVM_SHAFT_MAP_TRAVERSAL)&&defined(MVM_SHAFT_MAP_BUILD)
  // Sunbeam map pass (GpuTraceShaftMap.cs, its own program): the nearest hit transmit() would count as opaque, i.e. from the sun side the
  // sunward-most blocker.
  float firstBlocker(vec3 o,vec3 d,float tmax){
   vec3 inv=1.0/(abs(d)+1e-20)*sign(d+1e-30);float best=tmax;STACK_DECL int sp=0;
   int descriptor=uWorldRoot;if(uDynRoot!=0){stack[sp++]=descriptor;descriptor=uDynRoot;}
   while(true){
    if(descriptor<0){int first=descriptor&0x07ffffff,count=int((uint(descriptor)>>27u)&15u)+1;
     for(int i=first;i<first+count;i++){float cand=best;vec2 b;if(!tri(o,d,uint(i),cand,b))continue;uvec4 t=tris[i];float kind=mats[t.w].info.x;
      if(kind==1.0&&matAlpha(t,b)<mats[t.w].info.y)continue;
      if(kind==4.0||kind>=5.0||kind==2.0)continue;
      best=cand;}
    }else{
     #ifdef MVM_WIDE_BVH
     vec4 tw;ivec4 cw;wideHits(descriptor,o,inv,best,tw,cw);wideSort(tw,cw);
     if(tw.w<1e38)stack[sp++]=cw.w;if(tw.z<1e38)stack[sp++]=cw.z;if(tw.y<1e38)stack[sp++]=cw.y;if(tw.x<1e38){descriptor=cw.x;continue;}
     #else
     Node l=nodes[descriptor*2],r=nodes[descriptor*2+1];float tl,tr;bool hl=box(o,inv,l.a.xyz,l.b.xyz,best,tl),hr=box(o,inv,r.a.xyz,r.b.xyz,best,tr);int li=floatBitsToInt(l.a.w),ri=floatBitsToInt(r.a.w);
     if(hl&&hr){if(tl<tr){stack[sp++]=ri;descriptor=li;}else{stack[sp++]=li;descriptor=ri;}continue;}
     if(hl){descriptor=li;continue;}if(hr){descriptor=ri;continue;}
     #endif
    }
    if(sp==0)break;descriptor=stack[--sp];
   }return best;}
  #endif
  #else
  vec3 transmit(vec3 o,vec3 d,float tmax){
   vec3 inv=1.0/(abs(d)+1e-20)*sign(d+1e-30);vec3 T=vec3(1.0);STACK_DECL int sp=0;stack[sp++]=uWorldRoot;if(uDynRoot!=0)stack[sp++]=uDynRoot;
   while(sp>0){
    int descriptor=stack[--sp];
    if(descriptor<0){int first=descriptor&0x07ffffff,count=int((uint(descriptor)>>27u)&15u)+1;
     for(int i=first;i<first+count;i++){float cand=tmax;vec2 b;if(!tri(o,d,uint(i),cand,b))continue;uvec4 t=tris[i];float kind=mats[t.w].info.x;
      if(kind==1.0&&matAlpha(t,b)<mats[t.w].info.y)continue;
      if(kind==4.0||kind>=5.0)continue;
      if(kind==2.0&&!uGlassShadows)continue;
      if(kind==2.0){Mat m=mats[t.w];vec2 uv=triUv(t,b);if(m.info.w>0.5)uv.y=1.0-uv.y;vec4 tex=textureLod(sampler2D(m.albedo),uv,0.0);float a=tex.a*m.color.a;T*=mix(vec3(1.0),((m.emit.w==4.0||m.emit.w==5.0)?srgbLin0(tex.rgb)*m.color.rgb:srgbLin0(tex.rgb*m.color.rgb)),a);continue;}
      return vec3(0.0);}continue;}
    Node l=nodes[descriptor*2],r=nodes[descriptor*2+1];float tl,tr;bool hl=box(o,inv,l.a.xyz,l.b.xyz,tmax,tl),hr=box(o,inv,r.a.xyz,r.b.xyz,tmax,tr);
    // With glass shadows disabled the result is binary, so the nearer blocker
    // may end traversal earlier without changing its value. Tinted glass keeps
    // the original right-first order, including its float multiplication order.
    #ifdef MVM_NEAR_SHADOW
    if(!uGlassShadows&&hl&&hr){if(tl<tr){stack[sp++]=floatBitsToInt(r.a.w);stack[sp++]=floatBitsToInt(l.a.w);}else{stack[sp++]=floatBitsToInt(l.a.w);stack[sp++]=floatBitsToInt(r.a.w);}}
    else
    #endif
    {if(hl)stack[sp++]=floatBitsToInt(l.a.w);if(hr)stack[sp++]=floatBitsToInt(r.a.w);}
   }return T;}
  #endif
  vec3 srgbLin(vec3 c){return mix(c/12.92,pow((c+0.055)/1.055,vec3(2.4)),vec3(greaterThan(c,vec3(0.04045))));}
  vec3 baked(uvec4 t,vec2 b,vec3 n,out vec3 ambientFloor){
   float w0=1.0-b.x-b.y;vec4 l=verts[t.x*3u+2u]*w0+verts[t.y*3u+2u]*b.x+verts[t.z*3u+2u]*b.y;
   int id=int(verts[t.x*3u+2u].w+0.5);vec4 s0=texelFetch(uLightmapCoef,ivec2(0,id),0),s1=texelFetch(uLightmapCoef,ivec2(1,id),0),a0=texelFetch(uLightmapCoef,ivec2(2,id),0),a1=texelFetch(uLightmapCoef,ivec2(3,id),0);
   vec4 l0=textureLod(uLightmapAtlas,l.xy,0.0),l1=textureLod(uLightmapAtlas,l.xy+vec2(0.0,l.z),0.0);
   // Texels lit from behind this surface (under a covering piece) or without a stored light direction are left out of the
   // four-texel blend, as in the raster shader (lightmapLitTexels).
   if(uLightmapFill){vec2 size=vec2(textureSize(uLightmapAtlas,0));vec2 q=l.xy*size-0.5;vec2 f=fract(q);ivec2 b=ivec2(floor(q)),coefRow=ivec2(0,int(l.z*size.y+0.5));vec3 facing=vec3(-n.y,n.z,n.x);
    vec4 c0=vec4(0.0),c1=vec4(0.0);float kept=0.0;
    for(int i=0;i<4;i++){ivec2 o=ivec2(i&1,i>>1);vec4 e=texelFetch(uLightmapAtlas,b+o+coefRow,0);vec3 d=e.rgb*s1.rgb+a1.rgb;
     if(dot(d,d)>4e-4&&dot(d,facing)>0.0){float w=(o.x==1?f.x:1.0-f.x)*(o.y==1?f.y:1.0-f.y);c0+=texelFetch(uLightmapAtlas,b+o,0)*w;c1+=e*w;kept+=w;}}
    if(kept>1e-3&&kept<0.999){l0=c0/kept;l1=c1/kept;}}
   float logL=(l0.w+l1.w*(1.0/255.0)-0.5/255.0)*s0.w+a0.w;vec3 uvw=l0.rgb*l0.rgb*s0.rgb+a0.rgb;float L=exp2(logL)-0.01858136;
   vec4 directional=l1*s1+a1;vec3 un=vec3(n.x,-n.y,n.z);float dir=max(0.0,dot(directional,vec4(un.y,un.z,un.x,1.0)));vec3 lm=max(L*dir*uvw,vec3(0.0));
   // The SH minimum is light that reaches every normal, not removable direct sunlight (same decode as lightmapDiffuse).
   float minimum=max(0.0,directional.w-length(directional.xyz));ambientFloor=GATE_RELIGHT?min(lm,max(L*minimum*uvw,vec3(0.0))):vec3(0.0);return lm;}
  vec3 baked(uvec4 t,vec2 b,vec3 n){vec3 ambient;return baked(t,b,n,ambient);}
  uniform int uRelightSeam;
  // Same bounds as the raster relightSunVisibility. A binary ray cannot describe the bake's soft shadow edge:
  // removing a full sun there erased the bounce and left a black outline beside the old bright cable/bulb shadow.
  float traceRelightVisibility(float lum,float ambient,float sun,float live,float lmin,float lmax,float reach){
   if(!GATE_RELIGHT||uRelightSeam==0||sun<=1e-5)return live;
   float floorVis=clamp((lum-ambient)/sun,0.0,1.0);
   float above=clamp((lum-lmin)/sun,0.0,1.0);if(uRelightSeam>=4)above=above+(1.0-above)*smoothstep(1.0,1.35,lmin/sun);else if(lmin>=sun)above=1.0;
   float hi=min(floorVis,above),lo=lmax>=sun?clamp((lum-lmax+sun)/sun,0.0,1.0):0.0;if(uRelightSeam>=4)lo*=smoothstep(1.0,1.35,lmax/sun);
   if(uRelightSeam>=2)lo=min(lo,reach);
   float vis=clamp(live,min(lo,hi),max(lo,hi));
   if(uRelightSeam>=3&&lmax>sun){float floorLight=min(lum,0.9*(lmax-sun));vis=min(vis,max(lum-floorLight,0.0)/sun);}
   return vis;
  }
  // The same share and colour as the raster relightRemainder; sun = the recorded sun on this surface, facing = its cosine.
  vec3 traceBakedRemainder(vec3 lm,vec3 ambientFloor,vec3 sun,float facing,float visibility){
   const vec3 Y=vec3(0.2126,0.7152,0.0722);float lum=dot(lm,Y),sunLuminance=dot(sun,Y);float floorShare=0.0;
   if(GATE_RELIGHT&&uRelightSeam>=3)floorShare=0.3;if(GATE_RELIGHT&&uRelightSeam>=4&&lum>1e-5&&facing>1e-4)floorShare=max(floorShare,min(1.0,0.35*sunLuminance/(facing*lum)));
   float keep=lum>1e-5?clamp((lum-sunLuminance*visibility)/lum,floorShare,1.0):0.0;vec3 rest=lm*keep;
   if(GATE_RELIGHT&&uRelightSeam>=4&&keep<1.0&&lum>1e-5&&sunLuminance>1e-6){vec3 shade=max(lm-sun*(lum*(1.0-keep)/sunLuminance),rest*0.5);rest=shade*(lum*keep/max(dot(shade,Y),1e-6));}
   return GATE_RELIGHT&&uRelightSeam>0?max(rest,ambientFloor):rest;
  }
  float traceLightmapLum(vec2 uv,float halfHeight,vec3 n,vec4 s0,vec4 s1,vec4 a0,vec4 a1){
   vec4 l0=textureLod(uLightmapAtlas,uv,0.0),l1=textureLod(uLightmapAtlas,uv+vec2(0.0,halfHeight),0.0);
   float L=exp2((l0.w+l1.w*(1.0/255.0)-0.5/255.0)*s0.w+a0.w)-0.01858136;vec3 un=vec3(n.x,-n.y,n.z);
   float dir=max(0.0,dot(l1*s1+a1,vec4(un.y,un.z,un.x,1.0)));return dot(max(L*dir*(l0.rgb*l0.rgb*s0.rgb+a0.rgb),vec3(0.0)),vec3(0.2126,0.7152,0.0722));
  }
  float traceRelightSunVisibility(uvec4 t,vec2 b,vec3 n,vec3 ng,vec3 po,vec3 ray,float lum,float ambient,float sun,float live){
   if(!GATE_RELIGHT||uRelightSeam==0||sun<=1e-5)return live;
   vec4 l0=verts[t.x*3u+2u],l1=verts[t.y*3u+2u],l2=verts[t.z*3u+2u];vec3 l=(l0*(1.0-b.x-b.y)+l1*b.x+l2*b.y).xyz;
   int id=int(l0.w+0.5);vec4 s0=texelFetch(uLightmapCoef,ivec2(0,id),0),s1=texelFetch(uLightmapCoef,ivec2(1,id),0),a0=texelFetch(uLightmapCoef,ivec2(2,id),0),a1=texelFetch(uLightmapCoef,ivec2(3,id),0);
   // Trace lightmaps are always sampled at LOD zero. Keep the neighbourhood in those same texels, independent of the
   // camera footprint; this also avoids a screen-space differential approximation on secondary rays.
   vec2 texel=1.0/vec2(textureSize(uLightmapAtlas,0));
   const vec2 dirs[8]=vec2[8](vec2(1,0),vec2(-1,0),vec2(0,1),vec2(0,-1),vec2(0.7071,0.7071),vec2(-0.7071,0.7071),vec2(0.7071,-0.7071),vec2(-0.7071,-0.7071));
   // Cardinal taps catch narrow contacts; diagonal taps cover the wider penumbra without decoding both rings at every sample.
   float lmin=lum,lmax=lum;for(int i=0;i<8;i++){float v=traceLightmapLum(l.xy+dirs[i]*(i<4?2.0:5.0)*texel,l.z,n,s0,s1,a0,a1);lmin=min(lmin,v);lmax=max(lmax,v);}
   float lo=lmax>=sun?clamp((lum-lmax+sun)/sun,0.0,1.0):0.0;float reach=live;
   // Bright bounce in an interior is not proof of a sunlit neighbour. Only lift a shadow bound if a nearby ray confirms sunlight.
   if(uRelightSeam>=2&&lo>live){vec2 uv1=l1.xy-l0.xy,uv2=l2.xy-l0.xy;float det=uv1.x*uv2.y-uv1.y*uv2.x;vec3 ls=-normalize(uNativeSunDir);
    if(abs(det)>1e-12&&dot(n,ls)>0.0&&dot(ng,ls)>0.0){vec3 e1=verts[t.y*3u].xyz-verts[t.x*3u].xyz,e2=verts[t.z*3u].xyz-verts[t.x*3u].xyz;vec3 du=(e1*uv2.y-e2*uv1.y)/det,dv=(e2*uv1.x-e1*uv2.x)/det;
     for(int i=0;i<8;i++){vec2 offset=dirs[i]*5.0*texel;vec3 vis=transmit(po+du*offset.x+dv*offset.y,ls,1e30);reach=max(reach,max(vis.r,max(vis.g,vis.b))>0.0?1.0:0.0);if(reach>=lo)break;}}}
   return traceRelightVisibility(lum,ambient,sun,live,lmin,lmax,reach);
  }
  vec3 skyCube(vec3 d){return uRealmLighting?uSkyLinear:textureLod(uSkyCube,vec3(d.x,-d.y,d.z),0.0).rgb*uSkyLinear;}
  vec3 atmSkyReflect(vec3 o,vec3 d,vec3 cube);
  vec3 sky(vec3 d){vec3 c=skyCube(d);return GATE_ATMSKY&&!uRealmLighting?atmSkyReflect(uEye,d,c):c;}
  vec3 fog(vec3 c,vec3 p){
   if(!uFog)return c;vec3 ray=p-uEye;float len=max(length(ray),1e-3);float originTerms=uFogCollapsed;float rayZ=ray.z;float rayLen=len;
   if(uFogStart>0.0){float t=uFogStart/len;float exZ=t*ray.z;rayLen=max((1.0-t)*len,0.0);rayZ=ray.z-exZ;originTerms=uFogDensity*exp2(-max(-127.0,uFogFalloff*(uEye.z+exZ-uFogHeight)));}
   float falloff=max(-127.0,uFogFalloff*rayZ);float li=abs(falloff)>0.01?(1.0-exp2(-falloff))/falloff:0.69314718-0.24022651*falloff;float integral=originTerms*li;
   float factor=max(clamp(exp2(-integral*rayLen),0.0,1.0),uFogMinOpacity);vec3 dirIn=uFogDirLinear*pow(clamp(dot(ray/len,-normalize(uSunDir)),0.0,1.0),4.0)*(1.0-clamp(exp2(-integral*max(rayLen-10000.0,0.0)),0.0,1.0));
   return c*factor+uFogColorLinear*(1.0-factor)+dirIn;}
  // Sunlit dust: up to two motes per uDustCell cube at hashed positions that sway slowly with uDustTime. A mote smaller than the
  // pixel footprint is widened to it with its energy kept, so specks stay visible and anti-aliased at any resolution.
  uniform vec3 uDustFlow;uniform float uDustRate;
  vec3 dustMotes(vec3 worldO,vec3 d,float tmax){vec3 o=worldO-uDustFlow;
   vec3 total=vec3(0.0);float range=min(tmax,uDustRange);if(range<=1.0)return total;vec3 Ls=-normalize(uSunDir);float cth=dot(d,Ls);float phase=0.12+2.6*pow(max(cth,0.0),8.0);
   vec3 cell=floor(o/uDustCell);vec3 stepDir=sign(d);vec3 inv=1.0/max(abs(d),vec3(1e-6));vec3 next=((cell+max(stepDir,0.0))*uDustCell-o)/d;next=mix(next,vec3(1e30),lessThan(abs(d),vec3(1e-6)));vec3 delta=uDustCell*inv;float tc=0.0;
   float pix=2.0*uTanH/float(uSize.x);
   for(int i=0;i<160&&tc<range;i++){
    uvec3 c=uvec3(ivec3(cell)+ivec3(1<<20));uint h=pcg(c.x*73856093u^pcg(c.y*19349663u^pcg(c.z*83492791u)));
    for(int k=0;k<2;k++){
     uint hk=pcg(h+uint(k)*2654435761u);float present=float(hk&65535u)/65535.0;if(present>uDust*0.12-float(k))continue;
     uint a=pcg(hk),b=pcg(a),e=pcg(b);vec3 r=vec3(float(a&65535u),float(b&65535u),float(e&65535u))/65535.0;
     vec3 sway=vec3(sin(uDustTime*uDustRate*0.31+r.x*40.0),sin(uDustTime*uDustRate*0.23+r.y*40.0),sin(uDustTime*uDustRate*0.17+r.z*40.0))*0.12*uDustCell;
     vec3 m=(cell+0.1+0.8*r)*uDustCell+sway;vec3 oc=m-o;float tm=dot(oc,d);if(tm<=5.0||tm>range)continue;
     float radius=uDustRadius*(0.5+float((a>>16)&255u)/255.0);float wide=max(radius,0.6*tm*pix);float d2=dot(oc,oc)-tm*tm;if(d2>wide*wide)continue;
     vec3 vis=transmit(m+uDustFlow,Ls,1e30)*(GATE_CLOUD?atmCloudShadow(m+uDustFlow):1.0);float lit=max(vis.r,max(vis.g,vis.b));if(lit<=0.0)continue;
     float soft=1.0-d2/(wide*wide);float glint=0.1+0.9*r.x*r.x*r.x;total+=uSunRadiance*vis*phase*glint*uDustGain*8.0*(radius*radius)/(wide*wide)*soft*soft;
    }
    if(next.x<next.y&&next.x<next.z){tc=next.x;next.x+=delta.x;cell.x+=stepDir.x;}else if(next.y<next.z){tc=next.y;next.y+=delta.y;cell.y+=stepDir.y;}else{tc=next.z;next.z+=delta.z;cell.z+=stepDir.z;}
   }
   return total;
  }
  ATMOSPHERE_TRACE
  void basis(vec3 n,out vec3 t,out vec3 b){vec3 a=abs(n.z)<0.999?vec3(0,0,1):vec3(1,0,0);t=normalize(cross(a,n));b=cross(n,t);}
  #ifdef MVM_SHAFT_MAP_TRAVERSAL
  // Sunbeam visibility from the map (GpuTraceShaftMap.cs): stored = -(sunward distance of the blocker from the eye plane). Every scattering
  // point lies inside the outer grid. The jitter hashes the current random state without advancing it, so the sample's sequence is unchanged.
  layout(r32f,binding=2) uniform image2D uShaftMap;uniform int uShaftMapN;uniform vec4 uShaftMapR;uniform float uShaftMapStart;
  vec3 shaftSun(vec3 x,vec3 Ls){
   vec3 tb,bb;basis(Ls,tb,bb);vec3 r=x-uEye;vec2 q=vec2(dot(r,tb),dot(r,bb));float a=max(abs(q.x),abs(q.y));
   int c=a<uShaftMapR.x*0.999?0:a<uShaftMapR.y*0.999?1:a<uShaftMapR.z*0.999?2:3;
   uint h=pcg(seed^0x68e31da4u);vec2 j=vec2(float(h&65535u),float(h>>16u))/65536.0-0.5;
   ivec2 t=clamp(ivec2(floor((q/uShaftMapR[c]*0.5+0.5)*float(uShaftMapN)+j)),ivec2(0),ivec2(uShaftMapN-1));
   return -imageLoad(uShaftMap,ivec2(t.x,t.y+c*uShaftMapN)).r>dot(r,Ls)+0.01?vec3(0.0):vec3(1.0);}
  #else
  vec3 shaftSun(vec3 x,vec3 Ls){return transmit(x,Ls,1e30);}
  #endif
  vec3 cosineDir(vec3 n){float r1=rnd(),r2=rnd();float phi=6.2831853*r1;float s=sqrt(r2);vec3 t,b;basis(n,t,b);return normalize(t*cos(phi)*s+b*sin(phi)*s+n*sqrt(1.0-r2));}
  // Heitz 2018, exact visible GGX normals. The view-conditioned PDF must also
  // replace the NDF PDF below; the BRDF and recovered material values stay fixed.
  vec3 ggxVisibleHalf(vec3 n,vec3 V,float a,float r1,float r2){
   vec3 t,b;basis(n,t,b);vec3 v=vec3(dot(V,t),dot(V,b),max(dot(V,n),1e-4));vec3 vh=normalize(vec3(a*v.xy,v.z));
   float lensq=dot(vh.xy,vh.xy);vec3 t1=lensq>0.0?vec3(-vh.y,vh.x,0.0)/sqrt(lensq):vec3(1.0,0.0,0.0);vec3 t2=cross(vh,t1);
   float r=sqrt(r1),phi=6.2831853*r2;float x=r*cos(phi),y=r*sin(phi),s=0.5*(1.0+vh.z);y=(1.0-s)*sqrt(max(0.0,1.0-x*x))+s*y;
   vec3 nh=x*t1+y*t2+sqrt(max(0.0,1.0-x*x-y*y))*vh;vec3 h=normalize(vec3(a*nh.xy,max(0.0,nh.z)));return normalize(t*h.x+b*h.y+n*h.z);
  }
  vec3 ggxHalf(vec3 n,vec3 V,float a){float r1=rnd(),r2=rnd();
   #ifdef MVM_VISIBLE_GGX
   // A normal map can turn the shading normal behind V; retain the original
   // NDF estimator there rather than sampling an invalid visible hemisphere.
   if(dot(n,V)>1e-4)return ggxVisibleHalf(n,V,a,r1,r2);
   #endif
   float phi=6.2831853*r1;float ct=sqrt((1.0-r2)/(1.0+(a*a-1.0)*r2));float st=sqrt(max(0.0,1.0-ct*ct));vec3 t,b;basis(n,t,b);return normalize(t*cos(phi)*st+b*sin(phi)*st+n*ct);
  }
  float D(float ndh,float a){float a2=a*a;float d=ndh*ndh*(a2-1.0)+1.0;return a2/(3.14159265*d*d);}
  float ggxDirectionPdf(float ndh,float vdh,float ndv,float a){
   #ifdef MVM_VISIBLE_GGX
   if(ndv>1e-4){float smith=2.0*ndv/(ndv+sqrt(a*a+(1.0-a*a)*ndv*ndv));return D(ndh,a)*smith/(4.0*ndv);}
   #endif
   return D(ndh,a)*ndh/(4.0*vdh);
  }
  float G1(float x,float k){return x/(x*(1.0-k)+k);}
  vec3 brdf(vec3 base,float m,float r,vec3 n,vec3 V,vec3 L){
   float ndl=dot(n,L),ndv=max(dot(n,V),1e-4);if(ndl<=0.0)return vec3(0.0);vec3 H=normalize(V+L);float ndh=max(dot(n,H),0.0),vdh=max(dot(V,H),0.0);float a=r*r;
   vec3 F0=mix(vec3(0.04),base,m);vec3 F=F0+(1.0-F0)*pow(1.0-vdh,5.0);float k=a/2.0;
   return base*(1.0-m)/3.14159265+D(ndh,a)*G1(ndv,k)*G1(ndl,k)*F/max(4.0*ndv*ndl,1e-4);}
  void main(){
   #if defined(MVM_SHAFT_MAP_TRAVERSAL)&&defined(MVM_SHAFT_MAP_BUILD)
   {ivec2 q=ivec2(gl_GlobalInvocationID.xy)+ivec2(0,uRowOffset);if(q.x>=uShaftMapN||q.y>=4*uShaftMapN)return;int c=q.y/uShaftMapN;vec3 Ls=-normalize(uSunDir);vec3 tb,bb;basis(Ls,tb,bb);
    vec2 g=(vec2(q.x,q.y-c*uShaftMapN)+0.5)/float(uShaftMapN)*2.0-1.0;vec3 o=uEye+(tb*g.x+bb*g.y)*uShaftMapR[c]+Ls*uShaftMapStart;
    imageStore(uShaftMap,q,vec4(firstBlocker(o,-Ls,1e30)-uShaftMapStart));return;}
   #endif
   ivec2 px=ivec2(gl_GlobalInvocationID.xy)+ivec2(0,uRowOffset);if(px.x>=uSize.x||px.y>=uRowEnd)return;
   #ifdef MVM_ADAPTIVE
   vec4 varianceState=imageLoad(uVariance,px);if(varianceState.a<0.0)return;float pixelSamples=imageLoad(uSampleCounts,px).r;float transportEvents=floor(varianceState.a/8.0);bool transportRequired=mod(floor(varianceState.a/4.0),2.0)>0.0;float quietStreak=mod(varianceState.a,4.0);bool transportObserved=false;
   #endif
   seed=pcg(uint(px.x)*9781u^pcg(uint(px.y)*6271u^pcg(uSample*26699u+1u)));
   #ifdef MVM_SEED_SALT
   seed=pcg(seed^MVM_SEED_SALT);
   #endif
   #ifdef MVM_LOW_NOISE
   qmcPixel=pcg(uint(px.x)*9781u^pcg(uint(px.y)*6271u+977u));
   #endif
   QMC(0u);vec2 s=(vec2(px)+vec2(rnd(),rnd()))/vec2(uSize)*2.0-1.0;vec3 d=normalize(uForward+uRight*s.x*uTanH-uUp*s.y*uTanV);vec3 o=uEye;
   QMC(1u);if(uLensRadius>0.0){float r=uLensRadius*sqrt(rnd());float a=6.2831853*rnd();vec3 lens=uRight*(r*cos(a))+uUp*(r*sin(a));vec3 target=uEye+d*(uFocus/dot(d,uForward));o=uEye+lens;d=normalize(target-o);}
   #ifdef MVM_PASS_AOVS
   int pg=-1;vec3 pn=vec3(0.0),fxV=vec3(0.0),fxP=vec3(0.0);float pz=0.0;
   #endif
   vec3 radiance=vec3(0.0),through=vec3(1.0),primaryAdditive=vec3(0.0),atmBg=vec3(0.0);bool background=false,whiteWorldHit=false,whiteWorldSky=false;vec3 whiteWorldBase=vec3(0.0);float whiteWorldReflection=0.0,whiteBlood=0.0,whiteWave=0.0;bool reflectWhite=false;float coatThrough=1.0;vec3 firstHit=vec3(0.0);bool hitSet=false;int glassPasses=0;vec3 aovAlbedo=vec3(0.0),aovNormal=vec3(0.0);float aovDepth=0.0;bool aovSet=false;
   #ifdef MVM_PAINT
   vec4 whitePaint=vec4(0.0);float whitePaintKeep=0.0;
   #endif
   for(int bounce=0;bounce<=uMaxBounces;bounce++){
    float t;uint ti;vec2 bc;
    #ifdef MVM_LOW_NOISE
    qmcLeft=0;
    #endif
    bool hitAny=false;
    if(uPlayersOver&&bounce==0&&glassPasses==0&&uDynRoot!=0){gPlayersOnly=true;hitAny=trace(o,d,1e30,t,ti,bc);gPlayersOnly=false;}
    if(!hitAny)hitAny=trace(o,d,1e30,t,ti,bc);
    if(GATE_DUST&&bounce==0&&glassPasses==0)primaryAdditive+=dustMotes(o,d,hitAny?t:1e30);
    if(GATE_WEATHER&&bounce==0&&glassPasses==0){vec3 weather=atmRainStreaks(o,d,hitAny?t:1e30)+atmSplashes(o,d,hitAny?t:1e30);primaryAdditive+=weather;
     #ifdef MVM_PASS_AOVS
     fxV+=weather;
     #endif
    }
    if(GATE_SHAFT&&!hitAny&&bounce==0&&glassPasses==0){
     // sky pixels scatter too, so beams continue past the horizon instead of stopping at the last surface
     float seg=uShaftMax;QMC_AT(2u)float ts=rnd()*seg;vec3 x=o+d*ts;vec3 Ls=-normalize(uSunDir);float cth=dot(d,Ls);float g=uShaftG;
     float phase=(1.0-g*g)/(12.5663706*pow(1.0+g*g-2.0*g*cth,1.5));primaryAdditive+=uShaftGain*uShaft*seg*exp(-uShaft*ts)*phase*uSunRadiance*shaftSun(x,Ls)*(GATE_CLOUD?atmCloudShadow(x):1.0);}
    if(!hitAny){if(bounce==0){
     #ifdef MVM_SKY_DOME
     // The map's sky dome as this camera sees it (DrawSkyDomeBackground, pixel centre): an emitting surface behind the fog like any hit.
     vec4 dome=texelFetch(uSkyDomeBg,ivec2(px.x,uSize.y-1-px.y),0);if(!GATE_ATMSKY&&dome.a>0.0){radiance+=through*dome.rgb;whiteWorldSky=GATE_WHITE;if(!hitSet){firstHit=o+d*dome.a;hitSet=true;}if(!aovSet){aovSet=true;aovAlbedo=max(dome.rgb,vec3(0.02));aovNormal=-d;aovDepth=dome.a;}break;}
     #endif
     background=true;if(GATE_ATMSKY){atmBg=atmSky(o,d);if(GATE_WHITE)atmBg=mix(atmBg,vec3(1.0),uWhiteWorldAmount);}}else if(bounce==1&&uWhiteReflectFix&&whiteWorldReflection>0.0){reflectWhite=false;radiance+=through*mix(sky(d),vec3(1.0),uWhiteWorldAmount);}else radiance+=through*sky(d)*(bounce==1?1.0:uSkyIndirect);break;}
    uvec4 tr=tris[ti];Mat m=mats[tr.w];vec3 p=o+d*t;
    if(GATE_SHAFT&&bounce==0&&glassPasses==0){
     // One scattering distance per pass along the visible segment; sun visibility includes glass tints.
     float seg=min(t,uShaftMax);QMC_AT(2u)float ts=rnd()*seg;vec3 x=o+d*ts;vec3 Ls=-normalize(uSunDir);float cth=dot(d,Ls);float g=uShaftG;
     float phase=(1.0-g*g)/(12.5663706*pow(1.0+g*g-2.0*g*cth,1.5));
     radiance+=through*uShaftGain*uShaft*seg*exp(-uShaft*ts)*phase*uSunRadiance*shaftSun(x,Ls)*(GATE_CLOUD?atmCloudShadow(x):1.0);through*=exp(-uShaft*seg);if(uShaftOnly)break;}
    vec3 p0=verts[tr.x*3u].xyz,p1=verts[tr.y*3u].xyz,p2=verts[tr.z*3u].xyz;vec3 ng=normalize(cross(p1-p0,p2-p0));
    float w0=1.0-bc.x-bc.y;vec3 ns=normalize(verts[tr.x*3u+1u].xyz*w0+verts[tr.y*3u+1u].xyz*bc.x+verts[tr.z*3u+1u].xyz*bc.y);
    if(dot(ng,d)>0.0)ng=-ng;if(dot(ns,ng)<0.0)ns=-ns;
    // Reyna Dismiss translation (GpuNativeFx.cs): emissive = base x inverted fresnel + highlight x fresnel^power, scaled by the native
    // distance brightness; the scene behind is scaled by (1 - opacity), opacity = multiply x fresnel^power. The thin edge term and the
    // scrolling detail normal are raster-only.
    // Native smoke (kind 9, GpuNativeSmoke.cs): shells emit their look and end the path; translucent layers add emission and pass (1 - opacity).
    if(GATE_SMOKE&&m.info.x==9.0){vec4 s=smokeAt(tr,bc,o,d,t);vec3 add=through*max(s.rgb,vec3(0.0))*uEmissiveScale;if(m.color.r>0.5){if(!hitSet){firstHit=p;hitSet=true;}PASS_HIT(ns)radiance+=add;break;}
     if(bounce==0)primaryAdditive+=add;else radiance+=add;PASS_FX(add)through*=1.0-clamp(s.a,0.0,1.0);o=p+d*0.02;bounce--;glassPasses++;if(glassPasses>=64)break;continue;}
    if(GATE_FX78&&m.info.x==7.0){float f=1.0-clamp(abs(dot(d,ns)),0.0,1.0);float a=clamp(m.color.a*pow(f,m.emit.w),0.0,1.0);float br=mix(uFxBright.z,uFxBright.w,clamp((length(p-uEye)-uFxBright.x)/max(uFxBright.y-uFxBright.x,1.0),0.0,1.0));
     vec3 add=through*(m.color.rgb*(1.0-f)+m.emit.rgb*pow(f,m.info.y))*br*uEmissiveScale;if(bounce==0)primaryAdditive+=add;else radiance+=add;PASS_FX(add)through*=1.0-a;o=p+d*0.02;bounce--;glassPasses++;if(glassPasses>=64)break;continue;}
    vec2 uv=triUv(tr,bc);if(m.info.w>0.5)uv.y=1.0-uv.y;
    // Iso teleport dissolve (GpuNativeFx.SetIsoDissolve translation): opacity = saturate(mask x HexaFade) chooses pass-through by coverage,
    // the edge glow past the dissolve front is added; covered hits shade as the opaque body below.
    if(GATE_FX78&&m.info.x==8.0){float v=textureLod(sampler2D(m.emask),uv*m.info.y,0.0).r*m.color.a;float a=clamp(v,0.0,1.0);float edge=v>0.0?clamp(1.0-(v-1.0)*(-m.emit.w),0.0,1.0):0.0;vec3 add=through*m.emit.rgb*edge*a*uEmissiveScale;if(bounce==0)primaryAdditive+=add;else radiance+=add;PASS_FX(add)
     if(rnd()>=a){o=p+d*0.02;bounce--;glassPasses++;if(glassPasses>=64)break;continue;}}
    vec4 tex=(m.info.x>=5.0&&m.info.x<7.5)?nativeParticleTex(tr,bc):textureLod(sampler2D(m.albedo),uv,0.0);vec3 base=(m.info.x>=5.0&&m.info.x<7.5)?tex.rgb*m.emit.rgb:uDebugGrey&&bounce==0?vec3(0.214):(m.emit.w==4.0||m.emit.w==5.0)?srgbLin(tex.rgb)*m.color.rgb:srgbLin(tex.rgb*m.color.rgb);
    if(m.info.x==6.0){vec3 add=through*base*clamp(tex.a*m.color.a,0.0,1.0)*uEmissiveScale;if(bounce==0)primaryAdditive+=max(vec3(0.0),fog(add,p)-fog(vec3(0.0),p));else radiance+=add;PASS_FX(max(vec3(0.0),fog(add,p)-fog(vec3(0.0),p)))o=p+d*0.02;bounce--;glassPasses++;if(glassPasses>=64)break;continue;}
    if(!hitSet){firstHit=p;hitSet=true;}
    // Camera-visible world surfaces, and the map seen in the white-world floor coat (MVM_WHITE_REFLECT_TRACE_FIX_OFF=1: camera hits only).
    // Bounced illumination on actors stays as recorded.
    bool whiteHere=GATE_WHITE&&matGroup[tr.w]==0u&&(bounce==0||bounce==1&&uWhiteReflectFix&&whiteWorldReflection>0.0);
    if(bounce==1&&uWhiteReflectFix&&whiteWorldReflection>0.0)reflectWhite=whiteHere;
    if(whiteHere){base=mix(base,vec3(1.0),uWhiteWorldAmount);if(bounce==0){whiteWorldHit=true;whiteBlood=0.0;}}
    if(uTurfCount>0&&tr.w<uint(uTurfWorldMaterials)&&!(m.info.x>=5.0&&m.info.x<7.5)){vec4 t=turf(p,ng);base=mix(base,t.rgb,t.w);}
    if(uBloodCount>0&&tr.w<uint(uTurfWorldMaterials)&&!(m.info.x>=5.0&&m.info.x<7.5)){float b=blood(p,ng);base=mix(base,uBloodBase,b);if(whiteHere&&bounce==0&&uBloodWhiteWorld)whiteBlood=b;}
    #ifdef MVM_PAINT
    // Spray paint on map surfaces (GpuSprayPaint.cs): the linear paint colour replaces the albedo; a camera hit on the white map keeps it for the white target.
    if(whiteHere&&bounce==0)whitePaint=vec4(0.0);
    if(tr.w<uint(uTurfWorldMaterials)&&!(m.info.x>=5.0&&m.info.x<7.5)){float pk;vec4 pc=paintAt(p,ng,bounce==0?t*uPaintPixel:4.0,pk);if(pc.a>0.0){vec3 pl=srgbLin(pc.rgb);base=mix(base,pl,pc.a);if(whiteHere&&bounce==0){whitePaint=vec4(pl,pc.a);whitePaintKeep=pk;}}}
    #endif
    if(GATE_WAVE&&bounce==0&&!(m.info.x>=5.0&&m.info.x<7.5)){vec2 cw=colourWave(p);whiteWave=cw.x;base=mix(base,vec3(dot(base,vec3(0.2126,0.7152,0.0722))),cw.x);radiance+=through*uWaveGlowColor*cw.y*0.6;}
    if(m.info.x==4.0||m.info.x==5.0){PASS_HIT(ns)radiance+=through*base*uEmissiveScale;break;}
    // Recovered emissive parameters: 1 alpha mask x Emissive Mult, 2 unlit x HDR DiffuseColor, 3 constant colour.
    vec3 emission=m.emit.w==2.0?srgbLin(tex.rgb)*m.emit.rgb:m.emit.w==1.0?base*textureLod(sampler2D(m.emask),uv,0.0).r*m.emit.rgb:(m.emit.w==3.0||m.emit.w==4.0)?m.emit.rgb:m.emit.w==5.0?srgbLin(textureLod(sampler2D(m.emask),uv,0.0).rgb)*m.emit.rgb:vec3(0.0);
    // A skin's masked glow keeps its colour, as in the viewport; the sides field marks it (see TraceSides).
    if(abs(m.info.z-0.5)>1.0){float most=max(emission.r,max(emission.g,emission.b));if(most>4.0)emission*=4.0/most;}
    if(whiteHere&&m.emit.w==2.0)emission=mix(emission,vec3(1.0),uWhiteWorldAmount);
    if(m.info.x==2.0&&(m.emit.w==4.0||m.emit.w==5.0))emission*=clamp(tex.a*m.color.a,0.0,1.0);
    radiance+=through*emission*uEmissiveScale;
    if(m.emit.w==2.0){PASS_HIT(ns)break;}
    if(m.info.x==3.0){PASS_HIT(ns)radiance+=through*base*uEmissiveScale;break;}
    // Translucent (as the game blends them): a lit surface with probability = opacity, otherwise light passes through
    // (with a small Fresnel reflection). Shadow rays use the opacity-weighted tint in transmit().
    if(m.info.x==2.0&&glassPasses<8&&rnd()>=tex.a*m.color.a){if(bounce==0||whiteWorldReflection<=0.0)whiteWorldHit=false;
     glassPasses++;float c=abs(dot(d,ns));float F=0.04+0.96*pow(1.0-c,5.0);vec3 side=dot(d,ng)<0.0?ng:-ng;
     if(rnd()<F){d=reflect(d,ns);o=p+side*0.2;}else o=p-side*0.2;
     bounce--;continue;}
    vec3 n=ns;
    if(m.normal!=uvec2(0)){
     vec2 u0=vec2(verts[tr.x*3u].w,verts[tr.x*3u+1u].w),u1=vec2(verts[tr.y*3u].w,verts[tr.y*3u+1u].w),u2=vec2(verts[tr.z*3u].w,verts[tr.z*3u+1u].w);
     vec3 e1=p1-p0,e2=p2-p0;vec2 d1=u1-u0,d2=u2-u0;if(m.info.w>0.5){d1.y=-d1.y;d2.y=-d2.y;}float det=d1.x*d2.y-d1.y*d2.x;
     if(abs(det)>1e-10){vec3 tg=(e1*d2.y-e2*d1.y)/det,bt=(e2*d1.x-e1*d2.x)/det;tg-=n*dot(n,tg);bt-=n*dot(n,bt);if(length(tg)>1e-6&&length(bt)>1e-6){tg=normalize(tg);bt=normalize(bt-tg*dot(tg,bt));vec3 mp=textureLod(sampler2D(m.normal),uv,0.0).rgb*2.0-1.0;if(mp.z<-0.99)mp.z=sqrt(max(0.0,1.0-dot(mp.xy,mp.xy)));vec3 nn=normalize(tg*mp.x+bt*mp.y+n*mp.z);if(dot(nn,ng)>0.0)n=nn;}}
    }
    float metal=0.0,rough=0.7,ao=1.0;if(m.mra!=uvec2(0)){vec3 mra=textureLod(sampler2D(m.mra),uv,0.0).rgb;metal=mra.r;rough=clamp(mra.g,0.04,1.0);ao=mra.b;}
    vec2 atmWater=vec2(0.0);bool atmWorld=GATE_WET&&int(ti)<uAtmWorldTris;if(atmWorld&&bounce<=2)atmWater=atmWetSurface(p,ng,metal,base,rough,n);
    if(GATE_POV&&int(tr.w)>=uAtmPovMatFirst&&int(tr.w)<=uAtmPovMatLast&&bounce<=2)atmWater=vec2(atmPovWetSurface(metal,base,rough),0.0);
    if(GATE_WET&&atmWorld&&bounce==0&&uAtmFlash.w>0.0)radiance+=through*base*(1.0-metal)*vec3(0.74,0.82,1.0)*uAtmFlash.w*0.45*atmOpenSky(p,ng)*(0.35+0.65*max(dot(n,uAtmFlash.xyz),0.0));
    if(uBakedOnly&&bounce==0){if(verts[tr.x*3u+2u].w>-0.5)radiance=base*(1.0-metal)*baked(tr,bc,n)*ao;else radiance=vec3(1.0,0.0,1.0);break;}
    bool lmHit=verts[tr.x*3u+2u].w>-0.5;
    if(!uHybrid&&uGather&&bounce>0&&lmHit){radiance+=through*base*(1.0-metal)*baked(tr,bc,n)*ao;break;}
    if(!aovSet){aovSet=true;aovAlbedo=max(base,vec3(0.02));aovNormal=n;aovDepth=length(p-uEye);}
    PASS_HIT(n)
    vec3 V=-d;vec3 po=p+ng*0.5;
    for(int oi=0;oi<OBJECT_LIGHTS;oi++){
     vec3 L,energy;float dist;vec2 q=vec2(rnd(),rnd());objectSample(oi,p,q,L,dist,energy);
     if(dot(n,L)>0.0&&dot(ng,L)>0.0&&max(energy.r,max(energy.g,energy.b))>0.0){vec3 vis=uObjF[oi].w>.5?transmit(po,L,max(dist-1.0,0.0)):vec3(1.0);radiance+=through*brdf(base,metal,rough,n,V,L)*dot(n,L)*energy*vis;}
    }
    // Sun: cone sample around the recovered direction.
    vec3 sunVis=vec3(0.0);
    QMC_AT(3u){vec3 L0=-normalize(uSunDir);vec3 tb,bb;basis(L0,tb,bb);float ct=1.0-rnd()*(1.0-uSunCos);float st=sqrt(1.0-ct*ct);float ph=6.2831853*rnd();vec3 L=normalize(tb*cos(ph)*st+bb*sin(ph)*st+L0*ct);
     if(dot(n,L)>0.0&&dot(ng,L)>0.0){sunVis=transmit(po,L,1e30);radiance+=through*brdf(base,metal,rough,n,V,L)*dot(n,L)*uSunRadiance*sunVis*(GATE_CLOUD?atmCloudShadow(po):1.0)*(bounce==0?1.0:uSunIndirect);}}
    // One lamp per bounce from this cell's list (uniform pick, weight = list size).
    if(uLamps&&(!(uHybrid&&lmHit)||GATE_NIGHTLAMPS)){
     ivec3 gc=ivec3(floor((p-uGridMin)/uCell));
     if(all(greaterThanEqual(gc,ivec3(0)))&&all(lessThan(gc,uGridDim))){
      uvec2 cell=cells[(gc.z*uGridDim.y+gc.y)*uGridDim.x+gc.x];
      if(cell.y>0u){
       Lamp l=lamps[lampIndex[cell.x+min(uint(rnd()*float(cell.y)),cell.y-1u)]];float type=l.a.x;vec3 lp=l.a.yzw,fw=l.b.xyz,rt=vec3(l.b.w,l.c.xy),up=vec3(l.c.zw,l.d.x);
       float bright=l.d.y;vec3 col=vec3(l.d.zw,l.e.x);float R=l.e.y,srcR=l.e.z,w=l.e.w,h=l.f.x,ci=l.f.y,co=l.f.z,invSq=l.f.w,fexp=l.g.x,indirect=l.g.y,shadows=l.g.z;
       if(type==2.0)lp+=rt*(rnd()-0.5)*w+up*(rnd()-0.5)*h;else if(srcR>0.0){vec3 q=normalize(vec3(rnd(),rnd(),rnd())*2.0-1.0+1e-4)*srcR*pow(rnd(),1.0/3.0);lp+=q;}
       vec3 dv=lp-p;float d2=dot(dv,dv);float dist=sqrt(d2);vec3 Ld=dv/max(dist,1e-3);
       if(d2<R*R&&dot(n,Ld)>0.0&&dot(ng,Ld)>0.0){
        float att;if(invSq>0.5){float r2=d2/(R*R);float win=clamp(1.0-r2*r2,0.0,1.0);att=win*win/(d2+1.0);}else att=pow(1.0-clamp(d2/(R*R),0.0,1.0),fexp);
        if(type==1.0){float k=clamp((dot(-Ld,fw)-co)/max(ci-co,1e-4),0.0,1.0);att*=k*k;}
        if(type==2.0)att*=max(dot(-Ld,fw),0.0);
        if(att>0.0){vec3 vis=shadows>0.5?transmit(po,Ld,max(dist-2.0,0.0)):vec3(1.0);radiance+=through*brdf(base,metal,rough,n,V,Ld)*dot(n,Ld)*col*bright*att*vis*float(cell.y)*(bounce==0?1.0:indirect)*(uHybrid&&lmHit?uAtmNight:1.0);}
       }
      }
     }
    }
    // White-world floor coat: trace the same scene BVH, including animated actors. Keep the
    // reflected radiance separate so the white-map luminance treatment cannot bleach its colour.
    // A geometric normal gives a smooth studio floor instead of the original map's normal texture.
    if(GATE_WHITE&&bounce==0&&whiteWorldHit&&uWhiteWorldReflectionAmount>0.0&&uMaxBounces>0&&ng.z>0.65){
     whiteWorldReflection=uWhiteWorldAmount*uWhiteWorldReflectionAmount*smoothstep(0.65,0.9,ng.z);
     // Blood stays wet but red: the coat thins to a sheen over it.
     if(whiteBlood>0.0)whiteWorldReflection*=1.0-0.75*whiteBlood;
     // Preserve the baked diffuse/bounce contribution used by the normal hybrid path.
     if(uHybrid&&lmHit){vec3 ambientFloor;vec3 lm=baked(tr,bc,n,ambientFloor);vec3 ls=-normalize(uRelight?uNativeSunDir:uSunDir);vec3 su=(uRelight?uNativeSunRadiance:uSunRadiance)*max(dot(n,ls),0.0)/3.14159265;
      float visible;if(uRelight){vec3 vn=dot(n,ls)>0.0&&dot(ng,ls)>0.0?transmit(po,ls,1e30):vec3(0.0);visible=max(vn.r,max(vn.g,vn.b))>0.0?1.0:0.0;}else visible=max(sunVis.r,max(sunVis.g,sunVis.b))>0.0?1.0:0.0;
      float ly=dot(lm,vec3(0.2126,0.7152,0.0722)),sy=dot(su,vec3(0.2126,0.7152,0.0722));visible=traceRelightSunVisibility(tr,bc,n,ng,po,d,ly,dot(ambientFloor,vec3(0.2126,0.7152,0.0722)),sy,visible);vec3 rest=traceBakedRemainder(lm,ambientFloor,su,dot(n,ls),visible);
      if(uAtmNight>0.0){vec3 lamp=atmLampShare(p,rest);float bakedLamps=GATE_NIGHTLAMPS?uBakeKeep*(1.0-uAtmNight):mix(uBakeKeep,1.0,uAtmNight);radiance+=through*base*(1.0-metal)*ao*uBakeTint*((rest-lamp)*uBakeKeep+lamp*bakedLamps);}
      else radiance+=through*base*(1.0-metal)*ao*rest*uBakeTint*(uRelight?uBakeKeep:1.0);}
     whiteWorldBase=radiance;radiance=vec3(0.0);
     float wr=mix(0.04,0.8,uWhiteWorldReflectionSoftness),wa=wr*wr;vec3 wh=ggxHalf(ng,V,wa);vec3 wl=reflect(-V,wh);
     float wnv=max(dot(ng,V),1e-4),wnl=dot(ng,wl),wnh=max(dot(ng,wh),1e-4),wvh=max(dot(V,wh),0.0);
     if(wnl<=0.0)break;
     // Unit coat BRDF / matching direction PDF; amount mixes coat and white diffuse.
     through*=whiteWorldReflection*D(wnh,wa)*G1(wnv,wa/2.0)*G1(wnl,wa/2.0)/(4.0*wnv*max(ggxDirectionPdf(wnh,max(wvh,1e-4),wnv,wa),1e-20));coatThrough=dot(through,vec3(0.2126,0.7152,0.0722));
     #ifdef MVM_ADAPTIVE
     transportRequired=true;transportObserved=true;
     #endif
     o=po;d=wl;continue;
    }
    if(uHybrid&&lmHit){
     #ifdef MVM_ADAPTIVE
     transportRequired=true;
     #endif
     vec3 ambientFloor;vec3 LMp=baked(tr,bc,n,ambientFloor);vec3 Ls0=-normalize(GATE_RELIGHT?uNativeSunDir:uSunDir);vec3 sunU=(GATE_RELIGHT?uNativeSunRadiance:uSunRadiance)*max(dot(n,Ls0),0.0)/3.14159265;// lightmaps store irradiance/pi (diffuse = albedo x LM)
     float vOpaque;// the bake did not tint sunlight through glass
     if(GATE_RELIGHT){vec3 vn=dot(n,Ls0)>0.0&&dot(ng,Ls0)>0.0?transmit(po,Ls0,1e30):vec3(0.0);vOpaque=max(vn.r,max(vn.g,vn.b))>0.0?1.0:0.0;}else vOpaque=max(sunVis.r,max(sunVis.g,sunVis.b))>0.0?1.0:0.0;
     // Remove the bake's sun share by luminance (keeps the bake's own colour; per-channel subtraction left tint artifacts).
     const vec3 Y=vec3(0.2126,0.7152,0.0722);float lumLM=dot(LMp,Y),sunLum=dot(sunU,Y);vOpaque=traceRelightSunVisibility(tr,bc,n,ng,po,d,lumLM,dot(ambientFloor,Y),sunLum,vOpaque);vec3 rest=traceBakedRemainder(LMp,ambientFloor,sunU,dot(n,Ls0),vOpaque);
     if(GATE_NIGHT){vec3 lamp=atmLampShare(p,rest);float bakedLamps=GATE_NIGHTLAMPS?uBakeKeep*(1.0-uAtmNight):mix(uBakeKeep,1.0,uAtmNight);radiance+=through*base*(1.0-metal)*ao*uBakeTint*((rest-lamp)*uBakeKeep+lamp*bakedLamps);}
     else radiance+=through*base*(1.0-metal)*ao*rest*uBakeTint*(GATE_RELIGHT?uBakeKeep:1.0);
     vec3 F0h=mix(vec3(0.04),base,metal);float psh=clamp(max(F0h.r,max(F0h.g,F0h.b))*(1.0-rough*0.5)+0.1*metal,0.05,0.9);psh=max(psh,max(atmWater.y*0.75,atmWater.x*0.3));
     QMC_AT(5u)if(rnd()>=psh)break;
     QMC_AT(6u)float ah=rough*rough;vec3 Hh=ggxHalf(n,V,ah);vec3 Lh=reflect(-V,Hh);float ndlh=dot(n,Lh);if(ndlh<=0.0||dot(ng,Lh)<=0.0)break;
     #ifdef MVM_ADAPTIVE
     transportObserved=true;
     #endif
     float ndh=max(dot(n,Hh),0.0),vdh=max(dot(V,Hh),1e-4),ndv=max(dot(n,V),1e-4);float kh=ah/2.0;vec3 Fh=F0h+(1.0-F0h)*pow(1.0-vdh,5.0);
     float pdfh=psh*ggxDirectionPdf(ndh,vdh,ndv,ah);through*=D(ndh,ah)*G1(ndv,kh)*G1(ndlh,kh)*Fh/max(4.0*ndv*ndlh,1e-4)*ndlh/max(pdfh,1e-6);
     if(bounce>=2){float q=clamp(max(through.r,max(through.g,through.b)),0.05,0.95);if(rnd()>q)break;through/=q;}
     o=po;d=Lh;continue;
    }
    // Next direction: GGX specular lobe with probability ps, else cosine diffuse; one-sample mixture estimator.
    #ifdef MVM_ADAPTIVE
    transportRequired=true;
    #endif
    vec3 F0=mix(vec3(0.04),base,metal);float ps=clamp(max(F0.r,max(F0.g,F0.b))*(1.0-rough*0.5)+0.1*metal,0.05,0.9);ps=max(ps,max(atmWater.y*0.75,atmWater.x*0.3));vec3 L;float a=rough*rough;
    QMC_AT(5u)float pickSpecular=rnd();QMC_AT(6u)
    if(pickSpecular<ps){vec3 H=ggxHalf(n,V,a);L=reflect(-V,H);}else{L=cosineDir(n);through*=ao;}
    float ndl=dot(n,L);if(ndl<=0.0||dot(ng,L)<=0.0)break;
    #ifdef MVM_ADAPTIVE
    transportObserved=true;
    #endif
    vec3 H=normalize(V+L);float ndh=max(dot(n,H),0.0),vdh=max(dot(V,H),1e-4);
    float pdf=(1.0-ps)*ndl/3.14159265+ps*ggxDirectionPdf(ndh,vdh,max(dot(n,V),1e-4),a);through*=brdf(base,metal,rough,n,V,L)*ndl/max(pdf,1e-6);
    if(bounce>=1){float lum=dot(radiance,vec3(0.2126,0.7152,0.0722));if(lum>20.0)radiance*=20.0/lum;}
    if(bounce>=2){float q=clamp(max(through.r,max(through.g,through.b)),0.05,0.95);if(rnd()>q)break;through/=q;}
    o=po;d=L;
   }
   vec4 acc=imageLoad(uAccum,px);vec4 bg=imageLoad(uAccumBg,px);
   #ifdef MVM_ADAPTIVE
   vec3 previousSum=acc.rgb+bg.x*uBackgroundLinear+imageLoad(uPrimaryAdditive,px).rgb;vec3 sampleContribution=background?uBackgroundLinear:vec3(0.0);
   #endif
   if(background){bg.x+=1.0;if(GATE_ATMSKY){bg.z+=atmBg.r;bg.w+=atmBg.g;}}else{vec3 c=fog(whiteWorldReflection>0.0?whiteWorldBase:radiance,firstHit);if(whiteWorldHit){float light=max(dot(c,vec3(0.2126,0.7152,0.0722)),0.0);vec3 white=vec3(0.75+1.5*light/(1.0+light));if(uWhiteWorldShadowDepthOffset!=0.0)white=max(vec3(0.02),vec3(2.25)+(white-vec3(2.25))*(1.0+uWhiteWorldShadowDepthOffset));if(whiteBlood>0.0)white*=bloodStain(whiteBlood,whiteWave);
    #ifdef MVM_PAINT
    if(whitePaint.a>0.0)white*=paintStain(whitePaint.rgb,whitePaint.a,whitePaintKeep,whiteWave);
    #endif
    c=mix(c,white,uWhiteWorldAmount);if(whiteWorldReflection>0.0){if(reflectWhite){
     // The reflected map takes the same white-map luminance treatment as a camera hit (radiance is the coat weight times what the ray sees).
     vec3 seen=radiance/max(coatThrough,1e-6);float rl=max(dot(seen,vec3(0.2126,0.7152,0.0722)),0.0);vec3 rw=vec3(0.75+1.5*rl/(1.0+rl));if(uWhiteWorldShadowDepthOffset!=0.0)rw=max(vec3(0.02),vec3(2.25)+(rw-vec3(2.25))*(1.0+uWhiteWorldShadowDepthOffset));radiance=mix(seen,rw,uWhiteWorldAmount)*coatThrough;}
     c=c*(1.0-whiteWorldReflection)+max(vec3(0.0),fog(radiance,firstHit)-fog(vec3(0.0),firstHit));}}else if(whiteWorldSky)c=mix(c,vec3(8.0),uWhiteWorldAmount);if(any(isnan(c))||any(isinf(c)))c=vec3(0.0);else c=clamp(c,vec3(0.0),vec3(1e4));acc.rgb+=c;
    #ifdef MVM_ADAPTIVE
    sampleContribution=c;
    #endif
    if(!aovSet){aovAlbedo=vec3(1.0);aovNormal=-d;aovDepth=length(firstHit-uEye);}
    float l=dot(c/aovAlbedo,vec3(0.2126,0.7152,0.0722));acc.a+=l*l;bg.y+=l;
    vec4 x=imageLoad(uAux,px);x+=vec4(aovAlbedo,aovDepth);imageStore(uAux,px,x);vec4 y=imageLoad(uAux2,px);y+=vec4(aovNormal,1.0);imageStore(uAux2,px,y);}
   // Additive primary cards preserve the true surface/background classification.
   // Their radiance is also retained when the ray subsequently misses the scene.
   if(all(lessThan(abs(primaryAdditive),vec3(1e4))))imageStore(uPrimaryAdditive,px,imageLoad(uPrimaryAdditive,px)+vec4(primaryAdditive,background&&GATE_ATMSKY?atmBg.b:0.0));
   else if(background&&GATE_ATMSKY)imageStore(uPrimaryAdditive,px,imageLoad(uPrimaryAdditive,px)+vec4(0.0,0.0,0.0,atmBg.b));
   imageStore(uAccum,px,acc);imageStore(uAccumBg,px,bg);
   #ifdef MVM_PASS_AOVS
   {uint pi=(uint(px.y)*uint(uSize.x)+uint(px.x))*5u;if(pg>=0){vec4 pc=passAov[pi];pc[pg]+=1.0;passAov[pi]=pc;vec4 pd=passAov[pi+1u];pd[pg]+=pz;passAov[pi+1u]=pd;passAov[pi+2u]+=vec4(dot(pn,uRight),dot(pn,uUp),-dot(pn,uForward),1.0);}
    if(all(lessThan(abs(primaryAdditive),vec3(1e4)))){passAov[pi+3u]+=vec4(fxV,0.0);passAov[pi+4u]+=vec4(fxP,0.0);}}
   #endif
   #ifdef MVM_ADAPTIVE
   if(all(lessThan(abs(primaryAdditive),vec3(1e4))))sampleContribution+=primaryAdditive;
   float n=pixelSamples+1.0;vec3 mean=pixelSamples>0.0?previousSum/pixelSamples:vec3(0.0);vec3 delta=sampleContribution-mean;vec3 nextMean=mean+delta/n;varianceState.rgb=max(vec3(0.0),varianceState.rgb+delta*(sampleContribution-nextMean));
   if(transportObserved)transportEvents+=1.0;
   if(n>=float(uMinimumSamples)&&int(n)%8==0){
    vec3 confidence=1.96*sqrt(varianceState.rgb/max(n*(n-1.0),1.0));vec3 tolerance=uNoiseThreshold*max(abs(nextMean),vec3(0.02/max(uAdaptiveExposure,1.0)));
    float coverage=clamp(bg.x/n,0.0,1.0);float coverageConfidence=1.96*sqrt(coverage*(1.0-coverage)/max(n-1.0,1.0));
    bool quiet=all(lessThanEqual(confidence,tolerance))&&coverageConfidence<=uNoiseThreshold&&(!transportRequired||transportEvents>=uTransportEvents);
    quietStreak=quiet?quietStreak+1.0:0.0;
   }
   varianceState.a=quietStreak>=3.0?-1.0:transportEvents*8.0+(transportRequired?4.0:0.0)+quietStreak;
   imageStore(uSampleCounts,px,vec4(n,0.0,0.0,0.0));imageStore(uVariance,px,varianceState);
   #endif
  }
  """;
 const string ResolveShader="""
  #version 460
  layout(local_size_x=8,local_size_y=8) in;
  layout(rgba32f,binding=0) uniform readonly image2D uAccum;layout(rgba32f,binding=1) uniform readonly image2D uAccumBg;layout(rgba32f,binding=6) uniform readonly image2D uPrimaryAdditive;layout(rgba8,binding=2) uniform writeonly image2D uOut;
  layout(r32f,binding=7) uniform readonly image2D uSampleCounts;uniform bool uAdaptive;layout(rgba32f,binding=3) uniform readonly image2D uAux;
  NEARSIGHT
  uniform sampler2D uSheets,uThrough;uniform float uSheetsAmount;uniform sampler2D uHdr;uniform float uBloom,uMaxLod,uSamples,uExposure;
  uniform ivec2 uSize;uniform vec3 uBackground,uBackgroundLinear;uniform int uAtmSkyBg;
  TONEMAP
  vec3 atmEncode(vec3 c){c=clamp(c,0.0,1.0);return mix(c*12.92,1.055*pow(c,vec3(1.0/2.4))-0.055,step(vec3(0.0031308),c));}
  vec3 bgLinear(ivec2 px,float count){if(uAtmSkyBg==0||count<=0.0)return uBackgroundLinear;vec4 b=imageLoad(uAccumBg,px);return vec3(b.z,b.w,imageLoad(uPrimaryAdditive,px).a)/count;}
  void main(){ivec2 px=ivec2(gl_GlobalInvocationID.xy);if(px.x>=uSize.x||px.y>=uSize.y)return;
   vec2 uv=(vec2(px)+0.5)/vec2(uSize);vec4 h=texelFetch(uHdr,px,0);float f=h.a;vec3 bloom=vec3(0.0);
   if(uBloom>0.0){const float tint[6]=float[6](0.3465,0.138,0.1176,0.066,0.066,0.061);const float size[6]=float[6](0.012,0.04,0.08,0.4,1.2,2.56);
    for(int i=0;i<6;i++){float lod=clamp(log2(max(size[i]*float(uSize.x)/3.0,1.0)),0.0,uMaxLod);vec2 t=exp2(lod)/vec2(uSize);vec3 b=vec3(0.0);
     for(int y=-1;y<=1;y++)for(int x=-1;x<=1;x++)b+=textureLod(uHdr,uv+vec2(x,y)*t,lod).rgb*((x==0?2.0:1.0)*(y==0?2.0:1.0));bloom+=tint[i]*b/16.0;}
    bloom*=0.675*uBloom;}
   float pixelSamples=uAdaptive?imageLoad(uSampleCounts,px).r:uSamples;vec3 additive=imageLoad(uPrimaryAdditive,px).rgb/max(pixelSamples,1.0)*uExposure;
   if(uSheetsAmount>0.0){ivec2 q=ivec2(px.x,uSize.y-1-px.y);vec4 s=texelFetch(uSheets,q,0)*uSheetsAmount;additive=additive*mix(vec3(1.0),max(texelFetch(uThrough,q,0).rgb,vec3(0.0)),uSheetsAmount)+max(s.rgb,vec3(0.0))*uExposure;}
   vec3 bgLin=bgLinear(px,imageLoad(uAccumBg,px).x);vec3 bgOut=(uAtmSkyBg!=0?atmEncode(bgLin):uBackground)+(acesTonemap(bgLin+additive+bloom)-acesTonemap(bgLin));
   vec3 o=f>=1.0?bgOut:mix(acesTonemap(max(vec3(0.0),(h.rgb-additive-bgLin*f)/max(1.0-f,1e-4))+additive+bloom),bgOut,f);if(uNear.z>0.0)o=mix(o,uNearColour,nearShare(px,pixelSamples,f));imageStore(uOut,px,vec4(o.b,o.g,o.r,1.0));}
  """;
 // Recorded nearsight by the mean distance of the pixel's camera rays; sky counts as out of sight.
 const string NearShareGlsl=NearsightGlsl+"  float nearShare(ivec2 px,float samples,float f){float hits=samples*(1.0-f);return mix(hits<0.5?uNear.z:nearsight(imageLoad(uAux,px).a/hits),uNear.z,f);}\n";
 // The 16-bit display resolve: the same tonemap/background mix stored as RGBA16 (not BGRA8). uStraight writes the straight foreground
 // with sky coverage as alpha; over the flat background it reproduces the opaque frame (mix(fg,bg,f)).
 static string Resolve16Source(string tonemap)
 {
  const string store="vec3 o=f>=1.0?bgOut:mix(acesTonemap(max(vec3(0.0),(h.rgb-additive-bgLin*f)/max(1.0-f,1e-4))+additive+bloom),bgOut,f);if(uNear.z>0.0)o=mix(o,uNearColour,nearShare(px,pixelSamples,f));imageStore(uOut,px,vec4(o.b,o.g,o.r,1.0));}";
  const string image="layout(rgba8,binding=2) uniform writeonly image2D uOut;";
  if(!ResolveShader.Contains(store)||!ResolveShader.Contains(image))throw new InvalidOperationException("Resolve shader markers not found.");
  return ResolveShader.Replace("TONEMAP",tonemap).Replace("NEARSIGHT",NearShareGlsl).Replace(image,"layout(rgba16,binding=2) uniform writeonly image2D uOut;uniform bool uStraight;")
   .Replace(store,"vec3 fg=acesTonemap(max(vec3(0.0),(h.rgb-additive-bgLin*f)/max(1.0-f,1e-4))+additive+bloom);vec3 o=f>=1.0?bgOut:mix(fg,bgOut,f);if(uNear.z>0.0){o=mix(o,uNearColour,nearShare(px,pixelSamples,f));if(f<1.0)fg=mix(fg,uNearColour,nearShare(px,pixelSamples,0.0));}imageStore(uOut,px,uStraight?(f>=1.0?vec4(bgOut,0.0):vec4(fg,1.0-f)):vec4(o,1.0));}");
 }
 const string HdrShader="""
  #version 460
  layout(local_size_x=8,local_size_y=8) in;
  layout(rgba32f,binding=0) uniform readonly image2D uAccum;layout(rgba32f,binding=1) uniform readonly image2D uAccumBg;layout(rgba32f,binding=3) uniform readonly image2D uAux;layout(rgba32f,binding=5) uniform readonly image2D uDemod;layout(rgba32f,binding=6) uniform readonly image2D uPrimaryAdditive;
  layout(rgba16f,binding=2) uniform writeonly image2D uHdr;
  layout(r32f,binding=7) uniform readonly image2D uSampleCounts;uniform bool uAdaptive;
  uniform ivec2 uSize;uniform float uSamples,uExposure;uniform bool uDenoised;uniform vec3 uBackgroundLinear;uniform int uAtmSkyBg;uniform sampler2D uSheets,uThrough;uniform float uSheetsAmount;
  NEARSIGHT
  void main(){ivec2 px=ivec2(gl_GlobalInvocationID.xy);if(px.x>=uSize.x||px.y>=uSize.y)return;
   float pixelSamples=uAdaptive?imageLoad(uSampleCounts,px).r:uSamples;float bgCount=imageLoad(uAccumBg,px).x;float hits=pixelSamples-bgCount;vec3 hdr=hits>0.0?(uDenoised?imageLoad(uDemod,px).rgb*imageLoad(uAux,px).rgb/hits:imageLoad(uAccum,px).rgb/hits):vec3(0.0);
   float f=bgCount/pixelSamples;vec3 additive=imageLoad(uPrimaryAdditive,px).rgb/max(pixelSamples,1.0)*uExposure;vec3 bgLin=uAtmSkyBg!=0&&bgCount>0.0?vec3(imageLoad(uAccumBg,px).zw,imageLoad(uPrimaryAdditive,px).a)/bgCount:uBackgroundLinear;vec3 o=mix(hdr*uExposure,bgLin,f)+additive;if(uSheetsAmount>0.0){ivec2 q=ivec2(px.x,uSize.y-1-px.y);vec4 s=texelFetch(uSheets,q,0)*uSheetsAmount;vec3 open=mix(vec3(1.0),max(texelFetch(uThrough,q,0).rgb,vec3(0.0)),uSheetsAmount);o=o*open+max(s.rgb,vec3(0.0))*uExposure;f*=min(dot(open,vec3(1.0/3.0)),1.0);}
   if(uNear.z>0.0)o=mix(o,uNearColour,nearShare(px,pixelSamples,bgCount/pixelSamples));imageStore(uHdr,px,vec4(o,f));}
  """;
 const string PrepShader="""
  #version 460
  layout(local_size_x=8,local_size_y=8) in;
  layout(rgba32f,binding=0) uniform readonly image2D uAccum;layout(rgba32f,binding=1) uniform readonly image2D uAccumBg;layout(rgba32f,binding=3) uniform readonly image2D uAux;layout(rgba32f,binding=4) uniform readonly image2D uAux2;
  layout(rgba32f,binding=5) uniform writeonly image2D uDemod;layout(rgba32f,binding=6) uniform writeonly image2D uGeom;
  layout(r32f,binding=7) uniform readonly image2D uSampleCounts;uniform bool uAdaptive;
  uniform ivec2 uSize;uniform float uSamples;
  void main(){ivec2 px=ivec2(gl_GlobalInvocationID.xy);if(px.x>=uSize.x||px.y>=uSize.y)return;
   float pixelSamples=uAdaptive?imageLoad(uSampleCounts,px).r:uSamples;vec4 acc=imageLoad(uAccum,px),bg=imageLoad(uAccumBg,px),x=imageLoad(uAux,px),y=imageLoad(uAux2,px);float hits=pixelSamples-bg.x;
   if(hits<0.5){imageStore(uDemod,px,vec4(0.0));imageStore(uGeom,px,vec4(0.0,0.0,0.0,-1.0));return;}
   vec3 albedo=x.rgb/hits;vec3 c=acc.rgb/hits;float mean=bg.y/hits;float var=max(acc.a/hits-mean*mean,0.0)/hits;
   imageStore(uDemod,px,vec4(c/albedo,var));imageStore(uGeom,px,vec4(normalize(y.xyz+1e-6),x.w/hits));}
  """;
 const string AtrousShader="""
  #version 460
  layout(local_size_x=8,local_size_y=8) in;
  layout(rgba32f,binding=5) uniform readonly image2D uIn;layout(rgba32f,binding=6) uniform readonly image2D uGeom;layout(rgba32f,binding=7) uniform writeonly image2D uOut;
  uniform ivec2 uSize;uniform int uStep;
  void main(){ivec2 px=ivec2(gl_GlobalInvocationID.xy);if(px.x>=uSize.x||px.y>=uSize.y)return;
   vec4 c=imageLoad(uIn,px);vec4 g=imageLoad(uGeom,px);if(g.w<0.0){imageStore(uOut,px,c);return;}
   float lc=dot(c.rgb,vec3(0.2126,0.7152,0.0722));float sigma=4.0*sqrt(max(c.a,1e-8))+1e-4;
   const float k[3]=float[3](0.375,0.25,0.0625);vec3 sum=vec3(0.0);float wsum=0.0,vsum=0.0;
   for(int j=-2;j<=2;j++)for(int i=-2;i<=2;i++){
    ivec2 q=clamp(px+ivec2(i,j)*uStep,ivec2(0),uSize-1);vec4 cq=imageLoad(uIn,q);vec4 gq=imageLoad(uGeom,q);if(gq.w<0.0)continue;
    float wn=pow(max(dot(g.xyz,gq.xyz),0.0),64.0);float wz=exp(-abs(g.w-gq.w)/(0.02*g.w*float(uStep)+1.0));
    float wl=exp(-abs(lc-dot(cq.rgb,vec3(0.2126,0.7152,0.0722)))/sigma);float w=k[abs(i)]*k[abs(j)]*wn*wz*wl;
    sum+=cq.rgb*w;vsum+=cq.a*w*w;wsum+=w;}
   imageStore(uOut,px,wsum>0.0?vec4(sum/wsum,vsum/(wsum*wsum)):c);}
  """;
 int prepProgram,atrousProgram,hdrProgram,auxTex,aux2Tex,demodTex,demod2Tex,geomTex,hdrTex,hdrLevels;
 public double TraceFocusCm {get;private set;}public double TraceLensRadiusCm {get;private set;}
 // The 16-bit resolve and its target exist only once a deep export needs them (8-bit traces and the Rendered viewport never do).
 int resolve16Program,out16Tex;string? traceTonemapSource;
 int traceProgram,resolveProgram,traceNodes,traceVerts,traceTris,traceMats,traceIntersections,accumTex,accumBgTex,primaryAdditiveTex,outTex,traceW,traceH;
 bool tracePackedTriangles,traceFastBvh,traceNearCull,traceNearShadow,traceVisibleGgx,traceRegisterTraversal,traceRegisterShadow;long tracePackedTriangleBytes;int worldBranchCount,worldTraceRoot,traceBvhDepth;
 string TraceSamplingDefines=>(traceFastBvh?"\n#define MVM_FAST_BVH\n":"\n")+(traceNearCull?"#define MVM_NEAR_CULL\n":"")+(traceNearShadow?"#define MVM_NEAR_SHADOW\n":"")+(traceVisibleGgx?"#define MVM_VISIBLE_GGX\n":"")+(traceRegisterTraversal?"#define MVM_REGISTER_TRAVERSAL\n":"")+(traceRegisterShadow?"#define MVM_REGISTER_SHADOW\n":"")+(Environment.GetEnvironmentVariable("MVM_TRACE_LOCAL_STACK")=="1"?"#define MVM_LOCAL_STACK\n":"")+(WideActive?"#define MVM_WIDE_BVH\n":"");
 // Four-wide compressed hierarchy (GpuWideBvh.cs) for the register traversals; the binary nodes stay for the other variants.
 bool traceWideBvh;int traceWideNodes,worldWideCount,worldWideRoot,dynWideRoot;const int WideBinding=11;
 // Check-only traversal overrides (stack descent, near culling) fall back to the binary tree, so the wide tree is used only with its own traversal.
 bool WideActive=>traceWideBvh&&traceFastBvh&&traceRegisterTraversal&&traceRegisterShadow&&!traceNearCull;internal int TraceWideDepth {get;private set;}const int WideStack=96;
 public int TraceTriangles {get;private set;}
 public int TraceBvhNodes {get;private set;}
 public double TraceBuildMs {get;private set;}
 // Timings describe the work actually performed, rather than estimating GPU capability from its name.
 public sealed record TracePerformance(int Width,int Height,int Samples,int Dispatches,int Synchronizations,double PrepareMs,double DynamicMs,double SamplingMs,double GpuSamplingMs,double SynchronizationMs,double ResolveMs,bool PackedTriangles,long PackedTriangleBytes,bool FastBvh,int Branches,int BvhDepth,int SettingsLoads,int UniformLookups,AdaptiveTraceStatistics Adaptive,bool NearDistanceCull,bool VisibleGgx,bool NearFirstShadows) {public bool RegisterTraversal{get;init;}public bool RegisterShadows{get;init;}public string Variant{get;init;}="";public double CompileMs{get;init;}public bool LowNoise{get;init;}public double OneTimeMs{get;init;}public bool Interactive{get;init;}public double ShaftMapMs{get;init;}}
 public TracePerformance TraceMetrics=>new(traceW,traceH,TraceSamplesDone,traceDispatches,traceSynchronizations,tracePrepareMs,traceDynamicMs,traceSamplingMs,traceGpuSamplingMs,traceSynchronizationMs,traceResolveMs,tracePackedTriangles,tracePackedTriangleBytes,traceFastBvh,worldBranchCount,traceBvhDepth,traceSettingsLoads,traceUniformLookups,TraceAdaptiveStatistics,traceNearCull,traceVisibleGgx,traceNearShadow){RegisterTraversal=traceRegisterTraversal,RegisterShadows=traceRegisterShadow,Variant=traceVariantDefines,CompileMs=traceCompileMs,LowNoise=traceVariantDefines.Contains("MVM_LOW_NOISE",StringComparison.Ordinal),OneTimeMs=traceOneTimeMs,Interactive=traceInteractive,ShaftMapMs=traceShaftMapMs};
 int traceDispatches,traceSynchronizations,traceSettingsLoads,traceUniformLookups,traceSampleQuery,tracePendingQuery,traceSpareQuery;
 // The submitted sample whose GPU time has not been read yet (export path only).
 void DrainTraceSampleQuery(){if(tracePendingQuery==0)return;GL.GetQueryObject(tracePendingQuery,GetQueryObjectParam.QueryResult,out long ns);traceGpuSamplingMs+=ns/1e6;traceSpareQuery=tracePendingQuery;tracePendingQuery=0;}
 double tracePrepareMs,traceDynamicMs,traceSamplingMs,traceGpuSamplingMs,traceSynchronizationMs,traceResolveMs;
 // One-time work inside PrepareMs (scene build, trace-size textures) and whether a live viewport band traced this frame: the Render
 // dialog estimate keeps the first out of every frame and never calibrates from the second.
 double traceOneTimeMs,traceShaftMapMs;bool traceInteractive;
 readonly Dictionary<(int Program,string Name),int> traceUniforms=[];
 TraceSettings? sourceTraceSettings;
 int TraceUniform(int p,string name){if(traceUniforms.TryGetValue((p,name),out var location))return location;traceUniformLookups++;return traceUniforms[(p,name)]=GL.GetUniformLocation(p,name);}
 readonly Dictionary<int,long> handles=new();
 long Handle(int texture){if(texture==0)return 0;if(handles.TryGetValue(texture,out var h))return h;h=GL.Arb.GetTextureHandle(texture);GL.Arb.MakeTextureHandleResident(h);handles[texture]=h;return h;}
 sealed class TraceProgramApi:ITraceProgramApi
 {
  public int CreateShader()=>GL.CreateShader(ShaderType.ComputeShader);
  public string? Compile(int shader,string source){GL.ShaderSource(shader,source);GL.CompileShader(shader);GL.GetShader(shader,ShaderParameter.CompileStatus,out var ok);return ok!=0?null:GL.GetShaderInfoLog(shader);}
  public int CreateProgram()=>GL.CreateProgram();
  public string? Link(int program,int shader){GL.AttachShader(program,shader);GL.LinkProgram(program);GL.GetProgram(program,GetProgramParameterName.LinkStatus,out var linked);return linked!=0?null:GL.GetProgramInfoLog(program);}
  public void DeleteShader(int shader)=>GL.DeleteShader(shader);
  public void DeleteProgram(int program)=>GL.DeleteProgram(program);
 }
 static readonly TraceProgramApi traceProgramApi=new();
 static int Program(string compute)=>TraceProgramCompiler.Build(traceProgramApi,compute);
 readonly TraceInitialization traceInitialization=new();
 // What a failed start had already put on the graphics card is given back: the viewport goes on without the tracer.
 public void InitializeTracer()=>traceInitialization.Run(()=>{try{InitializeTracerCore();}catch{DeleteTraceScene();throw;}});
 void InitializeTracerCore()
 {
  if(traceProgram!=0)return;
  var exts=new HashSet<string>(StringComparer.Ordinal);
  TraceCapabilities.Require(()=>
  {
   var prior=GL.GetError();if(prior!=ErrorCode.NoError)throw new InvalidOperationException("Prior GL error before tracer capability query: "+prior);
   GL.GetInteger(GetPName.MajorVersion,out int major);GL.GetInteger(GetPName.MinorVersion,out int minor);
   var language=GL.GetString(StringName.ShadingLanguageVersion);GL.GetInteger(GetPName.NumExtensions,out int count);
   if(count<0)throw new InvalidOperationException("Negative GL extension count.");
   exts.Clear();
   for(var i=0;i<count;i++){var extension=GL.GetString(StringNameIndexed.Extensions,i);if(string.IsNullOrEmpty(extension))throw new InvalidOperationException("Missing indexed GL extension at "+i);exts.Add(extension);}
   var error=GL.GetError();if(error!=ErrorCode.NoError)throw new InvalidOperationException("GL tracer capability query failed: "+error);
   return new TraceCapabilities.Snapshot(major,minor,language,exts);
  });
  StartParallelCompile(exts);
  var clock=Stopwatch.StartNew();
  var models=scene.Model.Children.OfType<GeometryModel3D>().ToList();
  var vertexArray=new float[checked(models.Sum(m=>((MeshGeometry3D)m.Geometry).Positions.Count)*12)];
  var triArray=new uint[checked(models.Sum(m=>((MeshGeometry3D)m.Geometry).TriangleIndices.Count/3)*4)];int vertexOffset=0,triangleOffset=0;var matIndex=new Dictionary<GpuMaterial,int>(ReferenceEqualityComparer.Instance);var matList=new List<GpuMaterial>();var matDouble=new List<bool>();var matName=new List<string?>();var emissive=traceEmissive??LoadEmissive();
  var texturesOn=sourceTexturesLoaded&&Environment.GetEnvironmentVariable("MVM_SOURCE_TEXTURES_OFF")!="1";
  foreach(var model in models)
  {
   var material=MaterialFor(model.Material);if(!matIndex.TryGetValue(material,out var mi)){mi=matList.Count;matIndex[material]=mi;matList.Add(material);matDouble.Add(model.BackMaterial is not null);matName.Add(model.Material is not null&&scene.GpuSourceMaterialNames.TryGetValue(model.Material,out var sn)?sn:null);}else if(matDouble[mi]!=(model.BackMaterial is not null))matDouble[mi]=true;
   var (v,ix,_)=Vertices(model,null);PackTraceLeaf(v,ix,mi,vertexArray,triArray,ref vertexOffset,ref triangleOffset);
  }
  var (nodes,order)=BuildBvh(vertexArray,triArray);MeasureTraceWorld(vertexArray);
  var sorted=new uint[triArray.Length];for(var i=0;i<order.Length;i++)Array.Copy(triArray,order[i]*4,sorted,i*4,4);
  var alphaOn=Environment.GetEnvironmentVariable("MVM_SOURCE_ALPHA_OFF")!="1";
  var mats=new List<float>();
  for(var mi=0;mi<matList.Count;mi++)mats.AddRange(MatRecord(matList[mi],matDouble[mi],matName[mi],emissive,texturesOn,alphaOn));
  int Buffer(int binding,Array data,int bytes,int capacityBytes){var b=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,b);GL.BufferData(BufferTarget.ShaderStorageBuffer,capacityBytes,IntPtr.Zero,BufferUsageHint.DynamicDraw);var h=System.Runtime.InteropServices.GCHandle.Alloc(data,System.Runtime.InteropServices.GCHandleType.Pinned);try{GL.BufferSubData(BufferTarget.ShaderStorageBuffer,IntPtr.Zero,bytes,h.AddrOfPinnedObject());}finally{h.Free();}GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,binding,b);return b;}
  worldNodes=nodes.Length/8;worldVerts=vertexArray.Length/12;worldTris=sorted.Length/4;worldMats=mats.Count/20;EnsureTraceMaterialGroups();
  traceFastBvh=Environment.GetEnvironmentVariable("MVM_TRACE_FAST_BVH")!="0";
  traceNearCull=traceFastBvh&&Environment.GetEnvironmentVariable("MVM_TRACE_NEAR_CULL")=="1";traceNearShadow=traceFastBvh&&Environment.GetEnvironmentVariable("MVM_TRACE_NEAR_SHADOW")!="0";traceVisibleGgx=Environment.GetEnvironmentVariable("MVM_TRACE_VISIBLE_GGX")!="0";
  // Register descent is byte-identical to the stack traversal and measured faster; MVM_TRACE_REGISTER_TRAVERSAL=0 restores the stack.
  // Pending-near culling measured slower on an RTX 5060, so it is opt-in with =1.
  traceRegisterTraversal=traceFastBvh&&Environment.GetEnvironmentVariable("MVM_TRACE_REGISTER_TRAVERSAL")!="0";traceRegisterShadow=traceFastBvh&&Environment.GetEnvironmentVariable("MVM_TRACE_REGISTER_SHADOW")!="0";
  if(traceFastBvh){var packed=PackTraceBvh(nodes);worldBranchCount=packed.Branches;worldTraceRoot=packed.Root;traceBvhDepth=packed.Depth;traceNodes=Buffer(0,packed.Nodes,packed.Nodes.Length*4,checked((packed.Nodes.Length+((DynNodes+1)/2)*16)*4));}
  else traceNodes=Buffer(0,nodes,nodes.Length*4,(nodes.Length+DynNodes*8)*4);
  traceWideBvh=traceFastBvh&&traceRegisterTraversal&&traceRegisterShadow&&!traceNearCull&&Environment.GetEnvironmentVariable("MVM_TRACE_WIDE_BVH")!="0";
  if(traceWideBvh){var wide=PackWideBvh(nodes);if(3*wide.Depth+1>WideStack)traceWideBvh=false;else{worldWideCount=wide.Count;worldWideRoot=wide.Root;TraceWideDepth=wide.Depth;traceWideNodes=Buffer(WideBinding,wide.Nodes,wide.Nodes.Length*4,checked((wide.Nodes.Length+(DynNodes/2+1)*16)*4));}}
  traceVerts=Buffer(1,vertexArray,vertexArray.Length*4,(vertexArray.Length+DynVerts*12)*4);
  traceTris=Buffer(2,sorted,sorted.Length*4,(sorted.Length+DynTris*4)*4);traceMats=Buffer(3,mats.ToArray(),mats.Count*4,(mats.Count+DynMats*20)*4);
  // Intersection hot data follows BVH order. Attribute/UV vertices remain shared and unchanged.
  // Some GL drivers expose a smaller SSBO limit: retain the original path on those devices.
  // OpenTK 4.9 omits this name from GetPName although GL 4.3 exposes its 64-bit limit.
  const int MaxShaderStorageBlockSize=0x90DE;
  GL.GetInteger64((GetPName)MaxShaderStorageBlockSize,out long blockLimit);tracePackedTriangleBytes=((long)worldTris+DynTris)*12*sizeof(float);
  tracePackedTriangles=Environment.GetEnvironmentVariable("MVM_TRACE_PACKED_TRIANGLES")!="0"&&tracePackedTriangleBytes<=blockLimit;
  if(tracePackedTriangles){var intersections=PackTraceIntersections(vertexArray,sorted);traceIntersections=Buffer(7,intersections,intersections.Length*sizeof(float),checked((int)tracePackedTriangleBytes));}
  else tracePackedTriangleBytes=0;
  traceMatIndex=matIndex;traceMatList=matList;traceEmissive=emissive;traceTextures=texturesOn;traceWorldMatRecords=mats.ToArray();traceWorldMaterialKinds=0;for(var k=12;k<traceWorldMatRecords.Length;k+=20)traceWorldMaterialKinds|=TraceKindBit(traceWorldMatRecords[k]);traceMaterialKinds=traceWorldMaterialKinds;
  BuildLampGrid();
  traceProgram=-1;
  if(resolveProgram==0)
  {
  // Raw string literals drop their common indentation, so the markers have none.
  var i0=FragmentShader.IndexOf("const mat3 ACES_INPUT",StringComparison.Ordinal);var i1=FragmentShader.IndexOf("// HQ lightmap decode",StringComparison.Ordinal);
  if(i0<0||i1<=i0||!ResolveShader.Contains("TONEMAP"))throw new InvalidOperationException("Tonemap source markers not found.");
  prepProgram=Program(PrepShader);hdrProgram=Program(HdrShader.Replace("NEARSIGHT",NearShareGlsl));atrousProgram=Program(AtrousShader);resolveProgram=Program(ResolveShader.Replace("TONEMAP",FragmentShader[i0..i1]).Replace("NEARSIGHT",NearShareGlsl));traceTonemapSource=FragmentShader[i0..i1];
  }
  TraceTriangles=sorted.Length/4;TraceBvhNodes=nodes.Length/8;TraceBuildMs=clock.Elapsed.TotalMilliseconds;
  var error=GL.GetError();if(error!=OpenTK.Graphics.OpenGL4.ErrorCode.NoError)throw new InvalidOperationException("Path tracer upload failed: "+error);
 }
 // Binned SAH BVH (16 bins, leaves <= 4 triangles). Node: min.xyz, first|left (int bits); max.xyz, count (int bits, 0 = inner).
 static (float[] Nodes,int[] Order) BuildBvh(float[] v,uint[] t)
 {
  var n=t.Length/4;var mn=new float[n*3];var mx=new float[n*3];var c=new float[n*3];var order=Enumerable.Range(0,n).ToArray();
  for(var i=0;i<n;i++)for(var a=0;a<3;a++){float p0=v[t[i*4]*12+a],p1=v[t[i*4+1]*12+a],p2=v[t[i*4+2]*12+a];mn[i*3+a]=Math.Min(p0,Math.Min(p1,p2));mx[i*3+a]=Math.Max(p0,Math.Max(p1,p2));c[i*3+a]=(mn[i*3+a]+mx[i*3+a])*.5f;}
  var nodes=new List<float>(n*4);void Add(){for(var k=0;k<8;k++)nodes.Add(0);}Add();
  var stack=new Stack<(int Node,int Start,int Count)>();stack.Push((0,0,n));const int Bins=16;
  var binCount=new int[Bins];var binMin=new float[Bins*3];var binMax=new float[Bins*3];
  while(stack.Count>0)
  {
   var (node,start,count)=stack.Pop();float[] bmn=[float.MaxValue,float.MaxValue,float.MaxValue],bmx=[float.MinValue,float.MinValue,float.MinValue],cmn=[float.MaxValue,float.MaxValue,float.MaxValue],cmx=[float.MinValue,float.MinValue,float.MinValue];
   for(var i=start;i<start+count;i++){var o=order[i];for(var a=0;a<3;a++){bmn[a]=Math.Min(bmn[a],mn[o*3+a]);bmx[a]=Math.Max(bmx[a],mx[o*3+a]);cmn[a]=Math.Min(cmn[a],c[o*3+a]);cmx[a]=Math.Max(cmx[a],c[o*3+a]);}}
   var at=node*8;nodes[at]=bmn[0];nodes[at+1]=bmn[1];nodes[at+2]=bmn[2];nodes[at+4]=bmx[0];nodes[at+5]=bmx[1];nodes[at+6]=bmx[2];
   void Leaf(){nodes[at+3]=BitConverter.Int32BitsToSingle(start);nodes[at+7]=BitConverter.Int32BitsToSingle(count);}
   if(count<=4){Leaf();continue;}
   int bestAxis=-1,bestSplit=0;var bestCost=double.MaxValue;
   for(var a=0;a<3;a++)
   {
    var extent=cmx[a]-cmn[a];if(extent<=1e-6f)continue;var scale=Bins/extent;
    Array.Clear(binCount);for(var b=0;b<Bins;b++)for(var k=0;k<3;k++){binMin[b*3+k]=float.MaxValue;binMax[b*3+k]=float.MinValue;}
    for(var i=start;i<start+count;i++){var o=order[i];var b=Math.Min(Bins-1,(int)((c[o*3+a]-cmn[a])*scale));binCount[b]++;for(var k=0;k<3;k++){binMin[b*3+k]=Math.Min(binMin[b*3+k],mn[o*3+k]);binMax[b*3+k]=Math.Max(binMax[b*3+k],mx[o*3+k]);}}
    var leftArea=new double[Bins];var leftCount=new int[Bins];float[] lmn=[float.MaxValue,float.MaxValue,float.MaxValue],lmx=[float.MinValue,float.MinValue,float.MinValue];var lc=0;
    for(var b=0;b<Bins-1;b++){lc+=binCount[b];leftCount[b]=lc;for(var k=0;k<3;k++){lmn[k]=Math.Min(lmn[k],binMin[b*3+k]);lmx[k]=Math.Max(lmx[k],binMax[b*3+k]);}leftArea[b]=lc==0?0:Area(lmn,lmx);}
    float[] rmn=[float.MaxValue,float.MaxValue,float.MaxValue],rmx=[float.MinValue,float.MinValue,float.MinValue];var rc=0;
    for(var b=Bins-1;b>0;b--){rc+=binCount[b];for(var k=0;k<3;k++){rmn[k]=Math.Min(rmn[k],binMin[b*3+k]);rmx[k]=Math.Max(rmx[k],binMax[b*3+k]);}var cost=leftArea[b-1]*leftCount[b-1]+(rc==0?0:Area(rmn,rmx)*rc);if(leftCount[b-1]>0&&rc>0&&cost<bestCost){bestCost=cost;bestAxis=a;bestSplit=b;}}
   }
   var mid=start;
   if(bestAxis>=0&&bestCost<Area(bmn,bmx)*count)
   {
    var scale=Bins/(cmx[bestAxis]-cmn[bestAxis]);int lo=start,hi=start+count-1;
    while(lo<=hi){var o=order[lo];if(Math.Min(Bins-1,(int)((c[o*3+bestAxis]-cmn[bestAxis])*scale))<bestSplit)lo++;else{(order[lo],order[hi])=(order[hi],order[lo]);hi--;}}
    mid=lo;
   }
   else if(count<=16){Leaf();continue;}
   if(mid==start||mid==start+count){var axis=Array.IndexOf(new[]{cmx[0]-cmn[0],cmx[1]-cmn[1],cmx[2]-cmn[2]},new[]{cmx[0]-cmn[0],cmx[1]-cmn[1],cmx[2]-cmn[2]}.Max());Array.Sort(order,start,count,Comparer<int>.Create((x,y)=>c[x*3+axis].CompareTo(c[y*3+axis])));mid=start+count/2;}
   var left=nodes.Count/8;Add();Add();nodes[at+3]=BitConverter.Int32BitsToSingle(left);nodes[at+7]=BitConverter.Int32BitsToSingle(0);
   stack.Push((left+1,mid,start+count-mid));stack.Push((left,start,mid-start));
  }
  return (nodes.ToArray(),order);
 }
 const int DynVerts=900_000,DynTris=900_000,DynNodes=1_900_000,DynMats=2048;
 int worldNodes,worldVerts,worldTris,worldMats,dynRoot;Dictionary<GpuMaterial,int>? traceMatIndex;List<GpuMaterial>? traceMatList;Dictionary<string,(float R,float G,float B,float Mode,int Mask)>? traceEmissive;bool traceTextures;
 public int TraceDynamicTriangles {get;private set;}
 // Dynamic parts (players, effects, gun) whose material is a world material: each gets its own record copy for its layer group.
 internal int TraceSharedWorldMaterialParts {get;private set;}float[] traceWorldMatRecords=[];
 internal int TraceMaterialCount=>(traceMatIndex?.Count??0)+traceDynamicMaterials;
 internal int TracePlayerBodiesDrawn {get;private set;}
 // The sides field of a record: below .5 one side, else both. A weapon's masked glow, held per pixel as the viewport does, is one step further out on
 // either end; a map's own glows share its modes and stay as bright as they are.
 internal static float TraceSides(bool doubleSided,bool heldGlow)=>heldGlow?doubleSided?2:-1:doubleSided?1:0;
 float[] MatRecord(GpuMaterial m,bool doubleSided,string? name,Dictionary<string,(float R,float G,float B,float Mode,int Mask)> emissive,bool texturesOn,bool alphaOn)
 {
  var useAlpha=alphaOn&&m.AlphaTexture!=0;var albedo=useAlpha?(texturesOn&&m.HiAlphaTexture!=0?m.HiAlphaTexture:m.AlphaTexture):(texturesOn&&m.HiTexture!=0?m.HiTexture:m.Texture);
  // Kind 10: a wall mark. It covers its wall by chance as its picture does, is lit like any solid surface then, and throws no shadow.
  var kind=m.Decal&&!m.Emissive?10f:m.Emissive?(m.Blend?4f:3f):m.Blend||useAlpha&&m.SourceTranslucent?2f:useAlpha||!m.OpaqueAlpha&&m.Textured?1f:0f;var clip=useAlpha?m.Clip:.01f;
  var r=new List<float>(20);void H(long h){r.Add(BitConverter.Int32BitsToSingle((int)(h&0xffffffff)));r.Add(BitConverter.Int32BitsToSingle((int)(h>>32)));}
  var emit=name is { } en&&emissive.TryGetValue(en,out var er)?er:default;
  // Modes 4/5 retain the linear diffuse tint and add uniform or explicitly masked emission.
  if(m.SourceMeleeSurface)emit=(m.NativeEmission.X,m.NativeEmission.Y,m.NativeEmission.Z,m.SourceMeleeMask==0?4:5,m.SourceMeleeMask);
  if(m.NativeGlowFile is { } glow)
  {
   emit=(m.NativeEmission.X,m.NativeEmission.Y,m.NativeEmission.Z,m.NativeGlowTimesBase?1:5,NativeCosmeticTexture(glow,m.NativeGlowTimesBase?"glow":"glow-srgb",m.NativePrepared));
   if(!m.NativeGlowTimesBase)m=m with{R=NativeLinear(m.R),G=NativeLinear(m.G),B=NativeLinear(m.B)};// mode 5 reads the tint as linear
  }
  if(m.NativeUniformEmission){emit=(m.NativeEmission.X,m.NativeEmission.Y,m.NativeEmission.Z,3,0);kind=m.NativeTerminalEmission?3:0;}
  // emit.w=-1 on a native particle (kinds 5/6 never read it as an emission mode): aux carries mesh vertex colour and -1-alpha.
  if(m.NativeParticle){emit=(m.NativeEmission.X,m.NativeEmission.Y,m.NativeEmission.Z,m.NativeVertexColor?-1:0,0);kind=m.NativeAdditive?6:5;}
  if(m.FxMode==4&&m.Smoke is { } smoke)return SmokeMatRecord(smoke,h=>[BitConverter.Int32BitsToSingle((int)(h&0xffffffff)),BitConverter.Int32BitsToSingle((int)(h>>32))]);
  var fx=m.FxMode==1?DismissFxForRender():null;if(fx is not null){emit=(fx.Rim.X,fx.Rim.Y,fx.Rim.Z,0,0);kind=7;clip=fx.RimPower;}
  // Iso teleport dissolve (kind 8): the raster translation's opacity and edge glow; emit.w carries -EdgeThicknes, info.y the mask
  // scale, color.a HexaFade, emask the dissolve mask. Rim and ripple terms are raster-only.
  var iso=m.FxMode==3?NativeVfxScene.IsoDissolve(m.FxMaterial):null;
  if(iso is not null)
  {
   var e=NativeVfx.EvalCurve(iso.Emissive,m.FxAge,0)*iso.EmissiveBrightness;var hexa=NativeVfx.EvalCurve(iso.HexaFade,m.FxAge,1000);
   H(Handle(albedo==0?whiteTexture:albedo));H(Handle(m.NormalMapped?m.NormalTexture:0));H(Handle(m.MraTexture));H(Handle(FxTexture(iso.Mask,255)));
   r.AddRange([m.R,m.G,m.B,(float)hexa,8,(float)iso.ScaleU,doubleSided?1:0,m.FlipV?1:0,(float)(iso.Edge.X*e),(float)(iso.Edge.Y*e),(float)(iso.Edge.Z*e),(float)-iso.EdgeThickness]);return r.ToArray();
  }
  // The raster textured-HDR transport is also used by solid arena surfaces.
  // Keep their trace material opaque/shadow-casting rather than tagging them
  // as alpha-coverage particles. Mode 2 emits the texture and terminates.
  if(m.NativeOpaqueTextureEmission){emit=(m.NativeEmission.X,m.NativeEmission.Y,m.NativeEmission.Z,2,0);kind=0;}
  H(Handle(albedo==0?whiteTexture:albedo));H(Handle(m.NormalMapped?m.NormalTexture:0));H(Handle(m.MraTexture));H(Handle(emit.Mask));
  if(fx is not null){r.AddRange([fx.Base.X*fx.ColorMultiply,fx.Base.Y*fx.ColorMultiply,fx.Base.Z*fx.ColorMultiply,fx.AlphaMultiply,kind,clip,1,m.FlipV?1:0,emit.R,emit.G,emit.B,fx.AlphaPower]);return r.ToArray();}
  r.AddRange([m.NativeUniformEmission?0:m.R,m.NativeUniformEmission?0:m.G,m.NativeUniformEmission?0:m.B,m.A,kind,clip,TraceSides(doubleSided,m.NativeGlowFile is not null),m.FlipV?1:0,emit.R,emit.G,emit.B,emit.Mode]);if(emit.Mode>0&&(!m.SourceMeleeSurface||m.NativeEmission.LengthSquared()>0))TraceEmissiveMaterials++;return r.ToArray();
 }
 static void Sub<T>(int buffer,int offsetBytes,T[] data) where T:struct{GL.BindBuffer(BufferTarget.ShaderStorageBuffer,buffer);GL.BufferSubData(BufferTarget.ShaderStorageBuffer,(IntPtr)offsetBytes,data.Length*System.Runtime.InteropServices.Marshal.SizeOf<T>(),data);}
 // Dynamic geometry for one traced frame: world-space vertices (12 floats, lightmap row -1) + local indices + material.
 void SetDynamic(List<(float[] V,int[] Ix,GpuMaterial M,bool Double)> parts,List<int>? groups=null)
 {
  // This buffer describes one frame. Animated particle colours/alpha must not
  // accumulate material keys across seeks or a long sequence export.
   dynRoot=dynWideRoot=0;TraceDynamicTriangles=0;traceDynamicMaterials=0;traceMaterialKinds=traceWorldMaterialKinds;TraceSharedWorldMaterialParts=0;tracePovMatFirst=int.MaxValue;tracePovMatLast=-1;traceSmokeParams.Clear();if(parts.Count==0){UploadTraceSmoke();return;}
  var verts=new List<float>();var tris=new List<uint>();var dynamicMaterials=new Dictionary<(GpuMaterial,int),int>();var groupRecords=new List<uint>();
  for(var p=0;p<parts.Count;p++)
  {
   var (v,ix,m,dbl)=parts[p];var group=groups is null?0:groups[p];
   // one record per material and layer group (the pass AOV reads a triangle's group from its material). A world record is shared
   // only by world-group geometry; a player/effect part that uses a world material gets its own copy of that record (identical
   // shading) so the AOV counts it in its own group.
   var world=traceMatIndex!.TryGetValue(m,out var wi)&&wi<worldMats;if(world&&group!=LayerWorld)TraceSharedWorldMaterialParts++;
   int mi;if(world&&group==LayerWorld)mi=wi;
   else if(!dynamicMaterials.TryGetValue((m,group),out mi)){mi=worldMats+dynamicMaterials.Count;if(dynamicMaterials.Count>=DynMats)throw new InvalidDataException("Too many dynamic materials.");dynamicMaterials[(m,group)]=mi;groupRecords.Add((uint)group);var record=world?traceWorldMatRecords.AsSpan(wi*20,20).ToArray():MatRecord(m,dbl,null,traceEmissive!,traceTextures,Environment.GetEnvironmentVariable("MVM_SOURCE_ALPHA_OFF")!="1");traceMaterialKinds|=TraceKindBit(record[12]);Sub(traceMats,mi*20*4,record);}
    if(group==LayerFirstPerson){tracePovMatFirst=Math.Min(tracePovMatFirst,mi);tracePovMatLast=Math.Max(tracePovMatLast,mi);}
    var b=(uint)(verts.Count/12);verts.AddRange(v);for(var k=0;k<ix.Length;k+=3){tris.Add(b+(uint)ix[k]);tris.Add(b+(uint)ix[k+1]);tris.Add(b+(uint)ix[k+2]);tris.Add((uint)mi);}
  }
  traceDynamicMaterials=dynamicMaterials.Count;if(traceMatGroups!=0&&groupRecords.Count>0)Sub(traceMatGroups,worldMats*4,groupRecords.ToArray());
  UploadTraceSmoke();var va=verts.ToArray();var ta=tris.ToArray();if(va.Length/12>DynVerts||ta.Length/4>DynTris)throw new InvalidDataException("Dynamic geometry exceeds the reserved trace capacity.");
  var (nodes,order)=BuildBvh(va,ta);if(nodes.Length/8>DynNodes)throw new InvalidDataException("Dynamic BVH exceeds the reserved trace capacity.");
  var sorted=new uint[ta.Length];for(var i=0;i<order.Length;i++){Array.Copy(ta,order[i]*4,sorted,i*4,4);for(var k=0;k<3;k++)sorted[i*4+k]+=(uint)worldVerts;}
  for(var i=0;i<nodes.Length/8;i++){var count=BitConverter.SingleToInt32Bits(nodes[i*8+7]);var first=BitConverter.SingleToInt32Bits(nodes[i*8+3]);nodes[i*8+3]=BitConverter.Int32BitsToSingle(first+(count>0?worldTris:worldNodes));}
  Sub(traceVerts,worldVerts*12*4,va);Sub(traceTris,worldTris*4*4,sorted);
  if(traceFastBvh){var packed=PackTraceBvh(nodes,worldNodes,worldBranchCount);Sub(traceNodes,worldBranchCount*16*sizeof(float),packed.Nodes);dynRoot=packed.Root;}
  else{Sub(traceNodes,worldNodes*8*4,nodes);dynRoot=worldNodes;}TraceDynamicTriangles=ta.Length/4;
  if(traceWideBvh){var wide=PackWideBvh(nodes,worldNodes,worldWideCount);if(3*wide.Depth+1>WideStack||wide.Count>DynNodes/2+1)throw new InvalidDataException("Dynamic wide BVH exceeds the reserved trace capacity.");Sub(traceWideNodes,worldWideCount*16*sizeof(uint),wide.Nodes);dynWideRoot=wide.Root;}
  if(tracePackedTriangles)Sub(traceIntersections,worldTris*12*sizeof(float),PackTraceIntersections(va,sorted,worldVerts));
 }
 // layers: bit mask of the layer groups traced (render passes trace the World plate with no dynamic geometry); -1 = all.
 public void SetTraceDynamics(ReplayFrame frame,Model3D? viewmodelRoot,double viewmodelFov,CompositionSettings? composition=null,int layers=-1)
 {
  using var effects=EffectSwitches.ForFrame(frame.TimeMs);
  var dynamicClock=Stopwatch.StartNew();traceAtmosphereEffects=(layers&(1<<LayerEffects))!=0;traceBlind=layers==-1?PlayerBlinds.View(frame):default;ActorsFrom(composition??RenderSettings.CompositionAt(frame.TimeMs),frame.TimeMs);
  var parts=new List<(float[],int[],GpuMaterial,bool)>();var groups=new List<int>();bool Has(int g)=>(layers&(1<<g))!=0;void Tag(int g){while(groups.Count<parts.Count)groups.Add(g);}
  traceEffectParts=[];// also when this plate has no effects: the frame before may have left some
  if(Has(LayerWorld)){parts.AddRange(ObjectTraceParts(composition??RenderSettings.CompositionAt(frame.TimeMs),frame.TimeMs));parts.AddRange(DroppedWeaponTraceParts(frame));}Tag(LayerWorld);
  if(Has(LayerEffects))parts.AddRange(ShotTraceParts(frame,viewmodelRoot,viewmodelFov));Tag(LayerEffects);
  TracePlayerBodiesDrawn=0;if(Environment.GetEnvironmentVariable("MVM_TRACE_ACTOR_OFF")!="1"&&Has(LayerPlayers)){parts.AddRange(PlayerTraceParts(frame));TracePlayerBodiesDrawn=PlayersAt(frame).Count;}Tag(LayerPlayers);
  if(Has(LayerEffects)){parts.AddRange(AbilityTraceParts(frame));parts.AddRange(NativeVfxTraceParts(frame));parts.AddRange(MomentTraceParts(composition??RenderSettings.CompositionAt(frame.TimeMs),frame.TimeMs));if(viewmodelRoot is not null)parts.AddRange(NativeVfxHandTraceParts(frame,viewmodelRoot,viewmodelFov));}Tag(LayerEffects);
  if(ActorAt(frame) is { } sample&&Environment.GetEnvironmentVariable("MVM_TRACE_ACTOR_OFF")!="1"&&Has(LayerPlayers))
  {
   var run=Environment.GetEnvironmentVariable("MVM_ACTOR_STATIC_POSE")=="1"?-1:secondActor!.RunPoseIndex(sample);var source=run<0?secondActor!.Model:secondActor!.RunModels[run];
   var angle=-sample.SourceViewYawDeg*Math.PI/180;float c=(float)Math.Cos(angle),s=(float)Math.Sin(angle);var o=sample.NativeRootCm;var oz=(float)(o.Z-RecordedSecondActor.FeetOffsetCm);
   foreach(var model in source.Model.Children.OfType<GeometryModel3D>())
   {
    var (v,ix,_)=Vertices(model,null);var w=new float[v.Length/Stride*12];
    for(int k=0,j=0;k<v.Length;k+=Stride,j+=12){float x=v[k],y=v[k+1],nx=v[k+3],ny=v[k+4];w[j]=c*x-s*y+(float)o.X;w[j+1]=s*x+c*y+(float)o.Y;w[j+2]=v[k+2]+oz;w[j+3]=v[k+6];w[j+4]=c*nx-s*ny;w[j+5]=s*nx+c*ny;w[j+6]=v[k+5];w[j+7]=v[k+7];w[j+11]=-1;}
    parts.Add((w,ix,MaterialFor(model.Material),model.BackMaterial is not null));
   }
  }
  Tag(LayerPlayers);
  if(viewmodelRoot is not null&&Environment.GetEnvironmentVariable("MVM_TRACE_VIEWMODEL_OFF")!="1"&&Has(LayerFirstPerson))
  {
   var pose=frame.Camera;var basis=NativeStage.CameraBasis(pose);var R=Vector3D.CrossProduct(basis.Forward,basis.Up);R.Normalize();var F=basis.Forward;var Up=basis.Up;
   var k=Math.Tan(pose.Fov*Math.PI/360)/Math.Tan(viewmodelFov*Math.PI/360);
   // A left-handed POV feel wrapper is a reflection: its triangles are re-wound like the raster path so geometric normals face out.
   var mirrored=PovFeelModels.Mirrored(viewmodelRoot);
   void Add(Model3D node,List<Transform3D> outer)
   {
    var transforms=new List<Transform3D>{node.Transform};transforms.AddRange(outer);
    if(node is Model3DGroup group){foreach(var child in group.Children)Add(child,transforms);return;}
    if(node is not GeometryModel3D geometry)return;
    var (v,ix,_)=Vertices(geometry,transforms);var w=new float[v.Length/Stride*12];
    for(int q=0,j=0;q<v.Length;q+=Stride,j+=12)
    {
     double x=v[q],y=v[q+1]*k,z=v[q+2]*k;double nx=v[q+3],ny=v[q+4]/k,nz=v[q+5]/k;var nl=Math.Sqrt(nx*nx+ny*ny+nz*nz);if(nl>0){nx/=nl;ny/=nl;nz/=nl;}
     var p=F*x-R*y+Up*z;var n=F*nx-R*ny+Up*nz;
     w[j]=(float)(pose.X+p.X);w[j+1]=(float)(pose.Y+p.Y);w[j+2]=(float)(pose.Z+p.Z);w[j+3]=v[q+6];w[j+4]=(float)n.X;w[j+5]=(float)n.Y;w[j+6]=(float)n.Z;w[j+7]=v[q+7];w[j+11]=-1;
    }
    if(mirrored){ix=(int[])ix.Clone();for(var q=0;q+2<ix.Length;q+=3)(ix[q+1],ix[q+2])=(ix[q+2],ix[q+1]);}
    parts.Add((w,ix,MaterialFor(geometry.Material),true));// (F,-R,U) is a proper rotation: winding unchanged; traced two-sided
   }
   Add(viewmodelRoot,[]);
  }
  Tag(LayerFirstPerson);
  SetDynamic(parts,groups);
  traceDynamicMs+=dynamicClock.Elapsed.TotalMilliseconds;
 }
 public const string EmissiveSha256="a43806d96f2050aa1983f4f538315e54aefaa63cdbd725ea0a3e45c78ac22305";
 public int TraceEmissiveMaterials {get;private set;}
 // Upload the supplied linear R8 levels verbatim. The material selects its sampler.
 internal static int UploadLinearMask(int width,int height,IReadOnlyList<byte[]> levels)
 {
  if(width<=0||height<=0||levels.Count==0||levels.Count>System.Numerics.BitOperations.Log2((uint)Math.Max(width,height))+1)
   throw new InvalidDataException("Invalid linear mask dimensions or mip count.");
  for(var level=0;level<levels.Count;level++)
  {
   var w=Math.Max(1,width>>level);
   var h=Math.Max(1,height>>level);
   if(levels[level].LongLength!=(long)w*h)throw new InvalidDataException($"Invalid linear mask mip {level} length.");
  }
  GL.GetInteger(GetPName.MaxTextureSize,out var maxSize);
  if(width>maxSize||height>maxSize)throw new NotSupportedException("Linear mask exceeds the GPU texture size limit.");
  GL.GetInteger(GetPName.UnpackAlignment,out var unpackAlignment);
  var texture=GL.GenTexture();
  try
  {
   GL.BindTexture(TextureTarget.Texture2D,texture);
   GL.PixelStore(PixelStoreParameter.UnpackAlignment,1);
   for(var level=0;level<levels.Count;level++)
   {
    var w=Math.Max(1,width>>level);
    var h=Math.Max(1,height>>level);
    GL.TexImage2D(TextureTarget.Texture2D,level,PixelInternalFormat.R8,w,h,0,GlPixelFormat.Red,PixelType.UnsignedByte,levels[level]);
   }
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureBaseLevel,0);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMaxLevel,levels.Count-1);
   return texture;
  }
  catch
  {
   GL.DeleteTexture(texture);
   throw;
  }
  finally{GL.PixelStore(PixelStoreParameter.UnpackAlignment,unpackAlignment);}
 }
 Dictionary<string,(float R,float G,float B,float Mode,int Mask)> LoadEmissive()
 {
  // Recovered emissive bindings come from the scene's map pack ("emissive" layer; built-in Pitt: emissive.json); a map without them has none.
  if(mapPack?.Layer("emissive") is not { } layer)return new(StringComparer.Ordinal);
  var folder=layer.Folder;var path=layer.Path;if(ProjectSession.Hash(path)!=layer.Sha256)throw new InvalidDataException("Recovered emissive bindings changed.");
  using var json=JsonDocument.Parse(File.ReadAllText(path));var result=new Dictionary<string,(float,float,float,float,int)>(StringComparer.Ordinal);
  foreach(var e in json.RootElement.GetProperty("Materials").EnumerateObject())
  {
   var v=e.Value;var mult=v.GetProperty("Mult").EnumerateArray().Select(x=>(float)x.GetDouble()).ToArray();var mode=v.GetProperty("Mode").GetInt32();var mask=0;
   if(mult.Length!=3||mult.Any(x=>!float.IsFinite(x)||x<0||x>100)||mode is <1 or >3)throw new InvalidDataException("Emissive binding out of range: "+e.Name);
   if(mode==1)
   {
    var file=Path.Combine(folder,v.GetProperty("Mask").GetString()!);
    using var stream=File.OpenRead(file);
    if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant()!=v.GetProperty("MaskSha256").GetString())
     throw new InvalidDataException("Emissive mask changed: "+e.Name);
    stream.Position=0;
    System.Windows.Media.Imaging.BitmapSource frame=new System.Windows.Media.Imaging.PngBitmapDecoder(stream,System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
    if(frame.Format!=System.Windows.Media.PixelFormats.Gray8)frame=new System.Windows.Media.Imaging.FormatConvertedBitmap(frame,System.Windows.Media.PixelFormats.Gray8,null,0);
    var px=new byte[frame.PixelWidth*frame.PixelHeight];frame.CopyPixels(px,frame.PixelWidth,0);
    mask=UploadLinearMask(frame.PixelWidth,frame.PixelHeight,[px]);
    GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
    GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.Repeat);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.Repeat);
   }
   result[e.Name]=(mult[0],mult[1],mult[2],mode,mask);
  }
  return result;
 }
 public const string LampsSha256="b64fe8f5fc63f93459cd31ed11a37379b0a25fb6a475b1937b563090d7edfee9";
 public const float LampCellCm=400;
 int traceLamps,traceCells,traceLampIndex;System.Numerics.Vector3 gridMin;(int X,int Y,int Z) gridDim;
 public int TraceLamps {get;private set;}
 // The recovered map lights (28 floats each), hash-checked. Shared by the tracer's lamp lists and the atmosphere night lamp grid.
 internal float[] LoadMapLamps()
 {
  // Recovered lamps come from the scene's map pack ("lamps" layer; built-in Pitt: 897); a map without them traces with an empty lamp grid.
  if(mapPack?.Layer("lamps") is not { } lampLayer)return [];
  var path=lampLayer.Path;if(ProjectSession.Hash(path)!=lampLayer.Sha256)throw new InvalidDataException("Recovered map lights changed.");
  var bytes=File.ReadAllBytes(path);if(bytes.Length%(28*4)!=0)throw new InvalidDataException("Map light data size changed.");var data=new float[bytes.Length/4];System.Buffer.BlockCopy(bytes,0,data,0,bytes.Length);
  if(data.Any(x=>!float.IsFinite(x)))throw new InvalidDataException("Map light data holds a non-finite value.");return data;
 }
 void BuildLampGrid()
 {
  var data=LoadMapLamps();var count=data.Length/28;TraceLamps=count;
  if(count==0)
  {
   gridMin=default;gridDim=(1,1,1);
   traceLamps=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,traceLamps);GL.BufferData(BufferTarget.ShaderStorageBuffer,28*4,new float[28],BufferUsageHint.StaticDraw);
   traceCells=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,traceCells);GL.BufferData(BufferTarget.ShaderStorageBuffer,2*4,new uint[2],BufferUsageHint.StaticDraw);
   traceLampIndex=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,traceLampIndex);GL.BufferData(BufferTarget.ShaderStorageBuffer,4,new uint[1],BufferUsageHint.StaticDraw);return;
  }
  float x0=float.MaxValue,y0=float.MaxValue,z0=float.MaxValue,x1=float.MinValue,y1=float.MinValue,z1=float.MinValue;
  for(var i=0;i<count;i++){var b=i*28;var r=data[b+18];x0=Math.Min(x0,data[b+1]-r);y0=Math.Min(y0,data[b+2]-r);z0=Math.Min(z0,data[b+3]-r);x1=Math.Max(x1,data[b+1]+r);y1=Math.Max(y1,data[b+2]+r);z1=Math.Max(z1,data[b+3]+r);}
  gridMin=new(x0,y0,z0);gridDim=((int)Math.Ceiling((x1-x0)/LampCellCm),(int)Math.Ceiling((y1-y0)/LampCellCm),(int)Math.Ceiling((z1-z0)/LampCellCm));
  if((long)gridDim.X*gridDim.Y*gridDim.Z>8_000_000)throw new InvalidDataException("Lamp grid too large.");
  var lists=new List<uint>[gridDim.X*gridDim.Y*gridDim.Z];
  for(var i=0;i<count;i++)
  {
   var b=i*28;var r=data[b+18];var c=new System.Numerics.Vector3(data[b+1],data[b+2],data[b+3]);
   int ax=(int)((c.X-r-x0)/LampCellCm),bx=(int)((c.X+r-x0)/LampCellCm),ay=(int)((c.Y-r-y0)/LampCellCm),by=(int)((c.Y+r-y0)/LampCellCm),az=(int)((c.Z-r-z0)/LampCellCm),bz=(int)((c.Z+r-z0)/LampCellCm);
   for(var z=Math.Max(0,az);z<=Math.Min(gridDim.Z-1,bz);z++)for(var y=Math.Max(0,ay);y<=Math.Min(gridDim.Y-1,by);y++)for(var x=Math.Max(0,ax);x<=Math.Min(gridDim.X-1,bx);x++)
   {
    // keep the cell only if the light's sphere reaches the cell box
    var mn=new System.Numerics.Vector3(x0+x*LampCellCm,y0+y*LampCellCm,z0+z*LampCellCm);var q=System.Numerics.Vector3.Clamp(c,mn,mn+new System.Numerics.Vector3(LampCellCm));
    if(System.Numerics.Vector3.DistanceSquared(q,c)>r*r)continue;var k=(z*gridDim.Y+y)*gridDim.X+x;(lists[k]??=[]).Add((uint)i);
   }
  }
  var cells=new uint[lists.Length*2];var index=new List<uint>();
  for(var k=0;k<lists.Length;k++){cells[k*2]=(uint)index.Count;cells[k*2+1]=(uint)(lists[k]?.Count??0);if(lists[k] is { } l)index.AddRange(l);}
  if(index.Count==0)index.Add(0);
  traceLamps=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,traceLamps);GL.BufferData(BufferTarget.ShaderStorageBuffer,data.Length*4,data,BufferUsageHint.StaticDraw);
  traceCells=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,traceCells);GL.BufferData(BufferTarget.ShaderStorageBuffer,cells.Length*4,cells,BufferUsageHint.StaticDraw);
  var ix=index.ToArray();traceLampIndex=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,traceLampIndex);GL.BufferData(BufferTarget.ShaderStorageBuffer,ix.Length*4,ix,BufferUsageHint.StaticDraw);
 }
 static double Area(float[] a,float[] b){double x=b[0]-a[0],y=b[1]-a[1],z=b[2]-a[2];return x*y+y*z+z*x;}
 static (float,float,float) LinearHex(JsonElement c){static double L(int v){var s=v/255d;return s<=.04045?s/12.92:Math.Pow((s+.055)/1.055,2.4);}return ((float)L(c.GetProperty("R").GetInt32()),(float)L(c.GetProperty("G").GetInt32()),(float)L(c.GetProperty("B").GetInt32()));}
 public sealed record TraceSettings(double SunIntensity,(float R,float G,float B) SunColor,double SunIndirect,double SkyIndirect,double SunAngleDeg);
 public TraceSettings LoadTraceSettings()
 {
  if(sourceTraceSettings is { } cached)return cached with{SunAngleDeg=TraceSunAngle()};
  if(mapPack?.Layer("sun","sun") is not { } sunLayer||mapPack.Layer("sun","sky") is not { } skyLayer)throw new InvalidOperationException(RenderSettings.TracingProblemOf(mapPack)??"Path tracing needs the light of the map.");
  var sunPath=sunLayer.Path;var skyPath=skyLayer.Path;
  if(ProjectSession.Hash(sunPath)!=sunLayer.Sha256||ProjectSession.Hash(skyPath)!=skyLayer.Sha256)throw new InvalidDataException("Recovered source lighting changed.");
  using var sun=JsonDocument.Parse(File.ReadAllText(sunPath));using var sky=JsonDocument.Parse(File.ReadAllText(skyPath));var sp=sun.RootElement.GetProperty("Properties");var kp=sky.RootElement.GetProperty("Properties");
  traceSettingsLoads++;
  return sourceTraceSettings=new(sp.GetProperty("Intensity").GetDouble(),LinearHex(sp.GetProperty("LightColor")),sp.GetProperty("IndirectLightingIntensity").GetDouble(),kp.GetProperty("IndirectLightingIntensity").GetDouble(),TraceSunAngle());
 }
 static double TraceSunAngle()=>double.TryParse(Environment.GetEnvironmentVariable("MVM_TRACE_SUN_ANGLE"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var a)?a:0.5357;
 public int TraceSamplesDone {get;private set;}
 bool traceForceFixedSampling;
 int AllocateTraceTarget(SizedInternalFormat format,string name,List<int> created,int levels=1)
 {
  var id=GL.GenTexture();created.Add(id);GL.BindTexture(TextureTarget.Texture2D,id);
  GL.TexStorage2D(TextureTarget2d.Texture2D,levels,format,traceW,traceH);
  RequireTraceTextureStorage(id,traceW,traceH,name);return id;
 }
 void EnsureAdaptiveTargets()
 {
  if(sampleCountsTex!=0&&varianceTex!=0)return;
  var created=new List<int>();
  try
  {
   if(sampleCountsTex==0)sampleCountsTex=AllocateTraceTarget(SizedInternalFormat.R32f,"per-pixel sample counts",created);
   if(varianceTex==0)varianceTex=AllocateTraceTarget(SizedInternalFormat.Rgba32f,"variance",created);
   var zero=new float[4];
   GL.ClearTexImage(sampleCountsTex,0,GlPixelFormat.Red,PixelType.Float,zero);
   GL.ClearTexImage(varianceTex,0,GlPixelFormat.Rgba,PixelType.Float,zero);
   RequireTraceCommand("initializing adaptive targets");
  }
  catch
  {
   foreach(var texture in created)GL.DeleteTexture(texture);
   if(created.Contains(sampleCountsTex))sampleCountsTex=0;
   if(created.Contains(varianceTex))varianceTex=0;
   traceTextureStorage.RemoveAll(item=>created.Contains(item.Texture));
   throw;
  }
 }
 void EnsureDenoiserTargets()
 {
  if(demodTex!=0&&demod2Tex!=0&&geomTex!=0)return;
  var created=new List<int>();
  try
  {
   if(demodTex==0)demodTex=AllocateTraceTarget(SizedInternalFormat.Rgba32f,"denoiser input",created);
   if(demod2Tex==0)demod2Tex=AllocateTraceTarget(SizedInternalFormat.Rgba32f,"denoiser output",created);
   if(geomTex==0)geomTex=AllocateTraceTarget(SizedInternalFormat.Rgba32f,"denoiser geometry",created);
  }
  catch
  {
   foreach(var texture in created)GL.DeleteTexture(texture);
   if(created.Contains(demodTex))demodTex=0;
   if(created.Contains(demod2Tex))demod2Tex=0;
   if(created.Contains(geomTex))geomTex=0;
   traceTextureStorage.RemoveAll(item=>created.Contains(item.Texture));
   throw;
  }
 }
 public void BeginTrace(int width,int height,bool forceFixedSampling=false)
 {
  if(width<=0||height<=0)throw new ArgumentOutOfRangeException(nameof(width));
  traceForceFixedSampling=forceFixedSampling;
   CancelTraceChunks();traceOutputReadbacks.Clear();traceReadbackStage="resolve";
  DrainTraceSampleQuery();var prepareClock=Stopwatch.StartNew();traceDispatches=traceSynchronizations=0;traceDynamicMs=traceSamplingMs=traceGpuSamplingMs=traceSynchronizationMs=traceResolveMs=0;traceAdaptiveSampling=false;tracePassAovs=false;TraceConverged=false;tracePixelSamples=traceConvergedPixels=0;traceMinPixelSamples=traceMaxPixelSamples=0;
  traceInteractive=false;traceShaftMapMs=traceOneTimeMs=0;var oneTimeClock=Stopwatch.StartNew();var cold=traceProgram==0;
  InitializeTracer();if(!cold)oneTimeClock.Reset();
  if(accumTex==0||traceW!=width||traceH!=height)
  {
   oneTimeClock.Start();
   DeleteTraceTargets();var created=new List<int>();traceW=width;traceH=height;
   try
   {
    // accumBgTex keeps Rgba32f because shaders use all four channels: .x sky hit count, .y denoiser luma mean, .zw atmosphere sky R/G.
    // Adaptive (sampleCountsTex, varianceTex) and denoiser (demodTex, demod2Tex, geomTex) targets allocate lazily when enabled.
    accumTex=AllocateTraceTarget(SizedInternalFormat.Rgba32f,"accumulation",created);accumBgTex=AllocateTraceTarget(SizedInternalFormat.Rgba32f,"background counts",created);primaryAdditiveTex=AllocateTraceTarget(SizedInternalFormat.Rgba32f,"additive light",created);
    auxTex=AllocateTraceTarget(SizedInternalFormat.Rgba32f,"albedo and depth",created);aux2Tex=AllocateTraceTarget(SizedInternalFormat.Rgba32f,"normal",created);
    hdrLevels=(int)Math.Floor(Math.Log2(Math.Max(width,height)))+1;hdrTex=AllocateTraceTarget(SizedInternalFormat.Rgba16f,"HDR resolve",created,hdrLevels);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
    outTex=AllocateTraceTarget(SizedInternalFormat.Rgba8,"display resolve",created);traceOneTimeMs=oneTimeClock.Elapsed.TotalMilliseconds;
   }
   catch
   {
    foreach(var texture in created)GL.DeleteTexture(texture);
    out16Tex=accumTex=accumBgTex=primaryAdditiveTex=outTex=auxTex=aux2Tex=demodTex=demod2Tex=geomTex=hdrTex=sampleCountsTex=varianceTex=0;
    traceTextureStorage.Clear();traceW=traceH=0;throw;
   }
  }
  var zero=new float[4];GL.ClearTexImage(accumTex,0,GlPixelFormat.Rgba,PixelType.Float,zero);GL.ClearTexImage(accumBgTex,0,GlPixelFormat.Rgba,PixelType.Float,zero);GL.ClearTexImage(primaryAdditiveTex,0,GlPixelFormat.Rgba,PixelType.Float,zero);GL.ClearTexImage(auxTex,0,GlPixelFormat.Rgba,PixelType.Float,zero);GL.ClearTexImage(aux2Tex,0,GlPixelFormat.Rgba,PixelType.Float,zero);TraceSamplesDone=0;
  if(sampleCountsTex!=0)GL.ClearTexImage(sampleCountsTex,0,GlPixelFormat.Red,PixelType.Float,zero);
  if(varianceTex!=0)GL.ClearTexImage(varianceTex,0,GlPixelFormat.Rgba,PixelType.Float,zero);
  RequireTraceCommand("initializing render samples");
  tracePrepareMs=prepareClock.Elapsed.TotalMilliseconds;if(cold&&traceOneTimeMs==0)traceOneTimeMs=oneTimeClock.Elapsed.TotalMilliseconds;
 }
  // Offline exports keep the full-sample path. The live viewport uses StepTraceSample, which yields between bands.
 // False while the sample's program is still compiling in the background: nothing was traced and the caller retries on a later frame.
 public bool TraceSample(ReplayFrame frame,int maxBounces=5,CompositionSettings? composition=null,bool measureSkyCoverage=true)
   =>TraceSampleCore(frame,maxBounces,composition,false,measureSkyCoverage);
  bool TraceSampleCore(ReplayFrame frame,int maxBounces,CompositionSettings? composition,bool interactive,bool measureSkyCoverage=true)
 {
   using var effects=EffectSwitches.ForFrame(frame.TimeMs);
   if(interactive&&traceChunkFence!=IntPtr.Zero)
   {
    if(CompleteTraceChunk())return true;
    if(traceChunkFence!=IntPtr.Zero)return false;
   }
  if(interactive)traceInteractive=true;var sampleClock=Stopwatch.StartNew();static double Env(string name,double fallback)=>double.TryParse(Environment.GetEnvironmentVariable(name),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var v)?v:fallback;
  var lens=FocusTracking.Apply(composition??RenderSettings.CompositionAt(frame.TimeMs),frame.Camera,frame.SampleTimeMs);traceWhiteWorldAmount=lens.WhiteWorldAmount;
  if(TraceSamplesDone==0){traceAdaptiveSampling=!traceForceFixedSampling&&lens.AdaptiveSampling&&Environment.GetEnvironmentVariable("MVM_TRACE_ADAPTIVE_OFF")!="1";traceNoiseThreshold=double.TryParse(Environment.GetEnvironmentVariable("MVM_TRACE_NOISE"),System.Globalization.CultureInfo.InvariantCulture,out var noiseOverride)?noiseOverride:lens.NoiseThreshold;traceMinimumSamples=Math.Max(16,lens.MinimumSamples);}
   if(TraceConverged)return true;
  // A fixed render has no dependency on the adaptive estimator/reduction programs or targets.
  if(traceAdaptiveSampling){EnsureAdaptiveTargets();if(traceStatisticsProgram==0)traceStatisticsProgram=Program(TraceStatisticsShader);}
  var settings=LoadTraceSettings();var light=sourceLight??throw new InvalidOperationException(scene.SourceSha256==ReplayClip.ExpectedSceneSha256?"Path tracing needs the recovered source sun.":RenderSettings.TracingProblemOf(mapPack)??"Path tracing needs the light of the map.");
  var inRealm=RealmLit(frame);traceInRealm=inRealm;
  var atmosphere=sourceLight is not null&&Environment.GetEnvironmentVariable("MVM_ATMOSPHERE_OFF")!="1"?AtmosphereModel.Frame(lens,frame.TimeMs,sourceLight.SunDirectionNative,inRealm):AtmosphereFrame.Off;
  var shaft=inRealm?0f:(float)(Env("MVM_TRACE_SHAFTS",2e-5)*lens.ShaftAmount*(lens.CustomFog?(lens.FogEnabled?lens.FogDensity:0):1));var dust=inRealm?0f:(float)lens.DustAmount;
  var relight=lens.CustomLighting&&!inRealm&&Environment.GetEnvironmentVariable("MVM_RELIGHT_OFF")!="1";
  // Exports with sunbeams read sun visibility from the per-frame map (GpuTraceShaftMap.cs); otherwise the program is the exact-ray one.
  var shaftMap=ShaftMapWanted(shaft>0,Environment.GetEnvironmentVariable("MVM_TRACE_GLASS_SHADOWS")=="1",interactive,traceRegisterShadow,traceFastBvh);
  var features=new TraceFeatures(dust>0,shaft>0,TraceAtmosphereReachable(atmosphere),(float)lens.WhiteWorldAmount>0,ObjectLightCount(lens,frame.TimeMs)>0,relight,traceMaterialKinds,lens.LowNoiseSampling);
  var paint=SprayPaint.Build(lens,frame.TimeMs);
  var variantKey=new TraceVariantKey(TraceSamplingDefines+(SkyDomeLoaded?"#define MVM_SKY_DOME\n":"")+(paint.Any?"#define MVM_PAINT\n":"")+(tracePassAovs?"\n#define MVM_PASS_AOVS\n":"")+(traceAdaptiveSampling?"\n#define MVM_ADAPTIVE\n":"")+(shaftMap?"#define MVM_SHAFT_MAP\n":"")+TraceVariantSalt+TraceSeedSalt,TraceOffBits(features,Environment.GetEnvironmentVariable("MVM_TRACE_SPECIALIZE")!="0",tracePackedTriangles),features.LowNoise);
  if(WideTraceVariantForChecks)variantKey=variantKey with{Off=variantKey.Off&TracePackedOnlyBit};
  // A variant compile is not sampling: its GL-thread time stays out of SamplingMs and so out of the measured estimate.
  var compileBefore=traceCompileMs;var variant=TraceVariant(variantKey,interactive);if(variant is null)return false;
  if(interactive){traceChunkVariant=variant;if(traceVariants.TryGetValue(variantKey,out var exact)&&ReferenceEquals(exact,variant))PrepareWideTraceVariant(variantKey);}
  traceVariantDefines=variant.Defines;var activeTraceProgram=variant.Program;
  if(SkyDomeLoaded&&TraceSamplesDone==0&&traceChunkRow==0)DrawSkyDomeBackground(frame.Camera,measureSkyCoverage);
  GL.UseProgram(activeTraceProgram);int U(string n)=>TraceUniform(activeTraceProgram,n);
  GL.Uniform1(U("uWhiteWorldAmount"),(float)lens.WhiteWorldAmount);GL.Uniform1(U("uPlayersOver"),lens.WhiteWorldAmount>0&&lens.PlayerOverlap&&Environment.GetEnvironmentVariable("MVM_PLAYER_OVERLAP_OFF")!="1"?1:0);
  {var turf=FlowerBloom.TurfUniforms(FlowerBloom.Turf(BloomSettings(lens),frame.TimeMs));GL.Uniform1(U("uTurfCount"),turf.Count);GL.Uniform1(U("uTurfWorldMaterials"),worldMats);
   var blood=BloodFx.Uniforms(BloodFx.Active(lens,frame.TimeMs));GL.Uniform1(U("uBloodCount"),blood.Count);if(blood.Count>0){GL.Uniform4(U("uBloodA"),BloodFx.MaxDecals,blood.A);GL.Uniform4(U("uBloodB"),BloodFx.MaxDecals,blood.B);GL.Uniform4(U("uBloodLook"),1,BloodFx.Look(lens));GL.Uniform3(U("uBloodStain"),1,BloodFx.Stain(lens));GL.Uniform3(U("uBloodBase"),1,BloodFx.TracedBase(lens));}if(turf.Count>0)GL.Uniform4(U("uTurf"),FlowerBloom.MaxTurf,turf.Data);}
  {var waves=ColourWaves.Uniforms(ColourWaves.Active(lens,frame.TimeMs));GL.Uniform1(U("uWaveCount"),waves.Count);if(waves.Count>0){GL.Uniform4(U("uWaveA"),ColourWaves.MaxWaves,waves.A);GL.Uniform4(U("uWaveB"),ColourWaves.MaxWaves,waves.B);GL.Uniform3(U("uWaveGlowColor"),ColourWaves.GlowColor[0],ColourWaves.GlowColor[1],ColourWaves.GlowColor[2]);}}
  GL.Uniform1(U("uWhiteWorldShadowDepthOffset"),(float)lens.WhiteWorldShadowDepthOffset);
  GL.Uniform1(U("uWhiteWorldReflectionAmount"),(float)lens.WhiteWorldReflectionAmount);
  GL.Uniform1(U("uWhiteWorldReflectionSoftness"),(float)lens.WhiteWorldReflectionSoftness);
  GL.Uniform1(U("uBloodWhiteWorld"),BloodFx.WhiteWorldOff?0:1);
  LastTracePaintFrame=paint;if(paint.Any){PreparePaint(paint);GL.UseProgram(activeTraceProgram);SetPaintUniforms(U,paint);GL.Uniform1(U("uPaintPixel"),(float)(2*Math.Tan(frame.Camera.Fov*Math.PI/360)/traceW));}
  GL.Uniform1(U("uWhiteReflectFix"),Environment.GetEnvironmentVariable("MVM_WHITE_REFLECT_TRACE_FIX_OFF")!="1"?1:0);
  if(SkyDomeLoaded){GL.ActiveTexture(TextureUnit.Texture8);GL.BindTexture(TextureTarget.Texture2D,skyDomeBgTex);GL.ActiveTexture(TextureUnit.Texture0);GL.Uniform1(U("uSkyDomeBg"),8);}
  var pose=frame.Camera;var basis=NativeStage.CameraBasis(pose);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var tanH=Math.Tan(pose.Fov*Math.PI/360);var tanV=tanH*traceH/traceW;
  GL.Uniform1(U("uRealmLighting"),inRealm?1:0);
  GL.Uniform2(U("uSize"),traceW,traceH);GL.Uniform1(U("uSample"),(uint)TraceSamplesDone);GL.Uniform1(U("uMaxBounces"),maxBounces);
  if(traceAdaptiveSampling){GL.Uniform1(U("uNoiseThreshold"),(float)traceNoiseThreshold);GL.Uniform1(U("uTransportEvents"),float.TryParse(Environment.GetEnvironmentVariable("MVM_TRACE_TRANSPORT_EVENTS"),System.Globalization.CultureInfo.InvariantCulture,out var transportOverride)?transportOverride:4f);GL.Uniform1(U("uMinimumSamples"),traceMinimumSamples);var bg=new[]{191f/255,203f/255,208f/255}.Select(c=>(float)(c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4))).ToArray();GL.Uniform3(U("uBackgroundLinear"),bg[0],bg[1],bg[2]);GL.Uniform1(U("uAdaptiveExposure"),(float)Math.Pow(2,lens.ExposureEv));}
  GL.Uniform3(U("uEye"),(float)pose.X,(float)pose.Y,(float)pose.Z);GL.Uniform3(U("uForward"),(float)basis.Forward.X,(float)basis.Forward.Y,(float)basis.Forward.Z);GL.Uniform3(U("uRight"),(float)right.X,(float)right.Y,(float)right.Z);GL.Uniform3(U("uUp"),(float)basis.Up.X,(float)basis.Up.Y,(float)basis.Up.Z);
  GL.Uniform1(U("uTanH"),(float)tanH);GL.Uniform1(U("uTanV"),(float)tanV);
  var fstop=composition is null&&double.TryParse(Environment.GetEnvironmentVariable("MVM_TRACE_FSTOP"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var fs)?fs:lens.DepthOfField?lens.ApertureFStop:0;
   if(TraceSamplesDone==1&&fstop>0&&traceChunkRow==0)
  {
   // focus on the screen centre: first-sample depth there (pinhole), else 10 m
   var px=new float[4];GL.GetTextureSubImage(auxTex,0,traceW/2,traceH/2,0,1,1,1,GlPixelFormat.Rgba,PixelType.Float,16,px);var hitPx=new float[4];GL.GetTextureSubImage(aux2Tex,0,traceW/2,traceH/2,0,1,1,1,GlPixelFormat.Rgba,PixelType.Float,16,hitPx);
   RequireTraceCommand("focus depth readback");
   TraceFocusCm=composition is null&&double.TryParse(Environment.GetEnvironmentVariable("MVM_TRACE_FOCUS_CM"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var fc)?fc:!lens.AutoFocus?lens.FocusDistanceCm:hitPx[3]>0?px[3]/hitPx[3]:1000;
   TraceLensRadiusCm=LookLens.ApertureRadiusCm(pose.Fov,fstop,lens.BlurStrength);
  }
  if(TraceSamplesDone==0){TraceFocusCm=0;TraceLensRadiusCm=0;}
  GL.Uniform1(U("uLensRadius"),fstop>0&&TraceSamplesDone>0?(float)TraceLensRadiusCm:0f);GL.Uniform1(U("uFocus"),(float)Math.Max(TraceFocusCm,10));
  var skyScale=Env("MVM_TRACE_SKY_SCALE",1)*(lens.CustomLighting?lens.SkyIntensity:1);var sunScale=Env("MVM_TRACE_SUN_SCALE",1)*(lens.CustomLighting?lens.SunIntensity:1);settings=settings with{SunIndirect=Env("MVM_TRACE_SUN_INDIRECT",settings.SunIndirect),SkyIndirect=Env("MVM_TRACE_SKY_INDIRECT",settings.SkyIndirect)};
  string? look=null;// Warm/cold now share the viewport/final composition grade; explicit light-tint environment overrides still work.
  string? Preset(string name)=>look switch{"warm"=>name switch{"MVM_TRACE_SUN_TINT"=>"1.55,0.9,0.42","MVM_TRACE_SKY_TINT"=>"1.3,0.98,0.66","MVM_TRACE_FOG_TINT"=>"1.7,1.0,0.5",_=>null},"cold"=>name switch{"MVM_TRACE_SUN_TINT"=>"0.75,0.95,1.35","MVM_TRACE_SKY_TINT"=>"0.8,0.95,1.25","MVM_TRACE_FOG_TINT"=>"0.85,1,1.2",_=>null},_=>null};
  (double R,double G,double B) Tint(string name){var v=(Environment.GetEnvironmentVariable(name)??Preset(name))?.Split(',').Select(x=>double.Parse(x,System.Globalization.CultureInfo.InvariantCulture)).ToArray();if(v is not {Length:3})return (1,1,1);var l=.2126*v[0]+.7152*v[1]+.0722*v[2];return (v[0]/l,v[1]/l,v[2]/l);}
  var sunT=Tint("MVM_TRACE_SUN_TINT");var customTint=EnvironmentSunTint(lens);sunT=(sunT.R*customTint.R,sunT.G*customTint.G,sunT.B*customTint.B);var skyT=Tint("MVM_TRACE_SKY_TINT");var fogT=Tint("MVM_TRACE_FOG_TINT");
  {var fxb=DismissFxForRender()?.Brightness??new(0,2000,1,1);GL.Uniform4(U("uFxBright"),fxb.X,fxb.Y,fxb.Z,fxb.W);}GL.Uniform1(U("uShaft"),shaft);GL.Uniform1(U("uShaftGain"),(float)ShaftGain(lens.ShaftAmount));GL.Uniform1(U("uShaftG"),(float)Env("MVM_TRACE_SHAFTS_G",lens.ShaftScatter));GL.Uniform1(U("uShaftMax"),(float)Env("MVM_TRACE_SHAFTS_MAX",lens.ShaftRangeM*100));
  GL.Uniform1(U("uDust"),dust);GL.Uniform1(U("uDustCell"),40f);GL.Uniform1(U("uDustRadius"),(float)(lens.DustSizeMm/20));GL.Uniform1(U("uDustRange"),(float)(lens.DustRangeM*100));GL.Uniform1(U("uDustGain"),(float)lens.DustBrightness);GL.Uniform1(U("uDustTime"),(float)(frame.TimeMs/1000d%10000));{var flow=lens.DustFlowAt(frame.TimeMs/1000d%10000);GL.Uniform3(U("uDustFlow"),(float)flow.X,(float)flow.Y,(float)flow.Z);GL.Uniform1(U("uDustRate"),(float)lens.DustSwayRate);}GL.Uniform1(U("uSmkTime"),(float)(frame.TimeMs/1000d%10000));
  var cullSign=Environment.GetEnvironmentVariable("MVM_TRACE_CULL_FLIP")=="1"?-1f:1f;GL.Uniform1(U("uCullSign"),cullSign);
  GL.Uniform1(U("uGather"),inRealm||lens.CustomLighting||Environment.GetEnvironmentVariable("MVM_TRACE_GI")=="path"?0:1);GL.Uniform1(U("uLightmapAtlas"),5);GL.Uniform1(U("uLightmapCoef"),6);GL.Uniform1(U("uLightmapFill"),Environment.GetEnvironmentVariable("MVM_LIGHTMAP_EDGE_OFF")=="1"?0:1);
  GL.ActiveTexture(TextureUnit.Texture5);GL.BindTexture(TextureTarget.Texture2D,lightmapAtlas);GL.ActiveTexture(TextureUnit.Texture6);GL.BindTexture(TextureTarget.Texture2D,lightmapCoef);GL.ActiveTexture(TextureUnit.Texture0);
  // Relight: a custom sun keeps the hybrid bake (bounce, sky, lamps) minus the recorded sun's own share. MVM_RELIGHT_OFF=1 = old pure path.
  var gi=Environment.GetEnvironmentVariable("MVM_TRACE_GI");GL.Uniform1(U("uHybrid"),!inRealm&&(!lens.CustomLighting||relight)&&(gi is null or "" or "hybrid")?1:0);GL.Uniform1(U("uRelight"),relight?1:0);GL.Uniform1(U("uBakeKeep"),(float)lens.BakedBounce);
  GL.Uniform1(U("uRelightSeam"),Environment.GetEnvironmentVariable("MVM_RELIGHT_SEAM_OFF")=="1"?0:Environment.GetEnvironmentVariable("MVM_RELIGHT_SEAM_REACH_OFF")=="1"?1:Environment.GetEnvironmentVariable("MVM_RELIGHT_DIP_OFF")=="1"?2:Environment.GetEnvironmentVariable("MVM_RELIGHT_SKY_OFF")=="1"?3:4);
  GL.Uniform1(U("uGlassShadows"),Environment.GetEnvironmentVariable("MVM_TRACE_GLASS_SHADOWS")=="1"?1:0);
  GL.Uniform1(U("uBakedOnly"),!inRealm&&!lens.CustomLighting&&Environment.GetEnvironmentVariable("MVM_TRACE_GI")=="baked-only"?1:0);
  GL.Uniform3(U("uBakeTint"),(float)skyT.R,(float)skyT.G,(float)skyT.B);GL.Uniform1(U("uDynRoot"),WideActive?dynWideRoot:dynRoot);
  GL.Uniform1(U("uWorldRoot"),WideActive?worldWideRoot:worldTraceRoot);if(WideActive)GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,WideBinding,traceWideNodes);
  GL.Uniform1(U("uPackedTriangles"),tracePackedTriangles?1:0);
  GL.Uniform1(U("uShaftOnly"),Environment.GetEnvironmentVariable("MVM_TRACE_SHAFTS_ONLY")=="1"?1:0);
  GL.Uniform1(U("uDebugGrey"),Environment.GetEnvironmentVariable("MVM_TRACE_DEBUG_GREY")=="1"?1:0);
  var sun=EnvironmentSunDirection(lens,light.SunDirectionNative);GL.Uniform3(U("uSunDir"),(float)sun.X,(float)sun.Y,(float)sun.Z);
  var nativeSun=light.SunDirectionNative;var nativeTint=Tint("MVM_TRACE_SUN_TINT");GL.Uniform3(U("uNativeSunDir"),(float)nativeSun.X,(float)nativeSun.Y,(float)nativeSun.Z);GL.Uniform3(U("uNativeSunRadiance"),(float)(nativeTint.R*Env("MVM_TRACE_SUN_SCALE",1)*settings.SunIntensity*settings.SunColor.R),(float)(nativeTint.G*Env("MVM_TRACE_SUN_SCALE",1)*settings.SunIntensity*settings.SunColor.G),(float)(nativeTint.B*Env("MVM_TRACE_SUN_SCALE",1)*settings.SunIntensity*settings.SunColor.B));
  var sourceSunScale=inRealm&&!lens.CustomLighting?0:sunScale;
  GL.Uniform3(U("uSunRadiance"),(float)(sunT.R*sourceSunScale*settings.SunIntensity*settings.SunColor.R),(float)(sunT.G*sourceSunScale*settings.SunIntensity*settings.SunColor.G),(float)(sunT.B*sourceSunScale*settings.SunIntensity*settings.SunColor.B));
  GL.Uniform1(U("uSunCos"),(float)Math.Cos((lens.CustomLighting?lens.SunAngularSize:settings.SunAngleDeg)*.5*Math.PI/180));GL.Uniform1(U("uSunIndirect"),(float)settings.SunIndirect);GL.Uniform1(U("uSkyIndirect"),(float)settings.SkyIndirect);GL.Uniform1(U("uEmissiveScale"),1f);
  // Realm lighting is reconstructed from its emissive surfaces with a neutral
  // fallback environment, never Pearl's sky capture, lamps or baked irradiance.
  var skyR=inRealm?(.65f,.65f,.75f):SourceLightmaps.SkyRadiance(mapPack!);GL.Uniform3(U("uSkyLinear"),(float)(skyT.R*skyScale*skyR.Item1),(float)(skyT.G*skyScale*skyR.Item2),(float)(skyT.B*skyScale*skyR.Item3));GL.ActiveTexture(TextureUnit.Texture4);GL.BindTexture(TextureTarget.TextureCubeMap,skyCubeTexture);GL.Uniform1(U("uSkyCube"),4);GL.ActiveTexture(TextureUnit.Texture0);
  SetTraceAtmosphere(activeTraceProgram,frame,atmosphere);
  SetObjectLights(activeTraceProgram,lens,frame.TimeMs,traceScreens);
  var fogOn=sourceFog is not null&&(!lens.CustomFog||lens.FogEnabled)&&Environment.GetEnvironmentVariable("MVM_SOURCE_FOG_OFF")!="1"&&(lens.CustomFog||!inRealm);GL.Uniform1(U("uFog"),fogOn?1:0);
  SheetLight(lens);traceSheets=(pose,frame.TimeMs,fogOn?EnvironmentFog(lens,sourceFog!):null,inRealm?0:1-lens.WhiteWorldAmount);
  if(fogOn){var fog=EnvironmentFog(lens,sourceFog!);double density=fog.Density/1000,falloff=fog.HeightFalloff/1000;GL.Uniform1(U("uFogCollapsed"),(float)(density*Math.Pow(2,-Math.Max(-127,falloff*(pose.Z-fog.FogHeightCm)))));GL.Uniform1(U("uFogDensity"),(float)density);GL.Uniform1(U("uFogFalloff"),(float)falloff);GL.Uniform1(U("uFogStart"),(float)fog.StartDistanceCm);GL.Uniform1(U("uFogHeight"),(float)fog.FogHeightCm);GL.Uniform1(U("uFogMinOpacity"),(float)(1-fog.MaxOpacity));GL.Uniform3(U("uFogColorLinear"),(float)(fogT.R*fog.InscatteringLinear.R),(float)(fogT.G*fog.InscatteringLinear.G),(float)(fogT.B*fog.InscatteringLinear.B));GL.Uniform3(U("uFogDirLinear"),(float)(sunT.R*fog.DirectionalLinear.R),(float)(sunT.G*fog.DirectionalLinear.G),(float)(sunT.B*fog.DirectionalLinear.B));}
  GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,0,traceNodes);GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,1,traceVerts);GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,2,traceTris);GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,3,traceMats);GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,4,traceLamps);GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,5,traceCells);GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,6,traceLampIndex);
  GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,7,traceIntersections);GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,9,traceMatGroups);if(tracePassAovs)GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,8,tracePassAov);
  GL.Uniform3(U("uGridMin"),gridMin.X,gridMin.Y,gridMin.Z);GL.Uniform1(U("uCell"),LampCellCm);GL.Uniform3(U("uGridDim"),gridDim.X,gridDim.Y,gridDim.Z);GL.Uniform1(U("uLamps"),inRealm||Environment.GetEnvironmentVariable("MVM_TRACE_LAMPS_OFF")=="1"?0:1);ApplyNightLamps(activeTraceProgram);
  GL.BindImageTexture(0,accumTex,0,false,0,TextureAccess.ReadWrite,SizedInternalFormat.Rgba32f);GL.BindImageTexture(1,accumBgTex,0,false,0,TextureAccess.ReadWrite,SizedInternalFormat.Rgba32f);GL.BindImageTexture(3,auxTex,0,false,0,TextureAccess.ReadWrite,SizedInternalFormat.Rgba32f);GL.BindImageTexture(4,aux2Tex,0,false,0,TextureAccess.ReadWrite,SizedInternalFormat.Rgba32f);GL.BindImageTexture(6,primaryAdditiveTex,0,false,0,TextureAccess.ReadWrite,SizedInternalFormat.Rgba32f);
  if(traceAdaptiveSampling){GL.BindImageTexture(5,sampleCountsTex,0,false,0,TextureAccess.ReadWrite,SizedInternalFormat.R32f);GL.BindImageTexture(7,varianceTex,0,false,0,TextureAccess.ReadWrite,SizedInternalFormat.Rgba32f);}
  if(shaftMap)
  {
   var radii=ShaftMapRadii(Env("MVM_TRACE_SHAFTS_MAX",lens.ShaftRangeM*100),fstop>0?LookLens.ApertureRadiusCm(pose.Fov,fstop,lens.BlurStrength):0);
   if(TraceSamplesDone==0&&!BuildShaftMap(variantKey,activeTraceProgram,new((float)pose.X,(float)pose.Y,(float)pose.Z),new((float)sun.X,(float)sun.Y,(float)sun.Z),radii,cullSign)){GL.UseProgram(program);return false;}
   GL.Uniform1(U("uShaftMapN"),shaftMapSize);GL.Uniform4(U("uShaftMapR"),radii[0],radii[1],radii[2],radii[3]);GL.BindImageTexture(2,shaftMapTex,0,false,0,TextureAccess.ReadWrite,SizedInternalFormat.R32f);
  }
  const int Band=180;
  if(traceSampleQuery==0)traceSampleQuery=GL.GenQuery();GL.BeginQuery(QueryTarget.TimeElapsed,traceSampleQuery);
   if(interactive)
   {
    traceChunkEnd=Math.Min(traceH,traceChunkRow+traceChunkRows);
    GL.Uniform1(U("uRowOffset"),traceChunkRow);GL.Uniform1(U("uRowEnd"),traceChunkEnd);
    GL.DispatchCompute((traceW+7)/8,(traceChunkEnd-traceChunkRow+7)/8,1);traceDispatches++;
    GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit);GL.EndQuery(QueryTarget.TimeElapsed);
    traceChunkFence=GL.FenceSync(SyncCondition.SyncGpuCommandsComplete,WaitSyncFlags.None);GL.Flush();
    GL.UseProgram(program);traceSamplingMs+=sampleClock.Elapsed.TotalMilliseconds-(traceCompileMs-compileBefore);return false;
   }
  for(var row=0;row<traceH;row+=Band){GL.Uniform1(U("uRowOffset"),row);GL.Uniform1(U("uRowEnd"),Math.Min(traceH,row+Band));GL.DispatchCompute((traceW+7)/8,(Math.Min(Band,traceH-row)+7)/8,1);traceDispatches++;}
  // Bands touch disjoint pixels. A single barrier between samples preserves image dependencies;
  // six full GPU drains per 1080p sample previously discarded useful driver scheduling overlap.
  GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit);GL.EndQuery(QueryTarget.TimeElapsed);
  // Double-buffered: this sample is submitted, then the previous one is awaited, so the GPU always has the next sample queued while
  // the CPU sets up uniforms. GL orders every later read (statistics, resolve) after these dispatches. MVM_TRACE_SAMPLE_FINISH=1 = old.
  var waitClock=Stopwatch.StartNew();if(Environment.GetEnvironmentVariable("MVM_TRACE_SAMPLE_FINISH")=="1")GL.Finish();else GL.Flush();DrainTraceSampleQuery();traceSynchronizationMs+=waitClock.Elapsed.TotalMilliseconds;traceSynchronizations++;
  RequireTraceCommand("path-tracing samples");tracePendingQuery=traceSampleQuery;traceSampleQuery=traceSpareQuery!=0?traceSpareQuery:GL.GenQuery();traceSpareQuery=0;
  TraceSamplesDone++;if(traceAdaptiveSampling&&TraceSamplesDone%32==0)ReadAdaptiveStatistics();GL.UseProgram(program);
  traceSamplingMs+=sampleClock.Elapsed.TotalMilliseconds-(traceCompileMs-compileBefore);
   return true;
 }
 // The sky dome for the trace camera at trace size: linear unfogged emission, eye distance in alpha (0 = no dome). Raster rows run bottom-up,
 // so the trace reads row uSize.y-1-y. The tracer fogs it with its own fog at that distance, like a surface hit.
 int skyDomeBgTex,skyDomeBgFbo,skyDomeBgDepth,skyDomeBgW,skyDomeBgH;
 internal int LastSkyDomeBackgroundPixels {get;private set;}
 internal void RefreshTraceSkyDome(CameraPose pose,bool measureCoverage=false){if(SkyDomeLoaded)DrawSkyDomeBackground(pose,measureCoverage);}
 void DrawSkyDomeBackground(CameraPose pose,bool measureCoverage=true)
 {
  if(skyDomeBgTex==0||skyDomeBgW!=traceW||skyDomeBgH!=traceH)
  {
   if(skyDomeBgTex!=0)GL.DeleteTexture(skyDomeBgTex);if(skyDomeBgDepth!=0){GL.DeleteRenderbuffer(skyDomeBgDepth);skyDomeBgDepth=0;}if(skyDomeBgFbo==0)skyDomeBgFbo=GL.GenFramebuffer();
   skyDomeBgTex=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,skyDomeBgTex);GL.TexStorage2D(TextureTarget2d.Texture2D,1,SizedInternalFormat.Rgba32f,traceW,traceH);RequireTraceTextureStorage(skyDomeBgTex,traceW,traceH,"sky background");
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);
   (skyDomeBgW,skyDomeBgH)=(traceW,traceH);
   if(SkyDomeParts>1)
   {
    GL.GetInteger(GetPName.RenderbufferBinding,out var priorRenderbuffer);skyDomeBgDepth=GL.GenRenderbuffer();
    try{GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,skyDomeBgDepth);GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.DepthComponent24,traceW,traceH);}
    finally{GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,priorRenderbuffer);}
   }
  }
  GL.GetInteger(GetPName.DrawFramebufferBinding,out int previousDraw);GL.GetInteger(GetPName.ReadFramebufferBinding,out int previousRead);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);
  try
  {
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,skyDomeBgFbo);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,skyDomeBgTex,0);
   GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,RenderbufferTarget.Renderbuffer,skyDomeBgDepth);
   if(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("Sky dome background target is incomplete.");
   GL.Viewport(0,0,traceW,traceH);GL.ClearColor(0,0,0,0);GL.Clear(ClearBufferMask.ColorBufferBit);if(Environment.GetEnvironmentVariable("MVM_SKY_DOME_OFF")!="1")DrawSkyDome(pose,traceW,traceH,2);
   if(measureCoverage){var rgba=new float[traceW*traceH*4];GL.ReadPixels(0,0,traceW,traceH,GlPixelFormat.Rgba,PixelType.Float,rgba);RequireTraceCommand("sky background readback");var covered=0;for(var i=3;i<rgba.Length;i+=4)if(rgba[i]>0)covered++;LastSkyDomeBackgroundPixels=covered;}
  }
  finally{GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,previousDraw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,previousRead);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);}
 }
 public bool TraceDenoised {get;private set;}
 public byte[] ResolveTrace(CompositionSettings? composition=null)=>(byte[])ResolveTraceCore(composition,FrameDepth.Display8,false);
 // Deep exports: Display16 runs the same resolve into a 16-bit image (optionally straight foreground + sky coverage alpha);
 // SceneLinear returns the half-float HDR buffer (exposure applied) before bloom, tonemapping and grading.
 public DeepFrame ResolveTraceDeep(CompositionSettings? composition,FrameDepth depth,bool transparentSky)=>depth==FrameDepth.Display8?throw new ArgumentOutOfRangeException(nameof(depth)):(DeepFrame)ResolveTraceCore(composition,depth,transparentSky);
 double traceWhiteWorldAmount;(CameraPose Pose,double TimeMs,SourceFog.Fog? Fog,double Amount) traceSheets;
 // MVM_TRACE_DUMP_BUFFERS=<new dir>: development only (denoiser research). The raw accumulation buffers as little-endian float32 files, bottom row first.
 void DumpTraceBuffers(string directory)
 {
  if(Directory.Exists(directory))throw new IOException("Trace buffer dump folder must be new.");Directory.CreateDirectory(directory);
  void Save(string name,int texture,GlPixelFormat format,int channels)
  {if(texture==0)return;var data=new float[traceW*traceH*channels];GL.BindTexture(TextureTarget.Texture2D,texture);GL.GetTexImage(TextureTarget.Texture2D,0,format,PixelType.Float,data);var bytes=new byte[data.Length*4];System.Buffer.BlockCopy(data,0,bytes,0,bytes.Length);File.WriteAllBytes(Path.Combine(directory,name+".f32"),bytes);}
  Save("accum",accumTex,GlPixelFormat.Rgba,4);Save("accum-bg",accumBgTex,GlPixelFormat.Rgba,4);Save("aux",auxTex,GlPixelFormat.Rgba,4);Save("aux2",aux2Tex,GlPixelFormat.Rgba,4);Save("additive",primaryAdditiveTex,GlPixelFormat.Rgba,4);
  if(traceAdaptiveSampling)Save("sample-counts",sampleCountsTex,GlPixelFormat.Red,1);
  File.WriteAllText(Path.Combine(directory,"buffers.json"),System.Text.Json.JsonSerializer.Serialize(new{Width=traceW,Height=traceH,Samples=TraceSamplesDone,Adaptive=traceAdaptiveSampling,Exposure=LightmapExposure}));
 }
 object ResolveTraceCore(CompositionSettings? composition,FrameDepth depth,bool transparentSky)
 {
  DrainTraceSampleQuery();var resolveClock=Stopwatch.StartNew();
  if(traceAdaptiveSampling)ReadAdaptiveStatistics();
  if(Environment.GetEnvironmentVariable("MVM_TRACE_DUMP_BUFFERS") is {Length:>0} dump)DumpTraceBuffers(dump);
  TraceDenoised=Environment.GetEnvironmentVariable("MVM_TRACE_DENOISE")!="0";var gx=(traceW+7)/8;var gy=(traceH+7)/8;var finalDemod=0;
  if(TraceDenoised)
  {
   EnsureDenoiserTargets();
   GL.UseProgram(prepProgram);GL.Uniform2(GL.GetUniformLocation(prepProgram,"uSize"),traceW,traceH);GL.Uniform1(GL.GetUniformLocation(prepProgram,"uSamples"),(float)TraceSamplesDone);
   GL.Uniform1(TraceUniform(prepProgram,"uAdaptive"),traceAdaptiveSampling?1:0);GL.BindImageTexture(7,traceAdaptiveSampling?sampleCountsTex:0,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.R32f);
   GL.BindImageTexture(0,accumTex,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);GL.BindImageTexture(1,accumBgTex,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);GL.BindImageTexture(3,auxTex,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);GL.BindImageTexture(4,aux2Tex,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);
   GL.BindImageTexture(5,demodTex,0,false,0,TextureAccess.WriteOnly,SizedInternalFormat.Rgba32f);GL.BindImageTexture(6,geomTex,0,false,0,TextureAccess.WriteOnly,SizedInternalFormat.Rgba32f);
   GL.DispatchCompute(gx,gy,1);GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit);
   GL.UseProgram(atrousProgram);GL.Uniform2(GL.GetUniformLocation(atrousProgram,"uSize"),traceW,traceH);var a=demodTex;var b=demod2Tex;
   for(var i=0;i<5;i++)
   {
    GL.Uniform1(GL.GetUniformLocation(atrousProgram,"uStep"),1<<i);GL.BindImageTexture(5,a,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);GL.BindImageTexture(6,geomTex,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);GL.BindImageTexture(7,b,0,false,0,TextureAccess.WriteOnly,SizedInternalFormat.Rgba32f);
    GL.DispatchCompute(gx,gy,1);GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit);(a,b)=(b,a);
   }
   finalDemod=a;
  }
  var whiteWorld=composition?.WhiteWorldAmount??traceWhiteWorldAmount;
  var bgLin=new[]{191f/255,203f/255,208f/255}.Select(c=>WhiteWorldBackground((float)(c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4)),whiteWorld)).ToArray();
  // The map's light sheets and water lie over what the camera's rays met; they are drawn once per picture, so they add no noise.
  // Something that bends what lies behind it needs that first, so the picture is then put together twice.
  void Together(float sheets)
  {
   GL.UseProgram(hdrProgram);int Hu(string n)=>GL.GetUniformLocation(hdrProgram,n);GL.Uniform1(Hu("uSheets"),9);GL.Uniform1(Hu("uSheetsAmount"),sheets);GL.ActiveTexture(TextureUnit.Texture9);GL.BindTexture(TextureTarget.Texture2D,sheets>0?surfaceTex:0);GL.Uniform1(Hu("uThrough"),8);GL.ActiveTexture(TextureUnit.Texture8);GL.BindTexture(TextureTarget.Texture2D,sheets>0?surfaceThroughTex:0);GL.ActiveTexture(TextureUnit.Texture0);
   // Scene-linear frames leave here, so they take the nearsight in this pass; display frames take it after the tonemap.
   NearsightUniforms(hdrProgram,depth==FrameDepth.SceneLinear?traceBlind:default,true);
   GL.Uniform1(Hu("uAdaptive"),traceAdaptiveSampling?1:0);GL.BindImageTexture(7,traceAdaptiveSampling?sampleCountsTex:0,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.R32f);
   GL.Uniform2(Hu("uSize"),traceW,traceH);GL.Uniform1(Hu("uSamples"),(float)TraceSamplesDone);GL.Uniform1(Hu("uExposure"),LightmapExposure);GL.Uniform1(Hu("uDenoised"),TraceDenoised?1:0);GL.Uniform3(Hu("uBackgroundLinear"),bgLin[0],bgLin[1],bgLin[2]);GL.Uniform1(Hu("uAtmSkyBg"),traceAtmosphereSky?1:0);
   GL.BindImageTexture(0,accumTex,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);GL.BindImageTexture(1,accumBgTex,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);GL.BindImageTexture(3,auxTex,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);GL.BindImageTexture(5,TraceDenoised?finalDemod:0,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);GL.BindImageTexture(6,primaryAdditiveTex,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);GL.BindImageTexture(2,hdrTex,0,false,0,TextureAccess.WriteOnly,SizedInternalFormat.Rgba16f);
   GL.DispatchCompute(gx,gy,1);GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit|MemoryBarrierFlags.TextureFetchBarrierBit);
   RequireTraceCommand("HDR resolve");
  }
  var sheets=PaintTraceSheets(()=>Together(0));Together(sheets);
  GL.BindTexture(TextureTarget.Texture2D,hdrTex);GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
  RequireTraceCommand("HDR mipmaps");
  if(depth==FrameDepth.SceneLinear)
  {
   // hdr = mix(radiance·exposure, background, f) + additive cards, alpha f = sky fraction. Opaque: as stored, alpha 1. Transparent sky:
   // premultiplied foreground (minus the flat background share), alpha 1 − f; over the background it reproduces the opaque buffer.
   var hdr=new float[traceW*traceH*4];GL.BindTexture(TextureTarget.Texture2D,hdrTex);GL.GetTexImage(TextureTarget.Texture2D,0,GlPixelFormat.Rgba,PixelType.Float,hdr);GL.UseProgram(program);
   RequireTraceCommand("scene-linear image readback");RecordTraceReadback(hdr,1,"scene-linear",false);
   for(var i=0;i<hdr.Length;i+=4){var f=Math.Clamp(hdr[i+3],0f,1f);if(transparentSky){for(var c=0;c<3;c++)hdr[i+c]=Math.Max(0f,hdr[i+c]-bgLin[c]*f);hdr[i+3]=1-f;}else hdr[i+3]=1;}
   traceResolveMs+=resolveClock.Elapsed.TotalMilliseconds;return DeepFrame.SceneLinear(hdr,traceW,traceH,transparentSky);
  }
  var deep=depth==FrameDepth.Display16;
  if(deep&&resolve16Program==0)resolve16Program=Program(Resolve16Source(traceTonemapSource??throw new InvalidOperationException("The path tracer is not initialized.")));
  if(deep&&out16Tex==0){out16Tex=GL.GenTexture();try{GL.BindTexture(TextureTarget.Texture2D,out16Tex);GL.TexStorage2D(TextureTarget2d.Texture2D,1,SizedInternalFormat.Rgba16,traceW,traceH);RequireTraceTextureStorage(out16Tex,traceW,traceH,"16-bit display resolve");}catch{GL.DeleteTexture(out16Tex);out16Tex=0;throw;}}
  var resolver=deep?resolve16Program:resolveProgram;
  GL.UseProgram(resolver);int U(string n)=>GL.GetUniformLocation(resolver,n);GL.Uniform1(U("uSheets"),9);GL.Uniform1(U("uThrough"),8);GL.Uniform1(U("uSheetsAmount"),sheets);
  GL.Uniform1(U("uAdaptive"),traceAdaptiveSampling?1:0);GL.BindImageTexture(7,traceAdaptiveSampling?sampleCountsTex:0,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.R32f);
  // Explicit composition owns bloom once, in the common final grade. Legacy diagnostic
  // calls may still request their historical resolve bloom through the environment.
  var bloom=composition is not null?0:double.TryParse(Environment.GetEnvironmentVariable("MVM_TRACE_BLOOM"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var bl)?bl:0.25;
  GL.ActiveTexture(TextureUnit.Texture7);GL.BindTexture(TextureTarget.Texture2D,hdrTex);GL.ActiveTexture(TextureUnit.Texture0);GL.Uniform1(U("uHdr"),7);GL.Uniform1(U("uBloom"),(float)bloom);GL.Uniform1(U("uMaxLod"),(float)(hdrLevels-1));GL.Uniform3(U("uBackgroundLinear"),bgLin[0],bgLin[1],bgLin[2]);
  GL.Uniform2(U("uSize"),traceW,traceH);GL.Uniform3(U("uBackground"),WhiteWorldBackground(191f/255,whiteWorld),WhiteWorldBackground(203f/255,whiteWorld),WhiteWorldBackground(208f/255,whiteWorld));GL.Uniform1(U("uAtmSkyBg"),traceAtmosphereSky?1:0);GL.Uniform1(U("uSamples"),(float)TraceSamplesDone);GL.Uniform1(U("uExposure"),LightmapExposure);
  if(deep)GL.Uniform1(U("uStraight"),transparentSky?1:0);
  NearsightUniforms(resolver,traceBlind,false);GL.BindImageTexture(3,auxTex,0,false,0,TextureAccess.ReadOnly,SizedInternalFormat.Rgba32f);
  GL.BindImageTexture(2,deep?out16Tex:outTex,0,false,0,TextureAccess.WriteOnly,deep?SizedInternalFormat.Rgba16:SizedInternalFormat.Rgba8);
  GL.DispatchCompute((traceW+7)/8,(traceH+7)/8,1);GL.MemoryBarrier(MemoryBarrierFlags.TextureUpdateBarrierBit|MemoryBarrierFlags.ShaderImageAccessBarrierBit);
  RequireTraceCommand("display resolve");
  if(deep){var d=new ushort[traceW*traceH*4];GL.BindTexture(TextureTarget.Texture2D,out16Tex);GL.GetTexImage(TextureTarget.Texture2D,0,GlPixelFormat.Rgba,PixelType.UnsignedShort,d);GL.UseProgram(program);RequireTraceCommand("16-bit display image readback");RecordTraceReadback(d,ushort.MaxValue,"display-16",!transparentSky);traceResolveMs+=resolveClock.Elapsed.TotalMilliseconds;return DeepFrame.Display(d,traceW,traceH,transparentSky);}
  var pixels=new byte[traceW*traceH*4];GL.BindTexture(TextureTarget.Texture2D,outTex);GL.GetTexImage(TextureTarget.Texture2D,0,GlPixelFormat.Rgba,PixelType.UnsignedByte,pixels);GL.UseProgram(program);
  RequireTraceCommand("8-bit display image readback");RecordTraceReadback(pixels,byte.MaxValue,"display-8",true);
  traceResolveMs+=resolveClock.Elapsed.TotalMilliseconds;
  return pixels;
 }
}
