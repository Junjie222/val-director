using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// --verify-overlays <new-dir> [background.png]: light WPF-only checks (no replay scene, no GPU), windows off-screen (MVM_OFFSCREEN=1).
// 1. Crosshair: CrosshairRaster (export path) vs CrosshairOverlay rendered by WPF (RenderTargetBitmap) on the same background at 1280x720,
//    1920x1080 and 3840x2160, plus 125% / 150% DPI, a fractional layout offset and an odd frame size. Backgrounds: a pattern that hits every
//    8-bit value per channel, a smooth gradient and (optional) a real frame. Exact geometry of VALORANT's default at 1080p and its scaling.
//    The blend rule itself is checked against WPF for all 65,536 background x alpha pairs.
// 2. Render progress overlay: preparing / 25% / samples / cancelled / finished / failed states, events, animation, thread marshalling,
//    stale cross-thread calls. Animation checks poll for the end state (no fixed sleeps decide a pass).
// 3. Camera tabs: both states, sliding underline animation, keyboard and mouse selection, events. PNGs of everything for review.
static class OverlayVerification
{
 static readonly JsonSerializerOptions Indented=new(){WriteIndented=true};
 static byte[] Noise(int w,int h)
 {
  var p=new byte[w*h*4];uint s=0x9E3779B9;
  for(var y=0;y<h;y++)for(var x=0;x<w;x++){s^=s<<13;s^=s>>17;s^=s<<5;var i=(y*w+x)*4;p[i]=(byte)(x+y*7);p[i+1]=(byte)(y+x*3);p[i+2]=(byte)s;p[i+3]=255;}
  return p;
 }
 static byte[] Gradient(int w,int h)
 {
  var p=new byte[w*h*4];
  for(var y=0;y<h;y++)for(var x=0;x<w;x++){var t=y/(double)h;var u=x/(double)w;var i=(y*w+x)*4;p[i]=(byte)(200-120*t+20*u);p[i+1]=(byte)(170-110*t+10*u);p[i+2]=(byte)(120-70*t+40*u);p[i+3]=255;}
  return p;
 }
 static byte[] Flat(int w,int h,byte v){var p=new byte[w*h*4];for(var i=0;i<p.Length;i+=4){p[i]=p[i+1]=p[i+2]=v;p[i+3]=255;}return p;}
 static (byte[] Pixels,int W,int H) LoadPng(string path)
 {
  using var stream=File.OpenRead(path);var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
  var bgra=new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);var pixels=new byte[bgra.PixelWidth*bgra.PixelHeight*4];bgra.CopyPixels(pixels,bgra.PixelWidth*4,0);
  for(var i=3;i<pixels.Length;i+=4)pixels[i]=255;return(pixels,bgra.PixelWidth,bgra.PixelHeight);
 }
 static BitmapSource Bitmap(byte[] bgra,int w,int h,double dpi=96){var b=BitmapSource.Create(w,h,dpi,dpi,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();return b;}
 static void SavePng(string path,BitmapSource source){var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(source));using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);encoder.Save(file);}
 static byte[] Pixels(BitmapSource b){var p=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(p,b.PixelWidth*4,0);return p;}
 // WPF render of [background, crosshair overlay] at device scale `scale` (RenderTargetBitmap at 96*scale dpi), returned as BGRA.
 static byte[] RenderOverlay(byte[] background,int w,int h,double scale,CrosshairStyle style,Point offset,bool showOverlay,out CrosshairOverlay overlay)
 {
  var image=new Image{Source=Bitmap(background,w,h,96*scale),Stretch=Stretch.None,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top};RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.NearestNeighbor);
  overlay=new CrosshairOverlay{DeviceScale=scale,Style=style,Margin=new(offset.X,offset.Y,-offset.X,-offset.Y),Visibility=showOverlay?Visibility.Visible:Visibility.Hidden};
  var host=new Grid{Width=w/scale,Height=h/scale,Children={image,overlay}};
  host.Measure(new Size(w/scale,h/scale));host.Arrange(new Rect(0,0,w/scale,h/scale));host.UpdateLayout();
  var rtb=new RenderTargetBitmap(w,h,96*scale,96*scale,PixelFormats.Pbgra32);rtb.Render(host);return Pixels(rtb);
 }
 static (int Max,int Pixels) Diff(byte[] a,byte[] b)
 {
  if(a.Length!=b.Length)return(int.MaxValue,int.MaxValue);int max=0,n=0;
  for(var i=0;i<a.Length;i+=4){var d=Math.Max(Math.Max(Math.Abs(a[i]-b[i]),Math.Abs(a[i+1]-b[i+1])),Math.Max(Math.Abs(a[i+2]-b[i+2]),Math.Abs(a[i+3]-b[i+3])));if(d>0)n++;if(d>max)max=d;}
  return(max,n);
 }
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])n++;return n;}
 // nearest-neighbour zoom of a square crop around (cx,cy)
 static BitmapSource Zoom(byte[] src,int w,int h,int cx,int cy,int size,int factor,bool diffOf=false,byte[]? other=null)
 {
  var o=size*factor;var dst=new byte[o*o*4];
  for(var y=0;y<o;y++)for(var x=0;x<o;x++)
  {
   var sx=Math.Clamp(cx-size/2+x/factor,0,w-1);var sy=Math.Clamp(cy-size/2+y/factor,0,h-1);var si=(sy*w+sx)*4;var di=(y*o+x)*4;
   if(diffOf&&other is not null){var d=Math.Max(Math.Abs(src[si]-other[si]),Math.Max(Math.Abs(src[si+1]-other[si+1]),Math.Abs(src[si+2]-other[si+2])));dst[di]=dst[di+1]=(byte)(d==0?24:0);dst[di+2]=(byte)(d==0?24:255);}
   else{dst[di]=src[si];dst[di+1]=src[si+1];dst[di+2]=src[si+2];}
   dst[di+3]=255;
   if(factor>=6&&(x%factor==0||y%factor==0)){dst[di]=(byte)(dst[di]*3/4);dst[di+1]=(byte)(dst[di+1]*3/4);dst[di+2]=(byte)(dst[di+2]*3/4);}// pixel grid
  }
  return Bitmap(dst,o,o);
 }
 // Not async, so no state machine keeps the overlay alive; callers hold only the weak reference.
 static WeakReference AddOverlay(Grid host){var o=new RenderProgressOverlay();host.Children.Add(o);host.UpdateLayout();return new WeakReference(o);}
 static void BeginAndRemove(Grid host,WeakReference weak){var o=(RenderProgressOverlay)weak.Target!;o.Begin("Rendering shot camera","Campath 3");host.Children.Remove(o);}
 static TextBlock Caption(string text,double size=13,bool muted=false)=>new(){Text=text,FontFamily=new("Segoe UI"),FontSize=size,Foreground=new SolidColorBrush(muted?Color.FromRgb(140,140,140):Color.FromRgb(230,230,230)),Margin=new(0,0,0,6),TextWrapping=TextWrapping.Wrap};
 static void SaveElement(string path,FrameworkElement element,double scale=1)
 {
  element.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));element.Arrange(new Rect(element.DesiredSize));element.UpdateLayout();
  var w=(int)Math.Ceiling(element.ActualWidth*scale);var h=(int)Math.Ceiling(element.ActualHeight*scale);var rtb=new RenderTargetBitmap(w,h,96*scale,96*scale,PixelFormats.Pbgra32);rtb.Render(element);SavePng(path,rtb);
 }
 static void SaveSheet(string path,string title,string detail,byte[] raster,byte[] wpf,int w,int h,int crop,int factor)
 {
  var cx=w/2;var cy=h/2;var row=new StackPanel{Orientation=Orientation.Horizontal};
  foreach(var (label,image) in new[]{("Export raster (CrosshairRaster)",Zoom(raster,w,h,cx,cy,crop,factor)),("WPF overlay (RenderTargetBitmap)",Zoom(wpf,w,h,cx,cy,crop,factor)),("Difference (red = any channel differs)",Zoom(raster,w,h,cx,cy,crop,factor,true,wpf))})
   row.Children.Add(new StackPanel{Margin=new(0,0,16,0),Children={Caption(label,12,true),new Image{Source=image,Width=image.PixelWidth,Height=image.PixelHeight,Stretch=Stretch.None}}});
  var sheet=new Border{Background=new SolidColorBrush(Color.FromRgb(28,28,28)),Padding=new(16),Child=new StackPanel{Children={Caption(title,15),Caption(detail,12,true),row}}};
  SaveElement(path,sheet);
 }
 static Window OffscreenWindow(FrameworkElement content,double w,double h)
 {
  var window=new Window{WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,
   Width=w,Height=h,Content=content,Background=new SolidColorBrush(Color.FromRgb(21,21,21)),UseLayoutRounding=true};
  window.Show();return window;
 }
 // Polls (every ~10 ms on the dispatcher) until the condition holds; false after the timeout. Lets animation checks wait out a stalled dispatcher.
 static async Task<bool> Until(Func<bool> condition,int timeoutMs=5000){var watch=System.Diagnostics.Stopwatch.StartNew();while(!condition()){if(watch.ElapsedMilliseconds>timeoutMs)return false;await Task.Delay(10);}return true;}
 static async Task Capture(string path,FrameworkElement root,double scale=1)
 {
  root.UpdateLayout();await Task.Delay(30);var w=(int)Math.Round(root.ActualWidth*scale);var h=(int)Math.Round(root.ActualHeight*scale);
  var rtb=new RenderTargetBitmap(w,h,96*scale,96*scale,PixelFormats.Pbgra32);rtb.Render(root);SavePng(path,rtb);
 }
 public static async Task RunAsync(string root,string? backgroundPng)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Overlay verification output must be new.");
  if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  if(backgroundPng is not null&&!File.Exists(backgroundPng))throw new FileNotFoundException("Background PNG is missing.",backgroundPng);
  Directory.CreateDirectory(root);var checks=new List<string>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var parity=new List<object>();var stats=new Dictionary<string,object>();var style=CrosshairStyle.ValorantDefault;
  (byte[] Pixels,int W,int H)? frame=backgroundPng is null?null:LoadPng(backgroundPng);
  // ---------------- 1. crosshair
  Require(style==new CrosshairStyle(0xFFFFFFFF,true,.5,1,false,2,.8,6,2,3,true,.35,2,2,10),"Default style is VALORANT's default: white, outlines 0.5/1, no centre dot, inner 0.8/6/2/3, outer 0.35/2/2/10");
  Require(CrosshairOverlay.Note.Contains("VALORANT's default crosshair, not this player's",StringComparison.Ordinal)&&CrosshairOverlay.Note.Contains("not decoded",StringComparison.Ordinal)&&!CrosshairOverlay.Note.Contains("does not store",StringComparison.Ordinal)
   &&CrosshairOverlay.Note.Contains("own pixel rules (not compared with the game's rendering)",StringComparison.Ordinal)&&CrosshairOverlay.Label.Contains("approximation",StringComparison.Ordinal),
   "UI note says it is VALORANT's default crosshair, not this player's, that the tool does not read the player's own settings from the replay (not decoded), and that the look is the tool's own pixel rules, not compared with the game; the label says approximation; no claim about what the replay stores");
  Require(typeof(CrosshairSprite).GetProperty("Pbgra") is null&&typeof(CrosshairSprite).GetProperty("Pixels")?.PropertyType==typeof(ReadOnlyMemory<byte>)&&CrosshairRaster.Sprite(1920,1080,style).Pixels.Length==CrosshairRaster.Sprite(1920,1080,style).Pbgra.Length,
   "The cached, shared crosshair sprite exposes its pixels publicly only as ReadOnlyMemory<byte> (the byte[] behind every Draw is internal)");
  var (shapeArgb,_,_,_,_,_,_,_,_,_,_,_,_,_,shapeOuterOffset)=style;
  Require(shapeArgb==0xFFFFFFFF&&shapeOuterOffset==10&&typeof(CrosshairStyle).GetConstructors().Any(c=>c.GetParameters().Length==15)&&style.CenterDotOpacity==1,"CrosshairStyle keeps the contract's 15-parameter positional shape (constructor and deconstruction); CenterDotOpacity is an init-only extra, default 1");
  var cases=new List<(string Name,int W,int H,double Scale,Point Offset,string Background)>
  {
   ("720p",1280,720,1,new(),"noise"),("1080p",1920,1080,1,new(),"noise"),("2160p",3840,2160,1,new(),"noise"),
   ("720p-gradient",1280,720,1,new(),"gradient"),("1080p-gradient",1920,1080,1,new(),"gradient"),("2160p-gradient",3840,2160,1,new(),"gradient"),
   ("1080p-dpi150",1920,1080,1.5,new(),"noise"),("1080p-dpi125",1920,1080,1.25,new(),"noise"),("720p-fractional-offset",1280,720,1,new(.4,.3),"noise"),
   ("1080p-dpi150-fractional-offset",1920,1080,1.5,new(.3,.2),"noise"),("odd-1365x767",1365,767,1,new(),"noise")
  };
  if(frame is { } f0)cases.Add(("real-frame",f0.W,f0.H,1,new(),"frame"));
  foreach(var c in cases)
  {
   var background=c.Background switch{"noise"=>Noise(c.W,c.H),"gradient"=>Gradient(c.W,c.H),_=>frame!.Value.Pixels};
   var watch=System.Diagnostics.Stopwatch.StartNew();var raster=(byte[])background.Clone();CrosshairRaster.Draw(raster,c.W,c.H,style);var rasterMs=watch.Elapsed.TotalMilliseconds;
   var plain=RenderOverlay(background,c.W,c.H,c.Scale,style,c.Offset,false,out _);var bgDiff=Diff(plain,background);
   var wpf=RenderOverlay(background,c.W,c.H,c.Scale,style,c.Offset,true,out var overlay);var d=Diff(wpf,raster);var changed=Changed(raster,background);var sprite=CrosshairRaster.Sprite(c.W,c.H,style);
   parity.Add(new{c.Name,Width=c.W,Height=c.H,DeviceScale=c.Scale,OffsetDip=new[]{c.Offset.X,c.Offset.Y},c.Background,BackgroundReproducedMaxDiff=bgDiff.Max,MaxChannelDifference=d.Max,DifferingPixels=d.Pixels,
    CrosshairPixelsChanged=changed,SpritePixels=sprite.LinePx+sprite.OutlinePx,sprite.LinePx,sprite.OutlinePx,SpriteBounds=new[]{sprite.X,sprite.Y,sprite.Width,sprite.Height},sprite.Geometry,OverlayDevicePixels=new[]{overlay.DevicePixels.Width,overlay.DevicePixels.Height},RasterMs=Math.Round(rasterMs,3)});
   Require(bgDiff.Max==0,$"{c.Name}: the WPF test harness reproduces the background exactly (control)");
   Require(overlay.DevicePixels==(c.W,c.H),$"{c.Name}: overlay measures {c.W}x{c.H} device pixels at {c.Scale:0.##}x");
   Require(d.Max==0&&d.Pixels==0,$"{c.Name}: WPF overlay equals the export raster bit for bit (max channel difference {d.Max}, {d.Pixels} pixels differ)");
   Require(changed>0&&changed<=sprite.LinePx+sprite.OutlinePx,$"{c.Name}: crosshair changes {changed} pixels, all inside its {sprite.Width}x{sprite.Height} sprite");
   if(c.Name is "720p-gradient" or "1080p-gradient" or "2160p-gradient"||c.Name=="real-frame")
   {
    var crop=c.H>=2160?96:c.H>=1080?56:48;var factor=c.H>=2160?6:c.H>=1080?9:10;
    SaveSheet(Path.Combine(root,$"crosshair-{c.Name}.png"),$"VALORANT default crosshair, {c.W} x {c.H} ({c.Background} background), {crop}x{crop} px around the centre, {factor}x zoom",$"{sprite.Geometry}. Max channel difference raster vs WPF: {d.Max}. {CrosshairOverlay.Note}",raster,wpf,c.W,c.H,crop,factor);
   }
   if(c.Name=="real-frame")SavePng(Path.Combine(root,"crosshair-real-frame-full.png"),Bitmap(raster,c.W,c.H));
  }
  // exact geometry at 1080p on mid grey: inner 230, outer 172, outline 64, background 128
  {
   const int w=1920,h=1080;var grey=Flat(w,h,128);var r=(byte[])grey.Clone();CrosshairRaster.Draw(r,w,h,style);byte At(int x,int y)=>r[(y*w+x)*4];
   var s=CrosshairRaster.Sprite(w,h,style);var alphas=new Dictionary<int,int>();for(var i=3;i<s.Pbgra.Length;i+=4)if(s.Pbgra[i]>0)alphas[s.Pbgra[i]]=alphas.GetValueOrDefault(s.Pbgra[i])+1;
   Require(alphas.GetValueOrDefault(204)==48&&alphas.GetValueOrDefault(89)==16&&alphas.GetValueOrDefault(128)==112&&alphas.Count==3,"1080p: 48 inner pixels at 0.8 (4 x 6x2), 16 outer at 0.35 (4 x 2x2), 112 outline at 0.5 (shared edges counted once)");
   Require(At(963,539)==230&&At(968,540)==230&&At(962,539)==64&&At(969,539)==64&&At(970,539)==172&&At(971,540)==172&&At(972,539)==64&&At(973,539)==128,"1080p right arm: inner 963-968, outline 962/969, outer 970-971, outline 972, background beyond");
   Require(At(951,539)==230&&At(956,540)==230&&At(959,531)==230&&At(960,536)==230&&At(959,543)==230&&At(960,548)==230&&At(960,539)==128&&At(959,540)==128&&At(957,539)==64,"1080p: left/up/down arms mirror the right one; the centre stays empty (no centre dot)");
   Require(At(963,538)==64&&At(963,541)==64&&At(963,537)==128,"1080p: inner lines are 2 px thick (rows 539-540) with a 1 px outline above and below");
   var mirrored=true;for(var y=0;y<h&&mirrored;y++)for(var x=900;x<1020;x++){var a=r[(y*w+x)*4];if(a!=r[(y*w+(w-1-x))*4]||a!=r[((h-1-y)*w+x)*4]){mirrored=false;break;}}
   Require(mirrored,"1080p: crosshair is exactly mirror-symmetric about the frame centre");
   var r720=Flat(1280,720,128);CrosshairRaster.Draw(r720,1280,720,style);var m720=true;for(var y=300;y<420&&m720;y++)for(var x=580;x<700;x++){var a=r720[(y*1280+x)*4];if(a!=r720[(y*1280+(1278-x))*4]||a!=r720[((718-y)*1280+x)*4]){m720=false;break;}}
   Require(m720&&r720[(359*1280+639)*4]==128&&r720[(359*1280+642)*4]==230&&r720[(359*1280+636)*4]==230&&r720[(359*1280+637)*4]==64,"720p: 1 px lines sit on whole pixels around centre pixel (639,359) and stay symmetric");
   Require(CrosshairRaster.Sprite(1280,720,style).Geometry.Contains("inner L4 T1 O2 outer L1 T1 O7",StringComparison.Ordinal)&&CrosshairRaster.Sprite(3840,2160,style).Geometry.Contains("inner L12 T4 O6 outer L4 T4 O20 dot 0 outline 2",StringComparison.Ordinal),"Sizes scale by height/1080: 720p L4 T1 O2 / L1 T1 O7, 2160p L12 T4 O6 / L4 T4 O20, outline 2");
   var tiny=CrosshairRaster.Sprite(320,180,style).Geometry;Require(tiny.Contains("inner L1 T1 O1 outer L1 T1 O2",StringComparison.Ordinal)&&tiny.Contains("outline 1",StringComparison.Ordinal),"Every part stays at least 1 px at 320x180 ("+tiny+")");
   var dotStyle=style with{CenterDot=true,Outlines=false};var rd=Flat(w,h,0);CrosshairRaster.Draw(rd,w,h,dotStyle);Require(rd[(539*w+959)*4]==255&&rd[(540*w+960)*4]==255&&rd[(538*w+959)*4]==0,"Optional centre dot: 2x2 at full opacity on the centre when enabled");
   stats["Geometry1080"]=s.Geometry;stats["Geometry720"]=CrosshairRaster.Sprite(1280,720,style).Geometry;stats["Geometry2160"]=CrosshairRaster.Sprite(3840,2160,style).Geometry;
  }
  // exhaustive blend rule: pixel (x=d, y=a) is a premultiplied source of alpha a over an opaque grey background of value d, for three source colours
  // (B 255 = white crosshair, G 0 = black outline, R 170 = a mid value). WPF's RenderTargetBitmap result must equal CrosshairRaster.Over everywhere.
  {
   const int n=256;var bg=new byte[n*n*4];var src=new byte[n*n*4];var expect=new byte[n*n*4];int[] colour=[255,0,170];
   for(var a=0;a<n;a++)for(var d=0;d<n;d++)
   {
    var i=(a*n+d)*4;bg[i]=bg[i+1]=bg[i+2]=(byte)d;bg[i+3]=255;src[i+3]=(byte)a;expect[i+3]=CrosshairRaster.Over(a,255,a);
    for(var c=0;c<3;c++){src[i+c]=CrosshairRaster.Premultiply(colour[c],a);expect[i+c]=CrosshairRaster.Over(src[i+c],d,a);}
   }
   var under=new Image{Source=Bitmap(bg,n,n),Stretch=Stretch.None,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top};
   var overSource=BitmapSource.Create(n,n,96,96,PixelFormats.Pbgra32,null,src,n*4);overSource.Freeze();
   var over=new Image{Source=overSource,Stretch=Stretch.None,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top};
   RenderOptions.SetBitmapScalingMode(under,BitmapScalingMode.NearestNeighbor);RenderOptions.SetBitmapScalingMode(over,BitmapScalingMode.NearestNeighbor);
   var host=new Grid{Width=n,Height=n,Children={under,over}};host.Measure(new Size(n,n));host.Arrange(new Rect(0,0,n,n));host.UpdateLayout();
   var rtb=new RenderTargetBitmap(n,n,96,96,PixelFormats.Pbgra32);rtb.Render(host);var got=Pixels(rtb);var bd=Diff(got,expect);
   int channelMismatches=0;for(var i=0;i<got.Length;i++)if(got[i]!=expect[i])channelMismatches++;
   stats["BlendExhaustive"]=new{Pairs=n*n,SourceColoursBGR=colour,ChannelsCompared=got.Length,ChannelMismatches=channelMismatches,MaxChannelDifference=bd.Max};
   Require(bd.Max==0&&bd.Pixels==0,FormattableString.Invariant($"Blend rule: WPF source-over equals CrosshairRaster.Over for all 65,536 background x alpha pairs, 3 source colours, alpha channel too ({channelMismatches} of {got.Length} channel values differ)"));
  }
  // ---------------- 2. render progress overlay
  var frameBytes=frame?.Pixels??Gradient(1280,720);int fw=frame?.W??1280,fh=frame?.H??720;
  var viewportImage=new Image{Source=Bitmap(frameBytes,fw,fh),Stretch=Stretch.Fill};var progress=new RenderProgressOverlay{LiveClock=false};
  var crosshairOnView=new CrosshairOverlay();var stage=new Grid{Width=1280,Height=720,Children={viewportImage,crosshairOnView,progress}};var progressWindow=OffscreenWindow(stage,1280,720);
  int cancels=0,opens=0,dismissed=0;progress.CancelRequested+=()=>cancels++;progress.OpenFolderRequested+=()=>opens++;progress.Dismissed+=()=>dismissed++;
  void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
  try
  {
   await Task.Delay(100);stage.UpdateLayout();
   Require(!progress.IsShown&&progress.Visibility==Visibility.Collapsed,"Progress overlay starts hidden");
   Action<string,string> contractBegin=progress.Begin;Action<string,bool> contractEnd=progress.End;
   Require(contractBegin.Method.GetParameters().Length==2&&contractEnd.Method.GetParameters().Length==2,"RenderProgressOverlay keeps the contract's Begin(string,string) and End(string,bool) (overloads add the unit and the Open folder flag)");
   var accentResource=Application.Current?.TryFindResource("Accent") as SolidColorBrush;
   Require(accentResource is not null&&progress.AccentForChecks==accentResource.Color,$"Accent colour comes from the Application resource 'Accent' ({accentResource?.Color})");
   progress.Begin("Rendering shot camera","Campath 1  ·  1280 × 720  ·  30 fps  ·  Standard renderer");
   var startOpacity=progress.CardOpacityForChecks;var fadeAnimated=progress.CardForChecks.HasAnimatedProperties&&progress.BackdropForChecks.HasAnimatedProperties;
   Require(progress.IsShown&&progress.IsRunning&&progress.HeaderForChecks=="RENDERING"&&progress.PercentForChecks=="0%"&&progress.CountForChecks=="Preparing the first frame\u2026"&&progress.PlaceholderForChecks=="The first frame will appear here","Begin shows RENDERING, 0% and 'Preparing the first frame…'");
   var fadeSamples=new List<double>();var fadedIn=await Until(()=>{fadeSamples.Add(Math.Round(progress.CardOpacityForChecks,3));return progress.CardSettledForChecks;});stats["ProgressCardOpacitySamples"]=fadeSamples;
   Require(startOpacity<.01&&fadeAnimated&&fadedIn,FormattableString.Invariant($"Card fades/slides in: opacity {startOpacity:0.00} right after Begin, animated, settles at full opacity and position ({fadeSamples.Count(o=>o>0&&o<1)} intermediate opacities sampled)"));
   Require(progress.BackdropForChecks.ActualWidth==1280&&progress.BackdropForChecks.ActualHeight==720,"Dimmed backdrop covers the whole viewport");
   progress.SheenPhaseForChecks(.5);await Capture(Path.Combine(root,"progress-preparing.png"),stage);progress.RestartSheenForChecks();
   RenderEtaVerification.Verify((name,passed)=>Require(passed,name));
   progress.Report(11,48,"Frame",TimeSpan.FromSeconds(38.5),TimeSpan.FromSeconds(126),null,0,0);
   Require(progress.LeftForChecks=="Calibrating time left…"&&progress.SpeedForChecks=="Calibrating frame speed…","First report calibrates rather than trusting cumulative startup speed or caller ETA");
   progress.Report(12,48,"Frame",TimeSpan.FromSeconds(42),TimeSpan.FromSeconds(126),frameBytes,fw,fh);var filled25=await Until(()=>Math.Abs(progress.FillFractionForChecks-.25)<1e-9);
   Require(progress.PercentForChecks=="25%"&&progress.CountForChecks=="Frame 12 of 48","Report(12,48) shows 25% and 'Frame 12 of 48'");
   Require(progress.ElapsedForChecks=="Elapsed 0:42"&&progress.LeftForChecks=="About 2 min 6 s left"&&progress.SpeedForChecks=="3.5 s per frame","Elapsed 0:42, 'About 2 min 6 s left' and 3.5 s per frame");
   Require(filled25,FormattableString.Invariant($"Progress bar fill animates to 25% of the track ({progress.FillFractionForChecks:0.0000})"));
   Require(progress.ThumbnailShownForChecks,"Last finished frame thumbnail is shown");
   Require(progress.HintForChecks.Contains("finished frame is saved",StringComparison.Ordinal),"Frame jobs: the hint explains frames are saved as they finish");
   var sheenA=progress.SheenForChecks;var sheenMoved=await Until(()=>progress.SheenForChecks.X!=sheenA.X);var sheenB=progress.SheenForChecks;stats["SheenX"]=new[]{Math.Round(sheenA.X,2),Math.Round(sheenB.X,2)};
   Require(sheenMoved&&sheenB.Visible>0&&Math.Abs(sheenB.Visible-progress.FillWidthForChecks)<.5,FormattableString.Invariant($"Sheen is animated and confined to the filled part (x {sheenA.X:0.0} then {sheenB.X:0.0}, visible width {sheenB.Visible:0.0})"));
   progress.SheenPhaseForChecks(.55);// park the sheen mid-fill for the capture
   await Capture(Path.Combine(root,"progress-25.png"),stage);
   Click(progress.CancelForChecks);Click(progress.CancelForChecks);
   Require(cancels==1&&progress.HeaderForChecks=="CANCELLING"&&!progress.CancelForChecks.IsEnabled,"Cancel raises CancelRequested once and shows CANCELLING");
   progress.End("Render cancelled. Frames 1–12 were saved; the rest were not rendered.",false);
   Require(progress.HeaderForChecks=="CANCELLED"&&!progress.IsRunning&&progress.OpenFolderForChecks.Visibility==Visibility.Visible&&progress.CloseForChecks.Visibility==Visibility.Visible&&progress.CancelForChecks.Visibility==Visibility.Collapsed,"End after cancel shows CANCELLED with Open folder and Close");
   await Capture(Path.Combine(root,"progress-cancelled.png"),stage);
   progress.Begin("Rendering player camera","Player camera  ·  1920 × 1080  ·  High (path traced, 256 samples)","Sample");
   var sampleTexts=new[]{progress.CountForChecks,progress.SpeedForChecks,progress.PlaceholderForChecks,progress.HintForChecks};stats["SamplePreparingTexts"]=sampleTexts;
   Require(progress.CountForChecks=="Preparing the first samples\u2026"&&progress.SpeedForChecks=="Calibrating sample speed…"&&progress.PlaceholderForChecks=="The still preview appears when sampling finishes"&&progress.HintForChecks.Contains("samples to this one image",StringComparison.Ordinal)&&sampleTexts.All(t=>!t.Contains("frame",StringComparison.OrdinalIgnoreCase)),
    "Begin(..., \"Sample\"): before the first Report every line talks about samples of one image, never frames");
   await Capture(Path.Combine(root,"progress-samples-preparing.png"),stage);
   progress.Report(1,1024,"Sample",TimeSpan.FromSeconds(10d/3),null,null,0,0);
   progress.Report(3,1024,"Sample",TimeSpan.FromSeconds(10),TimeSpan.FromSeconds(3400),null,0,0);
   Require(progress.SpeedForChecks=="3.3 s per sample"&&progress.CountForChecks=="Sample 3 of 1,024","Slow path tracing (3 samples in 10 s) reads '3.3 s per sample', not '0 samples per second'");
   progress.Begin("Rendering player camera","Player camera  ·  1920 × 1080  ·  High (path traced, 256 samples)","Sample");
   progress.Report(1,256,"Sample",TimeSpan.FromSeconds(9.4/128),null,null,0,0);
   progress.Report(128,256,"Sample",TimeSpan.FromSeconds(9.4),TimeSpan.FromSeconds(9.4),frameBytes,fw,fh);var filled50=await Until(()=>Math.Abs(progress.FillFractionForChecks-.5)<1e-9);
   Require(filled50&&progress.PercentForChecks=="50%"&&progress.CountForChecks=="Sample 128 of 256"&&progress.SpeedForChecks=="14 samples per second"&&progress.LeftForChecks=="About 10 s left","Sample progress: 50%, 'Sample 128 of 256', 14 samples per second, about 10 s left");
   Require(progress.HintForChecks.Contains("samples to this one image",StringComparison.Ordinal)&&!progress.HintForChecks.Contains("frame",StringComparison.OrdinalIgnoreCase),"Sample jobs: the hint talks about samples of one image, not saved frames");
   progress.Hint="Custom hint";var custom=progress.HintForChecks;progress.Hint=null;Require(custom=="Custom hint"&&progress.HintForChecks.Contains("samples to this one image",StringComparison.Ordinal),"Hint override is shown, and clearing it restores the unit's default");
   progress.SheenPhaseForChecks(.6);await Capture(Path.Combine(root,"progress-samples-50.png"),stage);progress.RestartSheenForChecks();
   await Task.Run(()=>progress.Report(200,256,"Sample",TimeSpan.FromSeconds(14.6),TimeSpan.FromSeconds(4.1),frameBytes,fw,fh));var marshalled=await Until(()=>progress.CountForChecks=="Sample 200 of 256");
   Require(marshalled&&progress.PercentForChecks=="78%","Report from a worker thread is marshalled to the UI thread");
   // stale cross-thread calls: queued for a job that the UI thread then ends and replaces before they run
   Task.Run(()=>progress.Report(250,256,"Sample",TimeSpan.FromSeconds(18),TimeSpan.FromSeconds(.4),frameBytes,fw,fh)).Wait();// queued behind this method
   progress.End("Render cancelled.",false);progress.Begin("Rendering shot camera","Campath 3  ·  1280 × 720  ·  30 fps");
   await progress.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);await Task.Delay(50);// everything queued before has run
   Require(progress.IsRunning&&progress.PercentForChecks=="0%"&&progress.CountForChecks=="Preparing the first frame\u2026"&&!progress.ThumbnailShownForChecks&&progress.LeftForChecks=="Calibrating time left…"&&progress.SpeedForChecks=="Calibrating frame speed…","A worker Report queued for the previous job is dropped after End + Begin (new count, thumbnail and ETA stay reset)");
   Task.Run(()=>progress.End("The previous job failed.",false)).Wait();progress.Begin("Rendering shot camera","Campath 3  ·  1280 × 720  ·  30 fps");
   await progress.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);await Task.Delay(50);
   Require(progress.IsRunning&&progress.HeaderForChecks=="RENDERING"&&progress.CancelForChecks.Visibility==Visibility.Visible,"A worker End queued for the previous job does not end the new one");
   Task.Run(()=>progress.Report(6,48,"Frame",TimeSpan.FromSeconds(20),TimeSpan.FromSeconds(140),null,0,0)).Wait();
   var currentApplied=await Until(()=>progress.CountForChecks=="Frame 6 of 48");Require(currentApplied,"A worker Report for the current job still applies (control)");
   progress.Begin("Rendering shot camera","Campath 1  ·  1280 × 720  ·  30 fps  ·  Standard renderer");progress.Report(47,48,"Frame",TimeSpan.FromSeconds(166),TimeSpan.FromSeconds(3.5),frameBytes,fw,fh);
   progress.Report(48,48,"Frame",TimeSpan.FromSeconds(169),TimeSpan.Zero,frameBytes,fw,fh);progress.End(@"Saved 48 frames (PNG) to Documents\VALORANT Movie Maker\Renders\Campath 1 0001",true);var filledAll=await Until(()=>Math.Abs(progress.FillFractionForChecks-1)<1e-9);
   Require(filledAll&&progress.HeaderForChecks=="FINISHED"&&progress.PercentForChecks=="100%"&&progress.OpenFolderForChecks.Visibility==Visibility.Visible&&progress.CancelForChecks.Visibility==Visibility.Collapsed,"End(success) shows FINISHED, 100%, a full bar, Open folder and Close");
   Click(progress.OpenFolderForChecks);Require(opens==1,"Open folder raises OpenFolderRequested");
   await Capture(Path.Combine(root,"progress-done.png"),stage);
   progress.Begin("Rendering shot camera","Campath 2  ·  3840 × 2160 (4K)  ·  24 fps  ·  Cinematic (path traced, 1024 samples)");progress.Report(12,48,"Frame",TimeSpan.FromMinutes(31),TimeSpan.FromMinutes(93),frameBytes,fw,fh);
   progress.End("Render failed: the GPU stopped responding while drawing frame 13. Frames 1–12 were saved.",false);await Until(()=>progress.CardSettledForChecks);
   Require(progress.HeaderForChecks=="FAILED"&&progress.ResultForChecks.StartsWith("Render failed",StringComparison.Ordinal)&&progress.CloseForChecks.Visibility==Visibility.Visible,"End(failure) shows FAILED with the message and Close");
   await Capture(Path.Combine(root,"progress-failed.png"),stage);
   progress.Begin("Rendering shot camera","Campath 4  ·  1280 × 720  ·  30 fps");progress.End("Render failed before any frame was written: the output folder could not be created.",false,false);
   Require(progress.HeaderForChecks=="FAILED"&&progress.OpenFolderForChecks.Visibility==Visibility.Collapsed&&progress.CloseForChecks.Visibility==Visibility.Visible,"End(message, false, showOpenFolder: false) hides Open folder when nothing was written");
   Click(progress.CloseForChecks);var fadingOut=!progress.IsShown&&progress.Visibility==Visibility.Visible&&progress.CardForChecks.HasAnimatedProperties;
   var hideSamples=new List<double>();var collapsed=await Until(()=>{hideSamples.Add(Math.Round(progress.CardOpacityForChecks,3));return progress.Visibility==Visibility.Collapsed;});stats["ProgressHideOpacitySamples"]=hideSamples;
   Require(dismissed==1&&fadingOut&&collapsed&&!progress.IsShown,FormattableString.Invariant($"Close raises Dismissed, fades out (animated, {hideSamples.Count(o=>o>0&&o<1)} intermediate opacities sampled), then collapses"));
   Require(RenderProgressOverlay.Left(TimeSpan.FromSeconds(40))=="About 40 s left"&&RenderProgressOverlay.Left(TimeSpan.FromMinutes(14.2))=="About 14 min left"&&RenderProgressOverlay.Left(TimeSpan.FromMinutes(125))=="About 2 h 05 min left"&&RenderProgressOverlay.Left(TimeSpan.Zero)=="Almost done"&&RenderProgressOverlay.Left(TimeSpan.FromSeconds(60))=="About 1 min left","Time-left wording: seconds, minutes, hours, almost done");
   Require(RenderProgressOverlay.Speed(3.5,"frame")=="3.5 s per frame"&&RenderProgressOverlay.Speed(42,"frame")=="42 s per frame"&&RenderProgressOverlay.Speed(155,"frame")=="2 min 35 s per frame"&&RenderProgressOverlay.Speed(.15,"frame")=="6.7 frames per second"
    &&RenderProgressOverlay.Speed(4,"sample")=="4.0 s per sample"&&RenderProgressOverlay.Speed(1/1.5,"sample")=="1.5 samples per second"&&RenderProgressOverlay.Speed(.05,"sample")=="20 samples per second","Speed wording: per second (whole numbers from 10), seconds and minutes per frame or sample");
   // units are singular; a missing total is indeterminate, never 100%
   Require(RenderProgressOverlay.Unit("frames")=="Frame"&&RenderProgressOverlay.Unit("Frame")=="Frame"&&RenderProgressOverlay.Unit("samples")=="Sample"&&RenderProgressOverlay.Unit("SPP")=="Sample"&&RenderProgressOverlay.Unit("")=="Frame"
    &&RenderProgressOverlay.Unit(" tiles ")=="Tile"&&RenderProgressOverlay.Unit("pass")=="Pass","Units become singular and capitalised: frames -> Frame, samples/spp -> Sample, tiles -> Tile, 'pass' stays Pass, empty -> Frame");
   progress.Begin("Rendering shot camera","Campath 1  ·  1280 × 720  ·  30 fps");progress.Report(4,10,"frames",TimeSpan.FromSeconds(4),null,null,0,0);progress.Report(5,10,"frames",TimeSpan.FromSeconds(5),TimeSpan.FromSeconds(5),null,0,0);
   Require(progress.CountForChecks=="Frame 5 of 10"&&progress.SpeedForChecks=="1.0 s per frame"&&progress.PercentForChecks=="50%"&&progress.PlaceholderForChecks=="The first frame will appear here","Report with unit 'frames' reads 'Frame 5 of 10' and '1.0 s per frame' (not 'Frames 5 of 10' / 'per frames')");
   progress.Report(5,0,"Frame",TimeSpan.FromSeconds(6),null,null,0,0);var emptied=await Until(()=>progress.FillFractionForChecks==0&&progress.CardSettledForChecks);
   Require(emptied&&progress.IsRunning&&progress.HeaderForChecks=="RENDERING"&&progress.PercentForChecks=="–"&&progress.CountForChecks=="Frame 5 · total not known yet"&&progress.LeftForChecks=="Calibrating time left…",
    "Report(5, total 0) is indeterminate: no percentage ('–'), 'Frame 5 · total not known yet', empty bar, still RENDERING (never 'Frame 1 of 1' or 100%)");
   progress.SheenPhaseForChecks(.5);await Capture(Path.Combine(root,"progress-indeterminate.png"),stage);progress.RestartSheenForChecks();
   progress.Report(0,-3,"Frame",TimeSpan.FromSeconds(6),null,null,0,0);Require(progress.CountForChecks=="Preparing the first frame…"&&progress.PercentForChecks=="–","Report(0, negative total) shows 'Preparing the first frame…' with no percentage");
   progress.Report(6,12,"Frame",TimeSpan.FromSeconds(12),TimeSpan.FromSeconds(12),null,0,0);var known=await Until(()=>Math.Abs(progress.FillFractionForChecks-.5)<1e-9);
   Require(known&&progress.PercentForChecks=="50%"&&progress.CountForChecks=="Frame 6 of 12","A later Report with a known total brings the percentage and bar back");
   progress.End("Saved 12 frames.",true);var endedOnce=progress.HeaderForChecks;progress.End("A second End for the same job.",false);
   Require(endedOnce=="FINISHED"&&progress.HeaderForChecks=="FINISHED"&&progress.ResultForChecks=="Saved 12 frames.","A second End for the same job is ignored");
   Click(progress.CloseForChecks);await Until(()=>progress.Visibility==Visibility.Collapsed);
   var fresh=new RenderProgressOverlay{LiveClock=false};fresh.End("Nothing was running.",false);
   Require(fresh.Visibility==Visibility.Collapsed&&!fresh.IsShown&&!fresh.IsRunning&&fresh.HeaderForChecks=="RENDERING"&&fresh.ResultForChecks.Length==0,"End() before any Begin() is ignored: the overlay stays hidden, no FAILED card");
   progress.Begin("Rendering shot camera","Campath 1  ·  1280 × 720  ·  30 fps");progress.Report(10,40,"Frame",TimeSpan.FromSeconds(30),TimeSpan.FromSeconds(90),null,0,0);await Until(()=>progress.CardSettledForChecks);
   progress.Hide();var hidMid=await Until(()=>progress.Visibility==Visibility.Collapsed);progress.Report(20,40,"Frame",TimeSpan.FromSeconds(60),TimeSpan.FromSeconds(60),null,0,0);
   var afterHide=(progress.IsRunning,progress.IsShown,progress.CountForChecks,progress.Visibility);progress.End("Saved 40 frames.",true);var reshown=await Until(()=>progress.CardSettledForChecks);
   Require(hidMid&&afterHide.IsRunning&&!afterHide.IsShown&&afterHide.CountForChecks=="Frame 20 of 40"&&afterHide.Visibility==Visibility.Collapsed&&reshown&&progress.IsShown&&progress.HeaderForChecks=="FINISHED",
    "Hide() mid-render hides only the card: the job keeps running (IsRunning true, IsShown false, Report still updates it while hidden) and End() shows the result card again");
   Click(progress.CloseForChecks);await Until(()=>progress.Visibility==Visibility.Collapsed);
   // small viewport: the card shrinks to fit
   stage.Width=640;stage.Height=360;progressWindow.Width=640;progressWindow.Height=360;progress.Begin("Rendering shot camera","Campath 1  ·  1280 × 720  ·  30 fps");progress.Report(30,48,"Frame",TimeSpan.FromSeconds(100),TimeSpan.FromSeconds(60),frameBytes,fw,fh);
   var smallSettled=await Until(()=>progress.CardSettledForChecks&&Math.Abs(progress.FillFractionForChecks-.625)<1e-9);stage.UpdateLayout();Require(smallSettled,"Small viewport: the card settles");
   var bounds=progress.CardForChecks.TransformToAncestor(stage).TransformBounds(new Rect(progress.CardForChecks.RenderSize));
   Require(bounds.Left>=0&&bounds.Top>=0&&bounds.Right<=640&&bounds.Bottom<=360,FormattableString.Invariant($"In a 640x360 viewport the card scales down to fit ({bounds.Width:0}x{bounds.Height:0})"));
   await Capture(Path.Combine(root,"progress-small-viewport.png"),stage);
  }
  finally{progressWindow.Close();}
  // unloaded mid-render: the 1 s clock and Forever animations must stop (they would keep a removed overlay alive and ticking)
  {
   var live=new RenderProgressOverlay();var host=new Grid{Width=640,Height=360,Children={live}};var liveWindow=OffscreenWindow(host,640,360);var closed=false;
   try
   {
    await Task.Delay(60);live.Begin("Rendering shot camera","Campath 1");var on=live.ClockRunningForChecks&&live.LoopingForChecks;
    host.Children.Remove(live);var parked=await Until(()=>!live.ClockRunningForChecks&&!live.LoopingForChecks);var stillRunning=live.IsRunning;
    host.Children.Add(live);var resumed=await Until(()=>live.ClockRunningForChecks&&live.LoopingForChecks);live.End("Saved.",true);var endQuiet=!live.ClockRunningForChecks&&!live.LoopingForChecks;
    Require(on&&parked&&stillRunning&&resumed&&endQuiet,"Removed from the tree mid-render, the overlay stops its 1 s clock and looping animations (the job stays running); re-added, both resume; End stops them");
    // informational: a loaded running overlay that is removed, and one removed before it ever loaded, can both be collected
    var weakLoaded=AddOverlay(host);await Until(()=>weakLoaded.Target is FrameworkElement {IsLoaded:true});BeginAndRemove(host,weakLoaded);
    var weakEarly=AddOverlay(host);BeginAndRemove(host,weakEarly);
    await Task.Delay(150);for(var i=0;i<3;i++){GC.Collect();GC.WaitForPendingFinalizers();await Task.Delay(30);}
    stats["RemovedRunningOverlayCollected"]=new{AfterLoad=!weakLoaded.IsAlive,BeforeLoad=!weakEarly.IsAlive};
    live.Begin("Rendering shot camera","Campath 2");var on2=live.ClockRunningForChecks&&live.LoopingForChecks;liveWindow.Close();closed=true;var parked2=await Until(()=>!live.ClockRunningForChecks&&!live.LoopingForChecks);
    Require(on2&&parked2,"Closing the window mid-render (no End or Hide) stops the clock and looping animations");
   }
   finally{if(!closed)liveWindow.Close();}
  }
  // ---------------- 3. camera tabs
  var tabs=new CameraTabs{HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,Margin=new(14,0,0,0)};var events=new List<int>();tabs.SelectionChanged+=i=>events.Add(i);
  var bar=new Border{Background=new SolidColorBrush(Color.FromRgb(38,38,38)),BorderBrush=new SolidColorBrush(Color.FromRgb(10,10,10)),BorderThickness=new(0,0,0,1),Height=52,Child=tabs};
  var tabsRoot=new Grid{Width=420,Height=52,Children={bar}};var tabsWindow=OffscreenWindow(tabsRoot,420,52);
  try
  {
   await Task.Delay(120);tabsRoot.UpdateLayout();
   Require(tabs.Selected==CameraTabs.ShotCamera&&events.Count==0,"Tabs start on Shot camera without raising SelectionChanged");
   var t0=tabs.TargetForChecks(0);var t1=tabs.TargetForChecks(1);var ind=tabs.IndicatorForChecks;stats["TabTargets"]=new[]{t0.Pill,t0.X,t0.W,t1.Pill,t1.X,t1.W};
   Require(t1.Pill>t0.Pill&&t0.W>20&&t1.W>20&&Math.Abs(ind.X-t0.X)<.01&&Math.Abs(ind.W-t0.W)<.01,FormattableString.Invariant($"Underline sits under 'Shot camera' (x {ind.X:0.0}, width {ind.W:0.0})"));
   await Capture(Path.Combine(root,"tabs-shot-camera.png"),tabsRoot,2);
   var animatingBefore=tabs.IndicatorAnimatingForChecks;tabs.Selected=CameraTabs.PlayerCamera;var startX=tabs.IndicatorForChecks.X;var animating=tabs.IndicatorAnimatingForChecks;var samples=new List<double>();
   bool AtTarget(){var i=tabs.IndicatorForChecks;return Math.Abs(i.X-t1.X)<.01&&Math.Abs(i.W-t1.W)<.01&&Math.Abs(i.Pill-t1.Pill)<.01;}
   var arrived=await Until(()=>{samples.Add(Math.Round(tabs.IndicatorForChecks.X,2));return AtTarget();});await Task.Delay(80);ind=tabs.IndicatorForChecks;
   var between=samples.Count(x=>x>t0.X+1&&x<t1.X-1);stats["UnderlineXSamples"]=samples;stats["UnderlineIntermediateSamples"]=between;
   Require(events.SequenceEqual([1])&&Math.Abs(startX-t0.X)<.01&&!animatingBefore&&animating&&arrived,FormattableString.Invariant($"Selecting Player camera raises SelectionChanged(1); the underline starts under 'Shot camera' (no jump), is animated, and arrives ({between} intermediate positions sampled)"));
   Require(Math.Abs(ind.X-t1.X)<.01&&Math.Abs(ind.W-t1.W)<.01&&Math.Abs(ind.Pill-t1.Pill)<.01,FormattableString.Invariant($"Underline and highlight end under 'Player camera' (x {ind.X:0.0}, width {ind.W:0.0})"));
   await Capture(Path.Combine(root,"tabs-player-camera.png"),tabsRoot,2);
   tabs.Selected=CameraTabs.PlayerCamera;Require(events.Count==1,"Setting the same tab again raises nothing");
   var source=PresentationSource.FromVisual(tabs)??throw new InvalidOperationException("No presentation source.");
   void Press(Key key)=>tabs.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.KeyDownEvent});
   Press(Key.Left);var a=tabs.Selected;Press(Key.Right);var b=tabs.Selected;Press(Key.Home);var c=tabs.Selected;Press(Key.End);var d=tabs.Selected;Press(Key.Space);var e2=tabs.Selected;Press(Key.Enter);var g=tabs.Selected;Press(Key.A);
   Require(a==0&&b==1&&c==0&&d==1&&e2==0&&g==1&&events.SequenceEqual([1,0,1,0,1,0,1]),"Keyboard: Left/Right, Home/End and Space/Enter switch tabs; other keys do nothing");
   void Mouse(int index){var tab=tabs.TabForChecks(index);tab.RaiseEvent(new MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonDownEvent});tab.RaiseEvent(new MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonUpEvent});}
   Mouse(0);Require(tabs.Selected==0&&events[^1]==0,"Click on 'Shot camera' selects it");Mouse(0);Require(events.Count==8,"Click on the selected tab raises nothing");
   await Task.Delay(400);tabs.HoverForChecks(1);await Capture(Path.Combine(root,"tabs-hover-player.png"),tabsRoot,2);
   Require(tabs.TabForChecks(1).Background is SolidColorBrush { Color.A: 255 },"Hovering the other tab highlights it");
   tabs.HoverForChecks(-1);tabs.KeyboardCueForChecks(true);await Capture(Path.Combine(root,"tabs-keyboard-focus.png"),tabsRoot,2);tabs.KeyboardCueForChecks(false);
   // viewer setting: Focusable=false keeps Space/arrows for the camera bindings; the mouse still works
   var probe=new CameraTabs{Focusable=false,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};tabsRoot.Children.Add(probe);tabsRoot.UpdateLayout();await Task.Delay(50);
   var probeEvents=new List<int>();probe.SelectionChanged+=i=>probeEvents.Add(i);var took=probe.Focus();
   var tab1=probe.TabForChecks(1);tab1.RaiseEvent(new MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonDownEvent});tab1.RaiseEvent(new MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonUpEvent});
   Require(!took&&!probe.IsKeyboardFocused&&!ReferenceEquals(FocusManager.GetFocusedElement(tabsWindow),probe)&&probe.Selected==1&&probeEvents.SequenceEqual([1]),"With Focusable=false (viewer setting) the tabs refuse keyboard and logical focus, and a click still selects Player camera");
   tabsRoot.Children.Remove(probe);
  }
  finally{tabsWindow.Close();}
  // ---------------- composite: how the pieces look together over a frame
  {
   var compositeTabs=new CameraTabs{Selected=CameraTabs.PlayerCamera,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Margin=new(12)};
   var note=new Border{Background=new SolidColorBrush(Color.FromArgb(160,0,0,0)),CornerRadius=new(3),Padding=new(8,4,8,4),Margin=new(12),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom,
    Child=new TextBlock{Text=CrosshairOverlay.Label+" · not this player's own crosshair (their settings are not decoded from the replay)",FontFamily=new("Segoe UI"),FontSize=11,Foreground=new SolidColorBrush(Color.FromRgb(220,220,220))}};
   var composite=new Grid{Width=1280,Height=720,Children={new Image{Source=Bitmap(frameBytes,fw,fh),Stretch=Stretch.Fill},new CrosshairOverlay(),compositeTabs,note}};var compositeWindow=OffscreenWindow(composite,1280,720);
   try{await Task.Delay(200);await Capture(Path.Combine(root,"overlays-composite.png"),composite);}finally{compositeWindow.Close();}
  }
  var dpi=VisualTreeHelper.GetDpi(new CrosshairOverlay());stats["SystemDpiScale"]=dpi.DpiScaleX;
  stats["FrameHintSource"]="Default frame hint matches ReplaySequenceExport.RunCampathAsync/RunCoreAsync: WriteAtomicFile per PNG, cancellation checked between frames, committed frames kept, proof.json only on completion";
  File.WriteAllText(Path.Combine(root,"overlay-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Parity=parity,Stats=stats,Background=backgroundPng,CrosshairNote=CrosshairOverlay.Note,
   BlendRule="out = P + (d*(255-a)+127)/255 per channel, P = (c*a+127)/255 (WPF software source-over; checked above against RenderTargetBitmap for all 65,536 d/a pairs, see Stats.BlendExhaustive)",
   Scope="Software rendering (RenderTargetBitmap) in off-screen windows; events raised programmatically. On-screen hardware composition of the WPF overlay can differ by about 1/255 and is not measured here; exports use CrosshairRaster. Not a physical-input test."},Indented));
 }
}
