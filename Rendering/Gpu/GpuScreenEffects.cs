using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

// First-person screen layers (AgentKitStates.ScreenLayers): one blended full-screen triangle each, after the viewmodel. Traced frames
// apply the same formula on the CPU (AgentKitStates.ApplyBgra), so raster and traced POV renders match.
sealed partial class GpuWorldRenderer
{
 int screenProgram,screenVao;
 internal int LastScreenEffectsDrawn {get;private set;}
 const string ScreenVertex="""
  #version 410 core
  out vec2 vNdc;
  void main(){vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);vNdc=p*2.0-1.0;gl_Position=vec4(vNdc,0.0,1.0);}
  """;
 const string ScreenFragment="""
  #version 410 core
  in vec2 vNdc;uniform vec3 uTint;uniform float uCenter,uEdge;out vec4 outColor;
  void main(){float r=length(vNdc)/sqrt(2.0);float t=clamp((r-0.25)/0.75,0.0,1.0);t=t*t*(3.0-2.0*t);outColor=vec4(uTint,uCenter+(uEdge-uCenter)*t);}
  """;
 internal void DrawScreenEffects(ReplayFrame frame,int width,int height)
 {
  LastScreenEffectsDrawn=0;var layers=AgentKitStates.ScreenLayers(frame);if(layers.Length==0)return;
  if(screenProgram==0)
  {
   var v=Compile(ShaderType.VertexShader,ScreenVertex);var f=Compile(ShaderType.FragmentShader,ScreenFragment);screenProgram=GL.CreateProgram();GL.AttachShader(screenProgram,v);GL.AttachShader(screenProgram,f);GL.LinkProgram(screenProgram);GL.GetProgram(screenProgram,GetProgramParameterName.LinkStatus,out var linked);GL.DeleteShader(v);GL.DeleteShader(f);
   if(linked==0)throw new InvalidOperationException("OpenGL screen-effect program rejected: "+GL.GetProgramInfoLog(screenProgram));screenVao=GL.GenVertexArray();
  }
  GL.GetInteger(GetPName.CurrentProgram,out var oldProgram);GL.GetInteger(GetPName.VertexArrayBinding,out var oldVao);var depth=GL.IsEnabled(EnableCap.DepthTest);var blend=GL.IsEnabled(EnableCap.Blend);
  try
  {
   // The picture's own coverage stays as it was: a half faded flash must not make a saved still see-through.
   GL.Disable(EnableCap.DepthTest);GL.Enable(EnableCap.Blend);GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha,BlendingFactorDest.OneMinusSrcAlpha,BlendingFactorSrc.Zero,BlendingFactorDest.One);GL.Viewport(0,0,width,height);GL.UseProgram(screenProgram);GL.BindVertexArray(screenVao);
   // sRGB tint blended in display space, matching the CPU path on 8-bit frames
   foreach(var e in layers)
   {
    if(hdrOutput)GL.Uniform3(GL.GetUniformLocation(screenProgram,"uTint"),(float)DeepOverlays.ToLinear(e.Tint.R/255d),(float)DeepOverlays.ToLinear(e.Tint.G/255d),(float)DeepOverlays.ToLinear(e.Tint.B/255d));else GL.Uniform3(GL.GetUniformLocation(screenProgram,"uTint"),e.Tint.R/255f,e.Tint.G/255f,e.Tint.B/255f);GL.Uniform1(GL.GetUniformLocation(screenProgram,"uCenter"),e.Center);GL.Uniform1(GL.GetUniformLocation(screenProgram,"uEdge"),e.Edge);
    GL.DrawArrays(PrimitiveType.Triangles,0,3);LastScreenEffectsDrawn++;
   }
  }
  finally{if(depth)GL.Enable(EnableCap.DepthTest);if(!blend)GL.Disable(EnableCap.Blend);GL.BindVertexArray(oldVao);GL.UseProgram(oldProgram);ResetDrawState();}
 }
}
