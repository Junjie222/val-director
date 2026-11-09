using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

// Render-pass layer drawing (RenderPasses.cs). A LayerMask makes one Draw show some layer groups, keep others as depth-only
// holdouts (they occlude but write no colour, alpha or data) and skip the rest. Data draws write the camera-space normal, planar
// depth and layer group of solid surfaces instead of colour. LayerAlpha draws accumulate premultiplied colour with alpha as
// coverage (additive light leaves alpha unchanged). No mask = the ordinary frame, unchanged.
sealed partial class GpuWorldRenderer
{
 internal const int LayerWorld=0,LayerPlayers=1,LayerFirstPerson=2,LayerEffects=3;
 internal sealed record LayerMask(int Show,int Hold=0,bool Data=false,bool LayerAlpha=false,bool EraseFirstPerson=false)
 {
  internal bool Shows(int group)=>(Show&(1<<group))!=0;
  internal bool Holds(int group)=>(Hold&(1<<group))!=0;
  internal static int Bit(int group)=>1<<group;
 }
 LayerMask? layerMask;bool holding,eraseDraw;int dataPassLoc=-2,layerGroupLoc=-2;
 internal LayerMask? ActiveLayerMask{get=>layerMask;set{layerMask=value;holding=false;}}
 bool LayerPresent(int group)=>layerMask is not { } m||m.Shows(group)||m.Holds(group);
 // Starts one group's draws: false skips them; a holdout group writes depth only.
 bool BeginLayer(int group)
 {
  SetLayerGroup(group);
  if(layerMask is not { } m)return true;if(m.Shows(group))return true;if(!m.Holds(group))return false;
  GL.ColorMask(false,false,false,false);holding=true;return true;
 }
 void EndLayer(){if(!holding)return;GL.ColorMask(true,true,true,true);holding=false;}
 void SetDataPass(){if(dataPassLoc==-2)dataPassLoc=GL.GetUniformLocation(program,"uDataPass");if(dataPassLoc>=0)GL.Uniform1(dataPassLoc,layerMask is {Data:true}?1:0);}
 void SetLayerGroup(int group){if(layerGroupLoc==-2)layerGroupLoc=GL.GetUniformLocation(program,"uLayerGroup");if(layerGroupLoc>=0)GL.Uniform1(layerGroupLoc,(float)group);}
 // Every colour blend goes through here. A LayerAlpha draw keeps the colour factors and makes alpha the coverage of what is drawn.
 void Blend(BlendingFactor source,BlendingFactor destination)
 {
  if(layerMask is not {LayerAlpha:true}){GL.BlendFunc(source,destination);return;}
  var additive=destination==BlendingFactor.One;
  GL.BlendFuncSeparate((BlendingFactorSrc)source,(BlendingFactorDest)destination,additive?BlendingFactorSrc.Zero:BlendingFactorSrc.One,additive?BlendingFactorDest.One:BlendingFactorDest.OneMinusSrcAlpha);
 }
 readonly record struct RasterBlendState(int SourceRgb,int DestinationRgb,int SourceAlpha,int DestinationAlpha,int EquationRgb,int EquationAlpha,bool Enabled)
 {
  internal void Restore()
  {
   GL.BlendFuncSeparate((BlendingFactorSrc)SourceRgb,(BlendingFactorDest)DestinationRgb,(BlendingFactorSrc)SourceAlpha,(BlendingFactorDest)DestinationAlpha);
   GL.BlendEquationSeparate((BlendEquationMode)EquationRgb,(BlendEquationMode)EquationAlpha);
   if(Enabled)GL.Enable(EnableCap.Blend);else GL.Disable(EnableCap.Blend);
  }
 }
 static RasterBlendState CaptureBlendState()
 {
  GL.GetInteger(GetPName.BlendSrcRgb,out var sourceRgb);
  GL.GetInteger(GetPName.BlendDstRgb,out var destinationRgb);
  GL.GetInteger(GetPName.BlendSrcAlpha,out var sourceAlpha);
  GL.GetInteger(GetPName.BlendDstAlpha,out var destinationAlpha);
  GL.GetInteger(GetPName.BlendEquationRgb,out var equationRgb);
  GL.GetInteger(GetPName.BlendEquationAlpha,out var equationAlpha);
  return new(sourceRgb,destinationRgb,sourceAlpha,destinationAlpha,equationRgb,equationAlpha,GL.IsEnabled(EnableCap.Blend));
 }
}
