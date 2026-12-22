using System.Windows.Controls;

namespace ValorantMvm;

// The viewport has the shape of the rendered picture, so a vertical or an ultrawide clip is framed as it will come out.
sealed partial class StudioWindow
{
 readonly ComboBox frameShape=new(){Name="CameraFrameShape",Focusable=false};
 internal double ShownFovForChecks=>ShownCamera.Fov;
 void LayoutViewport()=>LayoutViewport(true);
 void LayoutViewport(bool refresh)
 {
  if(viewportHost is null||viewport is null||viewportHost.ActualWidth<=0||viewportHost.ActualHeight<=0)return;
  var (w,h)=OutputFraming.Fit(viewportHost.ActualWidth,viewportHost.ActualHeight);viewport.Width=w;viewport.Height=h;if(refresh)Refresh();
 }
 internal void SetFrameShape(int shape)
 {
  if(rendering||shape<0||shape>=OutputFraming.Shapes.Length)return;var now=(RenderSettings.ExportWidth,RenderSettings.ExportHeight);if(OutputFraming.ShapeOf(now.ExportWidth,now.ExportHeight)==shape)return;
  sceneKeys.ChangeValue(now,OutputFraming.SizeFor(shape,now.ExportWidth,now.ExportHeight),SetOutputSize,"Frame shape updated.");
 }
 internal void SetOutputSize((int Width,int Height) size){RenderSettings.SetSize(size.Width,size.Height);dirty=true;LayoutViewport();UpdateReadouts();UpdateViewportTrace();}
 // A typed size of no listed shape is shown as its numbers.
 void SyncFrameShape()
 {
  var shape=OutputFraming.ShapeOf(RenderSettings.ExportWidth,RenderSettings.ExportHeight);string[] items=[..OutputFraming.Shapes.Select(s=>s.Label)];if(shape<0){shape=items.Length;items=[..items,RenderSettings.SizeLabel];}
  if(frameShape.ItemsSource is not string[] shown||!shown.SequenceEqual(items))frameShape.ItemsSource=items;frameShape.SelectedIndex=shape;frameShape.IsEnabled=!rendering;frameShape.ToolTip=$"Rendered size {RenderSettings.SizeLabel}. Other shapes keep the height of the 16:9 view.";
 }
}
