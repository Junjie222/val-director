using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;

namespace ValorantMvm;

// Isolated parity experiment: consumes the existing verified, world-space WPF import.
// It does not replace the production WPF renderer or reinterpret source transforms.
sealed partial class GpuWorldRenderer
{
 readonly GltfScene scene;readonly RecordedSecondActor? secondActor;
 readonly List<GpuMesh> world=[];readonly List<GpuMesh> bolt=[];readonly List<GpuMesh> actorModels=[];readonly List<GpuMesh>[] actorRunModels=[[],[],[],[],[],[],[],[]];readonly List<GpuMesh> viewmodel=[];
 Model3D? currentViewmodel;
 bool disableNormalMapForFrame,disableSourceNormalsForFrame;
 readonly Dictionary<string,int> sourceNormalTextures=new(StringComparer.Ordinal);readonly Dictionary<string,int> lastSourceNormalDraws=new(StringComparer.Ordinal);
 readonly Dictionary<Material,GpuMaterial> materials=new(ReferenceEqualityComparer.Instance);
 int program,whiteTexture,wallPanelNormalTexture;
 int fogLoc,fogCollapsedLoc,fogDensityLoc,fogFalloffLoc,fogStartLoc,fogHeightLoc,fogMinOpacityLoc,fogColorLoc,fogDirColorLoc;SourceFog.Fog? sourceFog;
 public bool SourceFogEnabled {get;private set;}
 public SourceFog.Fog? Fog=>sourceFog;
 int iblLoc,iblMeanLoc,shLoc,skyCubeTexture;SourceIbl.Ibl? sourceIbl;
 public bool SourceIblEnabled {get;private set;}
 IReadOnlyDictionary<string,SourceTextureBindings.Texture>? hiDecoded;bool sourceTexturesLoaded,hiForFrame;
 public float AnisoLevel {get;private set;}
 public bool SourceTexturesEnabled=>hiForFrame;public bool AnisoEnabled {get;private set;}
 public int SourceTextureWorldModels=>world.Count(x=>x.Material.HiTexture!=0);
 int UploadBgra(int w,int h,byte[] px){var id=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,id);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,w,h,0,GlPixelFormat.Bgra,PixelType.UnsignedByte,px);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.Repeat);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.Repeat);GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);ApplyAniso();return id;}
 int cutoutLoc,clipLoc,shClipLoc;bool sourceAlphaForFrame;
 // glTF MASK materials are cutouts at their alphaCutoff in the raster colour, prepass and sun-shadow draws instead of
 // alpha-blended surfaces that write depth (white rims of background around leaves). MVM_MASK_CUTOUT_OFF=1 restores the blend.
 bool maskCutoutForFrame=true;float MaskClipFor(GpuMaterial m,bool sourceAlpha)=>maskCutoutForFrame&&!sourceAlpha&&m.MaskClip>0?m.MaskClip:0;
 public bool SourceAlphaEnabled=>sourceAlphaForFrame;
 public int SourceAlphaWorldModels=>world.Count(x=>x.Material.AlphaTexture!=0);
 public int LastSourceTranslucentDrawn {get;private set;}
 public int LastSourceCutoutDrawn {get;private set;}
 int sunTintLoc,skyTintLoc,mraLoc=-1;SourceMraBindings.Set? mraSet;readonly Dictionary<string,int> mraTextures=new(StringComparer.Ordinal);bool disableMraForFrame,surfaceMraEnabled;
 // Set with the program, not with the map: guns and players bring normals, metal, roughness and glow of their own to a map that has none.
 internal static readonly (string Sampler,int Unit)[] SurfaceSamplers=[("uTexture",0),("uNormalTexture",1),("uMraTexture",3)];
 public bool SourceMraEnabled {get;private set;}
 internal int SurfaceMaskUnit {get;private set;}
 public int SourceMraWorldModels=>world.Count(x=>x.Material.MraTexture!=0);
 public int LastMraModelsDrawn {get;private set;}
SourceLighting.Light? sourceLight;
 public bool SourceSunEnabled {get;private set;}
 public SourceLighting.Light? SourceLight=>sourceLight;
 int eyeLoc,forwardLoc,rightLoc,upLoc,tanHLoc,tanVLoc,nearLoc,farLoc,lightLoc,colorLoc,emissiveLoc,flipVLoc,normalMappedLoc,actorEnabledLoc,actorOriginLoc,actorCosLoc,actorSinLoc;
 int textureLoc,whiteWorldAmountLoc,turfCountLoc,turfLoc,bloodCountLoc,bloodALoc,bloodBLoc,bloodLookLoc,bloodStainLoc,waveCountLoc,waveALoc,waveBLoc,waveGlowColorLoc,whiteWorldShadowDepthOffsetLoc,bloodWhiteWorldLoc,fogColorLinearLoc,fogDirLinearLoc,lightmapFillLoc,lightmapDebugLoc,profileFlatLoc,objectLightsLoc;
 readonly bool flipV=Environment.GetEnvironmentVariable("MVM_GPU_LEGACY_FLIP_V")=="1";
 readonly bool mipmaps=Environment.GetEnvironmentVariable("MVM_GPU_NO_MIPMAPS")!="1";
 public int WorldModels=>world.Count;
 public int BlendWorldModels=>world.Count(x=>x.Material.Blend);
 public int NormalMappedWorldModels=>world.Count(x=>x.Material.NormalMapped);
 public int LastNormalMappedModelsDrawn {get;private set;}
 public int SourceNormalWorldModels=>world.Count(x=>x.Material.SourceNormal is not null);
 public int LastSourceNormalModelsDrawn {get;private set;}
 public IReadOnlyDictionary<string,int> LastSourceNormalDrawsByMaterial=>lastSourceNormalDraws;
 public int LastBlendWorldModelsDrawn {get;private set;}
 public int LastSecondActorModelsDrawn {get;private set;}
 public int LastSecondActorPoseIndex {get;private set;}=-1;
 public Point3D? LastSecondActorRoot {get;private set;}
 public int LastWorldModelsDrawn {get;private set;}
 public int LastWorldModelsCulled=>world.Count-LastWorldModelsDrawn;
 public int WorldTriangles=>world.Sum(x=>x.Indices/3);
 public int TexturedMaterials=>materials.Values.Count(x=>x.Textured);
 public double MaximumFloatPositionErrorCm {get;private set;}
 public string? Vendor {get;private set;}
 public string? Renderer {get;private set;}
 sealed record GpuMaterial(int Texture,float R,float G,float B,float A,bool Emissive,bool Textured,bool FlipV,bool Blend,bool NormalMapped,int NormalTexture=0,string? SourceNormal=null,int MraTexture=0,int AlphaTexture=0,bool SourceTranslucent=false,float Clip=0)
 {public bool Decal {get;init;}public bool OpaqueAlpha {get;init;}public float MaskClip {get;init;}public int HiTexture {get;init;}public int HiAlphaTexture {get;init;}public bool SourceMeleeSurface {get;init;}public int SourceMeleeMask {get;init;}public string? NativeGlowFile {get;init;}public bool NativePrepared {get;init;}public bool NativeGlowTimesBase {get;init;}public bool NativeUniformEmission {get;init;}public bool NativeTerminalEmission {get;init;}public bool NativeOpaqueTextureEmission {get;init;}public System.Numerics.Vector3 NativeEmission {get;init;}public bool NativeParticle {get;init;}public bool NativeSubUv {get;init;}public bool NativeVertexColor {get;init;}public bool NativeAdditive {get;init;}public int FxMode {get;init;}public string? FxMaterial {get;init;}public NativeVfx.SmokeInstance? Smoke {get;init;}public float FxAge {get;init;}}
 readonly record struct GpuBounds(double X,double Y,double Z,double ExtentX,double ExtentY,double ExtentZ,bool Empty);
 readonly record struct ClipPlane(double X,double Y,double Z,double Offset,double AbsX,double AbsY,double AbsZ)
 {
  public ClipPlane(Vector3D normal,Point3D eye,double offset):this(normal.X,normal.Y,normal.Z,offset-normal.X*eye.X-normal.Y*eye.Y-normal.Z*eye.Z,Math.Abs(normal.X),Math.Abs(normal.Y),Math.Abs(normal.Z)){}
 }
 sealed record GpuMesh(int VertexArray,int VertexBuffer,int IndexBuffer,int Indices,GpuMaterial Material,bool DoubleSided,GpuBounds Bounds){public bool Lightmapped {get;init;}}
 const string VertexShader="""
  #version 330 core
  layout(location=0) in vec3 aPosition;
  layout(location=1) in vec3 aNormal;
  layout(location=2) in vec2 aUv;layout(location=3) in vec4 aLightmap;
  uniform vec3 uEye,uForward,uRight,uUp;
  uniform float uTanH,uTanV,uNear,uFar;
  uniform bool uActorEnabled;uniform vec3 uActorOrigin;uniform float uActorCos,uActorSin;
  out vec3 vNormal,vWorldPosition;out vec2 vUv;out vec4 vLightmap;
  void main(){vLightmap=aLightmap;vec3 p=aPosition;vec3 n=aNormal;if(uActorEnabled){p=vec3(uActorCos*p.x-uActorSin*p.y,uActorSin*p.x+uActorCos*p.y,p.z)+uActorOrigin;n=vec3(uActorCos*n.x-uActorSin*n.y,uActorSin*n.x+uActorCos*n.y,n.z);}vec3 delta=p-uEye;float depth=dot(delta,uForward);gl_Position=vec4(dot(delta,uRight)/uTanH,dot(delta,uUp)/uTanV,(uFar+uNear)/(uFar-uNear)*depth-2.0*uFar*uNear/(uFar-uNear),depth);vNormal=n;vWorldPosition=p;vUv=aUv;}
  """;
 const string FragmentShader="""
  #version 330 core
  in vec3 vNormal,vWorldPosition;in vec2 vUv;in vec4 vLightmap;layout(location=0,index=0) out vec4 outColor;layout(location=0,index=1) out vec4 outBlend;
  uniform bool uDataPass;uniform float uLayerGroup;uniform vec3 uForward,uRight,uUp;
  uniform bool uPhotographicPlateEnabled;uniform sampler2D uPhotographicPlate;uniform vec2 uPhotographicPlateViewport;
  uniform bool uLightmaps;uniform sampler2D uLightmapAtlas,uLightmapCoef;uniform vec3 uSkyLinear,uFogColorLinear,uFogDirLinear;uniform bool uVolumeLit;uniform vec3 uVolSh[9];uniform mat3 uNormalToWorld;uniform float uExposure;uniform int uLightmapDebug;uniform bool uRelight;uniform sampler2D uNativeShadowMap;uniform vec3 uNativeShadowCenter,uNativeShadowRight,uNativeShadowUp,uNativeShadowForward,uNativeSunLm,uRelightSunLm;uniform float uBakeKeep;
  uniform bool uSourceMeleeSurface,uSourceMeleeMask,uNativeUniformEmission,uNativeParticle,uNativeSubUv,uNativeVertexColor;uniform int uNativeGlow;uniform vec3 uNativeEmission;
  uniform int uFxMode;uniform vec3 uFxBase,uFxRim,uFxEdge;uniform vec4 uFxShape,uFxDetail,uFxBright;uniform float uFxTime,uFxColorMultiply;uniform sampler2D uFxDetailTexture,uFxFlowTexture,uFxGradientTexture,uFxAlphaTexture;uniform vec4 uFxTex[7];
  uniform sampler2D uTexture,uNormalTexture;uniform vec4 uColor;uniform bool uCutout;uniform float uClip;uniform bool uProfileFlat;uniform vec3 uLightDirection,uSunTint,uSkyTint;uniform sampler2D uShadowMap;uniform bool uShadows;uniform vec3 uShadowCenter,uShadowRight,uShadowUp,uShadowForward;uniform float uShadowHalf,uShadowDepth,uShadowTexel;uniform sampler2D uMraTexture;uniform bool uMra;uniform vec3 uEye;uniform bool uIbl;uniform vec3 uSh[9];uniform float uIblMeanLum;uniform samplerCube uSkyCube;uniform bool uFog;uniform float uFogCollapsed,uFogDensity,uFogFalloff,uFogStart,uFogHeight,uFogMinOpacity;uniform vec3 uFogColor,uFogDirColor;uniform float uEmissive;uniform bool uFlipV,uNormalMapped;
  uniform int uViewportDisplayMode;
  uniform float uWhiteWorldAmount,uWhiteWorldShadowDepthOffset;
  uniform int uWaveCount;uniform vec4 uWaveA[8],uWaveB[8];uniform vec3 uWaveGlowColor;
  uniform int uTurfCount;uniform vec4 uTurf[96];
  // Grass ground under flower bloom (FlowerBloom.Turf): x/y/z = linear grass albedo, w = coverage, on upward-facing world surfaces only.
  float turfHash(vec2 i){return fract(sin(dot(mod(i,4096.0),vec2(127.1,311.7)))*43758.5453);}
  float turfNoise(vec2 p){vec2 i=floor(p),f=fract(p);f=f*f*(3.0-2.0*f);return mix(mix(turfHash(i),turfHash(i+vec2(1,0)),f.x),mix(turfHash(i+vec2(0,1)),turfHash(i+vec2(1,1)),f.x),f.y);}
  vec4 turf(vec3 p,vec3 n){if(n.z<0.6)return vec4(0.0);float edge=turfNoise(p.xy/11.0)*0.6+turfNoise(p.xy/3.5)*0.4;float cover=0.0;for(int i=0;i<uTurfCount;i++){vec3 d=p-uTurf[i].xyz;if(abs(d.z)>30.0)continue;float r=uTurf[i].w;cover=max(cover,1.0-smoothstep(r*0.5,r,length(d.xy)+(edge-0.5)*r*0.6));}
   if(cover<=0.0)return vec4(0.0);float g=turfNoise(p.xy/1.6)*0.5+turfNoise(p.xy/0.55)*0.35+turfNoise(p.xy/7.0)*0.15;vec3 c=mix(vec3(0.060,0.095,0.032),vec3(0.135,0.180,0.060),g);return vec4(mix(c,vec3(dot(c,vec3(0.2126,0.7152,0.0722))),0.2),cover*0.9);}
  uniform int uBloodCount;uniform vec4 uBloodA[16],uBloodB[16];
  // Scene > Blood look (BloodFx.Look): xy = seed offset, z = splatter density (0.5 = original), w = droplet scale; uBloodStain = its colour.
  uniform vec4 uBloodLook;uniform vec3 uBloodStain;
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
  """+PaintGlsl+"""
  // Spray paint at this fragment (GpuSprayPaint.cs): the world size of a pixel, and the paint mixed into the base colour for White world.
  float paintFp=0.0,paintKeep=0.0;vec4 paintHere=vec4(0.0);
  // Colour wave (ColourWaves.cs): x = how much to desaturate, y = front glow at a world position. Waves arrive newest first; in Colour returns
  // the newest kill alone sets the grey (it supersedes older ones), in Colour drains every wave adds its grey sphere. The glow is a thin rim.
  vec2 colourWave(vec3 p){float desat=0.0,glow=0.0;for(int i=0;i<uWaveCount;i++){float d=distance(p,uWaveA[i].xyz);float inside=1.0-smoothstep(max(0.0,uWaveA[i].w-uWaveB[i].x),uWaveA[i].w,d);if(i==0||uWaveB[i].z>0.5)desat=max(desat,uWaveB[i].y*(uWaveB[i].z<0.5?1.0-inside:inside));float f=(d-uWaveA[i].w)/max(8.0,uWaveB[i].x*0.15);glow+=uWaveB[i].w*exp(-f*f);}return vec2(desat,glow);}
  uniform vec3 uAtmSunLm;uniform float uAtmNight;uniform int uAtmDebug,uAtmActive;
  ATMOSPHERE
  vec3 surfaceNormal(vec2 uv){
   vec3 n=normalize(vNormal);if(!uNormalMapped)return n;
   vec3 dpdx=dFdx(vWorldPosition),dpdy=dFdy(vWorldPosition);
   vec2 duvdx=dFdx(uv),duvdy=dFdy(uv);
   float det=duvdx.x*duvdy.y-duvdx.y*duvdy.x;
   if(abs(det)<1e-8)return n;
   vec3 t=(dpdx*duvdy.y-dpdy*duvdx.y)/det;
   vec3 b=(dpdy*duvdx.x-dpdx*duvdy.x)/det;
   t-=n*dot(n,t);if(length(t)<1e-6)return n;t=normalize(t);
   b-=n*dot(n,b)+t*dot(t,b);if(length(b)<1e-6)return n;b=normalize(b);
   vec3 mapped=texture(uNormalTexture,uv).rgb*2.0-1.0;if(mapped.z<-0.99)mapped.z=sqrt(max(0.0,1.0-dot(mapped.xy,mapped.xy)));
   return normalize(t*mapped.x+b*mapped.y+n*mapped.z);
  }
  // Bilinear-filtered depth compares (2x2 grid of 4-tap bilinear PCF): smooth shadow edges instead of texel staircases.
  float shadowBilinear(sampler2D m,vec2 uv,float zb){vec2 t=uv/uShadowTexel-0.5;vec2 f=fract(t);vec2 c=(floor(t)+0.5)*uShadowTexel;
   float a=zb<=texture(m,c).r?1.0:0.0,b=zb<=texture(m,c+vec2(uShadowTexel,0.0)).r?1.0:0.0,e=zb<=texture(m,c+vec2(0.0,uShadowTexel)).r?1.0:0.0,g=zb<=texture(m,c+vec2(uShadowTexel)).r?1.0:0.0;
   return mix(mix(a,b,f.x),mix(e,g,f.x),f.y);}
  float shadowSoft(sampler2D m,vec2 uv,float zb){float s=0.0;for(int x=0;x<2;x++)for(int y=0;y<2;y++)s+=shadowBilinear(m,uv+(vec2(x,y)-0.5)*1.5*uShadowTexel,zb);return s*0.25;}
  float sunVisibility(vec3 n){
   if(!uShadows)return 1.0;
   vec3 d=vWorldPosition-uShadowCenter;vec2 uv=vec2(dot(d,uShadowRight),dot(d,uShadowUp))/uShadowHalf*0.5+0.5;float z=dot(d,uShadowForward)/uShadowDepth*0.5+0.5;
   if(uv.x<0.0||uv.y<0.0||uv.x>1.0||uv.y>1.0||z>1.0)return 1.0;
   float bias=(8.0+40.0*(1.0-max(dot(n,-normalize(uLightDirection)),0.0)))/(2.0*uShadowDepth);return shadowSoft(uShadowMap,uv,z-bias);
  }
  // Atmosphere paths only: the sun shadow map times the moving cloud shadow. The original paths keep sunVisibility unchanged.
  float atmSunVisibility(vec3 n){return sunVisibility(n)*atmCloudShadow(vWorldPosition);}
  vec3 skyAmbient(vec3 n){
   if(!uIbl)return uSkyTint;
   vec3 d=vec3(n.x,-n.y,n.z);
   vec3 e=uSh[0]*0.282095+uSh[1]*(0.488603*d.y)+uSh[2]*(0.488603*d.z)+uSh[3]*(0.488603*d.x)+uSh[4]*(1.092548*d.x*d.y)+uSh[5]*(1.092548*d.y*d.z)+uSh[6]*(0.315392*(3.0*d.z*d.z-1.0))+uSh[7]*(1.092548*d.x*d.z)+uSh[8]*(0.546274*(d.x*d.x-d.y*d.y));
   // Static SkyLight: in-game diffuse sky reaches surfaces through baked, bounce-desaturated lightmaps, so only the
   // cubemap irradiance luminance (its up/down distribution) is applied; the chroma stays the recovered SkyLight tint.
   return uSkyTint*dot(max(e,vec3(0.0)),vec3(0.2126,0.7152,0.0722))/uIblMeanLum;
  }
  // Split-sum environment BRDF approximation (Karis, "Physically Based Shading on Mobile", 2014).
  vec3 iblSpecular(vec3 n,vec3 V,vec3 F0,float r,float ndv,float ao){
   vec3 R=reflect(-V,n);vec3 env=textureLod(uSkyCube,vec3(R.x,-R.y,R.z),r*6.0).rgb*uSkyTint/uIblMeanLum;
   vec4 c0=vec4(-1.0,-0.0275,-0.572,0.022),c1=vec4(1.0,0.0425,1.04,-0.04);vec4 q=r*c0+c1;float a004=min(q.x*q.x,exp2(-9.28*ndv))*q.x+q.y;vec2 AB=vec2(-1.04,1.04)*a004+q.zw;
   return (90.0/255.0)*env*(F0*AB.x+AB.y)*ao;
  }
  void fogTerms(vec3 fogDirColor,out float factor,out vec3 dirIn){
   vec3 ray=vWorldPosition-uEye;float len=max(length(ray),1e-3);float originTerms=uFogCollapsed;float rayZ=ray.z;float rayLen=len;
   if(uFogStart>0.0){float t=uFogStart/len;float exZ=t*ray.z;rayLen=max((1.0-t)*len,0.0);rayZ=ray.z-exZ;originTerms=uFogDensity*exp2(-max(-127.0,uFogFalloff*(uEye.z+exZ-uFogHeight)));}
   float falloff=max(-127.0,uFogFalloff*rayZ);float lineIntegral=abs(falloff)>0.01?(1.0-exp2(-falloff))/falloff:0.69314718-0.24022651*falloff;
   float integral=originTerms*lineIntegral;factor=max(clamp(exp2(-integral*rayLen),0.0,1.0),uFogMinOpacity);
   dirIn=fogDirColor*pow(clamp(dot(ray/len,-normalize(uLightDirection)),0.0,1.0),4.0)*(1.0-clamp(exp2(-integral*max(rayLen-10000.0,0.0)),0.0,1.0));
  }
  vec3 applyFogWith(vec3 c,vec3 fogColor,vec3 fogDirColor){
   if(!uFog)return c;
   float factor;vec3 dirIn;fogTerms(fogDirColor,factor,dirIn);
   return c*factor+fogColor*(1.0-factor)+dirIn;
  }
  vec3 applyFogPremultiplied(vec3 emission,vec3 fogColor,vec3 fogDirColor,float coverage){
   if(!uFog)return emission;
   float factor;vec3 dirIn;fogTerms(fogDirColor,factor,dirIn);
   return emission*factor+(fogColor*(1.0-factor)+dirIn)*coverage;
  }
  vec3 applyFog(vec3 c){return applyFogWith(c,uFogColor,uFogDirColor);}
  vec3 atmMraShade(vec3 albedo,vec2 uv){
   vec3 mra=texture(uMraTexture,uv).rgb;float m=mra.r,r=clamp(mra.g,0.04,1.0),ao=mra.b;
   vec3 n=surfaceNormal(uv);vec3 L=-normalize(uLightDirection);float ndl=max(dot(n,L),0.0);float vis=atmSunVisibility(normalize(vNormal));
   vec3 V=normalize(uEye-vWorldPosition);vec3 H=normalize(L+V);float ndh=max(dot(n,H),0.0),ndv=max(dot(n,V),1e-4),vdh=max(dot(V,H),0.0);
   float a2=r*r*r*r;float d=ndh*ndh*(a2-1.0)+1.0;float D=a2/(3.14159265*d*d);float k=(r+1.0)*(r+1.0)/8.0;
   float G=ndv/(ndv*(1.0-k)+k)*ndl/(ndl*(1.0-k)+k);vec3 F0=mix(vec3(0.04),albedo,m);vec3 F=F0+(1.0-F0)*pow(1.0-vdh,5.0);
   vec3 direct=(190.0/255.0)*uSunTint*vis;
   return clamp(albedo*((90.0/255.0)*skyAmbient(n)*ao+direct*ndl*(1.0-m))+direct*(3.14159265*D*G/max(4.0*ndv*ndl,1e-4)*ndl)*F+(uIbl?iblSpecular(n,V,F0,r,ndv,ao):vec3(0.0)),0.0,1.0);
  }
  vec3 mraShade(vec3 albedo,vec2 uv){
   if(uAtmCloud.w>0.0)return atmMraShade(albedo,uv);
    vec3 mra=texture(uMraTexture,uv).rgb;float m=mra.r,r=clamp(mra.g,0.04,1.0),ao=mra.b;atmPovWetSurface(m,albedo,r);
   vec3 n=surfaceNormal(uv);vec3 L=-normalize(uLightDirection);float ndl=max(dot(n,L),0.0);float vis=sunVisibility(normalize(vNormal));
   vec3 V=normalize(uEye-vWorldPosition);vec3 H=normalize(L+V);float ndh=max(dot(n,H),0.0),ndv=max(dot(n,V),1e-4),vdh=max(dot(V,H),0.0);
   float a2=r*r*r*r;float d=ndh*ndh*(a2-1.0)+1.0;float D=a2/(3.14159265*d*d);float k=(r+1.0)*(r+1.0)/8.0;
   float G=ndv/(ndv*(1.0-k)+k)*ndl/(ndl*(1.0-k)+k);vec3 F0=mix(vec3(0.04),albedo,m);vec3 F=F0+(1.0-F0)*pow(1.0-vdh,5.0);
   vec3 direct=(190.0/255.0)*uSunTint*vis;
   return clamp(albedo*((90.0/255.0)*skyAmbient(n)*ao+direct*ndl*(1.0-m))+direct*(3.14159265*D*G/max(4.0*ndv*ndl,1e-4)*ndl)*F+(uIbl?iblSpecular(n,V,F0,r,ndv,ao):vec3(0.0)),0.0,1.0);
  }

  // ACES fitted curve, Stephen Hill (BakingLab, MIT); sRGB output. The Pitt post-process volume pins auto exposure (min = max brightness = 1).
  // Constructors list columns directly: GLSL 330 requires constant global initializers, which excludes a transpose() call.
  // These are the same input/output matrices; the result is saturated before sRGB encoding.
  const mat3 ACES_INPUT=mat3(0.59719,0.07600,0.02840,0.35458,0.90834,0.13383,0.04823,0.01566,0.83777);
  const mat3 ACES_OUTPUT=mat3(1.60475,-0.10208,-0.00327,-0.53108,1.10813,-0.07276,-0.07367,-0.00605,1.07602);
  vec3 rrtAndOdtFit(vec3 v){return (v*(v+0.0245786)-0.000090537)/(v*(0.983729*v+0.4329510)+0.238081);}
  vec3 acesTonemap(vec3 linearSrgb){
   vec3 c=clamp(ACES_OUTPUT*rrtAndOdtFit(ACES_INPUT*linearSrgb),0.0,1.0);return mix(c*12.92,pow(c,vec3(1.0/2.4))*1.055-0.055,vec3(greaterThanEqual(c,vec3(0.00313067))));
  }
  vec3 srgbToLinear(vec3 c){return mix(c/12.92,pow((c+0.055)/1.055,vec3(2.4)),vec3(greaterThan(c,vec3(0.04045))));}
  // HQ lightmap decode for lightmaps exported from the game: two stacked coefficient halves (UV*(1,.5) and +(0,.5));
  // log luminance with residual, sqrt-coded chroma, SH directionality against the game-space normal (native (x,-y,z)).
  // Where one surface runs under another, the lightmap texels along the contact line were lit underneath the covering piece: their
  // stored light direction arrives from behind the surface they belong to (or is absent, for filler). An opaque surface cannot be
  // lit from behind, so such a texel holds no lighting for the part of it that is still visible, and plain bilinear filtering spreads
  // it into a row of dark teeth along a curved or diagonal contact line. A sample's four texels are checked against the surface's own
  // vertex normal; texels lit from behind (or with no direction) are left out and the rest are blended. Close-up samples only (one
  // screen pixel within one texel); distant ones keep the mip chain. MVM_LIGHTMAP_EDGE_OFF=1 = plain filtering.
  uniform bool uLightmapFill;
  void lightmapLitTexels(vec4 s1,vec4 a1,inout vec4 l0,inout vec4 l1){
   vec2 size=vec2(textureSize(uLightmapAtlas,0));vec2 t=vLightmap.xy*size-0.5;vec2 gx=dFdx(t),gy=dFdy(t);if(!uLightmapFill||max(dot(gx,gx),dot(gy,gy))>1.0)return;
   vec2 f=fract(t);ivec2 b=ivec2(floor(t)),coefRow=ivec2(0,int(vLightmap.z*size.y+0.5));vec3 g=normalize(vNormal);vec3 facing=vec3(-g.y,g.z,g.x);
   vec4 c0=vec4(0.0),c1=vec4(0.0);float kept=0.0;
   for(int i=0;i<4;i++){ivec2 o=ivec2(i&1,i>>1);vec4 q=texelFetch(uLightmapAtlas,b+o+coefRow,0);vec3 d=q.rgb*s1.rgb+a1.rgb;
    if(dot(d,d)>4e-4&&dot(d,facing)>0.0){float w=(o.x==1?f.x:1.0-f.x)*(o.y==1?f.y:1.0-f.y);c0+=texelFetch(uLightmapAtlas,b+o,0)*w;c1+=q*w;kept+=w;}}
   if(kept>1e-3&&kept<0.999){l0=c0/kept;l1=c1/kept;}
  }
  vec3 lightmapDiffuse(vec3 n,out vec3 ambientFloor){
   int id=int(vLightmap.w+0.5);vec4 s0=texelFetch(uLightmapCoef,ivec2(0,id),0),s1=texelFetch(uLightmapCoef,ivec2(1,id),0),a0=texelFetch(uLightmapCoef,ivec2(2,id),0),a1=texelFetch(uLightmapCoef,ivec2(3,id),0);
   vec4 l0=texture(uLightmapAtlas,vLightmap.xy),l1=texture(uLightmapAtlas,vLightmap.xy+vec2(0.0,vLightmap.z));lightmapLitTexels(s1,a1,l0,l1);
   float logL=(l0.w+l1.w*(1.0/255.0)-0.5/255.0)*s0.w+a0.w;vec3 uvw=l0.rgb*l0.rgb*s0.rgb+a0.rgb;float L=exp2(logL)-0.01858136;
   vec4 directional=l1*s1+a1;vec3 un=vec3(n.x,-n.y,n.z);float dir=uLightmapDebug==2?0.6:max(0.0,dot(directional,vec4(un.y,un.z,un.x,1.0)));
   vec3 lm=max(L*dir*uvw,vec3(0.0));
   // The minimum of this texel's stored first-order irradiance over every unit normal. It belongs to the local bake, including
   // its occlusion; an estimated native-sun subtraction must not erase it. Clamp to the actual surface value for rounding/debug.
   float minimum=max(0.0,directional.w-length(directional.xyz));ambientFloor=uRelight?min(lm,max(L*minimum*uvw,vec3(0.0))):vec3(0.0);return lm;
  }
  // Diffuse from SH3 incident lighting: standard cosine-lobe transfer (pi, 2pi/3, pi/4; Ramamoorthi & Hanrahan 2001) / pi,
  // in the exported data's basis signs.
  vec3 volumeDiffuse(vec3 n){
   vec3 u=vec3(n.x,-n.y,n.z);
   float b[9]=float[9](0.282095*3.14159265,-0.488603*u.y*2.0943951,0.488603*u.z*2.0943951,-0.488603*u.x*2.0943951,1.092548*u.x*u.y*0.78539816,-1.092548*u.y*u.z*0.78539816,0.315392*(3.0*u.z*u.z-1.0)*0.78539816,-1.092548*u.x*u.z*0.78539816,0.546274*(u.x*u.x-u.y*u.y)*0.78539816);
   vec3 e=vec3(0.0);for(int i=0;i<9;i++)e+=uVolSh[i]*b[i];return max(e/3.14159265,vec3(0.0));
  }
  vec3 volumeShade(vec3 albedo,vec2 uv){
   vec3 base=srgbToLinear(albedo);float m=0.0,r=0.7,ao=1.0;
   if(uMra){vec3 mra=texture(uMraTexture,uv).rgb;m=mra.r;r=clamp(mra.g,0.04,1.0);ao=mra.b;}
    atmPovWetSurface(m,base,r);
   vec3 n=normalize(uNormalToWorld*surfaceNormal(uv));vec3 diffuse=volumeDiffuse(n);vec3 color=base*(1.0-m)*diffuse*ao;
   if(uIbl){
    vec3 V=normalize(uNormalToWorld*(uEye-vWorldPosition));float ndv=max(dot(n,V),1e-4);vec3 F0=mix(vec3(0.04),base,m);vec3 R=reflect(-V,n);
    vec3 env=textureLod(uSkyCube,vec3(R.x,-R.y,R.z),r*6.0).rgb*uSkyLinear;
    vec3 d=vec3(n.x,-n.y,n.z);vec3 e=uSh[0]*0.282095+uSh[1]*(0.488603*d.y)+uSh[2]*(0.488603*d.z)+uSh[3]*(0.488603*d.x)+uSh[4]*(1.092548*d.x*d.y)+uSh[5]*(1.092548*d.y*d.z)+uSh[6]*(0.315392*(3.0*d.z*d.z-1.0))+uSh[7]*(1.092548*d.x*d.z)+uSh[8]*(0.546274*(d.x*d.x-d.y*d.y));
    float skyLum=dot(max(e,vec3(0.0))*uSkyLinear/3.14159265,vec3(0.2126,0.7152,0.0722));float mixing=clamp(dot(diffuse,vec3(0.2126,0.7152,0.0722))/max(skyLum,1e-4),0.0,1.0);
    vec4 c0=vec4(-1.0,-0.0275,-0.572,0.022),c1=vec4(1.0,0.0425,1.04,-0.04);vec4 q=r*c0+c1;float a004=min(q.x*q.x,exp2(-9.28*ndv))*q.x+q.y;vec2 AB=vec2(-1.04,1.04)*a004+q.zw;
    color+=env*(F0*AB.x+AB.y)*ao*mixing;
   }
   if(uObjectLights>0)color+=objectLighting(base,n,vWorldPosition,normalize(uEye-vWorldPosition),m,r);return color;
  }
  // Relight: the recorded sun's direct share is removed from the bake where its own shadow map says it reached the surface;
  // what remains (bounce, sky, lamps) is scaled by Map bounce and the user's sun is added with the live shadow map.
  float nativeSunVisibilityAt(vec3 p,vec3 n){
   if(!uShadows)return 1.0;
   vec3 d=p-uNativeShadowCenter;vec2 uv=vec2(dot(d,uNativeShadowRight),dot(d,uNativeShadowUp))/uShadowHalf*0.5+0.5;float z=dot(d,uNativeShadowForward)/uShadowDepth*0.5+0.5;
   if(uv.x<0.0||uv.y<0.0||uv.x>1.0||uv.y>1.0||z>1.0)return 1.0;
   float bias=(8.0+40.0*(1.0-max(dot(n,-uNativeShadowForward),0.0)))/(2.0*uShadowDepth);return shadowSoft(uNativeShadowMap,uv,z-bias);
  }
  float nativeSunVisibility(vec3 n){return nativeSunVisibilityAt(vWorldPosition,n);}
  // Luminance of the bake at another atlas point of this texel's lightmap (same coefficients, normal and filtering).
  float lightmapLumAt(vec2 uv,vec3 un,vec2 gx,vec2 gy,vec4 s0,vec4 s1,vec4 a0,vec4 a1){
   vec4 l0=textureGrad(uLightmapAtlas,uv,gx,gy),l1=textureGrad(uLightmapAtlas,uv+vec2(0.0,vLightmap.z),gx,gy);float L=exp2((l0.w+l1.w*(1.0/255.0)-0.5/255.0)*s0.w+a0.w)-0.01858136;
   float dir=uLightmapDebug==2?0.6:max(0.0,dot(l1*s1+a1,vec4(un.y,un.z,un.x,1.0)));return dot(max(L*dir*(l0.rgb*l0.rgb*s0.rgb+a0.rgb),vec3(0.0)),vec3(0.2126,0.7152,0.0722));
  }
  // The recorded sun's visibility to subtract. The live map is sharp and only approximates the bake's casters and its soft, texel-stepped
  // edge: where the two disagree the hard clamp left a near-black seam (map lit, bake shadowed) beside a bright band (map shadowed, bake
  // lit). With the seam guard (MVM_RELIGHT_SEAM_OFF=1 = the map alone) the visibility is bounded by what the bake itself holds: at most its
  // luminance above the texel's ambient floor; at most its luminance above the darkest lightmap texel nearby (the local bounce, when a
  // nearby texel is darker than the recorded sun alone) and at least its luminance above the brightest one less a full sun (when a nearby
  // texel holds at least that sun). Opposed bounds (wide penumbra, chart borders) leave the map's value inside their range. The tap step is
  // the screen footprint capped at 3 lightmap texels so distant/grazing floors cannot reach into neighbouring charts; derivatives are taken
  // before any early return (never in divergent control flow).
  uniform int uRelightSeam;
  // Where the recorded sun is taken out, at least this share of the bake stays: sky and bounce light never leave a sunlit surface
  // black. Without it the new sun's shadows on walls the recorded sun had lit came out pure black (uRelightSeam<3 = no floor).
  const float RELIGHT_SHADE=0.3,RELIGHT_SKY=0.35;
  float relightSunVisibility(vec3 n,float lum,vec3 ambientFloor){
   vec2 gx=dFdx(vLightmap.xy),gy=dFdy(vLightmap.xy);vec3 px=dFdx(vWorldPosition),py=dFdy(vWorldPosition);
   float v=nativeSunVisibility(n);if(uRelightSeam==0)return v;
   const vec3 Y=vec3(0.2126,0.7152,0.0722);float S=dot(uNativeSunLm,Y)*max(dot(n,-uNativeShadowForward),0.0);if(S<=1e-5)return v;
   float floorVis=clamp((lum-dot(ambientFloor,Y))/S,0.0,1.0);
   int id=int(vLightmap.w+0.5);vec4 c0=texelFetch(uLightmapCoef,ivec2(0,id),0),c1=texelFetch(uLightmapCoef,ivec2(1,id),0),k0=texelFetch(uLightmapCoef,ivec2(2,id),0),k1=texelFetch(uLightmapCoef,ivec2(3,id),0);
   vec2 size=vec2(textureSize(uLightmapAtlas,0));vec2 texel=clamp(max(length(gx*size),length(gy*size)),1.0,3.0)/size;vec3 un=vec3(n.x,-n.y,n.z);
   float lmin=lum,lmax=lum;const vec2 dirs[8]=vec2[8](vec2(1,0),vec2(-1,0),vec2(0,1),vec2(0,-1),vec2(0.7071,0.7071),vec2(-0.7071,0.7071),vec2(0.7071,-0.7071),vec2(-0.7071,-0.7071));
   for(int i=0;i<16;i++){float l=lightmapLumAt(vLightmap.xy+dirs[i&7]*(i<8?2.0:5.0)*texel,un,gx,gy,c0,c1,k0,k1);lmin=min(lmin,l);lmax=max(lmax,l);}
   float above=clamp((lum-lmin)/S,0.0,1.0);if(uRelightSeam>=4)above=mix(above,1.0,smoothstep(1.0,1.35,lmin/S));else if(lmin>=S)above=1.0;
   float hi=min(floorVis,above),lo=lmax>=S?clamp((lum-lmax+S)/S,0.0,1.0):0.0;if(uRelightSeam>=4)lo*=smoothstep(1.0,1.35,lmax/S);
   // The lower bound reads "a nearby texel holds a full sun" from brightness alone. Bounce light at least as bright as the recorded sun
   // at this angle (interiors, walls the sun grazes) passed it and lost its bake where the map says shadow: near-black patches on walls
   // the sun never reaches. A seam needs a shadow edge, so the bound is now capped by the brightest the live map gets within the same
   // reach (8 points, 5 taps out, through the lightmap-to-world footprint); with no lit point nearby the map's shadow stands.
   // uRelightSeam==1 = brightness alone.
   if(uRelightSeam>=2&&lo>v){float det=gx.x*gy.y-gy.x*gx.y;
    if(abs(det)>1e-12){float reach=v;for(int i=0;i<8;i++){vec2 o=dirs[i]*5.0*texel;vec2 ab=vec2(o.x*gy.y-gy.x*o.y,gx.x*o.y-o.x*gx.y)/det;reach=max(reach,nativeSunVisibilityAt(vWorldPosition+px*ab.x+py*ab.y,n));}lo=min(lo,reach);}}
   float vis=clamp(v,min(lo,hi),max(lo,hi));
   // The bake darkens contact lines, step edges and chart rims a little below the sunlit texels around them. Taking a whole sun from
   // such a texel left nothing, so faint contact shading turned into black lines and teeth under a custom sun. What is left after the
   // subtraction now stays at or above nine tenths of the ambient its brightest sunlit neighbour implies (that neighbour less one
   // sun), and never above the texel's own bake. uRelightSeam==2 (MVM_RELIGHT_DIP_OFF=1) = without this floor.
   if(uRelightSeam>=3&&lmax>S){float ambient=min(lum,0.9*(lmax-S));vis=min(vis,max(lum-ambient,0.0)/S);}
   return vis;
  }
  // MVM_LIGHTMAP_DEBUG=3 (relight only, raw output): R = bake luminance / recorded sun (x0.5), G = live-map visibility, B = the visibility subtracted.
  vec3 relightDebug(vec3 n){vec3 f;vec3 l=lightmapDiffuse(n,f);float lum=dot(l,vec3(0.2126,0.7152,0.0722));float S=dot(uNativeSunLm,vec3(0.2126,0.7152,0.0722))*max(dot(n,-uNativeShadowForward),0.0);
   return vec3(clamp(lum/max(S,1e-6)*0.5,0.0,1.0),nativeSunVisibility(n),relightSunVisibility(n,lum,f));}
  // What stays of the bake once the recorded sun is out. A surface the sun reached holds its light and the sky's: a texel with less than
  // both was never fully in the sun, whatever the map says. Without that a wall whose shade is as bright as the grazing sun alone lost
  // all of it on one side of that brightness and nothing on the other, a dark patch with a ragged edge. So the sky's light (RELIGHT_SKY of
  // a sun facing the surface) always stays, up to the texel's own. The sun also takes its own colour with it, so
  // the rest has the blue of the shade beside it; at most half of any channel goes that way and the brightness is not changed by it.
  // uRelightSeam==3 (MVM_RELIGHT_SKY_OFF=1) = one share, and the bake's sunlit colour.
  vec3 relightRemainder(vec3 n,vec3 lm,vec3 ambientFloor){
   const vec3 Y=vec3(0.2126,0.7152,0.0722);float lum=dot(lm,Y),facing=max(dot(n,-uNativeShadowForward),0.0);vec3 s0=uNativeSunLm*facing*relightSunVisibility(n,lum,ambientFloor);
   float least=uRelightSeam>=3?RELIGHT_SHADE:0.0;if(uRelightSeam>=4&&lum>1e-5)least=max(least,min(1.0,RELIGHT_SKY*dot(uNativeSunLm,Y)/lum));
   float keep=lum>1e-5?clamp((lum-dot(s0,Y))/lum,least,1.0):0.0;vec3 rest=lm*keep;
   if(uRelightSeam>=4&&keep<1.0&&lum>1e-5){vec3 shade=max(lm-uNativeSunLm*(lum*(1.0-keep)/max(dot(uNativeSunLm,Y),1e-6)),rest*0.5);rest=shade*(lum*keep/max(dot(shade,Y),1e-6));}
   return max(rest,ambientFloor);
  }
  vec3 relightLm(vec3 n,vec3 lm,vec3 ambientFloor){
   vec3 rest=relightRemainder(n,lm,ambientFloor);
   return rest*uBakeKeep+uRelightSunLm*max(dot(n,-normalize(uLightDirection)),0.0)*sunVisibility(n);
  }
  vec3 atmRelightLm(vec3 n,vec3 lm,vec3 ambientFloor){
   vec3 rest=relightRemainder(n,lm,ambientFloor);
   vec3 lamp=uAtmNight>0.0?atmLampShare(vWorldPosition,rest):vec3(0.0);
   return (rest-lamp)*uBakeKeep+lamp*mix(uBakeKeep,1.0,uAtmNight)+uRelightSunLm*max(dot(n,-normalize(uLightDirection)),0.0)*atmSunVisibility(n);
  }
  vec3 atmLightmapShade(vec3 albedo,vec2 uv){
   vec3 base=uLightmapDebug>0?vec3(0.214):srgbToLinear(albedo);float m=0.0,r=0.7,ao=1.0;
   if(uMra){vec3 mra=texture(uMraTexture,uv).rgb;m=mra.r;r=clamp(mra.g,0.04,1.0);ao=mra.b;}
   vec3 n=surfaceNormal(uv);vec2 wet=vec2(0.0);if(uAtmWetOn!=0)wet=atmWetSurface(vWorldPosition,normalize(vNormal),m,base,r,n);
   if(uAtmDebug==1)return vec3(wet.y,wet.x,atmOpenSky(vWorldPosition,normalize(vNormal)))*4.0;if(uAtmDebug==2)return vec3(atmPuddleNoise(vWorldPosition.xy),smoothstep(0.955,0.99,normalize(vNormal).z),0.0)*4.0;if(uAtmDebug==3)return vec3(step(mix(0.72,0.50,uAtmWet.y),atmPuddleNoise(vWorldPosition.xy)),uAtmWet.y,0.0)*4.0;
   vec3 ambientFloor;vec3 lm=lightmapDiffuse(n,ambientFloor);if(uRelight)lm=atmRelightLm(n,lm,ambientFloor);vec3 color=base*(1.0-m)*lm*ao;
   if(uIbl){
    vec3 V=normalize(uEye-vWorldPosition);float ndv=max(dot(n,V),1e-4);vec3 F0=mix(vec3(0.04),base,m);vec3 R=reflect(-V,n);
    vec3 env=textureLod(uSkyCube,vec3(R.x,-R.y,R.z),r*6.0).rgb*uSkyLinear;if(uAtmSky.x>0.0)env=atmSkyReflect(vWorldPosition,R,env);
    vec3 d=vec3(n.x,-n.y,n.z);vec3 e=uSh[0]*0.282095+uSh[1]*(0.488603*d.y)+uSh[2]*(0.488603*d.z)+uSh[3]*(0.488603*d.x)+uSh[4]*(1.092548*d.x*d.y)+uSh[5]*(1.092548*d.y*d.z)+uSh[6]*(0.315392*(3.0*d.z*d.z-1.0))+uSh[7]*(1.092548*d.x*d.z)+uSh[8]*(0.546274*(d.x*d.x-d.y*d.y));
    float skyLum=dot(max(e,vec3(0.0))*uSkyLinear/3.14159265,vec3(0.2126,0.7152,0.0722));float mixing=clamp(dot(lm,vec3(0.2126,0.7152,0.0722))/max(skyLum,1e-4),0.0,1.0);
    vec4 c0=vec4(-1.0,-0.0275,-0.572,0.022),c1=vec4(1.0,0.0425,1.04,-0.04);vec4 q=r*c0+c1;float a004=min(q.x*q.x,exp2(-9.28*ndv))*q.x+q.y;vec2 AB=vec2(-1.04,1.04)*a004+q.zw;
    color+=env*(F0*AB.x+AB.y)*ao*mixing;
   }
   if(uAtmWetOn!=0){
    // Wet: the direct light's highlight on the water film (GGX, shadow map and cloud shadow), and lightning on surfaces open to the sky.
    if(wet.x+wet.y>0.0){vec3 L=-normalize(uLightDirection);vec3 V=normalize(uEye-vWorldPosition);vec3 H=normalize(L+V);float ndl=max(dot(n,L),0.0),ndv=max(dot(n,V),1e-4),ndh=max(dot(n,H),0.0),vdh=max(dot(V,H),0.0);
     float a=max(r*r,0.0016);float a2=a*a;float dd=ndh*ndh*(a2-1.0)+1.0;float D=a2/(3.14159265*dd*dd);float k=a*0.5;float G=ndv/(ndv*(1.0-k)+k)*ndl/(ndl*(1.0-k)+k);float F=0.04+0.96*pow(1.0-vdh,5.0);
     color+=3.14159265*uAtmSunLm*min(D*G*F/max(4.0*ndv,1e-4),40.0)*atmSunVisibility(normalize(vNormal))*max(wet.x,wet.y);}
    if(uAtmFlash.w>0.0)color+=base*(1.0-m)*vec3(0.74,0.82,1.0)*uAtmFlash.w*0.45*atmOpenSky(vWorldPosition,normalize(vNormal))*(0.35+0.65*max(dot(n,uAtmFlash.xyz),0.0));
   }
   if(uObjectLights>0)color+=objectLighting(base,n,vWorldPosition,normalize(uEye-vWorldPosition),m,r);return color;
  }
  // Static world geometry without a baked lightmap gets the same film and ripple normals. Covered pixels return the exact dry
  // shading passed by the earlier MRA/fallback path; players and viewmodels never enable uAtmWetOn.
  vec3 atmUnbakedWet(vec3 albedo,vec2 uv,vec3 dry){
   vec3 base=srgbToLinear(albedo);float metal=0.0,rough=.7,ao=1.0;if(uMra){vec3 mra=texture(uMraTexture,uv).rgb;metal=mra.r;rough=clamp(mra.g,.04,1.0);ao=mra.b;}
   vec3 n=surfaceNormal(uv);vec2 water=atmWetSurface(vWorldPosition,normalize(vNormal),metal,base,rough,n);if(water.x+water.y<=.002)return dry;
   vec3 L=-normalize(uLightDirection),V=normalize(uEye-vWorldPosition),H=normalize(L+V);float ndl=max(dot(n,L),0.0),ndv=max(dot(n,V),1e-4),ndh=max(dot(n,H),0.0),vdh=max(dot(V,H),0.0);
   float a=max(rough*rough,.0016),a2=a*a,den=ndh*ndh*(a2-1.0)+1.0,D=a2/(3.14159265*den*den),k=a*.5;float G=ndv/(ndv*(1.0-k)+k)*ndl/(ndl*(1.0-k)+k);
   vec3 F0=mix(vec3(.04),base,metal),F=F0+(1.0-F0)*pow(1.0-vdh,5.0);float vis=atmSunVisibility(normalize(vNormal));
   vec3 color=base*(1.0-metal)*ao*((90.0/255.0)*srgbToLinear(max(skyAmbient(n),vec3(0.0)))+uAtmSunLm*ndl*vis);
   color+=uAtmSunLm*min(3.14159265*D*G/max(4.0*ndv,1e-4),40.0)*F*vis;
   if(uIbl){vec3 R=reflect(-V,n);vec3 env=textureLod(uSkyCube,vec3(R.x,-R.y,R.z),rough*6.0).rgb*uSkyLinear;env=atmSkyReflect(vWorldPosition,R,env);color+=env*(F0+(1.0-F0)*pow(1.0-ndv,5.0))*ao;}
   return acesTonemap(color*uExposure);
  }
  // Unbaked shading already supplies display-referred colour (including wet-film tonemapping). Add only the local radiance,
  // before the existing display-space fog; never re-expose or re-tonemap the base. Zero contribution returns it exactly.
  vec3 unbakedObjectShade(vec3 albedo,vec2 uv,vec3 shaded){
   if(uObjectLights==0||uEmissive>0.5)return shaded;
   vec3 base=srgbToLinear(albedo),n=surfaceNormal(uv);float metal=0.0,rough=.65;if(uMra){vec3 mr=texture(uMraTexture,uv).rgb;metal=mr.r;rough=mr.g;}
   if(uAtmWetOn!=0)atmWetSurface(vWorldPosition,normalize(vNormal),metal,base,rough,n);
   vec3 local=objectLighting(base,n,vWorldPosition,normalize(uEye-vWorldPosition),metal,rough)*uExposure;
   if(max(max(local.r,local.g),local.b)<=0.0)return shaded;
   vec3 color=srgbToLinear(shaded)+local;return mix(color*12.92,pow(color,vec3(1.0/2.4))*1.055-0.055,vec3(greaterThanEqual(color,vec3(0.00313067))));
  }
  // The atmosphere takes its own copy of this shading, so with the atmosphere off this path is the earlier one, instruction for instruction.
  vec3 lightmapShade(vec3 albedo,vec2 uv){
   if(uAtmActive!=0)return atmLightmapShade(albedo,uv);
   vec3 base=uLightmapDebug>0?vec3(0.214):srgbToLinear(albedo);float m=0.0,r=0.7,ao=1.0;
   if(uMra){vec3 mra=texture(uMraTexture,uv).rgb;m=mra.r;r=clamp(mra.g,0.04,1.0);ao=mra.b;}
   vec3 n=surfaceNormal(uv);vec3 ambientFloor;vec3 lm=lightmapDiffuse(n,ambientFloor);if(uRelight)lm=relightLm(n,lm,ambientFloor);vec3 color=base*(1.0-m)*lm*ao;
   if(uIbl){
    vec3 V=normalize(uEye-vWorldPosition);float ndv=max(dot(n,V),1e-4);vec3 F0=mix(vec3(0.04),base,m);vec3 R=reflect(-V,n);
    vec3 env=textureLod(uSkyCube,vec3(R.x,-R.y,R.z),r*6.0).rgb*uSkyLinear;
    vec3 d=vec3(n.x,-n.y,n.z);vec3 e=uSh[0]*0.282095+uSh[1]*(0.488603*d.y)+uSh[2]*(0.488603*d.z)+uSh[3]*(0.488603*d.x)+uSh[4]*(1.092548*d.x*d.y)+uSh[5]*(1.092548*d.y*d.z)+uSh[6]*(0.315392*(3.0*d.z*d.z-1.0))+uSh[7]*(1.092548*d.x*d.z)+uSh[8]*(0.546274*(d.x*d.x-d.y*d.y));
    float skyLum=dot(max(e,vec3(0.0))*uSkyLinear/3.14159265,vec3(0.2126,0.7152,0.0722));float mixing=clamp(dot(lm,vec3(0.2126,0.7152,0.0722))/max(skyLum,1e-4),0.0,1.0);
    vec4 c0=vec4(-1.0,-0.0275,-0.572,0.022),c1=vec4(1.0,0.0425,1.04,-0.04);vec4 q=r*c0+c1;float a004=min(q.x*q.x,exp2(-9.28*ndv))*q.x+q.y;vec2 AB=vec2(-1.04,1.04)*a004+q.zw;
    color+=env*(F0*AB.x+AB.y)*ao*mixing;
   }
   if(uObjectLights>0)color+=objectLighting(base,n,vWorldPosition,normalize(uEye-vWorldPosition),m,r);return color;
  }
  // Scene-linear export (uHdrOutput): tonemapped surfaces write their exposure-applied linear radiance; display-referred surfaces are
  // linearized. Off, the expressions are the 8-bit display path unchanged.
  uniform bool uHdrOutput;vec3 toneOut(vec3 c){return uHdrOutput?c:acesTonemap(c);}vec3 displayOut(vec3 c){return uHdrOutput?srgbToLinear(clamp(c,0.0,1.0)):c;}
  #ifdef MVM_SKY_DOME
  // Sky dome (SourceSkyDome): 1 Lit = tonemapped, fogged unlit emission; 2 the tracer's background = linear unfogged emission with the
  // eye distance in alpha; 3 Material view = the texture.
  uniform int uSkyDome;
  uniform float uSkyPanoramaTurns;
  vec2 skyMaterialUv(){
   if(uSkyPanoramaTurns>1.0)return vec2(vUv.x,uFlipV?1.0-vUv.y:vUv.y);
   // Native camera space uses (glTF X, -Z, Y); decoded BGRA row zero is the PNG's top.
   vec3 ray=normalize(vWorldPosition-uEye);
   return vec2(0.5+atan(-ray.y,ray.x)/6.28318530718+uSkyPanoramaTurns,
               0.5-asin(clamp(ray.z,-1.0,1.0))/3.14159265359);
  }
  #endif
  """+SmokeRasterGlsl+"""
  vec3 sourceMeleeSrgb(vec3 c){return mix(c*12.92,1.055*pow(c,vec3(1.0/2.4))-0.055,vec3(greaterThan(c,vec3(0.0031308))));}
  vec4 sourceSurfaceColor(vec4 tex){
   return uSourceMeleeSurface?vec4(sourceMeleeSrgb(srgbToLinear(tex.rgb)*uColor.rgb),tex.a*uColor.a):tex*uColor;
  }
  vec3 sourceSurfaceEmission(vec2 uv){
   if(uNativeGlow!=0){vec3 g=texture(uMraTexture,uv).a*uNativeEmission*(uNativeGlow==2?srgbToLinear(texture(uTexture,uv).rgb):vec3(1.0));float most=max(g.r,max(g.g,g.b));return most>4.0?g*(4.0/most):g;}
   if(!uSourceMeleeSurface)return vec3(0.0);
   return uSourceMeleeMask?srgbToLinear(texture(uMraTexture,uv).rgb)*uNativeEmission:uNativeEmission;
  }
  vec3 sourceSurfaceDisplay(vec3 lit,vec2 uv){
   if(!uSourceMeleeSurface&&uNativeGlow==0||all(equal(uNativeEmission,vec3(0.0))))return displayOut(applyFog(lit));
   vec3 linear=srgbToLinear(max(lit,vec3(0.0)))+sourceSurfaceEmission(uv)*uExposure;
   return uHdrOutput?applyFogWith(linear,uFogColorLinear,uFogDirLinear):applyFog(sourceMeleeSrgb(linear));
  }
  void shadeMaterial(){outBlend=vec4(1.0);
  #ifdef MVM_SKY_DOME
  if(uSkyDome>0){if(uDataPass)discard;vec3 st=texture(uTexture,skyMaterialUv()).rgb;if(uSkyDome==3){outColor=vec4(st,1.0);return;}vec3 e=srgbToLinear(st)*uColor.rgb;if(uSkyDome==2){outColor=vec4(e,length(vWorldPosition-uEye));return;}outColor=vec4(toneOut(applyFogWith(e,uFogColorLinear,uFogDirLinear)*uExposure),1.0);if(uWhiteWorldAmount>0.0)outColor.rgb=mix(outColor.rgb,vec3(1.0),uWhiteWorldAmount);return;}
  #endif
  if(uDataPass){vec2 duv=vec2(vUv.x,uFlipV?1.0-vUv.y:vUv.y);if(uFxMode!=0)discard;vec4 dc=texture(uTexture,duv)*uColor;if(uCutout){if(dc.a<uClip)discard;}else if(dc.a<0.5)discard;vec3 dn=surfaceNormal(duv);if(dot(dn,uEye-vWorldPosition)<0.0)dn=-dn;outColor=vec4(vec3(dot(dn,uRight),dot(dn,uUp),-dot(dn,uForward))*(uLayerGroup+1.0),dot(vWorldPosition-uEye,uForward));return;}if(uProfileFlat){outColor=vec4(0.5,0.5,0.5,1.0);return;}if(uViewportDisplayMode>=2){vec3 n=normalize(vNormal);float shade=0.35+0.65*abs(dot(n,normalize(uEye-vWorldPosition)));outColor=uViewportDisplayMode==3?vec4(0.55,0.75,0.88,1.0):vec4(vec3(0.62)*shade,1.0);return;}vec2 uv=vec2(vUv.x,uFlipV?1.0-vUv.y:vUv.y);vec4 tex=texture(uTexture,uv);if(uViewportDisplayMode==1){vec4 c=sourceSurfaceColor(tex);if(uCutout){if(c.a<uClip)discard;c.a=1.0;}if(c.a<0.01)discard;if(uPaintCount+uDecalCount>0&&uLayerGroup<0.5&&uFxMode==0&&!uNativeParticle){vec3 pn=normalize(vNormal);if(dot(pn,uEye-vWorldPosition)<0.0)pn=-pn;float pk;vec4 pc=paintAt(vWorldPosition,pn,paintFp,pk);c.rgb=mix(c.rgb,pc.rgb,pc.a);}outColor=c;outBlend=vec4(c.a);return;}if(uFxMode==4){vec4 sc,sk;if(!smokeFragment(sc,sk))discard;outColor=sc;outBlend=sk;return;}if(uFxMode==1){vec3 V=normalize(uEye-vWorldPosition);vec3 N=normalize(vNormal);vec3 T=normalize(cross(N,abs(N.z)>0.95?vec3(1.0,0.0,0.0):vec3(0.0,0.0,1.0)));vec3 B=cross(N,T);vec3 dn=texture(uFxDetailTexture,uv*uFxDetail.xy+uFxTime*uFxDetail.zw).xyz*2.0-1.0;vec3 nd=normalize(N+0.5*(T*dn.x+B*dn.y));float fa=1.0-clamp(abs(dot(surfaceNormal(uv),V)),0.0,1.0);float fc=1.0-clamp(abs(dot(nd,V)),0.0,1.0);float a=clamp(uFxShape.x*pow(fa,uFxShape.y),0.0,1.0);float bright=mix(uFxBright.z,uFxBright.w,clamp((length(uEye-vWorldPosition)-uFxBright.x)/max(uFxBright.y-uFxBright.x,1.0),0.0,1.0));vec3 e=(uFxBase*uFxColorMultiply*(1.0-fc)+uFxRim*pow(fc,uFxShape.z)+uFxEdge*pow(fc,uFxShape.w))*bright;outColor=vec4(toneOut(e*uExposure),a);return;}if(uFxMode==3){vec3 V=normalize(uEye-vWorldPosition);vec3 N=normalize(vNormal);float mk=texture(uFxDetailTexture,uv*uFxDetail.xy).r;float v=mk*uFxShape.x;float a=clamp(v,0.0,1.0)*uColor.a;if(a<0.01)discard;float edge=clamp(1.0-(v-1.0)*uFxDetail.z,0.0,1.0);vec3 base=uVolumeLit?volumeShade(tex.rgb*uColor.rgb,uv):srgbToLinear(tex.rgb*uColor.rgb)*0.6;vec3 e=uFxEdge*edge*uFxBright.x;outColor=vec4(toneOut((base+e)*uExposure),a);return;}if(uFxMode==2){vec2 flow=(texture(uFxFlowTexture,uv*uFxBright.xy+vec2(0.0,uFxTime*uFxBright.z)).rg-0.5)*vec2(uFxBright.w,0.0);float a=clamp(pow(texture(uFxDetailTexture,uv*uFxDetail.xy+uFxTime*uFxDetail.zw+flow).r,uFxShape.x)*uFxShape.y,0.0,1.0);float g=texture(uFxGradientTexture,uv).r;float ga=texture(uFxAlphaTexture,uv).r;float alpha=clamp(ga*(a+uFxShape.z),0.0,1.0)*clamp(uColor.a,0.0,1.0);vec3 e=(uFxBase*uFxEdge.x+uFxRim*uFxEdge.y)*g*a*clamp(uColor.a,0.0,1.0);outColor=vec4(toneOut(e*uExposure),alpha);return;}if(uFxMode==6){bool tar=uFxTex[6].z>0.5;float ma=clamp(pow(texture(uFxFlowTexture,uv*uFxTex[0].xy+uFxTex[0].zw+uFxTime*uFxTex[1].xy).r,uFxTex[1].z)*uFxTex[1].w,0.0,1.0);vec2 ub=uv*uFxTex[2].xy+uFxTex[2].zw+uFxTime*uFxTex[3].xy;if(tar){vec2 bs=vec2(textureSize(uFxGradientTexture,0));ub=clamp(ub,0.5/bs,1.0-0.5/bs);}float mb=clamp(pow(texture(uFxGradientTexture,ub).r,uFxTex[3].z)*uFxTex[3].w,0.0,1.0);vec4 c=texture(uFxDetailTexture,tar?uv*uFxTex[4].xy+uFxTex[4].zw+uFxTime*uFxTex[6].xy:clamp(uv*uFxTex[4].xy+uFxTex[4].zw+(uFxShape.y>0.5?vec2(vLightmap.z,0.0):vec2(0.0,vLightmap.z)),0.0,1.0));float mc=clamp(pow(uFxShape.x>0.5?c.r:c.a,uFxTex[5].x)*uFxTex[5].y,0.0,1.0);float alpha=clamp(ma*mb*mc*uColor.a,0.0,1.0);vec3 e=(uFxBase+uFxRim*clamp(pow(c.r,uFxTex[5].z)*uFxTex[5].w,0.0,1.0))*uColor.rgb*alpha;outColor=vec4(toneOut(e*uExposure),alpha);return;}if(uNativeParticle){vec2 uv2=vec2(vLightmap.x,uFlipV?1.0-vLightmap.y:vLightmap.y);vec4 nextTex=uNativeSubUv?texture(uTexture,uv2):tex;float mixFrame=uNativeSubUv?clamp(vLightmap.z,0.0,1.0):0.0;vec3 nativeRgb=mix(srgbToLinear(tex.rgb),srgbToLinear(nextTex.rgb),mixFrame)*uNativeEmission;float nativeAlpha=mix(tex.a,nextTex.a,mixFrame)*uColor.a;if(uNativeVertexColor){nativeRgb*=vLightmap.xyz;nativeAlpha*=clamp(-1.0-vLightmap.w,0.0,1.0);}if(nativeAlpha<(uFxMode==5?1e-4:0.01))discard;vec3 nativeE=applyFogWith(nativeRgb,uFogColorLinear,uFogDirLinear)*uExposure;if(uFxMode==5){if(uHdrOutput){outColor=vec4(nativeE*nativeAlpha,nativeAlpha);return;}float peak=max(1.0,max(nativeE.r,max(nativeE.g,nativeE.b)));float c=min(1.0,nativeAlpha*peak);if(c<0.01)discard;outColor=vec4(toneOut(nativeE*(nativeAlpha/c))*c,c);return;}outColor=vec4(toneOut(nativeE),nativeAlpha);return;}vec4 color=sourceSurfaceColor(tex);if(uCutout){if(color.a<uClip)discard;color.a=1.0;}if(color.a<0.01)discard;if(uPaintCount+uDecalCount>0&&uLayerGroup<0.5){vec3 pn=normalize(vNormal);if(dot(pn,uEye-vWorldPosition)<0.0)pn=-pn;paintHere=paintAt(vWorldPosition,pn,paintFp,paintKeep);color.rgb=mix(color.rgb,paintHere.rgb,uPhotographicPlateEnabled&&paintHere.a>0.0?1.0:paintHere.a);}if(uWhiteWorldAmount>0.0&&uLayerGroup<0.5)color.rgb=mix(color.rgb,vec3(1.0),uWhiteWorldAmount);if(uNativeUniformEmission){outColor=vec4(toneOut(applyFogWith(uWhiteWorldAmount>0.0&&uLayerGroup<0.5?mix(uNativeEmission,vec3(1.0),uWhiteWorldAmount):uNativeEmission,uFogColorLinear,uFogDirLinear)*uExposure),color.a);return;}if(uLightmaps&&vLightmap.w>-0.5&&uEmissive<0.5){if(uLightmapDebug==3&&uRelight){outColor=vec4(relightDebug(surfaceNormal(uv)),1.0);return;}outColor=vec4(toneOut(applyFogWith(lightmapShade(color.rgb,uv),uFogColorLinear,uFogDirLinear)*uExposure),color.a);return;}if(uVolumeLit&&uEmissive<0.5){outColor=vec4(toneOut(applyFogWith(volumeShade(color.rgb,uv)+sourceSurfaceEmission(uv),uFogColorLinear,uFogDirLinear)*uExposure),color.a);return;}if(uMra&&uEmissive<0.5){vec3 dry=mraShade(color.rgb,uv);outColor=vec4(sourceSurfaceDisplay(unbakedObjectShade(color.rgb,uv,uAtmWetOn!=0?atmUnbakedWet(color.rgb,uv,dry):dry),uv),color.a);return;}vec3 light=uEmissive>0.5?vec3(1.0):clamp((90.0/255.0)*skyAmbient(surfaceNormal(uv))+(190.0/255.0)*uSunTint*max(dot(surfaceNormal(uv),-normalize(uLightDirection)),0.0)*sunVisibility(normalize(vNormal)),0.0,1.0);vec3 dry=color.rgb*light;outColor=vec4(sourceSurfaceDisplay(unbakedObjectShade(color.rgb,uv,uAtmWetOn!=0&&uEmissive<0.5?atmUnbakedWet(color.rgb,uv,dry):dry),uv),color.a);}
  // A pale neutral material finish keeps the map white even under a dark saved sky. It is scoped to the actual world draw,
  // retaining its surface-light variation and depth; character/weapon/effect fragments and diagnostic passes are untouched.
  void main(){if(uPaintCount+uDecalCount>0)paintFp=length(fwidth(vWorldPosition));shadeMaterial();
   // The native surface still performed its cutout/alpha and paint evaluation. Replace its lighting, then retain the shared
   // turf, blood, colour-wave and white-world finish below. Scene objects and dropped weapons suspend this per mesh.
   bool photographicSurface=uPhotographicPlateEnabled&&uLayerGroup<2.5&&!uDataPass&&!uProfileFlat&&uViewportDisplayMode==0&&uFxMode==0&&!uNativeParticle;
  #ifdef MVM_SKY_DOME
   photographicSurface=photographicSurface&&uSkyDome==0;
  #endif
   if(photographicSurface){vec3 rawPlate=max(texture(uPhotographicPlate,gl_FragCoord.xy/max(uPhotographicPlateViewport,vec2(1.0))).rgb,vec3(0.0));vec3 plate=toneOut(applyFogWith(rawPlate,uFogColorLinear,uFogDirLinear)*uExposure);outColor.rgb=mix(plate,outColor.rgb,clamp(paintHere.a,0.0,1.0));}
   // Tints the lit result, so the map's lighting and shadows stay.
   if(uTurfCount>0&&uLayerGroup<0.5&&!uDataPass&&!uProfileFlat&&uViewportDisplayMode==0&&uFxMode==0&&!uNativeParticle){vec4 t=turf(vWorldPosition,normalize(vNormal));if(t.w>0.0){float l=dot(outColor.rgb,vec3(0.2126,0.7152,0.0722));float tl=dot(t.rgb,vec3(0.2126,0.7152,0.0722));outColor.rgb=mix(outColor.rgb,t.rgb*(l/max(tl,1e-3))*0.8,t.w);}}
   float bloodCover=0.0,waveDesat=0.0;
   if(uBloodCount>0&&uLayerGroup<0.5&&!uDataPass&&!uProfileFlat&&uViewportDisplayMode==0&&uFxMode==0&&!uNativeParticle){float b=blood(vWorldPosition,normalize(vNormal));bloodCover=b;if(b>0.0)outColor.rgb*=mix(vec3(1.0),uBloodStain,b);}
   if(uWaveCount>0&&uLayerGroup<1.5&&!uDataPass&&!uProfileFlat&&uViewportDisplayMode==0&&uFxMode==0&&!uNativeParticle){vec2 cw=colourWave(vWorldPosition);waveDesat=cw.x;float l=dot(outColor.rgb,vec3(0.2126,0.7152,0.0722));outColor.rgb=mix(outColor.rgb,vec3(l),cw.x)+uWaveGlowColor*cw.y*(uHdrOutput?1.0:0.35);}
   if(uWhiteWorldAmount<=0.0||uLayerGroup>=0.5||uDataPass||uProfileFlat||uViewportDisplayMode!=0||uFxMode!=0||uNativeParticle)return;
  #ifdef MVM_SKY_DOME
   if(uSkyDome>0)return;
  #endif
   vec3 lit=uHdrOutput?outColor.rgb:srgbToLinear(outColor.rgb);float light=max(dot(lit,vec3(0.2126,0.7152,0.0722)),0.0);
   vec3 white=vec3(0.75+1.5*light/(1.0+light));if(uWhiteWorldShadowDepthOffset!=0.0)white=max(vec3(0.02),vec3(2.25)+(white-vec3(2.25))*(1.0+uWhiteWorldShadowDepthOffset));
   vec3 wv=uHdrOutput?white:acesTonemap(white);if(uBloodWhiteWorld&&bloodCover>0.0)wv*=bloodStain(bloodCover,waveDesat);if(paintHere.a>0.0)wv*=paintStain(uHdrOutput?srgbToLinear(paintHere.rgb):paintHere.rgb,paintHere.a,paintKeep,waveDesat);outColor.rgb=mix(outColor.rgb,wv,uWhiteWorldAmount);}
  """;
 const string ShadowVertexShader="""
  #version 330 core
  layout(location=0) in vec3 aPosition;layout(location=2) in vec2 aUv;
  uniform vec3 uCenter,uR,uU,uF;uniform float uHalf,uDepth;
  uniform bool uActorEnabled;uniform vec3 uActorOrigin;uniform float uActorCos,uActorSin;
  out vec2 vUv;
  void main(){vec3 p=aPosition;if(uActorEnabled)p=vec3(uActorCos*p.x-uActorSin*p.y,uActorSin*p.x+uActorCos*p.y,p.z)+uActorOrigin;vec3 d=p-uCenter;gl_Position=vec4(dot(d,uR)/uHalf,dot(d,uU)/uHalf,dot(d,uF)/uDepth,1.0);vUv=aUv;}
  """;
 const string ShadowFragmentShader="""
  #version 330 core
  in vec2 vUv;uniform sampler2D uTexture;uniform bool uFlipV;uniform float uAlpha,uClip;
  void main(){if(texture(uTexture,vec2(vUv.x,uFlipV?1.0-vUv.y:vUv.y)).a*uAlpha<uClip)discard;}
  """;
 // Sun shadow map: orthographic depth along the recovered sun axis, centred on the camera and snapped
 // to whole texels so a fixed camera always produces identical shadows. Extent, bias and 3x3 filter are inferred.
 public const int ShadowSize=4096;public const int InteractiveShadowSize=2048;public const double ShadowHalfCm=6000,ShadowDepthCm=20000;
 const double StaticShadowShiftThresholdCm=500;
 int shadowProgram,shadowFramebuffer,shadowTexture,shCenterLoc,shRLoc,shULoc,shFLoc,shHalfLoc,shDepthLoc,shActorEnabledLoc,shActorOriginLoc,shActorCosLoc,shActorSinLoc,shFlipVLoc,shAlphaLoc;
 int shadowFramebufferFull,shadowTextureFull,shadowFramebufferHalf,shadowTextureHalf,staticShadowFramebuffer,staticShadowTexture;
 bool staticShadowValid,staticShadowAlpha,staticShadowMaskCutout;Point3D staticShadowCenter;Vector3D staticShadowSun;int staticShadowCasters;
 Point3D lastCustomShadowCenter,lastNativeShadowCenter;int lastCustomShadowSize=ShadowSize;
 bool nativeStaticValid,nativeStaticAlpha,nativeStaticMaskCutout;Point3D nativeStaticCenter;Vector3D nativeStaticSun;int nativeStaticCasters;
 int nativeShadowTexture,nativeShadowFramebuffer,mNativeCenterLoc=-1,mNativeRightLoc,mNativeUpLoc,mNativeForwardLoc,mRelightLoc=-1,mNativeSunLmLoc,mRelightSunLmLoc,mBakeKeepLoc,mRelightSeamLoc;
 public bool RelightEnabled {get;private set;}
 int mShadowsLoc=-1,mShadowCenterLoc,mShadowRightLoc,mShadowUpLoc,mShadowForwardLoc,mShadowHalfLoc,mShadowDepthLoc,mShadowTexelLoc;
 public bool SourceShadowsEnabled {get;private set;}
 public int LastShadowCastersDrawn {get;private set;}
 static (int Framebuffer,int Texture) CreateShadowTarget(int size,string label)
 {
  var texture=GL.GenTexture();GL.ActiveTexture(TextureUnit.Texture2);GL.BindTexture(TextureTarget.Texture2D,texture);
  GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.DepthComponent32f,size,size,0,GlPixelFormat.DepthComponent,PixelType.Float,IntPtr.Zero);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
  GL.ActiveTexture(TextureUnit.Texture0);
  GL.GetInteger(GetPName.FramebufferBinding,out var prior);
  var framebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);
  GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,TextureTarget.Texture2D,texture,0);GL.DrawBuffer(DrawBufferMode.None);GL.ReadBuffer(ReadBufferMode.None);
  var status=GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);GL.BindFramebuffer(FramebufferTarget.Framebuffer,prior);
  if(status!=FramebufferErrorCode.FramebufferComplete){GL.DeleteFramebuffer(framebuffer);GL.DeleteTexture(texture);throw new InvalidOperationException(label+" framebuffer incomplete: "+status);}
  return (framebuffer,texture);
 }
 void EnsureInteractiveShadowMaps()
 {
  if(shadowFramebufferHalf!=0)return;
  (shadowFramebufferHalf,shadowTextureHalf)=CreateShadowTarget(InteractiveShadowSize,"Interactive shadow");
  (staticShadowFramebuffer,staticShadowTexture)=CreateShadowTarget(InteractiveShadowSize,"Static shadow");
 }
 void InitializeShadows()
 {
  var vert=Compile(ShaderType.VertexShader,ShadowVertexShader);var frag=Compile(ShaderType.FragmentShader,ShadowFragmentShader);
  shadowProgram=GL.CreateProgram();GL.AttachShader(shadowProgram,vert);GL.AttachShader(shadowProgram,frag);GL.LinkProgram(shadowProgram);GL.GetProgram(shadowProgram,GetProgramParameterName.LinkStatus,out var linked);if(linked==0)throw new InvalidOperationException("OpenGL shadow program rejected: "+GL.GetProgramInfoLog(shadowProgram));GL.DeleteShader(vert);GL.DeleteShader(frag);
  int L(string n)=>GL.GetUniformLocation(shadowProgram,n);
  shCenterLoc=L("uCenter");shRLoc=L("uR");shULoc=L("uU");shFLoc=L("uF");shHalfLoc=L("uHalf");shDepthLoc=L("uDepth");shActorEnabledLoc=L("uActorEnabled");shActorOriginLoc=L("uActorOrigin");shActorCosLoc=L("uActorCos");shActorSinLoc=L("uActorSin");shFlipVLoc=L("uFlipV");shAlphaLoc=L("uAlpha");shClipLoc=L("uClip");
  GL.UseProgram(shadowProgram);GL.Uniform1(L("uTexture"),0);
  int M(string n)=>GL.GetUniformLocation(program,n);
  mShadowsLoc=M("uShadows");mShadowCenterLoc=M("uShadowCenter");mShadowRightLoc=M("uShadowRight");mShadowUpLoc=M("uShadowUp");mShadowForwardLoc=M("uShadowForward");mShadowHalfLoc=M("uShadowHalf");mShadowDepthLoc=M("uShadowDepth");mShadowTexelLoc=M("uShadowTexel");
  GL.UseProgram(program);GL.Uniform1(M("uShadowMap"),2);GL.Uniform1(mShadowsLoc,0);
  (shadowFramebufferFull,shadowTextureFull)=CreateShadowTarget(ShadowSize,"Shadow");
  shadowFramebuffer=shadowFramebufferFull;shadowTexture=shadowTextureFull;
 }
 static Vector3D Axis(Vector3D v){v.Normalize();return v;}
 void EnsureNativeShadowMap()
 {
  if(nativeShadowFramebuffer!=0)return;GL.GetInteger(GetPName.FramebufferBinding,out var prior);
  nativeShadowTexture=GL.GenTexture();GL.ActiveTexture(TextureUnit.Texture9);GL.BindTexture(TextureTarget.Texture2D,nativeShadowTexture);
  GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.DepthComponent32f,ShadowSize,ShadowSize,0,GlPixelFormat.DepthComponent,PixelType.Float,IntPtr.Zero);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);GL.ActiveTexture(TextureUnit.Texture0);
  nativeShadowFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,nativeShadowFramebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,TextureTarget.Texture2D,nativeShadowTexture,0);GL.DrawBuffer(DrawBufferMode.None);GL.ReadBuffer(ReadBufferMode.None);
  var status=GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);GL.BindFramebuffer(FramebufferTarget.Framebuffer,prior);if(status!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("Relight shadow framebuffer incomplete: "+status);
  int M(string n)=>GL.GetUniformLocation(program,n);mNativeCenterLoc=M("uNativeShadowCenter");mNativeRightLoc=M("uNativeShadowRight");mNativeUpLoc=M("uNativeShadowUp");mNativeForwardLoc=M("uNativeShadowForward");GL.UseProgram(program);GL.Uniform1(M("uNativeShadowMap"),9);
 }
 void SetRelight(bool on,CompositionSettings environment,ReplayFrame frame)
 {
  if(mRelightLoc<0){int M(string n)=>GL.GetUniformLocation(program,n);mRelightLoc=M("uRelight");mNativeSunLmLoc=M("uNativeSunLm");mRelightSunLmLoc=M("uRelightSunLm");mBakeKeepLoc=M("uBakeKeep");mRelightSeamLoc=M("uRelightSeam");}
  RelightEnabled=on;GL.UseProgram(program);GL.Uniform1(mRelightLoc,on?1:0);if(!on)return;
  // Seam guard (relightSunVisibility): 2 = on, its lower bound capped by the live map's nearby visibility; MVM_RELIGHT_SEAM_REACH_OFF=1 =
  // the previous guard without that cap (1); MVM_RELIGHT_SEAM_OFF=1 = the live map alone (0).
  GL.Uniform1(mRelightSeamLoc,Environment.GetEnvironmentVariable("MVM_RELIGHT_SEAM_OFF")=="1"?0:Environment.GetEnvironmentVariable("MVM_RELIGHT_SEAM_REACH_OFF")=="1"?1:Environment.GetEnvironmentVariable("MVM_RELIGHT_DIP_OFF")=="1"?2:Environment.GetEnvironmentVariable("MVM_RELIGHT_SKY_OFF")=="1"?3:4);
  var t=LoadTraceSettings();var tint=EnvironmentSunTint(environment);var k=t.SunIntensity/Math.PI;var strength=environment.CustomLighting?environment.SunIntensity:1;
  GL.Uniform3(mNativeSunLmLoc,(float)(k*t.SunColor.R),(float)(k*t.SunColor.G),(float)(k*t.SunColor.B));GL.Uniform3(mRelightSunLmLoc,(float)(k*t.SunColor.R*tint.R*strength),(float)(k*t.SunColor.G*tint.G*strength),(float)(k*t.SunColor.B*tint.B*strength));GL.Uniform1(mBakeKeepLoc,(float)(environment.CustomLighting?environment.BakedBounce:1));
  if(SourceShadowsEnabled){EnsureNativeShadowMap();DrawShadowMap(frame,sourceLight!.SunDirectionNative,true);}
  else{var n=Axis(sourceLight!.SunDirectionNative);GL.UseProgram(program);if(mNativeForwardLoc>=0)GL.Uniform3(mNativeForwardLoc,(float)n.X,(float)n.Y,(float)n.Z);}
 }
 void DrawShadowMap(ReplayFrame frame,Vector3D effectiveSun,bool native=false)
 {
  var alphaOn=Environment.GetEnvironmentVariable("MVM_SOURCE_ALPHA_OFF")!="1";
  var interactive=AtmosphereInteractionActive&&layerMask is null;
  var activeSize=!native&&interactive?InteractiveShadowSize:ShadowSize;
  if(!native)
  {
   if(interactive){EnsureInteractiveShadowMaps();shadowFramebuffer=shadowFramebufferHalf;shadowTexture=shadowTextureHalf;}
   else{shadowFramebuffer=shadowFramebufferFull;shadowTexture=shadowTextureFull;}
  }
  var sun=Axis(effectiveSun);var up=Math.Abs(sun.Z)>.99?new Vector3D(1,0,0):new Vector3D(0,0,1);
  var r=Axis(Vector3D.CrossProduct(sun,up));var u=Axis(Vector3D.CrossProduct(r,sun));var texel=2*ShadowHalfCm/activeSize;
  var eye=new Vector3D(frame.Camera.X,frame.Camera.Y,frame.Camera.Z);
  double sr=Math.Floor(Vector3D.DotProduct(eye,r)/texel)*texel,su=Math.Floor(Vector3D.DotProduct(eye,u)/texel)*texel,sf=Vector3D.DotProduct(eye,sun);
  var c=r*sr+u*su+sun*sf;var center=new Point3D(c.X,c.Y,c.Z);
  var reuseState=CaptureShadowReuse(frame,effectiveSun,native);
  if(ReuseShadowMap(native,reuseState))
  {
   GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);GL.DepthMask(true);GL.Disable(EnableCap.CullFace);
   BindShadowMap(native,native?lastNativeShadowCenter:lastCustomShadowCenter,r,u,sun,native?ShadowSize:lastCustomShadowSize);return;
  }
  // Native relight shadow map holds static world geometry only: during interactive playback/flying, reuse it while the
  // sun is unchanged and the camera stays within 5 m of the last built shadow center.
  if(native&&interactive&&nativeStaticValid&&nativeStaticAlpha==alphaOn&&nativeStaticMaskCutout==maskCutoutForFrame
   &&(sun-nativeStaticSun).LengthSquared<=1e-10&&(center-nativeStaticCenter).LengthSquared<=StaticShadowShiftThresholdCm*StaticShadowShiftThresholdCm)
  {
   LastShadowCastersDrawn=nativeStaticCasters;lastNativeShadowCenter=nativeStaticCenter;
   RememberShadowMap(true,reuseState);
   GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);GL.DepthMask(true);GL.Disable(EnableCap.CullFace);
   BindShadowMap(true,nativeStaticCenter,r,u,sun,ShadowSize);return;
  }
  GL.GetInteger(GetPName.FramebufferBinding,out var prior);
  GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);GL.DepthMask(true);GL.Disable(EnableCap.CullFace);
  LastShadowCastersDrawn=0;GL.ActiveTexture(TextureUnit.Texture0);
  void Cast(GpuMesh mesh){var cut=alphaOn&&mesh.Material.AlphaTexture!=0&&!mesh.Material.SourceTranslucent;var mask=MaskClipFor(mesh.Material,alphaOn&&mesh.Material.AlphaTexture!=0);GL.Uniform1(shClipLoc,cut?mesh.Material.Clip:mask>0?mask:.01f);GL.Uniform1(shFlipVLoc,mesh.Material.FlipV?1:0);GL.Uniform1(shAlphaLoc,mesh.Material.A);GL.BindTexture(TextureTarget.Texture2D,cut?mesh.Material.AlphaTexture:mesh.Material.Texture);GL.BindVertexArray(mesh.VertexArray);GL.DrawElements(PrimitiveType.Triangles,mesh.Indices,DrawElementsType.UnsignedInt,0);LastShadowCastersDrawn++;}
  void SetShadowUniforms(Point3D at)
  {
   GL.UseProgram(shadowProgram);
   GL.Uniform3(shCenterLoc,(float)at.X,(float)at.Y,(float)at.Z);GL.Uniform3(shRLoc,(float)r.X,(float)r.Y,(float)r.Z);GL.Uniform3(shULoc,(float)u.X,(float)u.Y,(float)u.Z);GL.Uniform3(shFLoc,(float)sun.X,(float)sun.Y,(float)sun.Z);
   GL.Uniform1(shHalfLoc,(float)ShadowHalfCm);GL.Uniform1(shDepthLoc,(float)ShadowDepthCm);GL.Uniform1(shActorEnabledLoc,0);
  }
  void DrawStaticWorld(Point3D at)
  {
   var planes=new[]{new ClipPlane(r,at,ShadowHalfCm),new ClipPlane(-r,at,ShadowHalfCm),new ClipPlane(u,at,ShadowHalfCm),new ClipPlane(-u,at,ShadowHalfCm),new ClipPlane(sun,at,ShadowDepthCm),new ClipPlane(-sun,at,ShadowDepthCm)};
   var slow=new List<GpuMesh>();
   GL.UseProgram(shadowFastProgram);GL.Uniform3(sfCenterLoc,(float)at.X,(float)at.Y,(float)at.Z);GL.Uniform3(sfRLoc,(float)r.X,(float)r.Y,(float)r.Z);GL.Uniform3(sfULoc,(float)u.X,(float)u.Y,(float)u.Z);GL.Uniform3(sfFLoc,(float)sun.X,(float)sun.Y,(float)sun.Z);GL.Uniform1(sfHalfLoc,(float)ShadowHalfCm);GL.Uniform1(sfDepthLoc,(float)ShadowDepthCm);GL.Uniform1(sfActorEnabledLoc,0);
   foreach(var item in items)
   {
    var mesh=item.Mesh;if(mesh.Material.Blend||alphaOn&&mesh.Material.SourceTranslucent||mesh.Material.Emissive)continue;if(shadowCells.Count>0&&ShadowCellEligible(mesh.Material))continue;
    var any=false;for(var k=item.First;k<item.First+item.Count&&!any;k++)any=Visible(world[k],planes);if(!any)continue;
    if(mesh.Material.OpaqueAlpha&&mesh.Material.A>=1f&&!(alphaOn&&mesh.Material.AlphaTexture!=0)){GL.BindVertexArray(mesh.VertexArray);GL.DrawElements(PrimitiveType.Triangles,mesh.Indices,DrawElementsType.UnsignedInt,0);LastShadowCastersDrawn++;}
    else slow.Add(mesh);
   }
   foreach(var cell in shadowCells)if(Visible(cell,planes)){GL.BindVertexArray(cell.VertexArray);GL.DrawElements(PrimitiveType.Triangles,cell.Indices,DrawElementsType.UnsignedInt,0);LastShadowCastersDrawn++;}
   SetShadowUniforms(at);
   foreach(var mesh in slow)Cast(mesh);
  }
  var activeCenter=center;
  if(!native&&interactive)
  {
   // Interactive playback/flying: cache static world depth in a dedicated 2048x2048 FBO and rebuild it only when
   // sun/cutout settings change or the camera shifts > 5 m. Blit static depth and draw only dynamic casters on top.
   var reuseStatic=staticShadowValid&&staticShadowAlpha==alphaOn&&staticShadowMaskCutout==maskCutoutForFrame
    &&(sun-staticShadowSun).LengthSquared<=1e-10&&(center-staticShadowCenter).LengthSquared<=StaticShadowShiftThresholdCm*StaticShadowShiftThresholdCm;
   if(reuseStatic)activeCenter=staticShadowCenter;
   else
   {
    GL.BindFramebuffer(FramebufferTarget.Framebuffer,staticShadowFramebuffer);GL.Viewport(0,0,activeSize,activeSize);GL.Clear(ClearBufferMask.DepthBufferBit);
    DrawStaticWorld(activeCenter);
    staticShadowValid=true;staticShadowCenter=activeCenter;staticShadowSun=sun;staticShadowAlpha=alphaOn;staticShadowMaskCutout=maskCutoutForFrame;staticShadowCasters=LastShadowCastersDrawn;
   }
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,staticShadowFramebuffer);
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,shadowFramebufferHalf);
   GL.BlitFramebuffer(0,0,activeSize,activeSize,0,0,activeSize,activeSize,ClearBufferMask.DepthBufferBit,BlitFramebufferFilter.Nearest);
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,shadowFramebufferHalf);GL.Viewport(0,0,activeSize,activeSize);
   SetShadowUniforms(activeCenter);
  }
  else
  {
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,native?nativeShadowFramebuffer:shadowFramebuffer);GL.Viewport(0,0,activeSize,activeSize);GL.Clear(ClearBufferMask.DepthBufferBit);
   DrawStaticWorld(activeCenter);
   if(native)
   {
    nativeStaticValid=true;nativeStaticCenter=activeCenter;nativeStaticSun=sun;nativeStaticAlpha=alphaOn;nativeStaticMaskCutout=maskCutoutForFrame;nativeStaticCasters=LastShadowCastersDrawn;lastNativeShadowCenter=activeCenter;
    RememberShadowMap(true,reuseState);GL.BindFramebuffer(FramebufferTarget.Framebuffer,prior);BindShadowMap(true,activeCenter,r,u,sun,ShadowSize);return;
   }
  }
  if(ActorAt(frame) is { } sample&&LayerPresent(LayerPlayers))
  {
   var runIndex=Environment.GetEnvironmentVariable("MVM_ACTOR_STATIC_POSE")=="1"?-1:secondActor!.RunPoseIndex(sample);var angle=-sample.SourceViewYawDeg*Math.PI/180;
   GL.Uniform1(shActorEnabledLoc,1);GL.Uniform3(shActorOriginLoc,(float)sample.NativeRootCm.X,(float)sample.NativeRootCm.Y,(float)(sample.NativeRootCm.Z-RecordedSecondActor.FeetOffsetCm));GL.Uniform1(shActorCosLoc,(float)Math.Cos(angle));GL.Uniform1(shActorSinLoc,(float)Math.Sin(angle));
   try{foreach(var mesh in runIndex<0?actorModels:actorRunModels[runIndex])Cast(mesh);}finally{GL.Uniform1(shActorEnabledLoc,0);}
  }
  if(LayerPresent(LayerPlayers))DrawPlayerShadows(frame,alphaOn);
  if(LayerPresent(LayerWorld)){DrawObjectShadows();DrawDroppedWeaponShadows();}
  if(LayerPresent(LayerEffects))DrawMomentShadows();
  if(frame.BoltPresent&&LayerPresent(LayerEffects))foreach(var mesh in bolt)Cast(mesh);
  lastCustomShadowCenter=activeCenter;lastCustomShadowSize=activeSize;
  RememberShadowMap(false,reuseState);GL.BindFramebuffer(FramebufferTarget.Framebuffer,prior);BindShadowMap(false,activeCenter,r,u,sun,activeSize);
 }
 void BindShadowMap(bool native,Point3D center,Vector3D r,Vector3D u,Vector3D sun,int shadowSize=ShadowSize)
 {
  GL.BindVertexArray(0);
  if(native)
  {
   GL.UseProgram(program);
   GL.Uniform3(mNativeCenterLoc,(float)center.X,(float)center.Y,(float)center.Z);GL.Uniform3(mNativeRightLoc,(float)r.X,(float)r.Y,(float)r.Z);GL.Uniform3(mNativeUpLoc,(float)u.X,(float)u.Y,(float)u.Z);GL.Uniform3(mNativeForwardLoc,(float)sun.X,(float)sun.Y,(float)sun.Z);
   GL.ActiveTexture(TextureUnit.Texture9);GL.BindTexture(TextureTarget.Texture2D,nativeShadowTexture);GL.ActiveTexture(TextureUnit.Texture0);return;
  }
  GL.UseProgram(program);GL.Uniform1(mShadowsLoc,1);
  GL.Uniform3(mShadowCenterLoc,(float)center.X,(float)center.Y,(float)center.Z);GL.Uniform3(mShadowRightLoc,(float)r.X,(float)r.Y,(float)r.Z);GL.Uniform3(mShadowUpLoc,(float)u.X,(float)u.Y,(float)u.Z);GL.Uniform3(mShadowForwardLoc,(float)sun.X,(float)sun.Y,(float)sun.Z);
  GL.Uniform1(mShadowHalfLoc,(float)ShadowHalfCm);GL.Uniform1(mShadowDepthLoc,(float)ShadowDepthCm);GL.Uniform1(mShadowTexelLoc,1f/shadowSize);lensShadow=(center,r,u,sun);
  GL.ActiveTexture(TextureUnit.Texture2);GL.BindTexture(TextureTarget.Texture2D,shadowTexture);GL.ActiveTexture(TextureUnit.Texture0);
 }
 // Depth pre-pass: the lighting shader contains discard, which disables early depth rejection, so every hidden
 // layer ran full PBR/fog/IBL/PCF. Opaque depth is laid down first with a trivial shader (same vertex shader,
 // invariant position); the lighting pass then tests against it without writing. MVM_GPU_PREPASS_OFF=1 disables it.
 const string PrepassFragmentShader="""
  #version 330 core
  in vec3 vNormal,vWorldPosition;in vec2 vUv;
  uniform sampler2D uTexture;uniform bool uFlipV,uCutout,uTestAlpha;uniform float uClip,uColorA;
  void main(){if(uCutout||uTestAlpha){float a=texture(uTexture,vec2(vUv.x,uFlipV?1.0-vUv.y:vUv.y)).a*uColorA;if(uCutout){if(a<uClip)discard;}else if(a<0.01)discard;}}
  """;
 const string ShadowFastFragmentShader="""
  #version 330 core
  void main(){}
  """;
 int prepassProgram,pEyeLoc,pForwardLoc,pRightLoc,pUpLoc,pTanHLoc,pTanVLoc,pNearLoc,pFarLoc,pActorEnabledLoc,pActorOriginLoc,pActorCosLoc,pActorSinLoc,pFlipLoc,pCutoutLoc,pTestLoc,pClipLoc,pColorALoc;
 int shadowFastProgram,sfCenterLoc,sfRLoc,sfULoc,sfFLoc,sfHalfLoc,sfDepthLoc,sfActorEnabledLoc;
 public bool PrepassEnabled {get;private set;}
 static int Link(string vertex,string fragment)
 {
  var v=Compile(ShaderType.VertexShader,vertex);var f=Compile(ShaderType.FragmentShader,fragment);var id=GL.CreateProgram();GL.AttachShader(id,v);GL.AttachShader(id,f);GL.LinkProgram(id);
  GL.GetProgram(id,GetProgramParameterName.LinkStatus,out var linked);if(linked==0)throw new InvalidOperationException("OpenGL program rejected: "+GL.GetProgramInfoLog(id));GL.DeleteShader(v);GL.DeleteShader(f);return id;
 }
 void InitializePrepass()
 {
  prepassProgram=Link(VertexShader,PrepassFragmentShader);int L(string n)=>GL.GetUniformLocation(prepassProgram,n);
  pEyeLoc=L("uEye");pForwardLoc=L("uForward");pRightLoc=L("uRight");pUpLoc=L("uUp");pTanHLoc=L("uTanH");pTanVLoc=L("uTanV");pNearLoc=L("uNear");pFarLoc=L("uFar");
  pActorEnabledLoc=L("uActorEnabled");pActorOriginLoc=L("uActorOrigin");pActorCosLoc=L("uActorCos");pActorSinLoc=L("uActorSin");pFlipLoc=L("uFlipV");pCutoutLoc=L("uCutout");pTestLoc=L("uTestAlpha");pClipLoc=L("uClip");pColorALoc=L("uColorA");
  GL.UseProgram(prepassProgram);GL.Uniform1(L("uTexture"),0);
  shadowFastProgram=Link(ShadowVertexShader,ShadowFastFragmentShader);int S(string n)=>GL.GetUniformLocation(shadowFastProgram,n);
  sfCenterLoc=S("uCenter");sfRLoc=S("uR");sfULoc=S("uU");sfFLoc=S("uF");sfHalfLoc=S("uHalf");sfDepthLoc=S("uDepth");sfActorEnabledLoc=S("uActorEnabled");
  GL.UseProgram(program);
 }
 static bool PrepassEligible(GpuMesh mesh,bool alphaOn)=>mesh.Material.A>=1f&&!mesh.Material.Blend&&!(alphaOn&&mesh.Material.SourceTranslucent);
 void PrepassMesh(GpuMesh mesh,bool alphaOn)
 {
  var cut=alphaOn&&mesh.Material.AlphaTexture!=0&&!mesh.Material.SourceTranslucent;var mask=MaskClipFor(mesh.Material,alphaOn&&mesh.Material.AlphaTexture!=0);var test=!cut&&mask<=0&&!(mesh.Material.OpaqueAlpha||!mesh.Material.Textured);
  GL.Uniform1(pCutoutLoc,cut||mask>0?1:0);GL.Uniform1(pTestLoc,test?1:0);
  // A MASK cutout tests the texture the colour pass binds, so the depth it lays down matches the surviving fragments.
  if(cut||test||mask>0){GL.Uniform1(pFlipLoc,mesh.Material.FlipV?1:0);GL.Uniform1(pClipLoc,mask>0?mask:mesh.Material.Clip);GL.Uniform1(pColorALoc,mesh.Material.A);GL.BindTexture(TextureTarget.Texture2D,cut?mesh.Material.AlphaTexture:mask>0&&hiForFrame&&mesh.Material.HiTexture!=0?mesh.Material.HiTexture:mesh.Material.Texture);}
  if(mesh.DoubleSided)GL.Disable(EnableCap.CullFace);else{GL.Enable(EnableCap.CullFace);GL.CullFace(TriangleFace.Back);}
  GL.BindVertexArray(mesh.VertexArray);GL.DrawElements(PrimitiveType.Triangles,mesh.Indices,DrawElementsType.UnsignedInt,0);
 }
 // The scene's map pack (built-in Pitt or a discovered pack): which recovered layers exist. Null = an unpacked scene, no layers.
 readonly MapPack? mapPack;
 readonly bool mapPreview;
 bool StreamWorldBatches=>mapPreview||!GltfScene.StartupLegacy&&mapPack is {BuiltIn:false,Placeholder:false};
 public GpuWorldRenderer(GltfScene source,RecordedSecondActor? actor=null):this(source,actor,false){}
 GpuWorldRenderer(GltfScene source,RecordedSecondActor? actor,bool mapPreview)
 {
  scene=source;secondActor=actor;mapPack=source.SourceMap;this.mapPreview=mapPreview;
  if(mapPreview)return;
  WorldRays.Bind(source);
  if(source.ReplayAnimation is not null||source.MatchWorld){InitializePlayers();InitializeDroppedWeapons();InitializeAbilities();}
 }
 internal static GpuWorldRenderer ForMapPreview(GltfScene scene)
 {
  scene.MatchWorld=false;
  return new(scene,null,true);
 }
 // The recovered actor at this frame, except in that player's own POV (SeekPov frame of #968): no body, shadow or traced geometry there.
 RecordedSecondActor.Sample? ActorAt(ReplayFrame frame)=>PlayerSource is not null||frame.IsOwnPovOf(RecordedSecondActor.Guid)||frame.HidesGuid((int)RecordedSecondActor.Guid)?null:secondActor?.Seek(frame.TimeMs);
 // ---- Launch prefetch (validated scene only; MVM_STARTUP_LEGACY=1 skips it). The renderer's hash-pinned CPU inputs decode
 // on workers while the GLB imports, and every world leaf is converted once as soon as scene and lightmaps exist, so
 // Initialize mostly uploads. Each input is awaited at the step that used to load it, so a refused input still fails
 // Initialize at that step. The first renderer of the validated scene takes it; others load as before.
 sealed class SourcePrefetch
 {
  public required Task<IReadOnlyDictionary<string,SourceTextureBindings.Texture>> Hi;public required Task<SourceLighting.Light> Light;public required Task<SourceMraBindings.Set> Mra;
  public required Task<SourceFog.Fog> Fog;public required Task<SourceIbl.Ibl> Ibl;public required Task<SourceLightmaps.Set> Lightmaps;public required Task<(float R,float G,float B)> Sky;
  public required Task<float[]> Volume;public required Task<IReadOnlyList<SourceNormalBindings.Binding>> Normals;public required Task<byte[]> WallPanel;
  public GltfScene? Scene;public Task<LeafData[]>? Leaves;public SourceLightmaps.Set? LeafLightmaps;
 }
 static SourcePrefetch? prefetch;static readonly object prefetchLock=new();SourcePrefetch? inputs;
 static T Ready<T>(Task<T> task)=>task.GetAwaiter().GetResult();
 internal static void PrefetchSourceInputs()
 {
  if(GltfScene.StartupLegacy)return;
  lock(prefetchLock)
  {
   if(prefetch is {Scene:null})return;// an unbound prefetch is reused; one bound to an earlier scene that never initialised is replaced
   var lightmaps=Task.Run(()=>SourceLightmaps.Load(ReplayClip.ExpectedSceneSha256));
   prefetch=new SourcePrefetch{Hi=Task.Run(SourceTextureBindings.DecodeAll),Light=Task.Run(SourceLighting.Load),Mra=Task.Run(SourceMraBindings.Load),Fog=Task.Run(SourceFog.Load),Ibl=Task.Run(SourceIbl.Load),
    Lightmaps=lightmaps,Sky=Task.Run(SourceLightmaps.SkyRadiance),Volume=Task.Run(()=>ReadVolumeSamples(ReplayPacks.Pitt)),Normals=Task.Run(SourceNormalBindings.Load),WallPanel=Task.Run(WallPanelNormalPixels)};
   _=Task.WhenAll(prefetch.Hi,prefetch.Mra,lightmaps).ContinueWith(_=>InitProfile.Mark("renderer inputs prefetched"),TaskScheduler.Default);
  }
 }
 // After the validated scene has loaded: convert every world leaf (with the prefetched lightmap set) on workers.
 internal static void PrefetchLeaves(GltfScene scene)
 {
  lock(prefetchLock)
  {
   if(prefetch is not { } p||p.Scene is not null||!ReferenceEquals(scene.SourceMap,ReplayPacks.Pitt))return;
   p.Scene=scene;var lightmapTask=p.Lightmaps;
   p.Leaves=lightmapTask.ContinueWith(t=>{var set=t.GetAwaiter().GetResult();lock(prefetchLock)p.LeafLightmaps=set;var leaves=BuildLeaves(scene,set,scene.Model.Children.OfType<GeometryModel3D>().ToList());InitProfile.Mark("world leaves converted");return leaves;},TaskScheduler.Default);
  }
 }
 static SourcePrefetch? TakePrefetch(GltfScene scene)
 {
  if(GltfScene.StartupLegacy||!ReferenceEquals(scene.SourceMap,ReplayPacks.Pitt))return null;
  lock(prefetchLock){if(prefetch is not { } p||(p.Scene is not null&&!ReferenceEquals(p.Scene,scene)))return null;prefetch=null;if(p.Scene is null){p.Leaves=null;}return p;}
 }
 // The game's own shaders ask for coarse or fine slopes, which a 4.3 shader has only after naming the extension.
 internal static string WithSlopes(string text)
 {
  const string head="#version 430 core\n";
  return text.StartsWith(head,StringComparison.Ordinal)&&(text.Contains("dFdxCoarse(")||text.Contains("dFdyCoarse(")||text.Contains("dFdxFine(")||text.Contains("dFdyFine("))?head+"#extension GL_ARB_derivative_control : enable\n"+text[head.Length..]:text;
 }
 static int Compile(ShaderType type,string text)
 {var shader=GL.CreateShader(type);GL.ShaderSource(shader,WithSlopes(text));GL.CompileShader(shader);GL.GetShader(shader,ShaderParameter.CompileStatus,out var okay);if(okay==0)throw new InvalidOperationException("OpenGL shader rejected: "+GL.GetShaderInfoLog(shader));return shader;}
 // 16x anisotropic filtering (driver max) set per texture at upload. MVM_GPU_ANISO_OFF=1 at startup keeps the prior sampling.
 void ApplyAniso(){if(AnisoEnabled)GL.TexParameter(TextureTarget.Texture2D,(TextureParameterName)0x84FE,AnisoLevel);}
 public void Initialize()
 {
  AnisoEnabled=Environment.GetEnvironmentVariable("MVM_GPU_ANISO_OFF")!="1";GL.GetFloat((GetPName)0x84FF,out float maxAniso);AnisoLevel=Math.Clamp(maxAniso,1f,16f);
  Vendor=GL.GetString(StringName.Vendor);Renderer=GL.GetString(StringName.Renderer);CrashReporter.NoteGpu(Vendor,Renderer,GL.GetString(StringName.Version),"renderer");
  var domeLayer=Environment.GetEnvironmentVariable("MVM_SKY_DOME_OFF")!="1"&&ReadOptionalMapLayer("sky dome",()=>mapPack?.Has("sky_dome")==true);
  var fragment=FragmentShader.Replace("ATMOSPHERE",AtmosphereGlsl).Replace("vec3 volumeShade(",ObjectLightGlsl+ObjectRasterGlsl+"\nvec3 volumeShade(");
  var vert=Compile(ShaderType.VertexShader,VertexShader);var frag=Compile(ShaderType.FragmentShader,domeLayer?SkyDomeShader(fragment):fragment);
  program=GL.CreateProgram();GL.AttachShader(program,vert);GL.AttachShader(program,frag);GL.LinkProgram(program);GL.GetProgram(program,GetProgramParameterName.LinkStatus,out var linked);if(linked==0)throw new InvalidOperationException("OpenGL program rejected: "+GL.GetProgramInfoLog(program));GL.DeleteShader(vert);GL.DeleteShader(frag);
  GL.UseProgram(program);foreach(var (sampler,unit) in SurfaceSamplers)GL.Uniform1(GL.GetUniformLocation(program,sampler),unit);mraLoc=GL.GetUniformLocation(program,"uMra");GL.Uniform1(mraLoc,0);GL.GetUniform(program,GL.GetUniformLocation(program,"uMraTexture"),out int maskUnit);SurfaceMaskUnit=maskUnit;GL.Uniform1(GL.GetUniformLocation(program,"uPaintSeg"),PaintSegUnit);GL.Uniform1(GL.GetUniformLocation(program,"uPaintIndex"),PaintIndexUnit);GL.Uniform1(GL.GetUniformLocation(program,"uPaintImages"),PaintImageUnit);GL.Uniform1(GL.GetUniformLocation(program,"uAtmCover"),15);GL.Uniform1(GL.GetUniformLocation(program,"uAtmLamps"),16);
  eyeLoc=GL.GetUniformLocation(program,"uEye");forwardLoc=GL.GetUniformLocation(program,"uForward");rightLoc=GL.GetUniformLocation(program,"uRight");upLoc=GL.GetUniformLocation(program,"uUp");tanHLoc=GL.GetUniformLocation(program,"uTanH");tanVLoc=GL.GetUniformLocation(program,"uTanV");nearLoc=GL.GetUniformLocation(program,"uNear");farLoc=GL.GetUniformLocation(program,"uFar");lightLoc=GL.GetUniformLocation(program,"uLightDirection");cutoutLoc=GL.GetUniformLocation(program,"uCutout");clipLoc=GL.GetUniformLocation(program,"uClip");sunTintLoc=GL.GetUniformLocation(program,"uSunTint");skyTintLoc=GL.GetUniformLocation(program,"uSkyTint");colorLoc=GL.GetUniformLocation(program,"uColor");emissiveLoc=GL.GetUniformLocation(program,"uEmissive");flipVLoc=GL.GetUniformLocation(program,"uFlipV");normalMappedLoc=GL.GetUniformLocation(program,"uNormalMapped");actorEnabledLoc=GL.GetUniformLocation(program,"uActorEnabled");actorOriginLoc=GL.GetUniformLocation(program,"uActorOrigin");actorCosLoc=GL.GetUniformLocation(program,"uActorCos");actorSinLoc=GL.GetUniformLocation(program,"uActorSin");
  whiteTexture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,whiteTexture);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,1,1,0,GlPixelFormat.Rgba,PixelType.UnsignedByte,new byte[]{255,255,255,255});GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);ApplyAniso();
  var initClock=Stopwatch.StartNew();var initLog=new List<string>();void Mark(string n){initLog.Add($"{n} {initClock.Elapsed.TotalMilliseconds:F0}");}Mark("start");InitProfile.Mark("renderer started");
  inputs=TakePrefetch(scene);
  if(scene.GpuWallPanelNormalMaterials.Count>0)wallPanelNormalTexture=UploadWallPanelNormal();
  if(scene.GpuSourceNormalMaterials.Count>0)UploadSourceNormals();
  Mark("normals");InitializePrepass();
  if(scene.GpuSourceTexture.Count>0&&mapPack is { } textureMap)
  {
   if(inputs is not null||GltfScene.StartupLegacy||Environment.GetEnvironmentVariable("MVM_STREAM_SOURCE_TEXTURES_OFF")=="1")
    hiDecoded=inputs is not null?Ready(inputs.Hi):SourceTextureBindings.DecodeForStartup(textureMap);
   else UploadSourceTextures(textureMap);
   sourceTexturesLoaded=hiDecoded is {Count:>0}||GlHiUploads>0;
  }
  Mark("hi-textures prepared");
  lightmapsLoc=GL.GetUniformLocation(program,"uLightmaps");exposureLoc=GL.GetUniformLocation(program,"uExposure");hdrOutputLoc=GL.GetUniformLocation(program,"uHdrOutput");GL.UseProgram(program);GL.Uniform1(lightmapsLoc,0);GL.Uniform1(exposureLoc,LightmapExposure);
  // Recovered map layers, each only when the scene's map pack has it (built-in Pitt: all of them, in this order). None = flat base colour.
  if(mapPack is { } layers)
  {
   sourceLight=ReadOptionalMapLayer("sun",()=>layers.Has("sun")?(inputs is not null?Ready(inputs.Light):SourceLighting.Load(layers)):null);
   if(sourceLight is not null)InitializeShadows();
   if(layers.Has("mra")){UploadMra();if(!GltfScene.StartupLegacy&&mraSet is not null)mraSet=mraSet with{Textures=new Dictionary<string,SourceMraBindings.Texture>()};}
   sourceFog=ReadOptionalMapLayer("fog",()=>layers.Has("fog")?(inputs is not null?Ready(inputs.Fog):SourceFog.Load(layers)):null);
   sourceIbl=ReadOptionalMapLayer("cubemap",()=>layers.Has("ibl")?(inputs is not null?Ready(inputs.Ibl):SourceIbl.Load(layers)):null);
   var hasBake=sourceLight is not null&&ReadOptionalMapLayer("lightmaps",()=>layers.Has("lightmaps"));
   if(sourceLight is not null&&(hasBake||sourceIbl is not null))
   {
    var sky=ReadOptionalMapLayer<(float R,float G,float B)?>("sky radiance",
     ()=>inputs is not null?Ready(inputs.Sky):SourceLightmaps.SkyRadiance(layers));
    if(sky is { } radiance)
    {
     GL.UseProgram(program);
     GL.Uniform3(GL.GetUniformLocation(program,"uSkyLinear"),radiance.R,radiance.G,radiance.B);surfaceSky=radiance;
     if(hasBake)
     {
      GL.GetInteger(GetPName.MaxTextureSize,out int maxTextureSize);
      UploadLightmaps(maxTextureSize);
      if(!GltfScene.StartupLegacy&&lightmaps is not null)lightmaps=lightmaps with{Levels=[]};
     }
    }
   }
   if(ReadOptionalMapLayer("volume",()=>layers.Has("volume")))LoadVolume();
   if(domeLayer)LoadSkyDome();
   if(!SurfacesOff)LoadMapSurfaces();
  }
  iblLoc=GL.GetUniformLocation(program,"uIbl");iblMeanLoc=GL.GetUniformLocation(program,"uIblMeanLum");shLoc=GL.GetUniformLocation(program,"uSh");
  GL.UseProgram(program);GL.Uniform1(iblLoc,0);GL.Uniform1(GL.GetUniformLocation(program,"uSkyCube"),4);
  if(sourceIbl is not null)
  {
   skyCubeTexture=GL.GenTexture();GL.ActiveTexture(TextureUnit.Texture4);GL.BindTexture(TextureTarget.TextureCubeMap,skyCubeTexture);
   var face=sourceIbl.FaceSize;var faceFloats=face*face*3;
   for(var f=0;f<6;f++){var faceData=new float[faceFloats];Array.Copy(sourceIbl.Rgb,f*faceFloats,faceData,0,faceFloats);GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX+f,0,PixelInternalFormat.Rgb16f,face,face,0,GlPixelFormat.Rgb,PixelType.Float,faceData);}
   GL.GenerateMipmap(GenerateMipmapTarget.TextureCubeMap);
   GL.TexParameter(TextureTarget.TextureCubeMap,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);GL.TexParameter(TextureTarget.TextureCubeMap,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
   GL.TexParameter(TextureTarget.TextureCubeMap,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.TextureCubeMap,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.TextureCubeMap,TextureParameterName.TextureWrapR,(int)TextureWrapMode.ClampToEdge);
   GL.Enable(EnableCap.TextureCubeMapSeamless);GL.ActiveTexture(TextureUnit.Texture0);
   GL.Uniform3(shLoc,9,sourceIbl.Sh9);GL.Uniform1(iblMeanLoc,(float)sourceIbl.MeanIrradianceLuminance);
  }
  int F(string n)=>GL.GetUniformLocation(program,n);
  fogLoc=F("uFog");fogCollapsedLoc=F("uFogCollapsed");fogDensityLoc=F("uFogDensity");fogFalloffLoc=F("uFogFalloff");fogStartLoc=F("uFogStart");fogHeightLoc=F("uFogHeight");fogMinOpacityLoc=F("uFogMinOpacity");fogColorLoc=F("uFogColor");fogDirColorLoc=F("uFogDirColor");fogColorLinearLoc=F("uFogColorLinear");fogDirLinearLoc=F("uFogDirLinear");
  textureLoc=F("uTexture");whiteWorldAmountLoc=F("uWhiteWorldAmount");turfCountLoc=F("uTurfCount");turfLoc=F("uTurf");bloodCountLoc=F("uBloodCount");bloodALoc=F("uBloodA");bloodBLoc=F("uBloodB");bloodLookLoc=F("uBloodLook");bloodStainLoc=F("uBloodStain");waveCountLoc=F("uWaveCount");waveALoc=F("uWaveA");waveBLoc=F("uWaveB");waveGlowColorLoc=F("uWaveGlowColor");whiteWorldShadowDepthOffsetLoc=F("uWhiteWorldShadowDepthOffset");bloodWhiteWorldLoc=F("uBloodWhiteWorld");lightmapFillLoc=F("uLightmapFill");lightmapDebugLoc=F("uLightmapDebug");profileFlatLoc=F("uProfileFlat");objectLightsLoc=F("uObjectLights");
  sourceMeleeSurfaceLoc=F("uSourceMeleeSurface");sourceMeleeMaskLoc=F("uSourceMeleeMask");nativeGlowLoc=F("uNativeGlow");nativeUniformEmissionLoc=F("uNativeUniformEmission");nativeEmissionLoc=F("uNativeEmission");nativeParticleLoc=F("uNativeParticle");nativeSubUvLoc=F("uNativeSubUv");nativeVertexColorLoc=F("uNativeVertexColor");InitNativeFx();
  GL.UseProgram(program);GL.Uniform1(fogLoc,0);
  Mark("lighting/mra/fog/ibl/lightmaps/volume");InitProfile.Mark("renderer lighting uploaded");BuildWorld();MarkFarScenery();Mark("world built (materials+batches)");InitProfile.Mark("renderer world uploaded");
  foreach(var model in scene.ReplayBoltModel.Children.OfType<GeometryModel3D>())bolt.Add(Upload(model));
  // Actor 968 uploads here when its meshes are ready (legacy: always, loaded synchronously); otherwise on the first
  // frame inside its window, which waits for them (EnsureActor), so previews and exports never omit the body.
  if(secondActor is not null&&(GltfScene.StartupLegacy||secondActor.MeshesReady))UploadActor(false);
  Mark("actor+bolt");if(Environment.GetEnvironmentVariable("MVM_PROFILE_INIT") is { Length: >0 } initFile)File.AppendAllText(initFile,"renderer: "+string.Join(" | ",initLog)+Environment.NewLine);InitProfile.Mark("renderer initialized");
  // Leaf count per scene: the built-in Pitt scene keeps its 9,271; a map pack states its own (absent = every scene leaf).
  if(world.Count!=scene.Model.Children.Count||world.Count!=(mapPack?.Leaves??scene.Model.Children.Count))throw new InvalidDataException("GPU prototype did not upload every world geometry leaf.");
  if(secondActor is not null&&actorUploaded&&(actorModels.Count!=5||actorRunModels.Any(x=>x.Count!=5)))
   throw new InvalidDataException("Recovered actor pose mesh leaves changed.");
  // The atlas levels, lightmap CPU UVs/coefficients, MRA pixels, hi-res PNGs, cubemap float copy, and scene upload
  // tables (~400-700 MB) are only read during GPU upload; keep the GPU textures/VBOs and drop the CPU copies.
  inputs=null;
  if(!GltfScene.StartupLegacy)
  {
   hiDecoded=null;
   if(sourceIbl is not null)sourceIbl=sourceIbl with{Rgb=[]};
   if(lightmaps is not null)
   {
    lightmaps=lightmaps with{Levels=[],Uv=[],Coefficients=[],Nodes=new Dictionary<int,float[]>(),Primitives=new Dictionary<(int Mesh,int Primitive),(int Offset,int Count)>()};
    lightmapsCpuReleased=true;
   }
   if(mraSet is not null)mraSet=mraSet with{Textures=new Dictionary<string,SourceMraBindings.Texture>()};
   scene.ReleaseGpuUploadCaches();
   bitmapTextures.Clear();alphaBitmapTextures.Clear();
  }
 }
 bool actorUploaded,firstFrameMarked;
 public bool SecondActorUploaded=>actorUploaded;
 // Marked uploaded only after a complete upload. A failed deferred mesh load (changed or missing pose GLB) rethrows its own
 // refusal from Model/RunModels before anything is uploaded, on every frame that reaches here, so the renderer refuses
 // instead of drawing in-window frames without the body or with half-filled pose lists.
 void UploadActor(bool late)
 {
  var idle=secondActor!.Model;var runs=secondActor.RunModels;if(late)GL.ActiveTexture(TextureUnit.Texture0);
  var models=idle.Model.Children.OfType<GeometryModel3D>().Select(m=>Upload(m)).ToList();
  var runModels=Enumerable.Range(0,actorRunModels.Length).Select(i=>runs[i].Model.Children.OfType<GeometryModel3D>().Select(m=>Upload(m)).ToList()).ToArray();
  if(late){GL.BindVertexArray(0);if(models.Count!=5||runModels.Any(x=>x.Count!=5))throw new InvalidDataException("Recovered actor pose mesh leaves changed.");}
  actorModels.AddRange(models);for(var i=0;i<actorRunModels.Length;i++)actorRunModels[i]=runModels[i];actorUploaded=true;
  if(late)InitProfile.Mark("actor 968 uploaded");
 }
 // Runs before any per-frame GL state is cached: uploads a deferred actor as soon as its meshes are ready, and waits for
 // them when this frame is inside the actor's window.
 void EnsureActor(long timeMs){if(secondActor is null||actorUploaded)return;if(!secondActor.MeshesReady&&secondActor.Seek(timeMs) is null)return;UploadActor(true);}
 int UploadWallPanelNormal()
 {
  if(scene.SourceSha256!=ReplayClip.ExpectedSceneSha256||scene.GpuWallPanelNormalMaterials.Count is <1 or >3)
   throw new InvalidDataException($"Wall-panel normal binding does not match the validated source scene (materials={scene.GpuWallPanelNormalMaterials.Count}).");
  var pixels=inputs is not null?Ready(inputs.WallPanel):WallPanelNormalPixels();
  var texture=GL.GenTexture();GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,texture);
  GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,512,512,0,GlPixelFormat.Bgra,PixelType.UnsignedByte,pixels);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.Repeat);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.Repeat);
  GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);ApplyAniso();
  GL.ActiveTexture(TextureUnit.Texture0);return texture;
 }
 // CPU part of the wall-panel normal binding (hash-pinned MI parameters and PNG, 512x512 BGRA).
 static byte[] WallPanelNormalPixels()
 {
  var materialPath=Path.Combine(AppContext.BaseDirectory,"source-materials","Kingdom2_M0_WallPanelA_MI.json");
  if(ProjectSession.Hash(materialPath)!="14afd6d6a113b4b34b9c8e53ec5c0c2c91cc7750035eaa221c4f0c2dbeff55f6")
   throw new InvalidDataException("Recovered wall-panel material parameters changed.");
  using(var json=JsonDocument.Parse(File.ReadAllText(materialPath)))
  {
   var root=json.RootElement;var parameters=root.GetProperty("Parameters");
   if(root.GetProperty("Textures").GetProperty("Normal").GetString()!=
      "/Game/Environment/Asset/WorldMaterials/Kingdom2/M0/Kingdom2_M0_WallPanelA_NM.Kingdom2_M0_WallPanelA_NM"||
      parameters.GetProperty("BlendMode").GetInt32()!=0||
      parameters.GetProperty("Scalars").GetProperty("NMINT A").GetDouble()!=1||
      !parameters.GetProperty("HasTopNormals").GetBoolean())
    throw new InvalidDataException("Recovered wall-panel normal material binding changed.");
  }
  var path=Path.Combine(AppContext.BaseDirectory,"source-materials","Kingdom2_M0_WallPanelA_NM.png");
  if(ProjectSession.Hash(path)!="ca3fc2ae2e612b638a2512c1a3083b95fce4ef6269e3d5555740b8d07a0622fc")
   throw new InvalidDataException("Recovered wall-panel normal texture changed.");
  using var stream=File.OpenRead(path);
  var frame=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
  if(frame.PixelWidth!=512||frame.PixelHeight!=512)throw new InvalidDataException("Recovered wall-panel normal texture dimensions changed.");
  BitmapSource bitmap=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);
  var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
  return pixels;
 }
 void UploadSourceNormals()
 {
  if(mapPack is null||!mapPack.Has("normals"))throw new InvalidDataException("Source normal bindings do not match the validated source scene.");
  var byFile=new Dictionary<string,int>(StringComparer.Ordinal);
  void Upload(SourceNormalBindings.Binding binding)
  {
   if(!byFile.TryGetValue(binding.NormalFile,out var texture))
   {
    texture=GL.GenTexture();GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,texture);
    GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,binding.Width,binding.Height,0,GlPixelFormat.Bgra,PixelType.UnsignedByte,binding.Bgra);
    GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.Repeat);
    GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.Repeat);
    GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
    GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);
    GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);ApplyAniso();
    GL.ActiveTexture(TextureUnit.Texture0);byFile.Add(binding.NormalFile,texture);
   }
   sourceNormalTextures.Add(binding.Material,texture);
  }
  if(inputs is not null){foreach(var binding in Ready(inputs.Normals))Upload(binding);return;}
  try{SourceNormalBindings.VisitDecoded(mapPack,Upload);}
  catch
  {
   foreach(var texture in byFile.Values)if(texture!=0)GL.DeleteTexture(texture);
   sourceNormalTextures.Clear();GL.ActiveTexture(TextureUnit.Texture0);
   throw;
  }
 }
 void UploadMra()
 {
  var set=ReadOptionalMapLayer("MRA",()=>inputs is not null?Ready(inputs.Mra):SourceMraBindings.Load(mapPack!));
  if(set is null)return;
  GL.UseProgram(program);
  var byFile=new Dictionary<string,int>(StringComparer.Ordinal);GL.PixelStore(PixelStoreParameter.UnpackAlignment,1);
  foreach(var (file,t) in set.Textures.OrderBy(x=>x.Key,StringComparer.Ordinal))
  {
   var id=GL.GenTexture();GL.ActiveTexture(TextureUnit.Texture3);GL.BindTexture(TextureTarget.Texture2D,id);
   GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgb8,t.Width,t.Height,0,GlPixelFormat.Rgb,PixelType.UnsignedByte,t.Rgb);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.Repeat);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.Repeat);
   GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);ApplyAniso();
   byFile.Add(file,id);
  }
  GL.PixelStore(PixelStoreParameter.UnpackAlignment,4);GL.ActiveTexture(TextureUnit.Texture0);
  foreach(var (name,file) in set.FileByMaterial)mraTextures.Add(name,byFile[file]);
  mraSet=set;
 }
 // GL texture sharing (fast start only): equal frozen bitmaps, or equal (file, tint, mode, cutoff, keepAlpha) for hi-res source
 // textures, upload once and share one id. Same bytes and sampler parameters, so every sampled texel is unchanged.
 readonly bool shareTextures=!GltfScene.StartupLegacy;
 readonly Dictionary<BitmapSource,int> bitmapTextures=new(ReferenceEqualityComparer.Instance),alphaBitmapTextures=new(ReferenceEqualityComparer.Instance);
 readonly record struct HiKey(string File,int R,int G,int B,int A,SharpGLTF.Schema2.AlphaMode Mode,int Cutoff,bool KeepAlpha);
 static HiKey KeyOf(string file,System.Numerics.Vector4 c,SharpGLTF.Schema2.AlphaMode mode,float cutoff,bool keep)=>new(file,BitConverter.SingleToInt32Bits(c.X),BitConverter.SingleToInt32Bits(c.Y),BitConverter.SingleToInt32Bits(c.Z),BitConverter.SingleToInt32Bits(c.W),mode,BitConverter.SingleToInt32Bits(cutoff),keep);
 readonly Dictionary<HiKey,int> hiTextures=new();
 public int GlBaseColorUploads {get;private set;}public int GlAlphaUploads {get;private set;}public int GlHiUploads {get;private set;}
 int BitmapTexture(BitmapSource source)
 {
  if(shareTextures&&bitmapTextures.TryGetValue(source,out var shared))return shared;
  var measureClock=FreecamMeasure.Active?System.Diagnostics.Stopwatch.StartNew():null;try{return BitmapTextureCore(source);}finally{if(measureClock is not null){FreecamMeasure.TextureUploads++;FreecamMeasure.TextureMs+=measureClock.Elapsed.TotalMilliseconds;}}
 }
 int BitmapTextureCore(BitmapSource source)
 {
  var bitmap=source.Format==PixelFormats.Bgra32?source:new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
  var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
  var texture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,texture);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,bitmap.PixelWidth,bitmap.PixelHeight,0,GlPixelFormat.Bgra,PixelType.UnsignedByte,pixels);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.Repeat);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.Repeat);if(mipmaps)GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)(mipmaps?TextureMinFilter.LinearMipmapLinear:TextureMinFilter.Linear));GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);ApplyAniso();
  GlBaseColorUploads++;if(shareTextures)bitmapTextures[source]=texture;return texture;
 }
 int AlphaBitmapTexture(BitmapSource kept)
 {
  if(shareTextures&&alphaBitmapTextures.TryGetValue(kept,out var shared))return shared;
  var alphaPixels=new byte[kept.PixelWidth*kept.PixelHeight*4];kept.CopyPixels(alphaPixels,kept.PixelWidth*4,0);
  var alphaTexture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,alphaTexture);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,kept.PixelWidth,kept.PixelHeight,0,GlPixelFormat.Bgra,PixelType.UnsignedByte,alphaPixels);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.Repeat);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.Repeat);if(mipmaps)GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)(mipmaps?TextureMinFilter.LinearMipmapLinear:TextureMinFilter.Linear));GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);ApplyAniso();
  GlAlphaUploads++;if(shareTextures)alphaBitmapTextures[kept]=alphaTexture;return alphaTexture;
 }
 int HiTexture(string file,SourceTextureBindings.Texture decoded,System.Numerics.Vector4 color,SharpGLTF.Schema2.AlphaMode mode,float cutoff,bool keepAlpha)
 {
  var key=KeyOf(file,color,mode,cutoff,keepAlpha);if(shareTextures&&hiTextures.TryGetValue(key,out var shared))return shared;
  var id=UploadBgra(decoded.Width,decoded.Height,GltfScene.TintLikeImport(decoded.Bgra,color,mode,cutoff,keepAlpha));GlHiUploads++;if(shareTextures)hiTextures[key]=id;return id;
 }
 // Upload every material variant before advancing to the next decoded source file.
 void UploadSourceTextures(MapPack map)
 {
  var byFile=scene.GpuSourceTexture.ToLookup(binding=>binding.Value.File,StringComparer.Ordinal);
  try
  {
   SourceTextureBindings.VisitDecoded(map,(file,decoded)=>
   {
    foreach(var (material,hi) in byFile[file])
    {
     HiTexture(file,decoded,hi.Color,hi.Mode,hi.Cutoff,false);
     if(scene.GpuSourceAlpha.ContainsKey(material))HiTexture(file,decoded,hi.Color,hi.Mode,hi.Cutoff,true);
    }
   },skipUnavailable:true);
  }
  catch
  {
   foreach(var texture in hiTextures.Values)GL.DeleteTexture(texture);
   hiTextures.Clear();GlHiUploads=0;
   throw;
  }
 }
 // Tints every hi-res texture the world will bind (first-use order) on workers, 32 at a time to bound memory, then uploads.
 void PreuploadHiTextures(List<GeometryModel3D> models)
 {
  if(hiDecoded is null)return;
  var wanted=new List<(HiKey Key,SourceTextureBindings.Texture Decoded,System.Numerics.Vector4 Color,float Cutoff)>();var seen=new HashSet<HiKey>();var visited=new HashSet<Material>(ReferenceEqualityComparer.Instance);
  foreach(var model in models)
  {
   if(model.Material is not { } m||!visited.Add(m)||materials.ContainsKey(m))continue;
   if((m switch{DiffuseMaterial d=>d.Brush,EmissiveMaterial e=>e.Brush,_=>null}) is not ImageBrush{ImageSource:BitmapSource})continue;
   if(!scene.GpuSourceTexture.TryGetValue(m,out var hi)||!hiDecoded.TryGetValue(hi.File,out var decoded))continue;
   foreach(var keep in scene.GpuSourceAlpha.ContainsKey(m)?new[]{false,true}:[false]){var key=KeyOf(hi.File,hi.Color,hi.Mode,hi.Cutoff,keep);if(seen.Add(key)&&!hiTextures.ContainsKey(key))wanted.Add((key,decoded,hi.Color,hi.Cutoff));}
  }
  for(var start=0;start<wanted.Count;start+=32)
  {
   var count=Math.Min(32,wanted.Count-start);var tinted=new byte[count][];var first=start;
   Parallel.For(0,count,j=>{var w=wanted[first+j];tinted[j]=GltfScene.TintLikeImport(w.Decoded.Bgra,w.Color,w.Key.Mode,w.Cutoff,w.Key.KeepAlpha);});
   for(var j=0;j<count;j++){var w=wanted[start+j];hiTextures[w.Key]=UploadBgra(w.Decoded.Width,w.Decoded.Height,tinted[j]);GlHiUploads++;}
  }
 }
 GpuMaterial MaterialFor(Material? material)
 {
  if(material is null)return new(whiteTexture,1,1,1,1,false,false,flipV,false,false);
  if(materials.TryGetValue(material,out var cached))return cached;
  var brush=SourceMeleeMaterials.TryGet(material,out var melee)&&melee is not null?melee.Diffuse.Brush:material switch{DiffuseMaterial diffuse=>diffuse.Brush,EmissiveMaterial emissive=>emissive.Brush,_=>null};
  GpuMaterial result;
  if(brush is ImageBrush image&&image.ImageSource is BitmapSource source)
  {
   var texture=PreparedBaseTexture(material) is >0 and var whole?whole:BitmapTexture(source);
   var wallPanel=scene.GpuWallPanelNormalMaterials.Contains(material);
   var sourceNormal=!wallPanel&&scene.GpuSourceNormalMaterials.TryGetValue(material,out var sourceName)&&!scene.GpuBlendMaterials.Contains(material)?sourceName:null;
   var normalTexture=wallPanel?wallPanelNormalTexture:sourceNormal is null?0:sourceNormalTextures[sourceNormal];
   var mraTexture=!scene.GpuBlendMaterials.Contains(material)&&scene.GpuSourceMaterialNames.TryGetValue(material,out var materialName)&&mraTextures.TryGetValue(materialName,out var mraId)?mraId:0;
   var alphaTexture=0;var sourceTranslucent=false;var clip=0f;
   if(scene.GpuSourceAlpha.TryGetValue(material,out var kept))
   {
    alphaTexture=AlphaBitmapTexture(kept.Bitmap);
    sourceTranslucent=kept.Translucent;clip=kept.Clip;
   }
   int hiTexture=0,hiAlphaTexture=0;
   if(scene.GpuSourceTexture.TryGetValue(material,out var hi))
   {
    int SourceTexture(bool keepAlpha)
    {
     if(hiTextures.TryGetValue(KeyOf(hi.File,hi.Color,hi.Mode,hi.Cutoff,keepAlpha),out var uploaded))return uploaded;
     return hiDecoded is not null&&hiDecoded.TryGetValue(hi.File,out var decoded)?HiTexture(hi.File,decoded,hi.Color,hi.Mode,hi.Cutoff,keepAlpha):0;
    }
    hiTexture=SourceTexture(false);
    if(alphaTexture!=0)hiAlphaTexture=SourceTexture(true);
   }
   result=new(texture,1,1,1,(float)brush.Opacity,material is EmissiveMaterial||scene.GpuUnlitPosterMaterials.Contains(material),true,flipV,scene.GpuBlendMaterials.Contains(material),wallPanel||sourceNormal is not null,normalTexture,sourceNormal,mraTexture,alphaTexture,sourceTranslucent,clip){Decal=scene.GpuDecalMaterials.Contains(material),OpaqueAlpha=scene.GpuOpaqueAlphaMaterials.Contains(material),MaskClip=scene.GpuMaskCutoff.TryGetValue(material,out var maskClip)?maskClip:0,HiTexture=hiTexture,HiAlphaTexture=hiAlphaTexture};
  }
  else if(brush is SolidColorBrush solid)
  {var color=solid.Color;result=new(whiteTexture,color.R/255f,color.G/255f,color.B/255f,color.A/255f*(float)brush.Opacity,material is EmissiveMaterial||scene.GpuUnlitPosterMaterials.Contains(material),false,flipV,scene.GpuBlendMaterials.Contains(material),false);}
  else result=new(whiteTexture,1,1,1,1,material is EmissiveMaterial,false,flipV,scene.GpuBlendMaterials.Contains(material),false);
  if(melee is not null)
   result=result with {R=melee.Tint.X,G=melee.Tint.Y,B=melee.Tint.Z,A=melee.Opacity,Blend=melee.Blend,
    OpaqueAlpha=!melee.Blend&&melee.MaskClip==0,SourceTranslucent=melee.Blend,MaskClip=melee.MaskClip,
    AlphaTexture=melee.MaskClip>0?result.Texture:0,Clip=melee.MaskClip,SourceMeleeSurface=true,SourceMeleeMask=melee.EmissionMask is {} mask?BitmapTexture(mask):0,NativeEmission=melee.Emission};
  result=ApplyAbilityViewmodelMaterial(material,ApplyIsoNativeMaterial(material,ApplyNativeCosmeticMaterial(material,result)));materials.Add(material,result);return result;
 }
 // One draw item = a run of consecutive world leaves sharing material and face mode (merged VBO), or a single
 // leaf for blended/source-translucent materials (those are depth-sorted per leaf). Triangle order is unchanged.
 sealed record DrawItem(GpuMesh Mesh,int First,int Count);
 readonly List<DrawItem> items=[];
 readonly List<DrawItem> farVistaItems=[];
 public int DrawItems=>items.Count;
 internal int LastFarVistaModelsDrawn {get;private set;}
 const int BatchLimit=256;
 const float WorldFarCm=50_000f,FarVistaFarCm=4_000_000f;
 void AddWorldItem(GpuMesh mesh,int first,int count,bool farVista)
 {
  var item=new DrawItem(mesh,first,count);items.Add(item);
  if(farVista&&!mesh.Material.Blend&&!mesh.Material.SourceTranslucent)farVistaItems.Add(item);
 }
 // Scenery that reaches past the world's far plane was cut off there, so slices of it slid over the sky as the camera turned (Pearl's hills
 // outside the dome). Every opaque item with a leaf that far from the middle of the map now also takes part in the far pass, beside the
 // placements a map pack names itself. The reach is shorter than the far plane because a camera can stand anywhere on the map.
 // MVM_FAR_SCENERY_OFF=1 = the named placements only.
 const double FarSceneryReachCm=35_000;
 void MarkFarScenery()
 {
  if(Environment.GetEnvironmentVariable("MVM_FAR_SCENERY_OFF")=="1")return;
  var placed=world.Where(m=>!m.Bounds.Empty).Select(m=>m.Bounds).ToArray();if(placed.Length==0)return;
  double Middle(Func<GpuBounds,double> axis){var all=placed.Select(axis).Order().ToArray();return all[all.Length/2];}
  var x=Middle(b=>b.X);var y=Middle(b=>b.Y);var z=Middle(b=>b.Z);var named=farVistaItems.ToHashSet();
  bool Reaches(GpuBounds b){if(b.Empty)return false;var dx=Math.Abs(b.X-x)+b.ExtentX;var dy=Math.Abs(b.Y-y)+b.ExtentY;var dz=Math.Abs(b.Z-z)+b.ExtentZ;return dx*dx+dy*dy+dz*dz>FarSceneryReachCm*FarSceneryReachCm;}
  foreach(var item in items)
  {
   if(item.Mesh.Material.Blend||item.Mesh.Material.SourceTranslucent||named.Contains(item))continue;
   for(var k=item.First;k<item.First+item.Count;k++)if(Reaches(world[k].Bounds)){farVistaItems.Add(item);break;}
  }
 }
 // Bundled maps can reuse prefetched leaves for both world and shadow batches. Imported maps only stage one
 // world batch at a time and reuse those GPU meshes for shadows.
 void BuildWorld()
 {
  if(GltfScene.StartupLegacy&&!mapPreview){BuildWorldLegacy();return;}
  var models=scene.Model.Children.OfType<GeometryModel3D>().ToList();var batching=Environment.GetEnvironmentVariable("MVM_GPU_BATCH_OFF")!="1";
  var allowIncompleteUv=mapPack is {BuiltIn:false};
  var leaves=StreamWorldBatches?null:inputs?.Leaves is { } prepared&&Ready(prepared) is { } ready&&ReferenceEquals(inputs.LeafLightmaps,lightmaps)&&ready.Length==models.Count?
   ready:BuildLeaves(scene,lightmaps,models,allowIncompleteUv);
  PreuploadHiTextures(models);
  for(var i=0;i<models.Count;)
  {
   var first=models[i];var material=MaterialFor(first.Material);var farVista=scene.FarVistaModels.Contains(first);var end=i+1;
   if(batching&&!material.Blend&&!material.SourceTranslucent)
    while(end<models.Count&&end-i<BatchLimit&&ReferenceEquals(models[end].Material,first.Material)&&(models[end].BackMaterial is null)==(first.BackMaterial is null)&&scene.FarVistaModels.Contains(models[end])==farVista)end++;
   IReadOnlyList<LeafData> batch=leaves is null?BuildLeaves(scene,lightmaps,models.GetRange(i,end-i),allowIncompleteUv):
    Enumerable.Range(i,end-i).Select(k=>leaves[k]).ToList();
   var mesh=UploadLeaves(batch,first);
   var firstVertex=0;
   for(var k=i;k<end;k++)
   {
    var leaf=batch[k-i];MaximumFloatPositionErrorCm=Math.Max(MaximumFloatPositionErrorCm,leaf.MaxError);
    var vCount=leaf.Vertices.Length/Stride;
    worldLeafBuffers[models[k]]=(mesh.VertexBuffer,firstVertex,vCount,leaf.Bounds);
    firstVertex+=vCount;
    world.Add(new GpuMesh(0,0,0,leaf.Indices.Length,material,models[k].BackMaterial is not null,leaf.Bounds){Lightmapped=leaf.Lightmapped});
   }
   AddWorldItem(mesh,i,end-i,farVista);i=end;
  }
  if(batching)
  {
   var cells=new Dictionary<(long,long),List<int>>();
   for(var k=0;k<models.Count;k++)
   {
    var m=world[k].Material;if(!ShadowCellEligible(m))continue;var b=world[k].Bounds;if(b.Empty)continue;
    var key=((long)Math.Floor(b.X/3200),(long)Math.Floor(b.Y/3200));if(!cells.TryGetValue(key,out var list))cells[key]=list=[];list.Add(k);
   }
   foreach(var list in cells.Values)
   {
    for(var start=0;start<list.Count;start+=1024)
    {
     var run=list.GetRange(start,Math.Min(1024,list.Count-start));
     IReadOnlyList<LeafData> cellBatch=leaves is not null
      ?run.Select(k=>leaves[k]).ToList()
      :BuildLeaves(scene,null,run.Select(k=>models[k]).ToList(),allowIncompleteUv);
     shadowCells.Add(UploadLeaves(cellBatch,models[run[0]]));
    }
   }
  }
 }
 void BuildWorldLegacy()
 {
  var models=scene.Model.Children.OfType<GeometryModel3D>().ToList();var batching=Environment.GetEnvironmentVariable("MVM_GPU_BATCH_OFF")!="1";
  for(var i=0;i<models.Count;)
  {
   var first=models[i];var material=MaterialFor(first.Material);var farVista=scene.FarVistaModels.Contains(first);var end=i+1;
   if(batching&&!material.Blend&&!material.SourceTranslucent)
    while(end<models.Count&&end-i<BatchLimit&&ReferenceEquals(models[end].Material,first.Material)&&(models[end].BackMaterial is null)==(first.BackMaterial is null)&&scene.FarVistaModels.Contains(models[end])==farVista)end++;
   var run=models.GetRange(i,end-i);var mesh=UploadMany(run);
   foreach(var model in run){var (_,indices,bounds)=Vertices(model,null);world.Add(new GpuMesh(0,0,0,indices.Length,material,model.BackMaterial is not null,bounds){Lightmapped=LeafLightmap(model) is not null});}
   AddWorldItem(mesh,i,run.Count,farVista);i=end;
  }
  // Shadow casters that never need their texture (opaque alpha, not emissive/blended/source-alpha) are merged by
  // 32 m cell regardless of material: a depth-only pass is order-independent, so the shadow map is unchanged.
  if(batching)
  {
   var cells=new Dictionary<(long,long),List<GeometryModel3D>>();
   for(var k=0;k<models.Count;k++)
   {
    var m=world[k].Material;if(!ShadowCellEligible(m))continue;var b=world[k].Bounds;if(b.Empty)continue;
    var key=((long)Math.Floor(b.X/3200),(long)Math.Floor(b.Y/3200));if(!cells.TryGetValue(key,out var list))cells[key]=list=[];list.Add(models[k]);
   }
   foreach(var list in cells.Values)for(var start=0;start<list.Count;start+=1024)shadowCells.Add(UploadMany(list.GetRange(start,Math.Min(1024,list.Count-start))));
  }
 }
 const int Stride=12;
 static void Attributes()
 {
  GL.EnableVertexAttribArray(0);GL.VertexAttribPointer(0,3,VertexAttribPointerType.Float,false,Stride*sizeof(float),0);GL.EnableVertexAttribArray(1);GL.VertexAttribPointer(1,3,VertexAttribPointerType.Float,false,Stride*sizeof(float),3*sizeof(float));
  GL.EnableVertexAttribArray(2);GL.VertexAttribPointer(2,2,VertexAttribPointerType.Float,false,Stride*sizeof(float),6*sizeof(float));GL.EnableVertexAttribArray(3);GL.VertexAttribPointer(3,4,VertexAttribPointerType.Float,false,Stride*sizeof(float),8*sizeof(float));
 }
 // Recovered lightmaps (validated scene, GPU path only). MVM_SOURCE_LIGHTMAPS_OFF=1 per frame restores the prior shading.
 SourceLightmaps.Set? lightmaps;int lightmapAtlas,lightmapCoef,lightmapsLoc,exposureLoc;
 // ---- Sky dome (map pack "sky_dome", SourceSkyDome): drawn first with its own depth range (the
 // world pass ends at 500 m), so every world surface covers it. It never enters the shadow map or the tracer BVH;
 // the tracer sees it through a per-trace background image (DrawSkyDomeBackground). MVM_SKY_DOME_OFF=1 at startup leaves it out; set later,
 // it leaves the dome out of each frame (and of the next trace) drawn while it is set.
 public bool SkyDomeLoaded=>skyDome.Count>0;public int SkyDomeParts {get;private set;}public int SkyDomeTriangles {get;private set;}public (int Width,int Height) SkyDomeTextureSize {get;private set;}public bool LastSkyDomeDrawn {get;private set;}
 public (float R,float G,float B) SkyDomeEmission {get;private set;}
 readonly List<(GpuMesh Mesh,float PanoramaTurns)> skyDome=[];int skyDomeLoc=-1,skyPanoramaLoc=-1;
 Rect3D skyDomeBounds=Rect3D.Empty;
 static string SkyDomeShader(string fragment){var at=fragment.IndexOf('\n',StringComparison.Ordinal);return fragment[..(at+1)]+"#define MVM_SKY_DOME\n"+fragment[(at+1)..];}
 void LoadSkyDome()
 {
  var domes=ReadOptionalMapLayer("sky dome",()=>SourceSkyDome.LoadAll(mapPack!));
  if(domes is null)return;
  var primary=domes[0];SkyDomeParts=domes.Count;SkyDomeEmission=primary.Emission;SkyDomeTriangles=domes.Sum(part=>part.Triangles);SkyDomeTextureSize=(primary.Width,primary.Height);double error=0;
  foreach(var dome in domes)
  {
   skyDomeBounds.Union(dome.Bounds);
   var texture=UploadBgra(dome.Width,dome.Height,dome.Bgra);var material=new GpuMaterial(texture,dome.Emission.R,dome.Emission.G,dome.Emission.B,1,true,true,flipV,false,false);
   if(dome.PanoramaTurns.HasValue)GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
   foreach(var model in dome.Models)
   {
    var (vertices,indices,bounds)=VerticesOf(scene,null,model,null,ref error);var vao=GL.GenVertexArray();var vbo=GL.GenBuffer();var ebo=GL.GenBuffer();GL.BindVertexArray(vao);
    GL.BindBuffer(BufferTarget.ArrayBuffer,vbo);GL.BufferData(BufferTarget.ArrayBuffer,vertices.Length*sizeof(float),vertices,BufferUsageHint.StaticDraw);GL.BindBuffer(BufferTarget.ElementArrayBuffer,ebo);GL.BufferData(BufferTarget.ElementArrayBuffer,indices.Length*sizeof(int),indices,BufferUsageHint.StaticDraw);
    Attributes();GL.BindVertexArray(0);skyDome.Add((new(vao,vbo,ebo,indices.Length,material,true,bounds),dome.PanoramaTurns??2f));
   }
  }
  GL.UseProgram(program);skyDomeLoc=GL.GetUniformLocation(program,"uSkyDome");skyPanoramaLoc=GL.GetUniformLocation(program,"uSkyPanoramaTurns");GL.Uniform1(skyDomeLoc,0);
 }
 // mode: 1 Lit, 2 tracer background (linear, distance in alpha; blending off), 3 Material. Restores near/far, depth, blend and the cached draw state.
 void DrawSkyDome(CameraPose pose,int width,int height,int mode)
 {
  var basis=NativeStage.CameraBasis(pose);var right=System.Windows.Media.Media3D.Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var tanH=(float)Math.Tan(pose.Fov*Math.PI/360);var tanV=tanH*height/width;
  var depthTest=GL.IsEnabled(EnableCap.DepthTest);var blend=GL.IsEnabled(EnableCap.Blend);var multi=SkyDomeParts>1;
  int priorDepthFunc=0,priorDepthMask=1;double priorClearDepth=1;
  if(multi){GL.GetInteger(GetPName.DepthFunc,out priorDepthFunc);GL.GetInteger(GetPName.DepthWritemask,out priorDepthMask);GL.GetDouble(GetPName.DepthClearValue,out priorClearDepth);}
  GL.UseProgram(program);GL.Uniform3(eyeLoc,(float)pose.X,(float)pose.Y,(float)pose.Z);GL.Uniform3(forwardLoc,(float)basis.Forward.X,(float)basis.Forward.Y,(float)basis.Forward.Z);GL.Uniform3(rightLoc,(float)right.X,(float)right.Y,(float)right.Z);GL.Uniform3(upLoc,(float)basis.Up.X,(float)basis.Up.Y,(float)basis.Up.Z);
  GL.Uniform1(tanHLoc,tanH);GL.Uniform1(tanVLoc,tanV);GL.Uniform1(nearLoc,1000f);GL.Uniform1(farLoc,SourceSkyDome.FarDistance(skyDomeBounds,new(pose.X,pose.Y,pose.Z)));GL.Uniform1(actorEnabledLoc,0);GL.Uniform1(flipVLoc,flipV?1:0);GL.Uniform1(textureLoc,0);
  GL.Uniform1(skyDomeLoc,mode);GL.ActiveTexture(TextureUnit.Texture0);
  GL.Disable(EnableCap.CullFace);if(mode==2)GL.Disable(EnableCap.Blend);
  if(multi){GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Less);GL.DepthMask(true);GL.ClearDepth(1);GL.Clear(ClearBufferMask.DepthBufferBit);}
  else{GL.Disable(EnableCap.DepthTest);GL.DepthMask(false);}
  try
  {
   // Source order stays deterministic, while a private sky depth range selects the nearest opaque surface.
   // Closed native Sun meshes therefore retain their front-surface distance in the tracer background alpha.
   foreach(var (mesh,turns) in skyDome){GL.Uniform1(skyPanoramaLoc,turns);var material=mesh.Material;GL.Uniform4(colorLoc,material.R,material.G,material.B,1f);GL.Uniform1(flipVLoc,material.FlipV?1:0);GL.BindTexture(TextureTarget.Texture2D,material.Texture);GL.BindVertexArray(mesh.VertexArray);GL.DrawElements(PrimitiveType.Triangles,mesh.Indices,DrawElementsType.UnsignedInt,0);}
  }
  finally
  {
   if(multi){GL.Clear(ClearBufferMask.DepthBufferBit);GL.ClearDepth(priorClearDepth);GL.DepthFunc((DepthFunction)priorDepthFunc);GL.DepthMask(priorDepthMask!=0);}
   else GL.DepthMask(true);
   GL.BindVertexArray(0);GL.Uniform1(skyDomeLoc,0);GL.Uniform1(nearLoc,1f);GL.Uniform1(farLoc,WorldFarCm);if(depthTest)GL.Enable(EnableCap.DepthTest);else GL.Disable(EnableCap.DepthTest);if(blend)GL.Enable(EnableCap.Blend);ResetDrawState();
  }
 }
 public bool SourceLightmapsEnabled {get;private set;}
 public int LightmappedWorldModels=>world.Count(x=>x.Lightmapped);
 public int LastLightmappedModelsDrawn {get;private set;}
 public int LightmapTextures=>lightmaps?.Textures??0;
 public (int Width,int Height) LightmapAtlasSize=>lightmaps is null?(0,0):(lightmaps.Width,lightmaps.Height);
 // Fixed exposure from the Pitt post-process volume (auto exposure min = max brightness = 1, no bias override value).
 public const float LightmapExposure=1f;
 delegate void LeafWriter(int vertex,Span<float> target);
 LeafWriter? LeafLightmap(GeometryModel3D model)=>LeafLightmapOf(scene,lightmaps,model,allowIncompleteUv:mapPack is {BuiltIn:false});
 static LeafWriter? LeafLightmapOf(GltfScene scene,SourceLightmaps.Set? lightmaps,GeometryModel3D model,bool allowIncompleteUv=false)
 {
  if(lightmaps is null||!scene.GpuLeafSource.TryGetValue(model,out var leaf)||!lightmaps.Nodes.TryGetValue(leaf.Node,out var node)||!lightmaps.Primitives.TryGetValue((leaf.Mesh,leaf.Primitive),out var range))return null;
  if(leaf.Source.Any(s=>s<0||s>=range.Count))
  {
   if(allowIncompleteUv)return null;
   throw new InvalidDataException("Lightmap UVs do not cover a scene primitive.");
  }
  var set=lightmaps;float w=set.Width,h=set.Height,tileX=node[1],tileY=node[2],size=node[3],sx=node[4],sy=node[5],bx=node[6],by=node[7],coef=node[0];
  return (vertex,target)=>{var s=range.Offset+leaf.Source[vertex]*2;var u=set.Uv[s]*sx+bx;var v=set.Uv[s+1]*sy+by;target[0]=(tileX+u*size)/w;target[1]=(tileY+v*.5f*size)/h;target[2]=.5f*size/h;target[3]=coef;};
 }
 // Baked precomputed light volume (exported high-quality SH3 RGB samples) for dynamic objects: actor 968 and the viewmodel.
 public const string VolumeSha256="531d35b3dbf986aaac2f1b71ac12dcaf8cd11832be6fd9a7df253ff2d14bc4cf";
 float[]? volume;int volumeLitLoc,volShLoc,normalToWorldLoc;
 public bool SourceVolumeEnabled {get;private set;}
 public int VolumeSamples=>volume is null?0:volume.Length/31;
 public float[]? LastActorVolumeSh {get;private set;}
 public float[]? LastViewVolumeSh {get;private set;}
 T? ReadOptionalMapLayer<T>(string layer,Func<T?> read)
 {
  static bool ReadFailure(Exception error)=>error is
   IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
    KeyNotFoundException or ArgumentException or InvalidOperationException or FormatException or OverflowException or
    NotSupportedException or SharpGLTF.Validation.ModelException;
  try{return read();}
  catch(Exception error)when(mapPack is {BuiltIn:false}&&(ReadFailure(error)||
   error is AggregateException failures&&failures.InnerExceptions.Count>0&&failures.Flatten().InnerExceptions.All(ReadFailure)))
  {
   Trace.TraceWarning("{0} optional map layer {1} is unavailable. {2}",mapPack.Codename,layer,error.Message);
   return default;
  }
 }
 void LoadVolume()
 {
  var samples=ReadOptionalMapLayer("volume",()=>inputs is not null?Ready(inputs.Volume):ReadVolumeSamples(mapPack!));
  if(samples is null)return;
  volumeLitLoc=GL.GetUniformLocation(program,"uVolumeLit");volShLoc=GL.GetUniformLocation(program,"uVolSh");normalToWorldLoc=GL.GetUniformLocation(program,"uNormalToWorld");
  GL.UseProgram(program);GL.Uniform1(volumeLitLoc,0);GL.UniformMatrix3(normalToWorldLoc,1,false,new float[]{1,0,0,0,1,0,0,0,1});
  volume=samples;
 }
 internal static float[] ReadVolumeSamples(MapPack map)
 {
  var layer=map.Layer("volume")??throw new InvalidDataException("This map has no recovered light volume.");var path=layer.Path;if(ProjectSession.Hash(path)!=layer.Sha256)throw new InvalidDataException("Recovered light volume changed.");
  var bytes=File.ReadAllBytes(path);if(bytes.Length%(31*4)!=0||bytes.Length==0)throw new InvalidDataException("Light volume size changed.");
  var volume=new float[bytes.Length/4];System.Buffer.BlockCopy(bytes,0,volume,0,bytes.Length);if(volume.Any(x=>!float.IsFinite(x)))throw new InvalidDataException("Light volume holds a non-finite value.");
  return volume;
 }
 // Inverse-distance blend of the 8 nearest samples at a native (x,-y,z) point; returns 27 floats as 9 RGB coefficients.
 float[] SampleVolume(double x,double y,double z)
 {
  var v=volume!;double ux=x,uy=-y,uz=z;var best=new (double D,int I)[8];for(var k=0;k<8;k++)best[k]=(double.MaxValue,-1);
  for(var i=0;i<v.Length;i+=31){var dx=v[i]-ux;var dy=v[i+1]-uy;var dz=v[i+2]-uz;var d=dx*dx+dy*dy+dz*dz;if(d<best[7].D){var k=7;while(k>0&&best[k-1].D>d){best[k]=best[k-1];k--;}best[k]=(d,i);}}
  var sh=new float[27];double total=0;
  foreach(var (d,i) in best){if(i<0)continue;var w=1/(d+1);total+=w;for(var c=0;c<9;c++){sh[c*3]+=(float)(w*v[i+4+c]);sh[c*3+1]+=(float)(w*v[i+13+c]);sh[c*3+2]+=(float)(w*v[i+22+c]);}}
  for(var c=0;c<27;c++)sh[c]=(float)(sh[c]/total);return sh;
 }
 void UseVolume(float[] sh,float[] normalToWorld){GL.Uniform3(volShLoc,9,sh);GL.UniformMatrix3(normalToWorldLoc,1,false,normalToWorld);GL.Uniform1(volumeLitLoc,1);}
 void UploadLightmaps(int maxTextureSize)
 {
  if(maxTextureSize<=0)throw new InvalidOperationException("OpenGL reported an invalid texture size limit.");
  var set=ReadOptionalMapLayer("lightmaps",()=>
  {
   if(inputs is null)return SourceLightmaps.LoadForGpu(mapPack!,scene.SourceSha256,maxTextureSize);
   var prefetched=Ready(inputs.Lightmaps);
   SourceLightmaps.RequireGpuTextureSize(prefetched.Width,prefetched.Height,prefetched.CoefficientCount,maxTextureSize);
   return prefetched;
  });
  if(set is null)return;
  lightmapAtlas=GL.GenTexture();GL.ActiveTexture(TextureUnit.Texture5);GL.BindTexture(TextureTarget.Texture2D,lightmapAtlas);
  for(var l=0;l<set.Levels.Length;l++)GL.CompressedTexImage2D(TextureTarget.Texture2D,l,(InternalFormat)0x83F3,set.Width>>l,set.Height>>l,0,set.Levels[l].Length,set.Levels[l]);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureBaseLevel,0);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMaxLevel,set.Levels.Length-1);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
  lightmapCoef=GL.GenTexture();GL.ActiveTexture(TextureUnit.Texture6);GL.BindTexture(TextureTarget.Texture2D,lightmapCoef);
  GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba32f,4,set.CoefficientCount,0,GlPixelFormat.Rgba,PixelType.Float,set.Coefficients);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);
  GL.ActiveTexture(TextureUnit.Texture0);
  var error=GL.GetError();if(error!=OpenTK.Graphics.OpenGL4.ErrorCode.NoError)throw new InvalidOperationException("Lightmap upload failed: "+error);
  GL.UseProgram(program);GL.Uniform1(GL.GetUniformLocation(program,"uLightmapAtlas"),5);GL.Uniform1(GL.GetUniformLocation(program,"uLightmapCoef"),6);
  lightmaps=StreamWorldBatches?set with{Levels=[]}:set;
 }
 static bool ShadowCellEligible(GpuMaterial m)=>m.OpaqueAlpha&&m.A>=1f&&!m.Blend&&!m.Emissive&&!m.SourceTranslucent&&m.AlphaTexture==0;
 readonly List<GpuMesh> shadowCells=[];
 readonly Dictionary<GeometryModel3D,(int Vbo,int FirstVertex,int VertexCount,GpuBounds Bounds)> worldLeafBuffers=new(ReferenceEqualityComparer.Instance);
 bool lightmapsCpuReleased;
 public int ShadowCellBatches=>shadowCells.Count;
 (float[] Vertices,int[] Indices,GpuBounds Bounds) Vertices(GeometryModel3D model,IReadOnlyList<Transform3D>? transforms)
 {
  if(transforms is null&&lightmapsCpuReleased&&worldLeafBuffers.TryGetValue(model,out var span)&&model.Geometry is MeshGeometry3D geom)
  {
   var verts=new float[span.VertexCount*Stride];
   if(verts.Length>0)
   {
    GL.BindBuffer(BufferTarget.ArrayBuffer,span.Vbo);
    GL.GetBufferSubData(BufferTarget.ArrayBuffer,(IntPtr)(span.FirstVertex*Stride*sizeof(float)),verts.Length*sizeof(float),verts);
    GL.BindBuffer(BufferTarget.ArrayBuffer,0);
   }
   return (verts,geom.TriangleIndices.ToArray(),span.Bounds);
  }
  var maxError=MaximumFloatPositionErrorCm;var result=VerticesOf(scene,transforms is null?LeafLightmap(model):null,model,transforms,ref maxError);MaximumFloatPositionErrorCm=maxError;return result;
 }
 // The one vertex conversion (stride 12: position, normal, uv, lightmap) used by every path; pure, so leaves can run in parallel.
 static (float[] Vertices,int[] Indices,GpuBounds Bounds) VerticesOf(GltfScene scene,LeafWriter? lm,GeometryModel3D model,IReadOnlyList<Transform3D>? transforms,ref double MaximumFloatPositionErrorCm)
 {
  if(model.Geometry is not MeshGeometry3D geometry)throw new InvalidDataException("GPU prototype requires triangle mesh geometry.");
  // WPF's relative ImageBrush spans the Oni mesh's full 0..2 U range; GL Repeat wraps at 1.
  var oniAtlas= model.Material is not null&&scene.ReplayReconstruction?.IsOniDiffuse(model.Material)==true;
  // Each of these is a dependency property: asked for once here, not several times for every vertex of a gun that is posed anew each frame.
  var positions=geometry.Positions;var normals=geometry.Normals;var coordinates=geometry.TextureCoordinates;var count=positions.Count;var hasNormals=normals.Count==count;var hasCoordinates=coordinates.Count==count;
  var matrices=transforms?.Select(t=>t.Value).Where(m=>!m.IsIdentity).ToArray();if(matrices is {Length:0})matrices=null;
  var vertices=new float[count*Stride];
  var minX=double.PositiveInfinity;var minY=double.PositiveInfinity;var minZ=double.PositiveInfinity;
  var maxX=double.NegativeInfinity;var maxY=double.NegativeInfinity;var maxZ=double.NegativeInfinity;
  for(var i=0;i<count;i++)
  {
   var p=positions[i];var n=hasNormals?normals[i]:new System.Windows.Media.Media3D.Vector3D(0,0,1);var uv=hasCoordinates?coordinates[i]:new System.Windows.Point(0,0);var k=i*Stride;
   if(matrices is not null)foreach(var matrix in matrices){p=matrix.Transform(p);n=matrix.Transform(n);}
   vertices[k]=(float)p.X;vertices[k+1]=(float)p.Y;vertices[k+2]=(float)p.Z;vertices[k+3]=(float)n.X;vertices[k+4]=(float)n.Y;vertices[k+5]=(float)n.Z;vertices[k+6]=(float)(oniAtlas?uv.X*.5:uv.X);vertices[k+7]=(float)uv.Y;
   if(lm is not null)lm(i,vertices.AsSpan(k+8,4));else vertices[k+11]=-1;
   minX=Math.Min(minX,vertices[k]);minY=Math.Min(minY,vertices[k+1]);minZ=Math.Min(minZ,vertices[k+2]);
   maxX=Math.Max(maxX,vertices[k]);maxY=Math.Max(maxY,vertices[k+1]);maxZ=Math.Max(maxZ,vertices[k+2]);
   MaximumFloatPositionErrorCm=Math.Max(MaximumFloatPositionErrorCm,Math.Max(Math.Abs(p.X-vertices[k]),Math.Max(Math.Abs(p.Y-vertices[k+1]),Math.Abs(p.Z-vertices[k+2]))));
  }
  var bounds=count==0?new GpuBounds(0,0,0,0,0,0,true):new GpuBounds((minX+maxX)*.5,(minY+maxY)*.5,(minZ+maxZ)*.5,(maxX-minX)*.5,(maxY-minY)*.5,(maxZ-minZ)*.5,false);
  return (vertices,geometry.TriangleIndices.ToArray(),bounds);
 }
 readonly record struct LeafData(float[] Vertices,int[] Indices,GpuBounds Bounds,bool Lightmapped,double MaxError);
 static LeafData[] BuildLeaves(GltfScene scene,SourceLightmaps.Set? lightmaps,IReadOnlyList<GeometryModel3D> models,bool allowIncompleteUv=false)
 {
  var leaves=new LeafData[models.Count];
  Parallel.For(0,models.Count,i=>{var model=models[i];var lm=LeafLightmapOf(scene,lightmaps,model,allowIncompleteUv);var error=0d;var (v,ix,b)=VerticesOf(scene,lm,model,null,ref error);leaves[i]=new(v,ix,b,lm is not null,error);});
  return leaves;
 }
 // --verify-startup: the parallel per-leaf conversion against a sequential pass of the same conversion, byte for byte,
 // plus a SHA-256 over every world vertex/index array (no GL needed).
 internal static (int Leaves,bool Identical,string Sha256,int Lightmapped,double MaxError) CheckLeafConversion(GltfScene scene)
 {
  var lightmaps=scene.SourceMap is { } map&&map.Has("lightmaps")?SourceLightmaps.Load(map,scene.SourceSha256):null;var models=scene.Model.Children.OfType<GeometryModel3D>().ToList();
  var parallel=BuildLeaves(scene,lightmaps,models);var same=true;var lit=0;var maxError=0d;using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
  for(var i=0;i<models.Count;i++)
  {
   var lm=LeafLightmapOf(scene,lightmaps,models[i]);var error=0d;var (v,ix,b)=VerticesOf(scene,lm,models[i],null,ref error);var p=parallel[i];
   same&=System.Runtime.InteropServices.MemoryMarshal.AsBytes(v.AsSpan()).SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(p.Vertices.AsSpan()))&&ix.AsSpan().SequenceEqual(p.Indices)&&b.Equals(p.Bounds)&&(lm is not null)==p.Lightmapped&&BitConverter.DoubleToInt64Bits(error)==BitConverter.DoubleToInt64Bits(p.MaxError);
   hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(v.AsSpan()));hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(ix.AsSpan()));if(lm is not null)lit++;maxError=Math.Max(maxError,error);
  }
  return(models.Count,same,Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(),lit,maxError);
 }
 // UploadMany over prepared leaves: the same concatenation, base-vertex offsets, bounds union and GL calls.
 GpuMesh UploadLeaves(IReadOnlyList<LeafData> parts,GeometryModel3D first)
 {
  var vertices=new float[parts.Sum(x=>x.Vertices.Length)];var indices=new int[parts.Sum(x=>x.Indices.Length)];
  int v=0,ix=0;foreach(var part in parts){var baseVertex=v/Stride;Array.Copy(part.Vertices,0,vertices,v,part.Vertices.Length);for(var k=0;k<part.Indices.Length;k++)indices[ix+k]=part.Indices[k]+baseVertex;v+=part.Vertices.Length;ix+=part.Indices.Length;}
  var nonEmpty=parts.Where(x=>!x.Bounds.Empty).Select(x=>x.Bounds).ToList();
  var bounds=nonEmpty.Count==0?new GpuBounds(0,0,0,0,0,0,true):Union(nonEmpty);
  var vao=GL.GenVertexArray();var vbo=GL.GenBuffer();var ebo=GL.GenBuffer();GL.BindVertexArray(vao);GL.BindBuffer(BufferTarget.ArrayBuffer,vbo);GL.BufferData(BufferTarget.ArrayBuffer,vertices.Length*sizeof(float),vertices,BufferUsageHint.StaticDraw);GL.BindBuffer(BufferTarget.ElementArrayBuffer,ebo);GL.BufferData(BufferTarget.ElementArrayBuffer,indices.Length*sizeof(int),indices,BufferUsageHint.StaticDraw);
  Attributes();GL.BindVertexArray(0);
  return new(vao,vbo,ebo,indices.Length,MaterialFor(first.Material),first.BackMaterial is not null,bounds);
 }
 GpuMesh UploadMany(IReadOnlyList<GeometryModel3D> run)
 {
  var parts=run.Select(m=>Vertices(m,null)).ToList();var vertices=new float[parts.Sum(x=>x.Vertices.Length)];var indices=new int[parts.Sum(x=>x.Indices.Length)];
  int v=0,ix=0;foreach(var part in parts){var baseVertex=v/Stride;Array.Copy(part.Vertices,0,vertices,v,part.Vertices.Length);for(var k=0;k<part.Indices.Length;k++)indices[ix+k]=part.Indices[k]+baseVertex;v+=part.Vertices.Length;ix+=part.Indices.Length;}
  var nonEmpty=parts.Where(x=>!x.Bounds.Empty).Select(x=>x.Bounds).ToList();
  var bounds=nonEmpty.Count==0?new GpuBounds(0,0,0,0,0,0,true):Union(nonEmpty);
  var vao=GL.GenVertexArray();var vbo=GL.GenBuffer();var ebo=GL.GenBuffer();GL.BindVertexArray(vao);GL.BindBuffer(BufferTarget.ArrayBuffer,vbo);GL.BufferData(BufferTarget.ArrayBuffer,vertices.Length*sizeof(float),vertices,BufferUsageHint.StaticDraw);GL.BindBuffer(BufferTarget.ElementArrayBuffer,ebo);GL.BufferData(BufferTarget.ElementArrayBuffer,indices.Length*sizeof(int),indices,BufferUsageHint.StaticDraw);
  Attributes();GL.BindVertexArray(0);
  return new(vao,vbo,ebo,indices.Length,MaterialFor(run[0].Material),run[0].BackMaterial is not null,bounds);
 }
 static GpuBounds Union(IReadOnlyList<GpuBounds> all)
 {
  double x0=all.Min(b=>b.X-b.ExtentX),y0=all.Min(b=>b.Y-b.ExtentY),z0=all.Min(b=>b.Z-b.ExtentZ),x1=all.Max(b=>b.X+b.ExtentX),y1=all.Max(b=>b.Y+b.ExtentY),z1=all.Max(b=>b.Z+b.ExtentZ);
  return new((x0+x1)*.5,(y0+y1)*.5,(z0+z1)*.5,(x1-x0)*.5,(y1-y0)*.5,(z1-z0)*.5,false);
 }
 GpuMesh Upload(GeometryModel3D model,IReadOnlyList<Transform3D>? transforms=null,bool reverseWinding=false)
 {
  var maxError=MaximumFloatPositionErrorCm;var (vertices,indices,bounds)=VerticesOf(scene,null,model,transforms,ref maxError);MaximumFloatPositionErrorCm=maxError;
  if(reverseWinding)for(var i=0;i+2<indices.Length;i+=3)(indices[i+1],indices[i+2])=(indices[i+2],indices[i+1]);
  var vao=GL.GenVertexArray();var vbo=GL.GenBuffer();var ebo=GL.GenBuffer();GL.BindVertexArray(vao);GL.BindBuffer(BufferTarget.ArrayBuffer,vbo);GL.BufferData(BufferTarget.ArrayBuffer,vertices.Length*sizeof(float),vertices,BufferUsageHint.StaticDraw);GL.BindBuffer(BufferTarget.ElementArrayBuffer,ebo);GL.BufferData(BufferTarget.ElementArrayBuffer,indices.Length*sizeof(int),indices,BufferUsageHint.StaticDraw);
  Attributes();GL.BindVertexArray(0);
  return new(vao,vbo,ebo,indices.Length,MaterialFor(model.Material),model.BackMaterial is not null,bounds);
 }
 // Reject only a mesh whose entire uploaded AABB is outside a GL clip plane.
 // The two-centimeter slack covers rounding at a plane boundary; false positives
 // cost a draw call, while false negatives would change the rendered image.
 static bool Outside(GpuBounds bounds,ClipPlane plane)
 {
  return !bounds.Empty&&plane.X*bounds.X+plane.Y*bounds.Y+plane.Z*bounds.Z+plane.Offset
   +plane.AbsX*bounds.ExtentX+plane.AbsY*bounds.ExtentY+plane.AbsZ*bounds.ExtentZ < -2;
 }
 static bool Visible(GpuMesh mesh,ClipPlane[] planes)
 {
  foreach(var plane in planes)if(Outside(mesh.Bounds,plane))return false;
  return true;
 }
 bool DrawFarVistas(ReplayFrame frame,int width,int height,Point3D eye,Vector3D forward,ClipPlane[] nearPlanes,bool wet,bool sky)
 {
  LastFarVistaModelsDrawn=0;
  if(farVistaItems.Count==0||Environment.GetEnvironmentVariable("MVM_FAR_VISTAS_OFF")=="1"||layerMask is { } mask&&!mask.Shows(LayerWorld))return false;
  var start=new ClipPlane(forward,eye,-WorldFarCm);var end=new ClipPlane(-forward,eye,FarVistaFarCm);
  ClipPlane[] farPlanes=nearPlanes.Length==0?[start,end]:[start,end,..nearPlanes.AsSpan(2)];
  var visible=new List<(GpuMesh Mesh,int Leaves)>();
  foreach(var item in farVistaItems)
  {
   var leaves=0;
   for(var k=item.First;k<item.First+item.Count;k++)
   {
    var leaf=world[k];if(!Visible(leaf,farPlanes))continue;
    leaves++;
    if(Visible(leaf,nearPlanes))continue; // Count a leaf crossing the split only once in the world totals.
    LastWorldModelsDrawn++;if(SourceLightmapsEnabled&&leaf.Lightmapped)LastLightmappedModelsDrawn++;
   }
   if(leaves>0)visible.Add((item.Mesh,leaves));
  }
  if(visible.Count==0)return false;

  // Both sky and far geometry are behind the entire near pass. Fill the custom sky before the far geometry,
  // so the later near depth clear cannot make the late sky overwrite a vista or its cutout holes.
  if(sky)DrawAtmosphereSky(frame,width,height);
  SetLayerGroup(LayerWorld);
  GL.Uniform1(nearLoc,WorldFarCm);GL.Uniform1(farLoc,FarVistaFarCm);
  if(wet)SetWorldWet(true);
  try
  {
   foreach(var (mesh,leaves) in visible){DrawMesh(mesh,leaves);LastFarVistaModelsDrawn+=leaves;}
  }
  finally
  {
   if(wet)SetWorldWet(false);
   // Retain the far color and the ordinary near projection for geometry, effects and depth-based postprocessing.
   GL.DepthMask(true);GL.Clear(ClearBufferMask.DepthBufferBit);
   GL.Uniform1(nearLoc,1f);GL.Uniform1(farLoc,WorldFarCm);ResetDrawState();
  }
  return sky;
 }
 public void Draw(ReplayFrame frame,int width,int height,CompositionSettings? composition=null)
 {
  using var effects=EffectSwitches.ForFrame(frame.TimeMs);
  if(program==0)throw new InvalidOperationException("GPU renderer has not loaded its source scene.");
  FreecamMeasure.Lap("before-world-draw");
  EnsureActor(frame.TimeMs);FreecamMeasure.Lap("ensure-actor");
  var environment=composition??RenderSettings.CompositionAt(frame.TimeMs);if(composition is null&&!environment.PreviewEnabled&&environment.WhiteWorldAmount>0)environment=environment with{WhiteWorldAmount=0};sceneComposition=environment;ActorsFrom(environment,frame.TimeMs);
  var whiteWorldAmount=activeDisplayMode==ViewportDisplayMode.Lit?environment.WhiteWorldAmount:0;
  PrepareObjects(environment,frame.TimeMs);PrepareDroppedWeapons(frame.TimeMs,frame);PrepareMoments(environment,frame.TimeMs);GL.UseProgram(program);PhotographicPlateViewport(width,height);SetObjectLights(program,environment,frame.TimeMs);FreecamMeasure.Lap("prepare-objects");
  GL.Uniform1(whiteWorldAmountLoc,(float)whiteWorldAmount);
  {var turf=FlowerBloom.TurfUniforms(activeDisplayMode==ViewportDisplayMode.Lit?FlowerBloom.Turf(BloomSettings(environment),frame.TimeMs):[]);turfCount=turf.Count;GL.Uniform1(turfCountLoc,turf.Count);if(turf.Count>0)GL.Uniform4(turfLoc,FlowerBloom.MaxTurf,turf.Data);
   var blood=BloodFx.Uniforms(activeDisplayMode==ViewportDisplayMode.Lit?BloodFx.Active(environment,frame.TimeMs):[]);bloodCount=blood.Count;bloodUniforms=blood;GL.Uniform1(bloodCountLoc,blood.Count);if(blood.Count>0){GL.Uniform4(bloodALoc,BloodFx.MaxDecals,blood.A);GL.Uniform4(bloodBLoc,BloodFx.MaxDecals,blood.B);bloodLook=BloodFx.Look(environment);GL.Uniform4(bloodLookLoc,1,bloodLook);GL.Uniform3(bloodStainLoc,1,BloodFx.Stain(environment));}}
  {var waves=ColourWaves.Uniforms(activeDisplayMode==ViewportDisplayMode.Lit?ColourWaves.Active(environment,frame.TimeMs):[]);GL.Uniform1(waveCountLoc,waves.Count);if(waves.Count>0){GL.Uniform4(waveALoc,ColourWaves.MaxWaves,waves.A);GL.Uniform4(waveBLoc,ColourWaves.MaxWaves,waves.B);GL.Uniform3(waveGlowColorLoc,ColourWaves.GlowColor[0],ColourWaves.GlowColor[1],ColourWaves.GlowColor[2]);}}
  GL.Uniform1(whiteWorldShadowDepthOffsetLoc,(float)environment.WhiteWorldShadowDepthOffset);GL.Uniform1(bloodWhiteWorldLoc,BloodFx.WhiteWorldOff?0:1);SetRasterPaint(environment,frame.TimeMs);
  realmLightingForFrame=!mapPreview&&RealmLit(frame);
  maskCutoutForFrame=Environment.GetEnvironmentVariable("MVM_MASK_CUTOUT_OFF")!="1";
  var litDisplay=activeDisplayMode==ViewportDisplayMode.Lit;var sunOn=litDisplay&&sourceLight is not null&&Environment.GetEnvironmentVariable("MVM_SOURCE_SUN_OFF")!="1";
  SourceShadowsEnabled=sunOn&&shadowProgram!=0&&Environment.GetEnvironmentVariable("MVM_SOURCE_SHADOWS_OFF")!="1";LastShadowCastersDrawn=0;
  if(SourceShadowsEnabled)DrawShadowMap(frame,EnvironmentSunDirection(environment,sourceLight!.SunDirectionNative));else{GL.UseProgram(program);GL.Uniform1(mShadowsLoc,0);}FreecamMeasure.Lap("shadow-map");
  sourceAlphaForFrame=Environment.GetEnvironmentVariable("MVM_SOURCE_ALPHA_OFF")!="1";LastSourceTranslucentDrawn=0;LastSourceCutoutDrawn=0;
  hiForFrame=sourceTexturesLoaded&&Environment.GetEnvironmentVariable("MVM_SOURCE_TEXTURES_OFF")!="1";
    SourceIblEnabled=sunOn&&!realmLightingForFrame&&sourceIbl is not null&&Environment.GetEnvironmentVariable("MVM_SOURCE_IBL_OFF")!="1";GL.Uniform1(iblLoc,SourceIblEnabled?1:0);
  SourceFogEnabled=sunOn&&sourceFog is not null&&(!environment.CustomFog||environment.FogEnabled)&&Environment.GetEnvironmentVariable("MVM_SOURCE_FOG_OFF")!="1"&&(environment.CustomFog||!realmLightingForFrame);
  if(SourceFogEnabled)
  {
   var fog=EnvironmentFog(environment,sourceFog!);double density=fog.Density/1000,falloff=fog.HeightFalloff/1000;
   GL.Uniform1(fogLoc,1);GL.Uniform1(fogCollapsedLoc,(float)(density*Math.Pow(2,-Math.Max(-127,falloff*(frame.Camera.Z-fog.FogHeightCm)))));
   GL.Uniform1(fogDensityLoc,(float)density);GL.Uniform1(fogFalloffLoc,(float)falloff);GL.Uniform1(fogStartLoc,(float)fog.StartDistanceCm);GL.Uniform1(fogHeightLoc,(float)fog.FogHeightCm);
   GL.Uniform1(fogMinOpacityLoc,(float)(1-fog.MaxOpacity));GL.Uniform3(fogColorLoc,fog.Inscattering.R,fog.Inscattering.G,fog.Inscattering.B);GL.Uniform3(fogDirColorLoc,fog.Directional.R,fog.Directional.G,fog.Directional.B);GL.Uniform3(fogColorLinearLoc,fog.InscatteringLinear.R,fog.InscatteringLinear.G,fog.InscatteringLinear.B);GL.Uniform3(fogDirLinearLoc,fog.DirectionalLinear.R,fog.DirectionalLinear.G,fog.DirectionalLinear.B);
  }
  else GL.Uniform1(fogLoc,0);
  SourceMraEnabled=sunOn&&mraSet is not null&&Environment.GetEnvironmentVariable("MVM_SOURCE_MRA_OFF")!="1";surfaceMraEnabled=SourceMraEnabled||SourceIblEnabled&&Environment.GetEnvironmentVariable("MVM_SOURCE_MRA_OFF")!="1";disableMraForFrame=!surfaceMraEnabled;LastMraModelsDrawn=0;
  // A custom sun relights the bake (MVM_RELIGHT_OFF=1 restores the old sun-only shading without lightmaps).
  var relight=(environment.CustomLighting||environment.CloudShadowsActive&&Environment.GetEnvironmentVariable("MVM_ATMOSPHERE_OFF")!="1")&&!realmLightingForFrame&&Environment.GetEnvironmentVariable("MVM_RELIGHT_OFF")!="1";
  SourceLightmapsEnabled=sunOn&&(!environment.CustomLighting||relight)&&lightmaps is not null&&Environment.GetEnvironmentVariable("MVM_SOURCE_LIGHTMAPS_OFF")!="1";SetRelight(SourceLightmapsEnabled&&relight,environment,frame);GL.UseProgram(program);GL.Uniform1(lightmapsLoc,SourceLightmapsEnabled?1:0);GL.Uniform1(lightmapFillLoc,Environment.GetEnvironmentVariable("MVM_LIGHTMAP_EDGE_OFF")=="1"?0:1);GL.Uniform1(lightmapDebugLoc,int.TryParse(Environment.GetEnvironmentVariable("MVM_LIGHTMAP_DEBUG"),out var lmDebug)?lmDebug:0);LastLightmappedModelsDrawn=0;
  SourceVolumeEnabled=sunOn&&!realmLightingForFrame&&!environment.CustomLighting&&volume is not null&&Environment.GetEnvironmentVariable("MVM_SOURCE_VOLUME_OFF")!="1";LastActorVolumeSh=null;if(volume is not null)GL.Uniform1(volumeLitLoc,0);
  GL.Viewport(0,0,width,height);if(activeDisplayMode is ViewportDisplayMode.Wireframe or ViewportDisplayMode.Solid)GL.ClearColor(.07f,.08f,.1f,1);else if(hdrOutput)GL.ClearColor(WhiteWorldBackground(BackgroundLinear[0],whiteWorldAmount),WhiteWorldBackground(BackgroundLinear[1],whiteWorldAmount),WhiteWorldBackground(BackgroundLinear[2],whiteWorldAmount),1);else GL.ClearColor(WhiteWorldBackground(191f/255,whiteWorldAmount),WhiteWorldBackground(203f/255,whiteWorldAmount),WhiteWorldBackground(208f/255,whiteWorldAmount),1);if(layerMask is { } lm){if(lm.Data)GL.ClearColor(0,0,0,-1);else if(!lm.Shows(LayerWorld))GL.ClearColor(0,0,0,0);}GL.Clear(ClearBufferMask.ColorBufferBit|ClearBufferMask.DepthBufferBit);GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);GL.Enable(EnableCap.Blend);Blend(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);GL.FrontFace(FrontFaceDirection.Ccw);if(layerMask is {Data:true})GL.Disable(EnableCap.Blend);
  GL.UseProgram(program);GL.Uniform1(DisplayModeLocation,(int)activeDisplayMode);SetDataPass();GL.Uniform1(textureLoc,0);GL.Uniform1(flipVLoc,flipV?1:0);GL.Uniform1(actorEnabledLoc,0);
  var pose=frame.Camera;var basis=NativeStage.CameraBasis(pose);var right=System.Windows.Media.Media3D.Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var tanH=(float)Math.Tan(pose.Fov*Math.PI/360);var tanV=tanH*height/width;
  GL.Uniform3(eyeLoc,(float)pose.X,(float)pose.Y,(float)pose.Z);GL.Uniform3(forwardLoc,(float)basis.Forward.X,(float)basis.Forward.Y,(float)basis.Forward.Z);GL.Uniform3(rightLoc,(float)right.X,(float)right.Y,(float)right.Z);GL.Uniform3(upLoc,(float)basis.Up.X,(float)basis.Up.Y,(float)basis.Up.Z);GL.Uniform1(tanHLoc,tanH);GL.Uniform1(tanVLoc,tanV);GL.Uniform1(nearLoc,1f);GL.Uniform1(farLoc,WorldFarCm);SourceSunEnabled=sunOn;
  if(SourceSunEnabled){var sun=EnvironmentSunDirection(environment,sourceLight!.SunDirectionNative);var tint=EnvironmentSunTint(environment);var sunStrength=environment.CustomLighting?environment.SunIntensity:1;var skyStrength=environment.CustomLighting?environment.SkyIntensity:1;lookLight=((float)sun.X,(float)sun.Y,(float)sun.Z);GL.Uniform3(lightLoc,(float)sun.X,(float)sun.Y,(float)sun.Z);GL.Uniform3(sunTintLoc,(float)(sourceLight.SunTint.R*tint.R*sunStrength),(float)(sourceLight.SunTint.G*tint.G*sunStrength),(float)(sourceLight.SunTint.B*tint.B*sunStrength));GL.Uniform3(skyTintLoc,(float)(sourceLight.SkyTint.R*skyStrength),(float)(sourceLight.SkyTint.G*skyStrength),(float)(sourceLight.SkyTint.B*skyStrength));}
  else{lookLight=((float)basis.Forward.X,(float)basis.Forward.Y,(float)basis.Forward.Z);GL.Uniform3(lightLoc,(float)basis.Forward.X,(float)basis.Forward.Y,(float)basis.Forward.Z);GL.Uniform3(sunTintLoc,1f,1f,1f);GL.Uniform3(skyTintLoc,1f,1f,1f);}
  var atmosphere=PrepareAtmosphere(frame,environment,SourceSunEnabled,width);FreecamMeasure.Lap("atmosphere");
  disableNormalMapForFrame=!litDisplay||Environment.GetEnvironmentVariable("MVM_WALLPANEL_NORMAL_OFF")=="1";
  disableSourceNormalsForFrame=!litDisplay||Environment.GetEnvironmentVariable("MVM_SOURCE_NORMALS_OFF")=="1";
  var cull=Environment.GetEnvironmentVariable("MVM_GPU_DISABLE_FRUSTUM_CULL")!="1";
  var eye=new Point3D(pose.X,pose.Y,pose.Z);LastWorldModelsDrawn=0;LastNormalMappedModelsDrawn=0;LastSourceNormalModelsDrawn=0;lastSourceNormalDraws.Clear();
  var planes=cull?new[]{new ClipPlane(basis.Forward,eye,-1),new ClipPlane(-basis.Forward,eye,WorldFarCm),
   new ClipPlane(right+basis.Forward*tanH,eye,0),new ClipPlane(-right+basis.Forward*tanH,eye,0),
   new ClipPlane(basis.Up+basis.Forward*tanV,eye,0),new ClipPlane(-basis.Up+basis.Forward*tanV,eye,0)}:[];
  GL.Uniform1(profileFlatLoc,Environment.GetEnvironmentVariable("MVM_PROFILE_FLAT_SHADER")=="1"?1:0);LastTrianglesDrawn=0;
  var domeMode=(layerMask is null||layerMask is {Data:false} domeMask&&domeMask.Shows(LayerWorld))&&SkyDomeLoaded&&!realmLightingForFrame&&Environment.GetEnvironmentVariable("MVM_SKY_DOME_OFF")!="1"?activeDisplayMode switch{ViewportDisplayMode.Lit=>1,ViewportDisplayMode.Material=>3,_=>0}:0;LastSkyDomeDrawn=domeMode>0;if(domeMode>0)DrawSkyDome(pose,width,height,domeMode);
  ResetDrawState();var translucent=new List<TranslucentDraw>();LastBlendWorldModelsDrawn=0;
  var skyDrawn=DrawFarVistas(frame,width,height,eye,basis.Forward,planes,atmosphere.Active,atmosphere.Sky&&layerMask?.Data!=true);
  var visibleItems=new List<(GpuMesh Mesh,int Leaves)>();
  foreach(var item in items){var leaves=0;for(var k=item.First;k<item.First+item.Count;k++)if(!cull||Visible(world[k],planes)){leaves++;if(SourceLightmapsEnabled&&world[k].Lightmapped)LastLightmappedModelsDrawn++;}if(leaves>0)visibleItems.Add((item.Mesh,leaves));}
  var visible=visibleItems.Select(x=>x.Mesh).ToList();FreecamMeasure.Lap("cull");
  var prepassSample=ActorAt(frame);var prepassRun=prepassSample is { } ps?(Environment.GetEnvironmentVariable("MVM_ACTOR_STATIC_POSE")=="1"?-1:secondActor!.RunPoseIndex(ps)):-1;
  PrepassEnabled=litDisplay&&Environment.GetEnvironmentVariable("MVM_GPU_PREPASS")=="1";  // experimental, off by default: no measured gain, not pixel-identical
  if(PrepassEnabled)
  {
   GL.UseProgram(prepassProgram);GL.ColorMask(false,false,false,false);GL.ActiveTexture(TextureUnit.Texture0);
   GL.Uniform3(pEyeLoc,(float)pose.X,(float)pose.Y,(float)pose.Z);GL.Uniform3(pForwardLoc,(float)basis.Forward.X,(float)basis.Forward.Y,(float)basis.Forward.Z);GL.Uniform3(pRightLoc,(float)right.X,(float)right.Y,(float)right.Z);GL.Uniform3(pUpLoc,(float)basis.Up.X,(float)basis.Up.Y,(float)basis.Up.Z);GL.Uniform1(pTanHLoc,tanH);GL.Uniform1(pTanVLoc,tanV);GL.Uniform1(pNearLoc,1f);GL.Uniform1(pFarLoc,WorldFarCm);GL.Uniform1(pActorEnabledLoc,0);
   foreach(var mesh in visible)if(PrepassEligible(mesh,sourceAlphaForFrame))PrepassMesh(mesh,sourceAlphaForFrame);
   if(prepassSample is { } pa)
   {
    var angle=-pa.SourceViewYawDeg*Math.PI/180;GL.Uniform1(pActorEnabledLoc,1);GL.Uniform3(pActorOriginLoc,(float)pa.NativeRootCm.X,(float)pa.NativeRootCm.Y,(float)(pa.NativeRootCm.Z-RecordedSecondActor.FeetOffsetCm));GL.Uniform1(pActorCosLoc,(float)Math.Cos(angle));GL.Uniform1(pActorSinLoc,(float)Math.Sin(angle));
    foreach(var mesh in prepassRun<0?actorModels:actorRunModels[prepassRun])if(PrepassEligible(mesh,sourceAlphaForFrame))PrepassMesh(mesh,sourceAlphaForFrame);
    GL.Uniform1(pActorEnabledLoc,0);
   }
   DrawPlayerPrepass(frame,sourceAlphaForFrame);
   if(LayerPresent(LayerWorld))DrawDroppedWeaponPrepass(frame,sourceAlphaForFrame);
   DrawAbilityPrepass(frame,sourceAlphaForFrame);
   if(frame.BoltPresent)foreach(var mesh in bolt)if(PrepassEligible(mesh,sourceAlphaForFrame))PrepassMesh(mesh,sourceAlphaForFrame);
   GL.ColorMask(true,true,true,true);GL.UseProgram(program);GL.BindVertexArray(0);
  }
  prepassDepthOnly=PrepassEnabled;
  if(atmosphere.Active)SetWorldWet(true);
  if(BeginLayer(LayerWorld))try{foreach(var (mesh,leaves) in visibleItems)
  {
   if(mesh.Material.Blend||sourceAlphaForFrame&&mesh.Material.SourceTranslucent){translucent.Add(new(mesh,mesh.Bounds));LastBlendWorldModelsDrawn++;}else DrawMesh(mesh,leaves);
   LastWorldModelsDrawn+=leaves;
  }}finally{EndLayer();}
  if(atmosphere.Active)SetWorldWet(false);FreecamMeasure.Lap("world");
  // White world floor reflections (GpuWhiteReflections.cs) need the map's own depth before anything else is drawn over it.
  var whiteReflect=whiteWorldAmount>0&&environment.WhiteWorldReflectionAmount>0&&!PrepassEnabled&&!WhiteReflectRasterOff&&layerMask?.Data!=true&&(layerMask?.Shows(LayerWorld)??true)&&Environment.GetEnvironmentVariable("MVM_PROFILE_FLAT_SHADER")!="1";
  worldDepthReady=false;if(whiteReflect)CaptureWorldDepth(width,height);var mapTranslucent=translucent.Count;
  LastSecondActorModelsDrawn=0;LastSecondActorRoot=null;LastSecondActorPoseIndex=-1;
  var actorSample=ActorAt(frame);
  void DrawPlayerLayer(List<TranslucentDraw> blended)
  {
   if(actorSample is { } sample&&BeginLayer(LayerPlayers))try
   {
    var runIndex=Environment.GetEnvironmentVariable("MVM_ACTOR_STATIC_POSE")=="1"?-1:secondActor!.RunPoseIndex(sample);
    var actorPose=runIndex<0?actorModels:actorRunModels[runIndex];
    LastSecondActorModelsDrawn=actorPose.Count;LastSecondActorRoot=sample.NativeRootCm;LastSecondActorPoseIndex=runIndex;
    var angle=-sample.SourceViewYawDeg*Math.PI/180;
    GL.Uniform1(actorEnabledLoc,1);
    GL.Uniform3(actorOriginLoc,(float)sample.NativeRootCm.X,(float)sample.NativeRootCm.Y,(float)(sample.NativeRootCm.Z-RecordedSecondActor.FeetOffsetCm));
    GL.Uniform1(actorCosLoc,(float)Math.Cos(angle));GL.Uniform1(actorSinLoc,(float)Math.Sin(angle));
    if(SourceVolumeEnabled){LastActorVolumeSh=SampleVolume(sample.NativeRootCm.X,sample.NativeRootCm.Y,sample.NativeRootCm.Z-RecordedSecondActor.FeetOffsetCm+90);UseVolume(LastActorVolumeSh,[1,0,0,0,1,0,0,0,1]);}
    try{foreach(var mesh in actorPose)DrawMesh(mesh);}finally{GL.Uniform1(actorEnabledLoc,0);if(volume is not null)GL.Uniform1(volumeLitLoc,0);}
   }finally{EndLayer();}
   FreecamMeasure.Lap("actor968");
   if(BeginLayer(LayerPlayers))try{DrawPlayers(frame,blended);}finally{EndLayer();}FreecamMeasure.Lap("players");
  }
  var surfacesDue=true;void DrawSurfaces(){if(!surfacesDue)return;surfacesDue=false;DrawMapSurfaces(frame,width,height,environment,1-whiteWorldAmount);}
  // Player overlap (Look > World style, White world only): the map never covers a player. The map's own sky and translucent surfaces go
  // down first; one colourless pass of the players then puts the far depth on every pixel they cover, so the normal player draw that
  // follows sorts the players among themselves and against later objects and effects, but not against the map. Not in data passes or
  // with the depth prepass. MVM_PLAYER_OVERLAP_OFF=1 = off.
  playersOverWorld=whiteWorldAmount>0&&environment.PlayerOverlap&&!PrepassEnabled&&layerMask?.Data!=true&&Environment.GetEnvironmentVariable("MVM_PLAYER_OVERLAP_OFF")!="1";
  if(playersOverWorld)
  {
   GL.DepthMask(true);sDepth=-1;
   if((layerMask?.Shows(LayerWorld)??true)&&atmosphere.Sky&&!skyDrawn){DrawAtmosphereSky(frame,width,height);skyDrawn=true;}
   DrawSorted(translucent.GetRange(0,mapTranslucent));translucent.RemoveRange(0,mapTranslucent);mapTranslucent=0;
   GL.GetInteger(GetPName.DepthFunc,out var mapDepthFunc);GL.UseProgram(program);ResetDrawState();
   GL.ColorMask(false,false,false,false);GL.DepthFunc(DepthFunction.Always);GL.DepthRange(1,1);
   try{DrawPlayerLayer([]);}finally{GL.DepthRange(0,1);GL.DepthFunc((DepthFunction)mapDepthFunc);GL.ColorMask(true,true,true,true);ResetDrawState();}
  }
  DrawPlayerLayer(translucent);
  if(BeginLayer(LayerWorld))try
  {
   if(turfCount>0)GL.Uniform1(turfCountLoc,0);if(bloodCount>0)GL.Uniform1(bloodCountLoc,0);SuspendPaint(true);
   var first=translucent.Count;photographicPlateSuspended++;
   try{DrawSceneObjects(translucent);DrawDroppedWeapons(translucent);}
   finally{RememberPhotographicNativeMeshes(translucent,first);photographicPlateSuspended--;}
  }
  finally{if(turfCount>0||bloodCount>0){GL.UseProgram(program);GL.Uniform1(turfCountLoc,turfCount);GL.Uniform1(bloodCountLoc,bloodCount);}SuspendPaint(false);EndLayer();}
  if(BeginLayer(LayerEffects))try{DrawMoments();DrawAbilities(frame,translucent);if(frame.BoltPresent)foreach(var mesh in bolt)DrawMesh(mesh);}finally{EndLayer();}FreecamMeasure.Lap("abilities");
  prepassDepthOnly=false;GL.DepthMask(true);sDepth=-1;
  if(layerMask?.Data!=true&&(layerMask?.Shows(LayerWorld)??true)){if(atmosphere.Sky&&!skyDrawn)DrawAtmosphereSky(frame,width,height);if(atmosphere.Wet&&atmosphere.Puddles>0)DrawAtmosphereReflections(frame,width,height);}
  // World and player translucency share the completed opaque depth buffer and
  // one back-to-front ordering; player commands restore their local transforms.
  // The map's light sheets and water (GpuMapSurfaces.cs) lie on the solid world and its marks and under glass, smoke and effects.
  void DrawSorted(List<TranslucentDraw> draws)
  {
   if(draws.Count==0){DrawSurfaces();return;}
   // Marks lie on solid surfaces, so they come first and in the order of the map, a step before their wall however far it is.
   var marks=draws.FindAll(d=>d.Mesh.Material.Decal);if(marks.Count>0)draws=draws.FindAll(d=>!d.Mesh.Material.Decal);
   draws.Sort((a,b)=>Depth(b.Bounds,eye,basis.Forward).CompareTo(Depth(a.Bounds,eye,basis.Forward)));
   GL.DepthMask(false);sDepth=0;translucentPass=true;
   if(marks.Count>0)
   {
    GL.Enable(EnableCap.PolygonOffsetFill);GL.PolygonOffset(-1,-4);
    try{foreach(var draw in marks)if(layerMask is not { } mm||!mm.Data&&mm.Shows(draw.Group)){SetLayerGroup(draw.Group);DrawTranslucent(draw);}}
    finally{GL.PolygonOffset(0,0);GL.Disable(EnableCap.PolygonOffsetFill);}
   }
   if(surfacesDue&&mapSurfaces is not null){translucentPass=false;DrawSurfaces();GL.DepthMask(false);sDepth=0;translucentPass=true;}
   try{foreach(var draw in draws)if(layerMask is not { } tm||!tm.Data&&tm.Shows(draw.Group)){SetLayerGroup(draw.Group);DrawTranslucent(draw);}}
   finally{translucentPass=false;GL.DepthMask(true);sDepth=-1;}
  }
  // White world floor reflections lie over the map's own translucent surfaces (its floor decals would otherwise cut holes in them);
  // players', objects' and effects' translucency still draws over the reflection.
  if(whiteReflect){DrawSorted(translucent.GetRange(0,mapTranslucent));DrawWhiteReflections(frame,width,height,whiteWorldAmount*environment.WhiteWorldReflectionAmount,environment.WhiteWorldReflectionSoftness);DrawSorted(translucent.GetRange(mapTranslucent,translucent.Count-mapTranslucent));}
  else DrawSorted(translucent);
  FreecamMeasure.Lap("sky-translucent");
  if(atmosphere.RainOn&&layerMask?.Data!=true&&(layerMask?.Shows(LayerEffects)??true))DrawAtmosphereRain(frame,width,height);
  if(!firstFrameMarked){firstFrameMarked=true;InitProfile.Mark("first frame drawn");}
 }
 static double Depth(GpuBounds bounds,Point3D eye,Vector3D forward)=>
  (bounds.X-eye.X)*forward.X+(bounds.Y-eye.Y)*forward.Y+(bounds.Z-eye.Z)*forward.Z;
 static IEnumerable<Material> MaterialsOf(Model3D node)
 {
  if(node is Model3DGroup group){foreach(var child in group.Children)foreach(var inner in MaterialsOf(child))yield return inner;}
  else if(node is GeometryModel3D geometry&&geometry.Material is { } material)yield return material;
 }
 void UpdateViewmodel(Model3D? root)
 {
  var control=!ViewmodelWindingFix&&PovFeelModels.Mirrored(root);
  if(ReferenceEquals(root,currentViewmodel)&&!control)return;
  viewmodel.Clear();currentViewmodel=root;
  if(root is null)return;
  // Sampled viewmodel frames are cached Model3D objects, so their GPU meshes are cached too (LRU) instead of re-uploaded.
  if(control){foreach(var mesh in uncachedViewmodel){GL.DeleteVertexArray(mesh.VertexArray);GL.DeleteBuffer(mesh.VertexBuffer);GL.DeleteBuffer(mesh.IndexBuffer);}uncachedViewmodel.Clear();}
  if(!control&&viewmodelCache.TryGetValue(root,out var cached)){viewmodel.AddRange(cached);viewmodelOrder.Remove(root);viewmodelOrder.AddLast(root);return;}
  // A left-handed (mirrored) POV feel wrapper reverses every triangle's winding so the mirrored weapon keeps native back-face culling.
  var mirrored=PovFeelModels.Mirrored(root)&&ViewmodelWindingFix;
  void Add(Model3D node,List<Transform3D> outer)
  {
   var transforms=new List<Transform3D>{node.Transform};transforms.AddRange(outer);
   if(node is Model3DGroup group){foreach(var child in group.Children)Add(child,transforms);}
   else if(node is GeometryModel3D geometry)viewmodel.Add(Upload(geometry,transforms,mirrored));
  }
  BuildTogether(MaterialsOf(root));Add(root,[]);
  if(control){uncachedViewmodel.AddRange(viewmodel);currentViewmodel=null;return;}
  viewmodelCache[root]=[..viewmodel];viewmodelOrder.AddLast(root);
  while(viewmodelOrder.Count>ViewmodelCacheLimit){var old=viewmodelOrder.First!.Value;viewmodelOrder.RemoveFirst();foreach(var mesh in viewmodelCache[old]){GL.DeleteVertexArray(mesh.VertexArray);GL.DeleteBuffer(mesh.VertexBuffer);GL.DeleteBuffer(mesh.IndexBuffer);}viewmodelCache.Remove(old);}
 }
 // Checks only: false draws a mirrored wrapper without the winding fix and outside the mesh cache (the control of --verify-pov-feel).
 internal static bool ViewmodelWindingFix{get;set;}=true;readonly List<GpuMesh> uncachedViewmodel=[];
 const int ViewmodelCacheLimit=16;/* as PovRigAnimation.PoseCacheLimit: an older pose is a new model anyway, and each held one costs several MB twice */readonly Dictionary<Model3D,List<GpuMesh>> viewmodelCache=new(ReferenceEqualityComparer.Instance);readonly LinkedList<Model3D> viewmodelOrder=new();
 // Clears depth for the gun and draws it with its own near-field projection; false when there was nothing to draw (depth untouched).
 public bool DrawViewmodel(Model3D? root,double horizontalFov,int width,int height,CameraPose? pose=null)
 {
  if(program==0)throw new InvalidOperationException("GPU renderer has not loaded its source scene.");
  UpdateViewmodel(root);if(viewmodel.Count==0)return false;
  GL.Clear(ClearBufferMask.DepthBufferBit);GL.UseProgram(program);PhotographicPlateViewport(width,height);GL.Uniform1(DisplayModeLocation,(int)activeDisplayMode);SetDataPass();SetLayerGroup(LayerFirstPerson);ResetDrawState();
  GL.Uniform1(objectLightsLoc,0);// viewmodel vertices use camera-local coordinates
  var tanH=(float)Math.Tan(horizontalFov*Math.PI/360);var tanV=tanH*height/width;
  GL.Uniform3(eyeLoc,0f,0f,0f);GL.Uniform3(forwardLoc,1f,0f,0f);GL.Uniform3(rightLoc,0f,-1f,0f);GL.Uniform3(upLoc,0f,0f,1f);
  GL.Uniform1(tanHLoc,tanH);GL.Uniform1(tanVLoc,tanV);GL.Uniform1(nearLoc,.05f);GL.Uniform1(farLoc,1000f);GL.Uniform3(lightLoc,1f,0f,0f);if(LastAtmosphere.Active)ViewmodelAtmosphere();GL.Uniform3(sunTintLoc,1f,1f,1f);GL.Uniform3(skyTintLoc,1f,1f,1f);GL.Uniform1(mShadowsLoc,0);disableMraForFrame=!surfaceMraEnabled;GL.Uniform1(fogLoc,0);GL.Uniform1(iblLoc,0);GL.Uniform1(lightmapsLoc,0);hiForFrame=false;LastViewVolumeSh=null;
  if(activeDisplayMode==ViewportDisplayMode.Lit&&!realmLightingForFrame&&sceneComposition?.CustomLighting!=true&&pose is { } p&&volume is not null&&sourceLight is not null&&Environment.GetEnvironmentVariable("MVM_SOURCE_VOLUME_OFF")!="1"&&Environment.GetEnvironmentVariable("MVM_SOURCE_SUN_OFF")!="1")
  {
   var b=NativeStage.CameraBasis(p);var r=System.Windows.Media.Media3D.Vector3D.CrossProduct(b.Forward,b.Up);r.Normalize();LastViewVolumeSh=SampleVolume(p.X,p.Y,p.Z);
   UseVolume(LastViewVolumeSh,[(float)b.Forward.X,(float)b.Forward.Y,(float)b.Forward.Z,(float)-r.X,(float)-r.Y,(float)-r.Z,(float)b.Up.X,(float)b.Up.Y,(float)b.Up.Z]);
   if(sourceIbl is not null&&Environment.GetEnvironmentVariable("MVM_SOURCE_IBL_OFF")!="1")GL.Uniform1(iblLoc,1);
  }
  if(activeDisplayMode==ViewportDisplayMode.Lit&&sceneComposition is {CustomLighting:true} custom&&pose is { } customPose&&sourceLight is { } sourceSun)
  {
   var cb=NativeStage.CameraBasis(customPose);var cr=Vector3D.CrossProduct(cb.Forward,cb.Up);cr.Normalize();var sun=EnvironmentSunDirection(custom,sourceSun.SunDirectionNative);var tint=EnvironmentSunTint(custom);var shade=AtmosphereModel.CloudShadowAt(LastAtmosphere,customPose.X,customPose.Y,customPose.Z);tint=(tint.R*shade,tint.G*shade,tint.B*shade);GL.Uniform3(lightLoc,(float)Vector3D.DotProduct(sun,cb.Forward),(float)Vector3D.DotProduct(sun,-cr),(float)Vector3D.DotProduct(sun,cb.Up));GL.Uniform3(sunTintLoc,(float)(sourceSun.SunTint.R*tint.R*custom.SunIntensity),(float)(sourceSun.SunTint.G*tint.G*custom.SunIntensity),(float)(sourceSun.SunTint.B*tint.B*custom.SunIntensity));GL.Uniform3(skyTintLoc,(float)(sourceSun.SkyTint.R*custom.SkyIntensity),(float)(sourceSun.SkyTint.G*custom.SkyIntensity),(float)(sourceSun.SkyTint.B*custom.SkyIntensity));
  }
  var wasTranslucent=translucentPass;
  bool Blended(GpuMesh mesh)=>mesh.Material.Blend||sourceAlphaForFrame&&mesh.Material.SourceTranslucent;
  try
  {
   // The local camera looks along +X. Preserve native opaque submission order,
   // then composite glass behind-to-front without letting it occlude later parts.
   // A first-person holdout (render passes) clears colour and alpha under the opaque gun/arms; its glass holds nothing out.
   var erase=layerMask is {EraseFirstPerson:true};
   translucentPass=false;eraseDraw=erase;try{foreach(var mesh in viewmodel)if(!Blended(mesh))DrawMesh(mesh);}finally{eraseDraw=false;}
   translucentPass=true;if(!erase&&layerMask is not {Data:true})foreach(var mesh in viewmodel.Where(Blended).OrderByDescending(mesh=>mesh.Bounds.X))DrawMesh(mesh);
   if(erase){Blend(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);lastNativeAdditive=null;}
  }
  finally{translucentPass=wasTranslucent;GL.DepthMask(true);sDepth=-1;if(volume is not null){GL.Uniform1(volumeLitLoc,0);GL.UniformMatrix3(normalToWorldLoc,1,false,new float[]{1,0,0,0,1,0,0,0,1});}GL.Uniform1(iblLoc,0);}
  return true;
 }
 int resolveFramebuffer,resolveColor,resolveWidth,resolveHeight;
 bool disposed;int lastVfxTexCount,lastMuzzleTexCount;
 internal void ReleaseUploadedVfxCpuPixels()
 {
  if(nativeVfxTextures.Count==lastVfxTexCount&&nativeMuzzleTextures.Count==lastMuzzleTexCount)return;
  lastVfxTexCount=nativeVfxTextures.Count;lastMuzzleTexCount=nativeMuzzleTextures.Count;
  NativeVfx.ReleaseBundledCpuPixels();
 }
 static void DeleteMesh(GpuMesh mesh)
 {
  if(mesh.VertexArray!=0)GL.DeleteVertexArray(mesh.VertexArray);
  if(mesh.VertexBuffer!=0)GL.DeleteBuffer(mesh.VertexBuffer);
  if(mesh.IndexBuffer!=0)GL.DeleteBuffer(mesh.IndexBuffer);
 }
 // Full OpenGL and CPU-cache teardown; requires the owning GL context to be current.
 public void Dispose()
 {
  if(disposed)return;disposed=true;
  ReleaseTracer();
  ReleaseBindlessHandles();
  foreach(var variant in traceVariants.Values){if(variant.Program!=0)GL.DeleteProgram(variant.Program);if(variant.Shader!=0)GL.DeleteShader(variant.Shader);}
  traceVariants.Clear();traceChunkVariant=null;
  foreach(var p in new[]{prepProgram,hdrProgram,atrousProgram,resolveProgram,resolve16Program,traceStatisticsProgram})if(p!=0)GL.DeleteProgram(p);
  prepProgram=hdrProgram=atrousProgram=resolveProgram=resolve16Program=traceStatisticsProgram=0;
  if(traceStatisticsBuffer!=0){GL.DeleteBuffer(traceStatisticsBuffer);traceStatisticsBuffer=0;}
  foreach(var q in new[]{traceSampleQuery,tracePendingQuery,traceSpareQuery,shaftMapQuery})if(q!=0)GL.DeleteQuery(q);
  traceSampleQuery=tracePendingQuery=traceSpareQuery=shaftMapQuery=0;
  ReleaseExportTargets();
  ReleaseMotionBlur();
  ReleaseComposition();
  SetTracePreview(null,0,0);
  if(tracePreviewProgram!=0){GL.DeleteProgram(tracePreviewProgram);tracePreviewProgram=0;}
  if(tracePreviewVao!=0){GL.DeleteVertexArray(tracePreviewVao);tracePreviewVao=0;}
  if(tracePreviewTexture!=0){GL.DeleteTexture(tracePreviewTexture);tracePreviewTexture=0;}
  DisposePlayers();
  DisposeDroppedWeapons();
  DisposeAbilities();
  DisposeShotEffects();
  DisposeMapSurfaces();
  DisposeLookFx();
  ReleaseScreenTextures([]);screenStates.Clear();
  DeleteLookPrograms();lookCompiledFile=null;
  var textures=new HashSet<int>();
  void CollectTex(int id){if(id!=0)textures.Add(id);}
  foreach(var (mesh,_) in skyDome){CollectTex(mesh.Material.Texture);DeleteMesh(mesh);}
  skyDome.Clear();
  foreach(var item in items)DeleteMesh(item.Mesh);items.Clear();farVistaItems.Clear();world.Clear();worldLeafBuffers.Clear();
  foreach(var cell in shadowCells)DeleteMesh(cell);shadowCells.Clear();
  foreach(var m in bolt)DeleteMesh(m);bolt.Clear();
  foreach(var m in actorModels)DeleteMesh(m);actorModels.Clear();
  foreach(var run in actorRunModels){foreach(var m in run)DeleteMesh(m);run.Clear();}
  foreach(var list in viewmodelCache.Values)foreach(var m in list)DeleteMesh(m);viewmodelCache.Clear();viewmodelOrder.Clear();
  foreach(var m in uncachedViewmodel)DeleteMesh(m);uncachedViewmodel.Clear();viewmodel.Clear();currentViewmodel=null;
  foreach(var obj in objectGpu.Values)DeleteMesh(obj.Mesh);objectGpu.Clear();objectParts.Clear();
  foreach(var mom in momentGpu.Values)DeleteMesh(mom.Mesh);momentGpu.Clear();momentParts.Clear();
  foreach(var p in new[]{program,prepassProgram,shadowProgram,shadowFastProgram,atmSkyProgram,atmSsrProgram,atmRainProgram,atmSplashProgram,whiteSsrProgram,whiteSsrCompositeProgram,whiteSsrMapProgram,lookDepthProgram,lookTracedDepthProgram,screenProgram,campathProgram})if(p!=0)GL.DeleteProgram(p);
  program=prepassProgram=shadowProgram=shadowFastProgram=atmSkyProgram=atmSsrProgram=atmRainProgram=atmSplashProgram=whiteSsrProgram=whiteSsrCompositeProgram=whiteSsrMapProgram=lookDepthProgram=lookTracedDepthProgram=screenProgram=campathProgram=0;
  foreach(var vao in new[]{atmVao,lookVao,screenVao,campathVao})if(vao!=0)GL.DeleteVertexArray(vao);
  atmVao=lookVao=screenVao=campathVao=0;
  foreach(var buf in new[]{campathVbo,nightCells,nightLampIndex,paintSegBuffer,paintIndexBuffer,traceSmokeBuffer})if(buf!=0)GL.DeleteBuffer(buf);
  campathVbo=nightCells=nightLampIndex=paintSegBuffer=paintIndexBuffer=traceSmokeBuffer=0;
  foreach(var fbo in new[]{shadowFramebufferFull,shadowFramebufferHalf,staticShadowFramebuffer,nativeShadowFramebuffer,coverFramebuffer,ssrFramebuffer,whiteSsrFramebuffer,whiteMapFramebuffer,whiteBufFramebuffer,worldDepthFramebuffer,lookColorFbo,lookDepthFbo,smokeBackdropFbo})if(fbo!=0)GL.DeleteFramebuffer(fbo);
  shadowFramebuffer=shadowFramebufferFull=shadowFramebufferHalf=staticShadowFramebuffer=nativeShadowFramebuffer=coverFramebuffer=ssrFramebuffer=whiteSsrFramebuffer=whiteMapFramebuffer=whiteBufFramebuffer=worldDepthFramebuffer=lookColorFbo=lookDepthFbo=smokeBackdropFbo=0;
  foreach(var q in new[]{whiteTimer0,whiteTimer1})if(q!=0)GL.DeleteQuery(q);
  whiteTimer0=whiteTimer1=0;
  foreach(var t in new[]{whiteTexture,wallPanelNormalTexture,skyCubeTexture,lightmapAtlas,lightmapCoef,shadowTextureFull,shadowTextureHalf,staticShadowTexture,nativeShadowTexture,coverTexture,lampGridTexture,ssrColorTexture,whiteSsrColorTexture,whiteBufMap,whiteBufHit,whiteBufInfo,worldDepthTexture,lookColorTex,lookDepthTex,smokeInvLut,smokeBackdropTex,rainLensTexture,photographicPlateTexture,paintSegTexture,paintIndexTexture,paintImageTexture})CollectTex(t);
  foreach(var t in sourceNormalTextures.Values)CollectTex(t);
  foreach(var t in mraTextures.Values)CollectTex(t);
  foreach(var t in bitmapTextures.Values)CollectTex(t);
  foreach(var t in alphaBitmapTextures.Values)CollectTex(t);
  foreach(var t in hiTextures.Values)CollectTex(t);
  foreach(var t in nativeCosmeticTextures.Values)CollectTex(t);
  foreach(var t in fxTextures.Values)CollectTex(t);
  foreach(var m in materials.Values){CollectTex(m.Texture);CollectTex(m.NormalTexture);CollectTex(m.MraTexture);CollectTex(m.AlphaTexture);CollectTex(m.HiTexture);CollectTex(m.HiAlphaTexture);CollectTex(m.SourceMeleeMask);}
  if(traceEmissive is not null){foreach(var e in traceEmissive.Values)CollectTex(e.Mask);traceEmissive=null;}
  foreach(var t in textures)GL.DeleteTexture(t);
  whiteTexture=wallPanelNormalTexture=skyCubeTexture=lightmapAtlas=lightmapCoef=shadowTexture=shadowTextureFull=shadowTextureHalf=staticShadowTexture=nativeShadowTexture=coverTexture=lampGridTexture=ssrColorTexture=whiteSsrColorTexture=whiteBufMap=whiteBufHit=whiteBufInfo=worldDepthTexture=lookColorTex=lookDepthTex=smokeInvLut=smokeBackdropTex=rainLensTexture=photographicPlateTexture=paintSegTexture=paintIndexTexture=paintImageTexture=0;
  staticShadowValid=nativeStaticValid=false;
  materials.Clear();sourceNormalTextures.Clear();mraTextures.Clear();bitmapTextures.Clear();alphaBitmapTextures.Clear();hiTextures.Clear();nativeCosmeticTextures.Clear();fxTextures.Clear();objectMaterials.Clear();atmLocs.Clear();traceUniforms.Clear();photographicNativeMeshes.Clear();
  hiDecoded=null;lightmaps=null;mraSet=null;volume=null;sourceIbl=null;sourceFog=null;sourceLight=null;inputs=null;props=null;mapObjectAssets=null;sceneComposition=null;paintUploaded=null;
 }
 internal void ReleaseExportTargets()
 {
  ReleaseMotionBlurTargets();
  ReleaseRasterLensTargets();
  ReleaseCompositionTargets();
  if(resolveFramebuffer!=0){GL.DeleteFramebuffer(resolveFramebuffer);GL.DeleteRenderbuffer(resolveColor);resolveFramebuffer=resolveColor=resolveWidth=resolveHeight=0;}
 }
 // Deep export readbacks from the bound single-sample framebuffer, which holds the frame at ss× the output size. The frame is read in
 // row bands of about 32 MB and each ss×ss block is box-averaged (summed top-down, row by row) straight into the top-down RGBA output, so
 // a supersampled 4K frame never exists in memory at full size (and is never copied to flip it).
 public ushort[] ReadbackRgba16(int width,int height,int ss)
 {
  var output=new ushort[checked(width*height*4)];var n=ss*ss;
  ReadBands<ushort>(width,height,ss,PixelType.UnsignedShort,(band,rowAt,y)=>{for(var x=0;x<width;x++)for(var c=0;c<4;c++){var sum=0L;for(var yy=0;yy<ss;yy++){var r=rowAt(yy);for(var xx=0;xx<ss;xx++)sum+=band[r+(x*ss+xx)*4+c];}output[(y*width+x)*4+c]=(ushort)((sum+n/2)/n);}});
  return output;
 }
 public float[] ReadbackRgbaFloat(int width,int height,int ss)
 {
  var output=new float[checked(width*height*4)];var n=ss*ss;
  ReadBands<float>(width,height,ss,PixelType.Float,(band,rowAt,y)=>{for(var x=0;x<width;x++)for(var c=0;c<4;c++){var sum=0d;for(var yy=0;yy<ss;yy++){var r=rowAt(yy);for(var xx=0;xx<ss;xx++)sum+=band[r+(x*ss+xx)*4+c];}output[(y*width+x)*4+c]=(float)(sum/n);}});
  return output;
 }
 // Output rows [y0,y0+k) are framebuffer rows [(height−y0−k)·ss,(height−y0)·ss) (bottom-up); reduce(band,rowAt,y) gets, for output row y,
 // the band offset of its yy-th supersampled row counted from the top.
 static void ReadBands<T>(int width,int height,int ss,PixelType type,Action<T[],Func<int,int>,int> reduce) where T:unmanaged
 {
  if(ss<1)throw new ArgumentOutOfRangeException(nameof(ss));var bigW=checked(width*ss);var rowValues=checked(bigW*4);var rowsPerBand=Math.Clamp((32<<20)/(rowValues*System.Runtime.CompilerServices.Unsafe.SizeOf<T>()*ss),1,height);
  var band=new T[checked(rowsPerBand*ss*rowValues)];
  for(var y0=0;y0<height;y0+=rowsPerBand)
  {
   var k=Math.Min(rowsPerBand,height-y0);GL.ReadPixels(0,(height-y0-k)*ss,bigW,k*ss,GlPixelFormat.Rgba,type,band);var top=y0;
   Parallel.For(0,k,j=>{var y=top+j;reduce(band,yy=>((top+k-y)*ss-1-yy)*rowValues,y);});
  }
 }
 // The flat background (191,203,208) as linear Rec.709, shared by scene-linear raster clears and the path tracer.
 static float WhiteWorldBackground(float original,double amount)=>amount<=0?original:original+(1-original)*(float)amount;
 internal static readonly float[] BackgroundLinear=[.. new[]{191f/255,203f/255,208f/255}.Select(c=>(float)(c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4)))];
 int hdrOutputLoc=-1;bool hdrOutput;
 // Scene-linear output for one export draw (RGBA16F target). Always restored to false by the caller.
 internal bool HdrOutput{get=>hdrOutput;set{if(hdrOutput==value)return;hdrOutput=value;if(hdrOutputLoc<0)return;GL.GetInteger(GetPName.CurrentProgram,out var old);GL.UseProgram(program);GL.Uniform1(hdrOutputLoc,value?1:0);GL.UseProgram(old);}}
 public byte[] ReadbackBgra(int width,int height)
 {
  GL.GetInteger(GetPName.FramebufferBinding,out var bound);GL.GetInteger(GetPName.SampleBuffers,out var multisampled);var resolved=multisampled>0;
  if(resolved)
  {
   if(resolveFramebuffer==0||resolveWidth!=width||resolveHeight!=height)
   {
    if(resolveFramebuffer!=0){GL.DeleteFramebuffer(resolveFramebuffer);GL.DeleteRenderbuffer(resolveColor);}
    resolveColor=GL.GenRenderbuffer();GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,resolveColor);GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.Rgba8,width,height);
    resolveFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,resolveFramebuffer);GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,RenderbufferTarget.Renderbuffer,resolveColor);
    resolveWidth=width;resolveHeight=height;
   }
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,bound);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,resolveFramebuffer);
   GL.BlitFramebuffer(0,0,width,height,0,0,width,height,ClearBufferMask.ColorBufferBit,BlitFramebufferFilter.Nearest);
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,resolveFramebuffer);GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
  }
  var bottomUp=new byte[checked(width*height*4)];GL.ReadPixels(0,0,width,height,GlPixelFormat.Bgra,PixelType.UnsignedByte,bottomUp);
  if(resolved)GL.BindFramebuffer(FramebufferTarget.Framebuffer,bound);
  var topDown=new byte[bottomUp.Length];var row=width*4;
  for(var y=0;y<height;y++)System.Buffer.BlockCopy(bottomUp,y*row,topDown,(height-y-1)*row,row);
  return topDown;
 }
 // Last-set GL state for DrawMesh; ResetDrawState() whenever another pass or program may have changed it.
 int sFlip=-1,sMra=-1,sMraTex=-1,sMapped=-1,sCull=-1,sNormalTex=-1,sCutout=-1,sTex=-1,sEmissive=-1;float sClip=float.NaN;(float,float,float,float) sColor=(float.NaN,0,0,0);
 void ResetDrawState(){lastSourceMeleeMask=lastSourceMeleeSurface=lastNativeUniformEmission=lastNativeParticle=lastNativeSubUv=lastNativeAdditive=lastNativeVertexColor=null;lastNativeGlow=-1;lastFxMode=null;sDepth=-1;sFlip=sMra=sMraTex=sMapped=sCull=sNormalTex=sCutout=sTex=sEmissive=-1;sClip=float.NaN;sColor=(float.NaN,0,0,0);}
 bool prepassDepthOnly,translucentPass,playersOverWorld;int sDepth=-1;
 public long LastTrianglesDrawn {get;private set;}
 void DrawMesh(GpuMesh mesh,int weight=1)
 {
  if(activeDisplayMode is ViewportDisplayMode.Solid or ViewportDisplayMode.Wireframe)
  {
   LastTrianglesDrawn+=mesh.Indices/3;GL.DepthMask(true);sDepth=1;var cheapCull=mesh.DoubleSided?0:1;if(cheapCull!=sCull){if(cheapCull==0)GL.Disable(EnableCap.CullFace);else{GL.Enable(EnableCap.CullFace);GL.CullFace(TriangleFace.Back);}sCull=cheapCull;}GL.BindVertexArray(mesh.VertexArray);GL.DrawElements(PrimitiveType.Triangles,mesh.Indices,DrawElementsType.UnsignedInt,0);return;
  }
  // Render-pass data draws hold solid surfaces only: native particles and sprites stay out, opaque native-emission surfaces
  // (Iso's patterned arena walls and floor share the particle transport) are solid and stay in.
  if(layerMask is {Data:true}&&mesh.Material.NativeParticle&&(mesh.Material.Blend||!mesh.Material.OpaqueAlpha))return;
  PhotographicPlateForMesh(mesh);
  SetNativeEmission(mesh.Material);
  LastTrianglesDrawn+=mesh.Indices/3;
  var write=translucentPass||prepassDepthOnly&&PrepassEligible(mesh,sourceAlphaForFrame)?0:1;if(write!=sDepth){GL.DepthMask(write==1);sDepth=write;}
  var flip=mesh.Material.FlipV?1:0;if(flip!=sFlip){GL.Uniform1(flipVLoc,flip);sFlip=flip;}
  var mraOn=mesh.Material.MraTexture!=0&&!disableMraForFrame;if((mraOn?1:0)!=sMra){GL.Uniform1(mraLoc,mraOn?1:0);sMra=mraOn?1:0;}if(mraOn){LastMraModelsDrawn+=weight;if(mesh.Material.MraTexture!=sMraTex){GL.ActiveTexture(TextureUnit.Texture3);GL.BindTexture(TextureTarget.Texture2D,mesh.Material.MraTexture);GL.ActiveTexture(TextureUnit.Texture0);sMraTex=mesh.Material.MraTexture;}}
  var source=mesh.Material.SourceNormal;
  var mapped=mesh.Material.NormalMapped&&!disableNormalMapForFrame&&!(source is not null&&disableSourceNormalsForFrame);
  if((mapped?1:0)!=sMapped){GL.Uniform1(normalMappedLoc,mapped?1:0);sMapped=mapped?1:0;}if(mapped)LastNormalMappedModelsDrawn+=weight;
  if(mapped&&source is not null){LastSourceNormalModelsDrawn+=weight;lastSourceNormalDraws[source]=lastSourceNormalDraws.GetValueOrDefault(source)+weight;}
  var cull=mesh.DoubleSided?0:1;if(cull!=sCull){if(cull==0)GL.Disable(EnableCap.CullFace);else{GL.Enable(EnableCap.CullFace);GL.CullFace(TriangleFace.Back);}sCull=cull;}
  var normalTex=mapped?mesh.Material.NormalTexture:0;if(normalTex!=sNormalTex){GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,normalTex);sNormalTex=normalTex;}
  var useAlpha=sourceAlphaForFrame&&mesh.Material.AlphaTexture!=0;var mask=MaskClipFor(mesh.Material,useAlpha);var cutout=useAlpha&&!mesh.Material.SourceTranslucent||mask>0;var clip=mask>0?mask:mesh.Material.Clip;if((cutout?1:0)!=sCutout){GL.Uniform1(cutoutLoc,cutout?1:0);sCutout=cutout?1:0;}if(clip!=sClip){GL.Uniform1(clipLoc,clip);sClip=clip;}if(useAlpha){if(cutout)LastSourceCutoutDrawn+=weight;else LastSourceTranslucentDrawn+=weight;}
  var tex=useAlpha?(hiForFrame&&mesh.Material.HiAlphaTexture!=0?mesh.Material.HiAlphaTexture:mesh.Material.AlphaTexture):(hiForFrame&&mesh.Material.HiTexture!=0?mesh.Material.HiTexture:mesh.Material.Texture);GL.ActiveTexture(TextureUnit.Texture0);if(tex!=sTex){GL.BindTexture(TextureTarget.Texture2D,tex);sTex=tex;}
  var color=(mesh.Material.R,mesh.Material.G,mesh.Material.B,mesh.Material.A);if(color!=sColor){GL.Uniform4(colorLoc,color.Item1,color.Item2,color.Item3,color.Item4);sColor=color;}var emissive=mesh.Material.Emissive?1:0;if(emissive!=sEmissive){GL.Uniform1(emissiveLoc,(float)emissive);sEmissive=emissive;}if(eraseDraw){GL.BlendFunc(BlendingFactor.Zero,BlendingFactor.Zero);lastNativeAdditive=null;}GL.BindVertexArray(mesh.VertexArray);GL.DrawElements(PrimitiveType.Triangles,mesh.Indices,DrawElementsType.UnsignedInt,0);
 }
}
