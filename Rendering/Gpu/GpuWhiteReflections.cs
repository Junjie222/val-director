using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// White world floor reflections in raster (Lit viewport and Fast exports), the screen-space counterpart of the tracer's floor coat:
// upward-facing map pixels (geometric normal z > 0.65, as the tracer) march the reflected ray against the frame's own depth and blend
// what is on screen there (white map, coloured players) over the white floor by Floor reflections x the coat's slope fade. Only the map
// qualifies: the depth after the world draw is kept, and pixels something nearer was drawn into (players, weapons, effects) are left alone.
// Two passes: the march writes reflected colour, hit coverage and hit distance into a buffer of at most ~1920x1080 (so a 4K export marches
// the same rays as 1080p and stays well inside a frame budget), then the composite blurs colour and coverage together through that buffer's
// mips by Reflection softness (the tracer's GGX roughness over the hit distance), so soft reflections also have soft edges.
// MVM_WHITE_REFLECT_RASTER_OFF=1 restores the previous raster frames byte-for-byte.
sealed partial class GpuWorldRenderer
{
 const string WhiteSsrCommon="""
  #version 330 core
  uniform sampler2D uSsrDepth,uWorldDepth;uniform bool uOverWorld;uniform vec3 uEye,uForward,uRight,uUp;uniform float uTanH,uTanV,uNear,uFar;uniform vec2 uSize,uBuf;
  float linearDepth(float d){float z=d*2.0-1.0;return 2.0*uFar*uNear/((uFar+uNear)-z*(uFar-uNear));}
  vec3 worldAt(vec2 uv,float d){vec2 s=uv*2.0-1.0;float z=linearDepth(d);return uEye+uForward*z+uRight*(s.x*uTanH*z)+uUp*(s.y*uTanV*z);}
  vec3 neighbour(ivec2 ip,ivec2 o){ivec2 q=clamp(ip+o,ivec2(0),ivec2(uSize)-1);return worldAt((vec2(q)+0.5)/uSize,texelFetch(uWorldDepth,q,0).r);}
  // A map pixel nothing nearer was drawn into, facing up: its position and geometric normal (full-resolution texel ip).
  bool floorAt(ivec2 ip,out vec3 p,out vec3 ng){
   float d=texelFetch(uSsrDepth,ip,0).r;p=vec3(0.0);ng=vec3(0.0,0.0,1.0);float mapDepth=texelFetch(uWorldDepth,ip,0).r;if(d>=1.0||d<mapDepth||uOverWorld&&d>mapDepth)return false;
   p=worldAt((vec2(ip)+0.5)/uSize,d);
   // The flatter side of each neighbour pair, so a map edge does not tilt the floor normal; a three-pixel baseline keeps depth
   // quantization from scattering neighbouring reflection rays.
   vec3 xa=neighbour(ip,ivec2(3,0))-p,xb=p-neighbour(ip,ivec2(-3,0)),ya=neighbour(ip,ivec2(0,3))-p,yb=p-neighbour(ip,ivec2(0,-3));
   vec3 dx=abs(dot(xa,uForward))<abs(dot(xb,uForward))?xa:xb,dy=abs(dot(ya,uForward))<abs(dot(yb,uForward))?ya:yb;
   ng=normalize(cross(dx,dy));if(dot(ng,uEye-p)<0.0)ng=-ng;if(ng.z<0.65)return false;
   // Depth quantization tilts a level floor by a few degrees per pixel row; the tracer's floor is the exact triangle normal, so snap it.
   if(ng.z>0.985)ng=vec3(0.0,0.0,1.0);return true;}
  """;
 // Buffer-resolution march. outHit = (reflected colour x confidence, confidence); outInfo = (floor, distance x confidence, hit depth x confidence).
 const string WhiteSsrMarchFragment=WhiteSsrCommon+"""
  uniform sampler2D uSsrColor,uMapColor;uniform float uWhiteSoftness,uMaxLod,uMaxBufLod;layout(location=0) out vec4 outHit;layout(location=1) out vec4 outInfo;
  vec2 project(vec3 p,out float z){vec3 v=p-uEye;z=dot(v,uForward);return vec2(dot(v,uRight)/(uTanH*max(z,1e-3)),dot(v,uUp)/(uTanV*max(z,1e-3)))*0.5+0.5;}
  ivec2 full(vec2 b){return clamp(ivec2(b*uSize/uBuf),ivec2(0),ivec2(uSize)-1);}
  void main(){
   ivec2 ip=full(gl_FragCoord.xy);vec3 p,ng;if(!floorAt(ip,p,ng))discard;
   outHit=vec4(0.0);outInfo=vec4(1.0,0.0,0.0,0.0);if(smoothstep(0.65,0.9,ng.z)<=0.0)return;
   vec3 V=normalize(uEye-p);vec3 R=reflect(-V,ng);
   // Screen-space march (perspective-correct depth along the projected segment) at one sample per buffer pixel up to 512 samples.
   float z0,z1,maxT=3000.0;vec3 pe=p+R*maxT;float ze=dot(pe-uEye,uForward);float zs=dot(p-uEye,uForward);if(ze<uNear*4.0){maxT*=(zs-uNear*4.0)/max(zs-ze,1e-3);pe=p+R*maxT;}
   vec2 s0=project(p,z0)*uBuf,s1=project(pe,z1)*uBuf;vec2 delta=s1-s0;
   // Clip the segment to the frame first (a steep ray projects far past it), so the steps stay about one pixel apart on screen.
   bvec2 tiny=lessThan(abs(delta),vec2(1e-4));vec2 lim=mix((mix(vec2(0.0),uBuf-1.0,step(vec2(0.0),delta))-s0)/mix(delta,vec2(1.0),tiny),vec2(1e9),tiny);float fe=clamp(min(lim.x,lim.y),0.0,1.0);
   float iz0=1.0/z0,iz1=mix(iz0,1.0/z1,fe);delta*=fe;float len=max(abs(delta.x),abs(delta.y));if(len<1.0)return;
   float n=min(len,512.0);float prev=0.0,hitF=-1.0,zq=z0;
   bool hidden=false,wasFront=false;
   for(int i=1;i<=512;i++){if(float(i)>n)break;float f=float(i)/n;vec2 sp=s0+delta*f;ivec2 q=full(sp);
    float z=1.0/mix(iz0,iz1,f);float sd=linearDepth(texelFetch(uSsrDepth,q,0).r),wd=linearDepth(texelFetch(uWorldDepth,q,0).r);float thick=max(15.0,abs(z-1.0/mix(iz0,iz1,prev))*2.0);
    // Where something stands in front of the map (a player), a ray that was in front of it counts as hitting it up to 30 cm (a limb or
    // torso's depth) behind its front surface, so the reflection shows the player's hidden far side by its visible front instead of a
    // gap. A ray entering the silhouette from outside already behind it passes behind it (otherwise thin knives and the silhouette's
    // edge colour smear down the reflection).
    float gap=wd-sd;bool actor=gap>5.0;float hitThick=actor&&wasFront?max(thick,min(gap,30.0)):thick;wasFront=actor&&(wasFront||z<sd+0.5);
    bool front=z>sd+0.5&&z-sd<hitThick;
    // Further behind a player the ray can still reach the map the player hides (the world-only depth knows where it is).
    bool behind=!front&&actor&&z>wd+0.5&&z-wd<thick;
    if(f*len>2.0&&(front||behind)){hidden=behind;float a=prev,b=f;for(int j=0;j<6;j++){float m=0.5*(a+b);float zm=1.0/mix(iz0,iz1,m);ivec2 qm=full(s0+delta*m);
      if(zm>linearDepth(hidden?texelFetch(uWorldDepth,qm,0).r:texelFetch(uSsrDepth,qm,0).r)+0.5)b=m;else a=m;}hitF=b;zq=1.0/mix(iz0,iz1,b);break;}
    prev=f;}
   if(hitF<0.0)return;
   vec2 hitUv=(s0+delta*hitF)/uBuf;float t=maxT*(abs(z1-z0)>1e-3?clamp((zq-z0)/(z1-z0),0.0,1.0):hitF*fe);
   // GGX lobe radius (alpha = roughness^2, roughness as the tracer's coat) over the ray length, measured in frame pixels at the hit.
   float rough=mix(0.04,0.8,uWhiteSoftness);float spread=0.5*t*rough*rough;float pixel=2.0*uTanH*max(zq,1.0)/uSize.x;float lod=clamp(log2(max(spread/pixel,1.0)),0.0,uMaxLod);
   vec2 e=min(hitUv,1.0-hitUv);float edge=smoothstep(0.0,0.06,min(e.x,e.y))*(1.0-smoothstep(1800.0,3000.0,t));if(edge<=0.0)return;
   // A hidden map hit takes the colour of the map around it (the map-only colour mips, coarsened until the player's gap is filled).
   vec3 c=textureLod(uSsrColor,hitUv,lod).rgb;
   if(hidden){float l=max(lod-log2(uSize.x/uBuf.x),0.0);vec4 m=vec4(0.0);for(int k=0;k<16;k++){m=textureLod(uMapColor,hitUv,l);if(m.a>0.25||l>=uMaxBufLod)break;l=min(l+1.0,uMaxBufLod);}c=m.a>1e-4?m.rgb/m.a:c;}
   outHit=vec4(c*edge,edge);outInfo=vec4(1.0,t*edge,zq*edge,0.0);}
  """;
 // Buffer-resolution map-only colour (players, objects and effects masked out), mipped so a hidden map hit can borrow its surroundings.
 const string WhiteSsrMapFragment=WhiteSsrCommon+"""
  uniform sampler2D uSsrColor;out vec4 outMap;
  void main(){ivec2 ip=clamp(ivec2(gl_FragCoord.xy*uSize/uBuf),ivec2(0),ivec2(uSize)-1);outMap=texelFetch(uSsrDepth,ip,0).r<texelFetch(uWorldDepth,ip,0).r?vec4(0.0):vec4(texelFetch(uSsrColor,ip,0).rgb,1.0);}
  """;
 // Full-resolution composite over the floor: colour and coverage are averaged over the same mip footprint (normalised by the floor pixels
 // in it), so a soft reflection fades out at its edges instead of ending on the march's hit/miss boundary.
 // Blood decals for the composite (the world shader's functions, verbatim): white floor reflections thin to a wet sheen over blood.
 const string WhiteSsrBlood="""
  uniform int uBloodCount;uniform vec4 uBloodA[16],uBloodB[16];uniform bool uBloodWhiteWorld;uniform vec4 uBloodLook;
  float turfHash(vec2 i){return fract(sin(dot(mod(i,4096.0),vec2(127.1,311.7)))*43758.5453);}
  float turfNoise(vec2 p){vec2 i=floor(p),f=fract(p);f=f*f*(3.0-2.0*f);return mix(mix(turfHash(i),turfHash(i+vec2(1,0)),f.x),mix(turfHash(i+vec2(0,1)),turfHash(i+vec2(1,1)),f.x),f.y);}
  float blood(vec3 p,vec3 n){float cover=0.0;for(int i=0;i<uBloodCount;i++){vec3 N=uBloodB[i].xyz;if(dot(n,N)<0.55)continue;vec3 d=p-uBloodA[i].xyz;float h=dot(d,N);if(abs(h)>12.0)continue;
   vec3 t=d-N*h;float r=length(t);float R=uBloodA[i].w;if(r>R*1.6)continue;float kind=floor(uBloodB[i].w/10.0);float s=uBloodB[i].w-kind*10.0;
   vec3 u=normalize(cross(N,abs(N.z)<0.9?vec3(0.0,0.0,1.0):vec3(1.0,0.0,0.0)));vec2 q=vec2(dot(t,u),dot(t,cross(N,u)))+uBloodA[i].xy*0.37+uBloodLook.xy;float e;
   if(kind<0.5){float rim=turfNoise(q/9.0)*0.55+turfNoise(q/3.0)*0.2;e=1.0-smoothstep(R*(0.62+rim)-4.0,R*(0.62+rim),r);}
   else{float blob=turfNoise(q/(2.6*uBloodLook.w))*0.7+turfNoise(q/(0.9*uBloodLook.w))*0.3;float fall=1.0-smoothstep(0.1*R,R*1.3,r);float dense=(uBloodLook.z-0.5)*0.7;e=smoothstep(0.78-0.5*fall-dense,0.84-0.5*fall-dense,blob);}
   cover=max(cover,e*s);}
   return cover;}
  """;
 const string WhiteSsrCompositeFragment=WhiteSsrCommon+WhiteSsrBlood+"""
  uniform sampler2D uHit,uInfo;uniform float uWhiteReflect,uWhiteSoftness,uMaxBufLod;out vec4 outColor;
  void main(){
   ivec2 ip=ivec2(gl_FragCoord.xy);vec3 p,ng;if(!floorAt(ip,p,ng))discard;float w=uWhiteReflect*smoothstep(0.65,0.9,ng.z);if(uBloodWhiteWorld&&uBloodCount>0)w*=1.0-0.75*blood(p,ng);if(w<=0.002)discard;
   vec2 uv=gl_FragCoord.xy/uSize;vec4 h=textureLod(uHit,uv,0.0),k=textureLod(uInfo,uv,0.0);
   // Beside the reflection, the hit distance comes from the nearest coarser mip that has hits, so a soft reflection's tail fades out
   // smoothly instead of ending on a block boundary.
   if(h.a<1e-3){for(float l0=3.0;l0<=uMaxBufLod+1.0;l0+=2.0){h=textureLod(uHit,uv,min(l0,uMaxBufLod));k=textureLod(uInfo,uv,min(l0,uMaxBufLod));if(h.a>=1e-4)break;}if(h.a<1e-4)discard;}
   float t=k.g/h.a,zq=k.b/h.a;float rough=mix(0.04,0.8,uWhiteSoftness);float spread=0.5*t*rough*rough;float pixel=2.0*uTanH*max(zq,1.0)/uBuf.x;
   // At least a one-mip footprint, so even a sharp mirror's edges are anti-aliased rather than the march's per-column steps.
   float lod=clamp(log2(max(spread/pixel,2.0)),1.0,uMaxBufLod);float l=max(lod-2.0,0.0);vec2 o=0.25*exp2(lod)/uBuf;vec4 hs=vec4(0.0);float fs=0.0;
   // A 4x4 tent of taps a quarter footprint apart, two mips finer, so the blur is smooth rather than the box mips' blocks.
   for(int i=0;i<16;i++){float u=float(i&3)-1.5,v=float(i>>2)-1.5;float k=(abs(u)<1.0?3.0:1.0)*(abs(v)<1.0?3.0:1.0);vec2 q=uv+o*vec2(u,v);hs+=k*textureLod(uHit,q,l);fs+=k*textureLod(uInfo,q,l).r;}
   if(hs.a<1e-4)discard;outColor=vec4(hs.rgb/hs.a,w*clamp(hs.a/max(fs,1e-4),0.0,1.0));}
  """;
 int whiteSsrProgram,whiteSsrCompositeProgram,whiteSsrColorTexture,whiteSsrFramebuffer,whiteSsrWidth,whiteSsrHeight,whiteSsrLevels;SizedInternalFormat whiteSsrFormat;
 int whiteSsrMapProgram,whiteBufMap,whiteMapFramebuffer,whiteBufHit,whiteBufInfo,whiteBufFramebuffer,whiteBufWidth,whiteBufHeight,whiteBufLevels,whiteTimer0,whiteTimer1;
 int worldDepthTexture,worldDepthFramebuffer,worldDepthWidth,worldDepthHeight;SizedInternalFormat worldDepthFormat;bool worldDepthReady;
 internal int LastWhiteReflectionPasses {get;private set;}
 internal (int Width,int Height) LastWhiteReflectionBuffer {get;private set;}
 // Verification only: GPU time of the last reflection pass (waits for the GPU, so it is off unless a check asks for it).
 internal static bool TimeWhiteReflections;internal double LastWhiteReflectionMs {get;private set;}
 internal static bool WhiteReflectRasterOff=>Environment.GetEnvironmentVariable("MVM_WHITE_REFLECT_RASTER_OFF")=="1";
 internal static (int Width,int Height) WhiteReflectionBufferSize(int width,int height){var k=Math.Min(1,Math.Sqrt(1920d*1080/Math.Max(1d,(double)width*height)));return (Math.Max(1,(int)Math.Round(width*k)),Math.Max(1,(int)Math.Round(height*k)));}
 // Copy the depth of the map alone (before actors, players, objects and effects), keeping the shared depth copy for the passes that follow.
 void CaptureWorldDepth(int width,int height)
 {
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);
  var shared=(depthCopyTexture,depthCopyFramebuffer,depthCopyWidth,depthCopyHeight,depthCopyFormat,depthCopyError);
  (depthCopyTexture,depthCopyFramebuffer,depthCopyWidth,depthCopyHeight,depthCopyFormat)=(worldDepthTexture,worldDepthFramebuffer,worldDepthWidth,worldDepthHeight,worldDepthFormat);
  try{worldDepthReady=CopyDepth(draw,width,height);(worldDepthTexture,worldDepthFramebuffer,worldDepthWidth,worldDepthHeight,worldDepthFormat)=(depthCopyTexture,depthCopyFramebuffer,depthCopyWidth,depthCopyHeight,depthCopyFormat);}
  finally{(depthCopyTexture,depthCopyFramebuffer,depthCopyWidth,depthCopyHeight,depthCopyFormat,depthCopyError)=shared;GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);}
 }
 static int MipTexture(SizedInternalFormat format,int levels,int width,int height)
 {
  var t=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,t);GL.TexStorage2D(TextureTarget2d.Texture2D,levels,format,width,height);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);return t;
 }
 static int Levels(int width,int height)=>1+(int)Math.Floor(Math.Log2(Math.Max(width,height)));
 // After the opaque frame, sky and the map's own translucent surfaces (floor decals), before every other translucency.
 void DrawWhiteReflections(ReplayFrame frame,int width,int height,double amount,double softness)
 {
  if(!worldDepthReady)return;worldDepthReady=false;
  EnsureAtmospherePrograms();if(whiteSsrProgram==0){whiteSsrProgram=Link(AtmSkyVertex,WhiteSsrMarchFragment);whiteSsrCompositeProgram=Link(AtmSkyVertex,WhiteSsrCompositeFragment);whiteSsrMapProgram=Link(AtmSkyVertex,WhiteSsrMapFragment);GL.UseProgram(program);}
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);
  if(!CopyDepth(draw,width,height)){GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);return;}
  if(TimeWhiteReflections){if(whiteTimer0==0){whiteTimer0=GL.GenQuery();whiteTimer1=GL.GenQuery();}GL.QueryCounter(whiteTimer0,QueryCounterTarget.Timestamp);}
  var format=HdrOutput?SizedInternalFormat.Rgba32f:DeepDisplayOutput?SizedInternalFormat.Rgba16:SizedInternalFormat.Rgba8;
  if(whiteSsrFramebuffer==0||whiteSsrWidth!=width||whiteSsrHeight!=height||whiteSsrFormat!=format)
  {
   if(whiteSsrFramebuffer!=0){GL.DeleteFramebuffer(whiteSsrFramebuffer);GL.DeleteTexture(whiteSsrColorTexture);}
   whiteSsrLevels=Levels(width,height);whiteSsrColorTexture=MipTexture(format,whiteSsrLevels,width,height);whiteSsrFormat=format;
   whiteSsrFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,whiteSsrFramebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,whiteSsrColorTexture,0);whiteSsrWidth=width;whiteSsrHeight=height;
  }
  var (bw,bh)=WhiteReflectionBufferSize(width,height);LastWhiteReflectionBuffer=(bw,bh);
  if(whiteBufFramebuffer==0||whiteBufWidth!=bw||whiteBufHeight!=bh)
  {
   if(whiteBufFramebuffer!=0){GL.DeleteFramebuffer(whiteBufFramebuffer);GL.DeleteTexture(whiteBufHit);GL.DeleteTexture(whiteBufInfo);GL.DeleteFramebuffer(whiteMapFramebuffer);GL.DeleteTexture(whiteBufMap);}
   whiteBufLevels=Levels(bw,bh);whiteBufHit=MipTexture(SizedInternalFormat.Rgba16f,whiteBufLevels,bw,bh);whiteBufInfo=MipTexture(SizedInternalFormat.Rgba32f,whiteBufLevels,bw,bh);
   whiteBufFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,whiteBufFramebuffer);
   GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,whiteBufHit,0);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment1,TextureTarget.Texture2D,whiteBufInfo,0);
   GL.DrawBuffers(2,[DrawBuffersEnum.ColorAttachment0,DrawBuffersEnum.ColorAttachment1]);whiteBufWidth=bw;whiteBufHeight=bh;
   whiteBufMap=MipTexture(SizedInternalFormat.Rgba16f,whiteBufLevels,bw,bh);whiteMapFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,whiteMapFramebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,whiteBufMap,0);
  }
  GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,whiteSsrFramebuffer);GL.BlitFramebuffer(0,0,width,height,0,0,width,height,ClearBufferMask.ColorBufferBit,BlitFramebufferFilter.Nearest);
  GL.BindTexture(TextureTarget.Texture2D,whiteSsrColorTexture);GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);GL.BindTexture(TextureTarget.Texture2D,0);
  var blend=GL.IsEnabled(EnableCap.Blend);var cull=GL.IsEnabled(EnableCap.CullFace);var depth=GL.IsEnabled(EnableCap.DepthTest);
  GL.Disable(EnableCap.Blend);GL.Disable(EnableCap.CullFace);GL.Disable(EnableCap.DepthTest);GL.DepthMask(false);GL.BindVertexArray(atmVao);
  GL.ActiveTexture(TextureUnit.Texture17);GL.BindTexture(TextureTarget.Texture2D,whiteSsrColorTexture);GL.ActiveTexture(TextureUnit.Texture18);GL.BindTexture(TextureTarget.Texture2D,depthCopyTexture);GL.ActiveTexture(TextureUnit.Texture19);GL.BindTexture(TextureTarget.Texture2D,worldDepthTexture);
  // The map's own colour, then the march into the reflection buffer.
  GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,whiteMapFramebuffer);GL.Viewport(0,0,bw,bh);
  GL.UseProgram(whiteSsrMapProgram);SetCamera(whiteSsrMapProgram,frame.Camera,width,height,out _);int M(string n)=>AtmLoc(whiteSsrMapProgram,n);
  GL.Uniform1(M("uOverWorld"),playersOverWorld?1:0);GL.Uniform1(M("uSsrColor"),17);GL.Uniform1(M("uSsrDepth"),18);GL.Uniform1(M("uWorldDepth"),19);GL.Uniform2(M("uBuf"),(float)bw,(float)bh);GL.DrawArrays(PrimitiveType.Triangles,0,3);
  GL.ActiveTexture(TextureUnit.Texture22);GL.BindTexture(TextureTarget.Texture2D,whiteBufMap);GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
  GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,whiteBufFramebuffer);GL.ClearColor(0,0,0,0);GL.Clear(ClearBufferMask.ColorBufferBit);
  GL.UseProgram(whiteSsrProgram);SetCamera(whiteSsrProgram,frame.Camera,width,height,out _);int L(string n)=>AtmLoc(whiteSsrProgram,n);
  GL.Uniform1(L("uOverWorld"),playersOverWorld?1:0);GL.Uniform1(L("uSsrColor"),17);GL.Uniform1(L("uSsrDepth"),18);GL.Uniform1(L("uWorldDepth"),19);GL.Uniform1(L("uMapColor"),22);GL.Uniform2(L("uBuf"),(float)bw,(float)bh);GL.Uniform1(L("uWhiteSoftness"),(float)softness);
  GL.Uniform1(L("uMaxLod"),(float)(whiteSsrLevels-1));GL.Uniform1(L("uMaxBufLod"),(float)(whiteBufLevels-1));
  GL.DrawArrays(PrimitiveType.Triangles,0,3);
  GL.ActiveTexture(TextureUnit.Texture20);GL.BindTexture(TextureTarget.Texture2D,whiteBufHit);GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);GL.ActiveTexture(TextureUnit.Texture21);GL.BindTexture(TextureTarget.Texture2D,whiteBufInfo);GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
  // Composite over the frame.
  GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);GL.Viewport(0,0,width,height);
  GL.UseProgram(whiteSsrCompositeProgram);SetCamera(whiteSsrCompositeProgram,frame.Camera,width,height,out _);int C(string n)=>AtmLoc(whiteSsrCompositeProgram,n);
  GL.Uniform1(C("uOverWorld"),playersOverWorld?1:0);GL.Uniform1(C("uSsrDepth"),18);GL.Uniform1(C("uWorldDepth"),19);GL.Uniform1(C("uHit"),20);GL.Uniform1(C("uInfo"),21);GL.Uniform2(C("uBuf"),(float)bw,(float)bh);
  GL.Uniform1(C("uWhiteReflect"),(float)amount);var bloodOn=!BloodFx.WhiteWorldOff&&bloodUniforms.Count>0;GL.Uniform1(C("uBloodWhiteWorld"),bloodOn?1:0);GL.Uniform1(C("uBloodCount"),bloodOn?bloodUniforms.Count:0);if(bloodOn){GL.Uniform4(C("uBloodA"),BloodFx.MaxDecals,bloodUniforms.A);GL.Uniform4(C("uBloodB"),BloodFx.MaxDecals,bloodUniforms.B);GL.Uniform4(C("uBloodLook"),1,bloodLook);}GL.Uniform1(C("uWhiteSoftness"),(float)softness);GL.Uniform1(C("uMaxBufLod"),(float)(whiteBufLevels-1));
  GL.Enable(EnableCap.Blend);GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha,BlendingFactorDest.OneMinusSrcAlpha,BlendingFactorSrc.Zero,BlendingFactorDest.One);
  GL.DrawArrays(PrimitiveType.Triangles,0,3);LastWhiteReflectionPasses++;
  GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);if(!blend)GL.Disable(EnableCap.Blend);if(cull)GL.Enable(EnableCap.CullFace);if(depth)GL.Enable(EnableCap.DepthTest);GL.DepthMask(true);GL.BindVertexArray(0);GL.UseProgram(program);ResetDrawState();
  foreach(var unit in new[]{TextureUnit.Texture17,TextureUnit.Texture18,TextureUnit.Texture19,TextureUnit.Texture20,TextureUnit.Texture21,TextureUnit.Texture22}){GL.ActiveTexture(unit);GL.BindTexture(TextureTarget.Texture2D,0);}GL.ActiveTexture(TextureUnit.Texture0);
  if(TimeWhiteReflections){GL.QueryCounter(whiteTimer1,QueryCounterTarget.Timestamp);GL.GetQueryObject(whiteTimer0,GetQueryObjectParam.QueryResult,out long a);GL.GetQueryObject(whiteTimer1,GetQueryObjectParam.QueryResult,out long b);LastWhiteReflectionMs=(b-a)/1e6;}
 }
}
