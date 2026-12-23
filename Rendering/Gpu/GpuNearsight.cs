using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

// Recorded nearsight in a player's own view (PlayerBlinds.cs): everything beyond a short distance goes dark. Raster frames darken by the
// world depth before the weapon is drawn, so hands and gun stay clear; traced frames darken in the resolve by the distances the camera
// rays recorded, where the weapon is near anyway. Both blend in display space with the same distance curve.
sealed partial class GpuWorldRenderer
{
 // Metric distance along the view ray: 0 inside `inner`, `amount` from `outer` on.
 internal const string NearsightGlsl="\n  uniform vec4 uNear;uniform vec3 uNearColour;\n  float nearsight(float cm){float t=clamp((cm-uNear.x)/max(uNear.y-uNear.x,1.0),0.0,1.0);return uNear.z*t*t*(3.0-2.0*t);}\n";
 const string NearsightFragment="""
  uniform vec2 uNearTan;
  void main(){ivec2 p=ivec2(gl_FragCoord.xy);float inv=inverseDepth(p);vec2 n=((vec2(p)+0.5)/vec2(uRasterSize)*2.0-1.0)*uNearTan;
   outColor=vec4(uNearColour,nearsight(inv<=0.0?1e9:length(vec3(1.0,n))/inv));}
  """;
 internal bool LastNearsightDrawn {get;private set;}
 internal void ApplyNearsight(ReplayFrame frame,int width,int height)
 {
  LastNearsightDrawn=false;if(width<=0||height<=0)return;var view=PlayerBlinds.View(frame);if(!view.HasNear)return;
  Guarded(width,height,draw=>
  {
   if(!CopyDepth(draw,width,height))return;
   var program=FxProgram("nearsight",RasterDepthGlsl+NearsightGlsl+NearsightFragment);GL.BindFramebuffer(FramebufferTarget.Framebuffer,draw);GL.Viewport(0,0,width,height);GL.UseProgram(program);
   RasterDepthUniforms(program,width,height,depthCopyTexture,1,WorldFarCm,new LookSun(0,0,-1));NearsightUniforms(program,view,hdrOutput);
   var tanH=Math.Tan(frame.Camera.Fov*Math.PI/360);GL.Uniform2(GL.GetUniformLocation(program,"uNearTan"),(float)tanH,(float)(tanH*height/width));
   GL.Enable(EnableCap.Blend);GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha,BlendingFactorDest.OneMinusSrcAlpha,BlendingFactorSrc.Zero,BlendingFactorDest.One);GL.BindVertexArray(fxVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);LastNearsightDrawn=true;
  },copyColour:false);
 }
 static void NearsightUniforms(int program,BlindView view,bool linear)
 {
  GL.Uniform4(GL.GetUniformLocation(program,"uNear"),view.NearInnerCm,view.NearOuterCm,view.NearAmount,0f);var c=view.Near;
  if(linear)GL.Uniform3(GL.GetUniformLocation(program,"uNearColour"),(float)DeepOverlays.ToLinear(c.R/255d),(float)DeepOverlays.ToLinear(c.G/255d),(float)DeepOverlays.ToLinear(c.B/255d));
  else GL.Uniform3(GL.GetUniformLocation(program,"uNearColour"),c.R/255f,c.G/255f,c.B/255f);
 }
 // The nearsight of the frame being traced; none for a separate World pass.
 BlindView traceBlind;
}
