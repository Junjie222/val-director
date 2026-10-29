using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// Labels players at their recorded positions, projected exactly like GpuWorldRenderer's vertex shader (eye/forward/right/up basis from
// NativeStage.CameraBasis, horizontal FOV, tanV = tanH * height / width, 1 cm near plane). Points on or behind the near plane are hidden.
// Positions are recorded; the head anchor height is a presentation estimate (MatchData.TagAnchorCm).
sealed class PlayerTagsOverlay : FrameworkElement
{
 internal readonly record struct TagInfo(string Label,Point Screen,uint Argb,double DepthCm);
 readonly List<TagInfo> tags=[];double sourceWidth=1,sourceHeight=1;
 static readonly Typeface face=new(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
 public PlayerTagsOverlay()
 {
  IsHitTestVisible=false;SnapsToDevicePixels=true;
  // Labels are drawn as text outlines (FormattedText.BuildGeometry), not glyph runs: glyph-run rasterisation differed by a few pixels between
  // processes, geometry does not. Tags are a preview overlay only and are never baked into exports.
 }
 internal IReadOnlyList<TagInfo> VisibleTags=>tags;
 // Screen position in a width x height image (top-left origin, y down), or null on/behind the near plane.
 public static Point? Project(CameraPose camera,double width,double height,Point3D nativeCm)
 {
  if(width<=0||height<=0)return null;
  var basis=NativeStage.CameraBasis(camera);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();
  var tanH=Math.Tan(camera.Fov*Math.PI/360);var tanV=tanH*height/width;var delta=nativeCm-new Point3D(camera.X,camera.Y,camera.Z);
  var depth=Vector3D.DotProduct(delta,basis.Forward);if(!(depth>1))return null;
  var x=Vector3D.DotProduct(delta,right)/(tanH*depth);var y=Vector3D.DotProduct(delta,basis.Up)/(tanV*depth);
  return new Point((x+1)/2*width,(1-y)/2*height);
 }
 public void Update(CameraPose camera,double width,double height,IEnumerable<(string Label,Point3D NativeHeadCm,uint Argb)> players)
 {
  tags.Clear();sourceWidth=Math.Max(1,width);sourceHeight=Math.Max(1,height);
  var basis=NativeStage.CameraBasis(camera);var eye=new Point3D(camera.X,camera.Y,camera.Z);
  foreach(var (label,head,argb) in players)
   if(Project(camera,width,height,head) is { } p&&p.X>=-60&&p.X<=width+60&&p.Y>=-30&&p.Y<=height+30)tags.Add(new(label,p,argb,Vector3D.DotProduct(head-eye,basis.Forward)));
  tags.Sort((a,b)=>b.DepthCm.CompareTo(a.DepthCm));// far first, near on top
  InvalidateVisual();
 }
 public void Clear(){tags.Clear();InvalidateVisual();}
 // Per-frame cost: measured text and frozen glyph geometry are cached per (label, size, dpi), inks per colour, the marker per overlay.
 readonly Dictionary<(string,double,double),(Size Size,Geometry Glyphs)> textCache=[];static readonly Dictionary<uint,(SolidColorBrush Brush,Pen Pen,Pen Leader)> inks=[];
 static readonly SolidColorBrush Back=Frozen(new SolidColorBrush(Color.FromArgb(200,16,18,22)));static readonly Geometry Marker=MarkerGeometry();
 static T Frozen<T>(T f) where T:Freezable{f.Freeze();return f;}
 static Geometry MarkerGeometry(){var g=new StreamGeometry();using(var c=g.Open()){c.BeginFigure(new Point(-5,-7),true,true);c.LineTo(new Point(5,-7),true,false);c.LineTo(new Point(0,0),true,false);}g.Freeze();return g;}
 (Size Size,Geometry Glyphs) TextOf(string label,double size,double dpi)
 {
  if(textCache.TryGetValue((label,size,dpi),out var v))return v;var t=new FormattedText(label,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,face,size,Brushes.White,dpi);var g=t.BuildGeometry(new Point(0,0));g.Freeze();
  v=(new Size(t.Width,t.Height),g);if(textCache.Count<512)textCache[(label,size,dpi)]=v;return v;
 }
 static (SolidColorBrush Brush,Pen Pen,Pen Leader) Ink(uint argb){lock(inks){if(inks.TryGetValue(argb,out var i))return i;var b=Frozen(new SolidColorBrush(Argb(argb)));i=(b,Frozen(new Pen(b,1.5)),Frozen(new Pen(b,1)));if(inks.Count<256)inks[argb]=i;return i;}}
 static Color Argb(uint v)=>Color.FromArgb((byte)(v>>24),(byte)(v>>16),(byte)(v>>8),(byte)v);
 // Pill layout: nearest tags claim the spot just above their marker first; a later (farther) tag that would overlap moves up above the
 // pills it hits and keeps a thin leader to its marker. Tags fade from 1.0 within 20 m to 0.55 beyond 60 m. Drawn far first, near on top.
 internal readonly record struct TagLayout(TagInfo Tag,Point Anchor,Rect Box,double Opacity,bool Moved);
 internal IReadOnlyList<TagLayout> Layout(double sx,double sy,Func<string,double,Size> measure)
 {
  var placed=new List<TagLayout>();
  foreach(var tag in tags.AsEnumerable().Reverse())
  {
   var p=new Point(Math.Round(tag.Screen.X*sx),Math.Round(tag.Screen.Y*sy));var m=tag.DepthCm/100;var size=measure(tag.Label,m<15?12.0:m<40?11.0:10.0);
   var w=size.Width+12;var h=size.Height+4;var box=new Rect(Math.Round(p.X-w/2),Math.Round(p.Y-h-9),w,h);var moved=false;
   for(var guard=0;guard<placed.Count+1;guard++){var hit=placed.FirstOrDefault(o=>o.Box.IntersectsWith(new Rect(box.X-2,box.Y-2,box.Width+4,box.Height+4)));if(hit.Tag.Label is null)break;box.Y=hit.Box.Y-h-3;moved=true;}
   placed.Add(new(tag,p,box,m<=20?1:m>=60?.55:1-.45*(m-20)/40,moved));
  }
  placed.Reverse();return placed;
 }
 protected override void OnRender(DrawingContext dc)
 {
  if(tags.Count==0)return;
  var sx=ActualWidth>0?ActualWidth/sourceWidth:1;var sy=ActualHeight>0?ActualHeight/sourceHeight:1;var dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
  foreach(var item in Layout(sx,sy,(label,size)=>TextOf(label,size,dpi).Size))
  {
   var tag=item.Tag;var p=item.Anchor;var box=item.Box;var m=tag.DepthCm/100;var ink=Ink(tag.Argb);
   dc.PushOpacity(item.Opacity);
   if(item.Moved)dc.DrawLine(ink.Leader,new Point(p.X+.5,p.Y-7),new Point(p.X+.5,box.Bottom));
   dc.PushTransform(new TranslateTransform(p.X,p.Y));dc.DrawGeometry(ink.Brush,null,Marker);dc.Pop();
   dc.DrawRoundedRectangle(Back,ink.Pen,box,3,3);dc.DrawRectangle(ink.Brush,null,new Rect(box.X+1,box.Y+1,3,box.Height-2));
   dc.PushTransform(new TranslateTransform(box.X+7,box.Y+2));dc.DrawGeometry(Brushes.White,null,TextOf(tag.Label,m<15?12.0:m<40?11.0:10.0,dpi).Glyphs);dc.Pop();dc.Pop();
  }
 }
}
