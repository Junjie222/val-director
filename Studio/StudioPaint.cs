using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The Paint tool in the Shot camera viewport: left-drag sprays or erases along the map surfaces under the pointer (WorldRays, the same
// render geometry the renderers draw), a click places the Image tool's picture. Right-drag still flies; Esc cancels a stroke in progress
// (nothing is kept) or turns the tool off. A ring under the pointer shows the brush size on the surface.
sealed partial class StudioWindow
{
 PaintCursor? paintCursor;
 internal bool PaintActive=>objectPanel?.Tool is { } t&&t!=SceneObjectsPanel.PaintTool.Off&&tab==0&&!rendering&&!flyMode&&!looking;
 internal PaintCursor? PaintCursorForChecks=>paintCursor;
 void InitPaint(FrameworkElement surface)
 {
  paintCursor=new PaintCursor{IsHitTestVisible=false};viewport.Children.Add(paintCursor);
  objectPanel!.PaintPreview+=()=>{gpu.Invalidate();UpdateViewportTrace(true);};
  objectPanel.PaintToolChanged+=()=>{surface.Cursor=objectPanel.Tool==SceneObjectsPanel.PaintTool.Off?null:Cursors.Cross;paintCursor.Clear();UpdateReadouts();};
  surface.MouseLeftButtonDown+=(s,e)=>{if(!PaintActive)return;e.Handled=true;LeaveFields();Act(()=>PaintPressAt(e.GetPosition(surface),surface));};
  surface.MouseMove+=(s,e)=>{if(objectPanel.Tool==SceneObjectsPanel.PaintTool.Off||!PaintActive){paintCursor.Clear();return;}var p=e.GetPosition(surface);if(objectPanel.Stroking&&e.LeftButton==MouseButtonState.Pressed)PaintDragAt(p,surface);ShowPaintCursor(p,surface);};
  surface.MouseLeftButtonUp+=(s,e)=>{if(!objectPanel.Stroking)return;e.Handled=true;EndPaintStroke(surface);};
  surface.LostMouseCapture+=(s,e)=>{if(objectPanel.Stroking)EndPaintStroke(surface);};
  surface.MouseLeave+=(s,e)=>paintCursor.Clear();
 }
 (Point3D Eye,Vector3D Ray,Vector3D Up)? PaintRay(Point pointer,FrameworkElement surface)
 {
  if(Current is not { } f||surface.ActualWidth<=0||surface.ActualHeight<=0)return null;var c=f.Camera;
  return(new(c.X,c.Y,c.Z),SceneObjectGizmo.Ray(c,pointer,surface.ActualWidth,surface.ActualHeight),NativeStage.CameraBasis(c).Up);
 }
 internal void PaintPressAt(Point pointer,FrameworkElement surface)
 {
  if(PaintRay(pointer,surface) is not { } r)return;StopPlaybackForPaint();objectPanel!.PaintPress(r.Eye,r.Ray,r.Up);
  if(objectPanel.Stroking){surface.CaptureMouse();DragCancel.Begin(surface,()=>{objectPanel.PaintCancel();if(surface.IsMouseCaptured)surface.ReleaseMouseCapture();status.Text="Stroke cancelled: nothing was painted.";return true;});}
 }
 internal void PaintDragAt(Point pointer,FrameworkElement surface){if(PaintRay(pointer,surface) is { } r)objectPanel!.PaintDrag(r.Eye,r.Ray);}
 internal void EndPaintStroke(FrameworkElement surface)
 {
  DragCancel.End(surface);if(!objectPanel!.Stroking)return;objectPanel.PaintRelease();if(surface.IsMouseCaptured)surface.ReleaseMouseCapture();objectGizmo?.InvalidateVisual();
 }
 // Painting while the replay plays would smear strokes across moving cameras: playback pauses at the first press.
 void StopPlaybackForPaint(){if(playing)TogglePlay();}
 void ShowPaintCursor(Point pointer,FrameworkElement surface)
 {
  if(PaintRay(pointer,surface) is not { } r||WorldRays.Current?.Hit(r.Eye,r.Ray,1_000_000) is not { } hit||Current is not { } f){paintCursor!.Clear();return;}
  var tanH=Math.Tan(f.Camera.Fov*Math.PI/360);var tool=objectPanel!.Tool;var size=tool==SceneObjectsPanel.PaintTool.Image?SceneObjectsPanel.ImageWidthCm/2:tool==SceneObjectsPanel.PaintTool.Text?SceneObjectsPanel.TextHeightCm*GraffitiText.Aspect(SceneObjectsPanel.BrushText,SceneObjectsPanel.BrushTextFont,SceneObjectsPanel.BrushTextStyle,SceneObjectsPanel.BrushTextSeed)/2:SceneObjectsPanel.Brush.Size;
  var radius=size/Math.Max(1e-3,hit.Distance*tanH)*surface.ActualWidth/2;var at=surface.TranslatePoint(pointer,paintCursor);paintCursor!.Show(at,radius,tool);
 }
 internal void TogglePaintTool()
 {
  if(tab!=0){status.Text="The Paint tool works in the Shot camera.";return;}
  properties.Select("objects");objectPanel?.TogglePaintTool();
 }
}

// The brush ring: radius on the surface under the pointer (solid for spray, dashed for the eraser, a box for an image's width).
sealed class PaintCursor : FrameworkElement
{
 Point at;double radius;SceneObjectsPanel.PaintTool tool;bool shown;
 static readonly Pen ink=Frozen(Color.FromArgb(230,255,255,255),1.5,false),shade=Frozen(Color.FromArgb(150,0,0,0),3.5,false),dashed=Frozen(Color.FromArgb(230,255,255,255),1.5,true);
 static Pen Frozen(Color c,double w,bool dash){var p=new Pen(new SolidColorBrush(c),w);if(dash)p.DashStyle=DashStyles.Dash;p.Freeze();return p;}
 internal bool Shown=>shown;internal double Radius=>radius;
 internal void Show(Point p,double r,SceneObjectsPanel.PaintTool t){at=p;radius=Math.Clamp(r,2,4000);tool=t;shown=true;InvalidateVisual();}
 internal void Clear(){if(!shown)return;shown=false;InvalidateVisual();}
 protected override void OnRender(DrawingContext dc)
 {
  if(!shown)return;
  if(tool is SceneObjectsPanel.PaintTool.Image or SceneObjectsPanel.PaintTool.Text){var r=new Rect(at.X-radius,at.Y-radius*.5,radius*2,radius);dc.DrawRectangle(null,shade,r);dc.DrawRectangle(null,dashed,r);}
  else{dc.DrawEllipse(null,shade,at,radius,radius);dc.DrawEllipse(null,tool==SceneObjectsPanel.PaintTool.Eraser?dashed:ink,at,radius,radius);}
  dc.DrawEllipse(Brushes.White,null,at,1.5,1.5);
 }
}
