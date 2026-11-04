using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Display choices only. Render settings and exported frames always retain their own quality. Rendered draws Lit underneath and
// replaces it with a progressive path-traced image of the still frame.
enum ViewportDisplayMode { Lit=0,Material=1,Solid=2,Wireframe=3,Rendered=4 }

static class ViewportDisplayModes
{
 internal static readonly (ViewportDisplayMode Mode,string Label,string Detail)[] Choices=[
  (ViewportDisplayMode.Wireframe,"Wireframe","Mesh edges; textures, lighting and shadows skipped."),
  (ViewportDisplayMode.Solid,"Solid","Bare grey models; textures, lighting and shadows skipped."),
  (ViewportDisplayMode.Material,"Material","Source colour and transparency; lighting and shadows skipped."),
  (ViewportDisplayMode.Lit,"Lit","Live raster: textures, materials, source lighting, fog and shadows."),
  (ViewportDisplayMode.Rendered,"Rendered","Path traced in the viewport while it is still: final light, shadows, shafts, dust and depth of field. Moving or playing shows Lit.")];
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
