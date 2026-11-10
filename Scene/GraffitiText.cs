using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// Typed graffiti (Scene > Paint > Text tool): AUTHORED lettering drawn into a transparent PNG and placed as an image spray, so it wraps
// onto surfaces, bleaches, draws on and takes keys like any other image spray. The picture is a pure function of the text, font, style,
// colour and seed: the seed moves the letters' wobble, the spray grain, the overspray and the drips. The image spray keeps those values
// (PaintSettings.Text and friends), so the lettering can be retyped after it is placed. Needs the UI thread (WPF text).
static class GraffitiText
{
 internal static readonly string[] Styles=["Spray","Drippy","Marker","Outline"];
 internal const int Height=512,MaxWidth=4096,MaxLength=80,MaxSeed=99999;
 static readonly string[] Preferred=["Impact","Arial Black","Segoe Script","Ink Free","Comic Sans MS","Bahnschrift","Segoe Print","Segoe UI"];
 static string[]? fontNames;
 internal static string[] FontNames
 {
  get
  {
   if(fontNames is not null)return fontNames;var installed=Fonts.SystemFontFamilies.Select(f=>f.Source).Where(n=>n is {Length:>0 and <=100}&&!n.Any(char.IsControl)).Distinct(StringComparer.Ordinal).ToArray();
   return fontNames=[..Preferred.Where(installed.Contains),..installed.Where(n=>!Preferred.Contains(n)).OrderBy(n=>n,StringComparer.OrdinalIgnoreCase)];
  }
 }
 internal static string DefaultFont=>FontNames.Length>0?FontNames[0]:"Segoe UI";
 internal static string Hex(Color c)=>$"#{c.R:X2}{c.G:X2}{c.B:X2}";
 internal static bool TryColour(string? hex,out Color c)
 {
  c=Color.FromRgb(245,46,133);if(hex is not {Length:7}||hex[0]!='#'||!int.TryParse(hex.AsSpan(1),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out var v))return false;
  c=Color.FromRgb((byte)(v>>16),(byte)(v>>8),(byte)v);return true;
 }
 // The saved form of a typed spray: null when valid, else what is wrong.
 internal static string? Problem(string? text,string? font,int style,int seed,string? colour)
 {
  if(text is not {Length:>0 and <=MaxLength}||text.Any(char.IsControl)||string.IsNullOrWhiteSpace(text))return $"Typed graffiti needs 1–{MaxLength} characters on one line.";
  if(font is not {Length:>0 and <=100}||font.Any(char.IsControl))return "Typed graffiti needs a font name.";
  if(style<0||style>=Styles.Length)return "Unknown typed graffiti style.";if(seed is <0 or >MaxSeed)return $"The text seed must be 0–{MaxSeed}.";
  return TryColour(colour,out _)?null:"Typed graffiti needs a #RRGGBB colour.";
 }
 static uint Mix(uint x){x^=x>>16;x*=0x7feb352dU;x^=x>>15;x*=0x846ca68bU;x^=x>>16;return x;}
 // Deterministic 0..1 from the seed and two counters (no System.Random: the same seed draws the same lettering on every machine).
 static double H(int seed,int a,int b)=>Mix(unchecked((uint)seed*2654435761U^Mix((uint)a*19349663U^Mix((uint)b*83492791U+0x9E3779B9U))))/(double)uint.MaxValue;
 static double Smooth(double a,double b,double x){var t=Math.Clamp((x-a)/(b-a),0,1);return t*t*(3-2*t);}
 // The letters as one geometry on a Height-tall canvas (letters in the upper two thirds, room for drips below) and the canvas width.
 static (GeometryGroup Letters,double Width,int Count) Layout(string text,string font,int style,int seed)
 {
  var typeface=new Typeface(new FontFamily(font),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal);var em=Height*.46;var top=Height*.1;var x=Height*.14;
  var wobble=style==2?.35:1;var group=new GeometryGroup{FillRule=FillRule.Nonzero};var count=0;
  for(var i=0;i<text.Length;i++)
  {
   var ft=new FormattedText(text[i].ToString(),CultureInfo.InvariantCulture,FlowDirection.LeftToRight,typeface,em,Brushes.White,1);var advance=ft.WidthIncludingTrailingWhitespace;
   if(!char.IsWhiteSpace(text[i]))
   {
    var g=ft.BuildGeometry(new Point(x,top));var cx=x+advance/2;var cy=top+ft.Height/2;var t=new TransformGroup();var scale=1+(H(seed,i,1)-.5)*.1*wobble;
    t.Children.Add(new ScaleTransform(scale,scale,cx,cy));t.Children.Add(new RotateTransform((H(seed,i,2)-.5)*9*wobble,cx,cy));t.Children.Add(new TranslateTransform(0,(H(seed,i,3)-.5)*em*.1*wobble));
    g.Transform=t;group.Children.Add(g);count++;
   }
   x+=advance+em*.015;
  }
  return(group,x+Height*.14,count);
 }
 // Width over height of the picture Render would draw (for the placement cursor).
 internal static double Aspect(string text,string font,int style,int seed)
 {
  if(string.IsNullOrWhiteSpace(text))return 2;try{return Math.Clamp(Layout(text.Trim(),font,style,seed).Width/Height,.05,20);}catch(Exception e)when(e is ArgumentException or InvalidOperationException or NotSupportedException){return 2;}
 }
 static void Blur(double[] a,int w,int h,int radius)
 {
  if(radius<1)return;var t=new double[a.Length];var n=radius*2+1;
  Parallel.For(0,h,y=>{var o=y*w;var sum=0d;for(var x=-radius;x<=radius;x++)sum+=a[o+Math.Clamp(x,0,w-1)];for(var x=0;x<w;x++){t[o+x]=sum/n;sum+=a[o+Math.Min(w-1,x+radius+1)]-a[o+Math.Max(0,x-radius)];}});
  Parallel.For(0,w,x=>{var sum=0d;for(var y=-radius;y<=radius;y++)sum+=t[Math.Clamp(y,0,h-1)*w+x];for(var y=0;y<h;y++){a[y*w+x]=sum/n;sum+=t[Math.Min(h-1,y+radius+1)*w+x]-t[Math.Max(0,y-radius)*w+x];}});
 }
 static void Stamp(double[] a,int w,int h,double cx,double cy,double r,double alpha)
 {
  for(var y=Math.Max(0,(int)(cy-r-1));y<=Math.Min(h-1,(int)(cy+r+1));y++)for(var x=Math.Max(0,(int)(cx-r-1));x<=Math.Min(w-1,(int)(cx+r+1));x++)
  {var d=Math.Sqrt((x-cx)*(x-cx)+(y-cy)*(y-cy));var v=alpha*(1-Smooth(r-1.2,r,d));if(v>a[y*w+x])a[y*w+x]=v;}
 }
 // Straight-alpha BGRA PNG bytes and the picture's aspect.
 internal static (byte[] Png,double Aspect) Render(string text,string font,int style,int seed,Color colour)
 {
  text=text.Trim();if(Problem(text,font,style,seed,Hex(colour)) is { } problem)throw new InvalidDataException(problem);
  var (letters,natural,count)=Layout(text,font,style,seed);if(count==0)throw new InvalidDataException("Type some letters first.");
  // Long text keeps its aspect: the whole drawing shrinks to fit the widest picture.
  var fit=Math.Min(1,MaxWidth/natural);var w=Math.Max(16,(int)Math.Ceiling(natural*fit));var h=Math.Max(16,(int)Math.Ceiling(Height*fit));
  var visual=new DrawingVisual();
  using(var dc=visual.RenderOpen())
  {
   dc.PushTransform(new ScaleTransform(fit,fit));
   if(style==3)
   {
    var dark=.2126*colour.R+.7152*colour.G+.0722*colour.B<90;var edge=new Pen(new SolidColorBrush(dark?Colors.White:Color.FromRgb(12,12,12)),Height*.05){LineJoin=PenLineJoin.Round};
    dc.DrawGeometry(null,edge,letters);dc.DrawGeometry(new SolidColorBrush(colour),null,letters);
   }
   else dc.DrawGeometry(Brushes.White,null,letters);
   dc.Pop();
  }
  var target=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);target.Render(visual);var px=new byte[w*h*4];target.CopyPixels(px,w*4,0);
  if(style==3)
  {
   // Un-premultiply the drawn outline and fill.
   for(var i=0;i<px.Length;i+=4){var al=px[i+3];if(al is 0 or 255)continue;for(var c=0;c<3;c++)px[i+c]=(byte)Math.Min(255,px[i+c]*255/al);}
  }
  else
  {
   var mask=new double[w*h];for(var i=0;i<mask.Length;i++)mask[i]=px[i*4+3]/255d;var a=(double[])mask.Clone();var unit=h/(double)Height;
   if(style<2)
   {
    // Spray: a soft edge, grain that thins the paint toward the edge, overspray specks around the letters and drips from their lower edges.
    Blur(a,w,h,Math.Max(1,(int)Math.Round(3*unit)));var halo=(double[])mask.Clone();Blur(halo,w,h,Math.Max(2,(int)Math.Round(16*unit)));
    Parallel.For(0,h,y=>{for(var x=0;x<w;x++){var i=y*w+x;var n=H(seed,x+7919,y+104729);a[i]=Math.Clamp(a[i]*(1-.45*(1-a[i])*n)*(.9+.1*n),0,1);}});
    var specks=count*(style==1?110:70);
    for(var k=0;k<specks;k++)
    {
     var sx=H(seed,k,11)*(w-1);var sy=H(seed,k,12)*(h-1);var near=halo[(int)sy*w+(int)sx];if(near<.03||a[(int)sy*w+(int)sx]>.5)continue;
     Stamp(a,w,h,sx,sy,(.7+1.6*H(seed,k,13))*Math.Max(.6,unit),Math.Min(1,(.25+.5*H(seed,k,14))*(.4+near*2)));
    }
    var drips=style==1?Math.Max(3,(int)Math.Round(count*1.4)):Math.Max(1,count/3);
    for(var k=0;k<drips;k++)
    {
     var dx=(int)Math.Clamp(Height*.14*fit+H(seed,k,21)*(w-Height*.28*fit),0,w-1);var dy=-1;for(var y=h-1;y>=0;y--)if(mask[y*w+dx]>.6){dy=y;break;}
     if(dy<0)continue;var q=H(seed,k,22);var length=Height*(.03+(style==1?.3:.16)*q*q)*unit;var radius=Height*(.006+.008*H(seed,k,23))*unit;
     length=Math.Min(length,h-3-dy-radius*1.4);if(length<2)continue;
     for(var s=0d;s<=length;s+=.5)Stamp(a,w,h,dx,dy-1+s,Math.Max(.8,radius*(1-.3*s/length)),.95);
     Stamp(a,w,h,dx,dy-1+length,Math.Max(1,radius*1.25),.97);
    }
   }
   else Parallel.For(0,h,y=>{for(var x=0;x<w;x++){var i=y*w+x;a[i]=Math.Clamp(a[i]*(.9+.1*H(seed,x/2+7919,y/2+104729)),0,1);}});
   for(var i=0;i<a.Length;i++){px[i*4]=colour.B;px[i*4+1]=colour.G;px[i*4+2]=colour.R;px[i*4+3]=(byte)Math.Round(a[i]*255);}
  }
  var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,px,w*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
  using var stream=new MemoryStream();encoder.Save(stream);return(stream.ToArray(),w/(double)h);
 }
 // Draws the lettering and copies it next to the project (hash-named, like any image spray's picture).
 internal static (string Relative,string Sha,string Name,double Aspect) Import(string text,string font,int style,int seed,Color colour,string folder)
 {
  var (png,aspect)=Render(text,font,style,seed,colour);var temp=Path.Combine(Path.GetTempPath(),"valorant-director-text-"+Guid.NewGuid().ToString("N")+".png");
  try{File.WriteAllBytes(temp,png);var (relative,sha)=SprayPaint.ImportImage(temp,folder);return(relative,sha,"Text: "+text.Trim(),aspect);}
  finally{try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
 }
}
