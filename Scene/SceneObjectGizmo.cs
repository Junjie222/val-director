using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// Editor overlay only. Move uses world axes; rotation rings follow the selected object's local axes and attachment.
sealed class SceneObjectGizmo : FrameworkElement
{
 readonly record struct Handle(Point A,Point B,Vector3D Axis,Brush Ink,double Length,bool Rotation,Point3D Origin,Vector3D Normal);
 readonly SceneObjectsPanel panel;readonly Func<ReplayFrame?> frame;readonly List<Handle> axes=[];Handle? dragging;Point last;object? token;CameraPose? dragCamera;Vector3D? radial;double rotationRaw,rotationApplied;
 static readonly Pen coneOuter=ConePen(Color.FromArgb(220,255,205,90),1.5,false),coneInner=ConePen(Color.FromArgb(180,255,239,186),1,true),coneShadow=ConePen(Color.FromArgb(140,0,0,0),3.5,false);
 static Pen ConePen(Color colour,double width,bool dashed){var pen=new Pen(new SolidColorBrush(colour),width);if(dashed)pen.DashStyle=DashStyles.Dash;pen.Freeze();return pen;}
 public SceneObjectGizmo(SceneObjectsPanel panel,Func<ReplayFrame?> frame){this.panel=panel;this.frame=frame;Focusable=true;Cursor=Cursors.SizeAll;ToolTip="G: move with world axes. R: rotate with local rings. Shift: fine. Esc or right-click cancels.";}
 protected override void OnRender(DrawingContext dc)
 {
  axes.Clear();if(frame() is not { } f||panel.SelectedId is not { } id)return;var pose=SceneObjects.At(RenderSettings.CompositionAt(f.TimeMs),f.TimeMs).FirstOrDefault(p=>p.Object.Id==id);if(pose is null||pose.Object.Kind=="paint")return;
  var pos=pose.Position;var camera=f.Camera;
  if(pose.Object.Kind=="spot")foreach(var (a,b,inner) in ConeSegments(pose))if(PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,a) is { } from&&PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,b) is { } to){dc.DrawLine(coneShadow,from,to);dc.DrawLine(inner?coneInner:coneOuter,from,to);}
  var size=Math.Clamp((pos-new Point3D(camera.X,camera.Y,camera.Z)).Length*.1,20,250);var origin=PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,pos);if(origin is not { } start)return;
  var shadow=new Pen(Brushes.Black,5);var edge=new Pen(Brushes.Black,1);
  foreach(var (axis,ink) in new (Vector3D,Brush)[]{(new(1,0,0),Brushes.IndianRed),(new(0,1,0),Brushes.LightGreen),(new(0,0,1),Brushes.DeepSkyBlue)})
  {
   var stroke=new Pen(ink,panel.RotationMode?2.5:3);
   if(panel.RotationMode)
   {
    var normal=pose.Direction(axis);var u=pose.Direction(axis.X==1?new(0,1,0):axis.Y==1?new(0,0,1):new(1,0,0));var v=Vector3D.CrossProduct(normal,u);v.Normalize();
    Point3D Ring(int i){var angle=i*Math.PI/32;return pos+(u*Math.Cos(angle)+v*Math.Sin(angle))*size;}
    for(var i=0;i<64;i++)if(PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,Ring(i)) is { } a&&PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,Ring(i+1)) is { } b)
    {axes.Add(new(a,b,axis,ink,360d/64,true,pos,normal));dc.DrawLine(shadow,a,b);dc.DrawLine(stroke,a,b);}
   }
   else if(PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,pos+axis*size) is { } end&&(end-start).Length>=12)
   {axes.Add(new(start,end,axis,ink,size,false,pos,axis));dc.DrawLine(shadow,start,end);dc.DrawLine(stroke,start,end);dc.DrawEllipse(ink,edge,end,4,4);}
  }
  dc.DrawEllipse(Brushes.White,edge,start,4,4);
 }
 // A short cone is an aim/soft-edge guide, not a range or occlusion preview. The shader uses the same half angles.
 internal static IEnumerable<(Point3D A,Point3D B,bool Inner)> ConeSegments(SceneObjectPose pose)
 {
  var pos=pose.Position;var forward=pose.Direction(new(1,0,0));var right=pose.Direction(new(0,1,0));var up=pose.Direction(new(0,0,1));var length=Math.Min(pose.Object.RangeCm,600);var centre=pos+forward*length;
  yield return(pos,centre,false);
  foreach(var (angle,inner) in new[]{(pose.Object.OuterCone,false),(Math.Min(pose.Object.InnerCone,pose.Object.OuterCone),true)})
  {
   var radius=Math.Tan(angle*Math.PI/180)*length;
   Point3D Ring(int i){var a=i*Math.PI/16;return centre+right*(Math.Cos(a)*radius)+up*(Math.Sin(a)*radius);}
   for(var i=0;i<32;i++){yield return(Ring(i),Ring(i+1),inner);if(i%8==0)yield return(pos,Ring(i),inner);}
  }
 }
 int Pick(Point p)
 {var pick=-1;var best=9d;for(var i=axes.Count-1;i>=0;i--){var a=axes[i];var d=a.B-a.A;if(d.LengthSquared<.01)continue;var t=Math.Clamp(Vector.Multiply(p-a.A,d)/d.LengthSquared,0,1);var distance=(p-(a.A+d*t)).Length;if(distance<best){best=distance;pick=i;}}return pick;}
 protected override HitTestResult? HitTestCore(PointHitTestParameters hit)=>dragging is not null||panel.PickingScreenPart||Pick(hit.HitPoint)>=0?new PointHitTestResult(this,hit.HitPoint):null;
 // Picking a screen part of an own model: the click's camera ray.
 internal static Vector3D Ray(CameraPose c,Point pointer,double width,double height)
 {var basis=NativeStage.CameraBasis(c);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var tanH=Math.Tan(c.Fov*Math.PI/360);var tanV=tanH*height/width;var ray=basis.Forward+right*((2*pointer.X/width-1)*tanH)+basis.Up*((1-2*pointer.Y/height)*tanV);ray.Normalize();return ray;}
 protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){if(panel.PickingScreenPart){if(frame() is { } pf&&ActualWidth>0&&ActualHeight>0)panel.PickScreenPart(new(pf.Camera.X,pf.Camera.Y,pf.Camera.Z),Ray(pf.Camera,e.GetPosition(this),ActualWidth,ActualHeight));else panel.CancelPick();InvalidateVisual();e.Handled=true;return;}var i=Pick(e.GetPosition(this));if(i<0)return;dragging=axes[i];last=e.GetPosition(this);dragCamera=frame()?.Camera;radial=RingPoint(last,dragging.Value);rotationRaw=rotationApplied=0;token=new();Focus();CaptureMouse();DragCancel.Begin(this,()=>{Cancel();return true;});e.Handled=true;}
 Vector3D? RingPoint(Point pointer,Handle handle)
 {
  if(dragCamera is not { } c||ActualWidth<=0||ActualHeight<=0)return null;var basis=NativeStage.CameraBasis(c);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var tanH=Math.Tan(c.Fov*Math.PI/360);var ray=basis.Forward+right*((2*pointer.X/ActualWidth-1)*tanH)+basis.Up*((1-2*pointer.Y/ActualHeight)*tanH*ActualHeight/ActualWidth);ray.Normalize();
  return SceneObjectTransforms.PlanePoint(new(c.X,c.Y,c.Z),ray,handle.Origin,handle.Normal);
 }
 protected override void OnMouseMove(MouseEventArgs e)
 {
  if(dragging is not { } a||token is null)return;var p=e.GetPosition(this);var d=a.B-a.A;var fine=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?.1:1;
  if(a.Rotation)
  {
   var next=RingPoint(p,a);var amount=radial is { } before&&next is { } after?SceneObjectTransforms.SignedAngle(before,after,a.Normal):d.LengthSquared>.01?Vector.Multiply(p-last,d)/Math.Sqrt(d.LengthSquared)*.5:0;
   radial=next;rotationRaw+=amount*fine;var target=Keyboard.Modifiers.HasFlag(ModifierKeys.Control)?Math.Round(rotationRaw/5)*5:rotationRaw;panel.Rotate(a.Axis,target-rotationApplied,token);rotationApplied=target;
  }
  else if(d.LengthSquared>1)panel.Move(a.Axis*(Vector.Multiply(p-last,d)/d.LengthSquared*a.Length*fine),token);
  last=p;InvalidateVisual();e.Handled=true;
 }
 protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){if(dragging is null)return;dragging=null;token=null;radial=null;dragCamera=null;DragCancel.End(this);ReleaseMouseCapture();e.Handled=true;}
 void Cancel(){if(token is { } t)panel.Cancel(t);token=null;dragging=null;radial=null;dragCamera=null;DragCancel.End(this);ReleaseMouseCapture();InvalidateVisual();}
 protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);if(dragging is not null)Cancel();}
 protected override void OnMouseRightButtonDown(MouseButtonEventArgs e){if(dragging is null)return;Cancel();e.Handled=true;}
 protected override void OnKeyDown(KeyEventArgs e){if(e.Key==Key.Escape&&panel.PickingScreenPart){panel.CancelPick();e.Handled=true;return;}if(e.Key!=Key.Escape||dragging is null)return;Cancel();e.Handled=true;}
}
