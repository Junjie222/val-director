using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;

namespace ValorantMvm;

// Atmosphere (atmosphere pass) on the GPU: one GLSL source shared by the raster world shader, the raster sky and rain passes and the
// path tracer, so raster and traced frames agree. All of it is authored (no native source) except two measured translations named in
// AtmosphereModel (the wet-film ratios from Corrode's dry/wet stone set and Pearl's puddle water colour).
// Sky: display-referred (like the viewport's flat background it replaces): a day gradient whose horizon is that background colour, a dusk
// glow toward a low sun, a night gradient with stars and a moon disc at the custom light, and a 2D cloud layer at a world height. The
// clouds drift with absolute time; the same density projected along the light gives the moving cloud shadows on the world.
// Weather: wet film and puddles on world surfaces open to the sky (a top-down height map of the static world decides cover), rain
// ripples, rain streaks and splashes on a camera-centred lattice whose particles depend only on their cell and absolute time.
sealed partial class GpuWorldRenderer
{
 internal const string AtmosphereGlsl="""
uniform vec4 uAtmCloud,uAtmMotion,uAtmSky,uAtmFlash,uAtmWet,uAtmFall,uAtmView;uniform vec3 uAtmLight,uAtmLightColor;
uniform sampler2D uAtmCover;uniform vec4 uAtmCoverRect;uniform vec2 uAtmCoverZ;uniform int uAtmCoverOn;
uniform sampler3D uAtmLamps;uniform vec3 uAtmLampMin,uAtmLampSize;uniform int uAtmLampsOn;uniform int uAtmWetOn;
uniform int uAtmPovWetOn;uniform vec3 uAtmPovEye;
float atmHash(vec2 p){vec3 q=fract(vec3(p.xyx)*0.1031);q+=dot(q,q.yzx+33.33);return fract((q.x+q.y)*q.z);}
float atmHash3(vec3 p){p=fract(p*0.1031);p+=dot(p,p.zyx+31.32);return fract((p.x+p.y)*p.z);}
float atmNoise(vec2 p){vec2 i=floor(p),f=fract(p);f=f*f*(3.0-2.0*f);return mix(mix(atmHash(i),atmHash(i+vec2(1.0,0.0)),f.x),mix(atmHash(i+vec2(0.0,1.0)),atmHash(i+vec2(1.0,1.0)),f.x),f.y);}
float atmFbm(vec2 p){float s=0.0,a=0.5;for(int i=0;i<5;i++){s+=a*atmNoise(p);p=mat2(1.6,1.2,-1.2,1.6)*p+vec2(19.1,7.3);a*=0.5;}return s*1.0322581;}
// Cloud cover 0..1 on the layer at a world position (cm). The pattern scales with the layer height and drifts with the wind.
float atmCloudDensity(vec2 xy){
 if(uAtmCloud.x<=0.0)return 0.0;vec2 q=(xy-uAtmMotion.xy)/(uAtmCloud.y*1.0);
 float n=atmFbm(q)*0.72+atmFbm(q*3.3+vec2(4.7,1.3))*0.28;float threshold=mix(0.74,0.32,uAtmCloud.x);float width=mix(0.012,0.17,uAtmCloud.z);
 return smoothstep(threshold-width,threshold+width,n);}
float atmCloudShadow(vec3 p){
 if(uAtmCloud.x<=0.0||uAtmCloud.w<=0.0)return 1.0;float lz=max(uAtmLight.z,0.06);vec2 xy=p.xy+uAtmLight.xy*(max(uAtmCloud.y-p.z,0.0)/lz);
 return 1.0-uAtmCloud.w*atmCloudDensity(xy)*smoothstep(-0.02,0.08,uAtmLight.z);}
const vec3 ATM_DAY_HORIZON=vec3(0.5209,0.5972,0.6308);const vec3 ATM_DAY_ZENITH=vec3(0.30,0.43,0.62);
vec3 atmPlainSky(vec3 d){return mix(ATM_DAY_HORIZON,ATM_DAY_ZENITH,pow(clamp(d.z,0.0,1.0),0.55));}
// Display-linear sky without clouds, stars or moon: day gradient, dusk glow toward a low light, twilight below the horizon, night.
vec3 atmSkyBase(vec3 d){
 float up=clamp(d.z,0.0,1.0);vec3 day=atmPlainSky(d);float e=uAtmLight.z;float n=uAtmSky.y;
 float low=(1.0-smoothstep(0.0,0.32,e))*(1.0-n);vec2 hd=normalize(d.xy+vec2(1e-5,0.0)),hl=normalize(uAtmLight.xy+vec2(1e-5,0.0));float toward=max(dot(hd,hl),0.0);
 vec3 glow=uAtmLightColor/max(max(uAtmLightColor.r,max(uAtmLightColor.g,uAtmLightColor.b)),1e-3);
 vec3 duskHorizon=mix(vec3(0.40,0.36,0.44),vec3(1.05,0.62,0.36)*glow,toward*toward);vec3 dusk=mix(duskHorizon,vec3(0.11,0.16,0.31),pow(up,0.42));
 vec3 sky=mix(day,dusk,low);sky*=mix(1.0,0.22,smoothstep(0.0,-0.16,e)*(1.0-n));
 vec3 night=mix(vec3(0.0085,0.012,0.024),vec3(0.0016,0.0028,0.0075),pow(up,0.5));
 return mix(sky,night,n);}
vec3 atmStars(vec3 d){
 if(uAtmSky.z<=0.0||uAtmSky.y<=0.0||d.z<=0.0)return vec3(0.0);
 vec3 c=d*240.0;vec3 cell=floor(c);float h=atmHash3(cell);if(h<0.982)return vec3(0.0);
 vec3 j=vec3(atmHash3(cell+7.1),atmHash3(cell+3.3),atmHash3(cell+5.9));vec3 sd=normalize(cell+0.2+0.6*j);
 float ang=length(d-sd);float mag=(h-0.982)/0.018;float radius=max(0.00035+0.0006*mag,uAtmView.x*0.7);
 float tw=0.78+0.22*sin(uAtmMotion.w*(1.7+4.0*j.x)+j.y*40.0);float energy=(0.25+2.6*mag*mag*mag)*(0.00035*0.00035)/(radius*radius);
 return mix(vec3(1.0,0.86,0.72),vec3(0.80,0.88,1.0),j.z)*energy*max(1.0-ang/radius,0.0)*tw*uAtmSky.z*uAtmSky.y*smoothstep(0.0,0.18,d.z);}
vec3 atmMoon(vec3 d){
 float vis=smoothstep(0.35,0.85,uAtmSky.y)*smoothstep(-0.03,0.03,uAtmLight.z);if(vis<=0.0)return vec3(0.0);
 float c=dot(d,uAtmLight);float rad=acos(clamp(uAtmSky.w,-1.0,1.0));float ang=acos(clamp(c,-1.0,1.0));float edge=max(rad*0.05,uAtmView.x);
 float disc=1.0-smoothstep(rad-edge,rad+edge,ang);vec3 col=vec3(0.0);
 if(disc>0.0){vec3 t=normalize(cross(uAtmLight,abs(uAtmLight.z)<0.99?vec3(0.0,0.0,1.0):vec3(1.0,0.0,0.0)));vec3 b=cross(uAtmLight,t);vec2 uv=vec2(dot(d,t),dot(d,b))/max(sin(rad),1e-4);
  float rr=clamp(dot(uv,uv),0.0,1.0);float limb=0.6+0.4*sqrt(1.0-rr);float maria=0.74+0.26*smoothstep(0.35,0.65,atmFbm(uv*2.3+vec2(3.1,8.2)));col=vec3(1.0,0.97,0.90)*1.05*limb*maria*disc;}
 float glow=pow(max(c,0.0),2400.0)*0.22+pow(max(c,0.0),420.0)*0.02;return (col+vec3(0.55,0.62,0.80)*glow)*vis;}
vec3 atmFlashSky(vec3 d){if(uAtmFlash.w<=0.0)return vec3(0.0);float f=exp2(-5.0*(1.0-dot(d,uAtmFlash.xyz)));return vec3(0.74,0.82,1.0)*uAtmFlash.w*(0.12+0.50*f);}
// The cloud layer seen along a ray (premultiplied colour, coverage). Lit from above by the light through the thickness toward it.
vec4 atmCloudLayer(vec3 o,vec3 d){
 if(uAtmCloud.x<=0.0||d.z<=0.004)return vec4(0.0);float t=(uAtmCloud.y-o.z)/d.z;if(t<=0.0)return vec4(0.0);
 vec2 xy=o.xy+d.xy*t;float c=atmCloudDensity(xy);if(c<=0.002)return vec4(0.0);
 vec2 tw=uAtmLight.xy/max(length(uAtmLight.xy),1e-4);float thick=uAtmCloud.y*0.25;
 float ahead=atmCloudDensity(xy+tw*thick)*0.6+atmCloudDensity(xy+tw*thick*2.4)*0.4;float above=smoothstep(-0.06,0.10,uAtmLight.z);
 // Keep fine structure in the shading, so softness still controls the broad cloud outline and its ground shadow.
 vec2 detailUv=(xy-uAtmMotion.xy)/uAtmCloud.y;
 float detail=atmFbm(detailUv*8.0+vec2(12.7,5.4))*0.65+atmNoise(detailUv*35.0+vec2(3.1,19.8))*0.35;
 float body=c+(detail-0.5)*0.20*c*(1.0-c)*4.0;
 float optical=max(0.0,c*0.35+ahead*0.65+(detail-0.5)*0.16*c);
 float lit=exp(-optical*1.1)*above;float silver=pow(max(dot(d,uAtmLight),0.0),12.0)*(1.0-c)*0.10*above;
 vec3 ambient=atmSkyBase(vec3(0.0,0.0,1.0))*0.55+atmSkyBase(normalize(vec3(d.xy,0.05)))*0.45;
 // A restrained direct-light budget leaves room for tonal detail before the display sky's highlight shoulder.
 vec3 col=ambient*(0.72+0.12*(1.0-body))+uAtmLightColor*(lit*(0.36+0.06*(1.0-body))+silver);
 col*=mix(1.0,0.40,uAtmMotion.z);col+=vec3(0.74,0.82,1.0)*uAtmFlash.w*(0.25+0.75*c)*0.7;
 float a=clamp(c*mix(0.82,1.0,uAtmMotion.z),0.0,1.0)*(1.0-smoothstep(uAtmCloud.y*25.0,uAtmCloud.y*170.0,t)*(1.0-0.75*uAtmMotion.z));return vec4(col*a,a);}
vec3 atmSoftClip(vec3 c){return mix(c,0.82+0.18*tanh((c-0.82)/0.18),step(vec3(0.82),c));}
vec3 atmSky(vec3 o,vec3 d){vec3 far=atmSkyBase(d)+atmFlashSky(d)+atmStars(d)+atmMoon(d);vec4 cl=atmCloudLayer(o,d);return atmSoftClip(far*(1.0-cl.a)+cl.rgb);}
// Reflections and sky light under the authored sky: the map's SkyLight cubemap sample `cube` scaled per channel by how the authored sky
// differs from the plain day sky in that direction (grey rain clouds, a dusk glow, the night). A clear day leaves it exactly the map's.
vec3 atmSkyReflect(vec3 o,vec3 d,vec3 cube){if(uAtmSky.x<=0.0)return cube;vec3 dd=normalize(vec3(d.xy,max(d.z,0.03)));return cube*atmSky(o,dd)/max(atmPlainSky(dd),vec3(1e-3));}
// Top-down cover: the highest static surface above a point (world z) from the cover height map; -1e9 outside it.
float atmCoverHeight(vec2 xy){vec2 uv=(xy-uAtmCoverRect.xy)/uAtmCoverRect.zw;if(uv.x<=0.0||uv.y<=0.0||uv.x>=1.0||uv.y>=1.0)return -1e9;return uAtmCoverZ.x+(0.5-textureLod(uAtmCover,uv,0.0).r)*2.0*uAtmCoverZ.y;}
// 1 where rain reaches a surface, 0 under a roof, soft for a short way under an edge (five taps, offset along the surface normal).
float atmOpenSky(vec3 p,vec3 n){
 if(uAtmCoverOn==0)return 1.0;vec2 b=p.xy+n.xy*30.0;float open=0.0;
 // Unknown shelter beyond the local cover map stays dry; an absent roof sample is not evidence of open sky.
 for(int i=0;i<5;i++){vec2 o=i==0?vec2(0.0):i==1?vec2(45.0,0.0):i==2?vec2(-45.0,0.0):i==3?vec2(0.0,45.0):vec2(0.0,-45.0);vec2 uv=(b+o-uAtmCoverRect.xy)/uAtmCoverRect.zw;if(any(lessThanEqual(uv,vec2(0.0)))||any(greaterThanEqual(uv,vec2(1.0))))continue;open+=1.0-smoothstep(p.z+25.0,p.z+80.0,atmCoverHeight(b+o));}
 return open*0.2;}
// Expanding rain-drop rings (water surface slope). Cells hold at most one drop at a time; light rain leaves most cells calm.
vec2 atmRipples(vec2 xy){
 vec2 s=vec2(0.0);
 for(int layer=0;layer<3;layer++){
  float cell=26.0+8.0*float(layer);vec2 q=xy/cell+vec2(0.37,0.61)*float(layer);vec2 c=floor(q);vec2 f=q-c;float h=atmHash(c+17.0*float(layer));
  if(h>0.25+0.75*uAtmWet.w)continue;vec2 centre=vec2(0.3)+0.4*vec2(atmHash(c+3.1),atmHash(c+8.7));float period=0.55+0.5*atmHash(c+5.3);float age=fract(uAtmMotion.w/period+h*7.0);
  vec2 v=f-centre;float r=length(v);float x=(r-age*0.30)*42.0;float w=clamp(1.0-abs(x)/6.2832,0.0,1.0);float amp=(1.0-age)*(1.0-age)*w*w;
  s+=v/max(r,1e-4)*cos(x)*amp*0.20;}
 return s*uAtmWet.z;}
float atmPuddleNoise(vec2 xy){return atmFbm(xy*(1.0/150.0)+vec2(41.0,13.0))*0.62+atmNoise(xy*(1.0/900.0)+vec2(5.0,9.0))*0.23+atmFbm(xy*(1.0/55.0)+vec2(7.0,3.0))*0.15;}
// Wet film and puddles on a world surface (p, geometric normal ng). Changes base colour, roughness and shading normal in place and
// returns (wet, puddle). Off when the weather is off; the dry path is untouched. The film is the measured Corrode dry/wet ratio
// (AtmosphereModel.WetAlbedo, WetRoughness) plus an authored porosity term (rough, non-metal surfaces soak up water and darken more,
// after Lagarde's wet-surface model).
// How well a surface holds water, from its slope (rise over run): 1 on level ground, 0 from about 17 degrees.
float atmLevel(vec3 ng){return 1.0-smoothstep(0.14,0.30,length(ng.xy)/max(ng.z,0.001));}
// Standing water: where the pooling field passes the fill line (lower as Puddles rises), on level ground under open sky.
float atmFillLine(){return mix(0.72,0.50,uAtmWet.y);}
float atmPool(float field,float level,float sky){float line=atmFillLine();return smoothstep(line,line+0.035,field)*level*smoothstep(0.35,0.75,sky);}
// The colour a water film leaves on a material: dielectrics take a cool tint, and the rougher they are the darker they soak.
vec3 atmFilmTint(float film,float metal,float rough,float soaked){float dielectric=1.0-metal;float absorb=clamp((rough-0.35)/0.5,0.0,1.0)*dielectric;
 return mix(vec3(1.0),vec3(0.865,0.910,0.963),film*dielectric)*mix(1.0,soaked,film*absorb);}
// Rain on a world surface. Returns (film, pool): a film wherever rain reaches, a soaked rim and standing water where it pools.
vec2 atmWetSurface(vec3 p,vec3 ng,float metal,inout vec3 base,inout float rough,inout vec3 n){
 if(uAtmWet.x<=0.0&&uAtmWet.y<=0.0)return vec2(0.0);float sky=atmOpenSky(p,ng);if(sky<=0.002)return vec2(0.0);
 float level=atmLevel(ng);float pool=0.0,rim=0.0;
 if(uAtmWet.y>0.0&&level>0.0){float field=atmPuddleNoise(p.xy);float line=atmFillLine();rim=smoothstep(line-0.10,line,field)*level*sky;pool=atmPool(field,level,sky);}
 float film=max(uAtmWet.x*sky*mix(0.6,1.0,clamp(ng.z,0.0,1.0)),rim*0.85);
 base*=atmFilmTint(film,metal,rough,0.62);rough=mix(rough,rough*0.565,film);
 base=mix(base,mix(base*0.55,vec3(0.0153,0.0221,0.0290),0.55),pool);rough=mix(rough,0.04,pool);
 vec2 ripple=atmRipples(p.xy)*(pool+0.2*film*level);n=normalize(mix(n,normalize(vec3(-ripple,1.0)),pool));if(pool<1.0&&film>0.0&&level>0.0)n=normalize(n+vec3(-ripple*0.2*film,0.0));
 return vec2(film,pool);}
// A thin water coat on first-person materials. Shelter is sampled at the world-space camera; the weapon's local positions must
// never be looked up in the world's cover map. Standing puddles and ground ripples do not belong on the weapon or arms.
float atmPovWetSurface(float metal,inout vec3 base,inout float rough){
 if(uAtmPovWetOn==0||uAtmWet.x<=0.0)return 0.0;float film=uAtmWet.x*atmOpenSky(uAtmPovEye,vec3(0.0,0.0,1.0));if(film<=0.002)return 0.0;
 base*=atmFilmTint(film,metal,rough,0.72);rough=mix(rough,max(0.07,min(rough*0.565,0.18)),film);return film;}
// A seeded water drop has a 1.3--4.9 mm diameter. The footprint may widen to cover a subpixel, but its integrated coverage is
// conserved: distant drops stay delicate instead of turning into equally bright, equally thick screen-space lines.
vec2 atmRainProfile(float size){return vec2(0.35+0.80*size,0.50+0.42*size);}
float atmRainRadius(float size){return 0.065+0.18*size*size;}
float atmRainWidth(float size,float distance,float pixel){return max(atmRainRadius(size),distance*pixel*0.65);}
// A compact rounded head leads a tapering exposure trail. The two soft edge highlights leave the centre translucent instead of
// filling the entire billboard with one flat white stripe. Positive y follows the falling velocity in both renderer paths.
float atmRainShape(vec2 uv){
 float taper=mix(0.24,1.0,smoothstep(-1.0,0.50,uv.y));float x=abs(uv.x)/taper;
 float body=max(0.0,1.0-x*x);float trail=smoothstep(-1.0,-0.55,uv.y)*(1.0-smoothstep(0.45,1.0,uv.y));
 float head=max(0.0,1.0-uv.x*uv.x-pow((uv.y-0.45)*2.4,2.0));
 float rim=exp(-pow((x-0.66)*4.2,2.0))*body;
 return clamp((body*0.24+rim*0.42)*trail+head*0.58,0.0,1.0);}
// Display-linear water scattering shared by Lit and Cinematic. Backlighting, a rounded droplet's broad specular response and the
// map's existing local-light grid give water depth and glints. No accumulated random state and no new light/shadow pass are needed.
float atmRainPhase(vec3 towardEye,vec3 towardLight){return 0.20+1.65*pow(max(dot(-towardEye,towardLight),0.0),8.0)+0.35*pow(max(dot(towardEye,towardLight),0.0),4.0);}
vec3 atmRainRadiance(vec3 p,vec3 towardEye){
 vec3 sky=atmSkyBase(normalize(vec3(towardEye.xy,0.35+abs(towardEye.z))));
 vec3 colour=sky*0.55+uAtmLightColor*atmRainPhase(towardEye,uAtmLight);
 if(uAtmLampsOn!=0){vec3 uvw=(p-uAtmLampMin)/uAtmLampSize;if(all(greaterThanEqual(uvw,vec3(0.0)))&&all(lessThanEqual(uvw,vec3(1.0))))colour+=min(textureLod(uAtmLamps,uvw,0.0).rgb,vec3(0.6))*0.65;}
 colour+=vec3(0.74,0.82,1.0)*uAtmFlash.w*(0.18+0.82*pow(max(dot(-towardEye,uAtmFlash.xyz),0.0),4.0));
 return min(colour,vec3(3.0))*(0.65+0.35*uAtmWet.w);}
// Night: the share of the bake's remaining light that the map lamps explain (an unshadowed lamp irradiance grid, bounded by the bake).
vec3 atmLampShare(vec3 p,vec3 rest){
 if(uAtmLampsOn==0)return vec3(0.0);vec3 uvw=(p-uAtmLampMin)/uAtmLampSize;if(any(lessThan(uvw,vec3(0.0)))||any(greaterThan(uvw,vec3(1.0))))return vec3(0.0);
 const vec3 Y=vec3(0.2126,0.7152,0.0722);float rl=dot(rest,Y);if(rl<=1e-6)return vec3(0.0);float ll=dot(textureLod(uAtmLamps,uvw,0.0).rgb,Y);return rest*(min(rl,ll)/rl);}
""";
 // The existing authored lights also catch falling water. This is a bounded per-drop light evaluation, sharing the exact point,
 // spot cone and range attenuation of the surface lights; it adds no volumetric pass or scene-depth copies during movement.
 const string RainObjectLightGlsl="""
 vec3 atmRainObjectRadiance(vec3 p,vec3 towardEye){vec3 colour=vec3(0.0);
  for(int i=0;i<uObjectLights;i++){vec3 L,energy;float distance;vec2 sampleAt=uObjB[i].w>1.5?vec2(0.5):vec2(-1.0);objectSample(i,p,sampleAt,L,distance,energy);colour+=energy*atmRainPhase(towardEye,L)*0.02;}
  return min(colour,vec3(2.0));}
 """;
 // ---------------------------------------------------------------- per-program uniforms
 readonly Dictionary<(int,string),int> atmLocs=[];
 int AtmLoc(int p,string n){if(atmLocs.TryGetValue((p,n),out var l))return l;return atmLocs[(p,n)]=GL.GetUniformLocation(p,n);}
 internal AtmosphereFrame LastAtmosphere {get;private set;}=AtmosphereFrame.Off;
  CameraPose? atmosphereCamera;
  internal bool AtmosphereInteractionActive {get;private set;}
  internal IDisposable UseAtmosphereInteraction(bool active)=>new AtmosphereInteractionScope(this,active);
  sealed class AtmosphereInteractionScope:IDisposable
  {
   GpuWorldRenderer? renderer;readonly bool previous;
   internal AtmosphereInteractionScope(GpuWorldRenderer owner,bool active){renderer=owner;previous=owner.AtmosphereInteractionActive;owner.AtmosphereInteractionActive=active;}
   public void Dispose(){if(renderer is not { } owner)return;renderer=null;owner.AtmosphereInteractionActive=previous;}
  }
 // Sets the shared uniforms on `p` (must be current) and binds the cover map (unit 15) and lamp grid (unit 16).
 void SetAtmosphereUniforms(int p,AtmosphereFrame a,double pixelAngle,bool wetSurfaces)
 {
  void V4(string n,float x,float y,float z,float w){var l=AtmLoc(p,n);if(l>=0)GL.Uniform4(l,x,y,z,w);}void V3(string n,double x,double y,double z){var l=AtmLoc(p,n);if(l>=0)GL.Uniform3(l,(float)x,(float)y,(float)z);}void I(string n,int v){var l=AtmLoc(p,n);if(l>=0)GL.Uniform1(l,v);}
  V4("uAtmCloud",a.Coverage,a.CloudBaseCm,a.Softness,a.CloudShadow);V4("uAtmMotion",a.CloudOffsetX,a.CloudOffsetY,a.RainDark,a.TimeS);V4("uAtmSky",a.Sky?1:0,a.Night,a.Stars,a.MoonCos);
  V3("uAtmLight",a.LightToward.X,a.LightToward.Y,a.LightToward.Z);V3("uAtmLightColor",a.LightColour.R,a.LightColour.G,a.LightColour.B);V4("uAtmFlash",(float)a.FlashToward.X,(float)a.FlashToward.Y,(float)a.FlashToward.Z,a.Flash);
  V4("uAtmWet",a.Wetness,a.Puddles,a.Ripples,a.Rain);V4("uAtmFall",a.RainFallX,a.RainFallY,a.RainFallZ,a.Splashes);V4("uAtmView",(float)pixelAngle,0,0,0);
  var cover=a.Wet||a.RainOn?coverTexture:0;GL.ActiveTexture(TextureUnit.Texture15);GL.BindTexture(TextureTarget.Texture2D,cover);GL.ActiveTexture(TextureUnit.Texture16);GL.BindTexture(TextureTarget.Texture3D,a.Night>0?lampGridTexture:0);GL.ActiveTexture(TextureUnit.Texture0);
  I("uAtmCover",15);I("uAtmLamps",16);I("uAtmCoverOn",cover!=0?1:0);V4("uAtmCoverRect",(float)coverMin.X,(float)coverMin.Y,(float)(2*CoverHalfCm),(float)(2*CoverHalfCm));{var l=AtmLoc(p,"uAtmCoverZ");if(l>=0)GL.Uniform2(l,(float)coverCenterZ,(float)CoverDepthCm);}
   I("uAtmLampsOn",a.Night>0&&lampGridTexture!=0&&Environment.GetEnvironmentVariable("MVM_ATMOSPHERE_NIGHT_LAMPS_OFF")!="1"?1:0);V3("uAtmLampMin",lampGridMin.X,lampGridMin.Y,lampGridMin.Z);V3("uAtmLampSize",lampGridSize.X,lampGridSize.Y,lampGridSize.Z);I("uAtmWetOn",wetSurfaces&&a.Wet?1:0);I("uAtmPovWetOn",0);
 }
  // The world program's switches for one Draw: static surfaces get the ground film; POV uses a separate sheltered water coat below.
 void SetWorldWet(bool on){var l=AtmLoc(program,"uAtmWetOn");if(l>=0)GL.Uniform1(l,on&&LastAtmosphere.Active?1:0);}
  // The first-person weapon is drawn in its own camera space: no ground puddles or flash there, and no cloud shadow evaluated at local positions
 // (its custom light takes the cloud shadow at the camera instead).
  void ViewmodelAtmosphere(){var a=LastAtmosphere;GL.Uniform4(AtmLoc(program,"uAtmCloud"),a.Coverage,a.CloudBaseCm,a.Softness,0f);GL.Uniform1(AtmLoc(program,"uAtmWetOn"),0);GL.Uniform1(AtmLoc(program,"uAtmPovWetOn"),a.Wet?1:0);if(atmosphereCamera is { } p)GL.Uniform3(AtmLoc(program,"uAtmPovEye"),(float)p.X,(float)p.Y,(float)p.Z);}
 // ---------------------------------------------------------------- top-down cover map
 // Depth of the static world seen from straight above, in a 160 m square around the camera snapped to 20 m (re-rendered only when the
 // snapped centre moves: the world is static, so a frame's cover depends only on its camera cell). Depth -> world z in atmCoverHeight.
 public const int CoverSize=2048;public const double CoverHalfCm=8000,CoverDepthCm=20000;
 int coverTexture,coverFramebuffer;Point3D coverMin;double coverCenterZ;(long,long,long)? coverKey;
 internal int CoverRenders {get;private set;}
 void EnsureCoverMap(CameraPose camera)
 {
  if(shadowProgram==0||shadowFastProgram==0)return;// no static-world depth programs (no source scene): everything counts as open sky
  var key=((long)Math.Round(camera.X/2000),(long)Math.Round(camera.Y/2000),(long)Math.Round(camera.Z/2000));if(coverKey==key&&coverTexture!=0)return;
  GL.GetInteger(GetPName.FramebufferBinding,out var prior);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);
  if(coverTexture==0)
  {
   coverTexture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,coverTexture);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.DepthComponent32f,CoverSize,CoverSize,0,GlPixelFormat.DepthComponent,PixelType.Float,IntPtr.Zero);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
   coverFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,coverFramebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,TextureTarget.Texture2D,coverTexture,0);GL.DrawBuffer(DrawBufferMode.None);GL.ReadBuffer(ReadBufferMode.None);
   var status=GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);if(status!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("Cover map framebuffer incomplete: "+status);
  }
  var center=new Point3D(key.Item1*2000d,key.Item2*2000d,key.Item3*2000d);coverMin=new(center.X-CoverHalfCm,center.Y-CoverHalfCm,0);coverCenterZ=center.Z;
  // Looking down: right = +X, up = +Y so texture u follows world X and v world Y; depth grows downward (forward = -Z).
  var r=new Vector3D(1,0,0);var u=new Vector3D(0,1,0);var f=new Vector3D(0,0,-1);var alphaOn=Environment.GetEnvironmentVariable("MVM_SOURCE_ALPHA_OFF")!="1";
  GL.BindFramebuffer(FramebufferTarget.Framebuffer,coverFramebuffer);GL.Viewport(0,0,CoverSize,CoverSize);GL.ClearDepth(1);GL.Clear(ClearBufferMask.DepthBufferBit);
  GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);GL.DepthMask(true);GL.Disable(EnableCap.CullFace);
  var planes=new[]{new ClipPlane(r,center,CoverHalfCm),new ClipPlane(-r,center,CoverHalfCm),new ClipPlane(u,center,CoverHalfCm),new ClipPlane(-u,center,CoverHalfCm),new ClipPlane(f,center,CoverDepthCm),new ClipPlane(-f,center,CoverDepthCm)};
  void Ortho(int prog,int c,int rl,int ul,int fl,int hl,int dl,int al){GL.UseProgram(prog);GL.Uniform3(c,(float)center.X,(float)center.Y,(float)center.Z);GL.Uniform3(rl,1f,0f,0f);GL.Uniform3(ul,0f,1f,0f);GL.Uniform3(fl,0f,0f,-1f);GL.Uniform1(hl,(float)CoverHalfCm);GL.Uniform1(dl,(float)CoverDepthCm);GL.Uniform1(al,0);}
  Ortho(shadowFastProgram,sfCenterLoc,sfRLoc,sfULoc,sfFLoc,sfHalfLoc,sfDepthLoc,sfActorEnabledLoc);var slow=new List<GpuMesh>();
  foreach(var item in items)
  {
   // Glass and other translucent surfaces do not keep rain off: Pearl's city dome would otherwise leave the whole map dry.
   var mesh=item.Mesh;if(mesh.Material.Blend||alphaOn&&mesh.Material.SourceTranslucent||mesh.Material.Emissive||mesh.Material.NativeParticle)continue;
   var any=false;for(var k=item.First;k<item.First+item.Count&&!any;k++)any=Visible(world[k],planes);if(!any)continue;
   if(mesh.Material.OpaqueAlpha&&mesh.Material.A>=1f&&!(alphaOn&&mesh.Material.AlphaTexture!=0)){GL.BindVertexArray(mesh.VertexArray);GL.DrawElements(PrimitiveType.Triangles,mesh.Indices,DrawElementsType.UnsignedInt,0);}else slow.Add(mesh);
  }
  Ortho(shadowProgram,shCenterLoc,shRLoc,shULoc,shFLoc,shHalfLoc,shDepthLoc,shActorEnabledLoc);GL.ActiveTexture(TextureUnit.Texture0);
  foreach(var mesh in slow){var cut=alphaOn&&mesh.Material.AlphaTexture!=0&&!mesh.Material.SourceTranslucent;GL.Uniform1(shClipLoc,cut?mesh.Material.Clip:.01f);GL.Uniform1(shFlipVLoc,mesh.Material.FlipV?1:0);GL.Uniform1(shAlphaLoc,mesh.Material.SourceTranslucent?1f:mesh.Material.A);GL.BindTexture(TextureTarget.Texture2D,cut?mesh.Material.AlphaTexture:mesh.Material.Texture);GL.BindVertexArray(mesh.VertexArray);GL.DrawElements(PrimitiveType.Triangles,mesh.Indices,DrawElementsType.UnsignedInt,0);}
  GL.BindVertexArray(0);GL.BindFramebuffer(FramebufferTarget.Framebuffer,prior);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);GL.UseProgram(program);ResetDrawState();coverKey=key;CoverRenders++;
 }
 // Checks: the cover height at a world point (CPU readback of one texel), NaN outside the map.
 internal double CoverHeightForChecks(double x,double y)
 {
  if(coverTexture==0)return double.NaN;var u=(x-coverMin.X)/(2*CoverHalfCm);var v=(y-coverMin.Y)/(2*CoverHalfCm);if(u<=0||v<=0||u>=1||v>=1)return double.NaN;
  var px=new float[1];GL.GetTextureSubImage(coverTexture,0,(int)(u*CoverSize),(int)(v*CoverSize),0,1,1,1,GlPixelFormat.DepthComponent,PixelType.Float,4,px);return px[0]>=1f?double.NegativeInfinity:coverCenterZ+(.5-px[0])*2*CoverDepthCm;
 }
 // ---------------------------------------------------------------- night: lamp irradiance grid
 // Unshadowed irradiance of the map lamps (the same recovered lights the path tracer samples, same attenuation and cone) on a 1 m grid,
 // in lightmap units (irradiance / pi, cosine averaged at 0.5), each lamp's reach capped at 30 m. At night it bounds how much of a
 // surface's baked light the lamps explain.
 int lampGridTexture;bool lampGridFailed;Point3D lampGridMin;Vector3D lampGridSize;internal int LampGridLamps {get;private set;}
 const double LampGridCellCm=200,LampGridReachCm=3000;
 void EnsureLampGrid()
 {
  if(lampGridTexture!=0||lampGridFailed)return;float[] data;try{data=LoadMapLamps();}catch(Exception){lampGridFailed=true;return;}
  var count=data.Length/28;if(count==0){lampGridFailed=true;return;}
  double x0=double.MaxValue,y0=double.MaxValue,z0=double.MaxValue,x1=double.MinValue,y1=double.MinValue,z1=double.MinValue;
  for(var i=0;i<count;i++){var b=i*28;double r=Math.Min(data[b+17],LampGridReachCm);x0=Math.Min(x0,data[b+1]-r);y0=Math.Min(y0,data[b+2]-r);z0=Math.Min(z0,data[b+3]-r);x1=Math.Max(x1,data[b+1]+r);y1=Math.Max(y1,data[b+2]+r);z1=Math.Max(z1,data[b+3]+r);}
  var nx=Math.Clamp((int)Math.Ceiling((x1-x0)/LampGridCellCm),1,512);var ny=Math.Clamp((int)Math.Ceiling((y1-y0)/LampGridCellCm),1,512);var nz=Math.Clamp((int)Math.Ceiling((z1-z0)/LampGridCellCm),1,256);
  var cx=(x1-x0)/nx;var cy=(y1-y0)/ny;var cz=(z1-z0)/nz;var grid=new float[nx*ny*nz*3];
  for(var i=0;i<count;i++)
  {
   var b=i*28;var type=data[b];var p=new Vector3D(data[b+1],data[b+2],data[b+3]);var fw=new Vector3D(data[b+4],data[b+5],data[b+6]);var bright=data[b+13];var col=(data[b+14],data[b+15],data[b+16]);
   double R=data[b+17],ci=data[b+21],co=data[b+22];var invSq=data[b+23]>.5;double fexp=data[b+24];if(R<=0||bright<=0)continue;var reach=Math.Min(R,LampGridReachCm);
   int ax=Math.Max(0,(int)((p.X-reach-x0)/cx)),bx=Math.Min(nx-1,(int)((p.X+reach-x0)/cx)),ay=Math.Max(0,(int)((p.Y-reach-y0)/cy)),by=Math.Min(ny-1,(int)((p.Y+reach-y0)/cy)),az=Math.Max(0,(int)((p.Z-reach-z0)/cz)),bz=Math.Min(nz-1,(int)((p.Z+reach-z0)/cz));
   for(var z=az;z<=bz;z++)for(var y=ay;y<=by;y++)for(var x=ax;x<=bx;x++)
   {
    var q=new Vector3D(x0+(x+.5)*cx,y0+(y+.5)*cy,z0+(z+.5)*cz);var dv=p-q;var d2=dv.LengthSquared;if(d2>=R*R)continue;
    double att;if(invSq){var r2=d2/(R*R);var win=Math.Clamp(1-r2*r2,0,1);att=win*win/(d2+1);}else att=Math.Pow(1-Math.Clamp(d2/(R*R),0,1),fexp);
    var ld=dv;ld.Normalize();if(type==1){var k=Math.Clamp((Vector3D.DotProduct(-ld,fw)-co)/Math.Max(ci-co,1e-4),0,1);att*=k*k;}else if(type==2)att*=Math.Max(Vector3D.DotProduct(-ld,fw),0);
    var e=att*bright*.5/Math.PI;var o=((z*ny+y)*nx+x)*3;grid[o]+=(float)(e*col.Item1);grid[o+1]+=(float)(e*col.Item2);grid[o+2]+=(float)(e*col.Item3);
   }
  }
  lampGridTexture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture3D,lampGridTexture);GL.TexImage3D(TextureTarget.Texture3D,0,PixelInternalFormat.Rgb16f,nx,ny,nz,0,GlPixelFormat.Rgb,PixelType.Float,grid);
  GL.TexParameter(TextureTarget.Texture3D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);GL.TexParameter(TextureTarget.Texture3D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
  foreach(var w in new[]{TextureParameterName.TextureWrapS,TextureParameterName.TextureWrapT,TextureParameterName.TextureWrapR})GL.TexParameter(TextureTarget.Texture3D,w,(int)TextureWrapMode.ClampToEdge);
  GL.BindTexture(TextureTarget.Texture3D,0);lampGridMin=new(x0,y0,z0);lampGridSize=new(x1-x0,y1-y0,z1-z0);LampGridLamps=count;
 }
 // ---------------------------------------------------------------- per-frame setup for the raster world
 // Called by Draw after the frame's lighting switches are known. Returns the frame's atmosphere (Off when nothing is on).
 AtmosphereFrame PrepareAtmosphere(ReplayFrame frame,CompositionSettings environment,bool lit,int width)
 {
  var a=lit&&sourceLight is not null&&Environment.GetEnvironmentVariable("MVM_ATMOSPHERE_OFF")!="1"?AtmosphereModel.Frame(environment,frame.TimeMs,sourceLight.SunDirectionNative,realmLightingForFrame):AtmosphereFrame.Off;
   atmosphereCamera=frame.Camera;LastAtmosphere=a;if(!a.Active){if(atmosphereUsed){GL.UseProgram(program);SetAtmosphereUniforms(program,AtmosphereFrame.Off,0,false);GL.Uniform1(AtmLoc(program,"uAtmActive"),0);GL.Uniform1(AtmLoc(program,"uAtmNight"),0f);}return a;}
  atmosphereUsed=true;if(a.Wet||a.RainOn)EnsureCoverMap(frame.Camera);if(a.Night>0)EnsureLampGrid();
  GL.UseProgram(program);SetAtmosphereUniforms(program,a,2*Math.Tan(frame.Camera.Fov*Math.PI/360)/Math.Max(1,width),false);GL.Uniform1(AtmLoc(program,"uAtmActive"),1);
  GL.Uniform1(AtmLoc(program,"uAtmDebug"),int.TryParse(Environment.GetEnvironmentVariable("MVM_ATMOSPHERE_DEBUG"),out var dbg)?dbg:0);var sunLm=SunLmForAtmosphere(environment);GL.Uniform3(AtmLoc(program,"uAtmSunLm"),sunLm.R,sunLm.G,sunLm.B);GL.Uniform1(AtmLoc(program,"uAtmNight"),a.Night);
  return a;
 }
 bool atmosphereUsed;
 // The direct light in lightmap units (irradiance / pi), as the relight adds it: wet surfaces take its specular highlight.
 (float R,float G,float B) SunLmForAtmosphere(CompositionSettings environment)
 {
  if(sourceLight is null)return (0,0,0);var t=LoadTraceSettings();var tint=EnvironmentSunTint(environment);var k=t.SunIntensity/Math.PI*(environment.CustomLighting?environment.SunIntensity:1);
  return ((float)(k*t.SunColor.R*tint.R),(float)(k*t.SunColor.G*tint.G),(float)(k*t.SunColor.B*tint.B));
 }
}
