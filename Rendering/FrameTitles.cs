using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// One recorded kill as the feed shows it. Killer -1: no player did it (the spike, a fall). Gun is the weapon code whose outline is drawn, or null.
sealed record FeedKill(long TimeMs,int Killer,string KillerName,uint KillerColour,string VictimName,uint VictimColour,string? Gun,string Weapon,bool Headshot,bool Wallbang);

// Draws the kill feed and the caption: into the viewport as an element, into exports as a premultiplied picture laid over the frame. Everything is
// laid out in pixels of a 1920x1080 picture and scaled by the frame's area, so a vertical or a 4K frame gets the same proportions.
// The feed is a function of the replay time alone: it looks the same when scrubbing, in slow motion and in every render.
sealed class FrameTitles(Func<string,ImageSource?> gun)
{
 internal const long FeedMs=6000;internal const int MaxRows=6;const double InMs=140,OutMs=420,RowHeight=34,Gap=5,Edge=30;
 internal readonly record struct Row(FeedKill Kill,double Alpha,double Top);
 internal sealed record Sprite(int X,int Y,int Width,int Height,byte[] Pbgra);
 static readonly Typeface face=new(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
 static Brush B(uint argb){var b=new SolidColorBrush(Color.FromArgb((byte)(argb>>24),(byte)(argb>>16),(byte)(argb>>8),(byte)argb));b.Freeze();return b;}
 static readonly Brush plate=B(0xC00E1116),ownPlate=B(0xDC1B2027),white=B(0xFFF4F4F4),quiet=B(0xFFB9BEC6);static readonly Pen mark=Frozen(new Pen(white,1.7){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round}),shade=Frozen(new Pen(B(0x73000000),5){LineJoin=PenLineJoin.Round});
 static Pen Frozen(Pen p){p.Freeze();return p;}
 // The rows on screen at a replay time, oldest on top. A row that leaves gives its space up smoothly, so the ones below slide rather than jump.
 internal static Row[] RowsAt(IReadOnlyList<FeedKill> kills,double ms,int only=-1)
 {
  var rows=new List<Row>();var top=0d;var live=kills.Where(k=>k.TimeMs<=ms&&ms-k.TimeMs<FeedMs&&(only<0||k.Killer==only)).TakeLast(MaxRows);
  foreach(var k in live){var age=ms-k.TimeMs;var left=FeedMs-age;rows.Add(new(k,Math.Clamp(Math.Min((age+16)/InMs,left/OutMs),0,1),top));var stay=Math.Clamp(left/(OutMs*.6),0,1);top+=stay*stay*(3-2*stay);}
  return [..rows];
 }
 internal static double Unit(double width,double height)=>Math.Sqrt(Math.Max(1,width)*Math.Max(1,height)/(1920d*1080));
 // Everything the picture depends on; the same key means the same pixels.
 internal static string Key(CineTitles t,Row[] rows,int own)=>(t.KillFeed?t.KillFeedSize.ToString("R",CultureInfo.InvariantCulture)+"|"+own+"|"+string.Join(";",rows.Select(r=>FormattableString.Invariant($"{r.Kill.TimeMs},{r.Kill.Killer},{r.Kill.VictimName},{r.Alpha:0.###},{r.Top:0.###}"))):"")+"\n"+FormattableString.Invariant($"{t.CaptionPlace}|{t.CaptionSize:R}|{t.Caption}");
 static (Geometry Shape,double Width) Text(string text,double size)
 {
  var f=new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,face,size,Brushes.White,1);var g=f.BuildGeometry(new Point());g.Freeze();return(g,f.WidthIncludingTrailingWhitespace);
 }
 static void Print(DrawingContext dc,Geometry shape,Brush brush,double x,double y){dc.PushTransform(new TranslateTransform(x,y));dc.DrawGeometry(brush,null,shape);dc.Pop();}
 internal void DrawFeed(DrawingContext dc,double width,double height,CineTitles t,Row[] rows,int own)
 {
  if(!t.KillFeed||rows.Length==0)return;var unit=Unit(width,height)*t.KillFeedSize;var edge=Unit(width,height)*Edge;dc.PushTransform(new MatrixTransform(unit,0,0,unit,width-edge,edge));
  foreach(var row in rows)
  {
   var k=row.Kill;var y=row.Top*(RowHeight+Gap);var killer=k.Killer<0?default:Text(k.KillerName,17);var victim=Text(k.VictimName,17);var outline=k.Gun is { } code?gun(code):null;var word=outline is null?Text(k.Weapon,13.5):default;
   var weaponWidth=outline is null?word.Width:Math.Min(96,21*outline.Width/outline.Height);var weaponHeight=outline is null?0:weaponWidth*outline.Height/outline.Width;var marks=(k.Wallbang?24:0)+(k.Headshot?26:0);
   var x=-(14+(k.Killer<0?0:killer.Width+13)+weaponWidth+13+marks+victim.Width+14);var middle=y+RowHeight/2;
   dc.PushOpacity(row.Alpha);dc.DrawRoundedRectangle(k.Killer>=0&&k.Killer==own?ownPlate:plate,null,new Rect(x,y,-x,RowHeight),3,3);if(k.Killer>=0)dc.DrawRectangle(B(k.KillerColour),null,new Rect(x,y+4,3,RowHeight-8));x+=14;
   if(k.Killer>=0){Print(dc,killer.Shape,B(Light(k.KillerColour)),x,middle-12);x+=killer.Width+13;}
   if(outline is not null)dc.DrawImage(outline,new Rect(x,middle-weaponHeight/2,weaponWidth,weaponHeight));else Print(dc,word.Shape,quiet,x,middle-9.5);x+=weaponWidth+13;
   if(k.Wallbang){dc.DrawLine(mark,new(x+8,middle-9),new(x+8,middle+9));dc.DrawLine(mark,new(x-1,middle),new(x+16,middle));dc.DrawLine(mark,new(x+12,middle-4),new(x+16,middle));dc.DrawLine(mark,new(x+12,middle+4),new(x+16,middle));x+=24;}
   if(k.Headshot){var c=new Point(x+7,middle);dc.DrawEllipse(null,mark,c,6.2,6.2);dc.DrawEllipse(white,null,c,2,2);foreach(var (dx,dy) in new[]{(1,0),(-1,0),(0,1),(0,-1)})dc.DrawLine(mark,new(c.X+dx*6.2,c.Y+dy*6.2),new(c.X+dx*9.4,c.Y+dy*9.4));x+=26;}
   Print(dc,victim.Shape,B(Light(k.VictimColour)),x,middle-12);dc.Pop();
  }
  dc.Pop();
 }
 // A team colour lifted towards white, so names read on the dark plate.
 static uint Light(uint argb){static uint Lift(uint c)=>(uint)Math.Round(c+(255-c)*.28);return 0xFF000000|Lift(argb>>16&255)<<16|Lift(argb>>8&255)<<8|Lift(argb&255);}
 internal static void DrawCaption(DrawingContext dc,double width,double height,CineTitles t)
 {
  if(t.Caption.Length==0)return;var unit=Unit(width,height);var (shape,w)=Text(t.Caption,46*t.CaptionSize);var h=62*t.CaptionSize;var edge=70d;var full=width/unit;var tall=height/unit;var fit=Math.Min(1,(full-edge*2)/Math.Max(1,w));w*=fit;h*=fit;
  var x=t.CaptionPlace is 0 or 3?edge:(full-w)/2;var y=t.CaptionPlace switch{0 or 1=>tall-edge*.8-h,2=>(tall-h)/2,_=>edge*.8};
  dc.PushTransform(new MatrixTransform(unit*fit,0,0,unit*fit,x*unit,y*unit));dc.DrawGeometry(null,shade,shape);dc.DrawGeometry(white,null,shape);dc.Pop();
 }
 string? lastKey;Sprite? last;
 // The feed and the caption of one frame as premultiplied BGRA of the part they cover, or null when there is nothing to draw. Calls it on the UI thread.
 internal Sprite? Picture(int width,int height,CineTitles t,Row[] rows,int own)
 {
  var key=width+"x"+height+" "+Key(t,rows,own);if(key==lastKey)return last;var visual=new DrawingVisual();RenderOptions.SetBitmapScalingMode(visual,BitmapScalingMode.HighQuality);using(var dc=visual.RenderOpen()){DrawFeed(dc,width,height,t,rows,own);DrawCaption(dc,width,height,t);}
  lastKey=key;last=null;var box=Rect.Intersect(visual.ContentBounds,new Rect(0,0,width,height));if(box.IsEmpty||box.Width<1||box.Height<1)return null;
  int x0=Math.Max(0,(int)Math.Floor(box.Left)-2),y0=Math.Max(0,(int)Math.Floor(box.Top)-2),x1=Math.Min(width,(int)Math.Ceiling(box.Right)+2),y1=Math.Min(height,(int)Math.Ceiling(box.Bottom)+2);var moved=new DrawingVisual{Transform=new TranslateTransform(-x0,-y0)};RenderOptions.SetBitmapScalingMode(moved,BitmapScalingMode.HighQuality);using(var dc=moved.RenderOpen())dc.DrawDrawing(visual.Drawing);
  var bitmap=new RenderTargetBitmap(x1-x0,y1-y0,96,96,PixelFormats.Pbgra32);bitmap.Render(moved);var pixels=new byte[(x1-x0)*(y1-y0)*4];bitmap.CopyPixels(pixels,(x1-x0)*4,0);return last=new(x0,y0,x1-x0,y1-y0,pixels);
 }
 // Fades a finished frame towards black.
 internal static void Fade(byte[] bgra,double light){if(light>=1)return;var table=new byte[256];for(var i=0;i<256;i++)table[i]=(byte)Math.Round(i*light);for(var i=0;i+3<bgra.Length;i+=4){bgra[i]=table[bgra[i]];bgra[i+1]=table[bgra[i+1]];bgra[i+2]=table[bgra[i+2]];}}
 internal static void Fade(DeepFrame frame,double light)
 {
  if(light>=1)return;if(frame.Rgba16 is { } d)for(var i=0;i+3<d.Length;i+=4){d[i]=(ushort)Math.Round(d[i]*light);d[i+1]=(ushort)Math.Round(d[i+1]*light);d[i+2]=(ushort)Math.Round(d[i+2]*light);}
  // Scene-linear light: the same curve as the display frames, whose code values fade evenly.
  else if(frame.Linear is { } l){var k=(float)DeepOverlays.ToLinear(light);for(var i=0;i+3<l.Length;i+=4){l[i]*=k;l[i+1]*=k;l[i+2]*=k;}}
 }
}

// The same drawing over the viewport.
sealed class TitlesOverlay(FrameTitles titles):FrameworkElement
{
 CineTitles shown=CineTitles.None;FrameTitles.Row[] rows=[];int own=-1;string key="";
 internal FrameTitles.Row[] RowsShown=>rows;
 internal void Show(CineTitles t,FrameTitles.Row[] at,int selected){var next=FrameTitles.Key(t,at,selected);if(next==key)return;key=next;shown=t;rows=at;own=selected;InvalidateVisual();}
 protected override void OnRenderSizeChanged(SizeChangedInfo info){base.OnRenderSizeChanged(info);InvalidateVisual();}
 protected override void OnRender(DrawingContext dc){if(ActualWidth<8||ActualHeight<8)return;titles.DrawFeed(dc,ActualWidth,ActualHeight,shown,rows,own);FrameTitles.DrawCaption(dc,ActualWidth,ActualHeight,shown);}
}
