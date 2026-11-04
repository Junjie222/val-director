using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Raster atmosphere passes: the sky (behind the world, only where nothing was drawn) and rain (streaks and ground splashes, depth tested,
// added over the frame). Both read the shared AtmosphereGlsl so they agree with the world shader and the path tracer.
sealed partial class GpuWorldRenderer
{
 const string AtmSkyVertex="""
  #version 330 core
  void main(){vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);gl_Position=vec4(p*2.0-1.0,1.0,1.0);}
  """;
 const string AtmSkyFragment="""
  #version 330 core
  uniform vec3 uEye,uForward,uRight,uUp;uniform float uTanH,uTanV;uniform vec2 uSize;uniform bool uAtmHdr;out vec4 outColor;
  uniform float uWhiteWorldAmount;
  ATMOSPHERE
  vec3 encode(vec3 c){c=clamp(c,0.0,1.0);return mix(c*12.92,1.055*pow(c,vec3(1.0/2.4))-0.055,step(vec3(0.0031308),c));}
  void main(){vec2 s=gl_FragCoord.xy/uSize*2.0-1.0;vec3 d=normalize(uForward+uRight*(s.x*uTanH)+uUp*(s.y*uTanV));vec3 sky=atmSky(uEye,d);if(uWhiteWorldAmount>0.0)sky=mix(sky,vec3(1.0),uWhiteWorldAmount);outColor=vec4(uAtmHdr?sky:encode(sky),1.0);}
  """;
 // Rain streaks: one particle per lattice cell. A particle's position is its cell's seeded point plus the fall travelled since replay time
 // zero (whole cells and the remainder are split on the CPU in double precision); the camera only chooses which cells are drawn.
 const string AtmRainVertex="""
  #version 330 core
  uniform vec3 uEye,uForward,uRight,uUp;uniform float uTanH,uTanV,uNear,uFar;
  uniform ivec3 uRainBase,uRainMove,uRainDims;uniform vec3 uRainFrac,uRainCell,uRainHalf;uniform float uRainStreak,uRainDensity,uRainPixel;
  ATMOSPHERE
  RAIN_LIGHTS
  out vec2 vUv;out float vAlpha;out vec3 vColor;
  uint pcg(uint v){uint s=v*747796405u+2891336453u;uint w=((s>>((s>>28u)+4u))^s)*277803737u;return (w>>22u)^w;}
  float rnd(uint h){return float(h&16777215u)/16777216.0;}
  vec4 project(vec3 p){vec3 delta=p-uEye;float depth=dot(delta,uForward);return vec4(dot(delta,uRight)/uTanH,dot(delta,uUp)/uTanV,(uFar+uNear)/(uFar-uNear)*depth-2.0*uFar*uNear/(uFar-uNear),depth);}
  void main(){
   int i=gl_InstanceID;ivec3 j=uRainBase+ivec3(i%uRainDims.x,(i/uRainDims.x)%uRainDims.y,i/(uRainDims.x*uRainDims.y));ivec3 id=j-uRainMove;
   uint h=pcg(uint(id.x)*73856093u^pcg(uint(id.y)*19349663u^pcg(uint(id.z)*83492791u+7u)));
   vec3 jit=vec3(rnd(h),rnd(pcg(h+1u)),rnd(pcg(h+2u)));float size=rnd(pcg(h+3u));
   vec3 p=(vec3(j)+jit)*uRainCell+uRainFrac;vec3 rel=(p-uEye)/uRainHalf;float alpha=(1.0-smoothstep(0.72,1.0,length(rel)))*step(rnd(pcg(h+4u)),uRainDensity);
   if(atmCoverHeight(p.xy)>p.z-5.0)alpha=0.0;
   float dist=length(p-uEye);alpha*=smoothstep(25.0,140.0,dist);
   vec2 corner=vec2(gl_VertexID==1||gl_VertexID==2||gl_VertexID==4?1.0:-1.0,gl_VertexID==2||gl_VertexID==4||gl_VertexID==5?1.0:-1.0);
   vec3 axis=normalize(uAtmFall.xyz);vec3 eye=normalize(uEye-p);vec3 side=cross(axis,eye);float sl=length(side);side=sl>0.02?side/sl:uRight;
   vec2 profile=atmRainProfile(size);float width=atmRainWidth(size,dist,uRainPixel);alpha*=0.85*(0.45+0.55*uAtmWet.w)*min(1.0,atmRainRadius(size)/width)*profile.y;float len=uRainStreak*profile.x;
   // Every vertex makes the same decision from the anchor. A sphere of half-length + half-width contains the entire
   // wind-slanted billboard (including both endpoints), so rejected drops cannot contribute a visible head or trail.
   vec3 delta=p-uEye;float depth=dot(delta,uForward),bound=len*0.5+width;
   bool outside=depth+bound<=uNear||depth-bound>=uFar||abs(dot(delta,uRight))>depth*uTanH+bound*sqrt(1.0+uTanH*uTanH)||abs(dot(delta,uUp))>depth*uTanV+bound*sqrt(1.0+uTanV*uTanV);
   if(alpha<=0.0||outside){vUv=corner;vAlpha=0.0;vColor=vec3(0.0);gl_Position=vec4(2.0,2.0,2.0,1.0);return;}
   vec3 world=p+side*width*corner.x+axis*len*0.5*corner.y;
   vUv=corner;vAlpha=alpha;
   vColor=atmRainRadiance(p,eye)+atmRainObjectRadiance(p,eye);
   gl_Position=alpha<=0.0?vec4(2.0,2.0,2.0,1.0):project(world);}
  """;
 const string AtmRainFragment="""
  #version 330 core
  in vec2 vUv;in float vAlpha;in vec3 vColor;out vec4 outColor;uniform bool uAtmHdr;
  ATMOSPHERE
  vec3 rainColor(){vec3 c=max(vColor,vec3(0.0));return uAtmHdr?c:mix(c*12.92,1.055*pow(c,vec3(1.0/2.4))-0.055,step(vec3(0.0031308),c));}
  void main(){float a=atmRainShape(vUv)*vAlpha;if(a<=0.002)discard;outColor=vec4(rainColor()*a,a);}
  """;
 // Splashes: a ground lattice around the camera; each cell fires seeded impacts on its own clock and the splash sits on the highest static
 // surface there (the cover map), so it lands on roofs and open ground and never inside.
 const string AtmSplashVertex="""
  #version 330 core
  uniform vec3 uEye,uForward,uRight,uUp;uniform float uTanH,uTanV,uNear,uFar;
  uniform ivec2 uSplashBase,uSplashDims;uniform float uSplashCell,uSplashRange,uSplashPeriod,uSplashPixel;
  ATMOSPHERE
  out vec2 vUv;out float vAlpha,vAge;out vec3 vColor;
  uint pcg(uint v){uint s=v*747796405u+2891336453u;uint w=((s>>((s>>28u)+4u))^s)*277803737u;return (w>>22u)^w;}
  float rnd(uint h){return float(h&16777215u)/16777216.0;}
  vec4 project(vec3 p){vec3 delta=p-uEye;float depth=dot(delta,uForward);return vec4(dot(delta,uRight)/uTanH,dot(delta,uUp)/uTanV,(uFar+uNear)/(uFar-uNear)*depth-2.0*uFar*uNear/(uFar-uNear),depth);}
  void main(){
   int i=gl_InstanceID;ivec2 c=uSplashBase+ivec2(i%uSplashDims.x,i/uSplashDims.x);uint h=pcg(uint(c.x)*73856093u^pcg(uint(c.y)*19349663u+11u));
   float phase=rnd(h);float x=uAtmMotion.w/uSplashPeriod+phase;float k=floor(x);float age=(x-k)*uSplashPeriod;uint e=pcg(h^uint(int(k))*2654435761u);
   float alpha=step(rnd(e),uAtmFall.w*(0.30+0.50*uAtmWet.w))*(1.0-smoothstep(0.06,0.13,age))*0.45;
   vec2 xy=(vec2(c)+vec2(rnd(pcg(e+1u)),rnd(pcg(e+2u))))*uSplashCell;float z=atmCoverHeight(xy);if(z<-1e8)alpha=0.0;
   vec3 p=vec3(xy,z+1.5);float dist=length(p-uEye);alpha*=(1.0-smoothstep(uSplashRange*0.7,uSplashRange,length(p.xy-uEye.xy)))*smoothstep(40.0,120.0,dist);
   vec2 corner=vec2(gl_VertexID==1||gl_VertexID==2||gl_VertexID==4?1.0:-1.0,gl_VertexID==2||gl_VertexID==4||gl_VertexID==5?1.0:-1.0);
   float radius=(1.2+4.5*smoothstep(0.0,0.12,age))*(0.7+0.6*rnd(pcg(e+3u)));float wide=max(radius,dist*uSplashPixel*1.2);alpha*=min(1.0,radius*radius/(wide*wide));
   vec3 side=normalize(cross(vec3(0.0,0.0,1.0),normalize(uEye-p)+vec3(1e-4,0.0,0.0)));vec3 up=vec3(0.0,0.0,1.0);
   vec3 world=p+side*wide*corner.x+up*wide*0.55*(corner.y+1.0);
   vUv=corner;vAlpha=alpha;vAge=age/0.13;vec3 sky=atmSkyBase(vec3(0.0,0.0,1.0));vColor=sky*0.95+uAtmLightColor*0.25+vec3(0.62,0.70,1.0)*uAtmFlash.w*0.6;
   gl_Position=alpha<=0.0?vec4(2.0,2.0,2.0,1.0):project(world);}
  """;
 const string AtmSplashFragment="""
  #version 330 core
  in vec2 vUv;in float vAlpha,vAge;in vec3 vColor;out vec4 outColor;uniform bool uAtmHdr;
  vec3 rainColor(){vec3 c=clamp(vColor,0.0,1.0);return uAtmHdr?mix(c/12.92,pow((c+0.055)/1.055,vec3(2.4)),step(vec3(0.04045),c)):vColor;}
  void main(){vec2 q=vec2(vUv.x,(vUv.y+1.0)*0.5);float r=length(vec2(q.x,q.y*1.6));float burst=(1.0-smoothstep(0.4,1.0,r))*(0.6+0.4*smoothstep(0.1,0.5,r));
   float a=clamp(burst,0.0,1.0)*vAlpha*(1.0-vAge*0.6);if(a<=0.003)discard;outColor=vec4(rainColor()*a,a);}
  """;
 // Puddle reflections in raster: screen-space rays from the rippled water normal against the frame's own depth (the sky pass has filled
 // the far pixels), blended over the IBL reflection by Fresnel; rays that leave the frame keep the IBL/sky reflection. Traced frames
 // trace true reflections instead.
 const string AtmSsrFragment="""
  #version 330 core
  uniform sampler2D uSsrColor,uSsrDepth;uniform vec3 uEye,uForward,uRight,uUp;uniform float uTanH,uTanV,uNear,uFar;uniform vec2 uSize;out vec4 outColor;
  ATMOSPHERE
  float linearDepth(float d){float z=d*2.0-1.0;return 2.0*uFar*uNear/((uFar+uNear)-z*(uFar-uNear));}
  vec3 worldAt(vec2 uv,float d){vec2 s=uv*2.0-1.0;float z=linearDepth(d);return uEye+uForward*z+uRight*(s.x*uTanH*z)+uUp*(s.y*uTanV*z);}
  vec2 project(vec3 p,out float z){vec3 v=p-uEye;z=dot(v,uForward);return vec2(dot(v,uRight)/(uTanH*max(z,1e-3)),dot(v,uUp)/(uTanV*max(z,1e-3)))*0.5+0.5;}
  void main(){
   ivec2 ip=ivec2(gl_FragCoord.xy);float d=texelFetch(uSsrDepth,ip,0).r;if(d>=1.0)discard;vec2 uv=gl_FragCoord.xy/uSize;vec3 p=worldAt(uv,d);
   ivec2 lim=ivec2(uSize)-1;vec3 px=worldAt((gl_FragCoord.xy+vec2(1.0,0.0))/uSize,texelFetch(uSsrDepth,min(ip+ivec2(1,0),lim),0).r);vec3 py=worldAt((gl_FragCoord.xy+vec2(0.0,1.0))/uSize,texelFetch(uSsrDepth,min(ip+ivec2(0,1),lim),0).r);
   vec3 ng=normalize(cross(px-p,py-p));if(dot(ng,uEye-p)<0.0)ng=-ng;if(ng.z<0.95)discard;
   float open=atmOpenSky(p,ng);if(open<0.35)discard;float k=atmPuddleNoise(p.xy);float thr=mix(0.72,0.50,uAtmWet.y);
   float puddle=smoothstep(thr,thr+0.035,k)*smoothstep(0.955,0.99,ng.z)*smoothstep(0.35,0.75,open);if(puddle<=0.01)discard;
   vec2 sl=atmRipples(p.xy)*puddle;vec3 n=normalize(vec3(-sl,1.0));vec3 V=normalize(uEye-p);vec3 R=reflect(-V,n);
   float t=3.0,stepLen=5.0;vec2 hitUv=vec2(0.0);bool hit=false;float zq;
   for(int i=0;i<72;i++){vec3 q=p+R*t;vec2 quv=project(q,zq);if(zq<=uNear||quv.x<0.0||quv.y<0.0||quv.x>1.0||quv.y>1.0)break;float sd=linearDepth(textureLod(uSsrDepth,quv,0.0).r);
    if(zq>sd+0.5&&zq-sd<max(25.0,stepLen*2.0)){float a=t-stepLen,b=t;for(int j=0;j<6;j++){float m=0.5*(a+b);vec2 mu=project(p+R*m,zq);if(zq>linearDepth(textureLod(uSsrDepth,mu,0.0).r)+0.5)b=m;else a=m;}hitUv=project(p+R*b,zq);hit=true;break;}
    t+=stepLen;stepLen*=1.07;}
   if(!hit)discard;
   vec2 e=min(hitUv,1.0-hitUv);float edge=smoothstep(0.0,0.08,min(e.x,e.y))*(1.0-smoothstep(1800.0,3200.0,t));float F=0.04+0.96*pow(1.0-max(dot(n,V),0.0),5.0);
   vec3 c=textureLod(uSsrColor,hitUv,0.0).rgb*0.88;float w=clamp(puddle*edge*min(F*1.15,1.0),0.0,1.0);if(w<=0.004)discard;outColor=vec4(c,w);}
  """;
 int atmSsrProgram,ssrColorTexture,ssrFramebuffer,ssrWidth,ssrHeight;SizedInternalFormat ssrFormat;internal int LastReflectionPasses {get;private set;}
 int atmSkyProgram,atmRainProgram,atmSplashProgram,atmVao;
 internal int LastRainParticles {get;private set;}internal int LastSplashCells {get;private set;}
 int AtmProgram(string vertex,string fragment){string Source(string s)=>s.Replace("ATMOSPHERE",AtmosphereGlsl).Replace("RAIN_LIGHTS",ObjectLightGlsl+RainObjectLightGlsl);var p=Link(Source(vertex),Source(fragment));GL.UseProgram(p);var c=GL.GetUniformLocation(p,"uAtmCover");if(c>=0)GL.Uniform1(c,15);var l=GL.GetUniformLocation(p,"uAtmLamps");if(l>=0)GL.Uniform1(l,16);return p;}
 void EnsureAtmospherePrograms()
 {
  if(atmSkyProgram!=0)return;atmSkyProgram=AtmProgram(AtmSkyVertex,AtmSkyFragment);atmSsrProgram=AtmProgram(AtmSkyVertex,AtmSsrFragment);atmRainProgram=AtmProgram(AtmRainVertex,AtmRainFragment);atmSplashProgram=AtmProgram(AtmSplashVertex,AtmSplashFragment);atmVao=GL.GenVertexArray();GL.UseProgram(program);
 }
 void SetCamera(int p,CameraPose pose,int width,int height,out double pixel)
 {
  var basis=NativeStage.CameraBasis(pose);var right=System.Windows.Media.Media3D.Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var tanH=Math.Tan(pose.Fov*Math.PI/360);var tanV=tanH*height/width;pixel=2*tanH/Math.Max(1,width);
  int L(string n)=>AtmLoc(p,n);var hdr=L("uAtmHdr");if(hdr>=0)GL.Uniform1(hdr,HdrOutput?1:0);GL.Uniform3(L("uEye"),(float)pose.X,(float)pose.Y,(float)pose.Z);GL.Uniform3(L("uForward"),(float)basis.Forward.X,(float)basis.Forward.Y,(float)basis.Forward.Z);GL.Uniform3(L("uRight"),(float)right.X,(float)right.Y,(float)right.Z);GL.Uniform3(L("uUp"),(float)basis.Up.X,(float)basis.Up.Y,(float)basis.Up.Z);
  GL.Uniform1(L("uTanH"),(float)tanH);GL.Uniform1(L("uTanV"),(float)tanV);var near=L("uNear");if(near>=0)GL.Uniform1(near,1f);var far=L("uFar");if(far>=0)GL.Uniform1(far,50000f);var size=L("uSize");if(size>=0)GL.Uniform2(size,(float)width,(float)height);
 }
 // After the opaque world, before translucency: the sky fills only pixels nothing was drawn into (depth still at the far plane).
 void DrawAtmosphereSky(ReplayFrame frame,int width,int height)
 {
  EnsureAtmospherePrograms();var blend=GL.IsEnabled(EnableCap.Blend);var cull=GL.IsEnabled(EnableCap.CullFace);
  GL.UseProgram(atmSkyProgram);SetCamera(atmSkyProgram,frame.Camera,width,height,out var pixel);SetAtmosphereUniforms(atmSkyProgram,LastAtmosphere,pixel,false);
  GL.Uniform1(AtmLoc(atmSkyProgram,"uWhiteWorldAmount"),(float)(sceneComposition?.WhiteWorldAmount??0));
  GL.Disable(EnableCap.Blend);GL.Disable(EnableCap.CullFace);GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);GL.DepthMask(false);GL.BindVertexArray(atmVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);
  GL.DepthMask(true);if(blend)GL.Enable(EnableCap.Blend);if(cull)GL.Enable(EnableCap.CullFace);GL.BindVertexArray(0);GL.UseProgram(program);ResetDrawState();
 }
 // Before translucency, after the sky: puddle reflections (needs a copy of the frame's colour and depth).
 void DrawAtmosphereReflections(ReplayFrame frame,int width,int height)
 {
   if(AtmosphereInteractionActive)return;
  EnsureAtmospherePrograms();GL.GetInteger(GetPName.DrawFramebufferBinding,out var draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);
  if(!CopyDepth(draw,width,height)){GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);return;}
  var format=HdrOutput?SizedInternalFormat.Rgba32f:DeepDisplayOutput?SizedInternalFormat.Rgba16:SizedInternalFormat.Rgba8;
  if(ssrFramebuffer==0||ssrWidth!=width||ssrHeight!=height||ssrFormat!=format)
  {
   if(ssrFramebuffer!=0){GL.DeleteFramebuffer(ssrFramebuffer);GL.DeleteTexture(ssrColorTexture);}
   ssrColorTexture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,ssrColorTexture);GL.TexStorage2D(TextureTarget2d.Texture2D,1,format,width,height);ssrFormat=format;
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
   ssrFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,ssrFramebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,ssrColorTexture,0);ssrWidth=width;ssrHeight=height;
  }
  GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,ssrFramebuffer);GL.BlitFramebuffer(0,0,width,height,0,0,width,height,ClearBufferMask.ColorBufferBit,BlitFramebufferFilter.Nearest);
  GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);GL.Viewport(0,0,width,height);
  var blend=GL.IsEnabled(EnableCap.Blend);var cull=GL.IsEnabled(EnableCap.CullFace);var depth=GL.IsEnabled(EnableCap.DepthTest);
  GL.UseProgram(atmSsrProgram);SetCamera(atmSsrProgram,frame.Camera,width,height,out var pixel);SetAtmosphereUniforms(atmSsrProgram,LastAtmosphere,pixel,false);
  GL.ActiveTexture(TextureUnit.Texture17);GL.BindTexture(TextureTarget.Texture2D,ssrColorTexture);GL.ActiveTexture(TextureUnit.Texture18);GL.BindTexture(TextureTarget.Texture2D,depthCopyTexture);GL.ActiveTexture(TextureUnit.Texture0);
  GL.Uniform1(AtmLoc(atmSsrProgram,"uSsrColor"),17);GL.Uniform1(AtmLoc(atmSsrProgram,"uSsrDepth"),18);
  GL.Enable(EnableCap.Blend);GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha,BlendingFactorDest.OneMinusSrcAlpha,BlendingFactorSrc.Zero,BlendingFactorDest.One);GL.Disable(EnableCap.CullFace);GL.Disable(EnableCap.DepthTest);GL.DepthMask(false);
  GL.BindVertexArray(atmVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);LastReflectionPasses++;
  GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);if(!blend)GL.Disable(EnableCap.Blend);if(cull)GL.Enable(EnableCap.CullFace);if(depth)GL.Enable(EnableCap.DepthTest);GL.DepthMask(true);GL.BindVertexArray(0);GL.UseProgram(program);ResetDrawState();
  GL.ActiveTexture(TextureUnit.Texture17);GL.BindTexture(TextureTarget.Texture2D,0);GL.ActiveTexture(TextureUnit.Texture18);GL.BindTexture(TextureTarget.Texture2D,0);GL.ActiveTexture(TextureUnit.Texture0);
 }
 // After translucency: rain streaks and splashes, depth tested against the frame, never written to depth.
 void DrawAtmosphereRain(ReplayFrame frame,int width,int height)
 {
  var a=LastAtmosphere;if(!a.RainOn||a.Rain<=0)return;EnsureAtmospherePrograms();var blend=GL.IsEnabled(EnableCap.Blend);var cull=GL.IsEnabled(EnableCap.CullFace);
  GL.Enable(EnableCap.Blend);GL.BlendFuncSeparate(BlendingFactorSrc.One,BlendingFactorDest.OneMinusSrcAlpha,BlendingFactorSrc.Zero,BlendingFactorDest.One);GL.Disable(EnableCap.CullFace);GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);GL.DepthMask(false);GL.BindVertexArray(atmVao);
  // ---- streaks
   var cell=AtmosphereRain.CellCm(a.Rain);var half=AtmosphereRain.Half*(AtmosphereInteractionActive ? .6 : 1);var lattice=AtmosphereRain.Lattice(a,cell,frame.Camera,frame.TimeMs,half);
  GL.UseProgram(atmRainProgram);SetCamera(atmRainProgram,frame.Camera,width,height,out var pixel);SetAtmosphereUniforms(atmRainProgram,a,pixel,false);if(sceneComposition is { } settings)SetObjectLights(atmRainProgram,settings,frame.TimeMs);else GL.Uniform1(AtmLoc(atmRainProgram,"uObjectLights"),0);int R(string n)=>AtmLoc(atmRainProgram,n);
  GL.Uniform3(R("uRainBase"),lattice.Base.X,lattice.Base.Y,lattice.Base.Z);GL.Uniform3(R("uRainMove"),lattice.Move.X,lattice.Move.Y,lattice.Move.Z);GL.Uniform3(R("uRainDims"),lattice.Dims.X,lattice.Dims.Y,lattice.Dims.Z);
  GL.Uniform3(R("uRainFrac"),(float)lattice.Frac.X,(float)lattice.Frac.Y,(float)lattice.Frac.Z);GL.Uniform3(R("uRainCell"),(float)cell.X,(float)cell.Y,(float)cell.Z);GL.Uniform3(R("uRainHalf"),(float)half.X,(float)half.Y,(float)half.Z);
  GL.Uniform1(R("uRainStreak"),(float)AtmosphereRain.StreakCm(a));GL.Uniform1(R("uRainDensity"),(float)(.35+.65*a.Rain));GL.Uniform1(R("uRainPixel"),(float)pixel);
  var count=lattice.Dims.X*lattice.Dims.Y*lattice.Dims.Z;GL.DrawArraysInstanced(PrimitiveType.Triangles,0,6,count);LastRainParticles=count;
  // ---- splashes
  if(a.Splashes>0&&coverTexture!=0)
  {
    var sc=AtmosphereRain.SplashCellCm;var range=AtmosphereRain.SplashRangeCm*(AtmosphereInteractionActive ? .6 : 1);var bx=(int)Math.Floor((frame.Camera.X-range)/sc);var by=(int)Math.Floor((frame.Camera.Y-range)/sc);var n=(int)Math.Ceiling(2*range/sc)+1;
   GL.UseProgram(atmSplashProgram);SetCamera(atmSplashProgram,frame.Camera,width,height,out var spx);SetAtmosphereUniforms(atmSplashProgram,a,spx,false);int S(string m)=>AtmLoc(atmSplashProgram,m);
   GL.Uniform2(S("uSplashBase"),bx,by);GL.Uniform2(S("uSplashDims"),n,n);GL.Uniform1(S("uSplashCell"),(float)sc);GL.Uniform1(S("uSplashRange"),(float)range);GL.Uniform1(S("uSplashPeriod"),(float)AtmosphereRain.SplashPeriodS(a.Rain));GL.Uniform1(S("uSplashPixel"),(float)spx);
   GL.DrawArraysInstanced(PrimitiveType.Triangles,0,6,n*n);LastSplashCells=n*n;
  }
  else LastSplashCells=0;
  GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);if(!blend)GL.Disable(EnableCap.Blend);if(cull)GL.Enable(EnableCap.CullFace);GL.DepthMask(true);GL.BindVertexArray(0);GL.UseProgram(program);ResetDrawState();
 }
}

// The rain lattice shared by the raster streaks and the path tracer (same cells, same seeds, same window).
static class AtmosphereRain
{
 public static readonly System.Windows.Media.Media3D.Vector3D Half=new(1500,1500,900);
 public const double SplashCellCm=38,SplashRangeCm=1000;
 public static double SplashPeriodS(double rain)=>1.15-.75*Math.Clamp(rain,0,1);
 public static System.Windows.Media.Media3D.Vector3D CellCm(double rain){var c=95-50*Math.Clamp(rain,0,1);return new(c,c,c*2.2);}
 // One 1/60-second exposure, with a modest storm stretch; even the largest saved-wind storm drop is under 28 cm long.
 // Individual millimetre-sized heads and tapered tails vary in shared GLSL, without adding particles during navigation.
 public static double StreakCm(AtmosphereFrame a)=>Math.Sqrt(a.RainFallX*a.RainFallX+a.RainFallY*a.RainFallY+a.RainFallZ*a.RainFallZ)/60*(.85+.45*a.Rain);
 public readonly record struct Window((int X,int Y,int Z) Base,(int X,int Y,int Z) Move,(int X,int Y,int Z) Dims,System.Windows.Media.Media3D.Vector3D Frac);
  public static Window Lattice(AtmosphereFrame a,System.Windows.Media.Media3D.Vector3D cell,CameraPose camera,long timeMs,System.Windows.Media.Media3D.Vector3D? halfExtent=null)
 {
   var half=halfExtent??Half;
  var t=timeMs/1000d;double mx=a.RainFallX*t,my=a.RainFallY*t,mz=a.RainFallZ*t;
  long fx=(long)Math.Floor(mx/cell.X),fy=(long)Math.Floor(my/cell.Y),fz=(long)Math.Floor(mz/cell.Z);var frac=new System.Windows.Media.Media3D.Vector3D(mx-fx*cell.X,my-fy*cell.Y,mz-fz*cell.Z);
  int B(double eye,double half,double f,double c)=>(int)Math.Floor((eye-half-f)/c);
   var b=(B(camera.X,half.X,frac.X,cell.X),B(camera.Y,half.Y,frac.Y,cell.Y),B(camera.Z,half.Z,frac.Z,cell.Z));
   var d=((int)Math.Ceiling(2*half.X/cell.X)+1,(int)Math.Ceiling(2*half.Y/cell.Y)+1,(int)Math.Ceiling(2*half.Z/cell.Z)+1);
  // Whole cells moved, wrapped to 32 bits (the seed hash works on the bit pattern, so wrapping keeps it exact).
  return new(b,(unchecked((int)fx),unchecked((int)fy),unchecked((int)fz)),d,frac);
 }
}
