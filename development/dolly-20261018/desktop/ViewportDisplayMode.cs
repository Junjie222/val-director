using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Display choices only. Render settings and exported frames always retain their own quality.
enum ViewportDisplayMode { Lit=0,Material=1,Solid=2,Wireframe=3 }

static class ViewportDisplayModes
{
 internal static readonly (ViewportDisplayMode Mode,string Label,string Detail)[] Choices=[
  (ViewportDisplayMode.Wireframe,"Wireframe","Mesh edges; textures, lighting and shadows skipped."),
  (ViewportDisplayMode.Solid,"Solid","Bare grey models; textures, lighting and shadows skipped."),
  (ViewportDisplayMode.Material,"Material","Source colour and transparency; lighting and shadows skipped."),
  (ViewportDisplayMode.Lit,"Rendered","Textures, materials, source lighting, fog and shadows.")];
 internal static void Validate(ViewportDisplayMode mode){if(!Enum.IsDefined(mode))throw new ArgumentOutOfRangeException(nameof(mode));}
}

sealed partial class GpuWorldRenderer
{
 ViewportDisplayMode activeDisplayMode;
 internal ViewportDisplayMode ActiveDisplayMode=>activeDisplayMode;
 int displayModeLocation=-1;
 int DisplayModeLocation=>displayModeLocation<0?displayModeLocation=GL.GetUniformLocation(program,"uViewportDisplayMode"):displayModeLocation;
 // Enter only inside the live viewport's GL render callback. Keep exports outside this scope.
 internal IDisposable UseViewportDisplayMode(ViewportDisplayMode mode)=>new ViewportModeScope(this,mode);
 sealed class ViewportModeScope:IDisposable
 {
  GpuWorldRenderer? renderer;readonly ViewportDisplayMode previous;readonly PolygonMode polygonMode;
  internal ViewportModeScope(GpuWorldRenderer owner,ViewportDisplayMode mode)
  {
   ViewportDisplayModes.Validate(mode);renderer=owner;previous=owner.activeDisplayMode;var modes=new int[2];GL.GetInteger(GetPName.PolygonMode,modes);polygonMode=(PolygonMode)modes[0];owner.activeDisplayMode=mode;
   GL.PolygonMode(TriangleFace.FrontAndBack,mode==ViewportDisplayMode.Wireframe?PolygonMode.Line:PolygonMode.Fill);
  }
  public void Dispose()
  {
   if(renderer is not { } owner)return;renderer=null;owner.activeDisplayMode=previous;GL.PolygonMode(TriangleFace.FrontAndBack,polygonMode);
   if(owner.program!=0)GL.ProgramUniform1(owner.program,owner.DisplayModeLocation,(int)previous);
  }
 }
}
