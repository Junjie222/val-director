using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;

namespace ValorantMvm;

// GPU-accelerated 2x downsample blit and linear-light multi-subframe motion blur accumulation.
// Avoids N CPU readbacks, N WPF vsync round-trips, and single-threaded CPU downsampling.
sealed partial class GpuWorldRenderer
{
 int mbAccumProgram,mbResolveProgram,mbVao;
 int mbAccumSourceLoc,mbAccumLinearLoc,mbResolveAccumLoc,mbResolveInvCountLoc,mbResolveLinearLoc;
 int mbAccumFbo,mbAccumTex,mbScratchFbo,mbScratchTex,mbResolveFbo,mbResolveTex;
 int mbWidth,mbHeight,mbResolveWidth,mbResolveHeight;FrameDepth mbDepth,mbResolveDepth;

 const string MotionBlurVertex="""
  #version 410 core
  void main(){vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);gl_Position=vec4(p*2.0-1.0,0.0,1.0);}
  """;

 const string MotionBlurAccumFragment="""
  #version 410 core
  uniform sampler2D uSource;
  uniform int uLinearInput;
  out vec4 outColor;
  vec3 toLinear(vec3 c){return mix(c/12.92,pow((c+0.055)/1.055,vec3(2.4)),step(vec3(0.04045),c));}
  void main(){
   vec4 s=texelFetch(uSource,ivec2(gl_FragCoord.xy),0);
   vec3 rgb=uLinearInput!=0?s.rgb:toLinear(clamp(s.rgb,0.0,1.0));
   outColor=vec4(rgb,s.a);
  }
  """;

 const string MotionBlurResolveFragment="""
  #version 410 core
  uniform sampler2D uAccum;
  uniform float uInvCount;
  uniform int uLinearOutput;
  out vec4 outColor;
  vec3 toSrgb(vec3 c){c=clamp(c,0.0,1.0);return mix(c*12.92,1.055*pow(c,vec3(1.0/2.4))-0.055,step(vec3(0.0031308),c));}
  void main(){
   vec4 a=texelFetch(uAccum,ivec2(gl_FragCoord.xy),0)*uInvCount;
   vec3 rgb=uLinearOutput!=0?a.rgb:toSrgb(a.rgb);
   outColor=vec4(rgb,uLinearOutput!=0?a.a:clamp(a.a,0.0,1.0));
  }
  """;

 static (PixelInternalFormat Internal,PixelType Type) MotionBlurFormat(FrameDepth depth)=>depth switch
 {
  FrameDepth.SceneLinear=>(PixelInternalFormat.Rgba16f,PixelType.Float),
  FrameDepth.Display16=>(PixelInternalFormat.Rgba16,PixelType.UnsignedShort),
  _ =>(PixelInternalFormat.Rgba8,PixelType.UnsignedByte)
 };

 static (int fbo,int tex) MakeMotionBlurTarget(int width,int height,PixelInternalFormat internalFmt,PixelType type)
 {
  var tex=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,tex);
  GL.TexImage2D(TextureTarget.Texture2D,0,internalFmt,width,height,0,GlPixelFormat.Rgba,type,IntPtr.Zero);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
  var fbo=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,fbo);
  GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,tex,0);
  if(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)!=FramebufferErrorCode.FramebufferComplete)
  {
   GL.DeleteFramebuffer(fbo);GL.DeleteTexture(tex);
   throw new InvalidOperationException("OpenGL motion-blur framebuffer is incomplete.");
  }
  return(fbo,tex);
 }

 void EnsureMotionBlurResolveTarget(int width,int height,FrameDepth depth)
 {
  if(mbResolveFbo!=0&&mbResolveWidth==width&&mbResolveHeight==height&&mbResolveDepth==depth)return;
  if(mbResolveFbo!=0){GL.DeleteFramebuffer(mbResolveFbo);GL.DeleteTexture(mbResolveTex);mbResolveFbo=mbResolveTex=0;}
  var (fmt,pxType)=MotionBlurFormat(depth);
  (mbResolveFbo,mbResolveTex)=MakeMotionBlurTarget(width,height,fmt,pxType);
  mbResolveWidth=width;mbResolveHeight=height;mbResolveDepth=depth;
 }

 void EnsureMotionBlurResources(int width,int height,FrameDepth depth)
 {
  if(mbAccumProgram==0)
  {
   int Build(string frag)
   {
    var v=Compile(ShaderType.VertexShader,MotionBlurVertex);
    var f=Compile(ShaderType.FragmentShader,frag);
    var p=GL.CreateProgram();GL.AttachShader(p,v);GL.AttachShader(p,f);GL.LinkProgram(p);
    GL.GetProgram(p,GetProgramParameterName.LinkStatus,out var ok);GL.DeleteShader(v);GL.DeleteShader(f);
    if(ok==0)throw new InvalidOperationException("OpenGL motion-blur program rejected: "+GL.GetProgramInfoLog(p));
    return p;
   }
   mbAccumProgram=Build(MotionBlurAccumFragment);
   mbResolveProgram=Build(MotionBlurResolveFragment);
   mbAccumSourceLoc=GL.GetUniformLocation(mbAccumProgram,"uSource");
   mbAccumLinearLoc=GL.GetUniformLocation(mbAccumProgram,"uLinearInput");
   mbResolveAccumLoc=GL.GetUniformLocation(mbResolveProgram,"uAccum");
   mbResolveInvCountLoc=GL.GetUniformLocation(mbResolveProgram,"uInvCount");
   mbResolveLinearLoc=GL.GetUniformLocation(mbResolveProgram,"uLinearOutput");
   mbVao=GL.GenVertexArray();
  }
  EnsureMotionBlurResolveTarget(width,height,depth);
  if(mbAccumFbo!=0&&mbWidth==width&&mbHeight==height&&mbDepth==depth)return;
  if(mbAccumFbo!=0){GL.DeleteFramebuffer(mbAccumFbo);GL.DeleteTexture(mbAccumTex);mbAccumFbo=mbAccumTex=0;}
  if(mbScratchFbo!=0){GL.DeleteFramebuffer(mbScratchFbo);GL.DeleteTexture(mbScratchTex);mbScratchFbo=mbScratchTex=0;}
  var (fmt,pxType)=MotionBlurFormat(depth);
  (mbAccumFbo,mbAccumTex)=MakeMotionBlurTarget(width,height,PixelInternalFormat.Rgba32f,PixelType.Float);
  (mbScratchFbo,mbScratchTex)=MakeMotionBlurTarget(width,height,fmt,pxType);
  mbWidth=width;mbHeight=height;mbDepth=depth;
 }

 internal void ReleaseMotionBlurTargets()
 {
  if(mbAccumFbo!=0){GL.DeleteFramebuffer(mbAccumFbo);GL.DeleteTexture(mbAccumTex);mbAccumFbo=mbAccumTex=0;}
  if(mbScratchFbo!=0){GL.DeleteFramebuffer(mbScratchFbo);GL.DeleteTexture(mbScratchTex);mbScratchFbo=mbScratchTex=0;}
  if(mbResolveFbo!=0){GL.DeleteFramebuffer(mbResolveFbo);GL.DeleteTexture(mbResolveTex);mbResolveFbo=mbResolveTex=0;}
  mbWidth=mbHeight=mbResolveWidth=mbResolveHeight=0;
 }

 // Hardware 2x linear downsample blit + single 1x BGRA readback (cuts 33 MB 4K readback to 8 MB and eliminates CPU downsample).
 internal byte[] BlitDownsampleBgra(int sourceFbo,int sourceW,int sourceH,int width,int height)
 {
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var oldDraw);
  GL.GetInteger(GetPName.ReadFramebufferBinding,out var oldRead);
  var vp=new int[4];GL.GetInteger(GetPName.Viewport,vp);
  try
  {
   EnsureMotionBlurResolveTarget(width,height,FrameDepth.Display8);
   GL.ColorMask(true,true,true,true);
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,sourceFbo);
   GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,mbResolveFbo);
   GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
   GL.BlitFramebuffer(0,0,sourceW,sourceH,0,0,width,height,ClearBufferMask.ColorBufferBit,BlitFramebufferFilter.Linear);
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,mbResolveFbo);
   GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
   return ReadbackBgra(width,height);
  }
  finally
  {
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,oldDraw);
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,oldRead);
   GL.Viewport(vp[0],vp[1],vp[2],vp[3]);
  }
 }

 internal void BeginRasterMotionBlur(int width,int height,FrameDepth depth)
 {
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var oldDraw);
  var vp=new int[4];GL.GetInteger(GetPName.Viewport,vp);
  var clear=new float[4];GL.GetFloat(GetPName.ColorClearValue,clear);
  try
  {
   EnsureMotionBlurResources(width,height,depth);
   GL.ColorMask(true,true,true,true);
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,mbAccumFbo);
   GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
   GL.Viewport(0,0,width,height);
   GL.ClearColor(0,0,0,0);
   GL.Clear(ClearBufferMask.ColorBufferBit);
  }
  finally
  {
   GL.ClearColor(clear[0],clear[1],clear[2],clear[3]);
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,oldDraw);
   GL.Viewport(vp[0],vp[1],vp[2],vp[3]);
  }
 }

 internal void AccumulateRasterSubframe(int sourceFbo,int sourceW,int sourceH,int width,int height,FrameDepth depth)
 {
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var oldDraw);
  GL.GetInteger(GetPName.ReadFramebufferBinding,out var oldRead);
  GL.GetInteger(GetPName.CurrentProgram,out var oldProgram);
  GL.GetInteger(GetPName.VertexArrayBinding,out var oldVao);
  GL.GetInteger(GetPName.ActiveTexture,out var active);
  GL.ActiveTexture(TextureUnit.Texture0);
  GL.GetInteger(GetPName.TextureBinding2D,out var oldTex);
  var vp=new int[4];GL.GetInteger(GetPName.Viewport,vp);
  var caps=new[]{EnableCap.DepthTest,EnableCap.CullFace,EnableCap.Blend,EnableCap.ScissorTest,EnableCap.FramebufferSrgb,EnableCap.Dither};
  var enabled=caps.Select(GL.IsEnabled).ToArray();
  try
  {
   EnsureMotionBlurResources(width,height,depth);
   GL.ColorMask(true,true,true,true);
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,sourceFbo);
   GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,mbScratchFbo);
   GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
   GL.BlitFramebuffer(0,0,sourceW,sourceH,0,0,width,height,ClearBufferMask.ColorBufferBit,sourceW==width&&sourceH==height?BlitFramebufferFilter.Nearest:BlitFramebufferFilter.Linear);
   foreach(var cap in caps)GL.Disable(cap);
   GL.Enable(EnableCap.Blend);
   GL.BlendEquation(BlendEquationMode.FuncAdd);
   GL.BlendFunc(BlendingFactor.One,BlendingFactor.One);
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,mbAccumFbo);
   GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
   GL.Viewport(0,0,width,height);
   GL.UseProgram(mbAccumProgram);
   GL.BindVertexArray(mbVao);
   GL.ActiveTexture(TextureUnit.Texture0);
   GL.BindTexture(TextureTarget.Texture2D,mbScratchTex);
   GL.Uniform1(mbAccumSourceLoc,0);
   GL.Uniform1(mbAccumLinearLoc,depth==FrameDepth.SceneLinear?1:0);
   GL.DrawArrays(PrimitiveType.Triangles,0,3);
  }
  finally
  {
   GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);
   for(var i=0;i<caps.Length;i++){if(enabled[i])GL.Enable(caps[i]);else GL.Disable(caps[i]);}
   GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,oldTex);
   GL.ActiveTexture((TextureUnit)active);
   GL.BindVertexArray(oldVao);GL.UseProgram(oldProgram);
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,oldDraw);
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,oldRead);
   GL.Viewport(vp[0],vp[1],vp[2],vp[3]);
   ResetDrawState();
  }
 }

 void ResolveRasterMotionBlurToTarget(int width,int height,int count,FrameDepth depth)
 {
  GL.GetInteger(GetPName.CurrentProgram,out var oldProgram);
  GL.GetInteger(GetPName.VertexArrayBinding,out var oldVao);
  GL.GetInteger(GetPName.ActiveTexture,out var active);
  GL.ActiveTexture(TextureUnit.Texture0);
  GL.GetInteger(GetPName.TextureBinding2D,out var oldTex);
  var caps=new[]{EnableCap.DepthTest,EnableCap.CullFace,EnableCap.Blend,EnableCap.ScissorTest,EnableCap.FramebufferSrgb,EnableCap.Dither};
  var enabled=caps.Select(GL.IsEnabled).ToArray();
  try
  {
   foreach(var cap in caps)GL.Disable(cap);
   GL.ColorMask(true,true,true,true);
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,mbResolveFbo);
   GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
   GL.Viewport(0,0,width,height);
   GL.UseProgram(mbResolveProgram);
   GL.BindVertexArray(mbVao);
   GL.ActiveTexture(TextureUnit.Texture0);
   GL.BindTexture(TextureTarget.Texture2D,mbAccumTex);
   GL.Uniform1(mbResolveAccumLoc,0);
   GL.Uniform1(mbResolveInvCountLoc,1f/Math.Max(1,count));
   GL.Uniform1(mbResolveLinearLoc,depth==FrameDepth.SceneLinear?1:0);
   GL.DrawArrays(PrimitiveType.Triangles,0,3);
  }
  finally
  {
   for(var i=0;i<caps.Length;i++){if(enabled[i])GL.Enable(caps[i]);else GL.Disable(caps[i]);}
   GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,oldTex);
   GL.ActiveTexture((TextureUnit)active);
   GL.BindVertexArray(oldVao);GL.UseProgram(oldProgram);
   ResetDrawState();
  }
 }

 internal byte[] ResolveRasterMotionBlurBgra(int width,int height,int count)
 {
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var oldDraw);
  GL.GetInteger(GetPName.ReadFramebufferBinding,out var oldRead);
  var vp=new int[4];GL.GetInteger(GetPName.Viewport,vp);
  try
  {
   ResolveRasterMotionBlurToTarget(width,height,count,FrameDepth.Display8);
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,mbResolveFbo);
   GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
   return ReadbackBgra(width,height);
  }
  finally
  {
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,oldDraw);
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,oldRead);
   GL.Viewport(vp[0],vp[1],vp[2],vp[3]);
  }
 }

 internal DeepFrame ResolveRasterMotionBlurDeep(int width,int height,int count,FrameDepth depth)
 {
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var oldDraw);
  GL.GetInteger(GetPName.ReadFramebufferBinding,out var oldRead);
  var vp=new int[4];GL.GetInteger(GetPName.Viewport,vp);
  try
  {
   ResolveRasterMotionBlurToTarget(width,height,count,depth);
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,mbResolveFbo);
   GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
   return depth==FrameDepth.SceneLinear
    ?DeepFrame.SceneLinear(ReadbackRgbaFloat(width,height,1),width,height)
    :DeepFrame.Display(ReadbackRgba16(width,height,1),width,height);
  }
  finally
  {
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,oldDraw);
   GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,oldRead);
   GL.Viewport(vp[0],vp[1],vp[2],vp[3]);
  }
 }

 internal void ReleaseMotionBlur()
 {
  ReleaseMotionBlurTargets();
  if(mbVao!=0){GL.DeleteVertexArray(mbVao);mbVao=0;}
  if(mbAccumProgram!=0){GL.DeleteProgram(mbAccumProgram);mbAccumProgram=0;}
  if(mbResolveProgram!=0){GL.DeleteProgram(mbResolveProgram);mbResolveProgram=0;}
 }
}
