using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 int compositionProgram,compositionVao,compositionTexture,compositionFramebuffer,compositionWidth,compositionHeight;bool compositionDeep;internal bool DeepDisplayOutput {get;set;}
 int compTexLoc,compSizeLoc,compExposureLoc,compTempLoc,compTintLoc,compContrastLoc,compSatLoc,compBloomLoc,compVigLoc,compAspectLoc;
 const string CompositionVertex="""
  #version 410 core
  void main(){vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);gl_Position=vec4(p*2.0-1.0,0.0,1.0);}
  """;
 // Keep transfer, grade, bloom kernel and frame mask in agreement with CompositionProcessor.ApplyBgra.
 const string CompositionFragment="""
  #version 410 core
  uniform sampler2D uComposition;uniform ivec2 uCompositionSize;uniform float uCompositionExposure,uCompositionTemperature,uCompositionTint,uCompositionContrast,uCompositionSaturation,uCompositionBloom,uCompositionVignette,uCompositionAspect;
  out vec4 outColor;
  vec3 linearize(vec3 c){return mix(c/12.92,pow((c+0.055)/1.055,vec3(2.4)),step(vec3(0.04045),c));}
  vec3 encode(vec3 c){c=clamp(c,0.0,1.0);return mix(c*12.92,1.055*pow(c,vec3(1.0/2.4))-0.055,step(vec3(0.0031308),c));}
  vec3 grade(ivec2 p){vec3 c=linearize(texelFetch(uComposition,clamp(p,ivec2(0),uCompositionSize-1),0).rgb);c*=exp2(uCompositionExposure)*exp2(vec3(uCompositionTemperature*0.45+uCompositionTint*0.2,-uCompositionTint*0.35,-uCompositionTemperature*0.45+uCompositionTint*0.2));c=max(vec3(0.0),(c-0.18)*uCompositionContrast+0.18);float l=dot(c,vec3(0.2126,0.7152,0.0722));return max(vec3(0.0),vec3(l)+(c-vec3(l))*uCompositionSaturation);}
  void main(){ivec2 p=ivec2(gl_FragCoord.xy);vec2 n=(vec2(p)+0.5)*2.0/vec2(uCompositionSize)-1.0;float halfFrame=uCompositionAspect>0.0?min(1.0,float(uCompositionSize.x)/(uCompositionAspect*float(uCompositionSize.y))):1.0;if(abs(n.y)>halfFrame){outColor=vec4(0,0,0,1);return;}
   vec3 c=grade(p);if(uCompositionBloom>0.0){int stride=max(1,int(floor(float(min(uCompositionSize.x,uCompositionSize.y))*0.006)));vec3 bloom=vec3(0);for(int y=-1;y<=1;y++)for(int x=-1;x<=1;x++){vec3 t=grade(p+ivec2(x,y)*stride);float weight=float((x==0?2:1)*(y==0?2:1))/16.0;float l=dot(t,vec3(0.2126,0.7152,0.0722));bloom+=t*(max(0.0,l-0.65)/max(l,0.00001))*weight;}c+=bloom*uCompositionBloom*0.8;}
   c*=clamp(1.0-uCompositionVignette*dot(n,n)*0.6,0.0,1.0);outColor=vec4(encode(c),texelFetch(uComposition,p,0).a);}
  """;
 void EnsureComposition(int width,int height,bool deep=false)
 {
  if(compositionProgram==0)
  {
   var vertex=Compile(ShaderType.VertexShader,CompositionVertex);var fragment=Compile(ShaderType.FragmentShader,CompositionFragment);compositionProgram=GL.CreateProgram();GL.AttachShader(compositionProgram,vertex);GL.AttachShader(compositionProgram,fragment);GL.LinkProgram(compositionProgram);GL.GetProgram(compositionProgram,GetProgramParameterName.LinkStatus,out var linked);GL.DeleteShader(vertex);GL.DeleteShader(fragment);if(linked==0)throw new InvalidOperationException("OpenGL composition program rejected: "+GL.GetProgramInfoLog(compositionProgram));compositionVao=GL.GenVertexArray();
   int U(string name)=>GL.GetUniformLocation(compositionProgram,name);compTexLoc=U("uComposition");compSizeLoc=U("uCompositionSize");compExposureLoc=U("uCompositionExposure");compTempLoc=U("uCompositionTemperature");compTintLoc=U("uCompositionTint");compContrastLoc=U("uCompositionContrast");compSatLoc=U("uCompositionSaturation");compBloomLoc=U("uCompositionBloom");compVigLoc=U("uCompositionVignette");compAspectLoc=U("uCompositionAspect");
  }
  if(compositionFramebuffer!=0&&compositionWidth==width&&compositionHeight==height&&compositionDeep==deep)return;
  if(compositionFramebuffer!=0){GL.DeleteFramebuffer(compositionFramebuffer);GL.DeleteTexture(compositionTexture);}
  compositionTexture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,compositionTexture);GL.TexImage2D(TextureTarget.Texture2D,0,deep?PixelInternalFormat.Rgba16:PixelInternalFormat.Rgba8,width,height,0,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,deep?PixelType.UnsignedShort:PixelType.UnsignedByte,IntPtr.Zero);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
  compositionFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,compositionFramebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,compositionTexture,0);var status=GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);if(status!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("OpenGL composition framebuffer rejected: "+status);compositionWidth=width;compositionHeight=height;compositionDeep=deep;
 }
 // Operates on the caller's currently bound draw framebuffer. Resolve its MSAA colour before sampling, then
 // draw back into that same target. Neither scene geometry nor the depth buffer is changed.
 // Auto exposure, aberration and flare use the look-tools program (GpuLookFx.cs); without them the composition draw is unchanged.
 // `camera` lets the flare find the sun; `exposure` turns a meter grid into the exposure to use (adaptation state lives with the caller).
 public void ApplyComposition(int width,int height,CompositionSettings? settings=null,LookFrame? look=null,CameraPose? camera=null,Func<float[],double>? exposure=null,int supersample=1,bool deep=false)
 {
  var s=settings??RenderSettings.Composition;s.Validate();if(!s.HasImageEffects)return;if(width<=0||height<=0)throw new ArgumentOutOfRangeException(nameof(width));
  if(s.HasLensEffects){Guarded(width,height,draw=>ApplyLensComposition(draw,width,height,s,look??LookFrame.None,camera,exposure,supersample),deep:deep);return;}
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);GL.GetInteger(GetPName.CurrentProgram,out var oldProgram);GL.GetInteger(GetPName.VertexArrayBinding,out var oldVao);GL.GetInteger(GetPName.ActiveTexture,out var active);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);GL.ActiveTexture(TextureUnit.Texture0);GL.GetInteger(GetPName.TextureBinding2D,out var texture);
  var caps=new[]{EnableCap.DepthTest,EnableCap.CullFace,EnableCap.Blend,EnableCap.ScissorTest,EnableCap.FramebufferSrgb,EnableCap.Dither};var enabled=caps.Select(GL.IsEnabled).ToArray();
  try
  {
   EnsureComposition(width,height,deep);foreach(var cap in caps)GL.Disable(cap);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,compositionFramebuffer);GL.BlitFramebuffer(0,0,width,height,0,0,width,height,ClearBufferMask.ColorBufferBit,BlitFramebufferFilter.Nearest);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.Viewport(0,0,width,height);GL.UseProgram(compositionProgram);GL.BindVertexArray(compositionVao);GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,compositionTexture);
   GL.Uniform1(compTexLoc,0);GL.Uniform2(compSizeLoc,width,height);GL.Uniform1(compExposureLoc,(float)s.ExposureEv);GL.Uniform1(compTempLoc,(float)s.Temperature);GL.Uniform1(compTintLoc,(float)s.Tint);GL.Uniform1(compContrastLoc,(float)s.Contrast);GL.Uniform1(compSatLoc,(float)s.Saturation);GL.Uniform1(compBloomLoc,(float)s.Bloom);GL.Uniform1(compVigLoc,(float)s.Vignette);GL.Uniform1(compAspectLoc,(float)s.LetterboxAspect);GL.DrawArrays(PrimitiveType.Triangles,0,3);
  }
  finally
  {
   for(var i=0;i<caps.Length;i++){if(enabled[i])GL.Enable(caps[i]);else GL.Disable(caps[i]);}GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,texture);GL.ActiveTexture((TextureUnit)active);GL.BindVertexArray(oldVao);GL.UseProgram(oldProgram);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);ResetDrawState();
  }
 }
 internal void ReleaseCompositionTargets()
 {
  if(compositionFramebuffer!=0)GL.DeleteFramebuffer(compositionFramebuffer);if(compositionTexture!=0)GL.DeleteTexture(compositionTexture);compositionFramebuffer=compositionTexture=compositionWidth=compositionHeight=0;
 }
 public void ReleaseComposition()
 {
  ReleaseCompositionTargets();if(compositionVao!=0)GL.DeleteVertexArray(compositionVao);if(compositionProgram!=0)GL.DeleteProgram(compositionProgram);compositionVao=compositionProgram=0;
 }
}
