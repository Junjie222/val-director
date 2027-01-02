using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// Editor overlay only. Move uses the white center dot for free move or coloured world axes; rotation rings follow the
// selected object's local axes and attachment with live hover feedback and edge-on screen-drag fallback. For selected
// actors, also draws their keyed movement path and handles interactive click-on-floor waypoint drawing.
sealed class SceneObjectGizmo : FrameworkElement
{
 enum HandleKind{Axis,Ring,FreeMove}
 readonly record struct Handle(HandleKind Kind,Point A,Point B,Vector3D Axis,Brush Ink,double Length,Point3D Origin,Vector3D Normal,bool IsActor);
 readonly record struct WaypointHit(Point Screen,long TimeMs,bool IsStart,bool IsEnd,bool IsPause,string Label);
 readonly SceneObjectsPanel panel;readonly Func<ReplayFrame?> frame;readonly List<Handle> axes=[];readonly List<WaypointHit> waypoints=[];
 Handle? dragging;Point last;object? token;CameraPose? dragCamera;Vector3D? radial;double rotationRaw,rotationApplied,axisAppliedCm;
 // Free-move state (dragging the center white dot).
 Point3D freeStartPos,freeCurrentPos;Point3D? freeLastHit;Vector3D freePlaneNormal;double freePlaneMinCos,freePlaneMaxDist;bool freeUseFloorPlane;
 // Live hover state so the director always sees which handle is about to be grabbed.
 Point? hoverScreen;Point3D? drawPreviewGround;int hoveredWaypoint=-1;HandleKind? hoveredKind;Vector3D hoveredAxis;

 const double FreeDotHitRadius=14,AxisHitRadius=11,RingHitRadius=14,AxisDeadZoneT=.18;

 static readonly Pen coneOuter=ConePen(Color.FromArgb(220,255,205,90),1.5,false),coneInner=ConePen(Color.FromArgb(180,255,239,186),1,true),coneShadow=ConePen(Color.FromArgb(140,0,0,0),3.5,false);
 static readonly Pen pathShadow=PathPen(Color.FromArgb(150,0,0,0),4.6,false),pathPreview=PathPen(Color.FromArgb(215,96,178,255),2,true);
 static readonly Pen pathWalkAhead=PathPen(Color.FromArgb(230,82,168,255),2.4,false),pathWalkPast=PathPen(Color.FromArgb(120,82,168,255),2,false);
 static readonly Pen pathRunAhead=PathPen(Color.FromArgb(240,245,172,56),3.1,false),pathRunPast=PathPen(Color.FromArgb(125,245,172,56),2.4,false);
 static readonly Pen pathCrouchAhead=PathPen(Color.FromArgb(225,84,212,184),2.1,false),pathCrouchPast=PathPen(Color.FromArgb(115,84,212,184),1.8,false);
 static readonly Pen chevronPen=PathPen(Color.FromArgb(210,255,255,255),1.5,false);
 static readonly Pen freeHalo=PathPen(Color.FromArgb(225,96,178,255),2.2,false);
 static readonly Pen hoverGlow=PathPen(Color.FromArgb(110,255,255,255),7,false);
 static readonly Pen whiteEdge=PathPen(Color.FromArgb(235,255,255,255),1.5,false);
 static readonly Pen darkEdge=PathPen(Color.FromArgb(215,0,0,0),1.5,false);
 static readonly Brush pillBack=Frozen(new SolidColorBrush(Color.FromArgb(210,16,18,22)));
 static readonly Pen pillBorder=PathPen(Color.FromArgb(195,76,136,214),1,false);
 static readonly Brush dotWalk=Frozen(new SolidColorBrush(Color.FromRgb(82,168,255)));
 static readonly Brush dotEnd=Frozen(new SolidColorBrush(Color.FromRgb(245,172,56)));
 static readonly Brush dotPause=Frozen(new SolidColorBrush(Color.FromRgb(235,235,235)));
 static readonly Brush hudBack=Frozen(new SolidColorBrush(Color.FromArgb(215,18,20,24)));

 static T Frozen<T>(T f) where T:Freezable{f.Freeze();return f;}
 static Pen ConePen(Color colour,double width,bool dashed){var pen=new Pen(new SolidColorBrush(colour),width);if(dashed)pen.DashStyle=DashStyles.Dash;pen.Freeze();return pen;}
 static Pen PathPen(Color colour,double width,bool dashed){var pen=new Pen(new SolidColorBrush(colour),width){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};if(dashed)pen.DashStyle=DashStyles.Dash;pen.Freeze();return pen;}
 static bool SameAxis(Vector3D a,Vector3D b)=>Math.Abs(a.X-b.X)<.01&&Math.Abs(a.Y-b.Y)<.01&&Math.Abs(a.Z-b.Z)<.01;
 static string AxisName(Vector3D axis,bool rotation)=>rotation?(axis.X>.5?"Roll":axis.Y>.5?"Pitch":"Yaw"):(axis.X>.5?"X":axis.Y>.5?"Y":"Z");
 static Brush BrightAxisInk(Vector3D axis)=>axis.X>.5?TimelineInk.B(0xFFFF7A7A):axis.Y>.5?TimelineInk.B(0xFFA6FF9E):TimelineInk.B(0xFF70D8FF);

 public SceneObjectGizmo(SceneObjectsPanel panel,Func<ReplayFrame?> frame)
 {
  this.panel=panel;this.frame=frame;Focusable=true;Cursor=Cursors.SizeAll;
  ToolTip="Drag white center dot: free move. Drag X/Y/Z axis: move along axis. G: move, R: rotate rings. Shift: fine, Ctrl: 5° snap. Esc or right-click cancels.";
 }

 protected override void OnRender(DrawingContext dc)
 {
  axes.Clear();waypoints.Clear();
  if(frame() is not { } f||panel.SelectedId is not { } id)return;
  var pose=SceneObjects.At(RenderSettings.CompositionAt(f.TimeMs),f.TimeMs).FirstOrDefault(p=>p.Object.Id==id);
  if(pose is null||pose.Object.Kind=="paint")return;
  var pos=pose.Position;var camera=f.Camera;var isActor=pose.Object.Kind=="actor";
  var dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;

  // Draw actor path & interactive draw-path preview even if the actor itself is behind the camera.
  if(isActor)
  {
   DrawActorPath(dc,camera,f.TimeMs,dpi);
   if(panel.DrawingActorPath)DrawPathToolOverlay(dc,camera,dpi);
  }

  if(pose.Object.Kind=="spot")
  {
   foreach(var (a,b,inner) in ConeSegments(pose))
    if(PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,a) is { } from&&PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,b) is { } to)
    {dc.DrawLine(coneShadow,from,to);dc.DrawLine(inner?coneInner:coneOuter,from,to);}
  }

  var size=Math.Clamp((pos-new Point3D(camera.X,camera.Y,camera.Z)).Length*.1,20,250);
  var origin=PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,pos);
  if(origin is not { } start)return;

  var validHover=hoveredKind is { } hk&&(panel.RotationMode?hk==HandleKind.Ring:hk!=HandleKind.Ring)?hk:(HandleKind?)null;
  var activeKind=dragging?.Kind??validHover;
  var activeAxis=dragging?.Axis??hoveredAxis;
  var anyHighlighted=activeKind is not null;
  var shadow=new Pen(Brushes.Black,5);var edge=new Pen(Brushes.Black,1);

  foreach(var (axis,ink) in new (Vector3D,Brush)[]{(new(1,0,0),Brushes.IndianRed),(new(0,1,0),Brushes.LightGreen),(new(0,0,1),Brushes.DeepSkyBlue)})
  {
   var isLit=panel.RotationMode?activeKind==HandleKind.Ring&&SameAxis(activeAxis,axis):activeKind==HandleKind.Axis&&SameAxis(activeAxis,axis);
   var dim=anyHighlighted&&!isLit;
   var strokeInk=isLit?BrightAxisInk(axis):ink;
   var strokeWidth=isLit?(panel.RotationMode?4.0:4.4):(panel.RotationMode?2.5:3.0);
   var stroke=new Pen(strokeInk,strokeWidth){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
   if(dim)dc.PushOpacity(.48);
   if(panel.RotationMode)
   {
    var normal=pose.Direction(axis);var u=pose.Direction(axis.X==1?new(0,1,0):axis.Y==1?new(0,0,1):new(1,0,0));var v=Vector3D.CrossProduct(normal,u);v.Normalize();
    Point3D Ring(int i){var angle=i*Math.PI/32;return pos+(u*Math.Cos(angle)+v*Math.Sin(angle))*size;}
    for(var i=0;i<64;i++)if(PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,Ring(i)) is { } a&&PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,Ring(i+1)) is { } b)
    {
     axes.Add(new(HandleKind.Ring,a,b,axis,ink,360d/64,pos,normal,isActor));
     if(isLit)dc.DrawLine(hoverGlow,a,b);
     dc.DrawLine(shadow,a,b);dc.DrawLine(stroke,a,b);
    }
   }
   else if(PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,pos+axis*size) is { } end&&(end-start).Length>=12)
   {
    axes.Add(new(HandleKind.Axis,start,end,axis,ink,size,pos,axis,isActor));
    if(isLit)dc.DrawLine(hoverGlow,start,end);
    dc.DrawLine(shadow,start,end);dc.DrawLine(stroke,start,end);
    dc.DrawEllipse(strokeInk,edge,end,isLit?6:4.5,isLit?6:4.5);
   }
   if(dim)dc.Pop();
  }

  // Dedicated FreeMove handle on the center white dot (tested STRICTLY FIRST before X/Y/Z axes in Pick).
  if(!panel.RotationMode)
  {
   var normal=isActor?new Vector3D(0,0,1):NativeStage.CameraBasis(camera).Forward;
   axes.Add(new(HandleKind.FreeMove,start,start,default,Brushes.White,size,pos,normal,isActor));
   var lit=activeKind==HandleKind.FreeMove;
   var r=lit?7.0:5.5;
   if(lit)
   {
    dc.DrawEllipse(TimelineInk.B(0x4052A8FF),freeHalo,start,r+4,r+4);
   }
   dc.DrawEllipse(Brushes.White,darkEdge,start,r,r);
  }
  else
  {
   dc.DrawEllipse(Brushes.White,edge,start,4,4);
  }

  // Live hover / drag pill next to the pointer so the director sees exact feedback before and during manipulation.
  if(!panel.DrawingActorPath)DrawManipulationHud(dc,start,dpi,validHover);
 }

 void DrawManipulationHud(DrawingContext dc,Point originScreen,double dpi,HandleKind? validHover)
 {
  if(dragging is { } drag)
  {
   var anchor=hoverScreen is { } p?new Point(p.X+16,p.Y-24):new Point(originScreen.X,originScreen.Y-28);
   var fine=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?" · fine":"";
   string text;
   if(drag.Kind==HandleKind.Ring)
   {
    var snap=Keyboard.Modifiers.HasFlag(ModifierKeys.Control)?" · 5° snap":"";
    var sign=rotationApplied>=0?"+":"";
    text=$"{AxisName(drag.Axis,true)} {sign}{rotationApplied:0.0}°{snap}{fine}";
   }
   else if(drag.Kind==HandleKind.FreeMove)
   {
    var moved=drag.IsActor?ActorPathing.FlatDist(freeStartPos,freeCurrentPos):(freeCurrentPos-freeStartPos).Length;
    text=moved>=100?$"Free move · {moved/100:0.00} m{fine}":$"Free move · {moved:0} cm{fine}";
   }
   else
   {
    var sign=axisAppliedCm>=0?"+":"";
    text=Math.Abs(axisAppliedCm)>=100?$"{AxisName(drag.Axis,false)} {sign}{axisAppliedCm/100:0.00} m{fine}":$"{AxisName(drag.Axis,false)} {sign}{axisAppliedCm:0} cm{fine}";
   }
   DrawPill(dc,ClampPill(anchor),text,dpi,true);
  }
  else if(validHover is { } kind&&hoverScreen is { } hp)
  {
   var text=kind switch
   {
    HandleKind.FreeMove=>"Drag: free move",
    HandleKind.Ring=>$"Drag: rotate {AxisName(hoveredAxis,true)}",
    _=>$"Drag: move {AxisName(hoveredAxis,false)}"
   };
   DrawPill(dc,ClampPill(new(hp.X+16,hp.Y-20)),text,dpi,false);
  }
 }

 Point ClampPill(Point p)=>new(Math.Clamp(p.X,70,Math.Max(70,ActualWidth-70)),Math.Clamp(p.Y,18,Math.Max(18,ActualHeight-18)));

 void DrawActorPath(DrawingContext dc,CameraPose camera,long nowMs,double dpi)
 {
  var route=panel.SelectedActorRoute();
  if(route is null||route.Samples.Count<2)return;
  var lift=new Vector3D(0,0,4);

  // Draw lifted floor-hugging route segments color-coded by gait/speed, dimmed behind the playhead.
  double chevronAccum=0;
  for(var i=1;i<route.Samples.Count;i++)
  {
   var a=route.Samples[i-1];var b=route.Samples[i];
   if(PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,a.Position+lift) is not { } pa||
      PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,b.Position+lift) is not { } pb)continue;
   var ahead=b.TimeMs>=nowMs;
   var avgSpeed=(a.SpeedCmS+b.SpeedCmS)*.5;
   var crouched=(a.Crouch+b.Crouch)*.5>=.5;
   var pen=crouched?(ahead?pathCrouchAhead:pathCrouchPast):avgSpeed>=255?(ahead?pathRunAhead:pathRunPast):(ahead?pathWalkAhead:pathWalkPast);
   dc.DrawLine(pathShadow,pa,pb);
   dc.DrawLine(pen,pa,pb);

   // Subtle direction chevron every ~260 cm along visible stretches.
   chevronAccum+=ActorPathing.FlatDist(a.Position,b.Position);
   var seg2=pb-pa;
   if(chevronAccum>=260&&seg2.Length>=16)
   {
    chevronAccum=0;
    var dir=seg2/seg2.Length;var perp=new Vector(-dir.Y,dir.X);
    var tip=pa+seg2*.5+dir*4;
    var left=tip-dir*7+perp*4.5;var right=tip-dir*7-perp*4.5;
    dc.DrawLine(chevronPen,left,tip);dc.DrawLine(chevronPen,right,tip);
   }
  }

  // Draw waypoint markers (start, corners/pauses, destination) + compact timestamp pills.
  for(var i=0;i<route.Waypoints.Count;i++)
  {
   var wp=route.Waypoints[i];
   if(PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,wp.Position+lift) is not { } pt)continue;
   var label=wp.IsEnd?$"{TimelineInk.Clock(wp.TimeMs,false)} · {route.DistanceCm/100:0.0} m":TimelineInk.Clock(wp.TimeMs,false);
   var idx=waypoints.Count;
   waypoints.Add(new(pt,wp.TimeMs,wp.IsStart,wp.IsEnd,wp.IsPause,label));
   var hovered=idx==hoveredWaypoint;
   var r=(wp.IsEnd?5.2:wp.IsStart?4.2:3.6)+(hovered?1.5:0);
   dc.DrawEllipse(TimelineInk.B(0x90000000),null,pt,r+2,r+2);
   var fill=hovered?Brushes.White:wp.IsEnd?dotEnd:wp.IsPause?dotPause:dotWalk;
   dc.DrawEllipse(fill,wp.IsEnd||wp.IsStart?whiteEdge:darkEdge,pt,r,r);
   if(wp.IsStart||wp.IsEnd||hovered)DrawPill(dc,new(pt.X,pt.Y-r-14),label,dpi,hovered);
  }
 }

 void DrawPathToolOverlay(DrawingContext dc,CameraPose camera,double dpi)
 {
  var lift=new Vector3D(0,0,4);
  if(drawPreviewGround is { } target)
  {
   if(panel.ActorPathAnchor() is { } anchor&&
      PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,anchor+lift) is { } aPt&&
      PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,target+lift) is { } bPt)
   {
    dc.DrawLine(pathShadow,aPt,bPt);
    dc.DrawLine(pathPreview,aPt,bPt);
   }
   if(PlayerTagsOverlay.Project(camera,ActualWidth,ActualHeight,target+lift) is { } tPt)
   {
    dc.DrawEllipse(TimelineInk.B(0x4052A8FF),whiteEdge,tPt,6.5,6.5);
    if(panel.ActorPathAnchor() is { } from)
    {
     var dist=ActorPathing.FlatDist(from,target);
     var spd=Math.Max(40,SceneObjectsPanel.ActorPathSpeedChoice);
     var badge=$"+{dist/100:0.0} m · {dist/spd:0.0} s ({ActorPathing.GaitLabel(SceneObjectsPanel.ActorPathGaitChoice)})";
     DrawPill(dc,new(tPt.X,tPt.Y-18),badge,dpi,true);
    }
   }
  }
  // Compact corner HUD banner (mirrors GTA 6 Director DrawWalkTool).
  if(ActualHeight>60)
  {
   var gait=ActorPathing.GaitLabel(SceneObjectsPanel.ActorPathGaitChoice);
   var text=$"Draw path ({gait}) · Click floor to add waypoint · Esc or right-click to finish";
   var ft=new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,TimelineInk.UiBold,11.5,TimelineInk.B(0xFFE8EEF5),dpi);
   var box=new Rect(14,ActualHeight-ft.Height-28,ft.Width+20,ft.Height+14);
   dc.DrawRoundedRectangle(hudBack,pillBorder,box,5,5);
   dc.DrawText(ft,new(box.X+10,box.Y+7));
  }
 }

 static void DrawPill(DrawingContext dc,Point center,string text,double dpi,bool accent)
 {
  var ft=new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,TimelineInk.UiBold,10.5,TimelineInk.B(accent?0xFFFFFFFFu:0xFFDCE4EEu),dpi);
  var w=ft.Width+10;var h=ft.Height+4;
  var rect=new Rect(Math.Round(center.X-w/2),Math.Round(center.Y-h/2),w,h);
  dc.DrawRoundedRectangle(pillBack,accent?pillBorder:darkEdge,rect,3,3);
  dc.DrawText(ft,new(rect.X+5,rect.Y+2));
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
 {
  // Check the center white FreeMove dot STRICTLY FIRST with a generous 14 px hitbox so clicking near the center never grabs X/Y/Z.
  for(var i=axes.Count-1;i>=0;i--)
  {
   if(axes[i].Kind==HandleKind.FreeMove&&(p-axes[i].A).Length<=FreeDotHitRadius)return i;
  }
  var pick=-1;var best=double.PositiveInfinity;
  for(var i=axes.Count-1;i>=0;i--)
  {
   var a=axes[i];if(a.Kind==HandleKind.FreeMove)continue;
   var d=a.B-a.A;if(d.LengthSquared<.01)continue;
   var rawT=Vector.Multiply(p-a.A,d)/d.LengthSquared;
   // Leave a clean dead-zone around the center dot so axis lines only capture outside the center handle.
   if(a.Kind==HandleKind.Axis&&(rawT<AxisDeadZoneT||(p-a.A).Length<=FreeDotHitRadius))continue;
   var t=Math.Clamp(rawT,a.Kind==HandleKind.Axis?AxisDeadZoneT:0,1);
   var distance=(p-(a.A+d*t)).Length;
   var reach=a.Kind==HandleKind.Ring?RingHitRadius:AxisHitRadius;
   if(distance<reach&&distance<best){best=distance;pick=i;}
  }
  return pick;
 }

 int PickWaypoint(Point p)
 {
  var best=10d;var pick=-1;
  for(var i=waypoints.Count-1;i>=0;i--)
  {
   var d=(p-waypoints[i].Screen).Length;
   if(d<best){best=d;pick=i;}
  }
  return pick;
 }

 protected override HitTestResult? HitTestCore(PointHitTestParameters hit)
  =>dragging is not null||panel.PickingScreenPart||panel.DrawingActorPath||Pick(hit.HitPoint)>=0||PickWaypoint(hit.HitPoint)>=0?new PointHitTestResult(this,hit.HitPoint):null;

 // Picking a screen part of an own model: the click's camera ray.
 internal static Vector3D Ray(CameraPose c,Point pointer,double width,double height)
 {var basis=NativeStage.CameraBasis(c);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var tanH=Math.Tan(c.Fov*Math.PI/360);var tanV=tanH*height/width;var ray=basis.Forward+right*((2*pointer.X/width-1)*tanH)+basis.Up*((1-2*pointer.Y/height)*tanV);ray.Normalize();return ray;}

 Point3D? IntersectPlane(Point pointer,CameraPose c,Point3D planeOrigin,Vector3D planeNormal,double minCos,double maxDistance)
 {
  if(ActualWidth<=0||ActualHeight<=0)return null;
  var eye=new Point3D(c.X,c.Y,c.Z);var ray=Ray(c,pointer,ActualWidth,ActualHeight);
  var denom=Vector3D.DotProduct(ray,planeNormal);if(Math.Abs(denom)<minCos)return null;
  var t=Vector3D.DotProduct(planeOrigin-eye,planeNormal)/denom;if(t<=1||t>maxDistance)return null;
  return eye+ray*t;
 }

 protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
 {
  var pt=e.GetPosition(this);
  hoverScreen=pt;
  if(panel.PickingScreenPart)
  {
   if(frame() is { } pf&&ActualWidth>0&&ActualHeight>0)panel.PickScreenPart(new(pf.Camera.X,pf.Camera.Y,pf.Camera.Z),Ray(pf.Camera,pt,ActualWidth,ActualHeight));
   else panel.CancelPick();
   InvalidateVisual();e.Handled=true;return;
  }
  if(panel.DrawingActorPath)
  {
   if(frame() is { } df&&ActualWidth>0&&ActualHeight>0&&SceneObjectsPanel.GroundPointFromRay(new(df.Camera.X,df.Camera.Y,df.Camera.Z),Ray(df.Camera,pt,ActualWidth,ActualHeight)) is { } ground)
   {
    drawPreviewGround=ground;
    panel.ActorDrawPathClick(ground);
    Focus();InvalidateVisual();
   }
   e.Handled=true;return;
  }
  var i=Pick(pt);
  if(i<0)
  {
   var wp=PickWaypoint(pt);
   if(wp>=0){panel.SeekTo(waypoints[wp].TimeMs);InvalidateVisual();e.Handled=true;}
   return;
  }
  dragging=axes[i];last=pt;dragCamera=frame()?.Camera;rotationRaw=rotationApplied=axisAppliedCm=0;token=new();
  if(dragging.Value.Kind==HandleKind.Ring)
  {
   radial=RingPoint(last,dragging.Value);
  }
  else if(dragging.Value.Kind==HandleKind.FreeMove&&dragCamera is { } cam)
  {
   freeStartPos=freeCurrentPos=dragging.Value.Origin;
   if(dragging.Value.IsActor&&IntersectPlane(pt,cam,freeStartPos,new(0,0,1),.08,5000) is { } floorHit)
   {
    freePlaneNormal=new(0,0,1);freePlaneMinCos=.06;freePlaneMaxDist=5000;freeUseFloorPlane=true;freeLastHit=floorHit;
   }
   else
   {
    freePlaneNormal=NativeStage.CameraBasis(cam).Forward;freePlaneMinCos=.05;freePlaneMaxDist=20000;freeUseFloorPlane=false;
    freeLastHit=IntersectPlane(pt,cam,freeStartPos,freePlaneNormal,freePlaneMinCos,freePlaneMaxDist);
   }
  }
  Focus();CaptureMouse();DragCancel.Begin(this,()=>{Cancel();return true;});InvalidateVisual();e.Handled=true;
 }

 Vector3D? RingPoint(Point pointer,Handle handle)
 {
  if(dragCamera is not { } c||ActualWidth<=0||ActualHeight<=0)return null;var basis=NativeStage.CameraBasis(c);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var tanH=Math.Tan(c.Fov*Math.PI/360);var ray=basis.Forward+right*((2*pointer.X/ActualWidth-1)*tanH)+basis.Up*((1-2*pointer.Y/ActualHeight)*tanH*ActualHeight/ActualWidth);ray.Normalize();
  return SceneObjectTransforms.PlanePoint(new(c.X,c.Y,c.Z),ray,handle.Origin,handle.Normal);
 }

 protected override void OnMouseMove(MouseEventArgs e)
 {
  var p=e.GetPosition(this);
  hoverScreen=p;
  if(dragging is not { } a||token is null)
  {
   var dirty=false;
   if(panel.DrawingActorPath)
   {
    Cursor=Cursors.Cross;
    Point3D? nextGround=null;
    if(frame() is { } df&&ActualWidth>0&&ActualHeight>0)nextGround=SceneObjectsPanel.GroundPointFromRay(new(df.Camera.X,df.Camera.Y,df.Camera.Z),Ray(df.Camera,p,ActualWidth,ActualHeight));
    if(nextGround!=drawPreviewGround){drawPreviewGround=nextGround;dirty=true;}
    if(hoveredKind is not null){hoveredKind=null;dirty=true;}
   }
   else
   {
    if(drawPreviewGround is not null){drawPreviewGround=null;dirty=true;}
    var hitHandle=Pick(p);
    HandleKind? nextKind=hitHandle>=0?axes[hitHandle].Kind:null;
    var nextAxis=hitHandle>=0?axes[hitHandle].Axis:default;
    var nextWp=hitHandle<0?PickWaypoint(p):-1;
    Cursor=nextKind switch
    {
     HandleKind.FreeMove=>Cursors.SizeAll,
     HandleKind.Ring or HandleKind.Axis=>Cursors.Hand,
     _=>nextWp>=0?Cursors.Hand:Cursors.SizeAll
    };
    if(nextKind!=hoveredKind||(nextKind is not null&&!SameAxis(nextAxis,hoveredAxis)))
    {
     hoveredKind=nextKind;hoveredAxis=nextAxis;dirty=true;
    }
    else if(nextKind is not null)
    {
     // Follow the cursor smoothly with the compact hover hint pill.
     dirty=true;
    }
    if(nextWp!=hoveredWaypoint){hoveredWaypoint=nextWp;dirty=true;}
   }
   if(dirty)InvalidateVisual();
   return;
  }

  var fine=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?.1:1;
  if(a.Kind==HandleKind.FreeMove)
  {
   if(dragCamera is { } cam&&IntersectPlane(p,cam,freeStartPos,freePlaneNormal,freePlaneMinCos,freePlaneMaxDist) is { } hit)
   {
    if(freeLastHit is { } prevHit)
    {
     var targetPos=freeCurrentPos+(hit-prevHit)*fine;
     if(a.IsActor)
     {
      if(WorldRays.Current is { } rays&&rays.Hit(new(targetPos.X,targetPos.Y,freeCurrentPos.Z+120),new(0,0,-1),240) is { } floor&&floor.Normal.Z>=.45)
       targetPos=new(targetPos.X,targetPos.Y,freeCurrentPos.Z+120-floor.Distance);
      else if(freeUseFloorPlane)
       targetPos=new(targetPos.X,targetPos.Y,freeCurrentPos.Z);
     }
     var delta=targetPos-freeCurrentPos;
     if(delta.LengthSquared>1e-12){panel.Move(delta,token);freeCurrentPos=targetPos;}
    }
    freeLastHit=hit;
   }
  }
  else if(a.Kind==HandleKind.Ring)
  {
   var d=a.B-a.A;
   var edgeOn=dragCamera is { } cam&&Math.Abs(Vector3D.DotProduct(NativeStage.CameraBasis(cam).Forward,a.Normal))<.22;
   var next=edgeOn?null:RingPoint(p,a);
   double amount;
   if(radial is { } before&&next is { } after)
   {
    var ang=SceneObjectTransforms.SignedAngle(before,after,a.Normal);
    amount=Math.Abs(ang)>45?(p.X-last.X)*.45:ang;
   }
   else
   {
    // Edge-on fallback: smooth screen-space drag so shallow rings never jump or lock up.
    amount=d.LengthSquared>1?Vector.Multiply(p-last,d)/Math.Sqrt(d.LengthSquared)*.55:(p.X-last.X)*.45;
   }
   radial=next;rotationRaw+=amount*fine;
   var target=Keyboard.Modifiers.HasFlag(ModifierKeys.Control)?Math.Round(rotationRaw/5)*5:rotationRaw;
   panel.Rotate(a.Axis,target-rotationApplied,token);rotationApplied=target;
  }
  else
  {
   var d=a.B-a.A;
   if(d.LengthSquared>1)
   {
    var step=Vector.Multiply(p-last,d)/d.LengthSquared*a.Length*fine;
    panel.Move(a.Axis*step,token);
    axisAppliedCm+=step;
   }
  }
  last=p;InvalidateVisual();e.Handled=true;
 }

 protected override void OnMouseLeave(MouseEventArgs e)
 {
  base.OnMouseLeave(e);
  if(dragging is null&&(hoveredKind is not null||hoveredWaypoint>=0||drawPreviewGround is not null))
  {
   hoveredKind=null;hoveredAxis=default;hoveredWaypoint=-1;drawPreviewGround=null;hoverScreen=null;InvalidateVisual();
  }
 }

 protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
 {
  if(dragging is null)return;
  dragging=null;token=null;radial=null;dragCamera=null;freeLastHit=null;axisAppliedCm=0;
  DragCancel.End(this);ReleaseMouseCapture();InvalidateVisual();e.Handled=true;
 }

 void Cancel()
 {
  if(token is { } t)panel.Cancel(t);
  token=null;dragging=null;radial=null;dragCamera=null;freeLastHit=null;axisAppliedCm=0;
  DragCancel.End(this);ReleaseMouseCapture();InvalidateVisual();
 }

 protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);if(dragging is not null)Cancel();}

 protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
 {
  if(dragging is not null){Cancel();e.Handled=true;return;}
  if(panel.DrawingActorPath){drawPreviewGround=null;panel.EndActorPathTool();InvalidateVisual();e.Handled=true;}
 }

 protected override void OnKeyDown(KeyEventArgs e)
 {
  if(e.Key==Key.Escape&&panel.PickingScreenPart){panel.CancelPick();e.Handled=true;return;}
  if(panel.DrawingActorPath&&e.Key is Key.Escape or Key.Enter){drawPreviewGround=null;panel.EndActorPathTool();InvalidateVisual();e.Handled=true;return;}
  if(e.Key!=Key.Escape||dragging is null)return;
  Cancel();e.Handled=true;
 }
}
