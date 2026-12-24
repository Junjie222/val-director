using OpenTK.Graphics.OpenGL4;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// Native smoke looks on the GPU (FX mode 4; parameters from NativeSmoke.cs). One GLSL translation is shared by the raster fragment shader
// and the path tracer (SMK = texture() / textureLod(,0); LUTs always at their base level), so both outputs read the same native textures and
// parameters. Shells (masked or opaque materials) are unlit and depth-writing; a masked shell discards below its native OpacityMaskClipValue.
// Translucent layers (BLEND_TranslucentGreyTransmittance) add their emission and scale the scene behind by (1 - opacity): the tracer
// composites in linear HDR, and the raster composites each layer the same way against a copy of the pixels behind it (SmokeRasterGlsl), so
// raster and traced frames agree pixel by pixel (MVM_SMOKE_LINEAR_BLEND_OFF=1 = the earlier display-space blend). Shells terminate traced
// paths as emitters (no shadows: particle components cast none by default). Per-part slot 9 holds the particle DynamicParameter values the
// material graph itself names (bundle dynamic_names). The combinations below are reconstructions (the graphs are not exported). The native
// values are the parameters, switches and textures; the blend weights, thresholds and remaps that combine them are authored, not native
// (e.g. Miks smoothstep(0.55,1,N.V), LUT x 0.5, ripple 0.15 + 0.7 r, dissolve (d + 1) x 0.5625 - 0.125, interior team weight 0.35; Clove's
// DropShadow smoothstep(0, length + 0.1); the TeamColor rim weights f^2 / f^3; Jett's contrast remap and Fresnel reading):
//  1 Clove cover: ColorTex LUT indexed by the LUT noise (Lut Noise Intensity) plus the smoke detail (SmokeTex_Intensity); Undertone where the
//    smoke texture is thin (SmokeTex_Undertone); DropShadowColor where the detail one DropShadowLength above is denser (DropShadow_Intensity);
//    core desaturation by Core_Fresnel_Exponent; Vertical Gradient Intensity and Shadow_Intensity darken the lower half; TeamColor on the rim.
//    Dissolve: the front = Dissolve / Dissolve_MidLayer_Offset against the dissolve noise (DissolveTex_Intensity band); behind the front the
//    MidLayer_Lut, then the UnderLayerLayer_Lut x Underlayer_ColorOverlay_Bloom; VerticalDissolve biases the noise by height.
//  2 Clove stripes: SMO_Stripes thresholded at 1 - Stripes_Width (Stripes Softness), distorted by DistortionStrength, coloured by ColorTex
//    (ColorScale/ColorSpeed) on the graph's Time parameter; ShadowColor under each stripe (DropShadow Softness offset, Shadow_Intensity x the
//    ShadowStrength parameter); Desaturation parameter x Desaturation_Multiplier; vertical dissolve by VerticalDissolve_Scale/Dissolve Sharpness.
//  3 Miks exterior: Background Color; Center Gradient Color toward the view-facing centre (the graph projects to clip space); Top/Bottom
//    Gradient Color at the poles; VFX_Iris_ripples bands on the mesh latitude through the Nora LUT; Soft and Hard Fresnel Colors on the rim;
//    TeamColor rim. Dissolve -1..1 reveals bottom to top.
//  4 Miks interior: Background_Color with the interior ripple bands through Stripe_LUT_Tex, distorted by Distortion_Tex_GChannel.
//  5 Miks lines: Line_Tex rotated -90 degrees (the graph's UVRotateNegative90) as rings on the mesh latitude (Line_Tile, Line_Y_Speed), the
//    mask decoded as the game samples it, x Color x particle colour and alpha (fade in/out over life); the graph reads no DynamicParameter;
//    Use_Floorband keeps the floor band.
//  6 Miks wipe: the vertical ramp band at Y_Offset.
//  7 Jett: ColorB->ColorA by TextureA x ColorMultiply; opacity = smoothstep(1 - AlphaDissolve x the AlphaDissolve parameter +/- Sharpness)
//    of TextureB + Add on Alpha Texture, x TextureC (instance-set only) x GlobalOpacity x particle alpha x Fresnel_Alpha x Fresnel_Alpha_B.
//    Fresnel_Alpha(_B) are Riot's /Game/VFX/ShaderPreset_Function functions, whose cooked packages carry no graph (smk-deps-2 export): each
//    is read as N.V^Power x Multiply, (1 - N.V)^Power when its Invert switch is set (inferred: the dense, soft-edged layers that make the
//    game's opaque 3.4 m smoke, a solid masked core, wind streaks that fade edge-on; the opposite reading leaves a see-through ring between
//    the 1.5 m core and the rim and holes the masked core). MVM_JETT_FRESNEL_RIM=1 restores that rim-weighted reading (shells unfaded).
//  8 fresnel rim outline opacity.
// 10 Brimstone shell: ColorA x (EmissiveA ^ Power x Multiply, 1 at the texture's middle), ColorD_B on the rim and ColorC_D at its outermost edge,
//    TeamColor in the gaps between the puffs (TeamColorMask) and on the rim; AlphaDissolve against TextureC.
// 11 Brimstone interior: EmissiveA alone; how bright the inside is comes from its graph and is a guess (x 0.2).
//  9 plain ball for a smoke whose materials have no translation (PlainSmoke.cs); a stand-in, nothing native but size, times and team colour.
// Texture reads decode sRGB exactly where the game's sampler does (slot 13.z bits 32/64/128/256 for A/B/noise/LUT, NativeSmoke.cs).
// ScrollUV, WPO wobble/pulse, depth fade, refraction and the decal/VAT emitters are not modelled.
sealed partial class GpuWorldRenderer
{
 const string SmokeLookGlsl="""
  vec3 smkLin(vec3 c){return mix(c/12.92,pow((c+0.055)/1.055,vec3(2.4)),vec3(greaterThan(c,vec3(0.04045))));}
  float smkCon(float x,float c){return clamp((x-0.5)*(1.0+c)+0.5,0.0,1.0);}
  vec3 smkLut(sampler2D l,float x,float row,bool lin){vec3 c=textureLod(l,vec2(clamp(x,0.004,0.996),row),0.0).rgb;return lin?smkLin(c):c;}
  vec4 smkRead(sampler2D s,vec2 uv,bool lin){vec4 c=SMK(s,uv);return lin?vec4(smkLin(c.rgb),c.a):c;}
  float smkHash(vec3 c){c=fract(c*0.3183099+vec3(0.71,0.113,0.419));c*=17.0;return fract(c.x*c.y*c.z*(c.x+c.y+c.z));}
  float smkNoise(vec3 x){vec3 i=floor(x),w=fract(x);w=w*w*(3.0-2.0*w);
   return mix(mix(mix(smkHash(i),smkHash(i+vec3(1,0,0)),w.x),mix(smkHash(i+vec3(0,1,0)),smkHash(i+vec3(1,1,0)),w.x),w.y),mix(mix(smkHash(i+vec3(0,0,1)),smkHash(i+vec3(1,0,1)),w.x),mix(smkHash(i+vec3(0,1,1)),smkHash(i+vec3(1,1,1)),w.x),w.y),w.z);}
  vec4 smokeLook(sampler2D ta,sampler2D tb,sampler2D tl,sampler2D tn,vec4 p[16],vec2 uv,vec3 N,vec3 V,vec3 P,float time){
   int fam=int(p[13].x+0.5);float t=time*p[13].w;bool shell=mod(p[13].z,2.0)>0.5;
   bool dA=mod(floor(p[13].z/32.0),2.0)>0.5,dB=mod(floor(p[13].z/64.0),2.0)>0.5,dN=mod(floor(p[13].z/128.0),2.0)>0.5,dL=mod(floor(p[13].z/256.0),2.0)>0.5;
   float ndv=clamp(abs(dot(N,V)),0.0,1.0);float f=1.0-ndv;float h=clamp((P.z-p[12].z)/max(p[12].w,1.0),-1.0,1.0);
   vec3 pc=max(p[11].rgb,vec3(0.0));float pa=max(p[11].a,0.0);float dis=p[9].x;vec3 team=p[10].rgb;float tw=p[10].a;const vec3 LUM=vec3(0.2126,0.7152,0.0722);
   if(fam==1){
    vec2 su=uv*p[0].xy+t*p[0].zw;float smoke=dot(smkRead(ta,su,dA).rgb,vec3(0.3333));float above=dot(smkRead(ta,su+vec2(0.0,p[6].x),dA).rgb,vec3(0.3333));
    float n=smkRead(tb,uv*p[1].xy+t*p[1].zw,dB).r;float nn=smkRead(tn,uv*p[2].xy+vec2(0.0,t*p[2].w),dN).r;
    vec3 body=smkLut(tl,fract(n*0.5*p[6].y+(smoke-0.5)*p[7].x),0.1667,dL);
    body=mix(body,max(body+p[3].rgb,vec3(0.0)),clamp(p[3].a*(1.0-smoke),0.0,1.0));
    body=mix(body,max(p[4].rgb,vec3(0.0)),clamp(smoothstep(0.0,p[14].x+0.1,above-smoke)*p[4].a,0.0,1.0));
    body=mix(body,vec3(dot(body,LUM)),clamp(p[7].z*pow(ndv,max(p[7].y,0.01)),0.0,1.0));
    body*=(1.0-p[7].w*(0.5-0.5*h))*(1.0-p[8].x*clamp(-h,0.0,1.0));
    body=mix(body*pc,team,clamp(tw*f*f,0.0,1.0));
    if(mod(p[6].w,4.0)>=2.0)nn=0.5*nn+0.25+0.25*h;
    float band=max(p[8].y,0.05);float v=dis/max(p[8].z,0.05)*(1.0+2.0*band)-band-nn;float k=clamp(-v/band,0.0,1.0);float u=clamp(p[8].w,0.01,0.99);
    vec3 mid=smkLut(tl,k/u,0.5,dL)*pc;vec3 under=smkLut(tl,(k-u)/(1.0-u),0.8333,dL)*pc*(1.0+0.1*p[6].z);
    return vec4(v>0.0?body:k<u?mid:under,v>-band?1.0:0.0);}
   if(fam==2){
    if(p[9].w>=0.0)t=p[9].w*p[13].w;
    vec2 dist=(smkRead(tb,uv*p[1].xy+t*p[1].zw,dB).rg-0.5)*p[7].z;vec2 su=(uv+dist)*p[0].xy+t*p[0].zw;float lo=1.0-p[7].x;
    float stripe=smoothstep(lo-p[7].y,lo+p[7].y,smkRead(ta,su,dA).r);float shadow=smoothstep(lo-p[7].w,lo+p[7].w,smkRead(ta,su+vec2(0.0,p[7].w),dA).r)*(1.0-stripe)*p[9].y;
    vec3 col=smkLut(tl,fract(uv.x*p[8].x+t*p[8].y),0.5,dL);col=max(mix(vec3(dot(col,LUM)),col,1.0-p[9].z*p[6].x),vec3(0.0));float nn=smkRead(tn,uv*p[2].xy,dN).r;float scale=abs(p[8].z)>1.0?p[8].z:-800.0;
    float vis=clamp((dis-0.5+(P.z-p[12].z)/scale-(nn-0.5)*0.5)/max(p[8].w,0.05),0.0,1.0);float a=clamp((stripe+shadow*p[3].a)*min(pa,1.0)*vis,0.0,1.0);
    return vec4((col*stripe+max(p[3].rgb,vec3(0.0))*shadow*p[3].a)*pc*vis*min(pa,1.0),a);}
   if(fam==3||fam==4){
    vec2 fl=smkRead(tb,uv*p[1].xy+t*p[1].zw,dB).rg-0.5;vec3 col;
    if(fam==3){
     float r=smkRead(ta,vec2(uv.x,uv.y+fl.y*0.05)*p[0].xy,dA).r;
     col=mix(p[3].rgb,p[4].rgb,smoothstep(0.55,1.0,ndv));col=mix(col,p[7].rgb,smoothstep(0.4,1.0,abs(h)));col=mix(col,smkLut(tl,0.15+0.7*r,0.5,dL)*0.5,r*0.5);
     col+=p[6].rgb*f*f+p[5].rgb*smoothstep(0.8,0.95,f);col=col*pc+team*tw*f*f*f;}
    else{float r=smkRead(ta,vec2(uv.x,uv.y+fl.y*p[7].x),dA).r;col=mix(p[3].rgb,smkLut(tl,r,0.5,dL)*0.5,r*0.5);col=mix(col*pc,team,clamp(tw*0.35,0.0,1.0));}
    return vec4(col,(dis+1.0)*0.5625-0.125>0.5+0.5*h+fl.x*0.2?1.0:0.0);}
   if(fam==5){
    float d=(smkRead(tb,uv*p[1].xy+t*p[1].zw,dB).g-0.5)*p[7].x;float line=smkRead(ta,vec2(uv.y*p[0].y-t*p[0].w+d*0.1,0.5),dA).r;
    float vis=p[8].x>0.5?1.0-smoothstep(-0.7,-0.3,h):1.0;
    return vec4(p[3].rgb*pc*line*vis*min(pa,1.0),clamp(line*pa*vis,0.0,1.0));}
   if(fam==6){float g=smkRead(ta,vec2(0.5,clamp(0.5+(dis-(0.5+0.5*h)),0.0,1.0)),dA).r;return vec4(pc*g*min(pa,1.0),clamp(g*pa,0.0,1.0));}
   if(fam==7){
    float A=pow(smkCon(smkRead(ta,uv*p[0].xy+p[15].xy+t*p[0].zw,dA).r,p[14].x),max(p[3].a,0.01))*p[7].x;float B=pow(smkCon(smkRead(tb,uv*p[1].xy+p[15].zw+t*p[1].zw,dB).r,p[14].y),max(p[4].a,0.01))*p[7].y;
    float C=mod(p[13].z,8.0)>=4.0?pow(smkCon(smkRead(tn,uv*p[2].xy+t*p[2].zw,dN).r,p[14].z),max(p[5].a,0.01))*p[7].z:1.0;
    vec3 col=mix(p[4].rgb,p[3].rgb,clamp(A,0.0,1.0))*p[5].rgb*p[14].w;
    bool rim=mod(p[13].z,32.0)>=16.0;bool ia=(mod(p[13].z,16.0)>=8.0)!=rim,ib=(p[8].w>0.5)!=rim;float fa=p[6].x>0.0?pow(ia?f:ndv,p[6].x)*p[6].y:1.0;float fb=p[6].z>0.0?pow(ib?f:ndv,p[6].z)*p[6].w:1.0;
    float thr=1.0-p[8].x*dis;float sh=max(p[8].y,0.01);float o=smoothstep(thr-sh,thr+sh,B+p[7].w)*C*p[8].z*pa;
    if(shell)return vec4(col*pc,rim?o:o*fa*fb);o=clamp(o*fa*fb,0.0,1.0);return vec4(col*pc*o,o);}
   if(fam==8){float o=clamp(pow(f,p[7].y)*p[7].x*(1.0-p[7].z*pow(f,p[7].w))*p[8].x*pa,0.0,1.0);return vec4(p[3].rgb*pc*o,o);}
   if(fam==9){// plain ball: no native texture is known; soft drifting mottling, darker below, the particles' team colour on the rim
    vec3 q=N*2.6+vec3(0.0,0.0,-t*0.05);float n=0.55*smkNoise(q)+0.3*smkNoise(q*2.3+7.1)+0.15*smkNoise(q*5.1+t*0.08);
    vec3 col=p[3].rgb*(0.8+0.2*h)*(0.72+0.56*n);col=mix(col*pc,team,clamp(tw*f*f,0.0,1.0));return vec4(col,1.0);}
   if(fam==10||fam==11){
    bool pack=mod(p[13].z,8.0)>=4.0;vec2 su=uv*p[0].xy+t*p[0].zw;vec2 du=vec2(uv.x+uv.y*p[2].x,uv.y)*p[1].xy+t*p[1].zw;vec3 s=smkRead(ta,su,dA).rgb;
    float g=pow(max(pack?s.g:s.r,0.0),max(p[3].a,0.01))*p[4].a;float gap=pack?s.b:smkRead(tb,su,dB).r;float n=pack?smkRead(ta,du,dA).r:smkRead(tn,du,dN).r;float vis=dis*1.02-0.01>n?1.0:0.0;
    if(fam==11)return vec4(p[3].rgb*pc*g*0.2*(0.85+0.15*h),vis);
    vec3 col=p[3].rgb*clamp(g*10.0,0.0,2.0);col=mix(col,p[4].rgb,0.5*clamp(8.0*pow(f,8.5),0.0,1.0));col=mix(col,p[5].rgb,p[5].a*pow(f,8.0));
    col=mix(col*pc*(0.88+0.12*h),team,clamp(tw*(0.35*clamp(gap*p[6].x,0.0,1.0)+0.5*f*f),0.0,1.0));return vec4(col,vis);}
   return vec4(0.0);}
  """;
 // Raster: inserted before the fragment shader's main(); FX mode 4 calls smokeFragment (colour and dual-source blend factor).
 const string SmokeRasterGlsl="\n#define SMK(s,uv) texture(s,uv)\nuniform vec4 uSmk[16];uniform float uSmkTime;uniform bool uSmkLinearBlend,uSmkExact;uniform sampler2D uSmkBackdrop,uSmkInvLut;uniform ivec2 uSmkOrigin;\n"+SmokeLookGlsl+"\n"+"""
  float smkInv(float d){return texture(uSmkInvLut,vec2((clamp(d,0.0,1.0)*1023.0+0.5)/1024.0,0.5)).r;}
  vec4 smokeLinearOutput(vec3 emission,float coverage){
   return vec4(applyFogPremultiplied(emission,uFogColorLinear,uFogDirLinear,coverage)*uExposure,coverage);}
  bool smokeFragment(out vec4 c,out vec4 k){
   vec4 s=smokeLook(uFxDetailTexture,uFxFlowTexture,uFxGradientTexture,uFxAlphaTexture,uSmk,vUv,normalize(vNormal),normalize(uEye-vWorldPosition),vWorldPosition,uSmkTime);
   vec3 E=max(s.rgb,vec3(0.0));float a=clamp(s.a,0.0,1.0);k=vec4(a);
   if(mod(uSmk[13].z,2.0)>0.5){c=vec4(toneOut(applyFogWith(E,uFogColorLinear,uFogDirLinear)*uExposure),1.0);k=vec4(1.0);return s.a>=uSmk[13].y;}
   bool keep=s.a>0.002||max(s.r,max(s.g,s.b))>0.0005;
   // A linear target composites emitted radiance directly; no display inversion or affine approximation.
   if(uHdrOutput){c=smokeLinearOutput(E,a);return keep;}
   vec3 C=E/max(a,1e-4);
   // Translucent layers composite as the tracer does, in linear HDR: h(F + (1 - a) B), h the ACES tonemap, F the fogged emission and B
   // the scene behind (after exposure). The raster target is display-referred: a one-sided layer (uSmkExact) reads the pixels behind it
   // (copied before the draw) and inverts them through the tonemap's grey response (uSmkInvLut, refined twice so that coloured pixels
   // round-trip through the full tonemap), then replaces the pixel. A two-sided layer (front and back faces in one draw) uses the
   // dual-source blend (GL 3.3 core: dst' = src + dst x (1 - k)) fitted as an affine function of the display value behind through
   // B = 0.04 and 1.5 (exact for opaque and clear layers and at those two levels).
   if(uSmkLinearBlend){
    vec3 F=applyFogWith(C,uFogColorLinear,uFogDirLinear)*a*uExposure;
    if(uSmkExact){vec4 D=texelFetch(uSmkBackdrop,ivec2(gl_FragCoord.xy)-uSmkOrigin,0);vec3 G=vec3(smkInv(D.r),smkInv(D.g),smkInv(D.b));vec3 B=G;for(int i=0;i<2;i++){vec3 R=acesTonemap(B);B=max(B+G-vec3(smkInv(R.r),smkInv(R.g),smkInv(R.b)),vec3(0.0));}c=vec4(acesTonemap(F+(1.0-a)*B),a+D.a*(1.0-a));k=vec4(1.0);return keep;}
    const float BLO=0.04,BHI=1.5;vec3 dlo=acesTonemap(vec3(BLO)),dhi=acesTonemap(vec3(BHI));
    vec3 flo=acesTonemap(F+(1.0-a)*BLO),fhi=acesTonemap(F+(1.0-a)*BHI);vec3 slope=clamp((fhi-flo)/max(dhi-dlo,vec3(1e-4)),0.0,1.0);
    c=vec4(max(flo-slope*dlo,vec3(0.0)),a);k=vec4(1.0-slope,a);return keep;}
   // MVM_SMOKE_LINEAR_BLEND_OFF=1 (earlier): a layer with display-range colour is tonemapped unpremultiplied and composited by its
   // opacity; HDR emission (colour above 1) and near-zero opacity stay additive.
   vec3 add=acesTonemap(applyFogWith(E,uFogColorLinear,uFogDirLinear)*uExposure);vec3 over=acesTonemap(applyFogWith(C,uFogColorLinear,uFogDirLinear)*uExposure)*a;
   c=vec4(mix(over,add,max(smoothstep(1.0,4.0,max(C.r,max(C.g,C.b))),1.0-clamp(a*20.0,0.0,1.0))),a);return keep;}
  """+"\n";
 // Tracer: inserted before tri()/trace(); smoke parameters live in SSBO binding 10 at the material's info.y.
 const string SmokeTraceGlsl="\n#define SMK(s,uv) textureLod(s,uv,0.0)\nlayout(std430,binding=10) readonly buffer SmokeParams{vec4 smk[];};uniform float uSmkTime;\n"+SmokeLookGlsl+"\n"+"""
  vec4 smokeAt(uvec4 t,vec2 b,vec3 o,vec3 d,float th){
   Mat m=mats[t.w];float w0=1.0-b.x-b.y;vec3 ns=normalize(verts[t.x*3u+1u].xyz*w0+verts[t.y*3u+1u].xyz*b.x+verts[t.z*3u+1u].xyz*b.y);int base=int(m.info.y+0.5);vec4 p[16];for(int i=0;i<16;i++)p[i]=smk[base+i];
   return smokeLook(sampler2D(m.albedo),sampler2D(m.normal),sampler2D(m.mra),sampler2D(m.emask),p,triUv(t,b),ns,-d,o+d*th,uSmkTime);}
  """+"\n";
 int smkLoc=-1,smkTimeLoc=-1,smkBlendLoc=-1,smkExactLoc=-1,smkBackdropLoc=-1,smkInvLutLoc=-1,smkOriginLoc=-1;float smokeTime;
 int smokeBackdropFbo,smokeBackdropTex,smokeBackdropW,smokeBackdropH,smokeInvLut;bool smokeBackdropDeep;readonly List<float> traceSmokeParams=[];int traceSmokeBuffer;
 void InitNativeSmoke(){smkLoc=GL.GetUniformLocation(program,"uSmk");smkTimeLoc=GL.GetUniformLocation(program,"uSmkTime");smkBlendLoc=GL.GetUniformLocation(program,"uSmkLinearBlend");smkExactLoc=GL.GetUniformLocation(program,"uSmkExact");smkBackdropLoc=GL.GetUniformLocation(program,"uSmkBackdrop");smkInvLutLoc=GL.GetUniformLocation(program,"uSmkInvLut");smkOriginLoc=GL.GetUniformLocation(program,"uSmkOrigin");}
 // Raster translucent smoke layers composite in linear HDR (backdrop copy, or the dual-source fit for two-sided layers; SmokeRasterGlsl);
 // MVM_SMOKE_LINEAR_BLEND_OFF=1 = the earlier display-space blend.
 static bool SmokeLinearBlend=>Environment.GetEnvironmentVariable("MVM_SMOKE_LINEAR_BLEND_OFF")!="1";
 // The grey response of acesTonemap (the CPU mirror AcesTonemap, sRGB-encoded; its matrices leave grey unchanged), for its
 // inverse table: 1024 display values -> scene value after exposure, by bisection.
 static double DisplayGrey(double x)=>AcesTonemap.Map(x,x,x)[1];
 int SmokeInvLut()
 {
  if(smokeInvLut!=0)return smokeInvLut;const int N=1024;var lut=new float[N];
  for(var i=0;i<N;i++){double d=i/(double)(N-1),lo=0,hi=256;for(var k=0;k<64;k++){var m=(lo+hi)/2;if(DisplayGrey(m)<d)lo=m;else hi=m;}lut[i]=(float)(i==0?0:(lo+hi)/2);}
  smokeInvLut=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,smokeInvLut);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.R32f,N,1,0,OpenTK.Graphics.OpenGL4.PixelFormat.Red,PixelType.Float,lut);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);return smokeInvLut;
 }
 // Copies (multisample-resolves) the pixels behind a one-sided translucent smoke layer: the bound draw framebuffer's viewport into
 // smokeBackdropTex (unit 15), with the inverse tonemap table on unit 10. Bindings, scissor and viewport are restored.
 void SmokeBackdrop()
 {
  GL.GetInteger(GetPName.DrawFramebufferBinding,out int draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out int read);var vp=new int[4];GL.GetInteger(GetPName.Viewport,vp);int w=Math.Max(1,vp[2]),h=Math.Max(1,vp[3]);
  if(smokeBackdropFbo==0||w!=smokeBackdropW||h!=smokeBackdropH||smokeBackdropDeep!=DeepDisplayOutput)
  {
   if(smokeBackdropFbo!=0){GL.DeleteFramebuffer(smokeBackdropFbo);GL.DeleteTexture(smokeBackdropTex);}
   GL.ActiveTexture(TextureUnit.Texture15);smokeBackdropTex=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,smokeBackdropTex);GL.TexImage2D(TextureTarget.Texture2D,0,DeepDisplayOutput?PixelInternalFormat.Rgba16:PixelInternalFormat.Rgba8,w,h,0,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,DeepDisplayOutput?PixelType.UnsignedShort:PixelType.UnsignedByte,IntPtr.Zero);smokeBackdropDeep=DeepDisplayOutput;
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);
   smokeBackdropFbo=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,smokeBackdropFbo);GL.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,smokeBackdropTex,0);
   smokeBackdropW=w;smokeBackdropH=h;
  }
  var scissor=GL.IsEnabled(EnableCap.ScissorTest);if(scissor)GL.Disable(EnableCap.ScissorTest);
  GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,smokeBackdropFbo);
  GL.BlitFramebuffer(vp[0],vp[1],vp[0]+w,vp[1]+h,0,0,w,h,ClearBufferMask.ColorBufferBit,BlitFramebufferFilter.Nearest);
  GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);if(scissor)GL.Enable(EnableCap.ScissorTest);
  GL.ActiveTexture(TextureUnit.Texture10);GL.BindTexture(TextureTarget.Texture2D,SmokeInvLut());GL.ActiveTexture(TextureUnit.Texture15);GL.BindTexture(TextureTarget.Texture2D,smokeBackdropTex);GL.ActiveTexture(TextureUnit.Texture0);
  GL.Uniform1(smkBackdropLoc,15);GL.Uniform1(smkInvLutLoc,10);GL.Uniform2(smkOriginLoc,vp[0],vp[1]);
 }
 internal void SetSmokeTime(double seconds)=>smokeTime=(float)(seconds%10000);
 // The cover/mid/under-layer LUT rows (ColorTex, MidLayer_Lut, UnderLayerLayer_Lut): each native strip's middle row, stacked (a repack of
 // the named native textures; one row for single-LUT looks, white when absent).
 int SmokeLutTexture(NativeVfx.SmokeLook look)
 {
  var key="smoke-lut:"+string.Join("|",look.Lut.Select(x=>x??"-"));if(fxTextures.TryGetValue(key,out var texture))return texture;
  var rows=look.Lut.Select(f=>{if(f is null||!File.Exists(f))return (W:1,Px:new byte[]{255,255,255,255});using var stream=File.OpenRead(f);var bmp=new FormatConvertedBitmap(BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0],PixelFormats.Bgra32,null,0);var row=new byte[bmp.PixelWidth*4];bmp.CopyPixels(new System.Windows.Int32Rect(0,bmp.PixelHeight/2,bmp.PixelWidth,1),row,row.Length,0);return (W:bmp.PixelWidth,Px:row);}).ToList();
  if(rows.Count==0)rows.Add((1,[255,255,255,255]));var w=rows.Max(r=>r.W);var px=new byte[w*rows.Count*4];
  for(var y=0;y<rows.Count;y++)for(var x=0;x<w;x++){var sx=x*rows[y].W/w;for(var c=0;c<4;c++)px[(y*w+x)*4+c]=rows[y].Px[sx*4+c];}
  GL.ActiveTexture(TextureUnit.Texture0);texture=UploadBgra(w,rows.Count,px);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);fxTextures.Add(key,texture);ResetDrawState();return texture;
 }
 (int A,int B,int Lut,int Noise) SmokeTextures(NativeVfx.SmokeLook look)=>(FxTexture(look.A,255),FxTexture(look.B,128),SmokeLutTexture(look),FxTexture(look.Noise,128));
 // Outside Lit (the Material display mode; Solid and Wireframe leave DrawMesh before any material state) the fragment shader returns before
 // smokeFragment, so a smoke part composites as any straight-alpha material: no backdrop copy, no dual-source factor. (Those early returns
 // also write the index-1 output as the alpha, so a dual-source state could only ever blend there as One/OneMinusSrcAlpha.)
 // SmokeAsMaterialForChecks (verification only) draws smoke parts as ordinary materials, the reference for that composite.
 internal static bool SmokeAsMaterialForChecks;
 internal int LastSmokeLinearDraws {get;private set;}internal int LastSmokeBackdropCopies {get;private set;}internal int LastSmokePlainDraws {get;private set;}
 void SetSmoke(NativeVfx.SmokeInstance smoke)
 {
  if(activeDisplayMode!=ViewportDisplayMode.Lit){Blend(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);lastNativeAdditive=null;lastFxMaterial=null;LastSmokePlainDraws++;return;}
  var linear=SmokeLinearBlend;var exact=linear&&!HdrOutput&&translucentPass&&!smoke.Look.Shell&&!smoke.Look.TwoSided;if(exact){SmokeBackdrop();LastSmokeBackdropCopies++;}if(linear)LastSmokeLinearDraws++;
  var (a,b,lut,noise)=SmokeTextures(smoke.Look);
  GL.ActiveTexture(TextureUnit.Texture11);GL.BindTexture(TextureTarget.Texture2D,a);GL.ActiveTexture(TextureUnit.Texture12);GL.BindTexture(TextureTarget.Texture2D,b);GL.ActiveTexture(TextureUnit.Texture13);GL.BindTexture(TextureTarget.Texture2D,lut);GL.ActiveTexture(TextureUnit.Texture14);GL.BindTexture(TextureTarget.Texture2D,noise);GL.ActiveTexture(TextureUnit.Texture0);
  GL.Uniform1(fxDetailTextureLoc,11);GL.Uniform1(fxFlowLoc,12);GL.Uniform1(fxGradientLoc,13);GL.Uniform1(fxAlphaLoc,14);GL.Uniform4(smkLoc,16,smoke.Params);GL.Uniform1(smkTimeLoc,smokeTime);GL.Uniform1(smkBlendLoc,linear?1:0);GL.Uniform1(smkExactLoc,exact?1:0);
  if(linear&&!HdrOutput)GL.BlendFuncSeparate(BlendingFactorSrc.One,BlendingFactorDest.OneMinusSrc1Color,BlendingFactorSrc.One,BlendingFactorDest.OneMinusSrc1Alpha);
  else Blend(BlendingFactor.One,BlendingFactor.OneMinusSrcAlpha);
  lastNativeAdditive=null;lastFxMaterial=null;
 }
 // Trace material record (kind 9): albedo/normal/mra/emask handles carry the look's A/B/LUT/noise textures; color.r = shell, color.a = clip;
 // info = (9, parameter base in SSBO 10, double-sided (one-sided looks are culled per eye on the CPU), 0).
 float[] SmokeMatRecord(NativeVfx.SmokeInstance smoke,Func<long,float[]> handles)
 {
  var (a,b,lut,noise)=SmokeTextures(smoke.Look);var baseIndex=traceSmokeParams.Count/4;traceSmokeParams.AddRange(smoke.Params);var r=new List<float>(20);
  foreach(var t in new[]{a,b,lut,noise})r.AddRange(handles(Handle(t)));
  r.AddRange([smoke.Look.Shell?1:0,0,0,smoke.Look.Clip,9,baseIndex,1,0,0,0,0,0]);return r.ToArray();
 }
 void UploadTraceSmoke()
 {
  const int Capacity=DynMats*64;if(traceSmokeBuffer==0){traceSmokeBuffer=GL.GenBuffer();GL.BindBuffer(BufferTarget.ShaderStorageBuffer,traceSmokeBuffer);GL.BufferData(BufferTarget.ShaderStorageBuffer,Capacity*sizeof(float),IntPtr.Zero,BufferUsageHint.DynamicDraw);}
  if(traceSmokeParams.Count>0){if(traceSmokeParams.Count>Capacity)throw new InvalidDataException("Too many smoke materials.");Sub(traceSmokeBuffer,0,traceSmokeParams.ToArray());}
  GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer,10,traceSmokeBuffer);
 }
}
