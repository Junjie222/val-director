using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// VALORANT-style crosshair. Sizes are VALORANT's own units: pixels at 1080p, scaled by frame height / 1080 (minimum 1 px).
// This tool does not read the player's own crosshair settings from the replay (not decoded), so only VALORANT's default crosshair is offered (see Note).
// The settings are VALORANT's documented defaults; the pixel rules below are this tool's own and were not compared with an in-game capture.
public sealed record CrosshairStyle(uint ColorArgb,bool Outlines,double OutlineOpacity,double OutlineThickness,bool CenterDot,double CenterDotSize,
 double InnerOpacity,double InnerLength,double InnerThickness,double InnerOffset,bool OuterLines,double OuterOpacity,double OuterLength,
 double OuterThickness,double OuterOffset)
{
 // Extra to the contract's 15 positional parameters (init-only, so the record's constructor and Deconstruct keep the contract's shape).
 public double CenterDotOpacity {get;init;}=1;
 // VALORANT's default primary crosshair: white, outlines on (0.5, 1), no centre dot, inner 0.8/6/2/3, outer 0.35/2/2/10. Drawn static: the
 // in-game movement and firing error (which only widen the lines while moving or shooting) are not reproduced.
 public static readonly CrosshairStyle ValorantDefault=new(0xFFFFFFFF,true,.5,1,false,2,.8,6,2,3,true,.35,2,2,10);
 // In a scope the game shows a small red dot instead (the default of its sniper settings).
 internal static readonly CrosshairStyle ScopeDot=new(0xFFFF0000,false,0,0,true,4,0,0,0,0,false,0,0,0,0){CenterDotOpacity=.75};
 internal static CrosshairStyle For(ReplayFrame frame)=>AimView.Scoped(frame)?ScopeDot:ValorantDefault;
}

// One exact integer-pixel rule set, used by both the export raster and the WPF overlay:
// - k = height/1080; every size v>0 becomes max(1, round(v*k)) px (half away from zero); v<=0 hides the part (offset 0 stays 0).
// - Per axis the centre is kept in doubled coordinates C2: the frame size if its parity matches the inner line thickness, else size-1
//   (half a pixel up/left), so an odd-thickness line sits on a whole pixel and an even one straddles the centre exactly.
// - Thickness span [floor((C2-T)/2), +T). Arms along +axis: [ceil(C2/2)+O, +L); along -axis: [floor(C2/2)-O-L, floor(C2/2)-O). Dot: [floor((C2-D)/2), +D).
// - Outline: every line rect grown by the outline thickness on all four sides. A pixel takes the first line that covers it (dot, inner, outer);
//   otherwise black at the outline opacity if any grown rect covers it. Each pixel is blended exactly once, so overlaps never double up.
// - Alpha byte a = round(opacity * colour alpha); premultiplied P = (c*a+127)/255; out = P + (d*(255-a)+127)/255 on every channel. That is
//   WPF's own 8-bit source-over rule (--verify-overlays checks it over all 65,536 d/a pairs), so the WPF overlay and the export raster agree to the bit.
public sealed class CrosshairSprite
{
 public int X {get;init;} public int Y {get;init;} public int Width {get;init;} public int Height {get;init;}
 // premultiplied BGRA, top-down, Width*Height*4. The sprite is cached and shared by every Draw and overlay, so callers only get a read-only view.
 internal byte[] Pbgra {get;init;}=[];public ReadOnlyMemory<byte> Pixels=>Pbgra;
 public int LinePx {get;init;} public int OutlinePx {get;init;}
 public string Geometry {get;init;}="";
}
public static class CrosshairRaster
{
 static readonly object gate=new();static (int W,int H,CrosshairStyle S,CrosshairSprite Sprite)? last;
 static int Px(double v,double k)=>v<=0||!double.IsFinite(v)?0:Math.Max(1,(int)Math.Round(v*k,MidpointRounding.AwayFromZero));
 internal static byte Premultiply(int c,int a)=>(byte)((c*a+127)/255);
 internal static byte Over(int p,int d,int a)=>(byte)(p+(d*(255-a)+127)/255);
 static byte Alpha(double opacity,uint argb)=>(byte)Math.Clamp((int)Math.Round(Math.Clamp(double.IsFinite(opacity)?opacity:0,0,1)*(argb>>24),MidpointRounding.AwayFromZero),0,255);
 public static CrosshairSprite Sprite(int width,int height,CrosshairStyle style)
 {
  ArgumentNullException.ThrowIfNull(style);if(width<1||height<1)throw new ArgumentOutOfRangeException(nameof(width),"Frame size must be positive.");
  lock(gate)if(last is { } hit&&hit.W==width&&hit.H==height&&hit.S==style)return hit.Sprite;
  var sprite=Build(width,height,style);lock(gate)last=(width,height,style,sprite);return sprite;
 }
 static CrosshairSprite Build(int width,int height,CrosshairStyle s)
 {
  var k=height/1080d;var li=Px(s.InnerLength,k);var ti=Px(s.InnerThickness,k);var oi=Px(s.InnerOffset,k);var lo=s.OuterLines?Px(s.OuterLength,k):0;var to=Px(s.OuterThickness,k);var oo=Px(s.OuterOffset,k);
  var dot=s.CenterDot?Px(s.CenterDotSize,k):0;var outline=s.Outlines?Px(s.OutlineThickness,k):0;
  var parity=li>0&&ti>0?ti:lo>0&&to>0?to:dot>0?dot:2;
  var cx=width%2==parity%2?width:width-1;var cy=height%2==parity%2?height:height-1;
  var rects=new List<(int X0,int Y0,int X1,int Y1,byte A,uint Argb)>();
  void Box(int x0,int y0,int w,int h,byte a,uint argb){if(w>0&&h>0&&a>0)rects.Add((x0,y0,x0+w,y0+h,a,argb));}
  if(dot>0)Box((cx-dot)>>1,(cy-dot)>>1,dot,dot,Alpha(s.CenterDotOpacity,s.ColorArgb),s.ColorArgb);
  void Arms(int length,int thick,int offset,double opacity)
  {
   if(length<=0||thick<=0)return;var a=Alpha(opacity,s.ColorArgb);var tx=(cx-thick)>>1;var ty=(cy-thick)>>1;
   Box(((cx+1)>>1)+offset,ty,length,thick,a,s.ColorArgb);Box((cx>>1)-offset-length,ty,length,thick,a,s.ColorArgb);
   Box(tx,((cy+1)>>1)+offset,thick,length,a,s.ColorArgb);Box(tx,(cy>>1)-offset-length,thick,length,a,s.ColorArgb);
  }
  Arms(li,ti,oi,s.InnerOpacity);Arms(lo,to,oo,s.OuterOpacity);
  var outlineAlpha=Alpha(s.OutlineOpacity,0xFF000000);var grow=outlineAlpha>0?outline:0;
  var geometry=FormattableString.Invariant($"{width}x{height} k={k:0.####} inner L{li} T{ti} O{oi} outer L{lo} T{to} O{oo} dot {dot} outline {grow} centre2 ({cx},{cy})");
  if(rects.Count==0)return new(){Geometry=geometry};
  int bx0=Math.Max(0,rects.Min(r=>r.X0)-grow),by0=Math.Max(0,rects.Min(r=>r.Y0)-grow),bx1=Math.Min(width,rects.Max(r=>r.X1)+grow),by1=Math.Min(height,rects.Max(r=>r.Y1)+grow);
  if(bx1<=bx0||by1<=by0)return new(){Geometry=geometry};
  int bw=bx1-bx0,bh=by1-by0;var pixels=new byte[bw*bh*4];int lines=0,outlined=0;
  for(var y=by0;y<by1;y++)for(var x=bx0;x<bx1;x++)
  {
   byte a=0;uint argb=0;var found=false;
   foreach(var r in rects)if(x>=r.X0&&x<r.X1&&y>=r.Y0&&y<r.Y1){a=r.A;argb=r.Argb;found=true;break;}
   if(found)lines++;
   else if(grow>0){foreach(var r in rects)if(x>=r.X0-grow&&x<r.X1+grow&&y>=r.Y0-grow&&y<r.Y1+grow){a=outlineAlpha;argb=0xFF000000;found=true;outlined++;break;}}
   if(!found)continue;
   var i=((y-by0)*bw+(x-bx0))*4;pixels[i]=Premultiply((int)(argb&0xFF),a);pixels[i+1]=Premultiply((int)((argb>>8)&0xFF),a);pixels[i+2]=Premultiply((int)((argb>>16)&0xFF),a);pixels[i+3]=a;
  }
  return new(){X=bx0,Y=by0,Width=bw,Height=bh,Pbgra=pixels,LinePx=lines,OutlinePx=outlined,Geometry=geometry};
 }
 // Alpha-blends the crosshair into a top-down BGRA frame (e.g. an export frame) in place.
 public static void Draw(byte[] bgraTopDown,int width,int height,CrosshairStyle style)=>Draw(bgraTopDown,width,height,style,0,0);
 // The same sprite moved by whole pixels (Smooth View's true aim: x right, y down) and clipped to the frame.
 public static void Draw(byte[] bgraTopDown,int width,int height,CrosshairStyle style,int offsetX,int offsetY)
 {
  ArgumentNullException.ThrowIfNull(bgraTopDown);if(width<1||height<1||bgraTopDown.Length<(long)width*height*4)throw new ArgumentException("Frame buffer is smaller than width*height*4.",nameof(bgraTopDown));
  var s=Sprite(width,height,style);Blend(bgraTopDown,width,height,s.Pbgra,s.X+offsetX,s.Y+offsetY,s.Width,s.Height);
 }
 // Lays a premultiplied picture over the frame at (left, top), clipped to it.
 internal static void Blend(byte[] bgraTopDown,int width,int height,byte[] p,int left,int top,int spriteWidth,int spriteHeight)
 {
  for(var y=0;y<spriteHeight;y++)
  {
   var fy=top+y;if(fy<0||fy>=height)continue;
   for(var x=0;x<spriteWidth;x++)
   {
    var fx=left+x;if(fx<0||fx>=width)continue;var src=(y*spriteWidth+x)*4;var dst=(fy*width+fx)*4;
    int a=p[src+3];if(a==0)continue;
    bgraTopDown[dst]=Over(p[src],bgraTopDown[dst],a);bgraTopDown[dst+1]=Over(p[src+1],bgraTopDown[dst+1],a);bgraTopDown[dst+2]=Over(p[src+2],bgraTopDown[dst+2],a);bgraTopDown[dst+3]=Over(a,bgraTopDown[dst+3],a);
   }
  }
 }
}

// WPF overlay for the viewport: draws the same sprite 1:1 on the device-pixel grid (nearest neighbour, origin snapped), so on a
// RenderTargetBitmap it is bit-identical to CrosshairRaster on the same background. Not hit-testable.
public sealed class CrosshairOverlay : FrameworkElement
{
 public const string Label="VALORANT default crosshair (approximation)";
 public const string Note="Crosshair: VALORANT's default crosshair, not this player's. This tool does not read the player's own crosshair settings from the replay (not decoded). It draws the default settings with its own pixel rules (not compared with the game's rendering), static (no movement or firing error).";
 CrosshairStyle style=CrosshairStyle.ValorantDefault;CrosshairSprite? sprite;BitmapSource? bitmap;Point lastOrigin=new(double.NaN,double.NaN);
 public new CrosshairStyle Style{get=>style;set{ArgumentNullException.ThrowIfNull(value);if(style==value)return;style=value;InvalidateVisual();}}
 // Device pixels per DIP. Null = the monitor's DPI; checks set it to match a RenderTargetBitmap's own DPI.
 internal double? DeviceScale{get;set;}
 internal CrosshairSprite? LastSprite=>sprite;
 // Smooth View's true aim: the shown and the unsmoothed (aim) camera; the sprite moves by the whole-pixel offset at this element's device size
 // (SmoothView.AimPixels, the same rule as the export raster) and hides when the aim is off-frame. Null = centred.
 (CameraPose Shown,CameraPose Aim)? trueAim;
 internal (CameraPose Shown,CameraPose Aim)? TrueAim{get=>trueAim;set{if(trueAim==value)return;trueAim=value;InvalidateVisual();}}
 internal (int X,int Y)? LastOffset {get;private set;}=(0,0);
 internal (int Width,int Height) DevicePixels {get;private set;}
 public CrosshairOverlay()
 {
  IsHitTestVisible=false;Focusable=false;RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.NearestNeighbor);RenderOptions.SetEdgeMode(this,EdgeMode.Aliased);
  LayoutUpdated+=(s,e)=>{if(!IsVisible)return;var o=Origin();if(o!=lastOrigin)InvalidateVisual();};
 }
 (double X,double Y) Scale(){if(DeviceScale is { } forced&&forced>0)return(forced,forced);var dpi=VisualTreeHelper.GetDpi(this);return(dpi.DpiScaleX,dpi.DpiScaleY);}
 // This element's top-left in device pixels, relative to the top of its visual tree (window client area or RenderTargetBitmap root).
 Point Origin()
 {
  Visual root=this;for(var parent=VisualTreeHelper.GetParent(root);parent is Visual v;parent=VisualTreeHelper.GetParent(v))root=v;
  var (sx,sy)=Scale();if(ReferenceEquals(root,this))return new(0,0);
  try{var p=TransformToAncestor(root).Transform(new Point());return new(p.X*sx,p.Y*sy);}catch(InvalidOperationException){return new(0,0);}
 }
 protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi){base.OnDpiChanged(oldDpi,newDpi);InvalidateVisual();}
 protected override void OnRenderSizeChanged(SizeChangedInfo info){base.OnRenderSizeChanged(info);InvalidateVisual();}
 protected override void OnRender(DrawingContext dc)
 {
  var (sx,sy)=Scale();var w=(int)Math.Round(ActualWidth*sx);var h=(int)Math.Round(ActualHeight*sy);DevicePixels=(w,h);lastOrigin=Origin();
  if(w<8||h<8)return;var offset=trueAim is { } aim?SmoothView.AimPixels(aim.Shown,aim.Aim,w,h):(0,0);LastOffset=offset;if(offset is not { } shift)return;var next=CrosshairRaster.Sprite(w,h,style);
  if(!ReferenceEquals(next,sprite)){sprite=next;bitmap=next.Width==0?null:BitmapSource.Create(next.Width,next.Height,96,96,PixelFormats.Pbgra32,null,next.Pbgra,next.Width*4);bitmap?.Freeze();}
  if(bitmap is null)return;
  // shift by the fractional part of our device origin so sprite pixel (X,Y) lands exactly on device pixel round(origin)+(X,Y)
  var fx=Math.Round(lastOrigin.X)-lastOrigin.X;var fy=Math.Round(lastOrigin.Y)-lastOrigin.Y;
  dc.DrawImage(bitmap,new Rect((sprite!.X+shift.X+fx)/sx,(sprite.Y+shift.Y+fy)/sy,sprite.Width/sx,sprite.Height/sy));
 }
}
