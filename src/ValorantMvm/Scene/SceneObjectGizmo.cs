using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// Editor overlay only. World-axis translation projects through the exact camera basis; rendering never consumes this overlay.
sealed class SceneObjectGizmo : FrameworkElement
{
 readonly SceneObjectsPanel panel;readonly Func<ReplayFrame?> frame;readonly List<(Point A,Point B,Vector3D Axis,Brush Ink,double Length)> axes=[];int dragging=-1;Point last;object? token;
 static readonly Pen coneOuter=ConePen(Color.FromArgb(220,255,205,90),1.5,false),coneInner=ConePen(Color.FromArgb(180,255,239,186),1,true),coneShadow=ConePen(Color.FromArgb(140,0,0,0),3.5,false);
 static Pen ConePen(Color colour,double width,bool dashed){var pen=new Pen(new SolidColorBrush(colour),width);if(dashed)pen.DashStyle=DashStyles.Dash;pen.Freeze();return pen;}
 public SceneObjectGizmo(SceneObjectsPanel panel,Func<ReplayFrame?> frame){this.panel=panel;this.frame=frame;Focusable=true;Cursor=Cursors.SizeAll;ToolTip="Drag an axis to move the selected object. Esc or right-click cancels.";}
 protected override void OnRender(DrawingContext dc)
 {
  axes.Clear();if(frame() is not { } f||panel.SelectedId is not { } id)return;var pose=SceneObjects.At(RenderSettings.CompositionAt(f.TimeMs),f.TimeMs).FirstOrDefault(p=>p.Object.Id==id);if(pose is null)return;
  var pos=pose.Position;var camera=f.Camera;
  if(pose.Object.Kind=="spot")foreach(var (a,b,inner) in ConeSegments(pose))if(PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,a) is { } from&&PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,b) is { } to){dc.DrawLine(coneShadow,from,to);dc.DrawLine(inner?coneInner:coneOuter,from,to);}
  var size=Math.Clamp((pos-new Point3D(camera.X,camera.Y,camera.Z)).Length*.1,20,250);var origin=PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,pos);if(origin is not { } start)return;
  foreach(var (axis,ink) in new (Vector3D,Brush)[]{(new(1,0,0),Brushes.IndianRed),(new(0,1,0),Brushes.LightGreen),(new(0,0,1),Brushes.DeepSkyBlue)})
  {if(PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,pos+axis*size) is not { } end)continue;axes.Add((start,end,axis,ink,size));dc.DrawLine(new Pen(Brushes.Black,5),start,end);dc.DrawLine(new Pen(ink,3),start,end);dc.DrawEllipse(ink,new Pen(Brushes.Black,1),end,4,4);}dc.DrawEllipse(Brushes.White,new Pen(Brushes.Black,1),start,4,4);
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
 {for(var i=axes.Count-1;i>=0;i--){var a=axes[i];var d=a.B-a.A;if(d.LengthSquared<1)continue;var t=Math.Clamp(Vector.Multiply(p-a.A,d)/d.LengthSquared,0,1);if((p-(a.A+d*t)).Length<9)return i;}return -1;}
 protected override HitTestResult? HitTestCore(PointHitTestParameters hit)=>dragging>=0||Pick(hit.HitPoint)>=0?new PointHitTestResult(this,hit.HitPoint):null;
 protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){var i=Pick(e.GetPosition(this));if(i<0)return;dragging=i;last=e.GetPosition(this);token=new();Focus();CaptureMouse();DragCancel.Begin(this,()=>{Cancel();return true;});e.Handled=true;}
 protected override void OnMouseMove(MouseEventArgs e)
 {if(dragging<0||dragging>=axes.Count||token is null)return;var p=e.GetPosition(this);var a=axes[dragging];var d=a.B-a.A;if(d.LengthSquared>1){var amount=Vector.Multiply(p-last,d)/d.LengthSquared*a.Length;panel.Move(a.Axis*amount,token);}last=p;InvalidateVisual();e.Handled=true;}
 protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){if(dragging<0)return;dragging=-1;token=null;DragCancel.End(this);ReleaseMouseCapture();e.Handled=true;}
 void Cancel(){if(token is { } t)panel.Cancel(t);token=null;dragging=-1;DragCancel.End(this);ReleaseMouseCapture();InvalidateVisual();}
 protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);if(dragging>=0)Cancel();}
 protected override void OnMouseRightButtonDown(MouseButtonEventArgs e){if(dragging<0)return;Cancel();e.Handled=true;}
 protected override void OnKeyDown(KeyEventArgs e){if(e.Key!=Key.Escape||dragging<0)return;Cancel();e.Handled=true;}
}
