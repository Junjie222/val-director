using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 readonly object tracePreviewGate=new();byte[]? tracePreviewPixels;int tracePreviewWidth,tracePreviewHeight;long tracePreviewRevision,tracePreviewUploaded=-1;
 int tracePreviewProgram,tracePreviewVao,tracePreviewTexture;
 const string TracePreviewVertex="""
  #version 410 core
  out vec2 vTraceUv;
  void main(){vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);vTraceUv=vec2(p.x,1.0-p.y);gl_Position=vec4(p*2.0-1.0,0.0,1.0);}
  """;
 const string TracePreviewFragment="""
  #version 410 core
  uniform sampler2D uTracePreview;in vec2 vTraceUv;out vec4 outColor;
  void main(){outColor=texture(uTracePreview,vTraceUv);}
  """;
 // No GL context is needed here. Own the bytes so a completed preview cannot change beneath a GPU upload.
 public void SetTracePreview(byte[]? topdownBgra,int width,int height)
 {
  if(topdownBgra is not null&&(width<=0||height<=0||topdownBgra.Length!=checked(width*height*4)))throw new ArgumentException("A traced preview needs one complete top-down BGRA frame.");
  var owned=topdownBgra is null?null:(byte[])topdownBgra.Clone();lock(tracePreviewGate){tracePreviewPixels=owned;tracePreviewWidth=owned is null?0:width;tracePreviewHeight=owned is null?0:height;tracePreviewRevision++;}
 }
 // Draw only in the live viewport, before depth-tested editor guides. Keep the current raster depth intact.
 // Pixels already contain the composition grade; this pass does not apply it a second time.
 public bool DrawTracePreview(int outputWidth,int outputHeight)
 {
  byte[]? pixels;int width,height;long revision;lock(tracePreviewGate){pixels=tracePreviewPixels;width=tracePreviewWidth;height=tracePreviewHeight;revision=tracePreviewRevision;}if(pixels is null)return false;
  if(outputWidth<=0||outputHeight<=0)throw new ArgumentOutOfRangeException(nameof(outputWidth));
  GL.GetInteger(GetPName.CurrentProgram,out var oldProgram);GL.GetInteger(GetPName.VertexArrayBinding,out var oldVao);GL.GetInteger(GetPName.ActiveTexture,out var active);GL.GetInteger(GetPName.DepthWritemask,out var depthMask);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);GL.ActiveTexture(TextureUnit.Texture0);GL.GetInteger(GetPName.TextureBinding2D,out var texture);
  var caps=new[]{EnableCap.DepthTest,EnableCap.CullFace,EnableCap.Blend,EnableCap.ScissorTest,EnableCap.FramebufferSrgb,EnableCap.Dither};var enabled=caps.Select(GL.IsEnabled).ToArray();
  try
  {
   if(tracePreviewProgram==0)
   {
    var vertex=Compile(ShaderType.VertexShader,TracePreviewVertex);var fragment=Compile(ShaderType.FragmentShader,TracePreviewFragment);tracePreviewProgram=GL.CreateProgram();GL.AttachShader(tracePreviewProgram,vertex);GL.AttachShader(tracePreviewProgram,fragment);GL.LinkProgram(tracePreviewProgram);GL.GetProgram(tracePreviewProgram,GetProgramParameterName.LinkStatus,out var linked);GL.DeleteShader(vertex);GL.DeleteShader(fragment);if(linked==0)throw new InvalidOperationException("OpenGL traced preview program rejected: "+GL.GetProgramInfoLog(tracePreviewProgram));tracePreviewVao=GL.GenVertexArray();tracePreviewTexture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,tracePreviewTexture);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
   }
   GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,tracePreviewTexture);
   if(tracePreviewUploaded!=revision){GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,width,height,0,OpenTK.Graphics.OpenGL4.PixelFormat.Bgra,PixelType.UnsignedByte,pixels);tracePreviewUploaded=revision;}
   foreach(var cap in caps)GL.Disable(cap);GL.DepthMask(false);GL.Viewport(0,0,outputWidth,outputHeight);GL.UseProgram(tracePreviewProgram);GL.Uniform1(GL.GetUniformLocation(tracePreviewProgram,"uTracePreview"),0);GL.BindVertexArray(tracePreviewVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);return true;
  }
  finally
  {
   GL.DepthMask(depthMask!=0);for(var i=0;i<caps.Length;i++){if(enabled[i])GL.Enable(caps[i]);else GL.Disable(caps[i]);}GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,texture);GL.ActiveTexture((TextureUnit)active);GL.BindVertexArray(oldVao);GL.UseProgram(oldProgram);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);ResetDrawState();
  }
 }
 public void ReleaseTracePreview()
 {
  if(tracePreviewTexture!=0)GL.DeleteTexture(tracePreviewTexture);if(tracePreviewVao!=0)GL.DeleteVertexArray(tracePreviewVao);if(tracePreviewProgram!=0)GL.DeleteProgram(tracePreviewProgram);tracePreviewTexture=tracePreviewVao=tracePreviewProgram=0;tracePreviewUploaded=-1;SetTracePreview(null,0,0);
 }
}
