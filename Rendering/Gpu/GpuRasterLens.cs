using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Interactive lens/air approximation. Offline raster exports and the physical traced lens keep their own paths.
// DOF uses the tracer's aperture/focus/CoC calibration. Separate near/far colour pyramids keep a focused silhouette out of the
// blur, while filtered footprints cover the aperture continuously instead of making sixteen displaced copies of the scene.
sealed partial class GpuWorldRenderer
{
 const string RasterDepthGlsl="""
  uniform sampler2D uDepth;uniform ivec2 uRasterSize;uniform vec3 uRasterSun;uniform float uDepthA,uDepthB;
  float inverseDepth(ivec2 p){float d=texelFetch(uDepth,clamp(p,ivec2(0),uRasterSize-1),0).r;return d>=1.0?0.0:(uDepthA-(d*2.0-1.0))/uDepthB;}
  float openSun(){if(uRasterSun.z<0.0)return 1.0;vec2 uv=vec2(uRasterSun.x,1.0-uRasterSun.y);float open=0.0;
   for(int i=0;i<5;i++){vec2 d=i==0?vec2(0.0):i==1?vec2(1.0,0.0):i==2?vec2(-1.0,0.0):i==3?vec2(0.0,1.0):vec2(0.0,-1.0);ivec2 p=ivec2(uv*vec2(uRasterSize)+d*max(1.5,float(uRasterSize.y)*0.006));open+=step(0.999999,texelFetch(uDepth,clamp(p,ivec2(0),uRasterSize-1),0).r);}
   return open*0.2*uRasterSun.z;}
  """;
 const string RasterLensCommon="""
  uniform int uAutoFocus,uSkipSky,uRasterLinear;uniform sampler2D uRasterFocus;uniform float uFocus,uCocScale;
  vec3 colour(ivec2 p){return uRasterLinear!=0?texelFetch(uSrc,clamp(p,ivec2(0),uRasterSize-1),0).rgb:srcLin(p.x,uRasterSize.y-1-p.y);}
  float cocAt(ivec2 p){float focus=uAutoFocus!=0?texelFetch(uRasterFocus,ivec2(0),0).r:uFocus;return uCocScale*(1.0/max(10.0,focus)-inverseDepth(p))*float(uRasterSize.x);}
  """;
 const string RasterPrefilterFragment="""
  uniform float uSide;
  void main(){ivec2 base=ivec2(gl_FragCoord.xy)*2;vec4 sum=vec4(0.0);
   for(int y=0;y<2;y++)for(int x=0;x<2;x++){ivec2 p=min(base+ivec2(x,y),uRasterSize-1);float inv=inverseDepth(p);float coc=cocAt(p);
    float w=smoothstep(0.25,0.75,coc*uSide);if(uSkipSky!=0&&inv<=0.0)w=0.0;sum+=vec4(colour(p)*w,w);}
   outColor=sum*0.25;}
  """;
 const string RasterLensFragment="""
  uniform int uDof;uniform sampler2D uRasterNear,uRasterFar;uniform float uShaft,uScatter,uShaftRange,uTanH,uTanV;uniform vec3 uAirTint;
  uniform int uVolShaft;uniform sampler2D uVolShadow;uniform vec3 uVolEye,uVolForward,uVolRight,uVolUp,uVolCenter,uVolSRight,uVolSUp,uVolSForward,uVolToward;uniform float uVolHalf,uVolDepth,uVolGain;
  // Sun rays through the air: march the view ray against the sun shadow map, so beams show from any angle where sunlit air is in view.
  vec3 volumetricShafts(ivec2 p,float inv,inout vec3 c){
   vec2 ndc=(vec2(p)+0.5)/vec2(uRasterSize)*2.0-1.0;vec3 dir=normalize(uVolForward+uVolRight*(ndc.x*uTanH)+uVolUp*(ndc.y*uTanV));
   float len=min(inv>0.0?1.0/inv/max(dot(dir,uVolForward),0.05):uShaftRange,uShaftRange);float k=uShaft*0.00002;float fog=1.0-exp(-k*len);if(inv>0.0)c*=1.0-fog;
   float jitter=fract(52.9829189*fract(dot(vec2(p),vec2(0.06711056,0.00583715))));float lit=0.0;const int N=40;
   for(int i=0;i<N;i++){float t=(float(i)+jitter)/float(N)*len;vec3 d=uVolEye+dir*t-uVolCenter;vec2 uv=vec2(dot(d,uVolSRight),dot(d,uVolSUp))/uVolHalf*0.5+0.5;float z=dot(d,uVolSForward)/uVolDepth*0.5+0.5;
    lit+=uv.x<0.0||uv.y<0.0||uv.x>1.0||uv.y>1.0||z>1.0?1.0:(z-0.0004<=texture(uVolShadow,uv).r?1.0:0.0);}
   lit/=float(N);float g=uScatter;float mu=dot(dir,uVolToward);float phase=(1.0-g*g)/(12.5663706*pow(max(0.001,1.0+g*g-2.0*g*mu),1.5));
   return uAirTint*fog*lit*phase*uVolGain;}
  vec3 encodeRaster(vec3 c){c=clamp(c,0.0,1.0);return mix(c*12.92,1.055*pow(c,vec3(1.0/2.4))-0.055,step(vec3(0.0031308),c));}
  void main(){ivec2 p=ivec2(gl_FragCoord.xy);vec4 original=texelFetch(uSrc,p,0);float inv=inverseDepth(p);vec3 c=colour(p);
   if(uSkipSky!=0&&inv<=0.0){outColor=original;return;}
   if(uDof!=0){float coc=cocAt(p);float radius=min(abs(coc),32.0*float(uRasterSize.y)/360.0);
    if(radius>0.5){vec4 sum=vec4(0.0);float lod=max(0.0,log2(max(radius*0.175,1.0)));
     for(int k=0;k<16;k++){float a=float(k)*2.39996323;float r=sqrt((float(k)+0.5)/16.0);vec2 q=(vec2(p)+0.5+vec2(cos(a),sin(a))*r*radius)/vec2(uRasterSize);
      sum+=coc<0.0?textureLod(uRasterNear,q,lod):textureLod(uRasterFar,q,lod);
     }
     if(sum.a>0.00001)c=mix(c,sum.rgb/sum.a,smoothstep(0.5,1.5,radius));
    }
   }
   if(uShaft>0.0&&uVolShaft!=0)c+=volumetricShafts(p,inv,c);
   else if(uShaft>0.0){float distance=inv>0.0?min(1.0/inv,uShaftRange):uShaftRange;float fog=1.0-exp(-uShaft*distance*0.00002);
    // The same medium that scatters sunlight also extinguishes a surface behind it, including pixels with a hidden sun.
    // Match the tracer's hit-segment coefficient; this live approximation works after tonemapping, in linearized display.
    if(inv>0.0)c*=1.0-fog;float visibility=uRasterSun.z>0.0?openSun():0.0;
    if(visibility>0.0){vec2 uv=(vec2(p)+0.5)/vec2(uRasterSize);vec2 sun=vec2(uRasterSun.x,1.0-uRasterSun.y);float transmission=0.0;
     for(int k=0;k<12;k++){float t=(float(k)+0.5)/12.0;ivec2 q=clamp(ivec2(mix(uv,sun,t)*vec2(uRasterSize)),ivec2(0),uRasterSize-1);float d=texelFetch(uDepth,q,0).r;transmission+=step(0.999999,d)*(1.0-0.5*t);}
     vec2 n=uv*2.0-1.0;vec3 ray=normalize(vec3(1.0,n.x*uTanH,n.y*uTanV));vec2 sn=sun*2.0-1.0;vec3 light=normalize(vec3(1.0,sn.x*uTanH,sn.y*uTanV));float mu=dot(ray,light);float g=uScatter;
     float phase=(1.0-g*g)/pow(max(0.03,1.0+g*g-2.0*g*mu),1.5);phase=min(phase,8.0);
     c+=uAirTint*fog*(0.12+0.18*phase)*(transmission/9.0)*visibility;
    }
   }
   outColor=vec4(uRasterLinear!=0?c:encodeRaster(c),original.a);
  }
  """;
 const string RasterFocusFragment="""
  void main(){float inv=inverseDepth(uRasterSize/2);outColor=vec4(inv>0.0?max(10.0,1.0/inv):1000.0,0.0,0.0,1.0);}
  """;
 bool rasterWorldDepthReady,rasterFocusReady,rasterViewmodelDepthReady;double? rasterFocusCm;// the frame's focus unless it is read from the depth buffer
 // The main sun shadow map as last bound (BindShadowMap), for the raster sun-ray march.
 (Point3D Center,Vector3D Right,Vector3D Up,Vector3D Forward)? lensShadow;
 // Visible sun rays: in-scattered light is lifted over the medium's extinction as Light shafts rises above 1, in raster and tracer alike.
 // At the default amount (1) and below the gain is 1, so existing renders keep their look; amount 3 lifts beams 16x (MVM_SHAFT_GAIN overrides).
 internal static double ShaftGain(double amount)=>double.TryParse(Environment.GetEnvironmentVariable("MVM_SHAFT_GAIN"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var g)?g:amount<=1?1:1+(amount-1)*7.5;
 int rasterViewmodelDepthTexture,rasterViewmodelDepthFramebuffer,rasterViewmodelDepthWidth,rasterViewmodelDepthHeight;SizedInternalFormat rasterViewmodelDepthFormat;

 internal void ReleaseRasterLensTargets()
 {
  foreach(var target in fxTargets.Values)
  {
   if(target.Framebuffer!=0)GL.DeleteFramebuffer(target.Framebuffer);
   if(target.Texture!=0)GL.DeleteTexture(target.Texture);
  }
  fxTargets.Clear();
  if(depthCopyFramebuffer!=0){GL.DeleteFramebuffer(depthCopyFramebuffer);depthCopyFramebuffer=0;}
  if(depthCopyTexture!=0){GL.DeleteTexture(depthCopyTexture);depthCopyTexture=0;}
  depthCopyWidth=depthCopyHeight=0;
  if(rasterViewmodelDepthFramebuffer!=0){GL.DeleteFramebuffer(rasterViewmodelDepthFramebuffer);rasterViewmodelDepthFramebuffer=0;}
  if(rasterViewmodelDepthTexture!=0){GL.DeleteTexture(rasterViewmodelDepthTexture);rasterViewmodelDepthTexture=0;}
  rasterViewmodelDepthWidth=rasterViewmodelDepthHeight=0;
  rasterWorldDepthReady=rasterFocusReady=rasterViewmodelDepthReady=focusDepthReady=false;
 }

 void RasterDepthUniforms(int program,int width,int height,int texture,double near,double far,LookSun sun)
 {
  GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,texture);GL.Uniform1(GL.GetUniformLocation(program,"uDepth"),1);GL.Uniform2(GL.GetUniformLocation(program,"uRasterSize"),width,height);GL.Uniform3(GL.GetUniformLocation(program,"uRasterSun"),sun.U,sun.V,sun.Visibility);
  GL.Uniform1(GL.GetUniformLocation(program,"uDepthA"),(float)((far+near)/(far-near)));GL.Uniform1(GL.GetUniformLocation(program,"uDepthB"),(float)(2*far*near/(far-near)));GL.ActiveTexture(TextureUnit.Texture0);
 }
 void RasterFocusUniforms(int program,CompositionSettings s)
 {
  GL.Uniform1(GL.GetUniformLocation(program,"uAutoFocus"),s.AutoFocus&&rasterFocusReady?1:0);GL.Uniform1(GL.GetUniformLocation(program,"uFocus"),(float)Math.Max(10,s.FocusDistanceCm));
  GL.ActiveTexture(TextureUnit.Texture2);GL.BindTexture(TextureTarget.Texture2D,rasterFocusReady?fxTargets["raster-focus"].Texture:0);GL.Uniform1(GL.GetUniformLocation(program,"uRasterFocus"),2);GL.ActiveTexture(TextureUnit.Texture0);
 }
 // A dedicated source copy retains 16-bit display precision and unbounded scene-linear radiance for raster exports.
 int RasterColourCopy(int draw,int width,int height,FrameDepth depth)
 {
  var format=depth==FrameDepth.SceneLinear?PixelInternalFormat.Rgba16f:depth==FrameDepth.Display16?PixelInternalFormat.Rgba16:PixelInternalFormat.Rgba8;
  var target=Target("raster-source-"+depth,width,height,format);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,target.Framebuffer);
  GL.BlitFramebuffer(0,0,width,height,0,0,width,height,ClearBufferMask.ColorBufferBit,BlitFramebufferFilter.Nearest);return target.Texture;
 }
 void RasterSourceUniforms(int program,int width,int height,int source,FrameDepth depth)
 {
  GL.UseProgram(program);GL.Uniform1(GL.GetUniformLocation(program,"uDeepInput"),depth==FrameDepth.Display16?1:0);GL.Uniform1(GL.GetUniformLocation(program,"uRasterLinear"),depth==FrameDepth.SceneLinear?1:0);
  GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,source);GL.Uniform1(GL.GetUniformLocation(program,"uSrc"),0);GL.Uniform2(GL.GetUniformLocation(program,"uSrcSize"),width,height);
 }
 void RasterLensUniforms(int program,int width,int height,int source,int depthTexture,CameraPose camera,CompositionSettings s,FrameDepth depth,double near,double far,LookSun sun,bool skipSky)
 {
  RasterSourceUniforms(program,width,height,source,depth);RasterDepthUniforms(program,width,height,depthTexture,near,far,sun);RasterFocusUniforms(program,s);
  GL.Uniform1(GL.GetUniformLocation(program,"uSkipSky"),skipSky?1:0);GL.Uniform1(GL.GetUniformLocation(program,"uCocScale"),(float)(LookLens.ApertureRadiusCm(camera.Fov,s.ApertureFStop,s.BlurStrength)/(2*Math.Tan(camera.Fov*Math.PI/360))));
 }
 (int Near,int Far) RasterBlurPyramids(int width,int height,int source,int depthTexture,CameraPose camera,CompositionSettings s,FrameDepth depth,double near,double far,LookSun sun,bool skipSky)
 {
  var result=new int[2];var program=FxProgram("raster-prefilter",RasterDepthGlsl+RasterLensCommon+RasterPrefilterFragment);
  for(var side=0;side<2;side++)
  {
   var target=Target(side==0?"raster-near":"raster-far",(width+1)/2,(height+1)/2,PixelInternalFormat.Rgba16f);
   RasterLensUniforms(program,width,height,source,depthTexture,camera,s,depth,near,far,sun,skipSky);GL.Uniform1(GL.GetUniformLocation(program,"uSide"),side==0?-1f:1f);Pass(program,target);
   GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,target.Texture);GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);result[side]=target.Texture;
  }
  return(result[0],result[1]);
 }
 void RasterPyramidUniforms(int program,(int Near,int Far) maps)
 {
  GL.ActiveTexture(TextureUnit.Texture3);GL.BindTexture(TextureTarget.Texture2D,maps.Near);GL.Uniform1(GL.GetUniformLocation(program,"uRasterNear"),3);
  GL.ActiveTexture(TextureUnit.Texture4);GL.BindTexture(TextureTarget.Texture2D,maps.Far);GL.Uniform1(GL.GetUniformLocation(program,"uRasterFar"),4);GL.ActiveTexture(TextureUnit.Texture0);
 }
 // The gun has another projection and its own copy; swapping only this cache around the existing format-matched depth blit keeps
 // the world copy alive for DrawFocusAid. No GPU depth values are read by the CPU.
 int CopyRasterViewmodelDepth(int draw,int width,int height)
 {
  var world=(depthCopyTexture,depthCopyFramebuffer,depthCopyWidth,depthCopyHeight,depthCopyFormat,depthCopyError);
  (depthCopyTexture,depthCopyFramebuffer,depthCopyWidth,depthCopyHeight,depthCopyFormat)=(rasterViewmodelDepthTexture,rasterViewmodelDepthFramebuffer,rasterViewmodelDepthWidth,rasterViewmodelDepthHeight,rasterViewmodelDepthFormat);
  try
  {
   var ok=CopyDepth(draw,width,height);(rasterViewmodelDepthTexture,rasterViewmodelDepthFramebuffer,rasterViewmodelDepthWidth,rasterViewmodelDepthHeight,rasterViewmodelDepthFormat)=(depthCopyTexture,depthCopyFramebuffer,depthCopyWidth,depthCopyHeight,depthCopyFormat);return ok?depthCopyTexture:0;
  }
  finally{(depthCopyTexture,depthCopyFramebuffer,depthCopyWidth,depthCopyHeight,depthCopyFormat,depthCopyError)=world;}
 }
 const string RasterDustVertex="""
  #version 410 core
  uniform vec3 uEye,uForward,uRight,uUp,uAirTint;uniform float uTanH,uTanV,uDustRange,uDustCell,uDustRadius,uDustAmount,uDustGain,uDustTime,uDustRate;uniform vec3 uDustFlow;
  uniform ivec3 uDustBase;
  DEPTH
  ATMOSPHERE
  out vec2 vCorner;out vec3 vTint;out float vDepth,vGain;
  uint hashDust(uint x){x^=x>>16u;x*=0x7feb352du;x^=x>>15u;x*=0x846ca68bu;x^=x>>16u;return x;}
  float randomDust(uint x){return float(hashDust(x)>>8u)*(1.0/16777216.0);}
  void main(){int i=gl_InstanceID;ivec3 cell=uDustBase+ivec3(i%21,(i/21)%21,i/(21*21));uint h=hashDust(uint(cell.x)*73856093u^uint(cell.y)*19349663u^uint(cell.z)*83492791u);
   vec3 jitter=vec3(randomDust(h),randomDust(h+1u),randomDust(h+2u));vec3 drift=vec3(sin(uDustTime*uDustRate*0.3+randomDust(h+7u)*6.28)*8.0,cos(uDustTime*uDustRate*0.23+randomDust(h+8u)*6.28)*8.0,uDustTime*2.0)+uDustFlow;
   vec3 position=(vec3(cell)+jitter)*uDustCell+drift;vec3 delta=position-uEye;float dist=length(delta);float z=dot(delta,uForward);float visible=atmOpenSky(position,vec3(0.0,0.0,1.0));
   float keep=step(randomDust(h+3u),clamp(uDustAmount*0.22,0.0,1.0))*smoothstep(50.0,100.0,dist)*(1.0-smoothstep(uDustRange*0.7,uDustRange,dist));
   vec2 corner=vec2(gl_VertexID==1||gl_VertexID==2||gl_VertexID==4?1.0:-1.0,gl_VertexID==2||gl_VertexID==4||gl_VertexID==5?1.0:-1.0);
   // NDC spans two units across the viewport: 2*z*tanV/height world units make one screen pixel.
   // Keep physical size variation, then give distant preview motes a readable 0.85-pixel radius floor.
   float physicalSize=uDustRadius*(0.65+randomDust(h+4u)*0.7);float pixelFloor=2.0*z*uTanV/float(uRasterSize.y)*0.85;
   float size=max(physicalSize,pixelFloor);vec3 world=delta+uRight*corner.x*size+uUp*corner.y*size;
   gl_Position=z<=1.0||keep<=0.0||visible<=0.0?vec4(2.0,2.0,2.0,1.0):vec4(dot(world,uRight)/uTanH,dot(world,uUp)/uTanV,(50001.0/49999.0)*z-100000.0/49999.0,z);
   vCorner=corner;vDepth=z;vTint=uAirTint;vGain=keep*visible*uDustGain*0.11;
  }
  """;
 const string RasterDustFragment="""
  #version 410 core
  DEPTH
  in vec2 vCorner;in vec3 vTint;in float vDepth,vGain;out vec4 outColor;
  void main(){float r2=dot(vCorner,vCorner);if(r2>1.0)discard;float inv=inverseDepth(ivec2(gl_FragCoord.xy));if(inv>0.0&&vDepth>1.0/inv+0.1)discard;
   float light=(1.0-r2)*(1.0-r2)*vGain;outColor=vec4(vTint*light,0.0);}
  """;

 int RasterDustProgram()
 {
  if(fxPrograms.TryGetValue("raster-dust",out var program))return program;
  var vertex=Compile(ShaderType.VertexShader,RasterDustVertex.Replace("DEPTH",RasterDepthGlsl,StringComparison.Ordinal).Replace("ATMOSPHERE",AtmosphereGlsl,StringComparison.Ordinal));var fragment=Compile(ShaderType.FragmentShader,RasterDustFragment.Replace("DEPTH",RasterDepthGlsl,StringComparison.Ordinal));
  program=GL.CreateProgram();GL.AttachShader(program,vertex);GL.AttachShader(program,fragment);GL.LinkProgram(program);GL.GetProgram(program,GetProgramParameterName.LinkStatus,out var linked);GL.DeleteShader(vertex);GL.DeleteShader(fragment);
  if(linked==0)throw new InvalidOperationException("OpenGL raster dust rejected: "+GL.GetProgramInfoLog(program));if(fxVao==0)fxVao=GL.GenVertexArray();fxPrograms["raster-dust"]=program;return program;
 }

 // Must run on the WORLD framebuffer before DrawViewmodel clears depth, and before final composition/grain.
 // GPU depth is sampled directly; a one-pixel GPU pass caches world autofocus before the gun clears the world depth.
 public void ApplyRasterLens(int width,int height,CameraPose camera,CompositionSettings s,long timeMs,bool forExport=false,FrameDepth depth=FrameDepth.Display8)
 {
  rasterWorldDepthReady=rasterFocusReady=rasterViewmodelDepthReady=false;if(width<=0||height<=0)return;s.Validate();s=FocusTracking.Apply(s,camera,timeMs);rasterFocusCm=s.AutoFocus?null:s.FocusDistanceCm;var dof=(forExport||s.PreviewEnabled)&&s.DepthOfField;var fog=s.CustomFog?(s.FogEnabled?s.FogDensity:0):1;
  var hasLight=!realmLightingForFrame&&(s.CustomLighting||sourceLight is not null);var sunStrength=s.CustomLighting?s.SunIntensity:1;
  var projected=hasLight?LookLens.Project(camera,-EnvironmentSunDirection(s,sourceLight?.SunDirectionNative??new Vector3D(0,0,-1)),width,height):null;
  var volumetric=hasLight&&lensShadow is not null&&Environment.GetEnvironmentVariable("MVM_RASTER_SHAFTS_SCREEN")!="1";
  var shafts=hasLight&&(projected is not null||volumetric)&&s.ShaftAmount>0&&fog>0;var dust=hasLight&&s.DustAmount>0&&s.DustBrightness>0&&sunStrength>0;
  if(!dof&&!shafts&&!dust)return;
  Guarded(width,height,draw=>
  {
   if(!CopyDepth(draw,width,height))return;rasterWorldDepthReady=true;
   var tanH=Math.Tan(camera.Fov*Math.PI/360);var tanV=tanH*height/width;
   var sun=projected is { } uv?new LookSun(uv.U,uv.V,LookLens.EdgeFade(uv.U,uv.V)):new LookSun(0,0,-1);var tint=EnvironmentSunTint(s);
   if(dof&&s.AutoFocus)
   {
    var focusTarget=Target("raster-focus",1,1);var focusProgram=FxProgram("raster-focus",RasterDepthGlsl+RasterFocusFragment);GL.UseProgram(focusProgram);RasterDepthUniforms(focusProgram,width,height,depthCopyTexture,1,50000,sun);Pass(focusProgram,focusTarget);rasterFocusReady=true;
   }
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,draw);GL.Viewport(0,0,width,height);
   if(dof||shafts)
   {
    var source=RasterColourCopy(draw,width,height,depth);var maps=dof?RasterBlurPyramids(width,height,source,depthCopyTexture,camera,s,depth,1,50000,sun,false):(0,0);
    GL.BindFramebuffer(FramebufferTarget.Framebuffer,draw);GL.Viewport(0,0,width,height);
    var program=FxProgram("raster-lens",RasterDepthGlsl+RasterLensCommon+RasterLensFragment);RasterLensUniforms(program,width,height,source,depthCopyTexture,camera,s,depth,1,50000,sun,false);RasterPyramidUniforms(program,maps);int U(string n)=>GL.GetUniformLocation(program,n);
    GL.Uniform1(U("uDof"),dof?1:0);
    GL.Uniform1(U("uShaft"),shafts?(float)(s.ShaftAmount*fog):0);GL.Uniform1(U("uScatter"),(float)s.ShaftScatter);GL.Uniform1(U("uShaftRange"),(float)(s.ShaftRangeM*100));GL.Uniform1(U("uTanH"),(float)tanH);GL.Uniform1(U("uTanV"),(float)tanV);GL.Uniform3(U("uAirTint"),(float)(tint.R*sunStrength),(float)(tint.G*sunStrength),(float)(tint.B*sunStrength));
    GL.Uniform1(U("uVolShaft"),shafts&&volumetric?1:0);
    if(shafts&&volumetric&&lensShadow is { } ls)
    {
     var basis=NativeStage.CameraBasis(camera);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var toward=-EnvironmentSunDirection(s,sourceLight?.SunDirectionNative??new Vector3D(0,0,-1));toward.Normalize();
     void V(string n,Vector3D v)=>GL.Uniform3(U(n),(float)v.X,(float)v.Y,(float)v.Z);
     V("uVolEye",new(camera.X,camera.Y,camera.Z));V("uVolForward",basis.Forward);V("uVolRight",right);V("uVolUp",basis.Up);V("uVolCenter",(Vector3D)ls.Center);V("uVolSRight",ls.Right);V("uVolSUp",ls.Up);V("uVolSForward",ls.Forward);V("uVolToward",toward);
     GL.Uniform1(U("uVolHalf"),(float)ShadowHalfCm);GL.Uniform1(U("uVolDepth"),(float)ShadowDepthCm);GL.Uniform1(U("uVolGain"),(float)ShaftGain(s.ShaftAmount));
     GL.ActiveTexture(TextureUnit.Texture13);GL.BindTexture(TextureTarget.Texture2D,shadowTexture);GL.ActiveTexture(TextureUnit.Texture0);GL.Uniform1(U("uVolShadow"),13);
    }
    GL.BindVertexArray(fxVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);
   }
   if(dust)
   {
    // Dust lighting is tied to world shelter, so panning the sun beyond the screen cannot switch the entire field on or off.
    EnsureCoverMap(camera);GL.Disable(EnableCap.DepthTest);GL.DepthMask(false);GL.ActiveTexture(TextureUnit.Texture15);GL.GetInteger(GetPName.TextureBinding2D,out var priorCover);GL.ActiveTexture(TextureUnit.Texture16);GL.GetInteger(GetPName.TextureBinding3D,out var priorLamps);GL.ActiveTexture(TextureUnit.Texture0);
    try
    {
    var program=RasterDustProgram();GL.UseProgram(program);RasterDepthUniforms(program,width,height,depthCopyTexture,1,50000,sun);SetAtmosphereUniforms(program,LastAtmosphere,2*tanH/Math.Max(1,width),false);
    GL.ActiveTexture(TextureUnit.Texture15);GL.BindTexture(TextureTarget.Texture2D,coverTexture);GL.ActiveTexture(TextureUnit.Texture0);GL.Uniform1(AtmLoc(program,"uAtmCoverOn"),coverTexture!=0?1:0);int U(string n)=>GL.GetUniformLocation(program,n);var basis=NativeStage.CameraBasis(camera);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();
    void V(string n,Vector3D v)=>GL.Uniform3(U(n),(float)v.X,(float)v.Y,(float)v.Z);
    V("uEye",new(camera.X,camera.Y,camera.Z));V("uForward",basis.Forward);V("uRight",right);V("uUp",basis.Up);GL.Uniform1(U("uTanH"),(float)tanH);GL.Uniform1(U("uTanV"),(float)tanV);
    var range=s.DustRangeM*100;var cell=range/10;var time=timeMs/1000d%10000;var flow=s.DustFlowAt(time);GL.Uniform3(U("uDustFlow"),(float)flow.X,(float)flow.Y,(float)flow.Z);GL.Uniform1(U("uDustRate"),(float)s.DustSwayRate);GL.Uniform3(U("uDustBase"),(int)Math.Floor((camera.X-flow.X)/cell)-10,(int)Math.Floor((camera.Y-flow.Y)/cell)-10,(int)Math.Floor((camera.Z-flow.Z-time*2)/cell)-10);
    GL.Uniform1(U("uDustRange"),(float)range);GL.Uniform1(U("uDustCell"),(float)cell);GL.Uniform1(U("uDustRadius"),(float)(s.DustSizeMm/20));GL.Uniform1(U("uDustAmount"),(float)s.DustAmount);GL.Uniform1(U("uDustGain"),(float)(s.DustBrightness*sunStrength));GL.Uniform1(U("uDustTime"),(float)time);GL.Uniform3(U("uAirTint"),(float)tint.R,(float)tint.G,(float)tint.B);
    var blend=CaptureBlendState();
    try{GL.Enable(EnableCap.Blend);GL.BlendEquation(BlendEquationMode.FuncAdd);GL.BlendFunc(BlendingFactor.One,BlendingFactor.One);GL.BindVertexArray(fxVao);GL.DrawArraysInstanced(PrimitiveType.Triangles,0,6,21*21*21);}
    finally{blend.Restore();}
    }
    finally{GL.ActiveTexture(TextureUnit.Texture15);GL.BindTexture(TextureTarget.Texture2D,priorCover);GL.ActiveTexture(TextureUnit.Texture16);GL.BindTexture(TextureTarget.Texture3D,priorLamps);GL.ActiveTexture(TextureUnit.Texture0);}
   }
  },copyColour:false);
 }
 // SetTraceDynamics changes only the viewmodel's lateral coordinates to preserve its own FOV; forward depth stays in cm.
 // Its CoC therefore uses the same WORLD camera aperture/tanH as the tracer, with only its depth projection decoded differently.
 public void ApplyRasterViewmodelLens(int width,int height,CameraPose camera,CompositionSettings s,bool forExport=false,FrameDepth depth=FrameDepth.Display8)
 {
  if(width<=0||height<=0||(!forExport&&!s.PreviewEnabled)||!s.DepthOfField||!rasterWorldDepthReady)return;if(rasterFocusCm is { } worldFocus)s=s with{AutoFocus=false,FocusDistanceCm=worldFocus};
  Guarded(width,height,draw=>
  {
   var depthTexture=CopyRasterViewmodelDepth(draw,width,height);if(depthTexture==0)return;rasterViewmodelDepthReady=true;var source=RasterColourCopy(draw,width,height,depth);var sun=new LookSun(0,0,-1);
   var maps=RasterBlurPyramids(width,height,source,depthTexture,camera,s,depth,.05,1000,sun,true);GL.BindFramebuffer(FramebufferTarget.Framebuffer,draw);GL.Viewport(0,0,width,height);
   var program=FxProgram("raster-lens",RasterDepthGlsl+RasterLensCommon+RasterLensFragment);RasterLensUniforms(program,width,height,source,depthTexture,camera,s,depth,.05,1000,sun,true);RasterPyramidUniforms(program,maps);int U(string n)=>GL.GetUniformLocation(program,n);
   GL.Uniform1(U("uDof"),1);GL.Uniform1(U("uShaft"),0f);GL.BindVertexArray(fxVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);
  },copyColour:false);
 }
 // Aids still describe the visible weapon when the Look preview itself is hidden.
 internal void CaptureViewmodelFocusDepth(int width,int height,int mode,CompositionSettings s)
 {
  if(mode<=0||!s.DepthOfField||rasterViewmodelDepthReady||width<=0||height<=0)return;
  Guarded(width,height,draw=>rasterViewmodelDepthReady=CopyRasterViewmodelDepth(draw,width,height)!=0,copyColour:false);
 }
 // One explicit focus pick only: render the exact shown model/FOV to a tiny private depth target. A pixel-area median avoids
 // bias toward heavily tessellated gun ornaments, and works in Rendered mode without relying on a stale raster frame.
 internal double? PickViewmodelFocusCm(Model3D? model,double horizontalFov,CameraPose camera)
 {
  if(model is null)return null;const int width=256,height=144;double? result=null;
  Guarded(width,height,_=>
  {
   var target=Target("focus-gun-pick",width,height,PixelInternalFormat.Rgba8);var depth=GL.GenRenderbuffer();GL.GetInteger(GetPName.RenderbufferBinding,out var priorRenderbuffer);GL.GetDouble(GetPName.DepthClearValue,out double priorClear);
   try
   {
    GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,depth);GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.DepthComponent24,width,height);GL.BindFramebuffer(FramebufferTarget.Framebuffer,target.Framebuffer);GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,RenderbufferTarget.Renderbuffer,depth);
    if(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)!=FramebufferErrorCode.FramebufferComplete)return;
    GL.Viewport(0,0,width,height);GL.ClearDepth(1);GL.DepthMask(true);GL.DepthFunc(DepthFunction.Lequal);GL.Enable(EnableCap.DepthTest);GL.ColorMask(false,false,false,false);
    if(!DrawViewmodel(model,horizontalFov,width,height,camera))return;var pixels=new float[width*height];GL.ReadPixels(0,0,width,height,OpenTK.Graphics.OpenGL4.PixelFormat.DepthComponent,PixelType.Float,pixels);
    var visible=new List<double>();foreach(var value in pixels)if(value<1){var cm=100d/(1000.05-(value*2d-1)*999.95);if(double.IsFinite(cm)&&cm>=10&&cm<=100000)visible.Add(cm);}
    if(visible.Count<8)return;visible.Sort();var middle=visible.Count/2;result=visible.Count%2==0?(visible[middle-1]+visible[middle])*.5:visible[middle];
   }
   finally{GL.ColorMask(true,true,true,true);GL.ClearDepth(priorClear);GL.BindFramebuffer(FramebufferTarget.Framebuffer,target.Framebuffer);GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,RenderbufferTarget.Renderbuffer,0);GL.DeleteRenderbuffer(depth);GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,priorRenderbuffer);}
  },copyColour:false);
  return result;
 }
}
